using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;

static class RotationChecks {
 public static void Run(){
  var dir=Directory.CreateTempSubdirectory("PingDesk-rotation-");
  try{Check(dir.FullName);}
  finally{
   SqliteConnection.ClearAllPools();
   dir.Delete(true);
  }
 }
 static void Check(string folder){
  var admin=new Session("tester","Admin",DateTime.MaxValue);
  var operatorUser=admin with{Role="Operator"};
  var db=new Db(folder);
  var first=new DateTimeOffset(new DateTime(2025,1,8,2,0,0,DateTimeKind.Local)); // Wednesday
  var backups=Path.Combine(folder,"Backups");
  string FileAt(string name)=>Path.Combine(backups,name);
  var daily=FileAt("Daily.db");
  var weekly=FileAt("Weekly.db");
  if(!db.State.AutomaticBackupsEnabled)throw new Exception("Automatic backup default is disabled");
  db.AutomaticBackup(first);
  if(Directory.Exists(backups))throw new Exception("Backed up an empty monitoring configuration");
  db.Save(db.State with{Devices=[new(1,"192.0.2.1","Fixture",[])]},admin);
  db.AutomaticBackup(first.AddSeconds(-1));
  if(Directory.Exists(backups))throw new Exception("Backup before 02:00");

  Directory.CreateDirectory(backups);
  var manual=db.Backup(FileAt("Daily-20250101.db"));
  var upgrade=db.Backup(FileAt("Daily-20250102.db"),"upgrade");
  var legacy=db.Backup(FileAt("Daily-20250103.db"),"daily");
  using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=legacy,Pooling=false}.ToString())){
   c.Open();
   using var stamp=c.Cmd("update pingdesk_backup set created_utc=$t",("$t",first.AddDays(-5).ToUnixTimeSeconds()));
   stamp.ExecuteNonQuery();
  }
  var unrelated=FileAt("Daily-20250104.db");
  File.WriteAllText(unrelated,"unrelated");
  var oldBackups=new[]{manual,upgrade,legacy,unrelated}.ToDictionary(path=>path,File.ReadAllBytes);
  if(db.LatestBackup()!=null||db.LatestWeeklyBackup()!=null)throw new Exception("Unrelated backup reported as rolling");

  // A midweek launch catches up once. Later runs replace the weekly file on
  // the first eligible local day even if Monday was missed.
  DateTimeOffset weeklyRun=first;
  foreach(int day in new[]{0,1,2,3,4,5,6,7,8,9,10,11,13,14,15,16,17,18}){
   var now=first.AddDays(day);
   if(day is 5 or 13)weeklyRun=now;
   var config=db.Save(db.State,admin);
   db.AutomaticBackup(now);
   if(db.LastAutomaticCopy is not {CopyMs:>=0,VerifyMs:>=0})throw new Exception("Automatic copy timing missing");
   AssertStamp(daily,"daily",now);
   AssertStamp(weekly,"weekly",weeklyRun);
   if(ReadRevision(daily)!=config.Revision)throw new Exception("Daily backup did not capture current configuration");
   if(day is 0 or 5 or 13 && ReadRevision(weekly)!=config.Revision)throw new Exception("Weekly backup did not capture current configuration");
  }
  if(db.LatestBackup()!="Daily.db"||db.LatestWeeklyBackup()!="Weekly.db")throw new Exception("Rolling copies missing from health");
  if(Directory.GetFiles(backups).Length!=oldBackups.Count+2||
    oldBackups.Any(entry=>!entry.Value.SequenceEqual(File.ReadAllBytes(entry.Key))))
   throw new Exception("Legacy or unrelated files changed, or more than two rolling copies");
  var last=first.AddDays(18);
  var previousDaily=File.ReadAllBytes(daily);
  var previousWeekly=File.ReadAllBytes(weekly);
  db=new Db(folder);
  db.AutomaticBackup(last.AddHours(10));
  AssertPrevious();

  RejectChange(db.State with{AutomaticBackups=false});
  db.Save(db.State with{AutomaticBackups=false},admin);
  db=new Db(folder);
  if(db.State.AutomaticBackupsEnabled)throw new Exception("Disabled setting did not survive reopening");
  var omitted=JsonSerializer.SerializeToNode(db.State,Db.Json)!.AsObject();
  omitted.Remove("automaticBackups");
  db.Save(omitted.Deserialize<Config>(Db.Json)!,operatorUser);
  db.Save(db.State with{AutomaticBackups=null},admin);
  if(db.State.AutomaticBackups!=false)throw new Exception("Omitted or null setting changed the stored value");
  RejectChange(db.State with{AutomaticBackups=true});
  var next=last.AddDays(1); // Monday
  db.AutomaticBackup(next);
  AssertPrevious();
  db.Save(db.State with{AutomaticBackups=true},admin);

  // An invalid new snapshot must leave both previously verified files intact.
  using(var source=db.Open()){
   using(var corrupt=source.Cmd("insert or replace into config values(1,'{')"))corrupt.ExecuteNonQuery();
   ExpectFailure(next,"Daily backup failed.","Weekly backup failed.");
   AssertPrevious();
   if(Directory.EnumerateFiles(backups,"*.partial*").Any())throw new Exception("Failed backup left a staging file");
   using var repair=source.Cmd("insert or replace into config values(1,$v)",("$v",JsonSerializer.Serialize(db.State,Db.Json)));
   repair.ExecuteNonQuery();
  }
  db.AutomaticBackup(next);
  AssertStamp(daily,"daily",next);
  AssertStamp(weekly,"weekly",next);
  if(db.BackupError!=null)throw new Exception("Backup error survived successful retry");

  // A collision at either destination is preserved and does not block the
  // other rolling copy. A sidecar is a collision even without a database.
  var collisionDay=next.AddDays(7);
  File.Move(daily,FileAt("Saved.db"));
  db.Backup(daily);
  var collision=File.ReadAllBytes(daily);
  ExpectFailure(collisionDay,"Daily backup destination is occupied.");
  AssertStamp(weekly,"weekly",collisionDay);
  if(db.LatestBackup()!=null||!collision.SequenceEqual(File.ReadAllBytes(daily)))throw new Exception("Manual backup collision changed");
  File.Delete(daily);
  File.WriteAllText(daily+"-wal","unrelated sidecar");
  ExpectFailure(collisionDay,"Daily backup destination is occupied.");
  if(File.Exists(daily)||File.ReadAllText(daily+"-wal")!="unrelated sidecar")throw new Exception("Sidecar collision changed");
  File.Delete(daily+"-wal");
  db.AutomaticBackup(collisionDay);
  AssertStamp(daily,"daily",collisionDay);
  if(db.BackupError!=null)throw new Exception("Collision error survived successful retry");
  Edit(daily,"update ledger set safe=NULL");
  Edit(weekly,"update pingdesk_backup set created_utc=2147483647");
  if(db.LatestBackup()!=null||db.LatestWeeklyBackup()!=null)throw new Exception("Health reported files that changed since verification");
  var damagedDaily=File.ReadAllBytes(daily);
  var futureWeekly=File.ReadAllBytes(weekly);
  ExpectFailure(collisionDay.AddHours(1),"Daily backup destination is occupied.","Weekly backup is dated in the future.");
  if(db.LatestBackup()!=null||db.LatestWeeklyBackup()!=null||
    !damagedDaily.SequenceEqual(File.ReadAllBytes(daily))||!futureWeekly.SequenceEqual(File.ReadAllBytes(weekly)))
   throw new Exception("A damaged or future rolling backup was reported or overwritten");
  File.Move(daily,FileAt("Damaged.db"));
  if(OperatingSystem.IsLinux()){
   var command=new System.Diagnostics.ProcessStartInfo("mkfifo"){UseShellExecute=false};
   command.ArgumentList.Add(daily);
   using var fifo=System.Diagnostics.Process.Start(command)!;
   if(!fifo.WaitForExit(5000)||fifo.ExitCode!=0)throw new Exception("Could not create disposable backup pipe");
  }else File.WriteAllBytes(daily,[]);
  var special=Task.Run(()=>{
   if(db.LatestBackup()!=null)throw new Exception("Health reported an empty or special file");
   ExpectFailure(collisionDay,"Daily backup destination is occupied.","Weekly backup is dated in the future.");
  });
  special.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
  if(!File.Exists(daily))throw new Exception("The empty or special file was removed");
  Console.WriteLine("PASS: daily and weekly backup periods, restart and disable controls, legacy preservation, collisions and verified replacement failure");

  void RejectChange(Config config){
   try{db.Save(config,operatorUser);throw new Exception("Operator changed automatic backup settings");}
   catch(Invalid e)when(e.Message.Contains("Only an administrator")){}
  }
  void AssertPrevious(){
   if(!previousDaily.SequenceEqual(File.ReadAllBytes(daily))||!previousWeekly.SequenceEqual(File.ReadAllBytes(weekly)))
    throw new Exception("Prior rolling copy changed without a verified replacement");
  }
  void ExpectFailure(DateTimeOffset now,params string[] errors){
   try{db.AutomaticBackup(now);throw new Exception("Backup failure was silent");}
   catch(AggregateException)when(db.BackupError is string error&&errors.All(error.Contains)){}
  }
 }
 static void Edit(string path,string sql){
  using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString())){
   c.Open();
   using var q=c.Cmd(sql);
   q.ExecuteNonQuery();
  }
  File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddMinutes(-1));
 }
 static void AssertStamp(string path,string kind,DateTimeOffset expected){
  var stamp=Db.InspectBackup(path);
  if(stamp.Kind!=kind||stamp.CreatedUtc!=expected.ToUnixTimeSeconds())
   throw new Exception($"Unexpected {kind} backup stamp at {expected:O}");
 }
 static int ReadRevision(string path){
  using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
  c.Open();
  using var q=c.Cmd("select json from config where id=1");
  return JsonSerializer.Deserialize<Config>((string)q.ExecuteScalar()!,Db.Json)!.Revision;
 }
}
