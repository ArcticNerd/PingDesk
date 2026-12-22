using SkiaSharp;
using Microsoft.Data.Sqlite;
using static ReportJob;

sealed class ReportGraphics(Config cfg,ReportOptions req,IReadOnlyList<DeviceReport> data,CancellationToken token){
 const int W=842,H=595;
 static readonly string[] colors=["087F77","6951B9","BE5621","2871B6","B6326D","567926","925026","374557"];
 const string Ink="17293B",Muted="506477",Red="BE3C39";
 SKCanvas canvas=null!;
 SKDocument? document;
 int page;
 string Range=>Date(req.From)+"  –  "+Date(req.To)+" UTC";
 bool Has(string key)=>req.Sections.Contains(key);
 static string F(double? n)=>n?.ToString("0.###")??"—";
 static string Loss(Summary m)=>m.Loss is null?"—":F(m.Loss)+"%";
 static SKColor Color(string c)=>SKColor.Parse("#"+c);
 void Rect(float x,float y,float w,float h,string color){
  using var p=new SKPaint{Color=Color(color)};
  canvas.DrawRect(x,y,w,h,p);
 }
 void Text(string text,float x,float y,float size=10,string color=Ink,float width=750,bool bold=false){
  using var face=SKTypeface.FromFamilyName(OperatingSystem.IsWindows()?"Segoe UI":"DejaVu Sans",bold?SKFontStyle.Bold:SKFontStyle.Normal);
  using var font=new SKFont(face,size);
  using var paint=new SKPaint{Color=Color(color),IsAntialias=true};
  if(font.MeasureText(text)>width){
   while(text.Length>0&&font.MeasureText(text+"…")>width)text=text[..^1];
   text+="…";
  }
  canvas.DrawText(text,x,y,SKTextAlign.Left,font,paint);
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
  Text("PingDesk",32,31,14,colors[0],150,true);Text(Range,515,31,10,Muted,300);
  Text(title,32,68,22,Ink,775,true);
  Rect(32,557,778,1,"D6E2E9");
  Text("ICMP monitoring    /    UTC    /    "+data.Count+" device"+(data.Count==1?"":"s"),32,578,9,Muted);
  if(document!=null)Text("Page "+page,752,578,9,Muted);
 }
 void Row(float y,int[] widths,string[] values,bool head=false){
  if(head)Rect(32,y-15,778,23,"E6F3F1");
  else Rect(32,y+7,778,1,"E3EAF0");
  int x=37;
  for(int i=0;i<values.Length;i++){Text(values[i],x,y,9,head?colors[0]:Ink,widths[i]-9,head);x+=widths[i];}
 }
 void Graph(IReadOnlyList<DeviceReport> items,float top,float h,bool loss=false){
  const float x0=82,w=711;
  float bottom=top+h;
  double peak=loss?100:Math.Max(.001,items.Max(d=>d.Stats.Max??0)*1.06);
  Text(loss?"Packet loss (%)":"Peak latency (ms)",32,top-17,11,Ink,210,true);
  if(!loss)Text("Red ticks mark missed replies",621,top-17,9,Red);
  for(int j=0;j<=4;j++){
   float y=bottom-j*h/4;
   Rect(x0,y,w,1,"DDE6EB");Text(F(peak*j/4),32,y+3,8,Muted,49);
  }
  for(int j=0;j<=5;j++){
   long t=req.From+(req.To-req.From)*j/5;
   Text(Date(t,req.To-req.From>=86400?"MM-dd HH:mm":"HH:mm:ss"),x0+w*j/5-24,bottom+15,8,Muted);
  }
  if(items.All(d=>d.Stats.Sent==0))Text("No readings in this period",300,top+h/2,13,Muted);
  for(int i=0;i<items.Count;i++){
   var item=items[i];var bins=item.Stats.Bins;var col=colors[i%colors.Length];
   using var stroke=new SKPaint{Color=Color(col),StrokeWidth=1.45f,IsAntialias=true};
   int last=-1;SKPoint prev=default;
   for(int j=0;j<bins.Length;j++){
    var b=bins[j];if(b.N+b.L==0)continue;
    float x=x0+w*(j+.5f)/bins.Length;
    if(!loss&&b.L>0){Rect(x-1,top,2,8,Red);last=-1;}
    if(!loss&&b.Peak==null)continue;
    double value=loss?100d*b.L/(b.N+b.L):b.Peak!.Value;
    var pt=new SKPoint(x,bottom-(float)(value/peak*h));
    var step=item.Device.Interval==0?item.Policy.Interval:item.Device.Interval;
    if(last>=0&&(j-last-1)*(req.To-req.From+1)<=step*bins.Length*2L)canvas.DrawLine(prev,pt,stroke);
    canvas.DrawCircle(pt,1.4f,stroke);last=j;prev=pt;
   }
  }
 }
 void Comparison(IReadOnlyList<DeviceReport> items){
  Page(items.Count==1?items[0].Device.Name:"Latency comparison");
  for(int i=0;i<items.Count;i++){
   var d=items[i].Device;int x=32+i%4*195,y=99+i/4*22;
   Rect(x,y-8,10,9,colors[i]);Text(d.Name+" · "+d.Ip,x+15,y,9,Ink,175);
  }
  Graph(items,166,355);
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
   int[] widths=[146,118,60,65,64,68,68,70,62,57];
   foreach(var chunk in data.Chunk(17)){
    Page("Network performance");
    Text("Times in milliseconds   ·   Reply rate excludes pauses   ·   No reply = estimated seconds without a response",32,92,10,Muted);
    Row(122,widths,["Device","Address","Sent","Lost","Reply %","Mean","P95","Peak","Jitter","No reply"],true);
    int y=146;
    foreach(var item in chunk){
     var m=item.Stats;
     Row(y,widths,[item.Device.Name,item.Device.Ip,m.Sent.ToString(),m.Lost.ToString(),F(100-m.Loss),F(m.Avg),F(m.P95),F(m.Max),F(m.Jitter),m.DownSecs.ToString()]);y+=24;
    }
   }
  }
  if(Has("comparison"))foreach(var chunk in data.Chunk(8))Comparison(chunk);
  if(Has("graphs")||Has("loss"))foreach(var item in data){
   var d=item.Device;var p=item.Policy;var m=item.Stats;
   Page(d.Name);
   var names=string.Join(", ",d.Groups.Select(g=>cfg.Groups.First(x=>x.Id==g).Name));
   Text($"{d.Ip}    /    {(names==""?"Ungrouped":names)}    /    Parent: {cfg.Devices.FirstOrDefault(x=>x.Id==d.Parent)?.Name??"None"}",32,89,10,Muted);
   Text($"Every {(d.Interval==0?p.Interval:d.Interval)} s    ·    Warning / critical: {p.Warn} / {p.Critical} ms, {p.Loss} / {p.LossCritical}% loss    ·    Offline: {p.Misses} misses    ·    Timeout: {p.Timeout} ms",32,108,9,Muted);
   int[] widths=[75,78,78,78,78,78,78,78,78,79];
   Row(136,widths,["Sent","Loss","Min ms","Mean","Median","P95","Max","Jitter","Lost","Down (s)"],true);
   Row(160,widths,[m.Sent.ToString(),Loss(m),F(m.Min),F(m.Avg),F(m.Median),F(m.P95),F(m.Max),F(m.Jitter),m.Lost.ToString(),m.DownSecs.ToString()]);
   if(Has("graphs"))Graph([item],205,Has("loss")?142:315);
   if(Has("loss"))Graph([item],Has("graphs")?410:205,Has("graphs")?110:315,true);
  }
  if(Has("outages")){
   int[] widths=[141,130,130,65,61,115,136];
   for(int i=0;i<Math.Max(1,events.Count);i+=17){
    Page("Outage history");
    Text("Latest 10,000 incidents overlapping the range. Upstream links use current dependencies and overlapping failures.",32,91,9,Muted);
    Row(120,widths,["Device","First missed","Recovered","Seconds","Missed","Reason","Possible upstream"],true);
    if(events.Count==0)Text("No outages recorded.",38,150);
    int y=144;
    foreach(var e in events.Skip(i).Take(17)){
     Row(y,widths,[cfg.Devices.First(d=>d.Id==e.Id).Name,Date(e.A),e.Z.HasValue?Date(e.Z.Value):e.Ended.HasValue?"Stopped":"Ongoing",((e.Z??e.Ended??Db.Time)-e.A).ToString(),e.Lost.ToString(),e.Why,e.Upstream??"—"]);y+=24;
    }
   }
  }
  if(Has("raw"))foreach(var item in data){
   int[] widths=[225,165,380];int i=0;
   using var q=Readings.Query(db,item.Device.Id,req.From,req.To,req.Filter,req.Threshold,"order by t desc limit 100");
   using var r=q.ExecuteReader();
   while(r.Read()){
    if(i%17==0){
     Page("Ping history · "+item.Device.Name);
     Text("Latest 100 matching readings per device. Use CSV for all matching readings.",32,93,10,Muted);
     Row(120,widths,["Timestamp (UTC)","Latency (ms)","Result"],true);
    }
    Row(144+i%17*24,widths,[Date(r.GetInt64(0)),r.IsDBNull(1)?"—":r.GetDouble(1).ToString("R"),r.IsDBNull(1)?r.GetString(2):r.GetDouble(1)>item.Policy.Critical?"Critical latency":r.GetDouble(1)>item.Policy.Warn?"High latency":"Success"]);i++;
   }
   if(i==0){Page("Ping history · "+item.Device.Name);Text("No matching readings.",37,148);}
  }
  if(req.Information)Information();
  pdf.EndPage();pdf.Close();
 }
 void Information(){
  using var face=SKTypeface.FromFamilyName(OperatingSystem.IsWindows()?"Segoe UI":"DejaVu Sans");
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
      int n=Math.Min(240,s.Length);
      while(n>1&&font.MeasureText(s[..n])>640)n--;
      if(n<s.Length){
       if(char.IsLowSurrogate(s[n]))n--;
       int space=s.LastIndexOf(' ',n);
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
