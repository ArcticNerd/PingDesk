using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;

record AccountChange(string Name,string? Role=null,string? Password=null,string? Action=null);

record FirstAdministrator(string Name,string? Password);
record SignInState(bool Setup,bool Local,bool Logged);

class Accounts(Db db,bool allowRemoteSetup=false,TimeProvider? clock=null){
 public SignInState Who(HttpContext ctx){
  lock(db.Gate)return new(Empty(),Local(ctx),Current(ctx)!=null);
 }

 readonly ConcurrentDictionary<string,Session> tickets=new();
 readonly Dictionary<string,(int Count,DateTime Until)> tries=new();
 // Each live key has one deadline. Logout, revocation and successful login
 // remove the deadline immediately, even after repeated logins from one origin.
 readonly SortedSet<(DateTime Until,string Key)> ticketExpiry=new(),tryExpiry=new();
 DateTime Now=>(clock??TimeProvider.System).GetUtcNow().UtcDateTime;
 void RemoveTicket(string key){
  if(tickets.TryRemove(key,out var session))ticketExpiry.Remove((session.Until,key));
 }
 void ForgetAttempts(string key){
  if(tries.Remove(key,out var entry))tryExpiry.Remove((entry.Until,key));
 }
 internal (int Tickets,int Origins) Prune(){
  lock(db.Gate){
   var now=Now;
   for(int i=0;i<64&&ticketExpiry.Count>0&&ticketExpiry.Min.Until<=now;i++)RemoveTicket(ticketExpiry.Min.Key);
   for(int i=0;i<64&&tryExpiry.Count>0&&tryExpiry.Min.Until<=now;i++)ForgetAttempts(tryExpiry.Min.Key);
   return (ticketExpiry.Count,tryExpiry.Count);
  }
 }
 static string Cookie(HttpContext ctx)=>ctx.Request.IsHttps?"__Host-pingdesk":"pingdesk-http";
 public bool Empty(){
  using var c=db.Open();using var q=c.Cmd("select count(*) from users");
  return (long)q.ExecuteScalar()! == 0;
 }
 public static bool Local(HttpContext ctx)=>ctx.Connection.RemoteIpAddress is {} ip && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6?ip.MapToIPv4():ip);
 public Session? Current(HttpContext ctx){
  if(ctx.Request.Cookies.TryGetValue(Cookie(ctx),out var key)&&tickets.TryGetValue(key,out var sess)&&sess.Until>Now)return sess;
  return null;
 }
 public void Logout(HttpContext ctx){
  lock(db.Gate){
   if(ctx.Request.Cookies.TryGetValue(Cookie(ctx),out var key))RemoveTicket(key);
  }
  ctx.Response.Cookies.Delete(Cookie(ctx),new(){Secure=ctx.Request.IsHttps,Path="/"});
 }
 public IResult AddNote(HttpContext context,Session actor,ActivityNote entry){
  // Admission happened before the body was read. A role change or logout
  // can win the write gate while the request waits.
  lock(db.Gate){
   if(actor.Role is not ("Operator" or "Admin")||!ReferenceEquals(Current(context),actor))
    return Results.StatusCode(403);
   db.AddNote(entry,actor);
   return Results.Ok(new{ok=true});
  }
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
   RemoveTicket(pair.Key);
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

 record Credential(string Name,string Role,byte[] Salt,byte[] Digest);
 Credential? Lookup(string name){
  using var c=db.Open();
  using var q=c.Cmd("select name,role,salt,hash from users where name=$n",("$n",name));
  using var r=q.ExecuteReader();
  return r.Read()?new(r.GetString(0),r.GetString(1),(byte[])r[2],(byte[])r[3]):null;
 }
 public IResult Login(HttpContext ctx,User u,bool initial,Action? afterVerification=null){
  if(ctx.Connection.RemoteIpAddress is not {} address||initial&&!allowRemoteSetup&&!Local(ctx))return Results.StatusCode(403);
  var key=address.ToString();
  Credential? saved;
  lock(db.Gate){
   Prune();
   if(initial){
    if(!Empty())return Results.StatusCode(403);
    ValidateName(u.Name);
    ValidatePassword(u.Password);
   }
   var entry=tries.GetValueOrDefault(key);
   if(entry.Until<=Now){
    ForgetAttempts(key);
    entry=(0,Now.AddMinutes(1));
    tryExpiry.Add((entry.Until,key));
   }
   if(entry.Count>=8)throw new Invalid("Too many attempts. Wait one minute.");
   tries[key]=(entry.Count+1,entry.Until);
   if(u.Password==null||u.Password.Length>256||u.Name==null)throw new Invalid("Check your login.");
   saved=initial?null:Lookup(u.Name);
  }
  // No writer gate, SQLite connection or read snapshot during PBKDF2.
  var salt=saved?.Salt??RandomNumberGenerator.GetBytes(16);
  var derived=Hash(u.Password,salt);
  if(!initial&&(!CryptographicOperations.FixedTimeEquals(derived,saved?.Digest??new byte[32])||saved==null))
   throw new Invalid("Check the username and password.");
  afterVerification?.Invoke();
  lock(db.Gate){
   if(initial){
    if(!CreateFirstAdministrator(u.Name,(salt,derived)))return Results.StatusCode(403);
   }else{
    var current=Lookup(u.Name);
    if(current==null||current.Name!=saved!.Name||current.Role!=saved.Role||
       !CryptographicOperations.FixedTimeEquals(current.Salt,salt)||
       !CryptographicOperations.FixedTimeEquals(current.Digest,derived))
     throw new Invalid("Check the username and password.");
   }
   ForgetAttempts(key);
   Logout(ctx);
   var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
   var session=new Session(saved?.Name??u.Name,saved?.Role??"Admin",Now.AddHours(12));
   tickets[token]=session;
   ticketExpiry.Add((session.Until,token));
   ctx.Response.Cookies.Append(Cookie(ctx),token,new(){HttpOnly=true,Secure=ctx.Request.IsHttps,SameSite=SameSiteMode.Strict,Path="/",Expires=session.Until});
   return Results.Ok(new{ok=true});
  }
 }
}

