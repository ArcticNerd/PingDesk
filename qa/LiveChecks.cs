using System.Text.Json;

static class LiveChecks {
 static JsonElement Stats(Db db,Session user,int id)=>
  JsonSerializer.SerializeToElement(Readings.Snapshot(db,user,default),Db.Json).GetProperty("stats").GetProperty(id.ToString());

 public static void Run(string folder,Session user){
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
