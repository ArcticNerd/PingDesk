static class ServiceChecks {
 sealed class TestLog:ILogger<Monitoring>{
  public readonly List<string> Critical=[];
  public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
  public bool IsEnabled(LogLevel level)=>true;
  public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> format){
   if(level==LogLevel.Critical)Critical.Add(format(state,error));
  }
 }
 sealed class WorkerFailure():Exception("Synthetic probe failure");
 sealed class FaultingMonitor(Db db,ILogger<Monitoring> log):Monitoring(db,log){
  protected override Task Probe(System.Net.NetworkInformation.Ping ping,Target d,ProbeSchedule schedule,long due,long lag,CancellationToken stop)
   =>throw new WorkerFailure();
 }
 public static async Task Run(){
  var db=new Db(Path.Combine(Directory.GetCurrentDirectory(),"work","qa","service-"+Guid.NewGuid()));
  var logger=new TestLog();
  using(var normal=new Monitoring(db,logger)){
   await normal.StartAsync(default);
   await normal.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
   if(normal.ExecuteTask!.IsFaulted)throw new Exception("Normal shutdown faulted");
  }
  var device=new Target(1,"192.0.2.1","Fixture",[]);
  db.Save(db.State with{Devices=[device]},new Session("Fixture","Admin",DateTime.MaxValue));
  using var service=new FaultingMonitor(db,logger);
  await service.StartAsync(default);
  try{
   await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
   throw new Exception("Hidden scheduler failure");
  }catch(WorkerFailure)when(service.ExecuteTask!.IsFaulted){}
  finally{await service.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));}
  Console.WriteLine("PASS: normal service shutdown and propagation of monitoring task failures");

  using var c=db.Open();
  var writer=new SampleWriter(db,logger,1);
  var t=Db.Time;
  await writer.Enqueue(new(1,t,null,"Request timed out",5),default);
  using var retired=new CancellationTokenSource();
  var blocked=writer.Enqueue(new(1,t,7,"",5),retired.Token).AsTask();
  retired.Cancel();
  if(blocked.IsCompleted||writer.Backlog!=2)throw new Exception("Retired worker lost queue position");
  var drain=writer.Run(default);
  await blocked.WaitAsync(TimeSpan.FromSeconds(5));
  // No more traffic and the channel remains open until the recovery is visible.
  using(var limit=new CancellationTokenSource(5000)){
   while(Interlocked.Read(ref db.Health.Persisted)<2)await Task.Delay(10,limit.Token);
  }
  writer.Complete();
  await drain.WaitAsync(TimeSpan.FromSeconds(5));
  if(writer.Backlog!=0||Readings.Events(c,t,t,[1]).Single().Z!=t)
   throw new Exception("Writer did not persist timeout then recovery");

  using(var fail=c.Cmd("create trigger fail before insert on samples begin select raise(abort,'fixture'); end"))fail.ExecuteNonQuery();
  using var recovering=new CancellationTokenSource();
  writer=new(db,logger,1);
  await writer.Enqueue(new(1,t,8,"",5),default);
  var retry=writer.Run(recovering.Token);
  using(var limit=new CancellationTokenSource(5000)){
   while(db.Fault==null)await Task.Delay(10,limit.Token);
  }
  using(var repair=c.Cmd("drop trigger fail"))repair.ExecuteNonQuery();
  writer.Complete();
  recovering.Cancel();
  await retry.WaitAsync(TimeSpan.FromSeconds(5));
  if(writer.Backlog!=0||db.Fault!=null||db.Health.Persisted!=3)throw new Exception("Final retry did not recover");

  using(var fail=c.Cmd("create trigger fail before insert on samples begin select raise(abort,'fixture'); end"))fail.ExecuteNonQuery();
  using var stop=new CancellationTokenSource();
  writer=new(db,logger,1);
  await writer.Enqueue(new(1,t,8,"",5),default);
  var failed=writer.Run(stop.Token);
  using(var limit=new CancellationTokenSource(5000)){
   while(db.Fault==null)await Task.Delay(10,limit.Token);
  }
  await writer.Enqueue(new(1,t,9,"",5),default);
  var full=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var cfg=db.State with{Devices=[device,device with{Id=2}]};
  var scheduler=DeviceScheduler.Run(()=>cfg,async (_,target,schedule,due,lag,ct)=>{
   if(target.Id==1){await full.Task.WaitAsync(ct);throw new WorkerFailure();}
   var write=writer.Enqueue(new(1,t,10,"",5),ct);
   full.SetResult();
   await write;
  },stop.Token,onFailure:_=>stop.Cancel());
  try{await scheduler.WaitAsync(TimeSpan.FromSeconds(5));throw new Exception("Worker failure hidden");}
  catch(WorkerFailure){}
  try{await failed.WaitAsync(TimeSpan.FromSeconds(5));throw new Exception("Storage failure hidden");}
  catch(Microsoft.Data.Sqlite.SqliteException){}
  if(writer.Backlog!=3||logger.Critical.Count(m=>m=="Monitoring writer stopped with 3 unsaved records")!=1)
   throw new Exception("Incorrect unsaved record count or missing critical log");
  Console.WriteLine("PASS: FIFO recovery after cancellation, failed final write surfaced and blocked producer released");
 }
}
