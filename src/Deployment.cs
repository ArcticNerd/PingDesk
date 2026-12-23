using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

// The installer owns the service configuration. This process runs as the data
// owner on Linux. No paths or commands are taken from the recovery record.
sealed class Deployment(string data){
 string FileAt(string name)=>Path.Combine(data,name);
 string Pending=>FileAt("update.pending");
 string Work(string id)=>FileAt("Upgrade-"+Guid.ParseExact(id,"N").ToString("N"));
 string Backup(string id)=>Path.Combine(data,"Backups",$"Before-{Db.SchemaVersion}-{id}.db");
 public string Accepted(string id)=>Path.Combine(Work(id),"accepted");
 public string? PendingId()=>File.Exists(Pending)?Guid.ParseExact(File.ReadAllText(Pending),"N").ToString("N"):null;
 static readonly string[] parts=["PingDesk.db-wal","PingDesk.db-shm","PingDesk.db-journal","PingDesk.db"];
 static readonly string[] certificates=["server.pfx","server.cer"];
 static X509Certificate2 Certificate(string path)=>X509CertificateLoader.LoadPkcs12FromFile(path,"",X509KeyStorageFlags.EphemeralKeySet);
 public void Preflight(bool https,bool existing){
  if(PendingId()!=null)throw new Invalid("Unfinished upgrade. Recover with the matching installer first.");
  foreach(var name in parts.Concat(certificates).Append("Backups").Append("service.lock").Append("update.pending")){
   var item=FileAt(name);
   if(name!="Backups"&&Directory.Exists(item))throw new Invalid("Expected a file, found a directory: "+item);
   if((File.Exists(item)||Directory.Exists(item))&&File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
    throw new Invalid("Check the linked data path: "+item);
  }
  if(https&&File.Exists(FileAt("server.pfx"))){
   using var cert=Certificate(FileAt("server.pfx"));
   if(!cert.HasPrivateKey||cert.NotAfter<=DateTime.Now||cert.NotBefore>DateTime.Now)
    throw new Invalid("Check the server certificate validity and private key.");
  }
  if(https&&!File.Exists(FileAt("server.pfx"))&&File.Exists(FileAt("server.cer")))
   throw new Invalid("Missing server.pfx. Preserve or repair the existing certificate pair first.");
  string path=FileAt("PingDesk.db");
  long required=1L<<30;
  if(File.Exists(path)){
   using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
   c.Open();
   long v=Db.VersionOf(c);Db.ValidateLayout(c,v);
   using var size=c.Cmd("select page_size*page_count from pragma_page_size(),pragma_page_count()");
   required+=checked((long)size.ExecuteScalar()!*(v==0?5:3));
   using var conf=c.Cmd("select json from config where id=1");
   if(conf.ExecuteScalar() is string json){
    var cfg=JsonSerializer.Deserialize<Config>(json,Db.Json)??throw new Invalid("Unreadable configuration.");
    cfg.ValidatePolicies();
   }
   using var users=c.Cmd("select name,role,salt,hash from users limit 0");users.ExecuteNonQuery();
  }else if(existing||parts.Any(x=>File.Exists(FileAt(x))))throw new Invalid("Existing database missing. Check the data path before updating.");
  var drive=new DriveInfo(OperatingSystem.IsLinux()?data:Path.GetPathRoot(data)!);
  if(drive.AvailableFreeSpace<required)throw new IOException($"Upgrade requires {required:N0} free bytes including recovery space.");
  foreach(string folder in new[]{data,Directory.CreateDirectory(FileAt("Backups")).FullName}){
   using var probe=new FileStream(Path.Combine(folder,Path.GetRandomFileName()),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
   probe.WriteByte(1);probe.Flush(true);
  }
 }
 static void Mark(string path,string content){
  using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
  stream.Write(System.Text.Encoding.UTF8.GetBytes(content));stream.Flush(true);
 }
 public void Prepare(string id,bool https,bool existing){
  Preflight(https,existing);
  var work=Work(id);
  if(Directory.Exists(work))throw new Invalid("Upgrade identifier already in use.");
  Directory.CreateDirectory(work);
  if(File.Exists(FileAt("PingDesk.db"))){
   var snapshot=new Db(data,true).Backup(Backup(id),"upgrade");
   Console.WriteLine("Verified recovery database: "+snapshot);
  }else Mark(Path.Combine(work,"fresh"),"");
  foreach(string file in certificates)if(!File.Exists(FileAt(file)))Mark(Path.Combine(work,"absent-"+file),"");
  var marker=Path.Combine(work,"pending");
  Mark(marker,id);File.Move(marker,Pending);
  // The verified snapshot covers both same-schema and schema-changing upgrades.
  _=new Db(data,prepared:true);
 }
 public void Restore(string id){
  string work=Work(id);
  string database=FileAt("PingDesk.db");
  string restored=Path.Combine(work,"restored");
  bool fresh=File.Exists(Path.Combine(work,"fresh"));
  if(File.Exists(Accepted(id)))throw new Invalid("Already committed. Never restore automatically after accepting user writes.");
  var pending=PendingId();
  if(pending==null){
   // Recovery may be resuming after the previous service already ran. Its
   // legitimate new rows must survive. Require the matching restored store.
   if(File.Exists(restored)){
    if(File.ReadAllText(restored)!=id)throw new Invalid("Recovery marker mismatch.");
    if(fresh){
     if(parts.Any(p=>File.Exists(FileAt(p))))throw new Invalid("Unexpected data after first-install recovery.");
    }else if(!File.Exists(database)||Db.InspectBackup(database)!=Db.InspectBackup(Backup(id)))
     throw new Invalid("Restored database missing or incompatible. Check recovery before starting the previous service.");
   }
   return; // No pending or restored marker also occurs before preparation.
  }
  if(pending!=id||!Directory.Exists(work))throw new Invalid("Recovery record mismatch. Preserve the data directory.");
  if(File.Exists(Path.Combine(work,"PingDesk.db"))&&parts.Any(p=>p!="PingDesk.db"&&File.Exists(FileAt(p))))
   throw new Invalid("Unexpected SQLite sidecars after moving the candidate. Preserve both generations.");
  // Each update has a private recovery directory. Rebuild only its disposable
  // staging copy on retry, leaving the snapshot and failed candidate untouched.
  var replacement=Path.Combine(work,"restore-database.partial");
  if(!fresh){
   if(!File.Exists(Backup(id)))throw new Invalid("Missing recovery snapshot. Preserve the data and recovery directory.");
   File.Delete(replacement);
   File.Copy(Backup(id),replacement);
   var info=Db.InspectBackup(replacement);
   if(info.Kind!="upgrade")throw new Invalid("Invalid recovery snapshot.");
  }
  // Preserve even a partially migrated database. Moving sidecars before
  // the main file keeps rollback resumable without combining generations.
  foreach(string file in parts.Concat(certificates.Where(x=>File.Exists(Path.Combine(work,"absent-"+x))))){
   string failed=Path.Combine(work,file);
   if(File.Exists(FileAt(file))&&!File.Exists(failed))File.Move(FileAt(file),failed);
  }
  if(!fresh){
   if(!File.Exists(database))File.Move(replacement,database);
   else{
    // Before finalization no writes are legitimate, even with identical stamps.
    static byte[] Digest(string path){
     using var stream=File.OpenRead(path);
     return SHA256.HashData(stream);
    }
    if(!Digest(database).SequenceEqual(Digest(replacement)))throw new Invalid("Check interrupted restore manually.");
    File.Delete(replacement);
   }
  }
  File.Move(Pending,restored);
  Console.Error.WriteLine("Recovery complete. Failed candidate retained in "+work);
 }
 public string? WaitReady(bool https,string? id){
  Exception? error=null;
  var timer=System.Diagnostics.Stopwatch.StartNew();
  while(timer.Elapsed<TimeSpan.FromSeconds(45)){
   try{
    using var handler=new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false};
    string? pin=null;
    if(https){
     using var cert=Certificate(FileAt("server.pfx"));
     pin=cert.GetCertHashString(HashAlgorithmName.SHA256);
     handler.ServerCertificateCustomValidationCallback=(_,server,_,_)=>server?.GetCertHashString(HashAlgorithmName.SHA256)==pin;
    }
    using var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(2)};
    var url=(https?"https":"http")+"://127.0.0.1:8843/";
    var body=client.GetStringAsync(url+(id==null?"api/who":"api/upgrade-ready")).GetAwaiter().GetResult();
    if(id!=null&&body!=id+" "+Db.Build)throw new Invalid("Different server responded.");
    if(id==null){
     using var reply=JsonDocument.Parse(body);
     if(!reply.RootElement.TryGetProperty("setup",out _))throw new Invalid("Expected PingDesk.");
    }
    return pin;
   }catch(Exception e){error=e;Thread.Sleep(500);}
  }
  throw new Invalid("Readiness timed out. "+error?.Message);
 }
 public void Accept(string id,bool https){
  if(PendingId()!=id)throw new Invalid("Upgrade marker changed.");
  File.Move(Pending,Accepted(id));
  // Once the marker moves the scheduler can write. Never roll back after
  // this point, even if the ordinary dashboard does not come online.
  WaitReady(https,null);
 }
}
