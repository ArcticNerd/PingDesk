using System.Text.Json;

static class ProbeTests {
 public static async Task Run(Db db,Session user){
  var devices=Enumerable.Range(1,6).Select(i=>new Target(i,"192.0.2."+i,"Probe "+i,[])).ToArray();
  var cfg=db.Save(db.State with{Devices=devices,Limits=new(Misses:1)},user);
  using var c=db.Open();
  long t=Db.Time;
  const string timeout="Request timed out";
  Target mixed=devices[4];
  db.Append([new(5,t-45,10,"",5),new(5,t-40,null,Sample.DnsError,5),
   new(5,t-35,null,timeout,5),new(5,t-30,null,Sample.LocalError,5)]);
  if(Readings.Events(c,t-45,t,[5]).Single() is not {Lost:1,Z:null,Ended:null} open||open.A!=t-35||open.Last!=t-35)
   throw new Exception("Check errors opened, extended or closed an incident");
  db.Append([new(5,t-25,null,"Host unreachable",5),new(5,t-20,null,"Scheduler delayed",5,Skipped:4),new(5,t,20,"",5)]);
  var stats=Readings.Read(c,cfg,mixed,t-45,t,10,true,default);
  if(stats is not {Sent:4,Success:2,Lost:2,CheckErrors:2,Skip:4,Scheduled:10,DownSecs:10,Loss:50,Coverage:40,Avg:15}
    ||stats.Bins.Sum(b=>b.Errors)!=2||stats.Bins.Sum(b=>b.L)!=2||stats.Bins.Sum(b=>b.Skipped)!=4)
   throw new Exception("Mixed loss, errors and gaps counted incorrectly");
  if(Readings.Read(c,cfg,mixed,t-19,t-6,2,false,default) is not {Sent:0,Skip:2,Coverage:0,Loss:null,DownSecs:0})
   throw new Exception("Compressed gap clipped off schedule");
  var recovered=Readings.Events(c,t-45,t,[5]).Single();
  if(recovered.Key!=open.Key||recovered.Lost!=2||recovered.Last!=t-25||recovered.Z!=t||recovered.Ended!=null)
   throw new Exception("Only ICMP losses should count until recovery");
  Directory.CreateDirectory(Path.Combine(db.Folder,"Exports"));
  var ctx=new DefaultHttpContext();
  using var output=new MemoryStream();
  ctx.Response.Body=output;
  await Readings.Csv(db,cfg,ctx,[5],t-45,t,"",0,"mixed.csv");
  output.Position=0;
  using var csv=new StreamReader(output);
  if(csv.ReadLine()!=Readings.CsvHeader)throw new Exception("CSV header");
  foreach(string result in new[]{"10,\"Success\"",",\"DNS lookup failed\"",",\"Request timed out\"",",\"Local ping error\"",",\"Host unreachable\"","20,\"Success\""})
   if(csv.ReadLine()?.Contains(","+result+",")!=true)throw new Exception("Missing CSV result "+result);
  if(csv.ReadLine()!=null)throw new Exception("Gap exported as a probe");
  Console.WriteLine("PASS: ICMP loss, DNS/local errors, compressed gaps, coverage, recovery and CSV");

  // A slow probe reserved before the high watermark must stay out of an older view.
  var slow=db.BeginProbe(5)!.Value.Sequence;
  var fast=db.BeginProbe(5)!.Value.Sequence;
  db.Append([new(5,t,21,"",5){Sequence=fast}]);
  var frozen=db.History.Freeze(cfg,5,t);
  db.Append([new(5,t,22,"",5){Sequence=slow}]);
  var old=db.History.Resolve(frozen,5,cfg.Revision);
  var refreshed=db.History.Resolve(db.History.Freeze(cfg,5,t),5,cfg.Revision);
  if(old.High!=fast||!old.Late.SequenceEqual([slow])||refreshed.High!=fast||refreshed.Late.Length!=0)
   throw new Exception("Late reading changed frozen history or was excluded after refresh");
  Console.WriteLine("PASS: history excludes a late lower sequence until refresh");

  // Reserve before pausing. Same-second saves must use probe order, not wall time.
  t=Db.Time;
  long tick=Environment.TickCount64;
  Sample Start(int id,double? rtt,string why="",int age=0)=>new(id,t-age,rtt,why,5){
   Sequence=(db.BeginProbe(id)??throw new Exception("Active probe rejected")).Sequence,Tick=tick-age*1000};
  var loss=Start(1,null,timeout,20);
  var reply=Start(2,8);
  var dns=Start(3,null,Sample.DnsError);
  var pending=Start(6,null,timeout);
  var valid=Start(4,150);
  db.Save(cfg with{Devices=devices.Select(d=>d.Id is <=3 or 6?d with{Paused=true}:d).ToArray()},user);
  if(db.BeginProbe(1)!=null||db.BeginProbe(99)!=null)throw new Exception("Inactive probe accepted");
  db.Save(db.State with{Devices=devices},user);
  db.Health.Watch(db.State,t);
  db.FinishProbe(6,pending.Sequence);
  if(db.Health.Devices[6].Completed!=0)throw new Exception("Obsolete completion published after resume");
  db.Save(db.State with{Limit=200},user);
  db.Append([Start(1,7),Start(2,null,timeout),valid]);
  var incident=Readings.Events(c,t,t,[2]).Single();
  db.Append([loss,reply,dns,pending]);
  var live=JsonSerializer.SerializeToElement(Readings.Snapshot(db,user,default),Db.Json).GetProperty("stats");
  string Kind(string id)=>live.GetProperty(id).GetProperty("kind").GetString()!;
  List<string> failures=[];
  foreach(var p in new[]{loss,reply,dns,pending}){
   using var q=c.Cmd("select reason from samples where id=$id and seq=$seq",("$id",p.Id),("$seq",p.Sequence));
   if(q.ExecuteScalar() as string!=p.Why)failures.Add($"Lost history for {p.Id}");
  }
  using var status=c.Cmd("select count(*) from status where (id=1 and good=1 and rtt=7) or (id=2 and good=0 and prev is null) or (id=4 and good=1 and rtt=150)");
  if(status.ExecuteScalar() is not 3L)failures.Add("Fresh status overwritten or valid probe discarded");
  if(Readings.Events(c,t-20,t,[1,3,6]).Count!=0)failures.Add("Obsolete result opened incident");
  if(Readings.Events(c,t,t,[2]).Single() is not {Z:null,Ended:null,Lost:1} after||after.Key!=incident.Key)
   failures.Add("Obsolete result closed fresh incident");
  var health=db.Health.Devices[1];
  if(health.Saved!=t||health.LastTick!=tick)failures.Add("Obsolete result rewound scheduler health");
  if(Kind("6")!="hold"||db.Health.Devices[6].Saved!=0)failures.Add("Obsolete result published before first resumed probe");
  var first=live.GetProperty("1");
  if(first.GetProperty("sent").GetInt32()!=2||first.GetProperty("lost").GetInt32()!=1||first.GetProperty("value").GetDouble()!=7)
   failures.Add("Rolling history or resumed value lost");
  if(Kind("1")!="on"||Kind("2")!="off"||Kind("3")!="hold")failures.Add($"Live status {Kind("1")}/{Kind("2")}/{Kind("3")}, expected on/off/hold");
  if(Kind("4")!="on"||Readings.Read(c,db.State,devices[3],t,t,1,false,default).High!=1)
   failures.Add("Threshold edit invalidated probe or changed its historical classification");
  if(failures.Count>0)throw new Exception(string.Join("; ",failures));
  Console.WriteLine("PASS: late probes kept as history across pause/resume, fresh health and incidents protected, threshold edits preserved");
 }
}
