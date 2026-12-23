using System.Net;
using Microsoft.Data.Sqlite;

static class AccountChecks {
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
 sealed class Clock:TimeProvider{
  public long Ticks;
  public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
  public override long GetTimestamp()=>Ticks;
 }
 static async Task FirstConnection(string folder){
  var db=new Db(folder);
  var clock=new Clock();
  var accounts=new Accounts(db,true,clock);
  var file=Path.Combine(folder,"first-admin.code");
  var remote=Context(IPAddress.Parse("192.0.2.5"));
  var user=new User("initial","Viewer",Password());
  Require(accounts.Who(remote) is {Setup:true,SetupCodeRequired:false}&&!File.Exists(file),"no code over HTTP");
  remote.Request.Scheme="https";
  Require(!new Accounts(db).Who(remote).SetupCodeAvailable,"local-only server");
  Require(accounts.Who(Context(IPAddress.Loopback.MapToIPv6())).Local&&!File.Exists(file),"mapped loopback");
  Directory.CreateDirectory(file);
  Require(accounts.Who(remote) is {SetupCodeRequired:true,SetupCodeAvailable:false},"fail closed on storage conflict");
  Directory.Delete(file);
  var state=accounts.Who(remote);
  var first=File.ReadAllText(file).Trim();
  Require(state is {Setup:true,SetupCodeAvailable:true}&&first.Length==24,"remote browser offers code");
  Require(!System.Text.Json.JsonSerializer.Serialize(state).Contains(first),"no code in response");
  if(!OperatingSystem.IsWindows())Require(File.GetUnixFileMode(file)==(UnixFileMode.UserRead|UnixFileMode.UserWrite),"owner-only code");
  Require(accounts.Who(remote)==state&&File.ReadAllText(file).Trim()==first,"repeat visits preserve code");
  Require(Status(accounts.Login(remote,user,true))==403&&Status(accounts.Login(remote,user,true,new string('x',24)))==403,"proof required");
  remote.Request.Scheme="http";
  Require(Status(accounts.Login(remote,user,true,first))==403,"no setup over remote HTTP");
  remote.Request.Scheme="https";
  clock.Ticks=TimeSpan.FromMinutes(10).Ticks;
  Require(Status(accounts.Login(remote,user,true,first))==403,"expired code");
  accounts.Who(remote);
  var second=File.ReadAllText(file).Trim();
  Require(second!=first,"reload reissues after expiry");
  accounts=new Accounts(db,true,clock);
  Require(Status(accounts.Login(remote,user,true,second))==403&&accounts.Empty(),"stale file not trusted after restart");
  accounts.Who(remote);
  var current=File.ReadAllText(file).Trim();
  Require(current!=second,"new process issues fresh code");
  Reject<Invalid>(()=>accounts.Login(remote,user with{Password="short"},true,current),"invalid password");
  Require(accounts.Empty(),"validation failure leaves setup open");
  using var start=new Barrier(2);
  Task<int?> Create(string name)=>Task.Run(()=>{
   var ctx=Context(IPAddress.Parse("192.0.2.6"));ctx.Request.Scheme="https";
   if(!start.SignalAndWait(TimeSpan.FromSeconds(5)))throw new TimeoutException("First connection barrier");
   return Status(accounts.Login(ctx,user with{Name=name},true,current));
  });
  var results=await Task.WhenAll(Create("first"),Create("second"));
  Require(results.Order().SequenceEqual(new int?[]{200,403}),"exactly one browser creates an administrator");
  Require(Stored(db,results[0]==200?"first":"second").Role=="Admin","first account always admin");
  Require(!File.Exists(file)&&Status(accounts.Login(remote,user,true,current))==403,"code consumed");
  Require(accounts.Who(remote) is {Setup:false,SetupCodeAvailable:false}&&!File.Exists(file),"configured server only offers login");
  var throttled=new Accounts(new Db(Path.Combine(folder,"throttle")));
  for(int i=0;i<8;i++)Reject<Invalid>(()=>throttled.Login(Context(),user with{Password=null},false),"invalid login");
  Reject<Invalid>(()=>throttled.Login(Context(),user,true),"blocked before account creation");
  Require(throttled.Empty(),"no account committed on throttling");
  Console.WriteLine("PASS: first connection, protected setup code, expiry, restart, replay, concurrent setup and throttling");
 }
 public static async Task Run(string folder){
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
