using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Net;
class Accounts(Db db){
 readonly ConcurrentDictionary<string,Session> tickets=new();
 readonly Dictionary<string,(int Count,long Until)> tries=new();
 static string Cookie(HttpContext ctx)=>ctx.Request.IsHttps?"__Host-pingdesk":"pingdesk-http";
 public bool Empty(){
  using var c=db.Open();using var q=c.Cmd("select count(*) from users");
  return (long)q.ExecuteScalar()! == 0;
 }
 public static bool Local(HttpContext ctx)=>ctx.Connection.RemoteIpAddress is {} ip && IPAddress.IsLoopback(ip);
 public Session? Current(HttpContext ctx){
  if(ctx.Request.Cookies.TryGetValue(Cookie(ctx),out var key)&&tickets.TryGetValue(key,out var sess)&&sess.Until>DateTime.UtcNow)return sess;
  return null;
 }
 public void Logout(HttpContext ctx){
  if(ctx.Request.Cookies.TryGetValue(Cookie(ctx),out var key))tickets.TryRemove(key,out _);
  ctx.Response.Cookies.Delete(Cookie(ctx),new(){Secure=ctx.Request.IsHttps,Path="/"});
 }
 public object List(){
  using var c=db.Open();using var q=c.Cmd("select name,role from users order by name");using var r=q.ExecuteReader();
  List<User> users=[];while(r.Read())users.Add(new(r.GetString(0),r.GetString(1)));return users;
 }
 static byte[] Hash(string password,byte[] salt)=>Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
 public void Set(User u,string? actor){
  if(u.Name==null||!Regex.IsMatch(u.Name,@"\A[A-Za-z0-9._-]{1,48}\z")||u.Role is not ("Admin" or "Operator" or "Viewer" or "Remove"))throw new Invalid("Use a valid role and a short username with letters, numbers, dots, underscores or dashes.");
  if(actor!=null&&string.Equals(actor,u.Name,StringComparison.OrdinalIgnoreCase)&&u.Role!="Admin")throw new Invalid("Keep your own administrator account.");
  lock(db.Gate){
   using var c=db.Open();
   if(u.Role=="Remove"){
    using var q=c.Cmd("delete from users where name=$n",("$n",u.Name));q.ExecuteNonQuery();
   }else if(string.IsNullOrEmpty(u.Password)){
    using var q=c.Cmd("update users set role=$r where name=$n",("$n",u.Name),("$r",u.Role));
    if(q.ExecuteNonQuery()==0)throw new Invalid("Choose a password for a new account.");
   }else{
    if(u.Password.Length<12||u.Password.Length>256)throw new Invalid("Use a password of 12–256 characters.");
    var salt=RandomNumberGenerator.GetBytes(16);
    using var q=c.Cmd("insert or replace into users values ($n,$r,$s,$p)",("$n",u.Name),("$r",u.Role),("$s",salt),("$p",Hash(u.Password,salt)));
    q.ExecuteNonQuery();
   }
   foreach(var p in tickets.Where(p=>string.Equals(p.Value.Name,u.Name,StringComparison.OrdinalIgnoreCase)))tickets.TryRemove(p.Key,out _);
  }
 }
 public IResult Login(HttpContext ctx,User u,bool initial){
  lock(db.Gate){
   if(initial){
    if(!Local(ctx)||!Empty())return Results.StatusCode(403);
    Set(u with {Role="Admin"},null);
   }
   var key=ctx.Connection.RemoteIpAddress!.ToString();
   var entry=tries.GetValueOrDefault(key);
   if(entry.Until<=Db.Time)entry=(0,Db.Time+60);
   if(entry.Count>=8)throw new Invalid("Too many attempts. Wait one minute.");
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
