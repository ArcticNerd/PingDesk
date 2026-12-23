using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using Microsoft.Data.Sqlite;

record ReportOptions(int[] Ids,long From,long To,string Format,string Csv,string[] Sections,string Filter="",double Threshold=0,int Group=0,bool Information=false,bool Current=false,bool FullHistory=false){
 public string Basis=>Current?"Current":"Historical";
 public bool HasFilter=>Reports.HasFilter(Filter);
 public string FilterLabel=>Filter=="Above threshold"
  ?FormattableString.Invariant($"Replies over {Threshold:R} ms")
  :HasFilter?Filter:"All pings";
}
record DeviceReport(Target Device,Summary Stats,Limits Policy,Bin[]? ComparisonBins=null);

static class Reports {
 static readonly ConcurrentDictionary<string,ReportJob> jobs=new();
 static readonly SemaphoreSlim slots=new(1);
 static readonly object gate=new();

 public static Target[] ValidateSelection(Config cfg,int[]? ids,long from,long to,long now){
  if(from>to||from<now-cfg.Keep*86400L||to>now)
   throw new Invalid("Select a valid range within retained history.");
  if(ids is not {Length:>0 and <=500})throw new Invalid("Select 1 to 500 devices.");
  var unique=ids.ToHashSet();
  if(unique.Count!=ids.Length)throw new Invalid("Select each device once.");
  var devices=cfg.Devices.Where(d=>unique.Contains(d.Id)).ToArray();
  if(devices.Length!=ids.Length)throw new Invalid("A selected device is no longer available. Refresh the device list.");
  return devices;
 }
 public static bool HasFilter(string filter)=>filter is not ("" or "all" or "All pings");
 public static void ValidateFilter(string filter,double threshold){
  if(HasFilter(filter)&&filter is not ("Failures only" or "Network failures" or "Check errors" or "No reply or check error" or "Replies only" or "Above threshold"))
   throw new Invalid("Unknown ping filter.");
  if(!double.IsFinite(threshold)||threshold<0)throw new Invalid("The latency filter threshold must be a finite, nonnegative number.");
 }
 static ReportJob Find(HttpContext c,string id){
  if(!jobs.TryGetValue(id,out var job)||!ReferenceEquals(job.Owner,c.Items["session"]))throw new Invalid("Export expired. Start another export.");
  return job;
 }
 public static void RequireStorage(Db db){
  try{ExportStorage.For(db).CheckWritable();}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){
   throw new Invalid("Check free space and service write permissions on the Exports directory.");
  }
 }
 public static async Task<object> Health(Db db){
  var graphics=await ExportGraphics.Status;
  string? error=null;
  try{RequireStorage(db);}catch(Invalid e){error=e.Message;}
  var storage=ExportStorage.For(db);
  return new{graphics.GraphicsReady,graphics.GraphicsMessage,storageReady=error==null,storageMessage=error??"Export storage is writable.",usage=storage.Status(),readers=HistoryWork.Status()};
 }
 public static void Map(WebApplication app,Db db){
  var storage=ExportStorage.For(db);
  storage.Prepare(app.Logger);
  var stopping=app.Lifetime.ApplicationStopping;
  async Task Reap(){
   using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
   try{
    while(await timer.WaitForNextTickAsync(stopping)){
     lock(gate){
      foreach(var job in jobs.Where(pair=>pair.Value.Expires<=DateTime.UtcNow))
       if(jobs.TryRemove(job.Key,out var expired))expired.Delete();
     }
     storage.Reconcile();
    }
   }catch(OperationCanceledException)when(stopping.IsCancellationRequested){}
  }
  _=Reap();
  app.Lifetime.ApplicationStopping.Register(()=>{
   ReportJob[] running;
   lock(gate)running=jobs.Values.ToArray();
   foreach(var job in running)job.Stop.Cancel();
  });
  app.Lifetime.ApplicationStopped.Register(()=>{
   Task[] work;
   lock(gate)work=jobs.Values.Select(j=>j.Work).OfType<Task>().ToArray();
   if(!Task.WaitAll(work,TimeSpan.FromSeconds(10)))app.Logger.LogWarning("Export workers did not finish shutdown cleanup within ten seconds");
   lock(gate)foreach(var job in jobs.Values.Where(j=>j.Work?.IsCompleted==true))job.Delete();
   storage.Reconcile();
   // Keep the ownership marker across restarts, including when unknown entries remain.
  });
  app.MapPost("/api/reports",async (HttpContext c,ReportOptions req)=>{
   var cfg=db.State;
   var user=(Session)c.Items["session"]!;
   var now=Db.Time;
   var devices=ValidateSelection(cfg,req.Ids,req.FullHistory?now:req.From,req.FullHistory?now:req.To,now);
   if(req.Format is not ("pdf" or "csv" or "both" or "png")||req.Csv is not ("combined" or "individual" or "summary" or "comparison" or "outages")||req.Sections==null)
    throw new Invalid("Check the export format and layout.");
   if(req.Group< -2||req.Group>0&&!cfg.Groups.Any(g=>g.Id==req.Group))throw new Invalid("The selected group is no longer available.");
   bool pdf=req.Format is "pdf" or "both",csv=req.Format is "csv" or "both";
   if(pdf&&(req.Sections.Length==0||req.Sections.Except(["summary","graphs","comparison","loss","outages","raw"]).Any()))
    throw new Invalid("Choose valid PDF content.");
   ValidateFilter(req.Filter,req.Threshold);
   if(req.HasFilter&&(req.Format=="png"||csv&&req.Csv is not ("combined" or "individual")||pdf&&!req.Sections.Contains("raw")))
    throw new Invalid("Ping filters require combined or individual CSV rows and the Individual pings section in PDF. Clear the filter or change the export options.");
   if(req.Format!="csv"&&await ExportGraphics.Status is {GraphicsReady:false} graphics)throw new Invalid(graphics.GraphicsMessage);
   RequireStorage(db);
   var id=Guid.NewGuid().ToString("N");
   var j=new ReportJob(db,cfg,user,devices,req,storage.PathFor(id));
   lock(gate){
    if(jobs.Count>=32){
     var oldest=jobs.Where(x=>x.Value.Expires!=DateTime.MaxValue).OrderBy(x=>x.Value.Expires).FirstOrDefault();
     if(oldest.Key!=null&&jobs.TryRemove(oldest.Key,out var expired))expired.Delete();
    }
    if(jobs.Values.Count(x=>ReferenceEquals(x.Owner,user)&&x.State is "queued" or "running")>=2||jobs.Count>=32)throw new Invalid("Too many exports. Wait or cancel an export.");
    if(stopping.IsCancellationRequested)throw new Invalid("The server is stopping.");
    jobs[id]=j;
    j.Work=Task.Run(async ()=>{
     string state="ready";
     try{
      await slots.WaitAsync(j.Stop.Token);
      try{j.Make();}
      finally{slots.Release();}
     }catch(OperationCanceledException){state="cancelled";}
     catch(Exception e){app.Logger.LogError(e,"Export failed");j.Error=e is Invalid?e.Message:"Export failed. Check disk space, fonts and service logs.";state="failed";}
     lock(gate){
      j.State=j.Cancelled||j.Stop.IsCancellationRequested?"cancelled":state;
      j.Expires=DateTime.UtcNow.AddMinutes(15);
      if(j.State!="ready")j.Delete();
     }
    });
   }
   return new{id};
  });
  app.MapGet("/api/reports/{id}",(HttpContext c,string id)=>{
   var j=Find(c,id);return new{state=j.State,progress=j.Progress,message=j.Message,error=j.Error,name=j.Name,selection=j.Selection};
  });
  app.MapPost("/api/reports/{id}/cancel",(HttpContext c,string id)=>{
   ReportJob j;
   lock(gate){
    j=Find(c,id);j.Cancelled=true;if(j.State=="ready"){j.State="cancelled";j.Delete();}
   }
   j.Stop.Cancel();
   return Results.Ok(new{ok=true});
  });
  app.MapGet("/api/reports/{id}/file",async (HttpContext c,string id,bool? preview)=>{
   ReportJob j;
   FileStream file;
   lock(gate){
    j=Find(c,id);if(j.State!="ready")throw new Invalid("File is not available.");
    storage.BeginDownload();
    try{file=j.OpenDownload();}
    catch{storage.EndDownload();throw;}
   }
   try{
    bool inline=preview==true&&j.Extension=="pdf";
    if(inline){
     c.Response.Headers.ContentDisposition="inline";
     c.Response.Headers.ContentSecurityPolicy="frame-ancestors 'self'";
    }
    string type=j.Extension switch{"pdf"=>"application/pdf","png"=>"image/png","zip"=>"application/zip",_=>"text/csv"};
    using var abort=stopping.Register(c.Abort);
    await Results.File(file,type,inline?null:j.Name,enableRangeProcessing:inline).ExecuteAsync(c);
   }finally{
    try{file.Dispose();}
    finally{
     lock(gate)j.CloseDownload();
     storage.EndDownload();
    }
   }
  });
 }
}

