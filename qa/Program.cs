if(args is ["--manual-backup"]){await AccountChecks.ManualBackup();return;}
if(args is ["--uptime"]){UptimeChecks.Run();return;}
if(args is ["--backup-policy"]){BackupChecks.CheckPolicyCopies();return;}
if(args is ["--accuracy"]){
 var root=Directory.CreateTempSubdirectory("PingDesk-accuracy-");
 try{
  var actor=new Session("qa","Admin",DateTime.MaxValue);
  AccuracyChecks.Run(Path.Combine(root.FullName,"clock"),actor);
  LiveChecks.Run(Path.Combine(root.FullName,"live"),actor);
  await ProbeTests.Run(new Db(Path.Combine(root.FullName,"probe")),actor);
 }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(recursive:true);}
 return;
}
if(args is ["--note-authorization"]){
 var root=Directory.CreateTempSubdirectory("PingDesk-notes-");
 try{AccountChecks.NoteAuthorization(root.FullName);}
 finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();root.Delete(recursive:true);}
 return;
}
if(args is ["--backup-fault"]){await BackupFaultChecks.Run();return;}
UptimeChecks.Run();
AccuracyChecks.Run(Path.Combine("work","qa","clock-"+Guid.NewGuid()),new("qa","Admin",DateTime.MaxValue));
LiveChecks.Run(Path.Combine("work","qa","live-"+Guid.NewGuid()),new("qa","Admin",DateTime.MaxValue));
await ServiceChecks.Run();
await ScheduleChecks.Run();
IncidentChecks.Run();
MaintenanceChecks.Run(Path.Combine("work","qa","maintenance-"+Guid.NewGuid()));
await WindowsChecks.Run();
var db=new Db(Path.Combine(Directory.GetCurrentDirectory(),"work","qa","data-"+Guid.NewGuid()));
await WorkloadChecks.Run(Path.Combine(db.Folder,"workload-checks"));
await AccountChecks.Run(Path.Combine(db.Folder,"account-checks"));
BackupChecks.Run(Path.Combine(db.Folder,"backup-checks"));
await AccountChecks.ManualBackup();
long t=Db.Time;
var d=new Target(1,"127.0.0.1","QA",[]);
var user=new Session("admin","Admin",DateTime.UtcNow.AddDays(1));
var config=db.Save(new Config(1,2,5,90,100,[d],[]),user);
db.Append([new(1,t-95*86400,1,"",5),new(1,t-30,5,"",5),new(1,t-25,null,"Request timed out",5),new(1,t-20,null,"Request timed out",5),new(1,t-15,null,"Host unreachable",5),new(1,t-10,23,"",5),new(1,t-5,11,"",5)]);
db.Clean(default);
using var c=db.Open();
var s=Readings.Read(c,config,d,0,t,30,true,default);
if(s.Sent!=6||s.Success!=3||s.Lost!=3||s.Min!=5||s.Max!=23||s.Avg!=13||s.Median!=11||s.Loss!=50||s.DownSecs!=15)throw new Exception("Stats or cleanup");
// In a multi-section report, a slow device keeps its own plot and also
// contributes to the finer comparison grid, over the same database snapshot.
var overlay=new Summary(t-30,t-1,30);
var individual=Readings.Read(c,config,d,t-30,t-1,6,true,default,overlay:overlay);
if(individual.Bins.Length!=6||individual.Bins[0].Peak!=5||individual.Bins[2].L!=1||
   overlay.Bins[0].Peak!=5||overlay.Bins[5].L!=1||overlay.Bins[10].L!=1||overlay.Bins[14].L!=0||
   overlay.Bins[20].Peak!=23||overlay.Bins[25].Peak!=11||overlay.Bins.Sum(b=>b.N+b.L)!=6)
 throw new Exception("Mixed cadence comparison and individual buckets");
var ev=Readings.Events(c,t-35,t,[1]).Single();
if(ev.Lost!=3||ev.A!=t-25||ev.Z!=t-10)throw new Exception("Event");
db.Append([new(1,t,null,"Timeout",5)]);
db.OnStart();
if(Readings.Events(c,t-35,t,[1]).First().Ended==null)throw new Exception("Interrupted check");
Console.WriteLine("PASS: window history, expiry cleanup, 3 failures, recovery, percentages, min/avg/max, median, service interruption");

var alias=db.Save(config with{Devices=[d with{Name="   "}]},user);
if(alias.Devices.Single().Name!=d.Ip)throw new Exception("Blank alias");
db.Append([new(1,t+1,1.23342,"",5)]);
var sample=Readings.Read(c,alias,d,t+1,t+1,1,true,default);
if(sample.Value!=1.23342)throw new Exception("Lost decimal precision");
Console.WriteLine("PASS: whitespace alias defaults to address, 1.23342 ms stored intact");

var parent=new Target(21,"192.0.2.1","Router",[10],Limits:new(Misses:1));
var child=new Target(22,"192.0.2.2","Switch",[11],Parent:21,Limits:new(Critical:50));
var leaf=new Target(23,"192.0.2.3","AP",[11],Parent:22);
var tree=new Config(alias.Revision,24,5,90,100,[parent,child,leaf],
 [new Group(10,"Site",0,new(Warn:20,Interval:10,Timeout:500)),new Group(11,"Floor",10,new(Misses:2))]);
