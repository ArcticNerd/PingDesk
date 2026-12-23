using System.Text.Json;

static class LiveChecks {
 static JsonElement Stats(Db db,Session user,int id)=>
  JsonSerializer.SerializeToElement(Readings.Snapshot(db,user,default),Db.Json).GetProperty("stats").GetProperty(id.ToString());

 static void ConsecutiveChecks(Db db,Session user){
  var target=new Target(1,"192.0.2.1","Consecutive checks",[]);
  var slow=new Target(2,"192.0.2.2","Slow cadence",[],Interval:3600);
  var cfg=db.Save(db.State with{Devices=[target,slow],Limit=50,Limits=new(Misses:100)},user);
  if(cfg.Policy(target).Consecutive!=3)throw new Exception("Missing default consecutive count");
  long t=Db.Time;
  void Check(string kind,int id=1){
   var status=Stats(db,user,id);
   if(status.GetProperty("kind").GetString()!=kind)throw new Exception($"Device {id} expected {kind}: {status}");
  }
  void Add(double? value,string why="",int age=0)=>db.Append([new(1,t-age,value,why,5)]);
  Add(51);Check("on");
  Add(51);Check("on");
  Add(51);Check("warn");
  Add(50);Check("on");
  Add(102);Add(103);Add(100);Check("warn");
  Add(102);Add(103);Check("warn");
  Add(104,age:2);Check("critical");
  Add(10,age:3);Check("on");
  const string timeout="Request timed out";
  Add(null,timeout);Add(120);Add(null,timeout);Check("on");
  Add(null,Sample.DnsError);Check("error");
  Add(null,timeout);Add(null,timeout);Check("on");
  Add(null,timeout);Check("critical");
  Add(50);Check("on");

  db.Append([new(2,t-7200,51,"",3600),new(2,t-3600,52,"",3600),new(2,t,53,"",3600)]);
  Check("warn",2);
  if(Stats(db,user,2).GetProperty("sent").GetInt32()!=2)throw new Exception("Slow streak widened the rolling window");
  db.Append(Enumerable.Range(0,180).Select(_=>new Sample(1,t,10,"",5)).ToList());
  Add(null,timeout);Add(null,timeout);Add(null,timeout);Check("on");
  cfg=db.Save(cfg with{Limits=new(Loss:1,Misses:100)},user);Check("warn");
  Add(10);Check("on");
  var layered=db.Save(cfg with{Groups=[new(1,"Parent",0,new(Consecutive:4)),new(2,"Child",1)],
   Devices=[target with{Groups=[2]},slow with{Limits=new(Consecutive:1)}],Limits=new(Misses:2,Consecutive:2)},user);
  if(layered.Policy(layered.Devices[0]).Consecutive!=4||layered.Policy(layered.Devices[1]).Consecutive!=1
     ||!layered.Sources(layered.Devices[0]).Contains("Parent Parent #1 (consecutive checks)"))
   throw new Exception("Consecutive count inheritance or source is missing");
  try{db.Save(layered with{Limits=new(Consecutive:101),Devices=[]},user);throw new Exception("Invalid global consecutive count accepted");}catch(Invalid){}
  try{db.Save(layered with{Groups=[new(1,"Parent",0,new(Consecutive:-1))],Devices=[]},user);throw new Exception("Invalid group consecutive count accepted");}catch(Invalid){}
  Add(null,timeout);Check("on");
  Add(null,timeout);Check("off");
  Add(10);Check("on");
  Add(51);Add(51);Add(51);Check("on");
  Add(51);Check("warn");
  using var c=db.Open();
  var history=new PolicyHistory(c,layered,layered.Devices[0],current:false);
  if(history.At(long.MaxValue).Limits?.Consecutive!=4)
   throw new Exception("Consecutive count was absent from historical policy revisions");
  Console.WriteLine("PASS: configurable consecutive latency and loss alerts, clock order, recovery, errors, slow cadence and offline precedence");
 }

 public static void Run(string folder,Session user){
  ConsecutiveChecks(new Db(Path.Combine(folder,"alerts")),user);
  var db=new Db(folder);
  var devices=Enumerable.Range(1,4).Select(i=>new Target(i,"192.0.2."+i,"Clock "+i,[])).ToArray();
  var cfg=db.Save(db.State with{Devices=devices},user);
  db.WatchHealth();
  long t=Db.Time;
  const string loss="Request timed out";
  // Keep rolling loss below the warning threshold. Acquisition order, not UTC, ends the streak.
  foreach(var d in devices)
   db.Append(Enumerable.Range(0,40).Select(i=>new Sample(d.Id,t-210+i*5,2,"",5)).ToList());
  db.Append([new(1,t-2,null,loss,5),new(1,t-4,1,"",5),
             new(2,t-2,1,"",5),new(2,t-4,null,loss,5),new(2,t-3,null,Sample.DnsError,5),
             new(3,t-6,null,loss,5),new(3,t-1,1,"",5),
             new(4,t-1,null,loss,5),new(4,t-1,1,"",5)]);
  List<string> failures=[];
  void Check(int id,string kind,int misses){
   var m=Stats(db,user,id);
   if(m.GetProperty("kind").GetString()!=kind||m.GetProperty("miss").GetInt32()!=misses||
      m.GetProperty("lost").GetInt32()!=1||m.GetProperty("sent").GetInt32()!=42)
    failures.Add($"device {id}: {m.GetProperty("kind")}, streak {m.GetProperty("miss")}");
  }
  Check(1,"on",0);Check(2,"error",1);Check(3,"on",0);Check(4,"on",0);
  using var c=db.Open();
  var history=Readings.Read(c,cfg,devices[0],t-4,t-2,3,false,default);
  if(history.Bins[0].N!=1||history.Bins[2].L!=1||history.Value!=1)
   throw new Exception("UTC bins or latest sequence changed");

  // A config commit and writer batch between capturing settings and reading the dashboard.
  using var tx=c.BeginTransaction(deferred:true);
  var (settings,_,progress,_)=db.LiveSettings(tx);
  db.Health.Devices[3].Due=123;
  db.Save(cfg with{Devices=devices.Select(d=>d.Id==1?d with{Paused=true}:d).ToArray()},user);
  db.Append([new(3,t,7,"",5)]);
  using var status=c.Cmd("select good from status where id=1");
  if(progress[3].Due!=0||settings.Devices[0].Paused||status.ExecuteScalar() is not 1L||
     Readings.Read(c,settings,devices[2],t-4,t,1,false,default).Value!=1)
   failures.Add("mixed pre-pause config with post-pause status or readings");
  tx.Commit();
  if(Stats(db,user,3).GetProperty("value").GetDouble()!=7||Stats(db,user,1).GetProperty("kind").GetString()!="hold")
   failures.Add("new snapshot missed the committed batch or pause");
  if(failures.Count>0)throw new Exception(string.Join("; ",failures));
  Console.WriteLine("PASS: coherent live snapshot and streaks across UTC reversals, forward jumps, ties and check errors");
 }
}