sealed class AccountCleanup(Accounts accounts):BackgroundService{
 protected override async Task ExecuteAsync(CancellationToken stop){
  using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
  while(await timer.WaitForNextTickAsync(stop))accounts.Prune();
 }
}

// One service-wide copy slot, reserved before acknowledging the request. The worker
// receives only an opaque ID, never the request context, credentials or a path.
sealed class ManualBackups(Db db,Accounts accounts):BackgroundService{
 readonly Channel<string> requests=Channel.CreateBounded<string>(1);
 readonly List<(string Id,IResult Result)> recent=[];
 public IResult Start(HttpContext context,Session actor,JsonElement body){
  if(body.ValueKind!=JsonValueKind.Object||body.EnumerateObject().Any())
   return Results.BadRequest(new{error="Send an empty JSON object."});
  lock(db.Gate){
   if(actor.Role!="Admin"||!ReferenceEquals(accounts.Current(context),actor))return Results.StatusCode(403);
   if(db.State.AutomaticBackupsEnabled)return Results.Conflict(new{error="Disable automatic backups and save settings first."});
   var id=Guid.NewGuid().ToString("N");
   if(!db.TryReserveBackup())return Results.Conflict(new{error="A backup is already in progress."});
   if(!requests.Writer.TryWrite(id)){
    db.ReleaseBackup();
    return Results.Json(new{error="The backup service is stopping."},statusCode:503);
   }
   var job=new{id,status="running"};
   if(recent.Count>=16)recent.RemoveAt(0);
   recent.Add((id,Results.Ok(job)));
   return Results.Accepted(value:job);
  }
 }
 public IResult Status(string id){
  lock(db.Gate)return recent.Find(job=>job.Id==id).Result??Results.NotFound(new{error="Backup job not found."});
 }
 protected override async Task ExecuteAsync(CancellationToken stoppingToken){
  // StopAsync completes the writer. Drain any acknowledged request, even if
  // already cancelled, so that its reservation is released.
  await foreach(var id in requests.Reader.ReadAllAsync()){
   IResult result;
   try{
    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
    timeout.CancelAfter(TimeSpan.FromMinutes(15));
    var fileName=Path.GetFileName(db.WebBackup(timeout.Token));
    result=Results.Ok(new{id,status="completed",fileName});
   }catch(Exception ex){
    Console.Error.WriteLine($"Manual backup {id} failed: {ex.GetType().Name}");
    string error=ex switch{
     Db.BackupSpaceException=>"Insufficient disk space for a manual backup.",
     OperationCanceledException=>"Manual backup timed out or was cancelled.",
     _=>"Manual backup failed. Check the service log and backup storage."
    };
    result=Results.Ok(new{id,status="failed",error});
   }
   lock(db.Gate){
    recent[^1]=(id,result);
    db.ReleaseBackup();
   }
  }
 }
 public override Task StopAsync(CancellationToken cancellationToken){
  requests.Writer.TryComplete();
  return base.StopAsync(cancellationToken);
 }
}

