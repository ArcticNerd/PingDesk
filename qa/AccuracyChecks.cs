using System.Text.Json;

static class AccuracyChecks {
 static void PauseCoverage(string folder,Session actor){
  var db=new Db(folder);
  var d=new Target(1,"192.0.2.1","Pause",[],1);
  var cfg=db.Save(db.State with{Devices=[d]},actor);
  var t=Db.Time;
  db.Append([new(1,t-101,5,"",1)]);
  // Resume was committed but no new reading had completed when the service stopped.
  using var c=db.Open();
  void Insert(long a,long z,string reason){
   using var q=c.Cmd("insert into monitoring_gaps values(1,$a,$z,0,$why)",("$a",a),("$z",z),("$why",reason));
   q.ExecuteNonQuery();
  }
  using(var q=c.Cmd("insert into coverage_start values(1,$start)",("$start",t-200)))q.ExecuteNonQuery();
  Insert(t-100,t-61,"Paused");
  Insert(t-60,t-60,"Paused");
  Insert(t-54,t-3,"Paused");
  Summary Range(long a,long z)=>Readings.Read(c,cfg,d,a,z,10,false,default);
  void Verify(){
   if(Range(t-101,t-60) is not {Coverage:100,Sent:1,Unknown:false}||
      Range(t-90,t-70) is not {Coverage:null,Scheduled:0,Unknown:false}||
      Range(t-54,t-3).Bins.Any(b=>b.Unknown||b.P!=1))
    throw new Exception("A service gap obscured an intentional pause");
  }
  Verify();
  for(int i=0;i<2;i++){
   new Db(folder).OnStart();
   Verify();
   if(!Range(t-59,t-55).Unknown||!Range(t-2,t-1).Unknown)
    throw new Exception("Unexplained time adjacent to a pause must stay unknown");
   using var q=c.Cmd(@"select count(*) from monitoring_gaps a join monitoring_gaps b
    on a.id=b.id and a.rowid<>b.rowid and a.a<=b.z and b.a<=a.z
    where a.reason='Service gap'");
   if((long)q.ExecuteScalar()! !=0)throw new Exception("Restart added overlapping gaps");
  }
  // Overlap already stored by older builds must be interpreted without rewriting it.
  Insert(t-100,t-1,"Service gap");
  Verify();
  if(!Range(t-59,t-55).Unknown)throw new Exception("A neighboring pause hid real uncertainty");
  using(var q=c.Cmd("insert into clock_events(at,delta) values($at,-4000)",("$at",(t-76)*1000)))q.ExecuteNonQuery();
  if(!Range(t-90,t-70).Unknown)throw new Exception("A pause masked an independent clock correction");
  Console.WriteLine("PASS: repeated restarts preserve pauses, uncovered intervals, legacy overlaps and clock evidence");
 }
 public static void Run(string folder,Session actor){
  PauseCoverage(Path.Combine(folder,"paused"),actor);
  var db=new Db(folder);
  var targets=Enumerable.Range(1,12).Select(i=>new Target(i,$"192.0.2.{i}",$"Clock {i}",[],1,
   Limits:new(Consecutive:i is 1 or 5 or 6 or 7 or 8 or 9?1:i==11?100:3,Misses:i==8?1:100))).ToArray();
  var cfg=db.Save(db.State with{Devices=targets,Limit=50},actor);
  db.OnStart();db.WatchHealth();
  long t=Db.Time,tick=Environment.TickCount64;
  const string timeout="Request timed out";
  void Add(int id,long offset,double? rtt,string reason="",long age=0)=>
   db.Append([new(id,t+offset,rtt,reason,1){Tick=tick-age*1000}]);
  // Simulate a UTC step without changing the machine clock. Samples retain their acquisition order.
  Add(1,-1,2);Add(1,120,900);
  foreach(int i in new[]{2,3,4}){
   Add(i,-30,51);Add(i,-20,52);
   if(i==2)Add(i,120,20);else Add(i,120,null,i==3?Sample.DnsError:Sample.LocalError);
   Add(i,0,53);
  }
  Add(5,120,null,Sample.DnsError);
  Add(6,120,900,"",30);
  Add(7,-900,900);
  Add(8,-1,2);Add(8,120,null,timeout);
  Add(9,120,900);Add(9,0,2);
  Add(10,-3,null,timeout);Add(10,-2,null,timeout);Add(10,120,null,Sample.LocalError);Add(10,0,null,timeout);
  db.Append(Enumerable.Range(0,100).Select(i=>new Sample(11,t+(i%2==0?120:0),900,"",1)).ToList());
  db.Append([new(12,t-2,null,"Scheduler delayed",1,Skipped:2)]);
  JsonElement Snapshot()=>JsonSerializer.SerializeToElement(Readings.Snapshot(db,actor,default),Db.Json).GetProperty("stats");
  var view=Snapshot();
  List<string> failures=[];
  void Check(int id,string kind,double? rtt){
   var row=view.GetProperty(id.ToString());
   var actual=row.GetProperty("kind").GetString();
   var value=row.GetProperty("value").Deserialize<double?>();
   if(actual!=kind||value!=rtt)failures.Add($"device {id} expected {kind}/{rtt}, got {actual}/{value}");
  }
  Check(1,"critical",900);Check(2,"on",53);Check(3,"on",53);Check(4,"on",53);
  Check(5,"error",null);Check(6,"stale",900);Check(7,"critical",900);
  // Device 10 has no reply. The check error interrupted its loss alert, but cannot prove it is up.
  Check(8,"off",null);Check(9,"on",2);Check(10,"hold",null);Check(11,"critical",900);Check(12,"hold",null);
  if(view.GetProperty("10").GetProperty("since").GetInt64()!=0)failures.Add("Invented uptime without a reply");
  if(view.GetProperty("1").GetProperty("last").GetInt64()!=t+120)failures.Add("Wrong last timestamp");
  if(view.GetProperty("12").GetProperty("skip").GetInt64()!=2||view.GetProperty("12").GetProperty("lost").GetInt32()!=0)
   failures.Add("Skipped slots counted as network losses");
  using var c=db.Open();
  Summary Range(long a,long z)=>Readings.Read(c,cfg,targets[0],a,z,1,false,default);
  if(Range(t-2,t) is not {Sent:1,Value:2}||Range(t+120,t+120) is not {Sent:1,Value:900}
     ||view.GetProperty("1").GetProperty("sent").GetInt32()!=1)failures.Add("UTC buckets changed");
  // A late result can break a streak but must not rewind a fresher reply.
  var slow=db.BeginProbe(8)!.Value.Sequence;
  Add(8,0,8);
  db.Append([new(8,t+2,null,timeout,1){Sequence=slow,Tick=tick-60000}]);
  view=Snapshot();
  Check(8,"on",8);
  if(Readings.Events(c,t-3,t+120,[8]).Any(e=>e.Z==null))failures.Add("A late loss reopened an outage");
  Add(1,120,null,timeout);
  view=Snapshot();
  Check(1,"hold",null);
  // Pre-start UTC order (51,52 most recent) would hide the later-acquired
  // healthy reading. No historical observation can establish fresh status.
  Add(12,-15,51);Add(12,-10,52);Add(12,-20,20);
  db=new Db(folder);db.OnStart();
  view=Snapshot();Check(12,"hold",null);
  Add(12,0,53);
  view=Snapshot();Check(12,"on",53);
  Add(12,120,54);Add(12,0,55);
  view=Snapshot();Check(12,"warn",55);
  if(failures.Count>0)throw new Exception(string.Join("; ",failures));
  Console.WriteLine("PASS: ordered live value, alert breakers, clock steps, errors, losses, skipped slots and UTC history");
 }
}
