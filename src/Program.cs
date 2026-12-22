using Microsoft.Data.Sqlite;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Reflection;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

string? Option(string name)=>Array.IndexOf(args,name) is int i && i>=0&&i+1<args.Length?args[i+1]:null;
if(args.Contains("--install")||args.Contains("--remove-service")){
 if(!OperatingSystem.IsWindows()){
  Console.Error.WriteLine("Use the Linux install.sh script or run PingDesk in the foreground.");
  Environment.ExitCode=2;return;
 }
 Environment.ExitCode=Installer.Run(args.Contains("--remove-service"));return;
}
bool linux=OperatingSystem.IsLinux();
var dataRoot=linux?Environment.SpecialFolder.LocalApplicationData:Environment.SpecialFolder.CommonApplicationData;
string folder=Path.GetFullPath(Option("--data")??Path.Combine(Environment.GetFolderPath(dataRoot),"PingDesk"));
if((args.Contains("--backup")||args.Contains("--backup-now")||args.Contains("--reset-admin"))&&!File.Exists(Path.Combine(folder,"PingDesk.db"))){
 Console.Error.WriteLine("No PingDesk database found. Run the installer first, then run this tool as administrator.");
 Environment.ExitCode=2;return;
}
if(linux)Directory.CreateDirectory(folder,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
var db=new Db(folder);
var accounts=new Accounts(db);
if(Option("--backup") is string dest){db.Backup(dest);Console.WriteLine("Backup verified: "+dest);return;}
if(args.Contains("--backup-now")){
 var destPath=Path.Combine(folder,"Backups","Manual-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".db");
 Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);db.Backup(destPath);Console.WriteLine("Verified backup: "+destPath);return;
}
if(Option("--reset-admin") is string admin){
 Console.Write("New password: ");string pw="";
 for(;;){var k=Console.ReadKey(true);if(k.Key==ConsoleKey.Enter)break;if(k.Key==ConsoleKey.Backspace){if(pw.Length>0)pw=pw[..^1];}else if(!char.IsControl(k.KeyChar))pw+=k.KeyChar;}
 accounts.Set(new(admin,"Admin",pw),null);Console.WriteLine("\nAdministrator saved. Restart the service.");return;
}
bool plainHttp=args.Contains("--http");
if((plainHttp&&args.Contains("--https"))||(args.Contains("--local")&&args.Contains("--lan"))){
 Console.Error.WriteLine("Choose one protocol (--http or --https) and one access mode (--local or --lan).");
 Environment.ExitCode=2;return;
}
string scheme=plainHttp?"http":"https";
if(plainHttp)Console.WriteLine("Warning: HTTP sends passwords and session cookies without encryption.");
var port=int.Parse(Option("--port")??"8843",CultureInfo.InvariantCulture);
bool local=!args.Contains("--lan");
using var instanceLock=new FileStream(Path.Combine(folder,"service.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
static X509Certificate2 LoadCertificate(string folder){
 var certFile=Path.Combine(folder,"server.pfx");
 if(!File.Exists(certFile)){
  using var key=RSA.Create(3072);
  var req=new CertificateRequest("CN="+Environment.MachineName,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
  var san=new SubjectAlternativeNameBuilder();san.AddDnsName("localhost");san.AddDnsName(Environment.MachineName);san.AddIpAddress(IPAddress.Loopback);
  try{san.AddDnsName(Dns.GetHostEntry(Dns.GetHostName()).HostName);}catch{}
  req.CertificateExtensions.Add(san.Build());req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
  req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},false));
  using var generated=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10),DateTimeOffset.UtcNow.AddYears(2));
  File.WriteAllBytes(certFile,generated.Export(X509ContentType.Pfx,""));
  File.WriteAllBytes(Path.Combine(folder,"server.cer"),generated.Export(X509ContentType.Cert));
 }
 return X509CertificateLoader.LoadPkcs12FromFile(certFile,"",X509KeyStorageFlags.DefaultKeySet);
}
using var cert=plainHttp?null:LoadCertificate(folder);
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=AppContext.BaseDirectory,Args=[]});
if(OperatingSystem.IsWindows())builder.Services.AddWindowsService(o=>o.ServiceName="PingDesk");
builder.Services.AddSingleton(db);builder.Services.AddHostedService<Monitoring>();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k=>{
 k.AddServerHeader=false;k.Limits.MaxRequestBodySize=512*1024;
 if(local)k.Listen(IPAddress.Loopback,port,l=>{if(cert!=null)l.UseHttps(cert);});
 else k.ListenAnyIP(port,l=>{if(cert!=null)l.UseHttps(cert);});
});
var app=builder.Build();
var assembly=Assembly.GetExecutingAssembly();
var version=assembly.GetName().Version!.ToString(3);
var page=new StreamReader(assembly.GetManifestResourceStream("PingDesk.index.html")!).ReadToEnd().Replace("__PINGDESK_VERSION__",version);
app.Use(async (ctx,next)=>{
 ctx.Response.Headers.CacheControl="no-store";
 ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
 ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
 ctx.Response.Headers["Referrer-Policy"]="no-referrer";
 try{
  var path=(ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText??ctx.Request.Path.Value;
  if(!HttpMethods.IsGet(ctx.Request.Method)){
   if(ctx.Request.Headers["X-PingDesk"]!="1"||!ctx.Request.HasJsonContentType()||ctx.Request.Headers["Sec-Fetch-Site"]=="cross-site"){
    ctx.Response.StatusCode=403;return;
   }
  }
  if(path is not ("/" or "/api/who" or "/api/setup" or "/api/login" or "/api/logout")){
   var user=accounts.Current(ctx);
   if(user==null){ctx.Response.StatusCode=401;return;}
   if((path=="/api/users"||path=="/api/health")&&user.Role!="Admin"||(path=="/api/config"||path=="/api/activity"&&HttpMethods.IsPost(ctx.Request.Method))&&user.Role=="Viewer"){ctx.Response.StatusCode=403;return;}
   ctx.Items["session"]=user;
  }
  if(path=="/api/config"&&ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {IsReadOnly:false} size)
   size.MaxRequestBodySize=12*1024*1024;
  await next();
 }catch(Exception e)when(!ctx.Response.HasStarted&&!ctx.RequestAborted.IsCancellationRequested){
  ctx.Response.StatusCode=e is Conflict?409:e is Invalid or BadHttpRequestException?400:500;
  if(ctx.Response.StatusCode==500)app.Logger.LogError(e,"Request failed");
  await ctx.Response.WriteAsJsonAsync(new{error=e is Invalid or Conflict?e.Message:"Request failed. Check the service log."});
 }
});
app.MapGet("/",()=>Results.Content(page,"text/html; charset=utf-8"));
app.MapGet("/favicon.ico",()=>Results.NoContent());
app.MapGet("/api/who",(HttpContext c)=>new{setup=accounts.Empty(),local=Accounts.Local(c),logged=accounts.Current(c)!=null});
app.MapPost("/api/setup",(HttpContext c,User u)=>accounts.Login(c,u,true));
app.MapPost("/api/login",(HttpContext c,User u)=>accounts.Login(c,u,false));
app.MapPost("/api/logout",(HttpContext c)=>{accounts.Logout(c);return Results.Ok(new{ok=true});});
Session Actor(HttpContext c)=>(Session)c.Items["session"]!;
app.MapGet("/api/users",()=>accounts.List());
app.MapPost("/api/users",(User u,HttpContext c)=>{accounts.Set(u,Actor(c).Name);return Results.Ok(new{ok=true});});
app.MapGet("/api/health",()=>new{size=new FileInfo(Path.Combine(folder,"PingDesk.db")).Length,last=db.LastWrite,scheme,expires=cert?.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd"),folder,backup=db.LatestBackup(),backupError=db.BackupError});
app.MapGet("/api/state",(HttpContext c)=>Readings.Snapshot(db,Actor(c),c.RequestAborted));
app.MapPost("/api/config",(HttpContext c,Config cfg)=>db.Save(cfg,Actor(c)));
static (long a,long z) Bounds(Config s,long from,long to){
 long a=Math.Max(Db.Time-s.Keep*86400L,from),z=Math.Min(Db.Time,to);
 if(a>z||z-a>3651L*86400)throw new Invalid("Choose a period in retained history.");return(a,z);
}
static Target GetTarget(Config s,int id)=>s.Devices.FirstOrDefault(d=>d.Id==id)??throw new Invalid("Device no longer available.");
static int[] Ids(Config s,string ids){
 if(string.IsNullOrEmpty(ids))return [];
 var valid=ids.Split(',',StringSplitOptions.RemoveEmptyEntries).Select(x=>int.TryParse(x,out int i)?i:-1).ToHashSet();
 return s.Devices.Where(d=>valid.Contains(d.Id)).Select(d=>d.Id).ToArray();
}
using var heavy=new SemaphoreSlim(3);
app.MapGet("/api/series",async (HttpContext ctx,int id,long from,long to,int slots,bool stats)=>{
 var s=db.State;var (a,z)=Bounds(s,from,to);var d=GetTarget(s,id);
 var ct=ctx.RequestAborted;await heavy.WaitAsync(ct);
 try{
  using var c=db.Open();var m=Readings.Read(c,s,d,a,z,Math.Clamp(slots,1,1200),stats,ct);
  var rows=Readings.Events(c,a,z,[id]);
  return Results.Ok(new{m,outages=rows.Select(e=>new{a=Math.Max(a,e.A),end=Math.Min(z+1,e.Z??e.Ended??e.Last+1)})});
 }finally{heavy.Release();}
});
app.MapGet("/api/history",(int id,long from,long to,string filter,double threshold,int page)=>{
 var s=db.State;var (a,z)=Bounds(s,from,to);GetTarget(s,id);
 using var c=db.Open();using var q=Readings.Query(c,id,a,z,filter,threshold,"order by t desc limit 51 offset $o");q.Parameters.AddWithValue("$o",Math.Clamp(page,0,6500000)*50L);
 using var r=q.ExecuteReader();List<object[]> rows=[];
 while(r.Read())rows.Add([r.GetInt64(0),r.IsDBNull(1)?null!:r.GetDouble(1),r.GetString(2)]);
 return rows;
});
app.MapGet("/api/events",(string ids,long from,long to)=>{
 var s=db.State;var (a,z)=Bounds(s,from,to);using var c=db.Open();
 return Readings.Correlate(c,s,Readings.Events(c,a,z,Ids(s,ids)),default);
});
app.MapGet("/api/export",async (HttpContext c,string ids,long from,long to,string filter,double threshold)=>{
 var s=db.State;var (a,z)=Bounds(s,from,to);int[] list=Ids(s,ids);
 if(list.Length is <1 or >500)throw new Invalid("Select at least one device.");
 var names=ids.Split(',').Select(v=>int.TryParse(v,out int id)?id:-1).Where(list.Contains).Distinct().Select(id=>GetTarget(s,id)).Select(d=>d.Name+(d.Ip==d.Name?"":"_"+d.Ip));
 string name=Regex.Replace(string.Join("_vs_",names),@"[^\p{L}\p{N}.-]+","_");
 name=name[..Math.Min(135,name.Length)];
 await heavy.WaitAsync(c.RequestAborted);
 try{await Readings.Csv(db,c,list,a,z,filter,threshold,$"PingDesk_{name}_pings_{DateTimeOffset.FromUnixTimeSeconds(a):yyyyMMdd-HHmmss}_{DateTimeOffset.FromUnixTimeSeconds(z):yyyyMMdd-HHmmss}_UTC.csv");}
 finally{heavy.Release();}
});
app.MapGet("/api/activity",(int id,long? before)=>db.Activity(id,before??long.MaxValue));
app.MapPost("/api/activity",(ActivityNote entry,HttpContext c)=>{db.AddNote(entry,Actor(c));return Results.Ok(new{ok=true});});
Reports.Map(app,db);
Console.WriteLine($"PingDesk {scheme}://localhost:{port}/");
app.Run();
