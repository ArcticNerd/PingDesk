using System.Net;
using Microsoft.Data.Sqlite;

static partial class AccountChecks {
 static DefaultHttpContext Context(IPAddress? address=null){
  var context=new DefaultHttpContext();
  context.Connection.RemoteIpAddress=address??IPAddress.Loopback;
  return context;
 }
 static int? Status(IResult result)=>(result as IStatusCodeHttpResult)?.StatusCode;
 static string Password()=>Guid.NewGuid().ToString("N");
 static void Require(bool condition,string label){
  if(!condition)throw new Exception("Account regression: "+label);
 }
 static void Reject<T>(Action action,string label) where T:Exception {
  try{action();}
  catch(T){return;}
  throw new Exception("Account regression: "+label);
 }
 static DefaultHttpContext Authenticate(Accounts accounts,string name,string password,bool setup=false){
  var login=Context();
  Require(Status(accounts.Login(login,new User(name,"Viewer",password),setup))==200,"login");
  var cookie=login.Response.Headers.SetCookie.Last()!.Split(';')[0];
  var request=Context();
  request.Request.Headers.Cookie=cookie;
  Require(accounts.Current(request)!=null,"issued session");
  return request;
 }
 static (string Name,string Role,string Salt,string Hash) Stored(Db db,string name){
  using var connection=db.Open();
  using var q=connection.Cmd("select name,role,hex(salt),hex(hash) from users where name=$n",("$n",name));
  using var r=q.ExecuteReader();
  Require(r.Read(),"stored account");
  return (r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3));
 }
 static async Task FirstConnection(string folder){
  var user=new User("initial","Viewer",Password());
  var address=IPAddress.Parse("192.0.2.5");
  foreach(var scheme in new[]{"http","https"}){
   var path=Path.Combine(folder,scheme);
   var db=new Db(path);
   var accounts=new Accounts(db,allowRemoteSetup:true);
   var remote=Context(address);
   remote.Request.Scheme=scheme;
   var file=Path.Combine(path,"first-admin.code");
   Require(accounts.Who(remote) is {Setup:true,Local:false,Logged:false}&&!File.Exists(file),"first visit needs only credentials");
   Require(accounts.Who(Context(IPAddress.Loopback.MapToIPv6())).Local,"mapped loopback");
   Reject<Invalid>(()=>accounts.Login(remote,user with{Password="short"},true),"invalid password");
   Require(accounts.Empty(),"validation failure leaves setup open");
   Require(Status(accounts.Login(remote,user,true))==200,"remote setup over "+scheme);
   var cookie=remote.Response.Headers.SetCookie.Last()!.Split(';')[0];
   remote.Request.Headers.Cookie=cookie;
   Require(accounts.Current(remote)?.Role=="Admin"&&!accounts.Who(remote).Setup,"first user signed in as admin");
   Require(!File.Exists(file),"no code file");
   var restarted=new Accounts(db,allowRemoteSetup:true);
   Require(!restarted.Who(remote).Setup&&Status(restarted.Login(remote,user,true))==403,"restart cannot reopen setup");
   Require(Status(restarted.Login(remote,user,false))==200,"ordinary login after restart");
  }
  var race=new Db(Path.Combine(folder,"race"));
  var shared=new Accounts(race,allowRemoteSetup:true);
  using var start=new Barrier(2);
  Task<int?> Create(string name,string scheme)=>Task.Run(()=>{
   var ctx=Context(address);ctx.Request.Scheme=scheme;
   if(!start.SignalAndWait(TimeSpan.FromSeconds(5)))throw new TimeoutException("First connection barrier");
   return Status(shared.Login(ctx,user with{Name=name},true));
  });
  var results=await Task.WhenAll(Create("first","http"),Create("second","https"));
  Require(results.Order().SequenceEqual(new int?[]{200,403}),"exactly one browser creates an administrator");
  Require(Stored(race,results[0]==200?"first":"second").Role=="Admin","first account always admin");
  var throttled=new Accounts(new Db(Path.Combine(folder,"throttle")));
  for(int i=0;i<8;i++)Reject<Invalid>(()=>throttled.Login(Context(),user with{Password=null},false),"invalid login");
  Reject<Invalid>(()=>throttled.Login(Context(),user,true),"blocked before account creation");
  Require(throttled.Empty(),"no account committed on throttling");
  Console.WriteLine("PASS: first connection, LAN HTTP and HTTPS, restart, replay, concurrent setup and throttling");
 }
 sealed class Clock:TimeProvider{
  public DateTimeOffset Now=DateTimeOffset.UtcNow;
  public override DateTimeOffset GetUtcNow()=>Now;
 }
 public static void NoteAuthorization(string folder){
  var db=new Db(folder);
  var clock=new Clock();
  var accounts=new Accounts(db,clock:clock);
  var adminCtx=Authenticate(accounts,"owner",Password(),true);
  var admin=accounts.Current(adminCtx)!;
  db.Save(db.State with{Devices=[new Target(1,"192.0.2.1","Fixture",[])]},admin);
  var password=Password();
  Require(Status(accounts.Change(adminCtx,admin,new("writer","Operator",password,"create")))==200,"create writer");
  var ctx=Authenticate(accounts,"writer",password);
  var writer=accounts.Current(ctx)!;
  var note=new ActivityNote(1,"fixture");
  Require(Status(accounts.AddNote(ctx,writer,note))==200,"authorized note");
  // Capture the admitted actor, then deterministically let each revocation
  // complete before the pending request reaches the write gate.
  accounts.Logout(ctx);
  Require(Status(accounts.AddNote(ctx,writer,note))==403,"queued note after logout");
  ctx=Authenticate(accounts,"writer",password);
  writer=accounts.Current(ctx)!;
  Require(Status(accounts.Change(adminCtx,admin,new("writer","Viewer")))==200,"demote operator");
  Require(Status(accounts.AddNote(ctx,writer,note))==403,"queued note after demotion");
  ctx=Authenticate(accounts,"writer",password);
  Require(Status(accounts.AddNote(ctx,accounts.Current(ctx)!,note))==403,"viewer note");
  clock.Now=clock.Now.AddDays(30);
  Require(Status(accounts.AddNote(adminCtx,admin,note))==403,"expired note");
  using var c=db.Open();
  using var q=c.Cmd("select count(*) from device_activity where manual=1");
  Require(q.ExecuteScalar() is 1L,"only the authorized note committed");
  Console.WriteLine("PASS: note write revalidates session after logout, demotion and expiry");
 }
 static void LoginRaceAndExpiry(string folder){
  var db=new Db(folder);
  var clock=new Clock();
  var accounts=new Accounts(db,clock:clock);
  var owner=Authenticate(accounts,"owner",Password(),true);
  var admin=accounts.Current(owner)!;
  var password=Password();
  void Change(AccountChange change)=>Require(Status(accounts.Change(owner,admin,change))==200,"concurrent account mutation");
  Change(new("Staff","Operator",password,"create"));
  void Race(Action revoke){
   var login=Context();
   var verified=false;
   Reject<Invalid>(()=>accounts.Login(login,new("staff","Admin",password),false,()=>{
    Require(!Monitor.IsEntered(db.Gate),"writer gate released for verification");
    verified=true;
    revoke();
   }),"account changed during verification");
   Require(verified&&login.Response.Headers.SetCookie.Count==0,"no stale ticket");
  }
  Race(()=>Change(new("Staff","Viewer",Action:"change-role")));
  var replacement=Password();
  Race(()=>Change(new("Staff",Password:replacement,Action:"replace-password")));
  password=replacement;
  Race(()=>Change(new("Staff",Action:"remove")));
  Change(new("Staff","Viewer",password,"create"));
  Race(()=>accounts.ResetAdministrator("Staff",Password()));
  Require(accounts.Prune()==(1,1),"only administrator ticket and one origin remain");
  clock.Now=clock.Now.AddMinutes(1);
  Require(accounts.Prune()==(1,0),"failed attempts expired");
  for(int i=1;i<=80;i++){
   var context=Context(IPAddress.Parse($"192.0.2.{i}"));
   Reject<Invalid>(()=>accounts.Login(context,new("staff","Viewer",null),false),"count failed attempts");
  }
  clock.Now=clock.Now.AddHours(12);
  Require(accounts.Current(owner)==null,"expired ticket denied before housekeeping");
  Require(accounts.Prune()==(0,16)&&accounts.Prune()==(0,0),"bounded cleanup drains expired origins and tickets");
  Console.WriteLine("PASS: login races with role edit, replacement, removal and reset, bounded ticket and origin expiry");
 }
 static async Task Routes(){
  // Upgrade readiness is handled before routing and does not depend on session state.
  var probe=Context();
  probe.Request.Path="/api/upgrade-ready";
  probe.Request.Method="GET";
  Require(RouteAccess.UpgradeProbe(probe),"loopback readiness");
  probe.Request.Method="POST";
  Require(!RouteAccess.UpgradeProbe(probe),"readiness requires GET");
  probe.Request.Method="GET";
  probe.Connection.RemoteIpAddress=IPAddress.Parse("192.0.2.1");
  Require(!RouteAccess.UpgradeProbe(probe),"readiness requires loopback");
  // Expected middleware result in anonymous, Viewer, Operator, Admin order.
  var matrix=new (int[] Expected,string[] Endpoints)[]{
   ([200,200,200,200],["GET /","GET /api/who","POST /api/setup","POST /api/login","POST /api/logout"]),
   ([401,200,200,200],["GET /favicon.ico","GET /api/state","GET /api/series","GET /api/history","GET /api/history-limit",
     "GET /api/events","GET /api/export","GET /api/activity","POST /api/reports","GET /api/reports/{id}",
     "GET /api/reports/{id}/file","POST /api/reports/{id}/cancel"]),
   ([401,403,200,200],["POST /api/config","POST /api/activity"]),
   ([401,403,403,200],["GET /api/users","POST /api/users","GET /api/health",
     "POST /api/backups/manual","GET /api/backups/manual/{id}"])
  };
  Session?[] users=[null,new("v","Viewer",DateTime.MaxValue),new("o","Operator",DateTime.MaxValue),new("a","Admin",DateTime.MaxValue)];
  await using var app=WebApplication.CreateBuilder().Build();
  foreach(var (expected,endpoints) in matrix){
   foreach(var endpoint in endpoints){
    var parts=endpoint.Split(' ');
    app.MapMethods(parts[1],[parts[0]],()=>Results.NoContent());
    for(int i=0;i<users.Length;i++)
     Require(RouteAccess.Check(parts[0],parts[1],users[i])==expected[i],endpoint+" "+(users[i]?.Role??"anonymous"));
   }
  }
  RouteAccess.Validate(app);
  app.MapDelete("/api/users",()=>Results.NoContent());
  Reject<InvalidOperationException>(()=>RouteAccess.Validate(app),"unclassified verb rejected at startup");
  Require(RouteAccess.Check("DELETE","/api/users",users[3])==403,"unclassified verb denied");
  Console.WriteLine("PASS: route and method access matrix, unclassified method denied");
 }
 // Opt in on an idle host. Keep wall-clock budgets out of shared-runner checks.
 static async Task WriterLatency(string folder){
  var db=new Db(folder);
  var accounts=new Accounts(db);
  var password=Password();
  var login=Authenticate(accounts,"writer",password,true);
  db.Save(new Config(1,2,1,1,50,[new(1,"127.0.0.1","Synthetic",[])],[]),accounts.Current(login)!);
  void Write()=>db.Append([new(1,Db.Time,1,"",1)]);
  for(int i=0;i<5;i++)Write();
  var delays=new double[20];
  for(int i=0;i<delays.Length;i++){
   using var start=new ManualResetEventSlim();
   var worker=Task.Factory.StartNew(()=>{
    var ctx=Context();
    start.Set();
    Require(Status(accounts.Login(ctx,new("writer","Viewer",password),false))==200,"concurrent sign-in");
   },TaskCreationOptions.LongRunning);
   Require(start.Wait(TimeSpan.FromSeconds(5)),"concurrent sign-in started");
   Thread.Sleep(15);
   Require(!worker.IsCompleted,"sign-in still running");
   var timer=System.Diagnostics.Stopwatch.StartNew();
   Write();
   delays[i]=timer.Elapsed.TotalMilliseconds;
   await worker;
  }
  using var c=db.Open();
  using var q=c.Cmd("select count(*) from samples");
  Require((long)q.ExecuteScalar()! == 5+delays.Length,"all concurrent writes saved");
  Array.Sort(delays);
  double p95=delays[(int)Math.Ceiling(delays.Length*.95)-1];
  Console.WriteLine($"Concurrent sign-in append ms (n={delays.Length}): p95={p95:F2}, max={delays[^1]:F2}");
  Require(p95<25&&delays[^1]<100,"concurrent append latency budget");
 }
 public static async Task Run(string folder){
  if(Environment.GetEnvironmentVariable("PINGDESK_LOGIN_BENCHMARK")=="1")await WriterLatency(Path.Combine(folder,"contention"));
  await Routes();
  NoteAuthorization(Path.Combine(folder,"notes"));
  LoginRaceAndExpiry(Path.Combine(folder,"expiry"));
  await FirstConnection(Path.Combine(folder,"browser"));
  var db=new Db(folder);
  var accounts=new Accounts(db);
  var adminPassword=Password();
  Require(Status(accounts.Login(Context(IPAddress.Parse("192.0.2.1")),new User("admin","Admin",adminPassword),true))==403,"remote setup refused");
  Reject<Invalid>(()=>accounts.Login(Context(),new User("admin","Viewer",""),true),"blank setup refused");
  Require(accounts.Empty(),"invalid setup leaves no accounts");
  var adminContext=Authenticate(accounts,"admin",adminPassword,setup:true);
  var admin=accounts.Current(adminContext)!;
  Require(admin.Role=="Admin","loopback bootstrap always creates Admin");
  Require(Status(accounts.Login(Context(),new User("other","Admin",Password()),true))==403,"second setup refused");

  var password=Password();
  Require(Status(accounts.Change(adminContext,admin,new("Staff","Viewer",password,"create")))==200,"explicit create");
  var viewerContext=Authenticate(accounts,"Staff",password);
  var original=Stored(db,"Staff");
  foreach(var name in new[]{"Staff","STAFF"}){
   Require(Status(accounts.Change(adminContext,admin,new(name,"Admin",Password(),"create")))==409,"duplicate create refused");
   Require(Stored(db,name)==original,"duplicate create leaves role and credentials unchanged");
  }
  Require(Status(accounts.Change(adminContext,admin,new("STAFF","Admin",Password())))==409,"legacy case-only password edit refused");
  Require(accounts.Current(viewerContext)?.Role=="Viewer","rejected duplicate leaves existing session");
  Reject<Invalid>(()=>accounts.Change(adminContext,admin,new("Staff","Admin","","replace-password")),"explicit blank replacement refused");
  Require(Stored(db,"Staff")==original,"failed password change leaves role and credentials unchanged");
  Require(Status(accounts.Change(adminContext,admin,new("Staff","Operator")))==200,"legacy role-only edit");
  var roleOnly=Stored(db,"Staff");
  Require(roleOnly.Role=="Operator"&&roleOnly.Salt==original.Salt&&roleOnly.Hash==original.Hash,"role-only edit preserves credentials");
  Require(accounts.Current(viewerContext)==null&&ReferenceEquals(accounts.Current(adminContext),admin),"role edit revokes target session only");

  var operatorContext=Authenticate(accounts,"Staff",password);
  var replaced=Password();
  Require(Status(accounts.Change(adminContext,admin,new("Staff",Password:replaced,Action:"replace-password")))==200,"explicit password-only update");
  var replacement=Stored(db,"Staff");
  Require(replacement.Role=="Operator"&&replacement.Salt!=roleOnly.Salt&&replacement.Hash!=roleOnly.Hash,"explicit replacement preserves role and changes credential");
  Reject<Invalid>(()=>accounts.Login(Context(),new User("Staff","Operator",password),false),"old password refused");
  Require(accounts.Current(operatorContext)==null&&ReferenceEquals(accounts.Current(adminContext),admin),"password edit revokes target session only");
  Require(accounts.Current(Authenticate(accounts,"Staff",replaced))?.Role=="Operator","explicit replacement signs in");

  var legacy=Password();
  Require(Status(accounts.Change(adminContext,admin,new("Staff","Viewer",legacy)))==200,"exact spelling legacy password edit");
  Require(accounts.Current(Authenticate(accounts,"Staff",legacy))?.Role=="Viewer","legacy edit applies password and role");
  var beforeReset=Stored(db,"Staff");
  Reject<Invalid>(()=>accounts.ResetAdministrator("Staff",""),"blank recovery refused");
  Reject<Invalid>(()=>accounts.ResetAdministrator("Staff",new string(' ',12)),"whitespace recovery refused");
  Require(Stored(db,"Staff")==beforeReset,"invalid recovery leaves role and credentials unchanged");
  using(var c=db.Open()){
   using(var fail=c.Cmd("create trigger reject_reset before update of hash on users begin select raise(abort,'fixture failure'); end"))fail.ExecuteNonQuery();
   Reject<SqliteException>(()=>accounts.ResetAdministrator("Staff",Password()),"database errors refuse recovery");
   Require(Stored(db,"Staff")==beforeReset,"failed recovery rolls back role and credentials");
   using var restore=c.Cmd("drop trigger reject_reset");
   restore.ExecuteNonQuery();
  }
  var recovered=Password();
  accounts.ResetAdministrator("STAFF",recovered);
  Reject<Invalid>(()=>accounts.Login(Context(),new User("Staff","Viewer",legacy),false),"recovering an account invalidates its old password");
  Require(accounts.Current(Authenticate(accounts,"Staff",recovered))?.Role=="Admin","valid recovery changes password and grants Admin");
  Require(Stored(db,"staff").Name=="Staff","reset preserves canonical username");

  var secondContext=Authenticate(accounts,"Staff",recovered);
  var second=accounts.Current(secondContext)!;
  using var start=new Barrier(2);
  Task<int?> Demote(DefaultHttpContext context,Session actor,string name)=>Task.Run(()=>{
   if(!start.SignalAndWait(TimeSpan.FromSeconds(5)))throw new TimeoutException("Account mutation barrier");
   return Status(accounts.Change(context,actor,new(name,"Viewer",Action:"change-role")));
  });
  var results=await Task.WhenAll(Demote(adminContext,admin,second.Name),Demote(secondContext,second,admin.Name));
  Require(results.Order().SequenceEqual(new int?[]{200,403}),"only one of two captured Admin sessions can demote the other");
  Require(new[]{Stored(db,"admin").Role,Stored(db,"Staff").Role}.Count(role=>role=="Admin")==1,"one administrator remains");

  var survivingContext=results[0]==200?adminContext:secondContext;
  var surviving=accounts.Current(survivingContext)!;
  Reject<Invalid>(()=>accounts.Change(survivingContext,surviving,new(surviving.Name,Action:"remove")),"last administrator cannot remove self");
  var demoted=results[0]==200?second:admin;
  Require(Status(accounts.Change(survivingContext,surviving,new(demoted.Name,Action:"remove")))==200,"explicit removal");
  accounts.Logout(survivingContext);
  Require(Status(accounts.Change(survivingContext,surviving,new("later","Admin",Password(),"create")))==403,"logged-out captured administrator cannot mutate");
  Console.WriteLine("PASS: local setup, duplicate accounts, role and credential changes, account recovery and concurrent administrator mutations");
 }
}
