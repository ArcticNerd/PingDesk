using System.Text.Json;
using Microsoft.Data.Sqlite;

static partial class AccountChecks {
 public static async Task ManualBackup(){
  var root=Directory.CreateTempSubdirectory("PingDesk-manual-");
  try{await CheckManualBackup(root.FullName);}
  finally{SqliteConnection.ClearAllPools();root.Delete(true);}
 }
 static async Task CheckManualBackup(string folder){
  var db=new Db(folder);
  var accounts=new Accounts(db);
  string password=Password();
  var ctx=Authenticate(accounts,"owner",password,true);
  var actor=accounts.Current(ctx)!;
  using var jobs=new ManualBackups(db,accounts);
  var empty=JsonSerializer.SerializeToElement(new{});
  IResult Start()=>jobs.Start(ctx,actor,empty);
  JsonElement Body(IResult result)=>JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
  string Submit(){
   var result=Start();
   Require(Status(result)==202,"accepted");
   var json=Body(result);
   string id=json.GetProperty("id").GetString()!;
   Require(Guid.TryParseExact(id,"N",out _)&&json.GetProperty("status").GetString()=="running","opaque job");
   return id;
  }
  async Task<JsonElement> Finish(string id,string expected){
   using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
   while(true){
    var result=jobs.Status(id);
    Require(Status(result)==200,"poll");
    var json=Body(result);
    Require(json.GetProperty("id").GetString()==id,"job identity");
    string? status=json.GetProperty("status").GetString();
    if(status=="running"){await Task.Delay(10,deadline.Token);continue;}
    Require(status==expected,"terminal status "+expected);
    return json;
   }
  }

  Require(Status(Start())==409,"automatic backups default on");
  Require(Status(jobs.Status("missing"))==404,"unknown job");
  db.Save(db.State with{AutomaticBackups=false,Devices=[new(1,"192.0.2.1","Test",[])]},actor);
  db.Append([new(1,Db.Time,42,"",5)]);
  foreach(var payload in new object[]{new{path="override.db"},new{fileName="Daily.db"},new int[0],false})
   Require(Status(jobs.Start(ctx,actor,JsonSerializer.SerializeToElement(payload)))==400,"empty object only");
  accounts.Logout(ctx);
  Require(Status(Start())==403,"revoked during body read");
  ctx=Authenticate(accounts,"owner",password);
  actor=accounts.Current(ctx)!;
  Require(db.TryReserveBackup(),"reserve rotation");
  try{Require(Status(Start())==409,"busy rotation");}finally{db.ReleaseBackup();}

  // Hold the worker back until the competing requests have been checked.
  string id=Submit();
  Require(Status(Start())==409,"no second manual job");
  string dir=Path.Combine(folder,"Backups");
  db.Save(db.State with{AutomaticBackups=true},actor);
  var now=new DateTimeOffset(new DateTime(2025,1,8,12,0,0,DateTimeKind.Local));
  db.AutomaticBackup(now);
  Require(!Directory.Exists(dir),"rotation cannot race accepted job");
  db.Save(db.State with{AutomaticBackups=false},actor);
  await jobs.StartAsync(default);
  try{
   var completed=await Finish(id,"completed");
   string name=completed.GetProperty("fileName").GetString()!;
   Require(name==Path.GetFileName(name)&&name.StartsWith("Manual-")&&!completed.TryGetProperty("error",out _),"filename only");
   string file=Path.Combine(dir,name);
   Require(Db.InspectBackup(file).Kind=="manual"&&db.LastAutomaticCopy==null,"verified independent copy");
   using(var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString())){
    copy.Open();
    using var q=copy.Cmd("select count(*) from samples where id=1 and r=42");
    Require((long)q.ExecuteScalar()! ==1,"committed sample included");
   }
   db.Save(db.State with{AutomaticBackups=true},actor);
   db.AutomaticBackup(now);
   Require(File.Exists(Path.Combine(dir,"Daily.db"))&&File.Exists(Path.Combine(dir,"Weekly.db")),"rotation resumes");
   var prior=Directory.GetFiles(dir).ToDictionary(p=>p,File.ReadAllBytes);
   db.Save(db.State with{AutomaticBackups=false},actor);
   using(var source=db.Open()){
    using var q=source.Cmd("update policies set limits_json='{}'");
    Require(q.ExecuteNonQuery()>0,"damaged policy fixture");
   }
   var failed=await Finish(Submit(),"failed");
   string error=failed.GetProperty("error").GetString()!;
   Require(!string.IsNullOrEmpty(error)&&!error.Contains(folder)&&!failed.TryGetProperty("fileName",out _),"safe error");
   Require(Directory.GetFiles(dir).Length==prior.Count&&prior.All(x=>File.ReadAllBytes(x.Key).SequenceEqual(x.Value)),
    "verification failure publishes nothing, removes staging and protects all copies");
   Require(db.TryReserveBackup(),"release after failure");
   db.ReleaseBackup();
  }finally{await jobs.StopAsync(default);}
  Require(Status(Start())==503,"no admission after stop");
  Reject<OperationCanceledException>(()=>db.WebBackup(new CancellationToken(true)),"cancel before copy");
  const long reserve=1L<<30;
  Db.CheckBackupSpace(reserve+8192,2,4096);
  Reject<Db.BackupSpaceException>(()=>Db.CheckBackupSpace(reserve+8191,2,4096),"space for snapshot plus reserve");
  Console.WriteLine("PASS: manual backup admission, single flight, verified snapshot, safe failure, rotation, shutdown and space");
 }
}
