using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;

// One independent async loop per device. Configuration polling only starts
// and retires loops. It never waits for a device reply or a database write.
static class DeviceScheduler {
 record Worker(int Step,CancellationTokenSource Cancel,Task Job);
 public static async Task Run(Func<Config> settings,Func<Ping,Target,int,CancellationToken,Task> check,CancellationToken stop){
  var running=new Dictionary<int,Worker>();
  try{
   while(!stop.IsCancellationRequested){
    var cfg=settings();
    var active=cfg.Devices.Where(d=>!d.Paused).ToDictionary(d=>d.Id);
    int Interval(Target d)=>d.Interval==0?cfg.Policy(d).Interval:d.Interval;
    foreach(var (id,w) in running.ToArray()){
     if(w.Job.IsCompleted){
      running.Remove(id);w.Cancel.Dispose();await w.Job;
     }else if(!active.TryGetValue(id,out var d)||w.Step!=Interval(d))w.Cancel.Cancel();
    }
    int offset=0;
    foreach(var d in active.Values){
     if(running.ContainsKey(d.Id))continue;
     var cancel=CancellationTokenSource.CreateLinkedTokenSource(stop);
     var step=Interval(d);
     // Spread bulk additions across at most half a second to limit bursts.
     int stagger=offset++*Math.Min(5,500/active.Count);
     var job=Task.Run(()=>Loop(d,step,stagger,check,cancel.Token));
     running.Add(d.Id,new Worker(step,cancel,job));
    }
    await Task.Delay(100,stop);
   }
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
  finally{
   foreach(var w in running.Values)w.Cancel.Cancel();
   try{await Task.WhenAll(running.Values.Select(w=>w.Job));}
   finally{foreach(var w in running.Values)w.Cancel.Dispose();}
  }
 }
 static async Task Loop(Target d,int step,int stagger,Func<Ping,Target,int,CancellationToken,Task> check,CancellationToken stop){
  try{
   using var sender=new Ping();
   if(stagger>0)await Task.Delay(stagger,stop);
   long period=Stopwatch.Frequency*step;
   long due=Stopwatch.GetTimestamp();
   while(!stop.IsCancellationRequested){
    var started=Db.Time;
    await check(sender,d,step,stop);
    // Anchor to the scheduled start, not the reply. If a slow check overruns
    // its interval, skip missed slots rather than sending a catch-up burst.
    due+=period;
    long now=Stopwatch.GetTimestamp();
    if(due<=now)due+=((now-due)/period+1)*period;
    long left;
    while((left=due-Stopwatch.GetTimestamp())>0)
     await Task.Delay((int)Math.Ceiling(1000d*left/Stopwatch.Frequency),stop);
    // SQLite keys use whole UTC seconds. Avoid a collision across timer jitter.
    if(step==1&&Db.Time==started)
     await Task.Delay((int)(1000-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()%1000),stop);
   }
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
 }
}

class Monitoring(Db db,ILogger<Monitoring> log):BackgroundService {
 readonly Channel<Sample> queue=Channel.CreateBounded<Sample>(50000);
 async Task Probe(Ping ping,Target d,int step,CancellationToken stop){
  var t=Db.Time;double? rtt=null;string reason="";
  try{
   using var token=CancellationTokenSource.CreateLinkedTokenSource(stop);
   var cfg=db.State;
   var timeoutMs=cfg.Policy(cfg.Devices.First(x=>x.Id==d.Id)).Timeout;
   token.CancelAfter(timeoutMs+1000);
   var ip=IPAddress.TryParse(d.Ip,out var parsed)?parsed:(await Dns.GetHostAddressesAsync(d.Ip,token.Token)).OrderBy(x=>x.AddressFamily==AddressFamily.InterNetwork?0:1).First();
   if(ip.IsIPv6Multicast||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||ip.Equals(IPAddress.Broadcast))throw new InvalidOperationException();
   // Linux can use the system ping utility without raw sockets only with an empty payload.
   var payload=OperatingSystem.IsLinux()?Array.Empty<byte>():new byte[32];
   var timeout=TimeSpan.FromMilliseconds(timeoutMs);
   // PingReply.RoundtripTime is whole milliseconds. Time the call after DNS,
   // retaining the counter's resolution including local completion overhead.
   long start=Stopwatch.GetTimestamp();
   var reply=await ping.SendPingAsync(ip,timeout,payload,null,token.Token).ConfigureAwait(false);
   long elapsed=Stopwatch.GetTimestamp()-start;
   if(reply.Status==IPStatus.Success)rtt=(double)(elapsed*1000m/Stopwatch.Frequency);
   else reason=reply.Status switch{IPStatus.TimedOut=>"Request timed out",IPStatus.DestinationHostUnreachable=>"Host unreachable",IPStatus.DestinationNetworkUnreachable=>"Network unreachable",_=>reply.Status.ToString()};
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}
  catch(OperationCanceledException){reason="Request timed out";}
  catch(SocketException){reason="DNS lookup failed";}
  catch(Exception){reason="Local ping error";}
  await queue.Writer.WriteAsync(new(d.Id,t,rtt,reason,step),stop);
 }
 async Task Schedule(CancellationToken stop){
  try{await DeviceScheduler.Run(()=>db.State,Probe,stop);}
  finally{queue.Writer.TryComplete();}
 }
 async Task Persist(CancellationToken stop){
  List<Sample> pending=[];
  while(await queue.Reader.WaitToReadAsync()){
   if(!stop.IsCancellationRequested)await Task.Delay(130);
   while(pending.Count<1000&&queue.Reader.TryRead(out var p))pending.Add(p);
   while(pending.Count>0){
    try{db.Append(pending);pending.Clear();db.Fault=null;}
    catch(Exception e){
     if(db.Fault==null)log.LogError(e,"Database write failed");
     db.Fault="Storage error. Check server disk space and permissions.";
     if(stop.IsCancellationRequested)return;
     await Task.Delay(3000);
    }
   }
  }
 }
 async Task Maintenance(CancellationToken stop){
  while(!stop.IsCancellationRequested){
   try{await Task.Run(()=>db.Clean(stop),stop);}
   catch(Exception e)when(e is not OperationCanceledException){log.LogError(e,"History cleanup failed");}
   try{await Task.Run(()=>db.DailyBackup(),stop);}
   catch(Exception e)when(e is not OperationCanceledException){db.BackupError="Backup failed. Check disk space and the application log.";log.LogError(e,"Backup failed");}
   await Task.Delay(TimeSpan.FromHours(1),stop);
  }
 }
 protected override async Task ExecuteAsync(CancellationToken stop){
  db.OnStart();await Task.WhenAll(Schedule(stop),Persist(stop),Maintenance(stop));
 }
}
class Bin{
 public int N{get;set;}public int L{get;set;}public int P=>0;
 public double Sum{get;set;}public double? Peak{get;set;}public double? Low{get;set;}
 public long? Ts{get;set;}
}
class Summary {
 public int Sent{get;set;} public int Lost{get;set;} public int Success=>Sent-Lost;
 public double? Min{get;set;} public double? Max{get;set;}
 public long MinAt{get;set;}public long MaxAt{get;set;}
 public long Last{get;set;} public double? Value{get;set;} public string Why{get;set;}="";
 public string? Upstream{get;set;}
 public int High{get;set;}public double? Avg=>Success>0?sum/Success:null;
 public double? Jitter=>pairs>0?diff/pairs:null;
 public double? Loss=>Sent>0?100d*Lost/Sent:null;
 public long DownSecs{get;set;}public int Skip=>0;
 public int Miss{get;set;}public string Kind{get;set;}="hold";
 public long Since{get;set;} public long? Previous{get;set;}public double? PreviousValue{get;set;}
 public double? Median{get;set;}public double? P95{get;set;}
 public Bin[] Bins{get;}
 double sum,diff;int pairs;
 readonly long from,span;
 Dictionary<double,int>? dist;
 public Summary(long a,long z,int slots,bool stats=false){
  from=a;span=Math.Max(1,z-a+1);Bins=Enumerable.Range(1,slots).Select(_=>new Bin()).ToArray();if(stats)dist=new();
 }
 public void Add(long t,double? value,string why,int sec,double limit){
  var b=Bins[(int)Math.Clamp((t-from)*Bins.Length/span,0,Bins.Length-1)];
  b.Ts??=t;Sent++;Why=why;
  if(value is double v){
   if(Value.HasValue&&t-Last<=sec+3){diff+=Math.Abs(Value.Value-v);pairs++;}
   sum+=v;b.Sum+=v;b.N++;Miss=0;
   b.Low=Math.Min(b.Low??v,v);b.Peak=Math.Max(b.Peak??v,v);
   if(Min==null||Min>v){Min=v;MinAt=t;}
   if(Max==null||Max<v){Max=v;MaxAt=t;}
   if(v>limit)High++;
   if(dist!=null)dist[v]=dist.GetValueOrDefault(v)+1;
  }else{Lost++;Miss++;b.L++;DownSecs+=sec;}
  Last=t;Value=value;
 }
 public void Finish(){
  if(dist==null||Success==0)return;
  var sorted=dist.OrderBy(e=>e.Key).ToArray();dist=null;
  double rank(int n){foreach(var p in sorted){n-=p.Value;if(n<=0)return p.Key;}return 0;}
  Median=(rank((Success+1)/2)+rank((Success+2)/2))/2;P95=rank((int)Math.Ceiling(Success*.95));
 }
}
record Incident(int Id,long A,long? Z,string Why,int Lost,long? Ended,long Last,string? Upstream=null);
static class Readings {
 public static List<Incident> Events(SqliteConnection c,long a,long z,int[] ids,int cap=10000){
  List<Incident> rows=[];if(ids.Length==0)return rows;
  using var q=c.Cmd($"select id,a,z,reason,lost,ended,last from incidents where id in ({string.Join(",",ids)}) and a<=$z and coalesce(z,ended,$z)>=$a order by a desc limit {cap}",("$a",a),("$z",z));
  using var rd=q.ExecuteReader();while(rd.Read())rows.Add(new(rd.GetInt32(0),rd.GetInt64(1),rd.IsDBNull(2)?null:rd.GetInt64(2),rd.GetString(3),rd.GetInt32(4),rd.IsDBNull(5)?null:rd.GetInt64(5),rd.GetInt64(6)));
  return rows;
 }
 public static List<Incident> Correlate(SqliteConnection c,Config cfg,List<Incident> rows,CancellationToken ct){
  var devices=cfg.Devices.ToDictionary(d=>d.Id);
  using var q=c.Cmd("select a,coalesce(z,ended,$z+1) from incidents where id=$i and a<=$z order by a desc limit 1",("$i",0),("$z",0));
  for(int i=0;i<rows.Count;i++){
   ct.ThrowIfCancellationRequested();
   var row=rows[i];
   foreach(var parent in cfg.Ancestors(devices[row.Id])){
    q.Parameters["$i"].Value=parent.Id;
    q.Parameters["$z"].Value=row.Z-1??row.Ended??Db.Time;
    using var reader=q.ExecuteReader();
    if(reader.Read()&&reader.GetInt64(1)>row.A)rows[i]=row with{Upstream=parent.Name};
   }
  }
  return rows;
 }
 public static SqliteCommand Query(SqliteConnection c,int id,long a,long z,string filter="",double threshold=100,string tail="order by t"){
  string cond=filter switch{"Failures only"=>"and r is null","Replies only"=>"and r is not null","Above threshold"=>"and r>$v",_=>""};
  var q=c.Cmd($"select t,r,reason,step from samples where id=$i and t between $a and $z {cond} {tail}",("$i",id),("$a",a),("$z",z));
  if(cond.Contains("$v"))q.Parameters.AddWithValue("$v",threshold);
  return q;
 }
 public static Summary Read(SqliteConnection c,Config cfg,Target d,long a,long z,int slots,bool stats,CancellationToken ct){
  var limit=cfg.Policy(d).Warn;
  Summary m=new(a,z,slots,stats);
  using var q=Query(c,d.Id,a,z);using var rd=q.ExecuteReader();
  while(rd.Read()){
   if((m.Sent&4095)==0)ct.ThrowIfCancellationRequested();
   m.Add(rd.GetInt64(0),rd.IsDBNull(1)?null:rd.GetDouble(1),rd.GetString(2),rd.GetInt32(3),limit);
  }
  m.Finish();return m;
 }
 public static object Snapshot(Db db,Session user,CancellationToken ct){
  var s=db.State;var t=Db.Time;var stats=new Dictionary<int,Summary>();
  using var c=db.Open();
  foreach(var d in s.Devices){
   var policy=s.Policy(d);
   var step=d.Interval==0?policy.Interval:d.Interval;
   var m=Read(c,s,d,t-Math.Max(300,step+5)+1,t,60,false,ct);
   using var q=c.Cmd("select since,last,good,prev,rtt,(select lost from incidents where id=$i and z is null and ended is null) from status where id=$i",("$i",d.Id));using var r=q.ExecuteReader();
   m.Since=t;
   if(r.Read()&&!d.Paused){
    m.Since=r.GetInt64(0);
    if(!r.IsDBNull(3)&&m.Success==0){m.Previous=r.GetInt64(3);m.PreviousValue=r.GetDouble(4);}
    m.Kind=t-r.GetInt64(1)>step+Math.Max(8,policy.Timeout/1000+3)?"hold":
     r.GetInt32(2)==0&&!r.IsDBNull(5)&&r.GetInt32(5)>=policy.Misses?"off":
     m.Max>policy.Critical||m.Loss>=policy.LossCritical?"critical":
     m.Miss>0||m.High>0||m.Loss>=policy.Loss?"warn":"on";
   }
   stats.Add(d.Id,m);
  }
  foreach(var d in s.Devices.Where(d=>stats[d.Id].Kind=="off")){
   var up=s.Ancestors(d).LastOrDefault(x=>stats[x.Id].Kind is "off" or "upstream");
   if(up!=null){stats[d.Id].Kind="upstream";stats[d.Id].Upstream=up.Name;}
  }
  return new{config=s,stats,serverTime=t,user=user.Name,role=user.Role,error=db.Fault};
 }
 public static string Cell(string? s){
  s??="";if(s.TrimStart().Length>0&&"=+-@".Contains(s.TrimStart()[0]))s="'"+s;return "\""+s.Replace("\"","\"\"")+"\"";
 }
 public static async Task Csv(Db db,HttpContext ctx,int[] ids,long a,long z,string filter,double min,string filename){
  var resp=ctx.Response;var ct=ctx.RequestAborted;
  var cfg=db.State;using var c=db.Open();
  resp.ContentType="text/csv; charset=utf-8";
  resp.Headers.ContentDisposition=$"attachment; filename*=UTF-8''{Uri.EscapeDataString(filename)}";
  await resp.WriteAsync("\uFEFFDevice,Address,Timestamp (UTC),Latency_ms,Result\r\n",ct);
  var buff=new StringBuilder();
  foreach(var d in cfg.Devices.Where(x=>ids.Contains(x.Id))){
   var limit=cfg.Policy(d).Warn;
   string prefix=Cell(d.Name)+","+Cell(d.Ip)+",";
   using var q=Query(c,d.Id,a,z,filter,min);using var r=q.ExecuteReader();
   while(r.Read()){
    ct.ThrowIfCancellationRequested();
    var time=DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)).UtcDateTime;
    buff.Append(prefix).Append(time.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)).Append(',');
    if(!r.IsDBNull(1))buff.Append(r.GetDouble(1).ToString("R",CultureInfo.InvariantCulture));
    buff.Append(',').Append(r.IsDBNull(1)?Cell(r.GetString(2)):r.GetDouble(1)>limit?"High latency":"Success").Append("\r\n");
    if(buff.Length>60000){await resp.WriteAsync(buff.ToString(),ct);buff.Clear();}
   }
  }
  if(buff.Length>0)await resp.WriteAsync(buff.ToString(),ct);
 }
}
