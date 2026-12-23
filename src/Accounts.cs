using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;

record AccountChange(string Name,string? Role=null,string? Password=null,string? Action=null);

record FirstAdministrator(string Name,string? Password,string? SetupCode=null);
record SignInState(bool Setup,bool Local,bool Logged,bool SetupCodeRequired,bool SetupCodeAvailable);

class Accounts(Db db,bool allowRemoteSetup=false,TimeProvider? timeProvider=null){
 readonly TimeProvider clock=timeProvider??TimeProvider.System;
 string CodePath=>Path.Combine(db.Folder,"first-admin.code");
 byte[]? codeDigest;
 long issuedAt;
 bool CodeValid=>codeDigest!=null&&clock.GetElapsedTime(issuedAt)<TimeSpan.FromMinutes(10);
 bool RemoteSetup(HttpContext ctx)=>allowRemoteSetup&&ctx.Request.IsHttps&&ctx.Connection.RemoteIpAddress!=null&&!Local(ctx);

 static FileStream CreateCodeFile(string path){
  if(!OperatingSystem.IsWindows())return new FileStream(path,new FileStreamOptions{
   Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None,
   UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite
  });
  // Standalone servers can use a directory with inherited read access.
  using var identity=WindowsIdentity.GetCurrent();
  var acl=new FileSecurity();
  acl.SetAccessRuleProtection(true,false);
  foreach(var sid in new[]{identity.User!,new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),
    new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
   acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,AccessControlType.Allow));
  return new FileInfo(path).Create(FileMode.CreateNew,FileSystemRights.Write,FileShare.None,4096,FileOptions.None,acl);
 }
 // Only this process can validate its own unexpired code.
 // A file left behind by an earlier process grants no access.
 bool OfferCode(){
  if(CodeValid&&File.Exists(CodePath))return true;
  codeDigest=null;
  var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
  var temp=CodePath+"."+Guid.NewGuid().ToString("N");
  try{
   using(var file=CreateCodeFile(temp))file.Write(System.Text.Encoding.ASCII.GetBytes(code+"\n"));
   File.Move(temp,CodePath,true);
   codeDigest=Digest(code);
   issuedAt=clock.GetTimestamp();
   return true;
  }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
   RemoveCodeFile(temp);
   return false;
  }
 }
 static void RemoveCodeFile(string path){
  try{File.Delete(path);}
  catch(Exception e)when(e is IOException or UnauthorizedAccessException){
   Console.Error.WriteLine("Could not remove the first administrator code file. Check data directory permissions.");
  }
 }
 static byte[] Digest(string code)=>SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code));
 bool AuthorizedForSetup(HttpContext ctx,string? code)=>Local(ctx)||
  (RemoteSetup(ctx)&&CodeValid&&File.Exists(CodePath)&&code is {Length:24}&&CryptographicOperations.FixedTimeEquals(codeDigest!,Digest(code.ToUpperInvariant())));
 public SignInState Who(HttpContext ctx){
  lock(db.Gate){
   bool setup=Empty();
   bool required=setup&&RemoteSetup(ctx);
   return new(setup,Local(ctx),Current(ctx)!=null,required,required&&OfferCode());
  }
 }

 readonly ConcurrentDictionary<string,Session> tickets=new();
 readonly Dictionary<string,(int Count,long Until)> tries=new();
 static string Cookie(HttpContext ctx)=>ctx.Request.IsHttps?"__Host-pingdesk":"pingdesk-http";
 public bool Empty(){
  using var c=db.Open();using var q=c.Cmd("select count(*) from users");
  return (long)q.ExecuteScalar()! == 0;
 }
 public static bool Local(HttpContext ctx)=>ctx.Connection.RemoteIpAddress is {} ip && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6?ip.MapToIPv4():ip);
 public Session? Current(HttpContext ctx){
  if(ctx.Request.Cookies.TryGetValue(Cookie(ctx),out var key)&&tickets.TryGetValue(key,out var sess)&&sess.Until>DateTime.UtcNow)return sess;
  return null;
 }
 public void Logout(HttpContext ctx){
  lock(db.Gate){
   if(ctx.Request.Cookies.TryGetValue(Cookie(ctx),out var key))tickets.TryRemove(key,out _);
  }
  ctx.Response.Cookies.Delete(Cookie(ctx),new(){Secure=ctx.Request.IsHttps,Path="/"});
 }
 public object List(){
  using var c=db.Open();using var q=c.Cmd("select name,role from users order by name");using var r=q.ExecuteReader();
  List<User> users=[];while(r.Read())users.Add(new(r.GetString(0),r.GetString(1)));return users;
 }
 public static void ValidateName(string? name){
  if(name==null||!Regex.IsMatch(name,@"\A[A-Za-z0-9._-]{1,48}\z"))
   throw new Invalid("Use a short username with letters, numbers, dots, underscores or dashes.");
 }
 static byte[] Hash(string password,byte[] salt)=>Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
 public static void ValidatePassword(string? password){
  if(string.IsNullOrWhiteSpace(password)||password.Length<12||password.Length>256)
   throw new Invalid("Use a password of 12–256 characters with at least one non-whitespace character.");
 }
 static (byte[] Salt,byte[] Hash) Credentials(string? password){
  ValidatePassword(password);
  var salt=RandomNumberGenerator.GetBytes(16);
  return (salt,Hash(password!,salt));
 }
 void Revoke(string name){
  foreach(var pair in tickets.Where(p=>string.Equals(p.Value.Name,name,StringComparison.OrdinalIgnoreCase)))
   tickets.TryRemove(pair.Key,out _);
 }
 static bool Role(string? role)=>role is "Admin" or "Operator" or "Viewer";
 static void Insert(SqliteConnection connection,SqliteTransaction tx,string name,string role,(byte[] Salt,byte[] Hash) credentials){
  using var q=connection.Cmd("insert into users(name,role,salt,hash) values ($n,$r,$s,$p)",
   ("$n",name),("$r",role),("$s",credentials.Salt),("$p",credentials.Hash));
  q.Transaction=tx;
  q.ExecuteNonQuery();
 }
 static void ReplacePassword(SqliteConnection connection,SqliteTransaction tx,string name,string role,(byte[] Salt,byte[] Hash) credentials){
  using var q=connection.Cmd("update users set role=$r,salt=$s,hash=$p where name=$n collate nocase",
   ("$n",name),("$r",role),("$s",credentials.Salt),("$p",credentials.Hash));
  q.Transaction=tx;
  q.ExecuteNonQuery();
 }
 public bool CreateFirstAdministrator(string name,string password){
  ValidateName(name);
  return CreateFirstAdministrator(name,Credentials(password));
 }
 bool CreateFirstAdministrator(string name,(byte[] Salt,byte[] Hash) credentials){
  using var c=db.Open();
  using var tx=c.BeginTransaction();
  using var empty=c.Cmd("select not exists(select 1 from users)");
  empty.Transaction=tx;
  if((long)empty.ExecuteScalar()! == 0)return false;
  Insert(c,tx,name,"Admin",credentials);
  tx.Commit();
  if(codeDigest!=null){
   codeDigest=null;
   RemoveCodeFile(CodePath);
  }
  return true;
 }
 public void ResetAdministrator(string name,string password){
  ValidateName(name);
  var credentials=Credentials(password);
  lock(db.Gate){
   using var c=db.Open();
   using var tx=c.BeginTransaction();
   using var existing=c.Cmd("select name from users where name=$n collate nocase",("$n",name));
   existing.Transaction=tx;
   if(existing.ExecuteScalar() is string canonical)ReplacePassword(c,tx,canonical,"Admin",credentials);
   else Insert(c,tx,name,"Admin",credentials);
   tx.Commit();
   Revoke(name);
  }
 }
 public IResult Change(HttpContext context,Session actor,AccountChange change){
  ValidateName(change.Name);
  // Older clients can create accounts and edit an exact existing name with the original payload.
  bool legacyPasswordEdit=change.Action==null&&change.Role!="Remove"&&!string.IsNullOrEmpty(change.Password);
  var action=change.Action??(change.Role=="Remove"?"remove":legacyPasswordEdit?"create":"change-role");
  if(action is not ("create" or "change-role" or "replace-password" or "remove"))
   throw new Invalid("Choose a valid account action.");
  if((action is "create" or "change-role"||action=="replace-password"&&change.Role!=null)&&!Role(change.Role))
   throw new Invalid("Choose a valid account role.");
  if(action=="change-role"&&!string.IsNullOrEmpty(change.Password))
   throw new Invalid("Choose the replace-password action to change a password.");
  var credentials=action is "create" or "replace-password"?Credentials(change.Password):default;
  lock(db.Gate){
   if(actor.Role!="Admin"||!ReferenceEquals(Current(context),actor))return Results.StatusCode(403);
   using var c=db.Open();
   using var tx=c.BeginTransaction();
   using(var acting=c.Cmd("select role from users where name=$n collate nocase",("$n",actor.Name))){
    acting.Transaction=tx;
    if(!Equals(acting.ExecuteScalar(),"Admin"))return Results.StatusCode(403);
   }
   string? name=null, role=null;
   using(var target=c.Cmd("select name,role from users where name=$n collate nocase",("$n",change.Name))){
    target.Transaction=tx;
    using var reader=target.ExecuteReader();
    if(reader.Read()){
     name=reader.GetString(0);
     role=reader.GetString(1);
    }
   }

   if(legacyPasswordEdit&&name==change.Name)action="replace-password";
   if(action=="create"&&name!=null)
    return Results.Conflict(new{error="An account with this username already exists."});
   if(action=="create"){
    Insert(c,tx,change.Name,change.Role!,credentials);
   }else{
    if(name==null){
     if(action=="remove")return Results.Ok(new{ok=true});
     throw new Invalid("Account no longer exists. Choose Create to add an account.");
    }
    var newRole=action=="remove"?null:change.Role??role;
    if(newRole!="Admin"&&string.Equals(actor.Name,name,StringComparison.OrdinalIgnoreCase))
     throw new Invalid("Keep your own administrator account.");
    if(role=="Admin"&&newRole!="Admin"){
     using var remaining=c.Cmd("select exists(select 1 from users where role='Admin' and name<>$n collate nocase)",("$n",name));
     remaining.Transaction=tx;
     if((long)remaining.ExecuteScalar()! == 0)return Results.Conflict(new{error="Keep at least one administrator account."});
    }
    if(action=="replace-password")ReplacePassword(c,tx,name,newRole!,credentials);
    else{
     using var q=action=="remove"
      ?c.Cmd("delete from users where name=$n collate nocase",("$n",name))
      :c.Cmd("update users set role=$r where name=$n collate nocase",("$n",name),("$r",newRole));
     q.Transaction=tx;
     q.ExecuteNonQuery();
    }
   }
   tx.Commit();
   Revoke(change.Name);
   return Results.Ok(new{ok=true});
  }
 }

 public IResult Login(HttpContext ctx,User u,bool initial,string? setupCode=null){
  if(initial){
   lock(db.Gate){
    if(!Empty())return Results.StatusCode(403);
    if(!AuthorizedForSetup(ctx,setupCode))return Results.Json(new{error="Invalid or expired setup code. Reload and read the current code on the server."},statusCode:403);
   }
   ValidateName(u.Name);
  }
  var credentials=initial?Credentials(u.Password):default;
  lock(db.Gate){
   var key=ctx.Connection.RemoteIpAddress!.ToString();
   var entry=tries.GetValueOrDefault(key);
   if(entry.Until<=Db.Time)entry=(0,Db.Time+60);
   if(entry.Count>=8)throw new Invalid("Too many attempts. Wait one minute.");
   if(initial&&(!AuthorizedForSetup(ctx,setupCode)||!CreateFirstAdministrator(u.Name,credentials)))return Results.StatusCode(403);
   tries[key]=(entry.Count+1,entry.Until);
   if(u.Password==null||u.Password.Length>256||u.Name==null)throw new Invalid("Check your login.");
   using var c=db.Open();using var q=c.Cmd("select salt,hash,role,name from users where name=$n",("$n",u.Name));using var r=q.ExecuteReader();
   bool found=r.Read();
   var derived=Hash(u.Password,found?(byte[])r[0]:new byte[16]);
   if(!found||!CryptographicOperations.FixedTimeEquals(derived,(byte[])r[1]))throw new Invalid("Check the username and password.");
   tries.Remove(key);Logout(ctx);
   foreach(var p in tickets.Where(p=>p.Value.Until<=DateTime.UtcNow))tickets.TryRemove(p.Key,out _);
   var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
   var session=new Session(r.GetString(3),r.GetString(2),DateTime.UtcNow.AddHours(12));
   tickets[token]=session;
   ctx.Response.Cookies.Append(Cookie(ctx),token,new(){HttpOnly=true,Secure=ctx.Request.IsHttps,SameSite=SameSiteMode.Strict,Path="/",Expires=session.Until});
   return Results.Ok(new{ok=true});
  }
 }
}
