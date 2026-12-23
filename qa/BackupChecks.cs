using Microsoft.Data.Sqlite;
using System.Text.Json;

static class BackupChecks {
 public static void Run(string folder){
  RotationChecks.Run();
  // The Windows mount in WSL does not support renameat2(RENAME_NOREPLACE).
  var dest=Directory.CreateTempSubdirectory("PingDesk-backup-");
  try{Check(new Db(folder),dest.FullName);}
  finally{
   foreach(var file in dest.EnumerateFiles())file.Delete();
   dest.Delete();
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
   if(Db.InspectBackup(path).Schema!=version)throw new Exception("Legacy schema "+version);
   var minimal=Copy("minimal-"+version,layout+"drop table users;drop table config;");
   if(Db.InspectBackup(minimal).Schema!=version)throw new Exception("Minimal legacy schema "+version);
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
}
