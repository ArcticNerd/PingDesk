using SkiaSharp;
using Microsoft.Data.Sqlite;
using System.Globalization;

sealed class ReportGraphics(Config cfg,ReportOptions req,IReadOnlyList<DeviceReport> data,CancellationToken token){
 public const int PanelSize=8;
 const int W=842,H=595;
 static readonly string[] colors=["087F77","6951B9","BE5621","2871B6","B6326D","567926","925026","374557"];
 static readonly (Func<Bin,bool> Present,string Label,string Color)[] gapMarkers=[
  (b=>b.L>0,"Network failures","BE3C39"),(b=>b.P>0,"Paused","6951B9"),
  (b=>b.Skipped>0,"Skipped","657687"),(b=>b.Errors>0,"Check errors","2871B6"),(b=>b.Unknown,"Unknown","A65D00")];
 const string Ink="17293B",Muted="506477";
 SKCanvas canvas=null!;
 SKDocument? document;
 int page;
 string Range=>req.Zone.Stamp(req.From)+"  –  "+req.Zone.Stamp(req.To)+(req.Zone.IsUtc?" UTC":"");
 bool Has(string key)=>req.Sections.Contains(key);
 static string F(double? n)=>n?.ToString("0.###")??"—";
 static string Coverage(Summary m)=>m.Coverage is >99.999 and <100?">99.999":F(m.Coverage);
 static string Loss(Summary m)=>m.Loss is null?"—":F(m.Loss)+"%";
 static SKColor Color(string c)=>SKColor.Parse("#"+c);
 void Rect(float x,float y,float w,float h,string color){
  using var p=new SKPaint{Color=Color(color)};
  canvas.DrawRect(x,y,w,h,p);
 }
 // A suffix often distinguishes two long names or addresses. Never split a
 // surrogate pair or combining sequence when shortening a display label.
 static string FitLabel(SKFont font,string text,float width){
  var starts=StringInfo.ParseCombiningCharacters(text);
  string Shorten(int count){
   int tail=(count+2)/3;
   return text[..starts[count-tail]]+"…"+(tail==0?"":text[starts[^tail]..]);
  }
  int lo=0,hi=starts.Length;
  while(lo+1<hi){
   int mid=(lo+hi)/2;
   if(font.MeasureText(Shorten(mid))<=width)lo=mid;
   else hi=mid;
  }
  return Shorten(lo);
 }
 float Text(string text,float x,float y,float size=10,string color=Ink,float width=750,bool bold=false,bool centered=false,bool exact=false){
  using var face=SKTypeface.FromFamilyName(ExportGraphics.Family,bold?SKFontStyle.Bold:SKFontStyle.Normal);
  using var font=new SKFont(face,size);
  using var paint=new SKPaint{Color=Color(color),IsAntialias=true};
  float measured=font.MeasureText(text);
  if(measured>width){
   font.Size=Math.Max(size*.85f,Math.Min(size,8));
   measured=font.MeasureText(text);
   if(measured>width){
    // Report values and timestamps must never turn into partial numbers.
    if(exact)font.ScaleX=width/measured;
    else text=FitLabel(font,text,width);
   }
   measured=font.MeasureText(text);
  }
  if(centered)x=Math.Clamp(x-measured/2,32,W-32-measured);
  canvas.DrawText(text,x,y,SKTextAlign.Left,font,paint);
  return measured;
 }
 void Page(string title){
  token.ThrowIfCancellationRequested();
  if(document!=null){
   if(page>0)document.EndPage();
   canvas=document.BeginPage(W,H);
  }
  page++;
  canvas.Clear(SKColors.White);
  Rect(0,0,W,5,colors[0]);
  Text(req.Basis+" thresholds"+(data.Any(d=>d.Stats.Unverified>0)?" · Unverified legacy replies excluded from threshold counts":""),120,31,9,Muted,390);
  Text("PingDesk",32,31,14,colors[0],150,true);
  Text(Range,515,31,req.Zone.IsUtc?10:9,Muted,300);
  if(!req.Zone.IsUtc)Text(req.Zone.Id,515,45,9,Muted,300);
  Text(title,32,68,22,Ink,775,true);
  Rect(32,557,778,1,"D6E2E9");
  Text("ICMP monitoring    /    "+(req.Zone.IsUtc?"UTC    /    ":"")+data.Count+" device"+(data.Count==1?"":"s"),32,578,9,Muted);
  Text("Includes readings committed by export start"+(req.HasFilter?" · Ping filter applies to individual readings":""),258,578,9,Muted,480);
  if(document!=null)Text("Page "+page,752,578,9,Muted);
 }
 void Row(float y,int[] widths,string[] values,bool head=false,Range? exactColumns=null){
  if(head)Rect(32,y-15,778,23,"E6F3F1");
  else Rect(32,y+7,778,1,"E3EAF0");
  int x=37;
  var (start,count)=exactColumns?.GetOffsetAndLength(values.Length)??(0,0);
  for(int i=0;i<values.Length;i++){
   Text(values[i],x,y,9,head?colors[0]:Ink,widths[i]-9,head,exact:i>=start&&i<start+count);
   x+=widths[i];
  }
 }
 void Graph(IReadOnlyList<DeviceReport> items,float top,float h,bool loss=false,bool comparison=false){
  Bin[] Bins(DeviceReport item)=>comparison&&item.ComparisonBins!=null?item.ComparisonBins:item.Stats.Bins;
  const float x0=82,w=711;
  float bottom=top+h;
  double peak=loss?100:Math.Max(.001,items.Max(d=>Math.Max(d.Stats.Max??0,d.Stats.Thresholds.Select(p=>p.Limits!.Critical).DefaultIfEmpty().Max()))*1.06);
  // Header and key get separate lines above the grid, independent of font metrics.
  Text(loss?"Packet loss (%)":"Peak latency (ms)",32,top-23,11,Ink,160,true);
  float markerX=x0;
  foreach(var (present,label,color) in gapMarkers){
   if(!items.Any(d=>Bins(d).Any(present)))continue;
   Rect(markerX,top-11,8,2,color);
   markerX+=12+Text(label,markerX+12,top-7,9,Muted,124)+16;
  }
  for(int j=0;j<=4;j++){
   float y=bottom-j*h/4;
   Rect(x0,y,w,1,"DDE6EB");Text(F(peak*j/4),32,y+3,8,Muted,49);
  }
  for(int j=0;j<=5;j++){
   long t=req.From+(req.To-req.From)*j/5;
   // The same local hour can occur twice. Label each tick with its own offset.
   var label=req.Zone.Format(t,req.To-req.From>=86400?"MM-dd HH:mm":"HH:mm:ss");
   if(!req.Zone.IsUtc)label+=" "+req.Zone.Offset(t);
   Text(label,x0+w*j/5,bottom+15,8,Muted,120,centered:true);
  }
  if(!loss){
   Text("Dashed warning / dotted critical",210,top-23,9,Muted,184);
   for(int i=0;i<items.Count;i++){
    var rules=items[i].Stats.Thresholds;
    for(int level=0;level<2;level++){
     using var dots=SKPathEffect.CreateDash(level==0?[6f,3f]:[2f,3f],0);
     using var pen=new SKPaint{Color=Color(items.Count==1?(level==0?"A87908":"DA5B24"):colors[i%colors.Length]),StrokeWidth=1,PathEffect=dots,IsAntialias=true};
     float? previous=null;
     float X(long at)=>x0+w*(float)Math.Clamp((at/1000d-req.From)/(req.To-req.From+1),0,1);
     for(int j=0;j<rules.Count;j++){
      var limits=rules[j].Limits!;
      float y=bottom-(float)((level==0?limits.Warn:limits.Critical)/peak*h);
      float start=X(rules[j].At),end=j+1<rules.Count?X(rules[j+1].At):x0+w;
      if(previous.HasValue)canvas.DrawLine(start,previous.Value,start,y,pen);
      canvas.DrawLine(start,y,end,y,pen);previous=y;
     }
    }
   }
  }
  var changes=items[0].Stats.Adjustments;
  if(changes.Count>0){
   Text("Amber lines mark clock adjustments",420,top-23,9,"A65D00",320);
   foreach(var change in changes){
    float x=x0+w*(float)((change[0]/1000d-req.From)/(req.To-req.From+1));
    Rect(x,top,1,h,"D78A26");
   }
  }
  if(items.All(d=>d.Stats.Sent==0)){
   string message=items.Any(d=>d.Stats.CheckErrors>0)?"Check errors without usable ping results":"No readings in this period";
   Text(message,markerX,top-7,9,Muted,W-32-markerX,true);
  }
  for(int i=0;i<items.Count;i++){
   var item=items[i];var bins=Bins(item);var col=colors[i%colors.Length];
   using var stroke=new SKPaint{Color=Color(col),StrokeWidth=1.45f,IsAntialias=true};
   SKPoint? prev=null;
   for(int j=0;j<bins.Length;j++){
    var b=bins[j];
    float x=x0+w*(j+.5f)/bins.Length;
    float width=w/bins.Length;
    bool gap=false;
    for(int mark=0;mark<gapMarkers.Length;mark++){
     var (present,_,color)=gapMarkers[mark];
     if(!present(b))continue;
     Rect(x-width/2,top+1+mark*3,Math.Max(1,width),2,color);gap=true;
    }
    if(gap)prev=null;
    if(loss?b.N+b.L==0:b.Peak==null){prev=null;continue;}
    double value=loss?100d*b.L/(b.N+b.L):b.Peak!.Value;
    var pt=new SKPoint(x,bottom-(float)(value/peak*h));
    if(prev is SKPoint previous)canvas.DrawLine(previous,pt,stroke);
    canvas.DrawCircle(pt,1.4f,stroke);prev=gap?null:pt;
   }
  }
 }
 void Comparison(IReadOnlyList<DeviceReport> items){
  Page(items.Count==1?items[0].Device.Name:"Latency comparison");
  for(int i=0;i<items.Count;i++){
   var d=items[i].Device;int x=32+i%4*195,y=87+i/4*28;
   Rect(x,y-8,10,9,colors[i]);
   Text(d.Name,x+15,y,9,Ink,173,true);
   Text(d.Ip,x+15,y+11,9,Muted,173);
  }
  Graph(items,166,355,comparison:true);
 }
 public void Png(Stream output){
  using var image=new SKBitmap(W*2,H*2);
  using var context=new SKCanvas(image);canvas=context;canvas.Scale(2);
  Comparison(data);
  using var encoded=image.Encode(SKEncodedImageFormat.Png,100);
  encoded.SaveTo(output);
 }
 public void Pdf(Stream output,SqliteConnection db,List<Incident> events){
  using var pdf=SKDocument.CreatePdf(output);document=pdf;
  if(Has("summary")){
   int[] widths=[109,92,54,50,52,53,51,51,54,55,48,50,59];
   foreach(var chunk in data.Chunk(17)){
    Page("Network performance");
    Text("Latency in ms  ·  Lost = network failures  ·  Est. (s) = sum of configured intervals for network failures",32,92,10,Muted);
    Row(122,widths,["Device","Address","Sent","Lost","Reply %","Mean","P95","Peak","Jitter","Est. (s)","Errors","Skips","Cov. %"],true);
    int y=146;
    foreach(var item in chunk){
     var m=item.Stats;
     Row(y,widths,[item.Device.Name,item.Device.Ip,m.Sent.ToString(),m.Lost.ToString(),F(100-m.Loss),F(m.Avg),F(m.P95),F(m.Max),F(m.Jitter),m.DownSecs.ToString(),m.CheckErrors.ToString(),m.Skip.ToString(),Coverage(m)],exactColumns:2..);y+=24;
    }
   }
  }
  if(Has("comparison"))foreach(var chunk in data.Chunk(PanelSize))Comparison(chunk);
  if(Has("graphs")||Has("loss"))foreach(var item in data){
   var d=item.Device;var p=item.Policy;var m=item.Stats;
   Page(d.Name);
   var names=string.Join(", ",d.Groups.Select(g=>cfg.Groups.First(x=>x.Id==g).Name));
   Text($"{d.Ip}    /    {(names==""?"Ungrouped":names)}    /    Parent: {cfg.Devices.FirstOrDefault(x=>x.Id==d.Parent)?.Name??"None"}",32,89,10,Muted);
   Text($"Latency warnings: {m.High-m.CriticalCount}    ·    Critical: {m.CriticalCount}    ·    Unverified: {m.Unverified}    ·    Thresholds: "+(m.Thresholds.Count==1?$"{m.Thresholds[0].Limits!.Warn} / {m.Thresholds[0].Limits!.Critical} ms":m.Thresholds.Count+" revisions"),32,108,9,Muted);
   int[] widths=[60,60,60,60,60,60,60,60,60,64,54,54,66];
   Row(136,widths,["Sent","Loss","Min ms","Mean","Median","P95","Max","Jitter","Lost","Est. (s)","Errors","Skips","Cov. %"],true);
   Row(160,widths,[m.Sent.ToString(),Loss(m),F(m.Min),F(m.Avg),F(m.Median),F(m.P95),F(m.Max),F(m.Jitter),m.Lost.ToString(),m.DownSecs.ToString(),m.CheckErrors.ToString(),m.Skip.ToString(),Coverage(m)],exactColumns:0..);
   Text("Lost = network failures  ·  Est. (s) = sum of configured intervals for network failures",32,184,9,Muted);
   // The last table note is at 184. Leave room for both chart header
   // lines and for the first chart's time labels before the next heading.
   const int firstTop=228,secondTop=420,firstBottom=356,lastBottom=520;
   bool latency=Has("graphs"),loss=Has("loss");
   if(latency)Graph([item],firstTop,(loss?firstBottom:lastBottom)-firstTop);
   if(loss)Graph([item],latency?secondTop:firstTop,lastBottom-(latency?secondTop:firstTop),true);
  }
  if(Has("outages")){
   int[] widths=req.Zone.IsUtc?[102,57,136,136,61,55,110,121]:[86,53,170,170,62,52,91,94];
   for(int i=0;i<Math.Max(1,events.Count);i+=17){
    Page("Outage history");
    Text("Full durations in seconds. ~ marks estimated durations. * marks legacy failed-check counts. Other counts are network failures.",32,91,9,Muted);
    Row(120,widths,["Device","ID","First failed check","Recovered","Seconds","Count","Reason","Possible upstream"],true);
    if(events.Count==0)Text("No outages recorded.",38,150);
    int y=144;
    foreach(var e in events.Skip(i).Take(17)){
     Row(y,widths,[cfg.Devices.First(d=>d.Id==e.Id).Name,e.Key.ToString(),req.Zone.Stamp(e.A,e.StartMs),e.Z.HasValue?req.Zone.Stamp(e.Z.Value,e.EndMs):e.Ended.HasValue?"Stopped":"Ongoing",(e.Uncertain?"~":"")+(e.DurationMs/1000d).ToString("0.###"),e.Lost.ToString()+(e.LegacyCount?"*":""),e.Why,e.Upstream??"—"],exactColumns:1..6);y+=24;
    }
   }
  }
  if(Has("raw"))foreach(var item in data){
   int[] widths=req.Zone.IsUtc?[225,120,130,295]:[285,120,130,235];int i=0;
   using var q=Readings.Query(db,item.Device.Id,req.From,req.To,req.Filter,req.Threshold,"order by t desc,seq desc limit 100");
   using var r=q.ExecuteReader();
   var history=new PolicyHistory(db,cfg,item.Device,req.Current,ct:token);
   while(r.Read()){
    if(i%17==0){
     Page("Ping history · "+item.Device.Name);
     Text(req.FilterLabel+" · Latest 100 matching readings per device. Use raw CSV for all matching readings.",32,93,10,Muted);
     Row(120,widths,["Timestamp ("+req.Zone.Id+")","Reading ID","Latency (ms)","Result"],true);
    }
    Row(144+i%17*24,widths,[req.Zone.Stamp(r.GetInt64(0),r.IsDBNull(5)?null:r.GetInt32(5)),r.GetInt64(4).ToString(),r.IsDBNull(1)?"—":r.GetDouble(1).ToString("R"),history.At(r.GetInt64(4)).Result(r)],exactColumns:0..3);i++;
   }
   if(i==0){Page("Ping history · "+item.Device.Name);Text(req.FilterLabel+" · No matching readings.",32,93,10,Muted);}
  }
  if(req.Information)Information();
  pdf.EndPage();pdf.Close();
 }
 void Information(){
  using var face=SKTypeface.FromFamilyName(ExportGraphics.Family);
  using var font=new SKFont(face,10);
  int y=560;
  foreach(var item in data){
   var d=item.Device;
   if(d.Info is not {} i)continue;
   void Heading(){
    if(y>405){Page("Device information");y=100;}
    Rect(32,y-14,778,22,"E6F3F1");
    Text(d.Name+"   /   "+d.Ip,39,y,10,colors[0],763,true);
    y+=27;
   }
   void Field(string label,string value){
    if(value.Length==0)return;
    bool first=true;
    foreach(var line in value.ReplaceLineEndings("\n").Split('\n')){
     var s=line;
     do{
      if(y>540){Heading();first=true;}
      if(first)Text(label,39,y,10,Muted,112,true);
      first=false;
      int n=s.Length;
      if(font.MeasureText(s)>640){
       var starts=StringInfo.ParseCombiningCharacters(s);
       int lo=0,hi=starts.Length;
       while(lo+1<hi){
        int mid=(lo+hi)/2;
        if(font.MeasureText(s[..starts[mid]])<=640)lo=mid;
        else hi=mid;
       }
       n=lo==0?(starts.Length>1?starts[1]:s.Length):starts[lo];
      }
      if(n<s.Length){
       int space=s.LastIndexOf(' ',n-1);
       if(space>n/2)n=space+1;
      }
      Text(s[..n],157,y,10,Ink,650);
      s=s[n..];y+=14;
     }while(s.Length>0);
    }
    y+=4;
   }
   Heading();
   Field("Type",i.Type);Field("Location",i.Location);Field("Asset tag",i.Asset);
   Field("Description",i.Description);Field("Management URL",i.Url);Field("Notes",i.Notes);
   y+=20;
  }
 }
}
