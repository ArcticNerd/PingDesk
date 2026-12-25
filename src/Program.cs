using System.Diagnostics;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

string? Option(string name)=>Array.IndexOf(args,name) is int i && i>=0&&i+1<args.Length?args[i+1]:null;
bool linux=OperatingSystem.IsLinux();
var dataRoot=linux?Environment.SpecialFolder.LocalApplicationData:Environment.SpecialFolder.CommonApplicationData;
string DataFolder()=>Path.GetFullPath(Option("--data")??Path.Combine(Environment.GetFolderPath(dataRoot),"PingDesk"));
static FileStream LockInstance(string data)=>new(Path.Combine(data,"service.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
static void CheckMaintenance(Deployment deployment){
 if(deployment.PendingId()!=null)throw new Invalid("Update in progress. Finish recovery before maintenance.");
}
static FileStream LockForAccountMaintenance(string data){
 try{return LockInstance(data);}
 catch(IOException e){throw new IOException("Cannot lock the database for account maintenance. Stop the PingDesk service or foreground process and try again. "+e.Message,e);}
}
static string TerminalSettings(string argument){
 var start=new ProcessStartInfo("/bin/stty"){RedirectStandardOutput=true};
 start.ArgumentList.Add(argument);
 using var process=Process.Start(start)??throw new Invalid("Cannot configure terminal echo.");
 var settings=process.StandardOutput.ReadToEnd().Trim();
 process.WaitForExit();
 if(process.ExitCode!=0)throw new Invalid("Cannot configure terminal echo.");
 return settings;
}
static string PromptPassword(bool confirm){
 string ReadPassword(string prompt,TextReader? terminal){
  Console.Write(prompt);
  string? value;
  if(terminal!=null)value=terminal.ReadLine();
  else{
   var password=new StringBuilder();
   int overflow=0;
   for(;;){
    var key=Console.ReadKey(true);
    if(key.Key==ConsoleKey.Enter)break;
    if(key.Key==ConsoleKey.Backspace){
     if(overflow>0)overflow--;
     else if(password.Length>0)password.Length--;
    }else if(!char.IsControl(key.KeyChar)){
     if(password.Length==256)overflow++;
     else password.Append(key.KeyChar);
    }
   }
   value=overflow==0?password.ToString():null;
  }
  Console.WriteLine();
  Accounts.ValidatePassword(value);
  return value!;
 }
 string ReadCredentials(TextReader? terminal){
  var password=ReadPassword(confirm?"Administrator password: ":"New password: ",terminal);
  if(confirm&&ReadPassword("Confirm password: ",terminal)!=password)
   throw new Invalid("Passwords do not match.");
  return password;
 }
 if(OperatingSystem.IsWindows()){
  ConsoleCancelEventHandler cancel=(_,_)=>PasswordTerminal.DiscardWindowsInput();
  Console.CancelKeyPress+=cancel;
  try{return ReadCredentials(null);}
  finally{
   PasswordTerminal.DiscardWindowsInput();
   Console.CancelKeyPress-=cancel;
  }
 }
 if(!OperatingSystem.IsLinux())return ReadCredentials(null);
 // Linux may echo keystrokes received before Console.ReadKey disables echo.
 // Set the terminal state before displaying any password prompt.
 var original=TerminalSettings("-g");
 var terminalGate=new object();
 bool restored=false;
 void Restore(){
  lock(terminalGate){
   if(restored)return;
   PasswordTerminal.DiscardLinuxInput();
   TerminalSettings(original);
   PasswordTerminal.DiscardLinuxInput();
   restored=true;
  }
 }
 void RestoreOnSignal(PosixSignalContext context){
  try{Restore();}
  catch(Exception){/* The terminal may have disconnected. */}
  // Keep the default signal action after restoring the terminal.
 }
 using var interrupt=PosixSignalRegistration.Create(PosixSignal.SIGINT,RestoreOnSignal);
 using var quit=PosixSignalRegistration.Create(PosixSignal.SIGQUIT,RestoreOnSignal);
 using var hangup=PosixSignalRegistration.Create(PosixSignal.SIGHUP,RestoreOnSignal);
 using var terminate=PosixSignalRegistration.Create(PosixSignal.SIGTERM,RestoreOnSignal);
 try{
  lock(terminalGate){
   if(restored)throw new Invalid("Password entry was interrupted.");
   TerminalSettings("-echo");
  }
  // Read the inherited terminal directly so the console reader cannot reset echo.
  using var stdin=new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(0,ownsHandle:false),FileAccess.Read);
  using var terminal=new StreamReader(stdin,Console.InputEncoding,detectEncodingFromByteOrderMarks:false);
  return ReadCredentials(terminal);
 }finally{Restore();}
}
if(args.Contains("--confirm-retention-clock")){
 try{
  // Confirming time changes the next retention cutoff. Require an explicit data path and UTC date.
  if(args.Length!=4||args.Count(a=>a=="--data")!=1||args.Count(a=>a=="--confirm-retention-clock")!=1||
     Option("--data") is not string path||string.IsNullOrWhiteSpace(path)||path.StartsWith("--",StringComparison.Ordinal)||
     Option("--confirm-retention-clock") is not string day||day.StartsWith("--",StringComparison.Ordinal))
   throw new Invalid("Usage: PingDesk --data PATH --confirm-retention-clock YYYY-MM-DD");
  var root=DataFolder();
  if(!File.Exists(Path.Combine(root,"PingDesk.db")))throw new Invalid("Existing database required.");
  using var exclusive=LockInstance(root);
  CheckMaintenance(new Deployment(root));
  new Db(root,maintenanceOnly:true).ConfirmRetentionClock(day);
  Console.WriteLine("Confirmed UTC retention time. The next cleanup will apply the configured retention period.");
 }catch(Exception e){
  Console.Error.WriteLine("Cannot confirm retention time. Stop PingDesk before maintenance. "+e.Message);
  Environment.ExitCode=2;
 }
 return;
}
if(args.Contains("--check-exports")){
 var result=ExportGraphics.Check();
 Console.WriteLine(result.GraphicsMessage);
 Environment.ExitCode=result.GraphicsReady?0:1;
 return;
}
if(args.Contains("--setup-admin-for-install")){
 Console.Error.WriteLine("--setup-admin-for-install is no longer supported. Use the current installer and complete setup in your browser.");
 Environment.ExitCode=2;
 return;
}
if(args.Contains("--setup-admin")){
 try{
  var data=Option("--data");
  if(args.Count(a=>a=="--setup-admin")!=1||
    (args.Length!=1&&(args.Length!=3||args.Count(a=>a=="--data")!=1||
    string.IsNullOrWhiteSpace(data)||data.StartsWith("--",StringComparison.Ordinal))))
   throw new Invalid("Usage: PingDesk [--data PATH] --setup-admin");
  var setupFolder=DataFolder();
  if(!File.Exists(Path.Combine(setupFolder,"PingDesk.db")))
   throw new Invalid("No PingDesk database found. Run the installer first or check --data.");
  using var setupLock=LockForAccountMaintenance(setupFolder);
  var update=new Deployment(setupFolder);
  CheckMaintenance(update);
  var setupAccounts=new Accounts(new Db(setupFolder,maintenanceOnly:true));
  if(!setupAccounts.Empty()){
   throw new Invalid("First administrator setup is only available before any accounts exist.");
  }
  if(Console.IsInputRedirected||Console.IsOutputRedirected)
   throw new Invalid("Run first administrator setup in an interactive terminal.");
  Console.Write("Administrator username: ");
  var name=Console.ReadLine();
  Accounts.ValidateName(name);
  var password=PromptPassword(confirm:true);
  CheckMaintenance(update);
  if(!setupAccounts.CreateFirstAdministrator(name!,password))
   throw new Invalid("An account already exists.");
  Console.WriteLine("Administrator created. Start PingDesk to sign in.");
 }catch(Exception e){
  Console.Error.WriteLine("Administrator setup failed. "+e.Message);
  Environment.ExitCode=2;
 }
 return;
}
if(args.Contains("--reset-admin")){
 try{
  var name=Option("--reset-admin");
  var data=Option("--data");
  if(name==null||name.StartsWith("--",StringComparison.Ordinal)||args.Count(a=>a=="--reset-admin")!=1||
    (args.Length!=2&&(args.Length!=4||args.Count(a=>a=="--data")!=1||
    string.IsNullOrWhiteSpace(data)||data.StartsWith("--",StringComparison.Ordinal))))
   throw new Invalid("Usage: PingDesk [--data PATH] --reset-admin USERNAME");
  Accounts.ValidateName(name);
  string resetFolder=DataFolder();
  if(!File.Exists(Path.Combine(resetFolder,"PingDesk.db")))
   throw new Invalid("No PingDesk database found. Run the installer first, then run this tool as administrator.");

  using var resetLock=LockForAccountMaintenance(resetFolder);
  var update=new Deployment(resetFolder);
  CheckMaintenance(update);
  if(Console.IsInputRedirected)throw new Invalid("Run administrator reset in an interactive terminal.");
  var credential=PromptPassword(confirm:false);
  CheckMaintenance(update);
  new Accounts(new Db(resetFolder,maintenanceOnly:true)).ResetAdministrator(name,credential);
  Console.WriteLine("Administrator saved. Restart the service.");
 }catch(Exception e){
  Console.Error.WriteLine("Administrator reset failed. "+e.Message);
  Environment.ExitCode=2;
 }
 return;
}
if(args.Contains("--version")){
 Console.WriteLine($"PingDesk {Db.Build} (schema {Db.SchemaVersion})");return;
}
if(args.Contains("--backup-info")){
 try{
  var info=Db.InspectBackup(Option("--backup-info")??throw new Invalid("Supply a backup path."));
  Console.WriteLine(JsonSerializer.Serialize(info,Db.Json));
 }catch(Exception e){Console.Error.WriteLine("Cannot verify backup: "+e.Message);Environment.ExitCode=2;}
 return;
}
if(args.Contains("--backup")&&(Option("--backup") is not string target||target.StartsWith("--")||string.IsNullOrWhiteSpace(target))){
 Console.Error.WriteLine("Supply a new backup path after --backup.");Environment.ExitCode=2;return;
}
if(args.Contains("--install")||args.Contains("--remove-service")){
 if(!OperatingSystem.IsWindows()){
  Console.Error.WriteLine("Use the Linux install.sh script or run PingDesk in the foreground.");
  Environment.ExitCode=2;return;
 }
 Environment.ExitCode=Installer.Run(args.Contains("--remove-service"));return;
}
string folder=DataFolder();
if((args.Contains("--backup")||args.Contains("--backup-now"))&&!File.Exists(Path.Combine(folder,"PingDesk.db"))){
 Console.Error.WriteLine("No PingDesk database found. Run the installer first, then run this tool as administrator.");
 Environment.ExitCode=2;return;
}
if(args.Contains("--existing")&&!File.Exists(Path.Combine(folder,"PingDesk.db"))){
 Console.Error.WriteLine("Existing database missing. Check the data volume and restore the matching backup before restarting.");
 Environment.ExitCode=2;return;
}
if(linux)Directory.CreateDirectory(folder,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
var deployment=new Deployment(folder);
bool maintenance=Option("--backup")!=null||args.Contains("--backup-now");
Directory.CreateDirectory(folder);
bool preflight=args.Contains("--preflight");
bool check=args.Contains("--check-update")||args.Contains("--check-previous");
using var instanceLock=maintenance||preflight||check?null:LockInstance(folder);
Db db;
try{
 bool tls=!args.Contains("--http");
 bool existing=args.Contains("--existing");
 if(preflight){
  var result=ExportGraphics.Check();
  if(!result.GraphicsReady)throw new Invalid(result.GraphicsMessage);
  deployment.Preflight(tls,existing);return;
 }
 if(Option("--prepare-update") is string prepare){deployment.Prepare(prepare,tls,existing);return;}
 if(Option("--restore-update") is string restore){deployment.Restore(restore);return;}
 if(check){
  string? id=Option("--check-update");
  if(id==null&&!args.Contains("--check-previous"))throw new Invalid("Missing update identifier.");
  var pin=deployment.WaitReady(tls,id);
  if(pin!=null)Console.WriteLine("Certificate SHA-256: "+pin);
  if(id!=null)deployment.Accept(id,tls);
  return;
 }
 if(maintenance)CheckMaintenance(deployment);
 db=new Db(folder,maintenance,requireExisting:existing);
 if(deployment.PendingId() is string waiting)db.AcceptancePath=deployment.Accepted(waiting);
 if(args.Contains("--backup")||args.Contains("--backup-now")){
  var path=db.Backup(Option("--backup"));
  Console.WriteLine("Verified backup: "+path);return;
 }
 if(args.Contains("--upgrade")){Console.WriteLine($"PingDesk {Db.AppVersion} database ready, schema {Db.SchemaVersion}.");return;}
}catch(Exception e){
 Console.Error.WriteLine($"PingDesk {Db.AppVersion}: {e.Message}");Environment.ExitCode=2;return;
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
var accounts=new Accounts(db,allowRemoteSetup:!local);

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
  // Publish the private key last, so a retry never accepts a half-created pair.
  var publicFile=Path.Combine(folder,"server.cer");
  var staged=certFile+"."+Guid.NewGuid().ToString("N");
  try{
   File.WriteAllBytes(staged,generated.Export(X509ContentType.Pfx,""));
   File.WriteAllBytes(publicFile,generated.Export(X509ContentType.Cert));
   File.Move(staged,certFile);
  }finally{File.Delete(staged);}
 }
 return X509CertificateLoader.LoadPkcs12FromFile(certFile,"",X509KeyStorageFlags.DefaultKeySet);
}
using var cert=plainHttp?null:LoadCertificate(folder);
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=AppContext.BaseDirectory,Args=[]});
if(OperatingSystem.IsWindows())builder.Services.AddWindowsService(o=>o.ServiceName="PingDesk");
builder.Services.AddSingleton(db);
builder.Services.AddHostedService(_=>new AccountCleanup(accounts));
if(OperatingSystem.IsWindows()&&Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
 builder.Services.AddHostedService<Monitoring>(sp=>new WindowsMonitoring(db,sp.GetRequiredService<ILogger<Monitoring>>(),
  sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping,Environment.Exit));
else builder.Services.AddHostedService<Monitoring>();
var manualBackups=new ManualBackups(db,accounts);
builder.Services.AddHostedService(_=>manualBackups);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k=>{
 k.AddServerHeader=false;k.Limits.MaxRequestBodySize=512*1024;
 if(local)k.Listen(IPAddress.Loopback,port,l=>{if(cert!=null)l.UseHttps(cert);});
 else k.ListenAnyIP(port,l=>{if(cert!=null)l.UseHttps(cert);});
});
var app=builder.Build();
var assembly=Assembly.GetExecutingAssembly();
var version=Db.AppVersion;
var page=new StreamReader(assembly.GetManifestResourceStream("PingDesk.index.html")!).ReadToEnd().Replace("__PINGDESK_VERSION__",version);
app.Use(async (ctx,next)=>{
 ctx.Response.Headers.CacheControl="no-store";
 ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
 ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
 ctx.Response.Headers["Referrer-Policy"]="no-referrer";
 try{
  if(db.AcceptancePath!=null){
   if(RouteAccess.UpgradeProbe(ctx)
     &&db.SchedulerOnline&&deployment.PendingId() is string marker){
    _=accounts.Empty();
    await ctx.Response.WriteAsync(marker+" "+Db.Build);
   }else ctx.Response.StatusCode=503;
   return;
  }
  var path=(ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
  if(!HttpMethods.IsGet(ctx.Request.Method)){
   if(ctx.Request.Headers["X-PingDesk"]!="1"||!ctx.Request.HasJsonContentType()||ctx.Request.Headers["Sec-Fetch-Site"]=="cross-site"){
    ctx.Response.StatusCode=403;return;
   }
  }
  var user=accounts.Current(ctx);
  int access=RouteAccess.Check(ctx.Request.Method,path,user);
  if(access!=200){ctx.Response.StatusCode=access;return;}
  if(user!=null)ctx.Items["session"]=user;
  if(path=="/api/config"&&ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {IsReadOnly:false} size)
   size.MaxRequestBodySize=12*1024*1024;
  await next();
 }catch(Exception e)when(!ctx.Response.HasStarted&&!ctx.RequestAborted.IsCancellationRequested){
  ctx.Response.StatusCode=e is HistoryExpired?410:e is Conflict?409:e is Invalid or BadHttpRequestException?400:500;
  if(ctx.Response.StatusCode==500)app.Logger.LogError(e,"Request failed");
  await ctx.Response.WriteAsJsonAsync(new{error=e is Invalid or Conflict or HistoryExpired?e.Message:"Request failed. Check the service log."});
 }
});
app.MapGet("/",()=>Results.Content(page,"text/html; charset=utf-8"));
app.MapGet("/favicon.ico",()=>Results.NoContent());
app.MapGet("/api/who",(HttpContext c)=>accounts.Who(c));
// Preserve one active sign-in derivation without blocking the writer or queuing request threads.
using var signIn=new SemaphoreSlim(1,1);
async Task<IResult> Login(HttpContext c,User u,bool setup){
 if(!await signIn.WaitAsync(TimeSpan.FromSeconds(5),c.RequestAborted))
  return Results.Json(new{error="Sign-in is busy. Try again shortly."},statusCode:429);
 try{return accounts.Login(c,u,setup);}
 finally{signIn.Release();}
}
app.MapPost("/api/setup",(HttpContext c,FirstAdministrator u)=>Login(c,new User(u.Name,"Admin",u.Password),true));
app.MapPost("/api/login",(HttpContext c,User u)=>Login(c,u,false));
app.MapPost("/api/logout",(HttpContext c)=>{accounts.Logout(c);return Results.Ok(new{ok=true});});
Session Actor(HttpContext c)=>(Session)c.Items["session"]!;
app.MapGet("/api/users",()=>accounts.List());
app.MapPost("/api/users",(AccountChange change,HttpContext c)=>accounts.Change(c,Actor(c),change));
app.MapPost("/api/backups/manual",(HttpContext c,JsonElement body)=>manualBackups.Start(c,Actor(c),body));
app.MapGet("/api/backups/manual/{id}",(string id)=>manualBackups.Status(id));
app.MapGet("/api/health",async ()=>new{exports=await Reports.Health(db),version=Db.AppVersion,build=Db.Build,schema=Db.SchemaVersion,cleanup=db.LastCleanup,safeTime=db.SafeTime,retention=db.RetentionStatus(),size=new FileInfo(Path.Combine(folder,"PingDesk.db")).Length,last=db.LastWrite,scheduler=db.Health.Report(),scheme,expires=cert?.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd"),folder,backup=db.LatestBackup(),weeklyBackup=db.LatestWeeklyBackup(),automaticBackups=db.State.AutomaticBackupsEnabled,backupError=db.BackupError,lastAutomaticCopy=db.LastAutomaticCopy});
using var dashboards=new SemaphoreSlim(2);
app.MapGet("/api/state",async (HttpContext c)=>{
 await dashboards.WaitAsync(c.RequestAborted);
 try{await c.Response.WriteAsJsonAsync(Readings.Snapshot(db,Actor(c),c.RequestAborted),c.RequestAborted);}
 finally{dashboards.Release();}
});
app.MapPost("/api/config",(HttpContext c,Config cfg)=>{
 lock(db.Gate){
  var actor=Actor(c);
  if(!ReferenceEquals(accounts.Current(c),actor))return Results.StatusCode(403);
  return Results.Ok(db.Save(cfg,actor));
 }
});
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
var historyDeadline=TimeSpan.FromSeconds(30);
app.MapGet("/api/series",async (HttpContext ctx,int id,long from,long to,int slots,bool stats,bool? current)=>{
 var s=db.State;var (a,z)=Bounds(s,from,to);var d=GetTarget(s,id);
 using var abort=app.Lifetime.ApplicationStopping.Register(ctx.Abort);
 return await HistoryWork.Run<IResult>(db,ctx.RequestAborted,historyDeadline,(c,ct)=>{
  var m=Readings.Read(c,s,d,a,z,Math.Clamp(slots,1,1200),stats,ct,current==true);
  long nowMs=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
  long? Duration(Incident e)=>e.OverlapMs(a,z,nowMs);
  var view=Readings.EventWindow(c,a,z,[id],ct,Duration);
  return Results.Ok(new{m,from=a,to=z,outageCount=view.Total,longestMs=view.LongestMs,estimated=view.Estimated,truncated=view.Total>view.Rows.Count,
   outages=view.Rows.Select(e=>new{a=Math.Max(a,e.A),durationMs=Duration(e),uncertain=e.Uncertain,end=Math.Max(Math.Max(a,e.A),Math.Min(z+1,e.Z??e.Ended??e.Last+1))})});
 });
});
app.MapGet("/api/history",async (HttpContext ctx,int id,long from,long to,string filter,double threshold,int page,string? through,bool? current,long? beforeTime,long? beforeId)=>{
 var s=db.State;
 if(page<0||beforeTime.HasValue!=beforeId.HasValue)throw new Invalid("Invalid history cursor.");
 if(through==null&&page!=0)throw new HistoryExpired();
 using var abort=app.Lifetime.ApplicationStopping.Register(ctx.Abort);
 return await HistoryWork.Run(db,ctx.RequestAborted,historyDeadline,(c,ct)=>{
 // Pin the reader before copying the exclusions, never between their lookup and the page query.
 using(var pin=c.Cmd("select high from ledger"))pin.ExecuteScalar();
 long a,z,high;long[] late;
 if(through==null){(a,z)=Bounds(s,from,to);high=long.MaxValue;late=[];}
 else{
  var view=db.History.Resolve(through,id,s.Revision);
  a=Math.Max(from,view.Since);z=Math.Min(to,view.At);high=view.High;late=view.Late;
  if(a>z)throw new HistoryExpired();
 }
 GetTarget(s,id);
 var tail="and seq<=$high"+(late.Length==0?"":" and seq not in (select value from json_each($late))")+
  (beforeTime.HasValue?" and (t,seq)<($t,$seq)":"")+" order by t desc,seq desc limit 51"+(beforeTime.HasValue?"":" offset $o");
 using var q=Readings.Query(c,id,a,z,filter,threshold,tail);
 q.Parameters.AddWithValue("$high",high);
 if(late.Length>0)q.Parameters.AddWithValue("$late",JsonSerializer.Serialize(late));
 if(beforeTime.HasValue){q.Parameters.AddWithValue("$t",beforeTime.Value);q.Parameters.AddWithValue("$seq",beforeId!.Value);}
 else q.Parameters.AddWithValue("$o",Math.Min(page,6500000)*50L);
 using var r=q.ExecuteReader();List<object[]> rows=[];
 var history=new PolicyHistory(c,s,GetTarget(s,id),current==true,ct:ct);
 while(r.Read()){
  ct.ThrowIfCancellationRequested();
  var point=history.At(r.GetInt64(4));
  rows.Add([r.GetInt64(0),r.IsDBNull(1)?null!:r.GetDouble(1),r.GetString(2),r.GetInt64(4).ToString(),Readings.Fraction(r,5),point.Result(r),point]);
 }
 return rows;
 });
});
app.MapGet("/api/history-limit",(int? id,long? from)=>{
 var cfg=db.State;
 if(id.HasValue)GetTarget(cfg,id.Value);
 var through=db.History.Freeze(cfg,id,from);
 if(id is not int device)return Results.Ok(new{through});
 var view=db.History.Resolve(through,device,cfg.Revision);
 return Results.Ok(new{through,from=view.Since,to=view.At});
});
app.MapGet("/api/events",async (HttpContext ctx,string ids,long from,long to,bool? details)=>{
 var s=db.State;var (a,z)=Bounds(s,from,to);
 using var abort=app.Lifetime.ApplicationStopping.Register(ctx.Abort);
 return await HistoryWork.Run<IResult>(db,ctx.RequestAborted,historyDeadline,(c,ct)=>{
  var view=Readings.EventWindow(c,a,z,Ids(s,ids),ct);
  var rows=Readings.Correlate(c,s,view.Rows,ct);
  ctx.Response.Headers["X-PingDesk-Total"]=view.Total.ToString();
  ctx.Response.Headers["X-PingDesk-Truncated"]=view.Total>rows.Count?"true":"false";
  if(details==true)return Results.Ok(new{from=a,to=z,items=rows,total=view.Total,truncated=view.Total>rows.Count});
  return Results.Ok(rows);
 });
});
app.MapGet("/api/export",async (HttpContext c,string ids,long from,long to,string filter,double threshold,bool? current,string? timeZone)=>{
 var s=db.State;
 var parts=ids.Split(',');var list=new int[parts.Length];
 for(int i=0;i<parts.Length;i++)if(!int.TryParse(parts[i],out list[i]))throw new Invalid("Invalid device ID.");
 var devices=Reports.ValidateSelection(s,list,from,to,Db.Time).ToDictionary(d=>d.Id);
 Reports.ValidateFilter(filter,threshold);
 var zone=ExportTime.Resolve(timeZone);
 var names=list.Select(id=>devices[id]).Select(d=>d.Name+(d.Ip==d.Name?"":"_"+d.Ip));
 string name=Regex.Replace(string.Join("_vs_",names),@"[^\p{L}\p{N}.-]+","_");
 name=name[..Math.Min(135,name.Length)];
 Reports.RequireStorage(db);
 using var abort=app.Lifetime.ApplicationStopping.Register(c.Abort);
 await Readings.Csv(db,s,c,list,from,to,filter,threshold,$"PingDesk_{name}_pings_{zone.FileStamp(from)}_{zone.FileStamp(to)}_{zone.FileId}.csv",current==true,
  ()=>Reports.ValidateSelection(db.State,list,from,to,Db.Time),zone);
});
app.MapGet("/api/activity",(int id,long? before)=>db.Activity(id,before??long.MaxValue));
app.MapPost("/api/activity",(ActivityNote entry,HttpContext c)=>accounts.AddNote(c,Actor(c),entry));
Reports.Map(app,db);
RouteAccess.Validate(app);
// The host can stop gracefully after a background fault. Signal failure to
// process supervisors even when Run returns without throwing.
var monitoring=app.Services.GetServices<IHostedService>().OfType<Monitoring>().Single();
Console.WriteLine($"PingDesk {scheme}://localhost:{port}/");
app.Run();
if(monitoring.ExecuteTask?.IsFaulted==true)Environment.ExitCode=1;

static class PasswordTerminal{
 const int standardInput=0;
 const int flushInput=0;
 const int windowsStandardInput=-10;

 [DllImport("libc",EntryPoint="tcflush")]
 static extern int FlushLinux(int fd,int queue);
 [DllImport("kernel32.dll")]
 static extern IntPtr GetStdHandle(int handle);
 [DllImport("kernel32.dll")]
 [return:MarshalAs(UnmanagedType.Bool)]
 static extern bool FlushConsoleInputBuffer(IntPtr console);

 public static void DiscardLinuxInput()=>FlushLinux(standardInput,flushInput);
 public static void DiscardWindowsInput()=>FlushConsoleInputBuffer(GetStdHandle(windowsStandardInput));
}
