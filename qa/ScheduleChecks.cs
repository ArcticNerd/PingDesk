using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

static class ScheduleChecks {
 public static async Task Run(){
  var db=new Db(Path.Combine("work","qa","blocked-"+Guid.NewGuid()));
  var user=new Session("qa","Admin",DateTime.MaxValue);
  var device=new Target(1,"192.0.2.1","Blocked",[],1);
  void Save(Target d)=>db.Save(db.State with{Devices=[d]},user);
  Save(device);
  var writer=new SampleWriter(db,NullLogger.Instance,1);
  await writer.Enqueue(new(1,Db.Time,3,"",1){Sequence=db.BeginProbe(1)!.Value.Sequence},default);
  using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
  var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var scheduler=DeviceScheduler.Run(()=>db.State,async (_,d,schedule,due,lag,ct)=>{
   var reservation=db.BeginProbe(d.Id,due,lag,schedule)!.Value;
   var pending=writer.Enqueue(new(1,Db.Time,4,"",1){Sequence=reservation.Sequence},ct);
   if(pending.IsCompleted)throw new Exception("Writer did not apply backpressure");
   blocked.SetResult();
   await pending;
  },stop.Token,writer.Enqueue,db.Health,startSchedule:db.StartSchedule);
  await blocked.Task.WaitAsync(stop.Token);
  Save(device with{Paused=true});
  await Task.Delay(1100,stop.Token);
  Save(device);
  db.WatchHealth();
  stop.Cancel();
  var drain=writer.Run(default);
  await scheduler.WaitAsync(TimeSpan.FromSeconds(4));
  writer.Complete();
  await drain.WaitAsync(TimeSpan.FromSeconds(4));
  using var c=db.Open();
  var history=Readings.Read(c,db.State,device,Db.Time-20,Db.Time,1,false,default);
  var resumed=db.Health.Devices[1];
  if(history.Sent!=2||writer.Backlog!=0||history.Skip!=0||resumed.Skipped!=0||resumed.Saved!=0)
   throw new Exception($"Retired worker sent={history.Sent} skipped={history.Skip} resumed={resumed.Skipped} backlog={writer.Backlog}");
  // Cadence changes retire the old clock. Threshold-only edits do not.
  var run=db.StartSchedule(db.State,device,1)!;
  var old=db.State;
  db.Save(old with{Limit=150},user);
  if(run.Retired||db.StartSchedule(old,device,1)!=null)throw new Exception("Invalid schedule owner");
  Save(device with{Interval=3});
  if(!run.Retired||db.BeginProbe(1,0,0,run)!=null)throw new Exception("Old cadence reserved a new check");
  // Exact half-open boundary, including a due slot on either side.
  var fixedRun=new ProbeSchedule(3,null);
  var period=3*Stopwatch.Frequency;
  fixedRun.Retire(5*period);
  if(fixedRun.BeforeRetirement(2*period,10)!=3||fixedRun.BeforeRetirement(5*period,1)!=0||
     fixedRun.BeforeRetirement(5*period-1,2)!=1)throw new Exception("Wrong number of deadlines before retirement");
  Console.WriteLine("PASS: a blocked writer preserves completed probes without counting paused slots after resume");
 }
}
