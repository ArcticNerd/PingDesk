using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Net;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Security.Cryptography;
using System.Collections.Concurrent;

record ActivityNote(int Id,string Note);
record DeviceInfo(string Type="",string Location="",string Description="",string Url="",string Notes="",string Asset=""){
 public void Validate(){
  static void Check(string? text,int max,bool multiline=false){
   if(text==null||text.Length>max||text.Any(c=>char.IsControl(c)&&!(multiline&&c is '\n' or '\r' or '\t')))
    throw new Invalid("Check device information length and characters.");
  }
  Check(Type,60);Check(Location,120);Check(Description,300);Check(Url,512);Check(Notes,2000,true);Check(Asset,80);
  if(Url.Length>0&&(!Regex.IsMatch(Url,@"^https?://[^/\s\\@?#]+(?:[/?#][^\s\\]*)?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)||
     !Uri.TryCreate(Url,UriKind.Absolute,out var uri)||uri.UserInfo!=""||uri.Host==""))
   throw new Invalid("Use an HTTP or HTTPS management URL without credentials.");
 }
}
record Target(int Id,string Ip,string Name,int[] Groups,int Interval=0,bool Paused=false,int Parent=0,Limits? Limits=null,DeviceInfo? Info=null);
record Group(int Id,string Name,int Parent,Limits? Limits=null);
record Config(int Revision,int NextId,int Interval,int Keep,int Limit,Target[] Devices,Group[] Groups,Limits? Limits=null){
 public Limits Policy(Target d){
  var options=d.Limits??new();
  foreach(var id in d.Groups){
   var g=Groups.First(x=>x.Id==id);
   options=options.Over(g.Limits);
   if(g.Parent!=0)options=options.Over(Groups.First(x=>x.Id==g.Parent).Limits);
  }
  options=options.Over(Limits).Over(new(Limit,0,5,25,3,2000,Interval));
  return options.Critical==0?options with{Critical=options.Warn*2}:options;
 }
 public IEnumerable<Target> Ancestors(Target d){
  while(d.Parent!=0){d=Devices.First(x=>x.Id==d.Parent);yield return d;}
 }
 public void ValidatePolicies(){
  var index=Devices.ToDictionary(d=>d.Id);
  void Check(Target d){
   var p=Policy(d);
   if(p.Warn<=0||p.Critical<=p.Warn||p.Critical>20000||p.Loss<=0||p.LossCritical<=p.Loss||p.LossCritical>100||
      p.Misses is <1 or >100||p.Timeout is <100 or >30000||p.Interval is <1 or >3600)
    throw new Invalid("Check thresholds for "+d.Name+". Critical must exceed warning.");
  }
  Check(new(0,"","server",[]));
  foreach(var g in Groups)Check(new(0,"",g.Name,[g.Id]));
  foreach(var d in Devices){
   var seen=new HashSet<int>{d.Id};var parent=d.Parent;
   while(parent!=0){
    if(!seen.Add(parent)||!index.TryGetValue(parent,out var up))throw new Invalid("Choose an existing parent without a dependency loop.");
    parent=up.Parent;
   }
   Check(d);
  }
 }
}
record Limits(double Warn=0,double Critical=0,double Loss=0,double LossCritical=0,int Misses=0,int Timeout=0,int Interval=0){
 public Limits Over(Limits? b)=>b==null?this:new(Warn==0?b.Warn:Warn,Critical==0?b.Critical:Critical,
  Loss==0?b.Loss:Loss,LossCritical==0?b.LossCritical:LossCritical,Misses==0?b.Misses:Misses,Timeout==0?b.Timeout:Timeout,Interval==0?b.Interval:Interval);
}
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
   CREATE TABLE IF NOT EXISTS device_activity(seq INTEGER PRIMARY KEY AUTOINCREMENT,id INTEGER,t INTEGER,actor TEXT,note TEXT,manual INTEGER);
   CREATE INDEX IF NOT EXISTS activity_by_device ON device_activity(id,seq);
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
 public List<object> Activity(int id,long before){
  if(!State.Devices.Any(d=>d.Id==id))throw new Invalid("Device no longer available.");
  using var db=Open();
  using var q=db.Cmd("select seq,t,actor,note,manual from device_activity where id=$id and seq<$before order by seq desc limit 100",("$id",id),("$before",before));
  using var reader=q.ExecuteReader();
  List<object> rows=[];
  while(reader.Read())rows.Add(new{seq=reader.GetInt64(0),at=reader.GetInt64(1),actor=reader.GetString(2),note=reader.GetString(3),manual=reader.GetBoolean(4)});
  return rows;
 }
 static void Log(SqliteConnection db,SqliteTransaction? tx,int id,Session actor,string note,bool manual=false){
  using var q=db.Cmd("insert into device_activity(id,t,actor,note,manual) values($id,$t,$a,$n,$m)",("$id",id),("$t",Time),("$a",actor.Name),("$n",note),("$m",manual));
  q.Transaction=tx;q.ExecuteNonQuery();
 }
 public void AddNote(ActivityNote entry,Session actor){
  lock(Gate){
   if(actor.Role=="Viewer"||!State.Devices.Any(d=>d.Id==entry.Id)||string.IsNullOrWhiteSpace(entry.Note)||entry.Note.Length>2000)
    throw new Invalid("Select a device and write a note of up to 2,000 characters.");
   using var db=Open();Log(db,null,entry.Id,actor,entry.Note.Trim(),true);
  }
 }
 static void TrackChanges(SqliteConnection db,SqliteTransaction tx,Config old,Config next,Session actor){
  var prior=old.Devices.ToDictionary(d=>d.Id);
  foreach(var d in next.Devices){
   if(!prior.Remove(d.Id,out var prev)){Log(db,tx,d.Id,actor,"Device added");continue;}
   List<string> changes=[];
   if(d.Name!=prev.Name)changes.Add("name");
   if(d.Info!=prev.Info)changes.Add("device information");
   if(!d.Groups.SequenceEqual(prev.Groups))changes.Add("groups");
   if(d.Parent!=prev.Parent)changes.Add("parent");
   if(d.Interval!=prev.Interval)changes.Add("interval");
   if(d.Limits!=prev.Limits)changes.Add("thresholds");
   if(d.Paused!=prev.Paused)changes.Add(d.Paused?"monitoring paused":"monitoring resumed");
   if(changes.Count>0)Log(db,tx,d.Id,actor,"Updated · "+string.Join(", ",changes));
  }
  foreach(var id in prior.Keys){
   using var q=db.Cmd("delete from device_activity where id=$id",("$id",id));q.Transaction=tx;q.ExecuteNonQuery();
  }
 }
 public Config Save(Config next,Session actor){
  lock(Gate){
   var old=State;
   if(old.Revision!=next.Revision)throw new Conflict();
   if(next.Devices is null||next.Groups is null||next.Devices.Length>500||next.Groups.Length>200||next.Interval is <1 or >3600||next.Keep is <1 or >3650||next.Limit is <1 or >10000)throw new Invalid("Check device count, intervals and retention.");
   if(actor.Role!="Admin"&&(next.Keep!=old.Keep||next.Interval!=old.Interval||next.Limits!=old.Limits||next.Limit!=old.Limit||old.Devices.Any(x=>!next.Devices.Any(d=>d.Id==x.Id))))throw new Invalid("Only an administrator can remove devices or change server settings.");
   var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var ids=new HashSet<int>();
   foreach(var g in next.Groups){
    ValidateName(g.Name);
    if(g.Id<1||!ids.Add(g.Id)||!names.Add(g.Name.Trim())||g.Parent!=0&&!next.Groups.Any(p=>p.Id==g.Parent&&p.Parent==0))throw new Invalid("Check group names and nesting.");
   }
   names.Clear();var deviceIds=new HashSet<int>();var highest=old.NextId-1;
   for(int i=0;i<next.Devices.Length;i++){
    var d=next.Devices[i];
    ValidateHost(d.Ip);d.Info?.Validate();
    var name=string.IsNullOrWhiteSpace(d.Name)?d.Ip:d.Name.Trim();
    if(name!=d.Ip)ValidateName(name);
    next.Devices[i]=d with{Name=name};
    if(!names.Add(d.Ip)||!deviceIds.Add(d.Id)||d.Id<1||d.Id>=old.NextId+501||d.Interval is <0 or >3600||d.Groups==null||d.Groups.Any(x=>!ids.Contains(x)))throw new Invalid("Check duplicate addresses, group and interval.");
    if(d.Id<old.NextId&&!old.Devices.Any(x=>x.Id==d.Id&&x.Ip==d.Ip))throw new Invalid("The device list changed. Refresh and retry.");
    highest=Math.Max(highest,d.Id);
   }
   next.ValidatePolicies();
   var result=next with{Revision=old.Revision+1,NextId=highest+1};
   using var db=Open();using var tx=db.BeginTransaction();
   using(var q=db.Cmd("insert or replace into config values(1,$v)",("$v",JsonSerializer.Serialize(result,Json)))){q.Transaction=tx;q.ExecuteNonQuery();}
   foreach(var d in old.Devices.Where(o=>!result.Devices.Any(n=>n.Id==o.Id&&n.Paused==o.Paused))){
    using var q=db.Cmd("update incidents set ended=$t where id=$i and z is null and ended is null;delete from status where id=$i",("$i",d.Id),("$t",Time));
    q.Transaction=tx;q.ExecuteNonQuery();
   }
   using(var q=db.Cmd("insert into audit values($t,$a,$n)",("$t",Time),("$a",actor.Name),("$n",$"Configuration {result.Revision}, {result.Devices.Length} devices"))){q.Transaction=tx;q.ExecuteNonQuery();}
   TrackChanges(db,tx,old,result,actor);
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
