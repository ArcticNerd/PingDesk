using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Net;
using System.Text.RegularExpressions;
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
record Config(int Revision,int NextId,int Interval,int Keep,int Limit,Target[] Devices,Group[] Groups,Limits? Limits=null,bool? AutomaticBackups=null){
 [System.Text.Json.Serialization.JsonIgnore]
 public bool AutomaticBackupsEnabled=>AutomaticBackups??true;
 // Explicit device cadence always wins. Avoid full group resolution on every scheduler poll.
 public int CheckInterval(Target d)=>d.Interval!=0?d.Interval:Policy(d).Interval;
 public Limits Policy(Target d,List<string>? trace=null){
  var options=new Limits(Interval:d.Interval);
  if(d.Interval!=0)trace?.Add("Device (interval)");
  void Apply(Limits? layer,string name){
   if(layer==null)return;
   var merged=options.Over(layer);
   if(trace!=null&&merged!=options){
    List<string> fields=[];
    if(merged.Warn!=options.Warn)fields.Add("warning");
    if(merged.Critical!=options.Critical)fields.Add("critical");
    if(merged.Loss!=options.Loss)fields.Add("loss");
    if(merged.LossCritical!=options.LossCritical)fields.Add("critical loss");
    if(merged.Timeout!=options.Timeout)fields.Add("timeout");
    if(merged.Misses!=options.Misses)fields.Add("misses");
    if(merged.Consecutive!=options.Consecutive)fields.Add("consecutive checks");
    if(merged.Interval!=options.Interval)fields.Add("interval");
    trace.Add(name+" ("+string.Join(", ",fields)+")");
   }
   options=merged;
  }
  Apply(d.Limits,"Device");
  foreach(var id in d.Groups){
   var g=Groups.First(x=>x.Id==id);
   Apply(g.Limits,trace==null?"":$"Group {g.Name} #{g.Id}");
   if(g.Parent!=0){
    var parent=Groups.First(x=>x.Id==g.Parent);
    Apply(parent.Limits,trace==null?"":$"Parent {parent.Name} #{parent.Id}");
   }
  }
  Apply(Limits,"Global");Apply(new(Limit,0,5,25,3,2000,Interval,3),"Global defaults");
  if(options.Critical!=0)return options;
  trace?.Add("Critical = 2 × warning");
  return options with{Critical=options.Warn*2};
 }
 public string Sources(Target d){List<string> trace=[];Policy(d,trace);return string.Join(" · ",trace);}
 public IEnumerable<Target> Ancestors(Target d){
  while(d.Parent!=0){d=Devices.First(x=>x.Id==d.Parent);yield return d;}
 }
 public void ValidateEnvelope(){
  if(Devices==null||Groups==null||Devices.Length>500||Groups.Length>200||Interval is <1 or >3600||Keep is <1 or >3650||Limit is <1 or >10000)
   throw new Invalid("Check device count, intervals and retention.");
 }
 public void ValidatePolicies(){
  var index=Devices.ToDictionary(d=>d.Id);
  void Check(Target d){
   var p=Policy(d);
   if(p.Consecutive is <1 or >100)throw new Invalid("Consecutive checks for "+d.Name+" must be from 1 to 100.");
   if(!p.ValidThresholds())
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
record Limits(double Warn=0,double Critical=0,double Loss=0,double LossCritical=0,int Misses=0,int Timeout=0,int Interval=0,int Consecutive=0){
 // Effective settings and recorded policies share these bounds. A historical
 // policy can predate the separate consecutive-alert setting.
 internal bool ValidThresholds()=>Warn>0&&Critical>Warn&&Critical<=20000&&Loss>0&&LossCritical>Loss&&LossCritical<=100&&
  Misses is >=1 and <=100&&Timeout is >=100 and <=30000&&Interval is >=1 and <=3600;
 public Limits Over(Limits? b)=>b==null?this:new(Warn==0?b.Warn:Warn,Critical==0?b.Critical:Critical,
  Loss==0?b.Loss:Loss,LossCritical==0?b.LossCritical:LossCritical,Misses==0?b.Misses:Misses,Timeout==0?b.Timeout:Timeout,Interval==0?b.Interval:Interval,
  Consecutive==0?b.Consecutive:Consecutive);
}
record User(string Name,string Role,string? Password=null);
record Session(string Name,string Role,DateTime Until);
record Sample(int Id,long At,double? Rtt,string Why,int Step,long Skipped=0){
 public int? Millisecond{get;init;}
 public long Tick{get;init;}=Environment.TickCount64;
 internal long Sequence;
 internal bool Committed;
 public const string DnsError="DNS lookup failed", LocalError="Local ping error";
 public static bool IsCheckError(string reason)=>reason is DnsError or LocalError;
}
class Invalid(string message):Exception(message);
class Conflict():Exception("Someone else saved a change. The latest device list has been loaded. Please try again.");
record PolicyPoint(long First,long At,int Revision,Limits? Limits,string Source,string Basis){
 public string Classify(double? rtt,string reason){
  if(rtt==null)return reason;
  if(Limits==null)return "Unverified thresholds";
  return rtt>Limits.Critical?"Critical latency":rtt>Limits.Warn?"High latency":"Success";
 }
 public string Result(SqliteDataReader r)=>Classify(r.IsDBNull(1)?null:r.GetDouble(1),r.GetString(2));
}
class PolicyHistory {
 readonly List<PolicyPoint> points=[];
 static readonly PolicyPoint Unknown=new(0,0,0,null,"Unknown","Unverified");
 public PolicyHistory(SqliteConnection c,Config cfg,Target d,bool current,bool live=false,CancellationToken ct=default){
  ct.ThrowIfCancellationRequested();
  if(current){
   points.Add(new(0,0,cfg.Revision,cfg.Policy(d),live?"":cfg.Sources(d),"Current"));return;
  }
  using var q=c.Cmd("select first_seq,at,revision,limits_json,source from policies where id=$id order by first_seq,revision",("$id",d.Id));
  using var r=q.ExecuteReader();
  while(r.Read()){
   ct.ThrowIfCancellationRequested();
   points.Add(new(r.GetInt64(0),r.GetInt64(1),r.GetInt32(2),JsonSerializer.Deserialize<Limits>(r.GetString(3),Db.Json)!,r.GetString(4),"Historical"));
  }
 }
 public PolicyPoint At(long seq){
  if(points.Count==1&&points[0].Basis=="Current")return points[0];
  int lo=0,hi=points.Count;
  while(lo<hi){int mid=(lo+hi)/2;if(points[mid].First<=seq)lo=mid+1;else hi=mid;}
  return lo==0?Unknown:points[lo-1];
 }
 public List<PolicyPoint> Range(long a,long z){
  var list=points.Where(p=>p.At/1000<=z).OrderBy(p=>p.At).ThenBy(p=>p.Revision).ToList();
  int prev=list.FindLastIndex(p=>p.At<=a*1000);
  if(prev>0)list.RemoveRange(0,prev);
  return list;
 }
}
// A sequence identifies the policy at probe start, not the commit order.
// Keep only exceptions to each view's committed high-water mark. No SQLite
// reader survives an HTTP request and no per-reading disk column is needed.
sealed class HistoryViews {
 sealed record View(int? Device,long At,long Since,long High,int Revision,long Expires){
  public readonly List<long> Late=[];
 }
 readonly Dictionary<string,View> views=[];
 long published;
 public HistoryViews(long initial){published=initial;} // No prior process can still finish a probe.
 void Expire(){
  long now=Environment.TickCount64;
  foreach(var pair in views)if(pair.Value.Expires<=now)views.Remove(pair.Key);
 }
 public string Freeze(Config cfg,int? id,long? from){
  lock(views){
   Expire();
   if(views.Count>=256)views.Remove(views.MinBy(p=>p.Value.Expires).Key);
   var key=Guid.NewGuid().ToString("N");
   long at=Db.Time;
   views.Add(key,new(id,at,Math.Max(at-cfg.Keep*86400L,from??0),published,cfg.Revision,Environment.TickCount64+1800000));
   return key;
  }
 }
 public (long At,long Since,long High,long[] Late) Resolve(string key,int device,int revision){
  lock(views){
   if(!views.TryGetValue(key,out var v)||v.Expires<=Environment.TickCount64||v.Revision!=revision||v.Device!=null&&v.Device!=device)
    throw new HistoryExpired();
   return (v.At,v.Since,v.High,v.Late.ToArray());
  }
 }
 public void Publish(SqliteTransaction tx,List<Sample> saved){
  lock(views){
   tx.Commit();
   Expire();
   foreach(var p in saved){
    if(p.Sequence>published){published=p.Sequence;continue;}
    foreach(var pair in views){
     var v=pair.Value;
     if(p.Sequence>v.High||p.At<v.Since||p.At>v.At||v.Device!=null&&p.Id!=v.Device)continue;
     if(v.Late.Count>=4096)views.Remove(pair.Key);
     else v.Late.Add(p.Sequence);
    }
   }
  }
 }
 public void Prune(SqliteTransaction tx,int id,long cutoff){
  lock(views){
   tx.Commit();
   foreach(var pair in views){
    var v=pair.Value;
    if((v.Device==null||v.Device==id)&&v.Since<cutoff)views.Remove(pair.Key);
   }
  }
 }
}
class HistoryExpired():Exception("History changed or expired. Refresh to start a new view.");
// Both inputs are ordered by start, with inclusive UTC seconds. Keep a pause
// that extends beyond one window available for the next one.
static class GapRanges {
 public static IEnumerable<(long Start,long End)> Uncovered(
   IEnumerable<(long Start,long End)> windows,IEnumerable<(long Start,long End)> covered){
  using var spans=covered.GetEnumerator();
  bool more=spans.MoveNext();
  long through=long.MinValue;
  foreach(var (start,end) in windows){
   long next=Math.Max(start,through);
   if(next>end)continue;
   while(more&&spans.Current.Start<=end){
    var (a,z)=spans.Current;
    if(a<=z){
     if(next<a)yield return (next,a-1);
     if(z>=end){next=end+1;break;}
     next=Math.Max(next,z+1);
    }
    more=spans.MoveNext();
   }
   if(next<=end)yield return (next,end);
   through=end+1;
  }
 }
}
class Db {
 public readonly HistoryViews History=new(0);
 readonly object ordering=new();
 readonly Dictionary<int,long> resumedAfter=[];
 readonly Dictionary<int,ProbeSchedule> schedules=[];
 public ProbeSchedule? StartSchedule(Config cfg,Target d,int step){
  lock(ordering){
   // Reconciliation may have read an older configuration before this save.
   if(!ReferenceEquals(State,cfg))return null;
   return schedules[d.Id]=new(step,Health.Devices.GetOrAdd(d.Id,_=>new()));
  }
 }
 public (Config Config,long Sequence,DateTimeOffset Stamp)? BeginProbe(int id,long due=0,long lag=0,ProbeSchedule? schedule=null){
  lock(ordering){
   if(schedule?.Retired==true||!State.Devices.Any(d=>d.Id==id&&!d.Paused))return null;
   var probe=(State,checked(++high),DateTimeOffset.UtcNow);
   Health.Started(id,due,lag);
   return probe;
  }
 }
 public void FinishProbe(int id,long sequence){
  lock(ordering)Health.Finished(id,sequence>resumedAfter.GetValueOrDefault(id)&&State.Devices.Any(d=>d.Id==id&&!d.Paused));
 }
 public void WatchHealth(){
  lock(ordering)Health.Watch(State);
 }
 public (Config Config,Dictionary<int,long> ResumedAfter,Dictionary<int,SchedulerHealth.Progress> Progress,long At) LiveSettings(SqliteTransaction tx){
  // BEGIN DEFERRED alone does not acquire a WAL snapshot. Pin it while settings,
  // committed samples and their per-device progress still describe the same run.
  lock(Gate){
   using var pin=tx.Connection!.Cmd("select high from ledger where key=1");
   pin.Transaction=tx;
   pin.ExecuteScalar();
   lock(ordering)return (State,new(resumedAfter),Health.Devices.ToDictionary(p=>p.Key,p=>p.Value.Copy()),Time);
  }
 }
 void RecordPolicies(SqliteConnection c,SqliteTransaction tx,Config? old,Config next,Session actor){
  var prior=old?.Devices.ToDictionary(d=>d.Id);
  long at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
  foreach(var d in next.Devices){
   var policy=next.Policy(d);var source=next.Sources(d);
   if(prior!=null&&prior.TryGetValue(d.Id,out var previous)&&old!.Policy(previous)==policy&&old.Sources(previous)==source)continue;
   using var q=c.Cmd("insert into policies values($id,$first,$at,$rev,$limits,$source,$actor)",
    ("$id",d.Id),("$first",checked(high+1)),("$at",at),("$rev",next.Revision),
    ("$limits",JsonSerializer.Serialize(policy,Json)),("$source",source),("$actor",actor.Name));
   q.Transaction=tx;q.ExecuteNonQuery();
   if(old!=null&&prior!.ContainsKey(d.Id))
    Log(c,tx,d.Id,actor,$"Threshold revision {next.Revision} · {policy.Warn}/{policy.Critical} ms · loss {policy.Loss}/{policy.LossCritical}% · {policy.Misses} misses · {policy.Consecutive} consecutive checks · {policy.Timeout} ms timeout · {policy.Interval} s · {source}");
  }
  using var mark=c.Cmd("update ledger set high=$h",("$h",high));mark.Transaction=tx;mark.ExecuteNonQuery();
 }

 public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
 public readonly object Gate=new();
 public readonly string Folder;
 readonly string connection;
 public readonly SchedulerHealth Health=new();
 public volatile Config State;
 public volatile string? Fault;
 public volatile string? BackupError;
 public long LastWrite;
 public static long Time=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
 const string Schema=@"
  CREATE TABLE samples(id INTEGER,t INTEGER,r REAL,reason TEXT,step INTEGER,seq INTEGER,ms INTEGER,PRIMARY KEY(id,t,seq)) WITHOUT ROWID;
  CREATE TABLE incidents(id INTEGER,a INTEGER,z INTEGER,last INTEGER,reason TEXT,lost INTEGER,ended INTEGER,
    incident INTEGER PRIMARY KEY AUTOINCREMENT,start_ms INTEGER,end_ms INTEGER,tick INTEGER,elapsed INTEGER,uncertain INTEGER DEFAULT 0);
  CREATE INDEX chronology ON incidents(id,a);
  CREATE UNIQUE INDEX ongoing ON incidents(id) WHERE z IS NULL AND ended IS NULL;
  CREATE TABLE ledger(key INTEGER PRIMARY KEY, high INTEGER, safe INTEGER);
  INSERT INTO ledger VALUES(1,0,0);
  CREATE TABLE clock_events(seq INTEGER PRIMARY KEY,at INTEGER,delta INTEGER);
  CREATE INDEX clock_time ON clock_events(at);
  PRAGMA user_version=121;";
 long high;
 long anchorUtc,anchorTick;
 long observedUtc,observedTick;
 public long SafeTime=>Math.Min(Time,(anchorUtc+Environment.TickCount64-anchorTick)/1000);
 public object RetentionStatus(){
  long safe=SafeTime,lag=Math.Max(0,Time-safe);
  return new{lagSeconds=lag,cutoff=safe-State.Keep*86400L};
 }
 // Offline only, with the process lock held. Never advance this on elapsed wall time alone.
 internal void ConfirmRetentionClock(string? day){
  var now=DateTimeOffset.UtcNow;
  if(day!=now.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture))
   throw new Invalid("Verify the system clock and supply today's UTC date as YYYY-MM-DD.");
  using var c=Open();
  if(VersionOf(c)!=SchemaVersion)throw new Invalid("Upgrade the database before confirming retention time.");
  using var tx=c.BeginTransaction(deferred:false);
  using var advance=c.Cmd("update ledger set safe=$now where key=1 and safe<$now",("$now",now.ToUnixTimeSeconds()));
  advance.Transaction=tx;
  if(advance.ExecuteNonQuery()!=1)throw new Invalid("No earlier retention time to advance.");
  using var note=c.Cmd("insert into audit(t,actor,note) values($t,'Maintenance','Retention clock confirmed offline')",("$t",now.ToUnixTimeSeconds()));
  note.Transaction=tx;note.ExecuteNonQuery();
  tx.Commit();
 }
 public void ObserveClock(long utc,long tick){
  long delta=utc-observedUtc-(tick-observedTick);
  if(Math.Abs(delta)<2000)return;
  using var c=Open();
  using var q=c.Cmd("insert into clock_events(at,delta) values($a,$d)",("$a",utc),("$d",delta));
  q.ExecuteNonQuery();
  observedUtc=utc;observedTick=tick;
  Console.Error.WriteLine($"UTC clock adjustment {delta} ms");
 }
 public const int SchemaVersion=122;
 public static readonly string Build=typeof(Db).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
  .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
 public static readonly string AppVersion=Build.Split('+')[0];
 public static long VersionOf(SqliteConnection c){
  using var version=c.Cmd("pragma user_version");
  return (long)version.ExecuteScalar()!;
 }
 const string StoreTables=@"
  CREATE TABLE IF NOT EXISTS resume_boundaries(id INTEGER PRIMARY KEY,after_seq INTEGER NOT NULL);
  CREATE TABLE IF NOT EXISTS pending_removals(id INTEGER PRIMARY KEY);
  CREATE TABLE IF NOT EXISTS config(id INTEGER PRIMARY KEY, json TEXT NOT NULL);
  CREATE TABLE IF NOT EXISTS users(name TEXT PRIMARY KEY COLLATE NOCASE, role TEXT NOT NULL, salt BLOB NOT NULL, hash BLOB NOT NULL);
  CREATE TABLE IF NOT EXISTS status(id INTEGER PRIMARY KEY, since INTEGER,last INTEGER, good INTEGER, prev INTEGER, rtt REAL);
  CREATE TABLE IF NOT EXISTS device_uptime(id INTEGER PRIMARY KEY,up_since INTEGER,down_since INTEGER);
  CREATE TABLE IF NOT EXISTS device_activity(seq INTEGER PRIMARY KEY AUTOINCREMENT,id INTEGER,t INTEGER,actor TEXT,note TEXT,manual INTEGER);
  CREATE INDEX IF NOT EXISTS activity_by_device ON device_activity(id,seq);
  CREATE TABLE IF NOT EXISTS monitoring_gaps(id INTEGER,a INTEGER,z INTEGER,step INTEGER,reason TEXT);
  CREATE INDEX IF NOT EXISTS gaps_device ON monitoring_gaps(id,a);
  CREATE TABLE IF NOT EXISTS coverage_start(id INTEGER PRIMARY KEY,t INTEGER);
  CREATE TABLE IF NOT EXISTS audit(t INTEGER, actor TEXT, note TEXT);";
 internal sealed record Store(long Version,bool Fresh,Config? Settings,long High,long Safe,bool StructuralOnly=false);
 internal static Store ValidateStore(SqliteConnection c,bool allowEmpty=false,bool allowMinimalLegacy=false){
  using var tx=c.BeginTransaction(deferred:true);
  object? Read(string sql,params (string,object?)[] args){
   using var q=c.Cmd(sql,args);q.Transaction=tx;return q.ExecuteScalar();
  }
  var version=(long)Read("pragma user_version")!;
  Invalid Incompatible(string reason)=>new($"PingDesk {AppVersion} cannot open schema {version} ({reason}). Use the matching PingDesk build (supported schemas: 0, 121 and {SchemaVersion}) or restore its verified backup in a separate data directory.");
  if(version is not (0 or 121 or SchemaVersion))throw Incompatible("unsupported version");
  if(version==0&&allowEmpty&&Read("select 1 from sqlite_schema where name not like 'sqlite_%' limit 1")==null)
   return new(version,true,null,0,0);

  bool HasTable(string name){
   var type=Read("select type from sqlite_schema where name=$name collate nocase and type in ('table','view','index')",("$name",name));
   if(type is "view" or "index")throw Incompatible("expected "+name+" to be a table");
   return type is "table";
  }
  void Columns(string table,string expected){
   if(!HasTable(table)||Read("select group_concat(name,',') from (select name from pragma_table_xinfo($table) order by cid)",("$table",table)) as string!=expected)
    throw Incompatible("unexpected or missing "+table+" layout");
  }
  void Key(string table,string? expected){
   if(Read("select group_concat(name,',') from (select name from pragma_table_info($table) where pk>0 order by pk)",("$table",table)) as string!=expected)
    throw Incompatible("incompatible "+table+" primary key");
  }
  void GeneratedKey(string table,string column){
   Key(table,column);
   if(Read("select 1 from pragma_index_list($table) where origin='pk'",("$table",table))!=null)
    throw Incompatible("missing generated "+table+" key");
  }
  void OptionalTable(string table,string columns,string? primaryKey=null){
   if(!HasTable(table))return;
   Columns(table,columns);
   Key(table,primaryKey);
  }
  void Index(string table,string index,string columns,bool unique=false,bool partial=false){
   if(Read("select 1 from pragma_index_list($table) where name=$name and [unique]=$unique and partial=$partial",("$table",table),("$name",index),("$unique",unique),("$partial",partial))==null||
      Read("select group_concat(name,',') from (select name from pragma_index_info($index) order by seqno)",("$index",index)) as string!=columns)
    throw Incompatible("missing or incompatible "+index+" index");
  }
  try{
   Columns("samples",version==0?"id,t,r,reason,step":"id,t,r,reason,step,seq,ms");
   Key("samples",version==0?"id,t":"id,t,seq");
   const string incidentColumns="id,a,z,last,reason,lost,ended";
   Columns("incidents",version==0?incidentColumns:incidentColumns+",incident,start_ms,end_ms,tick,elapsed,uncertain");
   long high=0,safe=0;
   if(version>=121){
    GeneratedKey("incidents","incident");
    Index("incidents","chronology","id,a");
    Index("incidents","ongoing","id",unique:true,partial:true);
    // Have SQLite match the actual uniqueness predicate. EXPLAIN compiles the
    // statement without executing an insert, even for a read-only backup.
    Read(@"explain insert into incidents(id) values(1)
     on conflict(id) where z is null and ended is null do nothing");
    Columns("clock_events","seq,at,delta");
    GeneratedKey("clock_events","seq");
    Index("clock_events","clock_time","at");
    Columns("ledger","key,high,safe");
    Key("ledger","key");
    if(Read("select 1 from ledger where key is not 1 limit 1")!=null||
       Read("select high from ledger where key=1") is not long h||h<0||h==long.MaxValue||
       Read("select safe from ledger where key=1") is not long s||s<0||s>DateTimeOffset.MaxValue.ToUnixTimeSeconds())
     throw Incompatible("invalid reading sequence or clock ledger");
    high=h;safe=s;
   }
   if(version==121&&HasTable("policies"))throw Incompatible("unexpected policy table");
   if(version==SchemaVersion){
    Columns("policies","id,first_seq,at,revision,limits_json,source,actor");
    Key("policies","id,first_seq,revision");
    if(Read("select 1 from policies where typeof(first_seq)<>'integer' or first_seq not between 1 and $next limit 1",("$next",high+1))!=null)
     throw Incompatible("invalid policy sequence");
   }
   if(HasTable("resume_boundaries")){
    Columns("resume_boundaries","id,after_seq");
    Key("resume_boundaries","id");
    if(Read("select 1 from resume_boundaries where typeof(after_seq)<>'integer' or after_seq not between 0 and $high limit 1",("$high",high))!=null)
     throw Incompatible("invalid resume sequence");
   }
   OptionalTable("status","id,since,last,good,prev,rtt","id");
   if(HasTable("device_uptime")){
    Columns("device_uptime","id,up_since,down_since");
    Key("device_uptime","id");
    if(Read(@"select 1 from device_uptime where (up_since is null)=(down_since is null) or
       (up_since is not null and (typeof(up_since)<>'integer' or up_since not between $min and $max)) or
       (down_since is not null and (typeof(down_since)<>'integer' or down_since not between $min and $max)) limit 1",
       ("$min",DateTimeOffset.MinValue.ToUnixTimeSeconds()),("$max",DateTimeOffset.MaxValue.ToUnixTimeSeconds()))!=null)
     throw Incompatible("invalid device uptime timestamp");
   }
   OptionalTable("coverage_start","id,t","id");
   OptionalTable("pending_removals","id","id");
   if(HasTable("device_activity")){
    Columns("device_activity","seq,id,t,actor,note,manual");
    GeneratedKey("device_activity","seq");
   }
   OptionalTable("monitoring_gaps","id,a,z,step,reason");
   OptionalTable("audit","t,actor,note");
   OptionalTable("pingdesk_build","id,schema_id,build","id");
   OptionalTable("pingdesk_backup","id,schema_id,source_build,created_by,kind,created_utc","id");

   bool hasConfig=HasTable("config"),hasUsers=HasTable("users");
   if(hasConfig){Columns("config","id,json");Key("config","id");}
   if(hasUsers){
    Columns("users","name,role,salt,hash");Key("users","name");
    if(Read(@"select 1 from pragma_index_list('users') as ix join pragma_index_xinfo(ix.name) as col
       where ix.origin='pk' and col.[key]=1 and col.name='name' and col.coll='NOCASE'")==null)
     throw Incompatible("missing case-insensitive account key");
    if(Read(@"select 1 from users where typeof(name)<>'text' or name='' or role is null or role not in ('Admin','Operator','Viewer')
       or typeof(salt)<>'blob' or length(salt)<>16 or typeof(hash)<>'blob' or length(hash)<>32 limit 1")!=null)
     throw Incompatible("unreadable account data");
   }
   bool requireSettings=version==SchemaVersion||!allowMinimalLegacy;
   if(requireSettings&&!hasConfig)throw Incompatible("missing configuration table");
   if(requireSettings&&!hasUsers)throw Incompatible("missing users table");
   Config? settings=null;
   if(hasConfig){
    if(Read("select 1 from config where id is not 1 limit 1")!=null)throw Incompatible("invalid configuration singleton");
    var json=Read("select json from config where id=1");
    if(json!=null){
     if(json is not string text||JsonSerializer.Deserialize<Config>(text,Json) is not {} cfg)
      throw Incompatible("unreadable configuration");
     try{
      cfg.ValidateEnvelope();
      if(cfg.Revision<1||cfg.Revision==int.MaxValue||cfg.NextId<1||cfg.NextId==int.MaxValue||
         cfg.Devices.Any(d=>d?.Groups==null||d.Id<1||d.Id>=cfg.NextId||string.IsNullOrWhiteSpace(d.Ip)||string.IsNullOrWhiteSpace(d.Name))||
         cfg.Devices.Select(d=>d.Id).Distinct().Count()!=cfg.Devices.Length||cfg.Groups.Any(g=>g==null||g.Id<1)||
         cfg.Groups.Select(g=>g.Id).Distinct().Count()!=cfg.Groups.Length)
       throw new Invalid("invalid configuration or device ID counter");
      cfg.ValidatePolicies();
     }catch(Invalid e){throw Incompatible(e.Message);}
     settings=cfg;
    }
   }
   if(!hasUsers&&settings!=null)throw Incompatible("missing users table for a configured installation");

   // These tables retain device IDs after a device leaves the configuration.
   // Their ID-leading keys and indexes allow endpoint lookups without scanning readings.
   string[] deviceTables=["samples","incidents","policies","status","device_activity","monitoring_gaps","pending_removals","resume_boundaries","device_uptime"];
   foreach(var table in deviceTables.Where(HasTable)){
    var min=Read($"select id from {table} order by id limit 1");
    var max=Read($"select id from {table} order by id desc limit 1");
    if(min==null)continue;
    if(settings==null)throw Incompatible("missing configuration for existing device data");
    if(min is not long lo||lo<1||max is not long hi||hi>=settings.NextId)
     throw Incompatible("device ID counter conflicts with "+table);
   }
   if(settings==null&&HasTable("audit")&&Read("select 1 from audit where note like 'Configuration %' limit 1")!=null)
    throw Incompatible("missing configuration for an existing installation");
   // Sequence trails device and time in the existing key. A single pass can
   // prove that no retained reading lies outside the ledger without adding an index.
   if(version>=121&&Read("select 1 from samples where typeof(seq)<>'integer' or seq not between 1 and $high limit 1",("$high",high))!=null)
    throw Incompatible("reading sequence conflicts with the ledger");
   return new(version,false,settings,high,safe,StructuralOnly:!hasConfig||!hasUsers);
  }catch(Exception e)when(e is JsonException or ArgumentException or InvalidOperationException or SqliteException{SqliteErrorCode:1}){
   throw Incompatible("unreadable settings or incompatible tables");
  }
 }
 void Upgrade(SqliteConnection c,Store store,bool prepared){
  long v=store.Version;
  bool legacy=!store.Fresh;
  if(v==SchemaVersion)return;
  if(legacy&&!prepared){
   using var bytes=c.Cmd("select page_count*page_size from pragma_page_count(),pragma_page_size()");
   long required=(v==121?1:4)*(long)bytes.ExecuteScalar()!+1073741824L;
   var drive=new DriveInfo(OperatingSystem.IsLinux()?Folder:Path.GetPathRoot(Folder)!);
   if(drive.AvailableFreeSpace<required)throw new IOException($"Upgrade requires {required:N0} free bytes for backup and migration.");
   var path=Backup(kind:"upgrade");
   Console.WriteLine("Verified pre-upgrade backup: "+path);
  }
  // SQLite recovers an interrupted transaction on the next open. Do not publish
  // a version marker until both copies and the rebuilt indexes have been checked.
  using var sync=c.Cmd("pragma synchronous=FULL; pragma temp_store=FILE;");
  sync.ExecuteNonQuery();
  using var tx=c.BeginTransaction();
  object? Run(string sql){
   using var cmd=c.Cmd(sql);cmd.Transaction=tx;return cmd.ExecuteScalar();
  }
  if(v==0){
  if(legacy)Run(@"alter table samples rename to old_samples;
   alter table incidents rename to old_incidents; drop index if exists ongoing;");
  Run(Schema);
  if(legacy){
   Run(@"insert into samples(id,t,r,reason,step,seq)
    select id,t,r,reason,step,row_number() over(order by id,t) from old_samples;
    update ledger set high=(select count(*) from samples);
    insert into incidents(id,a,z,last,reason,lost,ended,elapsed,uncertain)
    select id,a,z,last,reason,lost,ended,max(0,coalesce(z,ended,last)-a)*1000,1 from old_incidents order by a,id;");
   // Stream comparisons in key order. EXCEPT would need another full temporary table.
   void Verify(string cols,string table,string order){
    using var old=c.Cmd($"select {cols} from old_{table} order by {order}");
    using var current=c.Cmd($"select {cols} from {table} order by {order}");
    old.Transaction=current.Transaction=tx;
    using var x=old.ExecuteReader();using var y=current.ExecuteReader();
    while(x.Read()){
     if(!y.Read())throw new Invalid("Missing migrated row.");
     for(int i=0;i<x.FieldCount;i++)if(!Equals(x.GetValue(i),y.GetValue(i)))throw new Invalid("Migration mismatch in "+table);
    }
    if(y.Read())throw new Invalid("Unexpected migrated row.");
   }
   Verify("id,t,r,reason,step","samples","id,t");
   Verify("id,a,z,last,reason,lost,ended","incidents","id,a");
   Run("drop table old_samples;drop table old_incidents;");
  }
  }
  Run($@"create table policies(id integer,first_seq integer,at integer,revision integer,limits_json text,source text,actor text,
   primary key(id,first_seq,revision)) without rowid; pragma user_version={SchemaVersion};");
  Run(StoreTables);
  if(legacy){
   high=(long)Run("select high from ledger")!;
   if(store.Settings is {} settings)RecordPolicies(c,tx,null,settings,new("Migration","Admin",DateTime.MaxValue));
  }
  if((string?)Run("pragma integrity_check")!="ok")throw new Invalid("Database migration failed integrity check.");
  tx.Commit();
 }
 public volatile bool SchedulerOnline;
 public volatile string? AcceptancePath;
 public Db(string folder,bool maintenanceOnly=false,bool prepared=false,bool requireExisting=false){
  Folder=folder;
  string database=Path.Combine(folder,"PingDesk.db");
  bool existing=File.Exists(database);
  if((maintenanceOnly||requireExisting)&&!existing)
   throw new Invalid("Existing database missing. Check the data path or restore its verified backup in a separate data directory.");
  Directory.CreateDirectory(folder);
  connection=new SqliteConnectionStringBuilder{DataSource=database,DefaultTimeout=20,Mode=existing?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadWriteCreate}.ToString();
  using var db=Open();
  var store=ValidateStore(db,allowEmpty:!existing);
  State=store.Settings??new(1,1,5,90,100,[],[]);
  if(maintenanceOnly)return;
  high=store.High;
  Upgrade(db,store,prepared);
  anchorTick=observedTick=Environment.TickCount64;
  anchorUtc=observedUtc=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
  // A long shutdown and a forward correction are indistinguishable on startup.
  if(store.Safe>0&&Time-store.Safe>=86400)anchorUtc=store.Safe*1000;
  History=new(high);
  using(var cmd=db.Cmd("PRAGMA journal_mode=WAL;"+StoreTables))cmd.ExecuteNonQuery();
  using(var boundaries=db.Cmd("select id,after_seq from resume_boundaries"))
  using(var reader=boundaries.ExecuteReader()){
   var devices=State.Devices.Select(d=>d.Id).ToHashSet();
   while(reader.Read()){
    int id=reader.GetInt32(0);
    if(devices.Contains(id))resumedAfter[id]=reader.GetInt64(1);
   }
  }
  using(var stamp=db.Cmd(@"create table if not exists pingdesk_build(id integer primary key,schema_id integer,build text);
   insert or replace into pingdesk_build values(1,$s,$b)",("$s",SchemaVersion),("$b",Build)))stamp.ExecuteNonQuery();
 }
 public SqliteConnection Open(){var c=new SqliteConnection(connection);c.Open();using var q=c.Cmd("PRAGMA busy_timeout=20000;PRAGMA synchronous=NORMAL;PRAGMA temp_store=FILE;");q.ExecuteNonQuery();return c;}
 public sealed record BackupInfo(long Schema,string SourceBuild,string CreatedBy,string Kind,long CreatedUtc){
  internal bool StructuralOnly{get;init;}
  public string Verification=>StructuralOnly?"structural-only":Schema==SchemaVersion?"compatible-policy-checked":"compatible-for-upgrade";
 }
 static SqliteConnection OpenBackup(string path,SqliteOpenMode mode,int timeout=30){
  var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=mode,Pooling=false,DefaultTimeout=timeout}.ToString());
  try{c.Open();return c;}catch{c.Dispose();throw;}
 }
 public static BackupInfo InspectBackup(string path)=>InspectBackup(path,default);
 static BackupInfo InspectBackup(string path,CancellationToken stop){
  stop.ThrowIfCancellationRequested();
  using var c=OpenBackup(Path.GetFullPath(path),SqliteOpenMode.ReadOnly,stop.CanBeCanceled?1:30);
  // This dedicated, unpooled connection owns the handler until it is closed.
  if(stop.CanBeCanceled)SQLitePCL.raw.sqlite3_progress_handler(c.Handle!,4096,_=>stop.IsCancellationRequested?1:0,null);
  try{return VerifyContents(c,stop);}
  catch(Exception)when(stop.IsCancellationRequested){throw new OperationCanceledException(stop);}
 }
 static BackupInfo VerifyContents(SqliteConnection c,CancellationToken stop){
  using var test=c.Cmd("pragma quick_check");
  if((string?)test.ExecuteScalar()!="ok")throw new Invalid("Backup failed SQLite quick_check.");
  var store=ValidateStore(c,allowMinimalLegacy:true);
  if(store.Version==SchemaVersion)VerifyPolicyHistory(c,stop);
  return BackupMetadata(c,store.Version) with{StructuralOnly=store.StructuralOnly};
 }
 sealed class InvalidBackupPolicy():Invalid("Backup contains an unreadable or invalid historical threshold policy.");
 // Only inspect the isolated copy. Startup and cached slot metadata checks
 // must not deserialize every historical policy.
 static void VerifyPolicyHistory(SqliteConnection c,CancellationToken stop){
  using var q=c.Cmd("select at,revision,limits_json,source from policies");
  using var rows=q.ExecuteReader();
  while(rows.Read()){
   stop.ThrowIfCancellationRequested();
   if(rows.GetValue(0) is not long||rows.GetValue(1) is not long revision||revision is <1 or >int.MaxValue||
      rows.GetValue(2) is not string json||rows.GetValue(3) is not string)throw new InvalidBackupPolicy();
   try{
    var p=JsonSerializer.Deserialize<Limits>(json,Json);
    if(p==null||!p.ValidThresholds())throw new InvalidBackupPolicy();
    if(p.Consecutive is >=1 and <=100)continue;
    // v1.3.0–1.3.3 also used schema 122. Their effective policies omitted
    // consecutive entirely. Explicit zero was never a valid resolved value.
    if(p.Consecutive!=0)throw new InvalidBackupPolicy();
    using var doc=JsonDocument.Parse(json);
    if(doc.RootElement.EnumerateObject().Any(k=>k.Name.Equals("consecutive",StringComparison.OrdinalIgnoreCase)))
     throw new InvalidBackupPolicy();
   }catch(JsonException){throw new InvalidBackupPolicy();}
  }
 }
 static BackupInfo BackupMetadata(SqliteConnection c,long schema){
  using var exists=c.Cmd("select count(*) from sqlite_schema where type='table' and name='pingdesk_backup'");
  if((long)exists.ExecuteScalar()! == 0)return new(schema,"unknown","unknown","unmarked",0);
  using var q=c.Cmd("select schema_id,source_build,created_by,kind,created_utc from pingdesk_backup where id=1");
  using var r=q.ExecuteReader();
  if(!r.Read()||Enumerable.Range(0,5).Any(r.IsDBNull)||r.GetInt64(0)!=schema)
   throw new Invalid("Incomplete or inconsistent backup metadata.");
  return new(schema,r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt64(4));
 }
 // File.Move(overwrite:false) can race on Linux. Ask the kernel to test
 // destination absence and publish in a single rename (RENAME_NOREPLACE).
 [System.Runtime.InteropServices.DllImport("libc",EntryPoint="renameat2",SetLastError=true)]
 static extern int RenameExclusive(int fromDir,string from,int toDir,string to,uint flags);
 static void PublishBackup(string temp,string final){
  if(!OperatingSystem.IsLinux()){File.Move(temp,final,overwrite:false);return;}
  const int cwd=-100;
  const uint noReplace=1;
  if(RenameExclusive(cwd,temp,cwd,final,noReplace)!=0){
   var error=new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
   throw new IOException("Cannot publish backup without overwriting: "+error.Message,error);
  }
 }
 public sealed record BackupTiming(string Kind,long CopyMs,long VerifyMs);
 public volatile BackupTiming? LastAutomaticCopy;
 internal sealed class BackupSpaceException():IOException("Insufficient space for backup.");
 internal static void CheckBackupSpace(long available,long pages,long pageSize){
  if(available-1024L*1024*1024<checked(pages*pageSize))throw new BackupSpaceException();
 }
 // A deferred read pins the WAL snapshot across steps, even on a busy monitor.
 static void CopySnapshot(SqliteConnection source,SqliteConnection destination,CancellationToken stop,string? checkSpaceAt){
  stop.ThrowIfCancellationRequested();
  using var snapshot=source.BeginTransaction(deferred:true);
  using(var pin=source.Cmd("select high from ledger")){pin.Transaction=snapshot;pin.ExecuteScalar();}
  if(checkSpaceAt!=null){
   // The main file length alone misses committed pages still in the WAL.
   using var pages=source.Cmd("pragma page_count");
   using var size=source.Cmd("pragma page_size");
   pages.Transaction=size.Transaction=snapshot;
   var drive=new DriveInfo(OperatingSystem.IsLinux()?checkSpaceAt:Path.GetPathRoot(checkSpaceAt)!);
   CheckBackupSpace(drive.AvailableFreeSpace,(long)pages.ExecuteScalar()!,(long)size.ExecuteScalar()!);
  }
  using var handle=SQLitePCL.raw.sqlite3_backup_init(destination.Handle!,"main",source.Handle!,"main");
  if(handle==null||handle.IsInvalid)throw new Invalid("Could not start the online backup.");
  while(true){
   stop.ThrowIfCancellationRequested();
   var code=SQLitePCL.raw.sqlite3_backup_step(handle,128);
   if(code==SQLitePCL.raw.SQLITE_DONE)break;
   if(code!=SQLitePCL.raw.SQLITE_OK)throw new IOException("Online backup copy failed (SQLite "+code+").");
  }
 }
 public string Backup(string? dest=null,string kind="manual")=>Backup(dest,kind,null);
 internal string WebBackup(CancellationToken stop)=>Backup(null,"manual",null,stop:stop,web:true);
 string Backup(string? dest,string kind,long? created,Action<string,string,BackupInfo>? publish=null,CancellationToken stop=default,bool web=false){
  stop.ThrowIfCancellationRequested();
  if(publish==null&&dest!=null&&(File.Exists(dest)||Directory.Exists(dest)))throw new Invalid("Choose a new backup filename.");
  if(dest==null)Directory.CreateDirectory(BackupDir);
  var dir=dest==null?BackupDir:Path.GetDirectoryName(Path.GetFullPath(dest))!;
  if(web&&File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Unsafe backup directory.");
  var temp=Path.Combine(dir,$".pingdesk-{Guid.NewGuid():N}.partial");
  var options=new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.Write};
  if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
  using(File.Open(temp,options)){}
  try{
   BackupInfo info;
   var timer=System.Diagnostics.Stopwatch.StartNew();
   using(var to=OpenBackup(temp,SqliteOpenMode.ReadWrite)){
    if(publish==null&&!web){
     using var source=Open();
     source.BackupDatabase(to);
    }else{
     // Use a short busy timeout on this unpooled reader only.
     using var source=OpenBackup(Path.Combine(Folder,"PingDesk.db"),SqliteOpenMode.ReadOnly,timeout:1);
     CopySnapshot(source,to,stop,web?dir:null);
    }
    stop.ThrowIfCancellationRequested();
    // Publish a self-contained file. A WAL or SHM cannot travel with a rename.
    using var mode=to.Cmd("pragma journal_mode=DELETE");
    if(!string.Equals((string?)mode.ExecuteScalar(),"delete",StringComparison.OrdinalIgnoreCase))throw new Invalid("Cannot make a standalone backup.");
    long schema=VersionOf(to);
    using var exists=to.Cmd("select count(*) from sqlite_schema where type='table' and name='pingdesk_build'");
    string origin="unknown";
    if((long)exists.ExecuteScalar()!>0){
     using var get=to.Cmd("select build from pingdesk_build where id=1 and schema_id=$s",("$s",schema));
     origin=get.ExecuteScalar() as string??"unknown";
    }
    info=new(schema,origin,Build,kind,created??Time);
    using var stamp=to.Cmd(@"create table if not exists pingdesk_backup(id integer primary key,schema_id integer,source_build text,created_by text,kind text,created_utc integer);
     insert or replace into pingdesk_backup values(1,$s,$o,$b,$k,$t)",("$s",schema),("$o",origin),("$b",Build),("$k",kind),("$t",info.CreatedUtc));
    stamp.ExecuteNonQuery();
   }
   long copied=timer.ElapsedMilliseconds;
   if(InspectBackup(temp,stop)!=info)throw new Invalid("Backup verification failed.");
   stop.ThrowIfCancellationRequested();
   if(publish!=null)LastAutomaticCopy=new(kind,copied,timer.ElapsedMilliseconds-copied);
   string prefix=kind=="upgrade"?$"Before-{SchemaVersion}":"Manual";
   var final=Path.GetFullPath(dest??Path.Combine(dir,$"{prefix}-schema{info.Schema}-by-v{AppVersion}-{DateTime.UtcNow:yyyyMMdd-HHmmss}Z-{Guid.NewGuid():N}.db"));
   if(publish==null){
    if(new[]{"","-wal","-shm","-journal"}.Any(s=>File.Exists(final+s)))throw new Invalid("Choose a new backup filename without existing SQLite files.");
    PublishBackup(temp,final);
   }else publish(temp,final,info);
   return final;
  }finally{
   foreach(string suffix in new[]{"","-wal","-shm","-journal"}){
    try{File.Delete(temp+suffix);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){Console.Error.WriteLine("Could not remove staging file: "+temp+suffix);}
   }
  }
 }
 string BackupDir=>Path.Combine(Folder,"Backups");
 sealed class BackupSlot(string name,string kind){
  public string Name=>name;
  public string Kind=>kind;
  public volatile RollingBackup? Verified;
  public DateTime Period(DateTime date)=>kind=="weekly"?date.Date.AddDays(-(((int)date.DayOfWeek+6)%7)):date.Date;
 }
 readonly BackupSlot Daily=new("Daily","daily"),Weekly=new("Weekly","weekly");
 sealed record BackupFile(long Length,DateTime Created,DateTime Written);
 sealed record RollingBackup(BackupFile File,BackupInfo Stamp);
 sealed class BackupCollision(string path,Exception? inner=null):IOException(
  $"Backup destination is occupied by an unverified file or SQLite sidecar: {path}",inner);
 sealed class FutureBackup(string path):IOException($"Backup is from a future local period: {path}");
 // Never wait for the copy slot while holding Gate. Rotation takes Gate at publication.
 readonly SemaphoreSlim backupGate=new(1,1);
 internal bool TryReserveBackup()=>backupGate.Wait(0);
 internal void ReleaseBackup()=>backupGate.Release();
 string SlotPath(BackupSlot slot)=>Path.Combine(BackupDir,slot.Name+".db");
 static FileAttributes? Attributes(string path){
  try{return File.GetAttributes(path);}
  catch(FileNotFoundException){return null;}
  catch(DirectoryNotFoundException){return null;}
 }
 static BackupFile? IdentifySlot(string path){
  if(new[]{"-wal","-shm","-journal"}.Any(s=>Attributes(path+s)!=null))throw new BackupCollision(path);
  var attrs=Attributes(path);
  if(attrs==null)return null;
  if((attrs.Value&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw new BackupCollision(path);
  var file=new FileInfo(path);
  if(file.Length==0)throw new BackupCollision(path);
  return new(file.Length,file.CreationTimeUtc,file.LastWriteTimeUtc);
 }
 static BackupInfo ReadBackupStamp(string path){
  using var c=OpenBackup(path,SqliteOpenMode.ReadOnly,timeout:1);
  return BackupMetadata(c,VersionOf(c));
 }
 static RollingBackup? ReadSlot(string path,BackupSlot slot,bool verify=false,CancellationToken stop=default){
  var file=IdentifySlot(path);
  if(file==null)return null;
  BackupInfo stamp;
  try{
   stamp=verify?InspectBackup(path,stop):ReadBackupStamp(path);
   if(stamp.StructuralOnly||stamp.Kind!=slot.Kind||stamp.CreatedUtc<=0||file!=IdentifySlot(path))throw new BackupCollision(path);
   _=DateTimeOffset.FromUnixTimeSeconds(stamp.CreatedUtc);
  }catch(Exception e)when(e is Invalid or SqliteException or InvalidCastException or InvalidOperationException
   or ArgumentOutOfRangeException or FormatException or OverflowException){
   throw new BackupCollision(path,e);
  }
  return new(file,stamp);
 }
 string? LatestBackup(BackupSlot slot){
  var verified=slot.Verified;
  if(verified==null)return null;
  var path=SlotPath(slot);
  try{
   var saved=DateTimeOffset.FromUnixTimeSeconds(verified.Stamp.CreatedUtc).LocalDateTime;
   return slot.Period(saved)<=slot.Period(DateTime.Now)&&IdentifySlot(path)==verified.File?Path.GetFileName(path):null;
  }
  catch(Exception e)when(e is IOException or UnauthorizedAccessException){return null;}
 }
 public string? LatestBackup()=>LatestBackup(Daily);
 public string? LatestWeeklyBackup()=>LatestBackup(Weekly);
 internal void AutomaticBackup(DateTimeOffset now,CancellationToken stop=default){
  if(!TryReserveBackup())return; // A busy rotation is retried on the next maintenance pass.
  try{
   List<Exception> failures=[];
   List<string> errors=[];
   foreach(var slot in new[]{Daily,Weekly}){
    stop.ThrowIfCancellationRequested();
    try{RefreshBackup(slot,now,stop);}
    catch(Exception e)when(e is not OperationCanceledException){
     failures.Add(new IOException($"{slot.Name} backup failed.",e));
     errors.Add(e switch{
      InvalidBackupPolicy=>$"{slot.Name} backup failed historical threshold policy verification. Check the service log.",
      BackupCollision=>$"{slot.Name} backup destination is occupied. Check Backups.",
      FutureBackup=>$"{slot.Name} backup is dated in the future. Check the server clock and Backups.",
      _=>$"{slot.Name} backup failed. Check disk space and the service log."
     });
    }
   }
   lock(Gate)BackupError=State.AutomaticBackupsEnabled&&errors.Count>0?string.Join(" ",errors):null;
   if(failures.Count>0)throw new AggregateException(failures);
  }finally{ReleaseBackup();}
 }
 void RefreshBackup(BackupSlot slot,DateTimeOffset now,CancellationToken stop){
  var path=SlotPath(slot);
  var cached=slot.Verified;
  RollingBackup? previous;
  try{
   var identity=IdentifySlot(path);
   previous=identity==cached?.File?cached:ReadSlot(path,slot,verify:true,stop:stop);
   if(previous!=null){
    var saved=DateTimeOffset.FromUnixTimeSeconds(previous.Stamp.CreatedUtc).LocalDateTime;
    if(slot.Period(saved)>slot.Period(now.LocalDateTime))throw new FutureBackup(path);
   }
   slot.Verified=previous;
  }catch{
   slot.Verified=null;
   throw;
  }
  if(now.LocalDateTime.Hour<2||!State.AutomaticBackupsEnabled||State.Devices.Length==0)return;
  if(previous!=null){
   var saved=DateTimeOffset.FromUnixTimeSeconds(previous.Stamp.CreatedUtc).LocalDateTime;
   if(slot.Period(saved)==slot.Period(now.LocalDateTime))return;
   slot.Verified=null;
   if(ReadSlot(path,slot,verify:true,stop:stop)!=previous)throw new BackupCollision(path);
   slot.Verified=previous;
  }
  var drive=new DriveInfo(OperatingSystem.IsLinux()?Folder:Path.GetPathRoot(Folder)!);
  if(drive.AvailableFreeSpace<new FileInfo(Path.Combine(Folder,"PingDesk.db")).Length+1024L*1024*1024)throw new IOException("Insufficient space for backup.");
  Directory.CreateDirectory(BackupDir);
  Backup(path,slot.Kind,now.ToUnixTimeSeconds(),(temp,final,stamp)=>{
   if(ReadSlot(final,slot)!=previous)throw new BackupCollision(final);
   while(!Monitor.TryEnter(Gate,100))stop.ThrowIfCancellationRequested();
   try{
    stop.ThrowIfCancellationRequested();
    if(!State.AutomaticBackupsEnabled||State.Devices.Length==0)return;
    if(IdentifySlot(final)!=previous?.File)throw new BackupCollision(final);
    // Both paths are in the same directory. Keep the old name until the
    // verified replacement can be installed by one filesystem operation.
    if(previous==null)PublishBackup(temp,final);
    else File.Move(temp,final,overwrite:true);
    var published=IdentifySlot(final);
    slot.Verified=published==null?null:new(published,stamp);
   }finally{Monitor.Exit(Gate);}
  },stop);
 }
 public void OnStart(){
  using var db=Open();
  using var tx=db.BeginTransaction();
  var now=Time;
  using var cmd=db.Cmd("update incidents set ended=last,uncertain=1 where z is null and ended is null; delete from status; insert or ignore into coverage_start values(1,$t)",("$t",now));
  cmd.Transaction=tx;cmd.ExecuteNonQuery();
  foreach(var d in State.Devices){
   using var q=db.Cmd("select max(t) from samples where id=$id",("$id",d.Id));
   q.Transaction=tx;
   if(d.Paused){
    using var pause=db.Cmd("select 1 from monitoring_gaps where id=$i and z is null",("$i",d.Id));
    pause.Transaction=tx;
    if(pause.ExecuteScalar()==null)Gap(db,tx,d.Id,now,null,0,"Paused");
   }else if(q.ExecuteScalar() is long last && last<now-1){
    // A resume can commit before the first new reading. Never cover a
    // recorded pause, or duplicate the same downtime after another restart.
    using var prior=db.Cmd(@"select a,coalesce(z,$end) from monitoring_gaps
     where id=$id and step=0 and a<=$end and (z is null or z>$last) order by a",
     ("$id",d.Id),("$last",last),("$end",now-1));
    prior.Transaction=tx;
    List<(long,long)> covered=[];
    using(var rows=prior.ExecuteReader())
     while(rows.Read())covered.Add((rows.GetInt64(0),rows.GetInt64(1)));
    foreach(var (a,z) in GapRanges.Uncovered([(last+1,now-1)],covered))
     Gap(db,tx,d.Id,a,z,0,"Service gap");
   }
  }
  tx.Commit();
  Health.Devices.Clear();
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
   using var q=db.Cmd(@"insert into pending_removals(id) values($id); delete from device_activity where id=$id;
    delete from monitoring_gaps where id=$id; delete from device_uptime where id=$id",("$id",id));q.Transaction=tx;q.ExecuteNonQuery();
  }
 }
 public Config Save(Config next,Session actor){
  lock(Gate){
   var old=State;
   if(old.Revision!=next.Revision)throw new Conflict();
   next.ValidateEnvelope();
   next=next with{AutomaticBackups=next.AutomaticBackups??old.AutomaticBackups};
   if(next.AutomaticBackupsEnabled!=old.AutomaticBackupsEnabled&&actor.Role!="Admin")
    throw new Invalid("Only an administrator can change automatic backups.");
   if(next.AutomaticBackupsEnabled==old.AutomaticBackupsEnabled)
    next=next with{AutomaticBackups=old.AutomaticBackups};
   if(actor.Role!="Admin"&&(next.Keep!=old.Keep||next.Interval!=old.Interval||next.Limits!=old.Limits||next.Limit!=old.Limit||old.Devices.Any(x=>!next.Devices.Any(d=>d.Id==x.Id))))throw new Invalid("Only an administrator can remove devices or change server settings.");
   var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var ids=new HashSet<int>();
   foreach(var g in next.Groups){
    ValidateName(g.Name);
    if(g.Id<1||!ids.Add(g.Id)||!names.Add(g.Name.Trim())||g.Parent!=0&&!next.Groups.Any(p=>p.Id==g.Parent&&p.Parent==0))throw new Invalid("Check group names and nesting.");
   }
   names.Clear();var deviceIds=new HashSet<int>();var highest=old.NextId-1;
   for(int i=0;i<next.Devices.Length;i++){
    var d=next.Devices[i];
    try{ValidateHost(d.Ip);}catch(Invalid e){throw new Invalid($"Device {i+1} ({d.Ip}): {e.Message}");}
    d.Info?.Validate();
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
   var stopped=old.Devices.Where(o=>!result.Devices.Any(n=>n.Id==o.Id&&n.Paused==o.Paused)).ToArray();
   foreach(var d in stopped){
    var stamp=DateTimeOffset.UtcNow;
    using var q=db.Cmd("update incidents set ended=$t,end_ms=$ms,elapsed=coalesce(max(0,$tick-tick),elapsed) where id=$i and z is null and ended is null;delete from status where id=$i",("$i",d.Id),("$t",stamp.ToUnixTimeSeconds()),("$ms",stamp.Millisecond),("$tick",Environment.TickCount64));
    q.Transaction=tx;q.ExecuteNonQuery();
   }
   using(var q=db.Cmd("insert into audit values($t,$a,$n)",("$t",Time),("$a",actor.Name),("$n",$"Configuration {result.Revision}, {result.Devices.Length} devices"))){q.Transaction=tx;q.ExecuteNonQuery();}
   foreach(var d in result.Devices){
    var previous=old.Devices.FirstOrDefault(x=>x.Id==d.Id);
    if(d.Paused&&previous?.Paused!=true)Gap(db,tx,d.Id,Time,null,0,"Paused");
    if(!d.Paused&&previous?.Paused==true){
     using var resume=db.Cmd("update monitoring_gaps set z=$z where id=$id and z is null",("$id",d.Id),("$z",Time-1));
     resume.Transaction=tx;resume.ExecuteNonQuery();
    }
   }
   TrackChanges(db,tx,old,result,actor);
   var intervals=result.Devices.Where(d=>!d.Paused).ToDictionary(d=>d.Id,d=>result.Policy(d).Interval);
   // A probe cannot cross the configuration boundary while reserving its sequence.
   lock(ordering){
    RecordPolicies(db,tx,old,result,actor);
    foreach(var d in stopped){
     string sql;
     if(!deviceIds.Contains(d.Id))sql="delete from resume_boundaries where id=$id";
     else if(d.Paused)sql="insert or replace into resume_boundaries values($id,$high)";
     else continue;
     using var boundary=db.Cmd(sql,("$id",d.Id),("$high",high));
     boundary.Transaction=tx;boundary.ExecuteNonQuery();
    }
    tx.Commit();
    // Retire at publication, even if a pause and resume both fit between scheduler polls.
    long retiredAt=System.Diagnostics.Stopwatch.GetTimestamp();
    foreach(var (id,schedule) in schedules){
     if(intervals.GetValueOrDefault(id)==schedule.Step)continue;
     schedule.Retire(retiredAt);
     schedules.Remove(id);
    }
    foreach(var d in stopped){
     Health.Devices.TryRemove(d.Id,out _);
     if(!deviceIds.Contains(d.Id))resumedAfter.Remove(d.Id);
     else if(d.Paused)resumedAfter[d.Id]=high;
    }
    State=result;
    if(!result.AutomaticBackupsEnabled)BackupError=null;
    return result;
   }
  }
 }
 static void Gap(SqliteConnection db,SqliteTransaction tx,int id,long a,long? z,int step,string reason){
  using var gap=db.Cmd("insert into monitoring_gaps values($id,$a,$z,$s,$r)",("$id",id),("$a",a),("$z",z),("$s",step),("$r",reason));
  gap.Transaction=tx;gap.ExecuteNonQuery();
 }
 public void Append(List<Sample> samples){
  lock(Gate){
   using var db=Open();using var tx=db.BeginTransaction();
   List<Sample> saved=[];
   List<Sample> live=[];
   Dictionary<int,SchedulerHealth.Progress> staged=[];
   int discarded=0;
   foreach(var p in samples){
    if(p.Committed)continue;
    var device=State.Devices.FirstOrDefault(d=>d.Id==p.Id);
    if(device==null){discarded++;continue;}
    if(p.Skipped>0){
     Gap(db,tx,p.Id,p.At,p.At+(p.Skipped-1)*p.Step,p.Step,p.Why);
     continue;
    }
    if(p.Sequence==0){lock(ordering)p.Sequence=checked(++high);}
    using var q=db.Cmd("insert into samples values($i,$t,$r,$w,$s,$seq,$ms) on conflict(id,t,seq) do nothing",("$seq",p.Sequence),("$ms",p.Millisecond),("$i",p.Id),("$t",p.At),("$r",p.Rtt),("$w",p.Why),("$s",p.Step));
    q.Transaction=tx;
    if(q.ExecuteNonQuery()==0)continue;
    q.Parameters.AddWithValue("$tick",p.Tick);
    saved.Add(p);
    // A queued reading can outlive a pause and resume. Keep it in history without applying it to the current run.
    if(device.Paused||p.Sequence<=resumedAfter.GetValueOrDefault(p.Id))continue;
    live.Add(p);
    // Late completions belong in history and can interrupt a streak, but
    // must never rewind the current status, incident or freshness clock.
    if(!staged.TryGetValue(p.Id,out var pending))
     staged[p.Id]=pending=Health.Devices.TryGetValue(p.Id,out var progress)?progress.Copy():new();
    var recent=pending.Recent;
    long prior=recent.Count==0?0:recent[^1].Sequence;
    pending.Record(p);
    if(p.Sequence<=prior)continue;
    // Keep check errors in history without changing the last known status or any open incident.
    if(p.Rtt==null&&Sample.IsCheckError(p.Why))continue;
    q.CommandText=@"insert into status values($i,$t,$t,$r is not null,case when $r is not null then $t end,$r)
    on conflict(id) do update set since=case when good<>excluded.good then $t else since end,last=$t,good=excluded.good,prev=coalesce(excluded.prev,prev),rtt=coalesce($r,rtt)";
    q.ExecuteNonQuery();
    if(p.Rtt!=null){
     q.CommandText="update incidents set z=$t,end_ms=$ms,elapsed=max(0,$tick-tick) where id=$i and z is null and ended is null";q.ExecuteNonQuery();
     q.CommandText=@"insert into device_uptime(id,up_since) values($i,$t)
      on conflict(id) do update set up_since=excluded.up_since,down_since=null
      where device_uptime.down_since is not null";
     q.ExecuteNonQuery();
    }else{
     q.CommandText="update incidents set last=$t,lost=lost+1,elapsed=max(0,$tick-tick) where id=$i and z is null and ended is null";
     if(q.ExecuteNonQuery()==0){q.CommandText="insert into incidents(id,a,last,reason,lost,start_ms,tick,elapsed) values($i,$t,$t,$w,1,$ms,$tick,0)";q.ExecuteNonQuery();}
     // Raw incidents include every network miss until a reply. Confirmed
     // offline needs uninterrupted evidence in this monitoring activation.
     int first=recent.Count-1;
     while(first>0&&recent[first-1].Rtt==null&&!Sample.IsCheckError(recent[first-1].Why))first--;
     if(recent.Count-first>=State.Policy(device).Misses){
      q.Parameters.AddWithValue("$down",recent[first].At);
      q.CommandText=@"insert into device_uptime(id,down_since) values($i,$down)
       on conflict(id) do update set up_since=null,down_since=excluded.down_since where device_uptime.down_since is null";
      q.ExecuteNonQuery();
     }
    }
   }
   using(var mark=db.Cmd("update ledger set high=$h,safe=$s",("$h",Interlocked.Read(ref high)),("$s",SafeTime))){
    mark.Transaction=tx;mark.ExecuteNonQuery();
   }
   History.Publish(tx,saved);
   foreach(var p in samples)p.Committed=true;
   Interlocked.Add(ref Health.Persisted,saved.Count);
   foreach(var p in live)Health.Saved(p);
   Interlocked.Add(ref Health.Discarded,discarded);
   Interlocked.Exchange(ref LastWrite,Time);
  }
 }
 public sealed record CleanupReport(long Finished,long Samples,long Incidents,int PreservedIds);
 public volatile CleanupReport? LastCleanup;

 public void Clean(CancellationToken ct){
  if(ct.IsCancellationRequested)return;
  using var c=Open();
  // This is only a work list. Never decide whether to delete from this snapshot.
  HashSet<int> ids=[..State.Devices.Select(d=>d.Id)];
  using(var q=c.Cmd(@"with recursive ids(n) as (
    select min(id) from samples union all select (select min(id) from samples where id>n) from ids where n is not null)
    select n from ids where n is not null union all select id from pending_removals")){
   using var rd=q.ExecuteReader();while(rd.Read())ids.Add(rd.GetInt32(0));
  }
  long samples=0,incidents=0;
  int preserved=0;
  const int batch=10000;
  // Other connections (including Save) advance data_version. This connection
  // never edits config. Reuse parsed membership only while it is unchanged.
  long version=-1;
  HashSet<int> active=[];
  int keep=0;
  long Cutoff(SqliteTransaction tx){
   using var stamp=c.Cmd("pragma data_version");stamp.Transaction=tx;
   long current=(long)stamp.ExecuteScalar()!;
   if(current!=version){
    using var read=c.Cmd("select json from config where id=1");read.Transaction=tx;
    var config=read.ExecuteScalar() is string json?JsonSerializer.Deserialize<Config>(json,Json):null;
    keep=config?.Keep??0;
    active=config?.Devices.Select(d=>d.Id).ToHashSet()??[];
    version=current;
   }
   return keep is >=1 and <=3650?SafeTime-keep*86400L:long.MinValue;
  }
  foreach(int id in ids){
   while(true){
    ct.ThrowIfCancellationRequested();
    // Reserve the SQLite writer before reading configuration or removal intent.
    using var tx=c.BeginTransaction(deferred:false);
    long cutoff=Cutoff(tx);
    using var pending=c.Cmd("select 1 from pending_removals where id=$i",("$i",id));
    pending.Transaction=tx;
    bool removed=pending.ExecuteScalar()!=null;
    if(cutoff==long.MinValue||active.Contains(id)==removed){
     preserved++;
     tx.Rollback();
     Console.Error.WriteLine($"Cleanup preserved device {id}: inconsistent configuration or missing removal record.");
     break;
    }
    int Delete(string sql){
     using var cmd=c.Cmd(sql,("$i",id),("$c",cutoff),("$n",batch));
     cmd.Transaction=tx;return cmd.ExecuteNonQuery();
    }
    string expiry=removed?"":"and t<$c";
    int readings=Delete($@"delete from samples where id=$i and (t,seq) in
      (select t,seq from samples where id=$i {expiry} order by t,seq limit $n)");
    int events=0;
    if(readings<batch){
     string ended=removed?"":"and a<$c and coalesce(z,ended,9223372036854775807)<$c";
     events=Delete($@"delete from incidents where incident in
       (select incident from incidents where id=$i {ended} limit $n)");
    }
    bool done=readings<batch&&events<batch;
    if(done&&removed){
     Delete("delete from policies where id=$i");
     Delete("delete from pending_removals where id=$i");
    }
    ct.ThrowIfCancellationRequested();
    if(readings>0)History.Prune(tx,id,removed?long.MaxValue:cutoff);
    else tx.Commit();
    samples+=readings;incidents+=events;
    if(done)break;
    if(ct.WaitHandle.WaitOne(25))ct.ThrowIfCancellationRequested();
   }
  }
  ct.ThrowIfCancellationRequested();
  using(var tx=c.BeginTransaction(deferred:false)){
   long cutoff=Cutoff(tx);
   if(cutoff!=long.MinValue){
    using var gaps=c.Cmd("delete from monitoring_gaps where z<$c",("$c",cutoff));gaps.Transaction=tx;gaps.ExecuteNonQuery();
    using var clocks=c.Cmd("delete from clock_events where at<$c",("$c",cutoff*1000));clocks.Transaction=tx;clocks.ExecuteNonQuery();
   }
   using var audit=c.Cmd("delete from audit where t<$c",("$c",SafeTime-365L*86400));audit.Transaction=tx;audit.ExecuteNonQuery();
   ct.ThrowIfCancellationRequested();tx.Commit();
  }
  LastCleanup=new(Time,samples,incidents,preserved);
 }
}
static class Sql {
 public static SqliteCommand Cmd(this SqliteConnection con,string sql,params (string Key,object? Value)[] args){
  var cmd=con.CreateCommand();cmd.CommandText=sql;foreach(var a in args)cmd.Parameters.AddWithValue(a.Key,a.Value??DBNull.Value);return cmd;
 }
}