static class RouteAccess{
 // During upgrade acceptance the host exposes only the loopback readiness check.
 public static bool UpgradeProbe(HttpContext context)=>
  HttpMethods.IsGet(context.Request.Method)&&context.Request.Path=="/api/upgrade-ready"&&Accounts.Local(context);
 enum Level{Public,Viewer,Operator,Admin}
 static readonly Dictionary<(string Method,string Path),Level> rules=new(){
  [("GET","/")]=Level.Public,
  [("GET","/api/who")]=Level.Public,
  [("POST","/api/setup")]=Level.Public,
  [("POST","/api/login")]=Level.Public,
  [("POST","/api/logout")]=Level.Public,
  [("GET","/favicon.ico")]=Level.Viewer,
  [("GET","/api/state")]=Level.Viewer,
  [("GET","/api/series")]=Level.Viewer,
  [("GET","/api/history")]=Level.Viewer,
  [("GET","/api/history-limit")]=Level.Viewer,
  [("GET","/api/events")]=Level.Viewer,
  [("GET","/api/export")]=Level.Viewer,
  [("GET","/api/activity")]=Level.Viewer,
  [("POST","/api/reports")]=Level.Viewer,
  [("GET","/api/reports/{id}")]=Level.Viewer,
  [("GET","/api/reports/{id}/file")]=Level.Viewer,
  [("POST","/api/reports/{id}/cancel")]=Level.Viewer,
  [("POST","/api/config")]=Level.Operator,
  [("POST","/api/activity")]=Level.Operator,
  [("GET","/api/users")]=Level.Admin,
  [("POST","/api/users")]=Level.Admin,
  [("POST","/api/backups/manual")]=Level.Admin,
  [("GET","/api/backups/manual/{id}")]=Level.Admin,
  [("GET","/api/health")]=Level.Admin
 };
 public static void Validate(IEndpointRouteBuilder app){
  var remaining=rules.Keys.ToHashSet();
  foreach(var endpoint in app.DataSources.SelectMany(source=>source.Endpoints)){
   if(endpoint is not RouteEndpoint route||route.RoutePattern.RawText is not string path||
      endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is not {Count:>0} methods)
    throw new InvalidOperationException($"Missing route or verb for {endpoint.DisplayName}");
   foreach(var method in methods)if(!remaining.Remove((method,path)))
    throw new InvalidOperationException($"Unclassified or duplicate route {method} {path}");
  }
  if(remaining.Count>0)throw new InvalidOperationException($"Unmapped route policies {string.Join(", ",remaining)}");
 }
 public static int Check(string method,string? path,Session? user){
  if(path==null||!rules.TryGetValue((method,path),out var level))return user==null?401:403;
  if(level==Level.Public)return 200;
  if(user==null)return 401;
  return user.Role switch{
   "Admin"=>200,
   "Operator" when level!=Level.Admin=>200,
   "Viewer" when level==Level.Viewer=>200,
   _=>403
  };
 }
}
