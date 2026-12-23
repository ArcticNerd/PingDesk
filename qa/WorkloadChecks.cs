using System.Text.Json;

static class WorkloadChecks {
 public static async Task Run(string folder){
  string exports=Path.Combine(folder,"Exports");
  long available=ExportStorage.Reserve+40;
  var storage=new ExportStorage(exports,()=>available);
  var path=storage.PathFor(Guid.NewGuid().ToString("N"));
  var second=storage.PathFor(Guid.NewGuid().ToString("N"));
  void Reject(Action action){
   try{action();throw new Exception("Export capacity was exceeded");}catch(Invalid){}
  }
  long Usage(string property)=>JsonSerializer.SerializeToElement(storage.Status()).GetProperty(property).GetInt64();
  using(var a=storage.Create(path)){
   a.Write(new byte[25]);
   using var b=storage.Create(second);
   b.Write(new byte[10]);
   Reject(()=>b.Write(new byte[6]));
   if(Usage("bytes")!=35||b.Length!=10)throw new Exception("Aggregate quota did not protect the second writer");
   available=ExportStorage.Reserve+2;
   Reject(()=>a.Write(new byte[3]));
  }
  storage.Delete(path);
  storage.Delete(second);
  if(Usage("bytes")!=0)throw new Exception("Removed exports retained charged storage");
  for(int i=0;i<16;i++)storage.BeginDownload();
  Reject(storage.BeginDownload);
  for(int i=0;i<16;i++)storage.EndDownload();
  available=ExportStorage.Reserve+100;
  using(var c=storage.Create(path))c.Write(new byte[100]);
  storage.Delete(path);
  var operatorFile=Path.Combine(exports,Guid.NewGuid().ToString("N")+".tmp");
  File.WriteAllText(operatorFile,"operator-owned");
  using(var orphan=storage.Create(path))orphan.WriteByte(1);
  var restarted=new ExportStorage(exports,()=>available);
  restarted.Prepare(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
  if(File.Exists(path)||!File.Exists(operatorFile))throw new Exception("Startup export reconciliation crossed its owned directory");
  storage=restarted;
  using(var file=storage.Create(second))file.WriteByte(1);
  File.Delete(second);
  Directory.CreateDirectory(second);
  storage.Delete(second);
  if(Usage("pending")!=1||Usage("cleanupFailures")==0)throw new Exception("Export deletion failure was hidden");
  Directory.Delete(second);
  storage.Reconcile();
  if(Usage("pending")!=0)throw new Exception("Reconciliation did not release a failed deletion");
  if(OperatingSystem.IsLinux()){
   string linked=Path.Combine(folder,"Linked exports");
   Directory.CreateDirectory(linked);
   Directory.CreateSymbolicLink(Path.Combine(linked,".pingdesk-tmp"),Path.GetDirectoryName(path)!);
   var blocked=new ExportStorage(linked,()=>available);
   blocked.Prepare(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
   Reject(blocked.CheckWritable);
  }
  string keep=Path.Combine(Path.GetDirectoryName(path)!,"untouched.txt");
  File.WriteAllText(keep,"preserve");
  using(storage.Create(path)){}
  for(int i=0;i<2;i++){
   storage=new ExportStorage(exports,()=>available);
   storage.Prepare(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
   storage.Reconcile();
   storage.CheckWritable();
   if(File.ReadAllText(keep)!="preserve")throw new Exception("Restart removed an unrelated entry");
  }
  var foreign=new ExportStorage(Path.Combine(folder,"unknown"),()=>available);
  var existing=foreign.PathFor(Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
  File.WriteAllText(existing,"preserve");
  foreign.Prepare(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
  Reject(foreign.CheckWritable);
  if(File.ReadAllText(existing)!="preserve")throw new Exception("Adopted an unmarked scratch directory");
  var db=new Db(folder);
  var target=new Target(1,"192.0.2.1","Error workload",[]);
  var cfg=db.Save(db.State with{Devices=[target]},new("qa","Admin",DateTime.MaxValue));
  using(var errorDb=db.Open()){
   using(var seed=errorDb.Cmd("with recursive x(n) as(select 1 union all select n+1 from x where n<50000) insert into samples select 1,n,case when n=1 then 1 end,case when n=1 then '' else $reason end,1,n,0 from x",("$reason",Sample.LocalError)))
    seed.ExecuteNonQuery();
   using var errors=new CancellationTokenSource();
   int checks=0;
   var handle=errorDb.Handle!;
   SQLitePCL.raw.sqlite3_progress_handler(handle,1000,_=>{
    if(++checks==30)errors.Cancel();
    return 0;
   },null);
   try{
    Readings.Read(errorDb,cfg,target,1,50000,10,false,errors.Token);
    throw new Exception("One reply followed by check errors bypassed cancellation");
   }catch(OperationCanceledException){}
   finally{SQLitePCL.raw.sqlite3_progress_handler(handle,0,null,null);}
  }
  using var cancel=new CancellationTokenSource();
  var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var reader=Task.Run(async ()=>await HistoryWork.Run(db,cancel.Token,TimeSpan.FromSeconds(30),(c,ct)=>{
   using var cmd=c.Cmd("with recursive x(n) as(select 0 union all select n+1 from x where n<1000000000) select sum(n) from x");
   started.SetResult();
   return cmd.ExecuteScalar();
  }));
  await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
  cancel.Cancel();
  try{await reader.WaitAsync(TimeSpan.FromSeconds(5));throw new Exception("SQLite reader ignored request cancellation");}
  catch(OperationCanceledException){}
  var status=JsonSerializer.SerializeToElement(HistoryWork.Status());
  if(status.GetProperty("active").GetInt64()!=0||status.GetProperty("cancelled").GetInt64()==0)
   throw new Exception("Cancelled reader retained its permit or was not reported");
  using var verify=db.Open();
  using var verifyCommand=verify.Cmd("pragma integrity_check");
  if(verifyCommand.ExecuteScalar() is not "ok")throw new Exception("Cancellation damaged the SQLite store");
  Console.WriteLine("PASS: aggregate export capacity and reserve, safe orphan cleanup, deletion retries and SQLite read cancellation");
 }
}
