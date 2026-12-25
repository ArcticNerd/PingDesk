using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;

// Live process counters supplement the durable observation and gap records.
sealed class SchedulerHealth {
 public sealed class Progress {
  public long Due,Started,Completed,Saved,DelayMs,Skipped;
  public long LastTick=Environment.TickCount64;
  // Only committed, post-resume observations. Db.Gate protects both updates and
  // snapshot copies. The maximum configurable streak is 100 observations.
  public List<Sample> Recent{get;private set;}=[];
  public Progress Copy(){
   var copy=(Progress)MemberwiseClone();
   copy.Recent=[..Recent];
   return copy;
  }
  public void Record(Sample p){
   int i=Recent.Count;
   while(i>0&&Recent[i-1].Sequence>p.Sequence)i--;
   if(i==Recent.Count){
    Interlocked.Exchange(ref Saved,p.At);
    Interlocked.Exchange(ref LastTick,p.Tick);
   }
   Recent.Insert(i,p);
   if(Recent.Count>100)Recent.RemoveAt(0);
  }
  public bool Stale(int step,int timeout)=>(Environment.TickCount64-Interlocked.Read(ref LastTick))/1000.0>step+Math.Max(8,timeout/1000+3);
 }
 public readonly System.Collections.Concurrent.ConcurrentDictionary<int,Progress> Devices=new();
 public long Attempts,Completed,Persisted,Skipped,Cancelled,Discarded;
 public int Backlog,Stale;
 public object Report()=>new{attempts=Attempts,completed=Completed,persisted=Persisted,skipped=Skipped,collisions=0L,collisionTracking=false,cancelled=Cancelled,discarded=Discarded,backlog=Backlog,stale=Stale};
 public void Started(int id,long due,long lag){
  var p=Devices.GetOrAdd(id,_=>new Progress());
  p.Due=due;p.Started=Db.Time;p.DelayMs=lag;
  Interlocked.Increment(ref Attempts);
 }
 public void Finished(int id,bool live){
  if(live&&Devices.TryGetValue(id,out var p))p.Completed=Db.Time;
  Interlocked.Increment(ref Completed);
 }
 public void Missed(Progress? p,long slots){
  if(p!=null)Interlocked.Add(ref p.Skipped,slots);
  Interlocked.Add(ref Skipped,slots);
 }
 public void Saved(Sample p){
  Devices.GetOrAdd(p.Id,_=>new()).Record(p);
 }
 public void Watch(Config cfg){
  var active=cfg.Devices.Where(d=>!d.Paused).ToDictionary(d=>d.Id);
  foreach(var id in Devices.Keys)if(!active.ContainsKey(id))Devices.TryRemove(id,out _);
  int stale=0;
  foreach(var d in active.Values){
   var policy=cfg.Policy(d);
   if(Devices.GetOrAdd(d.Id,_=>new Progress()).Stale(policy.Interval,policy.Timeout))stale++;
  }
  Stale=stale;
 }
}

// Deadlines belong to the schedule active when they fell due. Keep its
// progress reference even if a blocked producer outlives a pause and resume.
sealed class ProbeSchedule(int step,SchedulerHealth.Progress? progress){
 public readonly int Step=step;
 public readonly SchedulerHealth.Progress? Progress=progress;
 long end=long.MaxValue;
 public bool Retired=>Volatile.Read(ref end)!=long.MaxValue;
 public void Retire(long at)=>Interlocked.CompareExchange(ref end,at,long.MaxValue);
 public long BeforeRetirement(long due,long count){
  long until=Volatile.Read(ref end);
  if(until==long.MaxValue)return count;
  return due>=until?0:Math.Min(count,1+(until-1-due)/(Stopwatch.Frequency*Step));
 }
}

