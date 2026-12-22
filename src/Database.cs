using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Net;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Security.Cryptography;
using System.Collections.Concurrent;

record Target(int Id,string Ip,string Name,int[] Groups,int Interval=0,bool Paused=false);
record Group(int Id,string Name,int Parent);
record Config(int Revision,int NextId,int Interval,int Keep,int Limit,Target[] Devices,Group[] Groups);
record User(string Name,string Role,string? Password=null);
record Session(string Name,string Role,DateTime Until);
record Sample(int Id,long At,double? Rtt,string Why,int Step);
class Invalid(string message):Exception(message);
class Conflict():Exception("Someone else saved a change. The latest device list has been loaded. Please try again.");
class Db {
 public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
 public readonly object Gate=new();
 public readonly string Folder;
 readonly string connection;
 public volatile Config State;
 public volatile string? Fault;
 public volatile string? BackupError;
 public long LastWrite;
 public static long Time=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
 public Db(string folder){
  Folder=folder;
  Directory.CreateDirectory(folder);
  connection=new SqliteConnectionStringBuilder{DataSource=Path.Combine(folder,"PingDesk.db"),DefaultTimeout=20}.ToString();
  using var db=Open();
  using(var cmd=db.CreateCommand()){
   cmd.CommandText=@"PRAGMA journal_mode=WAL;
   CREATE TABLE IF NOT EXISTS config(id INTEGER PRIMARY KEY, json TEXT NOT NULL);
   CREATE TABLE IF NOT EXISTS users(name TEXT PRIMARY KEY COLLATE NOCASE, role TEXT NOT NULL, salt BLOB NOT NULL, hash BLOB NOT NULL);
   CREATE TABLE IF NOT EXISTS samples(id INTEGER, t INTEGER, r REAL, reason TEXT, step INTEGER, PRIMARY KEY(id,t)) WITHOUT ROWID;
   CREATE TABLE IF NOT EXISTS incidents(id INTEGER,a INTEGER,z INTEGER,last INTEGER,reason TEXT,lost INTEGER,ended INTEGER,PRIMARY KEY(id,a)) WITHOUT ROWID;
   CREATE INDEX IF NOT EXISTS ongoing ON incidents(id) WHERE z IS NULL AND ended IS NULL;
   CREATE TABLE IF NOT EXISTS status(id INTEGER PRIMARY KEY, since INTEGER,last INTEGER, good INTEGER, prev INTEGER, rtt REAL);
   CREATE TABLE IF NOT EXISTS audit(t INTEGER, actor TEXT, note TEXT);";
   cmd.ExecuteNonQuery();
  }
  string? existing=db.Cmd("select json from config where id=1").ExecuteScalar() as string;
  State=existing==null?new(1,1,5,90,100,[],[]):JsonSerializer.Deserialize<Config>(existing,Json)!;
 }
 public SqliteConnection Open(){var c=new SqliteConnection(connection);c.Open();using var q=c.Cmd("PRAGMA busy_timeout=20000;PRAGMA synchronous=NORMAL;");q.ExecuteNonQuery();return c;}
 public void Backup(string dest){
  if(File.Exists(dest))throw new Invalid("Choose a new backup filename.");
  using var c=Open();using var to=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=dest,Pooling=false}.ToString());to.Open();
  c.BackupDatabase(to);
  using var test=to.Cmd("pragma quick_check");if((string?)test.ExecuteScalar()!="ok")throw new Invalid("Backup check failed.");
 }
 string BackupDir=>Path.Combine(Folder,"Backups");
 public string? LatestBackup()=>Directory.Exists(BackupDir)?Directory.EnumerateFiles(BackupDir,"Daily-????????.db").Select(Path.GetFileName).OrderDescending().FirstOrDefault():null;
 public void DailyBackup(){
  if(DateTime.Now.Hour<2||!State.Devices.Any())return;
  var name="Daily-"+DateTime.Now.ToString("yyyyMMdd")+".db";
  if(name==LatestBackup())return;
  var drive=new DriveInfo(OperatingSystem.IsLinux()?Folder:Path.GetPathRoot(Folder)!);
  if(drive.AvailableFreeSpace<new FileInfo(Path.Combine(Folder,"PingDesk.db")).Length+1024L*1024*1024)throw new IOException("Insufficient space for backup.");
  Directory.CreateDirectory(BackupDir);
  var file=Path.Combine(BackupDir,name);
  var temp=Path.Combine(BackupDir,"Daily-in-progress.tmp");
  if(File.Exists(temp))File.Delete(temp);
  Backup(temp);
  File.Move(temp,file);
  BackupError=null;
  foreach(var older in Directory.EnumerateFiles(BackupDir,"Daily-????????.db").Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^Daily-[0-9]{8}\.db$")).OrderDescending().Skip(3))File.Delete(older);
 }
 public void OnStart(){
  using var db=Open();
  using var cmd=db.Cmd("update incidents set ended=last where z is null and ended is null; delete from status;");
  cmd.ExecuteNonQuery();
 }
 static void ValidateName(string? name){if(string.IsNullOrWhiteSpace(name)||name.Length>96||name.Any(char.IsControl))throw new Invalid("Use a name of 1–96 printable characters.");}
 static void ValidateHost(string ip){
  if(string.IsNullOrWhiteSpace(ip)||ip.Length>253||ip!=ip.Trim()||ip.Any(char.IsControl))throw new Invalid("Enter a hostname or IP address.");
  if(IPAddress.TryParse(ip,out var a)){
   if(a.Equals(IPAddress.Any)||a.Equals(IPAddress.IPv6Any)||a.IsIPv6Multicast||a.MapToIPv4().GetAddressBytes()[0]>=224&&a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork)
    throw new Invalid("Use a single unicast address.");
  }else if(Uri.CheckHostName(ip)!=UriHostNameType.Dns||!Regex.IsMatch(ip,@"^[a-zA-Z0-9_][a-zA-Z0-9_.-]*$")||Regex.IsMatch(ip,@"^[.\d]+$"))throw new Invalid("Use a single host name or address.");
 }
 public Config Save(Config next,Session actor){
  lock(Gate){
   var old=State;
   if(old.Revision!=next.Revision)throw new Conflict();
   if(next.Devices is null||next.Groups is null||next.Devices.Length>500||next.Groups.Length>200||next.Interval is <1 or >3600||next.Keep is <1 or >3650||next.Limit is <1 or >10000)throw new Invalid("Check device count, intervals and retention.");
   if(actor.Role!="Admin"&&(next.Keep!=old.Keep||next.Interval!=old.Interval||next.Limit!=old.Limit||old.Devices.Any(x=>!next.Devices.Any(d=>d.Id==x.Id))))throw new Invalid("Only an administrator can remove devices or change server settings.");
   var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var ids=new HashSet<int>();
   foreach(var g in next.Groups){
    ValidateName(g.Name);
    if(g.Id<1||!ids.Add(g.Id)||!names.Add(g.Name.Trim())||g.Parent!=0&&!next.Groups.Any(p=>p.Id==g.Parent&&p.Parent==0))throw new Invalid("Check group names and nesting.");
   }
   names.Clear();var deviceIds=new HashSet<int>();var highest=old.NextId-1;
   for(int i=0;i<next.Devices.Length;i++){
    var d=next.Devices[i];
    ValidateHost(d.Ip);
    var name=string.IsNullOrWhiteSpace(d.Name)?d.Ip:d.Name.Trim();
    if(name!=d.Ip)ValidateName(name);
    next.Devices[i]=d with{Name=name};
    if(!names.Add(d.Ip)||!deviceIds.Add(d.Id)||d.Id<1||d.Id>=old.NextId+501||d.Interval is <0 or >3600||d.Groups==null||d.Groups.Any(x=>!ids.Contains(x)))throw new Invalid("Check duplicate addresses, group and interval.");
    if(d.Id<old.NextId&&!old.Devices.Any(x=>x.Id==d.Id&&x.Ip==d.Ip))throw new Invalid("The device list changed. Refresh and retry.");
    highest=Math.Max(highest,d.Id);
   }
   var result=next with{Revision=old.Revision+1,NextId=highest+1};
   using var db=Open();using var tx=db.BeginTransaction();
   using(var q=db.Cmd("insert or replace into config values(1,$v)",("$v",JsonSerializer.Serialize(result,Json)))){q.Transaction=tx;q.ExecuteNonQuery();}
   foreach(var d in old.Devices.Where(o=>!result.Devices.Any(n=>n.Id==o.Id&&n.Paused==o.Paused))){
    using var q=db.Cmd("update incidents set ended=$t where id=$i and z is null and ended is null;delete from status where id=$i",("$i",d.Id),("$t",Time));
    q.Transaction=tx;q.ExecuteNonQuery();
   }
   using(var q=db.Cmd("insert into audit values($t,$a,$n)",("$t",Time),("$a",actor.Name),("$n",$"Configuration {result.Revision}, {result.Devices.Length} devices"))){q.Transaction=tx;q.ExecuteNonQuery();}
   tx.Commit();State=result;return result;
  }
 }
 public void Append(List<Sample> samples){
  lock(Gate){
   using var db=Open();using var tx=db.BeginTransaction();
   foreach(var p in samples){
    if(!State.Devices.Any(d=>d.Id==p.Id&&!d.Paused))continue;
    using var q=db.Cmd("insert or ignore into samples values($i,$t,$r,$w,$s)",("$i",p.Id),("$t",p.At),("$r",p.Rtt),("$w",p.Why),("$s",p.Step));
    q.Transaction=tx;
    if(q.ExecuteNonQuery()==0)continue;
    q.CommandText=@"insert into status values($i,$t,$t,$r is not null,case when $r is not null then $t end,$r)
    on conflict(id) do update set since=case when good<>excluded.good then $t else since end,last=$t,good=excluded.good,prev=coalesce(excluded.prev,prev),rtt=coalesce($r,rtt)";
    q.ExecuteNonQuery();
    if(p.Rtt!=null){
     q.CommandText="update incidents set z=$t where id=$i and z is null and ended is null";q.ExecuteNonQuery();
    }else{
     q.CommandText="update incidents set last=$t,lost=lost+1 where id=$i and z is null and ended is null";
     if(q.ExecuteNonQuery()==0){q.CommandText="insert into incidents values($i,$t,null,$t,$w,1,null)";q.ExecuteNonQuery();}
    }
   }
   tx.Commit();Interlocked.Exchange(ref LastWrite,Time);
  }
 }
 public void Clean(CancellationToken ct){
  var cfg=State;long cutoff=Time-cfg.Keep*86400L;
  using var c=Open();
  List<int> ids=[];
  using(var q=c.Cmd("with recursive ids(n) as (select min(id) from samples union all select (select min(id) from samples where id>n) from ids where n is not null) select n from ids where n is not null")){
   using var rd=q.ExecuteReader();while(rd.Read())ids.Add(rd.GetInt32(0));
  }
  foreach(var id in ids){
   long end=cfg.Devices.Any(d=>d.Id==id)?cutoff:long.MaxValue;
   while(!ct.IsCancellationRequested){
    using var q=c.Cmd("delete from samples where id=$i and t in (select t from samples where id=$i and t<$c limit 10000)",("$i",id),("$c",end));
    if(q.ExecuteNonQuery()<10000)break;
    Thread.Sleep(25);
   }
   using var del=c.Cmd("delete from incidents where id=$i and coalesce(z,ended,last)<$c",("$i",id),("$c",end));del.ExecuteNonQuery();
  }
  using var audit=c.Cmd("delete from audit where t<$c",("$c",Time-365L*86400));audit.ExecuteNonQuery();
 }
}
static class Sql {
 public static SqliteCommand Cmd(this SqliteConnection con,string sql,params (string Key,object? Value)[] args){
  var cmd=con.CreateCommand();cmd.CommandText=sql;foreach(var a in args)cmd.Parameters.AddWithValue(a.Key,a.Value??DBNull.Value);return cmd;
 }
}