sealed class ReportJob(Db db,Config cfg,Session user,Target[] devices,ReportOptions req,string path){
 public readonly Session Owner=user;
 public DateTime Expires=DateTime.MaxValue;
 public Task? Work;
 public bool Cancelled;
 int downloads;
 bool retired,created;
 public readonly CancellationTokenSource Stop=new();
 public volatile string State="queued",Message="Waiting for export slot",Error="";
 public volatile int Progress;
 public string FilePath=>path;
 public object Selection{
  get{
   var options=req;
   return new{ids=devices.Select(d=>d.Id),from=options.From,to=options.To,current=options.Current,filter=options.Filter,threshold=options.Threshold,fullHistory=options.FullHistory};
  }
 }
 public string Name="";
 public string Extension="";
 CancellationToken Token {get;set;}
 public FileStream OpenDownload(){
  var file=ExportStorage.For(db).OpenDownload(path);
  downloads++;
  return file;
 }
 public void CloseDownload(){
  downloads--;
  if(retired&&downloads==0)ExportStorage.For(db).Delete(path);
 }
 public void Delete(){
  retired=true;
  if(created&&downloads==0)ExportStorage.For(db).Delete(path);
 }
 static string Safe(string value){
  var s=Regex.Replace(value,@"[^\p{L}\p{N}.-]+","_").Trim('.');
  return s.Length==0?"Device":s[..Math.Min(65,s.Length)];
 }
 public static string Date(long t,string pattern="yyyy-MM-dd HH:mm:ss")=>DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime.ToString(pattern,CultureInfo.InvariantCulture);
 string Label(Target d)=>Safe(d.Name)+"_"+d.Id;
 public void Make(){
  State="running";
  Readings.ExportSnapshot(db,Stop.Token,WriteSnapshot);
  Progress=100;Message="Ready";
 }
 void WriteSnapshot(SqliteConnection c,CancellationToken token){
  Token=token;
  long at=Db.Time,tick=Environment.TickCount64;
  var current=db.State;
  if(req.FullHistory)req=req with{From=at-current.Keep*86400L+1,To=at};
  Reports.ValidateSelection(current,req.Ids,req.From,req.To,at);
  CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
  bool pdf=req.Format is "pdf" or "both",png=req.Format=="png";
  bool multi=req.Format=="both"||req.Format=="csv"&&(req.Csv=="individual"||req.Information)||png&&devices.Length>ReportGraphics.PanelSize;
  Extension=multi?"zip":req.Format;
  var title=devices.Length==1?devices[0].Name:cfg.Groups.FirstOrDefault(g=>g.Id==req.Group)?.Name??devices.Length+"-Devices";
  var stem=$"PingDesk_{Safe(title)}_{Date(req.From,"yyyyMMdd-HHmmss")}_to_{Date(req.To,"yyyyMMdd-HHmmss")}_UTC_{req.Basis}";
  Name=stem+"."+Extension;
  using var file=ExportStorage.For(db).Create(path);
  created=true;
  using var zip=multi?new ZipArchive(file,ZipArchiveMode.Create,true):null;
  void Write(string name,Action<Stream> action){
   Token.ThrowIfCancellationRequested();
   if(zip==null)action(file);
   else{using var stream=zip.CreateEntry(name,CompressionLevel.Fastest).Open();action(stream);}
  }
  List<DeviceReport> reports=[];
  if(pdf||png||req.Csv=="summary"){
   foreach(var panel in devices.Chunk(ReportGraphics.PanelSize)){
    // A shared x axis needs identical bucket boundaries across mixed cadences.
    var items=panel.Select(d=>(Device:d,Policy:cfg.Policy(d))).ToArray();
    var common=png||pdf&&req.Sections.Contains("comparison")?items.Min(i=>i.Policy.Interval):0;
    foreach(var (d,policy) in items){
     Token.ThrowIfCancellationRequested();
     Message="Reading "+d.Name;Progress=5+45*reports.Count/devices.Length;
     int Bins(int step)=>(int)Math.Clamp((req.To-req.From+step)/step,1,700);
     int native=Bins(policy.Interval),shared=common>0?Bins(common):native;
     // Preserve individual plots in a combined PDF without rescanning the samples.
     var individual=pdf&&(req.Sections.Contains("graphs")||req.Sections.Contains("loss"));
     var overlay=individual&&native!=shared?new Summary(req.From,req.To,shared):null;
     var stats=Readings.Read(c,cfg,d,req.From,req.To,individual?native:shared,!png,Token,req.Current,overlay:overlay);
     reports.Add(new(d,stats,policy,overlay?.Bins));
    }
   }
  }
  Progress=52;Message="Preparing report";
  List<Incident> incidents=[];
  if((pdf&&req.Sections.Contains("outages"))||((req.Format is "csv" or "both")&&req.Csv=="outages")){
   incidents=Readings.Correlate(c,cfg,Readings.ReportEvents(c,req.From,req.To,req.Ids,tick,Token),Token,at);
  }
  if(pdf) Write(stem+".pdf",s=>new ReportGraphics(cfg,req,reports,Token).Pdf(s,c,incidents));
  if(png){
   int page=0;
   foreach(var chunk in reports.Chunk(ReportGraphics.PanelSize)){
    Write($"Graph-{++page}.png",s=>new ReportGraphics(cfg,req,chunk,Token).Png(s));
    Progress=52+45*page/((reports.Count+ReportGraphics.PanelSize-1)/ReportGraphics.PanelSize);
   }
  }
  if(req.Format is "csv" or "both"){
   Message="Writing CSV";
   void Csv(string name,Action<StreamWriter> fn)=>Write(name,s=>{
    using var w=new StreamWriter(s,new UTF8Encoding(true),65536,true);fn(w);
   });
   if(req.Information)Csv("Device information.csv",w=>{
    w.WriteLine("Device,Address,Type,Location,Asset tag,Description,Management URL,Notes");
    foreach(var d in devices){
     var i=d.Info??new();
     string[] values=[d.Name,d.Ip,i.Type,i.Location,i.Asset,i.Description,i.Url,i.Notes];
     w.WriteLine(string.Join(",",values.Select(Readings.Cell)));
    }
   });
   if(req.Csv=="individual"){
    foreach(var d in devices)Csv(Label(d)+".csv",w=>Raw(w,c,[d]));
   }else Csv(stem+".csv",w=>{
    if(req.Csv=="summary"){
     w.WriteLine("Device,Address,Sent,Lost,Loss_percent,Reply_percent,Min_ms,Average_ms,Max_ms,Median_ms,P95_ms,Jitter_ms,Estimated_no_reply_seconds,Check_errors,Known_slots,Skipped,Timestamp_collisions,Coverage_percent,Unknown_history,Threshold_basis,Warning_count,Critical_count,Unverified_replies");
     foreach(var item in reports){
      var m=item.Stats;
      w.WriteLine($"{Readings.Cell(item.Device.Name)},{Readings.Cell(item.Device.Ip)},{m.Sent},{m.Lost},{m.Loss},{100-m.Loss},{m.Min},{m.Avg},{m.Max},{m.Median},{m.P95},{m.Jitter},{m.DownSecs},{m.CheckErrors},{m.Scheduled},{m.Skip},{m.Collisions},{m.Coverage},{m.Unknown},{req.Basis},{m.High-m.CriticalCount},{m.CriticalCount},{m.Unverified}");
     }
    }else if(req.Csv=="outages"){
     w.WriteLine("Device,Address,First missed UTC,Recovered UTC,Stopped UTC,Missed,Reason,Possible upstream,Incident_ID,Duration_ms,Estimated,Threshold_basis,Count_basis");
     foreach(var e in incidents){
      var d=devices.First(x=>x.Id==e.Id);
      w.WriteLine($"{Readings.Cell(d.Name)},{Readings.Cell(d.Ip)},{Date(e.A)}{(e.StartMs.HasValue?"."+e.StartMs.Value.ToString("000"):"")},{(e.Z.HasValue?Date(e.Z.Value)+(e.EndMs.HasValue?"."+e.EndMs.Value.ToString("000"):""):"")},{(e.Ended.HasValue?Date(e.Ended.Value)+(e.EndMs.HasValue?"."+e.EndMs.Value.ToString("000"):""):"")},{e.Lost},{Readings.Cell(e.Why)},{Readings.Cell(e.Upstream)},{e.Key},{e.DurationMs},{e.Uncertain},{req.Basis},{(e.LegacyCount?"Legacy failed checks":"Network failures")}");
     }
    }else if(req.Csv=="comparison")Compare(w,c);
    else Raw(w,c,devices);
   });
  }
 }
 int done;
 void Raw(StreamWriter w,SqliteConnection c,Target[] selected){
  Readings.WriteRaw(w,c,cfg,selected,req.From,req.To,req.Filter,req.Threshold,req.Current,Token,
   (index,t)=>Progress=55+(int)(44*(done+index+(t-req.From)/(double)(req.To-req.From+1))/devices.Length));
  done+=selected.Length;
 }
 void Compare(StreamWriter w,SqliteConnection c){
  w.WriteLine("Timestamp (UTC) ["+req.Basis+" thresholds],"+string.Join(",",devices.Select(d=>Readings.Cell(d.Name+" ("+d.Ip+") ms"))));
  // Merge indexed, ordered cursors without materializing a full timestamp grid.
  var queries=devices.Select(d=>Readings.Query(c,d.Id,req.From,req.To)).ToArray();
  var readers=new List<SqliteDataReader>();
  var next=new PriorityQueue<int,long>();
  try{
   void Advance(int i){if(readers[i].Read())next.Enqueue(i,readers[i].GetInt64(0));}
   for(int i=0;i<queries.Length;i++){readers.Add(queries[i].ExecuteReader());Advance(i);}
   var values=new string[devices.Length];
   List<int> consumed=[];
   while(next.TryPeek(out _,out var t)){
    consumed.Clear();
    Token.ThrowIfCancellationRequested();Array.Clear(values);
    while(next.TryPeek(out var i,out var time)&&time==t){
     next.Dequeue();var r=readers[i];
     values[i]=r.IsDBNull(1)?Readings.Cell(r.GetString(2)):r.GetDouble(1).ToString("R");consumed.Add(i);
    }
    foreach(int index in consumed)Advance(index);
    w.WriteLine(Date(t)+","+string.Join(",",values));
    Progress=55+(int)(44*(t-req.From)/(req.To-req.From+1));
   }
  }finally{foreach(var r in readers)r.Dispose();foreach(var q in queries)q.Dispose();}
 }
}