// One independent async loop per device. Configuration polling only starts
// and retires loops. It never waits for a device reply or a database write.
static class DeviceScheduler {
 record Worker(ProbeSchedule Schedule,CancellationTokenSource Cancel,Task Job);
 public static async Task Run(Func<Config> settings,Func<Ping,Target,ProbeSchedule,long,long,CancellationToken,Task> check,CancellationToken stop,
  Func<Sample,CancellationToken,ValueTask>? gap=null,SchedulerHealth? health=null,Action<Exception>? onFailure=null,
  Func<Config,Target,int,ProbeSchedule?>? startSchedule=null){
  var running=new Dictionary<int,Worker>();
  bool failed=false;
  try{
   while(!stop.IsCancellationRequested){
    var cfg=settings();
    var active=cfg.Devices.Where(d=>!d.Paused).ToDictionary(d=>d.Id);
    foreach(var (id,w) in running.ToArray()){
     if(w.Job.IsCompleted){
      running.Remove(id);w.Cancel.Dispose();await w.Job;
     }else if(w.Schedule.Retired||!active.TryGetValue(id,out var d)||w.Schedule.Step!=cfg.CheckInterval(d))w.Cancel.Cancel();
    }
    int offset=0;
    foreach(var d in active.Values){
     if(running.ContainsKey(d.Id))continue;
     var step=cfg.CheckInterval(d);
     var schedule=startSchedule==null
      ?new ProbeSchedule(step,health?.Devices.GetOrAdd(d.Id,_=>new()))
      :startSchedule(cfg,d,step);
     if(schedule==null)continue;
     var cancel=CancellationTokenSource.CreateLinkedTokenSource(stop);
     // Spread bulk additions across at most half a second to limit bursts.
     int stagger=offset++*Math.Min(5,500/active.Count);
     var job=Task.Run(()=>Loop(d,schedule,stagger,check,cancel.Token,gap,health));
     running.Add(d.Id,new Worker(schedule,cancel,job));
    }
    await Task.Delay(100,stop);
   }
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
  catch(Exception e){
   // A sibling may be waiting for a full channel while storage is failing.
   // Signal the writer before joining workers so it can make its final attempt.
   failed=true;
   onFailure?.Invoke(e);
   throw;
  }
  finally{
   foreach(var w in running.Values)w.Cancel.Cancel();
   try{await Task.WhenAll(running.Values.Select(w=>w.Job));}
   catch(Exception)when(failed){} // Preserve the original scheduler exception.
   finally{foreach(var w in running.Values)w.Cancel.Dispose();}
  }
 }
 static async Task Loop(Target d,ProbeSchedule schedule,int stagger,Func<Ping,Target,ProbeSchedule,long,long,CancellationToken,Task> check,CancellationToken stop,Func<Sample,CancellationToken,ValueTask>? gap,SchedulerHealth? health){
  try{
   using var retirement=stop.Register(()=>schedule.Retire(Stopwatch.GetTimestamp()));
   int step=schedule.Step;
   using var sender=new Ping();
   if(stagger>0)await Task.Delay(stagger,stop);
   long period=Stopwatch.Frequency*step;
   long due=Stopwatch.GetTimestamp();
   long previous=0,slot=Db.Time;
   while(!stop.IsCancellationRequested&&!schedule.Retired){
    long now=Stopwatch.GetTimestamp();
    if(now<due){
     await Task.Delay((int)Math.Ceiling(1000d*(due-now)/Stopwatch.Frequency),stop);
     continue;
    }
    // Count complete periods lost while asleep, then start at most one probe.
    long late=(now-due)/period;
    if(late>0){
     await Record(late,"Scheduler delayed");
     continue;
    }
    previous=Db.Time;
    var lag=(now-due)*1000/Stopwatch.Frequency;
    if(Math.Abs(slot-previous)>step)slot=previous;
    try{await check(sender,d,schedule,slot,lag,stop);}
    catch(OperationCanceledException)when(stop.IsCancellationRequested){
     if(health!=null)Interlocked.Increment(ref health.Cancelled);
     // The in-flight check was cancelled. Count any earlier deadlines it blocked.
     due+=period;slot+=step;
     var elapsed=Stopwatch.GetTimestamp()-due;
     if(elapsed>=0)await Record(elapsed/period+1,"Cancelled after overrun");
     throw;
    }
    due+=period;slot+=step;
    now=Stopwatch.GetTimestamp();
    if(due<=now)await Record((now-due)/period+1,"Probe or writer busy");
   }
   async Task Record(long count,string reason){
    count=schedule.BeforeRetirement(due,count);
    if(count==0)return;
    long at=slot;slot+=count*step;
    due+=count*period;
    health?.Missed(schedule.Progress,count);
    if(gap!=null)await gap(new Sample(d.Id,at,null,reason,step,count),stop);
   }
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
 }
}

// Once observed, a result must keep its place even if the worker is retired.
// Shutdown stops producers first. The reader drains until the last producer exits.
sealed class SampleWriter(Db db,ILogger log,int capacity=50000){
 readonly Channel<Sample> queue=Channel.CreateBounded<Sample>(capacity);
 int backlog;
 public int Backlog=>Volatile.Read(ref backlog);
 public void Complete()=>queue.Writer.TryComplete();
 public ValueTask Enqueue(Sample item,CancellationToken _){
  Interlocked.Increment(ref backlog);
  return queue.Writer.WriteAsync(item);
 }
 public async Task Run(CancellationToken stop){
  List<Sample> pending=[];
  try{
   while(await queue.Reader.WaitToReadAsync()){
    if(!stop.IsCancellationRequested)await Task.Delay(130);
    while(pending.Count<1000&&queue.Reader.TryRead(out var p))pending.Add(p);
    while(pending.Count>0){
     bool finalAttempt=stop.IsCancellationRequested;
     try{db.Append(pending);Interlocked.Add(ref backlog,-pending.Count);pending.Clear();db.Fault=null;}
     catch(Exception e){
      if(db.Fault==null)log.LogError(e,"Database write failed");
      db.Fault="Storage error. Check server disk space and permissions.";
      if(finalAttempt)throw;
      try{await Task.Delay(3000,stop);}
      catch(OperationCanceledException)when(stop.IsCancellationRequested){} // Last attempt before exit.
     }
    }
   }
  }catch(Exception e){
   // A failed consumer must release producers blocked on the full channel.
   log.LogCritical(e,"Monitoring writer stopped with {Count} unsaved records",Backlog);
   throw;
  }finally{Complete();}
 }
}

class Monitoring(Db db,ILogger<Monitoring> log):BackgroundService {
 readonly SampleWriter writer=new(db,log);
 protected virtual async Task Probe(Ping ping,Target d,ProbeSchedule schedule,long due,long lag,CancellationToken stop){
  stop.ThrowIfCancellationRequested();
  if(db.BeginProbe(d.Id,due,lag,schedule) is not {} probe)return;
  var (cfg,sequence,stamp)=probe;var tick=Environment.TickCount64;var t=stamp.ToUnixTimeSeconds();double? rtt=null;string reason="";bool resolving=false;
  try{
   using var token=CancellationTokenSource.CreateLinkedTokenSource(stop);
   var timeoutMs=cfg.Policy(cfg.Devices.First(x=>x.Id==d.Id)).Timeout;
   token.CancelAfter(timeoutMs+1000);
   if(!IPAddress.TryParse(d.Ip,out var ip)){
    resolving=true;
    ip=(await Dns.GetHostAddressesAsync(d.Ip,token.Token)).OrderBy(x=>x.AddressFamily==AddressFamily.InterNetwork?0:1).First();
    resolving=false;
   }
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
   else reason=reply.Status switch{
    IPStatus.TimedOut=>"Request timed out",
    IPStatus.DestinationHostUnreachable=>"Host unreachable",
    IPStatus.DestinationNetworkUnreachable=>"Network unreachable",
    IPStatus.DestinationPortUnreachable or IPStatus.DestinationProtocolUnreachable or IPStatus.TtlExpired or IPStatus.TimeExceeded or IPStatus.PacketTooBig or IPStatus.TtlReassemblyTimeExceeded or IPStatus.DestinationUnreachable or IPStatus.DestinationScopeMismatch=>reply.Status.ToString(),
    _=>Sample.LocalError
   };
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){throw;}
  // Only an actual ICMP timeout above is evidence of a missed reply.
  catch(Exception){stop.ThrowIfCancellationRequested();reason=resolving?Sample.DnsError:Sample.LocalError;}
  db.FinishProbe(d.Id,sequence);
  await writer.Enqueue(new(d.Id,t,rtt,reason,schedule.Step){Millisecond=stamp.Millisecond,Tick=tick,Sequence=sequence},stop);
 }
 async Task Schedule(CancellationTokenSource lifetime){
  Config Settings(){
   var cfg=db.State;
   if(db.AcceptancePath!=null){
    db.SchedulerOnline=true;
    return cfg with{Devices=[]};
   }
   return cfg;
  }
  void Failed(Exception error){
   log.LogCritical(error,"Monitoring scheduler stopped");
   lifetime.Cancel();
  }
  try{await DeviceScheduler.Run(Settings,Probe,lifetime.Token,writer.Enqueue,db.Health,Failed,db.StartSchedule);}
  finally{writer.Complete();}
 }
 async Task Watchdog(CancellationToken stop){
  using var timer=new PeriodicTimer(TimeSpan.FromSeconds(1));
  do{
   db.Health.Backlog=writer.Backlog;
   db.WatchHealth();
   try{db.ObserveClock(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),Environment.TickCount64);}
   catch(Exception e)when(e is SqliteException or IOException){
    log.LogWarning(e,"Could not record clock adjustment");
    await Task.Delay(1000,stop);
   }
  }while(await timer.WaitForNextTickAsync(stop));
 }
 async Task Maintenance(CancellationToken stop){
  long nextCleanup=Environment.TickCount64;
  while(!stop.IsCancellationRequested){
   bool cleanupDue=Environment.TickCount64>=nextCleanup;
   if(cleanupDue){
    try{await Task.Run(()=>db.Clean(stop),stop);}
    catch(Exception e)when(e is not OperationCanceledException){log.LogError(e,"History cleanup failed");}
    nextCleanup=Environment.TickCount64+(long)TimeSpan.FromHours(1).TotalMilliseconds;
   }
   var priorBackupError=db.BackupError;
   try{await Task.Run(()=>db.AutomaticBackup(DateTimeOffset.Now,stop),stop);}
   catch(Exception e)when(e is not OperationCanceledException){
    if(cleanupDue||priorBackupError!=db.BackupError)log.LogError(e,"Automatic backup failed");
   }
   await Task.Delay(TimeSpan.FromMinutes(1),stop);
  }
 }
 protected override async Task ExecuteAsync(CancellationToken stop){
  db.OnStart();
  using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop);
  var token=lifetime.Token;
  List<Task> tasks=[writer.Run(token),Schedule(lifetime)];
  try{
   if(db.AcceptancePath is string accepted){
    while(!File.Exists(accepted)){
     token.ThrowIfCancellationRequested();
     if(tasks.Any(t=>t.IsCompleted))throw new Invalid("Monitoring stopped before startup completed.");
     await Task.Delay(100,token);
    }
    db.AcceptancePath=null;
   }
   tasks.Add(Maintenance(token));
   tasks.Add(Watchdog(token));
   // These loops are all required. Waiting only for WhenAll hides a dead scheduler.
   await Task.WhenAny(tasks);
  }finally{
   lifetime.Cancel();
   try{await Task.WhenAll(tasks);}
   catch(OperationCanceledException)when(tasks.All(t=>!t.IsFaulted)){}
  }
  if(!stop.IsCancellationRequested)throw new Invalid("Monitoring stopped unexpectedly.");
 }
}
class Bin{
 public int N{get;set;}public int L{get;set;}public int P{get;set;}
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
 public long Skipped{get;set;}
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
 public bool Unknown{get;set;}
 public int Errors{get;set;}
 public double Sum{get;set;}public double? Peak{get;set;}public double? Low{get;set;}
 public long? Ts{get;set;}
}
class Summary {
 public int CheckErrors{get;set;}
 public int Sent{get;set;} public int Lost{get;set;} public int Success=>Sent-Lost;
 public double? Min{get;set;} public double? Max{get;set;}
 public long MinAt{get;set;}public long MaxAt{get;set;}
 public long Last{get;set;} public double? Value{get;set;} public string Why{get;set;}="";
 public string? Upstream{get;set;}
 public List<PolicyPoint> Thresholds{get;set;}=[];
 public int Unverified{get;set;}
 public int CriticalCount{get;set;}
 public int High{get;set;}public double? Avg=>Success>0?sum/Success:null;
 public double? Jitter=>pairs>0?diff/pairs:null;
 public double? Loss=>Sent>0?100d*Lost/Sent:null;
 public long DownSecs{get;set;}public long Skip{get;private set;}
 public long Collisions{get;private set;}
 public bool Unknown{get;private set;}
 public long Scheduled=>Sent+CheckErrors+Skip+Collisions;
 public double? Coverage=>Scheduled==0||Unknown?null:100d*Sent/Scheduled;
 public object? Tracking{get;set;}
 readonly List<(long Start,long End,int Step)> gaps=[];
 readonly List<(long First,long Last)> covered=[];
 int nextGap,previousStep;
 int? previousMillisecond;
 long? coverageStart;
 bool hasReading;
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
 public List<long[]> Adjustments{get;}=[];
 public void ReadGaps(SqliteConnection c,int id,long a,long z,CancellationToken ct){
  using var first=c.Cmd("select t from coverage_start where id=1");
  if(first.ExecuteScalar() is long since)coverageStart=since;
  using(var changes=c.Cmd("select at,delta from clock_events where at between $a and $z order by seq desc limit 128",("$a",a*1000),("$z",z*1000+999))){
   using var events=changes.ExecuteReader();
   while(events.Read()){
    long at=events.GetInt64(0);
    Adjustments.Add([at,events.GetInt64(1)]);
    MarkUnknown(at/1000,at/1000);
   }
  }

  List<(long,long)>? service=null;
  using var q=c.Cmd("select a,coalesce(z,$z),step,reason from monitoring_gaps where id=$i and a<=$z and (z is null or z>=$a) order by a",("$i",id),("$a",a),("$z",z));
  using var rows=q.ExecuteReader();
  while(rows.Read()){
   ct.ThrowIfCancellationRequested();
   var start=rows.GetInt64(0);var end=Math.Min(z,rows.GetInt64(1));var step=rows.GetInt32(2);
   long lo=Math.Max(start,a);
   if(lo>end)continue;
   if(step==0){
    bool paused=rows.GetString(3)=="Paused";
    if(paused){
     gaps.Add((start,end,0));
     for(int i=Index(lo);i<=Index(end);i++)Bins[i].P=1;
    }else if(rows.GetString(3)=="Service gap"){
     (service??=[]).Add((lo,end));
    }else MarkUnknown(lo,end);
    continue;
   }
   // Clip a compressed run to the requested window without counting off-grid seconds.
   var next=start+((lo-start+step-1)/step)*step;
   if(next>end)continue;
   long count=(end-next)/step+1;
   if(rows.GetString(3)=="Timestamp collision")Collisions+=count;
   else Skip+=count;
   gaps.Add((start,end,step));
   while(next<=end){
    int i=Index(next);
    long boundary=from+((i+1)*span+Bins.Length-1)/Bins.Length;
    long points=(Math.Min(end,boundary-1)-next)/step+1;
    Bins[i].Skipped+=points;
    next+=points*step;
   }
  }
  // Older databases may already contain overlapping service gaps. Leave
  // raw evidence and independently recorded clock uncertainty intact.
  if(service!=null){
   var pauses=gaps.Where(g=>g.Step==0).Select(g=>(g.Start,g.End));
   foreach(var (start,end) in GapRanges.Uncovered(service,pauses))MarkUnknown(start,end);
  }
 }
 void MarkUnknown(long start,long end){
  Unknown=true;
  for(int i=Index(start);i<=Index(end);i++)Bins[i].Unknown=true;
 }
 void InferGap(long t,int? millisecond,int step){
  if(!hasReading){
   if(coverageStart is long since && t<since)MarkUnknown(t,since-1);
   return;
  }
  if(previousStep!=step||step<=0)return;
  long period=1000L*step;
  long delta=(t-Last)*1000+(millisecond??0)-(previousMillisecond??0);
  // Starts can move across a second boundary without skipping a scheduled deadline.
  // Round to the nearest cadence. Missing fractions widen the tolerance by a second.
  long missing=(delta+period/2-(millisecond.HasValue&&previousMillisecond.HasValue?0:999))/period-1;
  if(missing<1)return;

  long start=Last+step,end=Last+missing*step;
  while(nextGap<gaps.Count&&gaps[nextGap].End<start-1)nextGap++;
  covered.Clear();
  for(int i=nextGap;i<gaps.Count&&gaps[i].Start<=end+1;i++){
   var gap=gaps[i];
   long lo,hi;
   if(gap.Step==0){
    lo=(long)Math.Ceiling((gap.Start-Last)/(double)step);
    hi=(long)Math.Floor((gap.End-Last)/(double)step);
   }else{
    if(gap.Step!=step)continue;
    // Recorded deadlines have second precision. Permit one second of phase drift
    // while associating each run with its nearest equally spaced slots.
    long offset=gap.Start-Last;
    lo=(long)Math.Floor(offset/(double)step+0.5);
    if(Math.Abs(offset-lo*step)>1)continue;
    hi=lo+(gap.End-gap.Start)/step;
   }
   lo=Math.Max(1,lo);hi=Math.Min(missing,hi);
   if(lo<=hi)covered.Add((lo,hi));
  }
  covered.Sort();
  long next=1;
  foreach(var range in covered){
   if(range.First>next)MarkUnknown(Last+next*step,Last+(range.First-1)*step);
   next=Math.Max(next,range.Last+1);
  }
  if(next<=missing)MarkUnknown(Last+next*step,end);
 }
 int Index(long timestamp)=>(int)Math.Clamp((timestamp-from)*Bins.Length/span,0,Bins.Length-1);
 public void Add(long t,double? value,string why,int sec,PolicyPoint point,int? millisecond=null){
  InferGap(t,millisecond,sec);
  hasReading=true;
  previousStep=sec;
  previousMillisecond=millisecond;
  var b=Bins[Index(t)];
  b.Ts??=t;Why=why;
  if(value==null&&Sample.IsCheckError(why)){
   CheckErrors++;b.Errors++;Last=t;Value=null;return;
  }
  Sent++;
  if(value is double v){
   if(Value.HasValue&&t-Last<=sec+3){diff+=Math.Abs(Value.Value-v);pairs++;}
   sum+=v;b.Sum+=v;b.N++;Miss=0;
   b.Low=Math.Min(b.Low??v,v);b.Peak=Math.Max(b.Peak??v,v);
   if(Min==null||Min>v){Min=v;MinAt=t;}
   if(Max==null||Max<v){Max=v;MaxAt=t;}
   switch(point.Classify(v,why)){
    case "Critical latency":CriticalCount++;High++;break;
    case "High latency":High++;break;
    case "Unverified thresholds":Unverified++;break;
   }
   if(dist!=null){
    dist[v]=dist.GetValueOrDefault(v)+1;
    if(dist.Count>32768)dist=null;
   }
  }else{Lost++;Miss++;b.L++;DownSecs+=sec;}
  Last=t;Value=value;
 }
 public void FinishStats(SqliteConnection c,int id,long a,long z,CancellationToken ct){
  if(dist!=null||Success==0){Finish();return;}
  // This spillable sort shares the first pass's SQLite read transaction.
  using var q=c.Cmd("select r from samples where id=$id and t between $a and $z and r is not null order by r",
   ("$id",id),("$a",a),("$z",z));
  using var rows=q.ExecuteReader();
  int middle=(Success+1)/2,upper=(Success+2)/2,p95=(int)Math.Ceiling(Success*.95);
  double low=0;
  for(int i=1;i<=p95;i++){
   if((i&4095)==0)ct.ThrowIfCancellationRequested();
   if(!rows.Read())throw new Invalid("History changed during the report. Please retry.");
   if(i==middle)low=rows.GetDouble(0);
   if(i==upper)Median=(low+rows.GetDouble(0))/2;
   if(i==p95)P95=rows.GetDouble(0);
  }
 }
 public void Finish(){
  if(dist==null||Success==0)return;
  var sorted=dist.OrderBy(e=>e.Key).ToArray();dist=null;
  double rank(int n){foreach(var p in sorted){n-=p.Value;if(n<=0)return p.Key;}return 0;}
  Median=(rank((Success+1)/2)+rank((Success+2)/2))/2;P95=rank((int)Math.Ceiling(Success*.95));
 }
}
record Incident(int Id,long A,long? Z,string Why,int Lost,long? Ended,long Last,string? Upstream=null,long Key=0,int? StartMs=null,int? EndMs=null,long DurationMs=0,bool Uncertain=false,bool LegacyCount=false){
 public long? OverlapMs(long from,long to,long nowMs){
  long lo=from*1000,hi=(to+1)*1000;
  long start=A*1000+(StartMs??0);
  long? closed=Z??Ended;
  long end=closed is long at?at*1000+(EndMs??0):nowMs;
  // Keep the recorded elapsed duration whenever the selection contains both endpoints.
  if(lo<=Math.Min(start,end)&&(Math.Max(start,end)<hi||(end==hi&&start<hi&&(!closed.HasValue||EndMs.HasValue))))
   return DurationMs;
  // Legacy endpoints and adjusted UTC clocks cannot locate monotonic elapsed time within a partial window.
  if(Uncertain||StartMs==null||(closed.HasValue&&EndMs==null)||end<start||Math.Abs(end-start-DurationMs)>=1000)return null;
  return Math.Max(0,Math.Min(end,hi)-Math.Max(start,lo));
 }
}
static class Readings {
 public static string Fraction(SqliteDataReader r,int i)=>r.IsDBNull(i)?"":"."+r.GetInt32(i).ToString("000");
 public const int EventLimit=10000;
 public static List<Incident> Events(SqliteConnection c,long a,long z,int[] ids,int cap=EventLimit,long? tick=null)=>
  EventRows(c,a,z,ids,cap,tick,default).ToList();
 static IEnumerable<Incident> EventRows(SqliteConnection c,long a,long z,int[] ids,int? cap,long? tick,CancellationToken ct){
  if(ids.Length==0)yield break;
  var order=cap.HasValue?" order by a desc,incident desc limit "+cap:"";
  using var q=c.Cmd($"select id,a,z,reason,lost,ended,last,incident,start_ms,end_ms,case when z is null and ended is null then max(0,{tick??Environment.TickCount64}-tick) else elapsed end,uncertain,tick is null from incidents where id in ({string.Join(",",ids)}) and min(a,coalesce(z,ended,a))<=$z and max(a,coalesce(z,ended,$z))>=$a{order}",("$a",a),("$z",z));
  using var rd=q.ExecuteReader();while(rd.Read()){
   ct.ThrowIfCancellationRequested();
   yield return new(rd.GetInt32(0),rd.GetInt64(1),rd.IsDBNull(2)?null:rd.GetInt64(2),rd.GetString(3),rd.GetInt32(4),rd.IsDBNull(5)?null:rd.GetInt64(5),rd.GetInt64(6),Key:rd.GetInt64(7),StartMs:rd.IsDBNull(8)?null:rd.GetInt32(8),EndMs:rd.IsDBNull(9)?null:rd.GetInt32(9),DurationMs:rd.IsDBNull(10)?0:rd.GetInt64(10),Uncertain:rd.GetBoolean(11),LegacyCount:rd.GetBoolean(12));
  }
 }
 // Call within the same read transaction as the chart or outage list.
 // Only overflow needs a second, unordered pass. Never retain the full history.
 public static (List<Incident> Rows,long Total,long? LongestMs,bool Estimated) EventWindow(
   SqliteConnection c,long a,long z,int[] ids,CancellationToken ct,Func<Incident,long?>? duration=null){
  var tick=Environment.TickCount64;
  var rows=EventRows(c,a,z,ids,EventLimit+1,tick,ct).ToList();
  var overflow=rows.Count>EventLimit;
  if(overflow)rows.RemoveAt(EventLimit);
  long count=0;
  long? longest=0;bool estimated=false;
  foreach(var item in overflow?EventRows(c,a,z,ids,null,tick,ct):rows){
   count++;
   estimated|=item.Uncertain;
   if(duration!=null&&longest.HasValue)
    longest=duration(item) is long ms?Math.Max(longest.Value,ms):null;
  }
  return(rows,count,duration==null?null:longest,estimated);
 }
 public static List<Incident> ReportEvents(SqliteConnection c,long a,long z,int[] ids,long tick,CancellationToken ct){
  var rows=EventRows(c,a,z,ids,EventLimit+1,tick,ct).ToList();
  if(rows.Count>EventLimit)throw new Invalid("More than 10,000 outages. Choose a shorter period or fewer devices.");
  return rows;
 }
 public static List<Incident> Correlate(SqliteConnection c,Config cfg,List<Incident> rows,CancellationToken ct,long? asOf=null){
  var devices=cfg.Devices.ToDictionary(d=>d.Id);
  using var q=c.Cmd("select a,coalesce(coalesce(z,ended)*1000+coalesce(end_ms,0),$z+1) from incidents where id=$i and a<=$z/1000 and a*1000+coalesce(start_ms,0)<=$z order by a desc,incident desc limit 1",("$i",0),("$z",0));
  for(int i=0;i<rows.Count;i++){
   ct.ThrowIfCancellationRequested();
   var row=rows[i];
   if((row.Z??row.Ended)<row.A)continue;
   foreach(var parent in cfg.Ancestors(devices[row.Id])){
    ct.ThrowIfCancellationRequested();
    q.Parameters["$i"].Value=parent.Id;
    q.Parameters["$z"].Value=(row.Z??row.Ended) is long end
     ?Math.Max(row.A*1000+(row.StartMs??0),end*1000+(row.EndMs??0)-1)
     :(asOf??Db.Time)*1000+999;
    using var reader=q.ExecuteReader();
    if(reader.Read()&&reader.GetInt64(1)>row.A*1000+(row.StartMs??0))rows[i]=row with{Upstream=parent.Name};
   }
  }
  return rows;
 }
 public static SqliteCommand Query(SqliteConnection c,int id,long a,long z,string filter="",double threshold=100,string tail="order by t,seq"){
  string cond=filter switch{
   "Failures only" or "No reply or check error"=>"and r is null",
   "Network failures"=>"and r is null and reason not in ($dns,$local)",
   "Check errors"=>"and r is null and reason in ($dns,$local)",
   "Replies only"=>"and r is not null",
   "Above threshold"=>"and r>$v",
   _=>""
  };
  var q=c.Cmd($"select t,r,reason,step,seq,ms from samples where id=$i and t between $a and $z {cond} {tail}",("$i",id),("$a",a),("$z",z));
  if(cond.Contains("$v"))q.Parameters.AddWithValue("$v",threshold);
  if(cond.Contains("$dns")){
   q.Parameters.AddWithValue("$dns",Sample.DnsError);
   q.Parameters.AddWithValue("$local",Sample.LocalError);
  }
  return q;
 }
 public static Summary Read(SqliteConnection c,Config cfg,Target d,long a,long z,int slots,bool stats,CancellationToken ct,bool current=false,bool live=false,Summary? active=null,long resumedAfter=0,Summary? overlay=null){
  // Standalone statistics also need one snapshot across the fallback sort.
  using var check=stats?c.CreateCommand():null;
  using var snapshot=stats&&check!.Transaction==null?c.BeginTransaction(deferred:true):null;
  Summary m=new(a,z,slots,stats);
  m.ReadGaps(c,d.Id,a,z,ct);
  overlay?.ReadGaps(c,d.Id,a,z,ct);
  (long Seq,long At,double? Value,string Why) latest=(long.MinValue,0,null,"");
  using var q=Query(c,d.Id,a,z);using var rd=q.ExecuteReader();
  var history=new PolicyHistory(c,cfg,d,current,live,ct);
  if(!live)m.Thresholds=history.Range(a,z);
  long visited=0;
  ct.ThrowIfCancellationRequested();
  while(rd.Read()){
   if((visited++&1023)==0)ct.ThrowIfCancellationRequested();
   var at=rd.GetInt64(0);var value=rd.IsDBNull(1)?(double?)null:rd.GetDouble(1);var why=rd.GetString(2);var step=rd.GetInt32(3);var sequence=rd.GetInt64(4);
   var point=history.At(sequence);
   int? ms=rd.IsDBNull(5)?null:rd.GetInt32(5);
   m.Add(at,value,why,step,point,ms);
   overlay?.Add(at,value,why,step,point,ms);
   if(sequence>latest.Seq)latest=(sequence,at,value,why);
   if(active!=null&&sequence>resumedAfter)active.Add(at,value,why,step,point,ms);
  }
  rd.Close();
  ct.ThrowIfCancellationRequested();
  (m.Last,m.Value,m.Why)=(latest.At,latest.Value,latest.Why);
  if(stats)m.FinishStats(c,d.Id,a,z,ct);
  return m;
 }
 // Use reservation order and elapsed time for live decisions. UTC only
 // selects the chart, its rolling loss denominator and historical reports.
 static string LiveAlert(SchedulerHealth.Progress progress,Limits policy,double? loss,long start,long end){
  var recent=progress.Recent;
  // Restart and pause/resume both start a new live run. Never infer missing
  // members from a UTC-sorted slice of the preceding run.
  if(recent.Count<policy.Consecutive)return "on";
  long horizon=Math.Max(300,(policy.Consecutive+1L)*policy.Interval+5);
  long oldest=Environment.TickCount64-horizon*1000;
  bool network=recent[^1].Rtt==null,critical=true,outside=false;
  for(int i=recent.Count-1;i>=recent.Count-policy.Consecutive;i--){
   var p=recent[i];
   if(p.Tick<oldest)return "on";
   if(network){
    if(p.Rtt!=null||Sample.IsCheckError(p.Why))return "on";
    outside|=p.At>end||i==recent.Count-1&&p.At<start;
   }else{
    if(p.Rtt is not double value||value<=policy.Warn)return "on";
    critical&=value>policy.Critical;
   }
  }
  if(!network)return critical?"critical":"warn";
  // A rate based only on older outcomes cannot classify a displaced loss run.
  if(loss==null||outside)return "hold";
  return loss>=policy.LossCritical?"critical":loss>=policy.Loss?"warn":"on";
 }
 public static object Snapshot(Db db,Session user,CancellationToken ct){
  ct.ThrowIfCancellationRequested();
  using var c=db.Open();
  using var tx=c.BeginTransaction(deferred:true);
  var (s,resumedAfter,tracking,t)=db.LiveSettings(tx);
  var stats=new Dictionary<int,Summary>();
  foreach(var d in s.Devices){
   ct.ThrowIfCancellationRequested();
   var policy=s.Policy(d);
   var step=policy.Interval;
   long start=t-Math.Max(300,step+5)+1,cutoff=resumedAfter.GetValueOrDefault(d.Id);
   Summary? active=!d.Paused&&cutoff>0?new(start,t,1):null;
   var m=Read(c,s,d,start,t,60,false,ct,current:true,live:true,active:active,resumedAfter:cutoff);
   var current=active??m;
   using var q=c.Cmd(@"select u.up_since,u.down_since,s.good,s.prev,s.rtt,
     (select lost from incidents where id=$i and z is null and ended is null)
     from (select $i as id) as device left join device_uptime u on u.id=device.id
     left join status s on s.id=device.id",("$i",d.Id));
   using var r=q.ExecuteReader();
   r.Read();
   long upSince=r.IsDBNull(0)?0:r.GetInt64(0);
   long? downSince=r.IsDBNull(1)?null:r.GetInt64(1);
   (m.Last,m.Value,m.Why,m.Miss,m.Since)=(0,null,"",0,upSince);
   if(!d.Paused&&tracking.TryGetValue(d.Id,out var progress)){
    m.Tracking=new{due=progress.Due,started=progress.Started,completed=progress.Completed,saved=progress.Saved,delayMs=progress.DelayMs,skipped=progress.Skipped};
    if(progress.Recent.Count>0){
     var last=progress.Recent[^1];
     (m.Last,m.Value,m.Why)=(last.At,last.Rtt,last.Why);
     bool known=!r.IsDBNull(2);
     if(known){
      if(!r.IsDBNull(3)&&current.Success==0){m.Previous=r.GetInt64(3);m.PreviousValue=r.GetDouble(4);}
      if(r.GetInt32(2)==0&&!r.IsDBNull(5))m.Miss=r.GetInt32(5);
     }
     m.Kind=Sample.IsCheckError(m.Why)?"error":!known?"hold":
      last.Rtt==null&&downSince.HasValue?"off":last.Rtt<=policy.Warn?"on":
      LiveAlert(progress,policy,current.Loss,start,t);
     if(m.Kind=="on"&&upSince==0)m.Kind="hold";
    }
    if(progress.Stale(step,policy.Timeout))m.Kind="stale";
   }
   if(m.Kind=="off"&&downSince is long down)m.Since=down;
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
 public static string CsvHeader=>RawHeader(ExportTime.Utc);
 static string RawHeader(ExportTime zone)=>$"Device,Address,Timestamp ({zone.Id}),Latency_ms,Result,Reading_ID,Threshold_basis,Revision,Warning_ms,Critical_ms,Threshold_source";
 static string CsvRow(string prefix,SqliteDataReader r,PolicyPoint point,ExportTime zone){
  var time=zone.Stamp(r.GetInt64(0),r.IsDBNull(5)?null:r.GetInt32(5));
  var latency=r.IsDBNull(1)?"":r.GetDouble(1).ToString("R",CultureInfo.InvariantCulture);
  return FormattableString.Invariant($"{prefix}{time},{latency},{Cell(point.Result(r))},{r.GetInt64(4)},{point.Basis},{(point.Revision==0?"":point.Revision.ToString())},{point.Limits?.Warn},{point.Limits?.Critical},{Cell(point.Source)}");
 }
 public const long ExportReserve=ExportStorage.Reserve;
 // Pin one WAL snapshot only while producing the file, never in the job queue
 // or while waiting for a download. The HTTP request has already validated cfg.
 public static void ExportSnapshot(Db db,CancellationToken stop,Action<SqliteConnection,CancellationToken> write){
  stop.ThrowIfCancellationRequested();
  using var budget=CancellationTokenSource.CreateLinkedTokenSource(stop);
  budget.CancelAfter(TimeSpan.FromMinutes(2));
  var storage=ExportStorage.For(db);
  storage.Require();
  async Task WatchSpace(){
   try{
    while(true){
     await Task.Delay(1000,budget.Token);
     storage.Require();
    }
   }catch(OperationCanceledException)when(budget.IsCancellationRequested){}
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or Invalid){budget.Cancel();}
  }
  var monitor=WatchSpace();
  try{
   HistoryWork.Run(db,budget.Token,TimeSpan.FromMinutes(2),(c,ct)=>{
    using(var pin=c.Cmd("select high from ledger"))pin.ExecuteScalar();
    write(c,ct);
    return true;
   }).GetAwaiter().GetResult();
  }catch(Exception)when(budget.IsCancellationRequested){
   stop.ThrowIfCancellationRequested();
   throw new Invalid("Export exceeded two minutes or free disk space ran low. Choose a smaller range.");
  }finally{budget.Cancel();monitor.GetAwaiter().GetResult();}
 }
 // The three raw CSV transports share one ordered device traversal.
 // The caller owns admission, snapshot, output stream and download lifetime.
 public static void WriteRaw(TextWriter writer,SqliteConnection c,Config cfg,IEnumerable<Target> devices,
   long from,long to,string filter,double threshold,bool current,CancellationToken ct,ExportTime zone,Action<int,long>? progress=null){
  writer.WriteLine(RawHeader(zone));
  int completed=0;
  foreach(var d in devices){
   ct.ThrowIfCancellationRequested();
   string prefix=Cell(d.Name)+","+Cell(d.Ip)+",";
   using var q=Query(c,d.Id,from,to,filter,threshold);using var rows=q.ExecuteReader();
   var history=new PolicyHistory(c,cfg,d,current,ct:ct);
   while(rows.Read()){
    ct.ThrowIfCancellationRequested();
    progress?.Invoke(completed,rows.GetInt64(0));
    writer.WriteLine(CsvRow(prefix,rows,history.At(rows.GetInt64(4)),zone));
   }
   completed++;
  }
 }
 public static async Task Csv(Db db,Config cfg,HttpContext ctx,int[] ids,long a,long z,string filter,double min,string filename,bool current=false,Action? validateSelection=null,ExportTime? zone=null){
  var resp=ctx.Response;
  var storage=ExportStorage.For(db);
  var path=storage.PathFor(Guid.NewGuid().ToString("N"));
  Stream? file=null;
  try{
   ExportSnapshot(db,ctx.RequestAborted,(c,ct)=>{
    validateSelection?.Invoke();
    file=storage.Create(path);
    using var writer=new StreamWriter(file,new UTF8Encoding(true),65536,true){NewLine="\r\n"};
    WriteRaw(writer,c,cfg,cfg.Devices.Where(d=>ids.Contains(d.Id)),a,z,filter,min,current,ct,zone??ExportTime.Utc);
   });
   storage.BeginDownload();
   try{
    file!.Position=0;
    resp.ContentType="text/csv; charset=utf-8";
    resp.Headers.ContentDisposition=$"attachment; filename*=UTF-8''{Uri.EscapeDataString(filename)}";
    resp.ContentLength=file.Length;
    await file.CopyToAsync(resp.Body,ctx.RequestAborted);
   }finally{storage.EndDownload();}
  }finally{
   if(file!=null){
    try{file.Dispose();}
    finally{storage.Delete(path);}
   }
  }
 }
}
