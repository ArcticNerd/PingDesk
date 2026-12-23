using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

static class BackupFaultChecks {
 // Opt-in. Observe actual staged bytes before injecting a scheduler failure.
 public static async Task Run(){
  if(DateTime.Now.Hour<2)throw new InvalidOperationException("Run after 02:00 local time when scheduled copying is eligible.");
  var folder=Directory.CreateTempSubdirectory("PingDesk-stop-check-");
  try{
   var db=new Db(folder.FullName);
   db.Save(db.State with{Devices=[new Target(1,"127.0.0.1","probe",[])]},new("Admin","Admin",DateTime.MaxValue));
   using(var c=db.Open()){
    using var q=c.Cmd("create table filler as select zeroblob(96*1024*1024) as content");
    q.ExecuteNonQuery();
   }
   using var monitor=new TestMonitor(db);
   await monitor.StartAsync(default);
   try{
    await monitor.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));
    throw new Exception("Missing scheduler fault");
   }catch(SyntheticFault){
    if(monitor.Watch.ElapsedMilliseconds>5000)throw new Exception("Backup delayed service fault");
   }finally{await monitor.StopAsync(default);}
   if(Directory.GetFiles(Path.Combine(folder.FullName,"Backups")).Length!=0)throw new Exception("Left partial or published copy");
   using var dbRead=db.Open();
   using var test=dbRead.Cmd("pragma integrity_check");
   if((string?)test.ExecuteScalar()!="ok")throw new Exception("Integrity check failed");
   Console.WriteLine($"PASS: backup interrupted during scheduler fault, no staged files, integrity ok, shutdown and integrity check in {monitor.Watch.ElapsedMilliseconds} ms");
  }finally{SqliteConnection.ClearAllPools();folder.Delete(true);}
 }
 sealed class SyntheticFault:Exception;
 sealed class TestMonitor:Monitoring {
  readonly string path;
  public readonly System.Diagnostics.Stopwatch Watch=new();
  public TestMonitor(Db db):base(db,NullLogger<Monitoring>.Instance){path=Path.Combine(db.Folder,"Backups");}
  protected override async Task Probe(System.Net.NetworkInformation.Ping p,Target d,ProbeSchedule schedule,long due,long lag,CancellationToken token){
   while(!Directory.Exists(path)||!Directory.GetFiles(path,"*.partial").Any(f=>new FileInfo(f).Length>0))
    await Task.Delay(1,token);
   Watch.Start();
   throw new SyntheticFault();
  }
 }
}
