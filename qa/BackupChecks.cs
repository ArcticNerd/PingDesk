using Microsoft.Data.Sqlite;
using System.Text.Json;

static class BackupChecks {
 public static void Run(string folder){
  CheckPolicyCopies();
  RotationChecks.Run();
  // The Windows mount in WSL does not support renameat2(RENAME_NOREPLACE).
  var dest=Directory.CreateTempSubdirectory("PingDesk-backup-");
  try{
   Check(new Db(folder),dest.FullName);
   CheckRestore(dest.FullName);
  }
  finally{
   SqliteConnection.ClearAllPools();
   dest.Delete(recursive:true);
  }
 }
 static void Check(Db db,string folder){
  string Copy(string name,string sql="",string? json=null){
   var path=db.Backup(Path.Combine(folder,name+".db"));
   using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
   c.Open();
   if(sql!=""){using var edit=c.Cmd(sql);edit.ExecuteNonQuery();}
   if(json!=null){using var add=c.Cmd("insert into config values(1,$j)",("$j",json));add.ExecuteNonQuery();}
   return path;
  }
  List<string> failures=[];
  void Reject(string name,Func<object> check){
   try{check();failures.Add(name+" accepted");}catch(Invalid){}
   catch(Exception e){failures.Add(name+" threw "+e.GetType().Name+" instead of a recovery diagnostic");}
  }
  if(Db.InspectBackup(Copy("empty")).Schema!=Db.SchemaVersion)throw new Exception("Empty backup");
  var valid=db.State with{NextId=2,Devices=[new(1,"192.0.2.1","One",[])]};
  string json=JsonSerializer.Serialize(valid,Db.Json);
  if(Db.InspectBackup(Copy("current",json:json)).Schema!=Db.SchemaVersion)throw new Exception("Current settings");
  foreach(int version in new[]{0,121}){
   string layout="drop table pingdesk_backup;drop table pingdesk_build;drop table policies;pragma user_version="+version+";";
   if(version==0)layout+=@"drop table samples;drop table incidents;drop table ledger;drop table clock_events;
    create table samples(id integer,t integer,r real,reason text,step integer,primary key(id,t));
    create table incidents(id integer,a integer,z integer,last integer,reason text,lost integer,ended integer);";
   var path=Copy("legacy-"+version,layout,json);
   var full=Db.InspectBackup(path);
   if(full.Schema!=version||full.Verification!="compatible-for-upgrade")throw new Exception("Legacy schema "+version);
   var minimal=Copy("minimal-"+version,layout+"drop table users;drop table config;");
   var partial=Db.InspectBackup(minimal);
   if(partial.Schema!=version||partial.Verification!="structural-only")throw new Exception("Minimal legacy schema "+version);
   var malformed=Copy("malformed-"+version,layout,"{");
   Reject("Malformed schema "+version+" JSON",()=>Db.InspectBackup(malformed));
  }
  Console.WriteLine("PASS: empty and configured current backups and unmarked schemas 0 and 121");
  var duplicate=valid with{Devices=[valid.Devices[0],new(1,"192.0.2.2","Two",[])]};
  var bad=Copy("bad-json",json:"{");
  var ids=Copy("duplicate",json:JsonSerializer.Serialize(duplicate,Db.Json));
  var users=Copy("missing-users","drop table users");
  var config=Copy("missing-config","drop table config");
  Reject("Malformed JSON",()=>Db.InspectBackup(bad));
  Reject("Duplicate device ID",()=>Db.InspectBackup(ids));
  Reject("Missing users",()=>Db.InspectBackup(users));
  Reject("Missing config",()=>Db.InspectBackup(config));

  // Run the same damaged copy through inspection and startup. Opening a copy
  // must not repair a missing table, reset settings, or stamp its build.
  void RejectStore(string name,string sql,string? settings=null){
   string path=Copy(name,sql,settings);
   var restore=Directory.CreateDirectory(Path.Combine(folder,name+"-restore"));
   string database=Path.Combine(restore.FullName,"PingDesk.db");
   File.Copy(path,database);
   var before=File.ReadAllBytes(database);
   Reject(name+" inspection",()=>Db.InspectBackup(path));
   Reject(name+" startup",()=>new Db(restore.FullName));
   SqliteConnection.ClearAllPools();
   if(!before.SequenceEqual(File.ReadAllBytes(database)))failures.Add(name+" startup changed the main database");
   restore.Delete(recursive:true);
  }
  RejectStore("null-safe","update ledger set safe=null");
  RejectStore("text-high","update ledger set high='invalid'");
  RejectStore("extra-ledger-row","insert into ledger values(2,0,0)");
  RejectStore("ledger-below-sample","insert into samples values(1,1,5,'',5,1,null)",json);
  RejectStore("exhausted-ledger","update ledger set high=9223372036854775807");
  RejectStore("missing-incident-index","drop index ongoing");
  RejectStore("wrong-incident-index","drop index ongoing;create unique index ongoing on incidents(id) where z is not null");
  RejectStore("sample-key","create table unkeyed as select * from samples;drop table samples;alter table unkeyed rename to samples");
  RejectStore("dropped-users","drop table users",json);
  RejectStore("dropped-config","drop table config");
  RejectStore("lost-settings","insert into samples values(1,1,5,'',5,1,null);update ledger set high=1");
  RejectStore("lost-empty-settings","insert into audit values(1,'fixture','Configuration 2, 0 devices')");
  RejectStore("malformed-account","insert into users values('fixture','Admin',x'00',x'00')");
  RejectStore("case-sensitive-account-key","drop table users;create table users(name text primary key,role text,salt blob,hash blob)");
  RejectStore("build-columns","alter table pingdesk_build add column extra text not null default ''");
  RejectStore("build-key","create table unkeyed as select * from pingdesk_build;drop table pingdesk_build;alter table unkeyed rename to pingdesk_build");
  RejectStore("backup-columns","alter table pingdesk_backup add column extra text not null default ''");
  RejectStore("gaps-columns","alter table monitoring_gaps drop column reason",json);
  RejectStore("activity-columns","alter table device_activity drop column manual",json);
  RejectStore("activity-generated-key","drop table device_activity;create table device_activity(seq int primary key,id integer,t integer,actor text,note text,manual integer)",json);
  RejectStore("audit-columns","alter table audit drop column note",json);
  RejectStore("audit-view","drop table audit;create view audit as select 0 as t,'' as actor,'' as note",json);
  RejectStore("pending-removal-key","create table unkeyed as select * from pending_removals;drop table pending_removals;alter table unkeyed rename to pending_removals");
  RejectStore("invalid-base-interval","",JsonSerializer.Serialize(valid with{Interval=0,Limits=new(Interval:5)},Db.Json));
  RejectStore("invalid-base-limit","",JsonSerializer.Serialize(valid with{Limit=0,Limits=new(Warn:100)},Db.Json));
  RejectStore("id-counter","",JsonSerializer.Serialize(valid with{NextId=1},Db.Json));
  RejectStore("historical-id-counter","insert into samples values(2,1,5,'',5,1,null);update ledger set high=1",json);

  using var source=db.Open();
  using(var corrupt=source.Cmd("insert into config values(1,'{')"))corrupt.ExecuteNonQuery();
  using var versionCheck=source.Cmd("pragma data_version");
  var before=versionCheck.ExecuteScalar();
  string target=Path.Combine(folder,"rejected.db");
  Reject("Malformed source",()=>db.Backup(target));
  if(File.Exists(target)||Directory.EnumerateFiles(folder,"*.partial*").Any())failures.Add("Rejected backup published or staged");
  if(!Equals(before,versionCheck.ExecuteScalar()))failures.Add("Source changed");
  if(failures.Count>0)throw new Exception(string.Join("; ",failures));
  Console.WriteLine("PASS: invalid configurations and missing tables rejected without publication or source changes");
 }
 public static void CheckPolicyCopies(){
  var root=Directory.CreateTempSubdirectory("PingDesk-policy-copy-");
  try{
   var db=new Db(Path.Combine(root.FullName,"source"));
   var actor=new Session("Fixture","Admin",DateTime.MaxValue);
   var first=db.Save(db.State with{Devices=[new(1,"192.0.2.1","Fixture",[])],Limit=50},actor);
   long t=Db.Time;
   db.Append([new(1,t-5,60,"",5)]);
   db.Save(first with{Limit=100},actor);
   db.Append([new(1,t,60,"",5)]);

   var when=new DateTimeOffset(new DateTime(2025,1,8,12,0,0,DateTimeKind.Local));
   db.AutomaticBackup(when);
   string backups=Path.Combine(db.Folder,"Backups");
   var prior=new[]{"Daily.db","Weekly.db"}.ToDictionary(name=>Path.Combine(backups,name),name=>File.ReadAllBytes(Path.Combine(backups,name)));
   string copy=Path.Combine(root.FullName,"PingDesk.db");
   File.Copy(Path.Combine(backups,"Daily.db"),copy);
   using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=copy,Pooling=false}.ToString())){
    c.Open();
    var limits=first.Policy(first.Devices[0]);
    string Serialize(Limits p)=>JsonSerializer.Serialize(p,Db.Json);
    foreach(var json in new[]{"{","null","{}",Serialize(limits with{Warn=limits.Critical}),Serialize(limits with{LossCritical=101}),
                              Serialize(limits with{Interval=0}),Serialize(limits with{Consecutive=0}),Serialize(limits with{Consecutive=101})}){
     using var edit=c.Cmd("update policies set limits_json=$j where first_seq=1",("$j",json));
     if(edit.ExecuteNonQuery()!=1)throw new Exception("Expected one older policy");
     try{Db.InspectBackup(copy);throw new Exception("Invalid historical thresholds accepted");}
     catch(Invalid e)when(e.Message.Contains("historical threshold policy")){}
    }
    // A valid schema 122 policy written before v1.3.4 has no consecutive field.
    using var old=c.Cmd("update policies set limits_json=json_remove($j,'$.consecutive') where first_seq=1",("$j",Serialize(limits)));
    old.ExecuteNonQuery();
   }
   if(Db.InspectBackup(copy).Verification!="compatible-policy-checked")throw new Exception("Pre-v1.3.4 policy rejected");
   var restored=new Db(root.FullName,requireExisting:true);
   using(var read=restored.Open()){
    var history=new PolicyHistory(read,restored.State,restored.State.Devices[0],false);
    if(history.At(1).Classify(60,"")!="High latency"||history.At(2).Classify(60,"")!="Success")
     throw new Exception("Restored history lost its threshold change");
    using var csv=new StringWriter();
    Readings.WriteRaw(csv,read,restored.State,restored.State.Devices,t-5,t,"",0,false,default,ExportTime.Utc);
    if(!csv.ToString().Contains("\"High latency\",1,Historical")||!csv.ToString().Contains("\"Success\",2,Historical"))
     throw new Exception("Restored CSV lost historical evidence");
   }
   using(var c=db.Open()){
    using var edit=c.Cmd("update policies set limits_json='{' where first_seq=1");
    edit.ExecuteNonQuery();
   }
   try{db.AutomaticBackup(when.AddDays(7));throw new Exception("Damaged policy published");}
   catch(AggregateException e)when(e.InnerExceptions.Count==2&&e.InnerExceptions.All(x=>x.InnerException is Invalid)){}
   if(db.BackupError?.Contains("historical threshold policy")!=true||Directory.EnumerateFiles(backups,"*.partial*").Any()||
      prior.Any(entry=>!entry.Value.SequenceEqual(File.ReadAllBytes(entry.Key))))
    throw new Exception("Policy verification failed without a diagnostic or changed the previous backups");
   Console.WriteLine("PASS: historical policy validation, legacy limits, restored history and CSV, protected daily and weekly slots");
  }finally{
   SqliteConnection.ClearAllPools();
   root.Delete(recursive:true);
  }
 }
 static void CheckRestore(string folder){
  string missing=Path.Combine(folder,"missing");
  try{_ = new Db(missing,requireExisting:true);throw new Exception("Missing installed database accepted");}catch(Invalid){}
  if(Directory.Exists(missing))throw new Exception("Missing installed data path was created");
  string placeholder=Directory.CreateDirectory(Path.Combine(folder,"placeholder")).FullName;
  string database=Path.Combine(placeholder,"PingDesk.db");
  File.WriteAllBytes(database,[]);
  try{_ = new Db(placeholder,requireExisting:true);throw new Exception("Empty installed database accepted");}catch(Invalid){}
  if(new FileInfo(database).Length!=0)throw new Exception("Empty installed database was initialized");

  var source=new Db(Path.Combine(folder,"source"));
  _=new Db(source.Folder,requireExisting:true);
  var actor=new Session("fixture","Admin",DateTime.MaxValue);
  string password=Guid.NewGuid().ToString("N");
  var setup=new DefaultHttpContext();
  setup.Connection.RemoteIpAddress=System.Net.IPAddress.Loopback;
  _=new Accounts(source).Login(setup,new(actor.Name,actor.Role,password),true);
  if(!setup.Response.Headers.ContainsKey("Set-Cookie"))throw new Exception("Fixture account setup failed");
  source=new Db(source.Folder,requireExisting:true);
  if(source.State.Devices.Length!=0||new Accounts(source).Empty())throw new Exception("Unconfigured installation lost its account");
  var saved=source.Save(source.State with{Devices=[new(1,"192.0.2.1","One",[])]},actor);
  long at=Db.Time;
  source.Append([new(1,at-5,4,"",5),new(1,at,7,"",5)]);
  foreach(int version in new[]{0,121,Db.SchemaVersion}){
   string fixture=source.Backup(Path.Combine(folder,"populated-"+version+".db"));
   if(version!=Db.SchemaVersion){
    using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=fixture,Pooling=false}.ToString());
    c.Open();
    using var old=c.Cmd("drop table pingdesk_backup;drop table pingdesk_build;drop table policies;pragma user_version="+version);
    old.ExecuteNonQuery();
    if(version==0){
     using var rebuild=c.Cmd(@"alter table samples rename to current_samples;
      create table samples(id integer,t integer,r real,reason text,step integer,primary key(id,t)) without rowid;
      insert into samples select id,t,r,reason,step from current_samples;drop table current_samples;
      alter table incidents rename to current_incidents;
      create table incidents(id integer,a integer,z integer,last integer,reason text,lost integer,ended integer,primary key(id,a)) without rowid;
      insert into incidents select id,a,z,last,reason,lost,ended from current_incidents;drop table current_incidents;
      create index ongoing on incidents(id) where z is null and ended is null;
      drop table ledger;drop table clock_events;");
     rebuild.ExecuteNonQuery();
    }
   }
   var original=File.ReadAllBytes(fixture);
   if(Db.InspectBackup(fixture).Schema!=version)throw new Exception($"Populated schema {version} inspection");
   string restore=Directory.CreateDirectory(Path.Combine(folder,"populated-restore-"+version)).FullName;
   File.Copy(fixture,Path.Combine(restore,"PingDesk.db"));
   _=new Db(restore,requireExisting:true);
   var reopened=new Db(restore,requireExisting:true);
   if(reopened.State.NextId!=saved.NextId||reopened.State.Devices.Single().Name!="One")throw new Exception($"Schema {version} configuration lost");
   var context=new DefaultHttpContext();
   context.Connection.RemoteIpAddress=System.Net.IPAddress.Loopback;
   _=new Accounts(reopened).Login(context,new(actor.Name,actor.Role,password),false);
   if(!context.Response.Headers.ContainsKey("Set-Cookie"))throw new Exception($"Schema {version} account lost");
   var appended=new Sample(1,at,9,"",5);
   reopened.Append([appended]);
   using var read=reopened.Open();
   using var rows=read.Cmd("select group_concat(seq||':'||cast(r as integer),',') from (select seq,r from samples order by seq)");
   if(Db.VersionOf(read)!=Db.SchemaVersion||appended.Sequence!=3||(string?)rows.ExecuteScalar()!="1:4,2:7,3:9")
    throw new Exception($"Schema {version} readings were lost or the next sequence was reused");
   reopened.Save(reopened.State with{Devices=[reopened.State.Devices[0] with{Name="Renamed",Paused=true}]},actor);
   using var settingsWrites=read.Cmd(@"select (select count(*) from monitoring_gaps where id=1 and z is null and reason='Paused')=1
    and (select count(*) from device_activity where id=1 and manual=0)=2
    and (select count(*) from audit where note like 'Configuration %')=2");
   if((long)settingsWrites.ExecuteScalar()! !=1)throw new Exception($"Schema {version} settings changes were not recorded");
   if(!original.SequenceEqual(File.ReadAllBytes(fixture)))throw new Exception($"Schema {version} original recovery fixture changed");
  }
  Console.WriteLine("PASS: required installed database and schemas 0, 121 and 122 restored, reopened, retained accounts and appended sequence 3");
 }
}