tree.ValidatePolicies();
if(tree.Policy(child)!=new Limits(20,50,5,25,2,500,10,3))throw new Exception("Threshold precedence");
try{(tree with{Devices=[parent with{Parent=23},child,leaf]}).ValidatePolicies();throw new Exception("Dependency cycle accepted");}catch(Invalid){}
try{(tree with{Devices=[parent,child with{Limits=new(Critical:10)}]}).ValidatePolicies();throw new Exception("Invalid critical threshold");}catch(Invalid){}
db.Save(tree,user);
foreach(var item in tree.Devices)db.Append([new(item.Id,t-10,null,"Timeout",10),new(item.Id,t,null,"Timeout",10)]);
var state=System.Text.Json.JsonSerializer.SerializeToElement(Readings.Snapshot(db,user,default),Db.Json).GetProperty("stats");
if(state.GetProperty("21").GetProperty("kind").GetString()!="off"||
 state.GetProperty("23").GetProperty("upstream").GetString()!="Router")throw new Exception("Dependency status");
var correlated=Readings.Correlate(c,tree,Readings.Events(c,t-12,t,[23]),default);
if(correlated.Single().Upstream!="Router")throw new Exception("Incident correlation");
// Drive the real scheduler while the parent is down. Only the probe is simulated.
using(var childDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5))){
 var observed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
 var run=DeviceScheduler.Run(()=>db.State,(_,target,scheduleRun,due,lag,ct)=>{
  if(target.Id==leaf.Id){
   var reservation=db.BeginProbe(target.Id,due,lag,scheduleRun)??throw new Exception("Child not active");
   db.FinishProbe(target.Id,reservation.Sequence);
   db.Append([new(leaf.Id,t+1,4,"",scheduleRun.Step){Sequence=reservation.Sequence}]);
   observed.SetResult();
  }
  return Task.CompletedTask;
 },childDeadline.Token,startSchedule:db.StartSchedule);
 try{await observed.Task.WaitAsync(childDeadline.Token);}
 finally{childDeadline.Cancel();await run;}
 if(Readings.Read(c,tree,leaf,t,t+1,2,true,default).Success!=1)throw new Exception("Child stopped probing");
}
Console.WriteLine("PASS: thresholds, cycle rejection, multi-level dependency status and outage correlation");

await ProbeTests.Run(new Db(Path.Combine(db.Folder,"probes")),user);

// Exercise the production scheduler with no network access. Leave twenty
// checks pending throughout, while the other eighty complete after 100 ms.
var targets=Enumerable.Range(1,100).Select(i=>new Target(i,"host"+i,"target"+i,[])).ToArray();
var schedulerDb=new Db(Path.Combine(db.Folder,"capacity"));
var schedule=schedulerDb.Save(new Config(1,101,1,90,100,targets,[]),user);
var metadata=System.Text.Json.JsonSerializer.SerializeToElement(schedulerDb.Health.Report());
if(metadata.GetProperty("collisions").GetInt64()!=0||metadata.GetProperty("collisionTracking").GetBoolean())
 throw new Exception("Unsupported collision telemetry must be identified");
var runs=targets.ToDictionary(x=>x.Id,x=>new List<double>());
var clock=System.Diagnostics.Stopwatch.StartNew();
using var end=new CancellationTokenSource(4900);
await DeviceScheduler.Run(()=>schedule,async (_,target,run,due,lag,ct)=>{
 if(schedulerDb.BeginProbe(target.Id,due,lag,run) is not {} slot)return;
 if(run.Step!=1)throw new Exception("Unexpected schedule cadence");
 runs[target.Id].Add(clock.Elapsed.TotalMilliseconds);
 await Task.Delay(target.Id<=20?Timeout.Infinite:100,ct);
 schedulerDb.FinishProbe(target.Id,slot.Sequence);
},end.Token,health:schedulerDb.Health,startSchedule:schedulerDb.StartSchedule);
if(schedulerDb.Health.Attempts!=schedulerDb.Health.Completed+schedulerDb.Health.Cancelled)
 throw new Exception("Unaccounted scheduled check");
var fast=runs.Where(x=>x.Key>20).Select(x=>x.Value).ToArray();
var intervals=fast.SelectMany(x=>x.Zip(x.Skip(1),(a,b)=>b-a)).Order().ToArray();
Console.WriteLine($"Fast targets: {fast.Length}, checks: {fast.Sum(x=>x.Count)}, interval median {intervals[intervals.Length/2]:F2} ms, max {intervals.Last():F2} ms");
if(runs.Any(x=>x.Key<=20?x.Value.Count!=1:x.Value.Count<4)||intervals.Last()>1500||Math.Abs(intervals.Average()-1000)>50)
 throw new Exception("Scheduling drift or cross-target blocking");
Console.WriteLine("PASS: 20 stalled probes did not block 80 responsive devices");
