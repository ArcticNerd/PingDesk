using System.Text.Json;

static class UptimeChecks {
 public static void Run(){
  var folder=Directory.CreateTempSubdirectory("PingDesk-uptime-");
  try{Check(folder.FullName);}
  finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();folder.Delete(recursive:true);}
 }
 static void Check(string folder){
  var user=new Session("qa","Admin",DateTime.MaxValue);
  var db=new Db(folder);
  Target[] devices=[
   new(1,"192.0.2.1","Default",[]),
   new(2,"192.0.2.2","Inherited",[2]),
   new(3,"192.0.2.3","Immediate",[2],Limits:new(Misses:1))];
  db.Save(db.State with{Devices=devices,Groups=[new(1,"Parent",0,new(Misses:4)),new(2,"Child",1)],Limit=50},user);
  db.OnStart();
  long t=Db.Time-120;
  List<string> errors=[];
  string Offset(long? timestamp)=>timestamp switch{null=>"any",0=>"unset",_=>$"t+{timestamp-t}"};
  void Expect(int id,string label,long? since,string kind){
   var row=JsonSerializer.SerializeToElement(Readings.Snapshot(db,user,default),Db.Json)
    .GetProperty("stats").GetProperty(id.ToString());
   var actual=row.GetProperty("kind").GetString();
   long anchor=row.GetProperty("since").GetInt64();
   if((since!=null&&since!=anchor)||kind!=actual||
      kind=="hold"&&since==null&&row.GetProperty("last").GetInt64()!=0)
    errors.Add($"{label}: {actual} since {Offset(anchor)}, expected {kind} since {Offset(since)}");
  }
  Sample Reply(int n,int id=1,double rtt=2)=>new(id,t+n,rtt,"",5);
  Sample Loss(int n,int id=1)=>new(id,t+n,null,"Request timed out",5);
  void Restart(){db=new Db(folder);db.OnStart();Expect(1,"restart pending",null,"hold");}
  void Pause(bool paused)=>db.Save(db.State with{Devices=[devices[0] with{Paused=paused},devices[1],devices[2]]},user);

  db.Append([Reply(0),Loss(1)]);
  Expect(1,"first loss",t,"on");
  db.Append([Loss(2),Reply(3)]);
  Expect(1,"two losses then reply",t,"on");
  db.Append([Reply(4,rtt:900),Reply(5,rtt:900),Reply(6,rtt:900)]);
  Expect(1,"critical latency",t,"critical");
  db.Append([Loss(7),Loss(8),new(1,t+9,null,Sample.DnsError,5)]);
  Expect(1,"check error",t,"error");
  db.Append([Loss(10),new(1,t+11,null,"Scheduler delayed",5,Skipped:2)]);
  Expect(1,"check error broke confirmation streak",t,"on");
  db.Append([Reply(21)]);
  Expect(1,"recovery without confirmed outage",t,"on");
  using(var c=db.Open()){
   var raw=Readings.Read(c,db.State,devices[0],t,t+21,1,false,default);
   var incidents=Readings.Events(c,t,t+21,[1]);
   if(raw is not {Sent:11,Lost:5,CheckErrors:1,Skip:2,DownSecs:25}||
      incidents.Count!=2||!incidents.Any(e=>e.A==t+1&&e.Z==t+3&&e.Lost==2)||
      !incidents.Any(e=>e.A==t+7&&e.Z==t+21&&e.Lost==3))
    errors.Add("raw losses, check errors, skips or incidents changed");
  }
  db.Append([Loss(22),Loss(23)]);
  Restart();
  db.Append([Loss(24)]);
  Expect(1,"restart broke confirmation streak",t,"on");
  db.Append([Reply(25)]);
  Expect(1,"online restart",t,"on");
  db.Append([Loss(26),Loss(27)]);
  long late=db.BeginProbe(1)!.Value.Sequence;
  Pause(true);Pause(false);
  db.Append([Loss(28) with{Sequence=late}]);
  Expect(1,"obsolete loss after resume",null,"hold");
  db.Append([Loss(29),Reply(30)]);
  Expect(1,"resume broke confirmation streak",t,"on");
  db.Append([Loss(31),Loss(32),Loss(33),Loss(34)]);
  Expect(1,"confirmed outage",t+31,"off");
  Restart();
  db.Append([Loss(35)]);
  Expect(1,"offline restart",t+31,"off");
  long obsolete=db.BeginProbe(1)!.Value.Sequence;
  Pause(true);Pause(false);
  db.Append([Reply(35) with{Sequence=obsolete},Loss(35)]);
  Expect(1,"pre-pause reply cannot close an outage",t+31,"off");
  db.Append([Reply(36,rtt:900),Reply(37)]);
  Expect(1,"first reply after offline",t+36,"on");

  db.Append([Loss(40,2)]);
  Expect(2,"no invented uptime before a reply",0,"hold");
  db.Append([Reply(41,2),Loss(42,2),Loss(43,2),Loss(44,2)]);
  Expect(2,"inherited four misses",t+41,"critical");
  db.Append([Loss(45,2)]);
  Expect(2,"inherited confirmation",t+42,"off");
  db.Append([Reply(46,3),Loss(47,3)]);
  Expect(3,"device overrides group",t+47,"off");
  db.Append([Reply(39,3),Reply(38,3)]);
  Expect(3,"recovery in acquisition order across UTC rollback",t+39,"on");
  db.Append([Loss(48),Loss(49)]);
  db.Save(db.State with{Limits=new(Misses:2)},user);
  Expect(1,"settings edit alone cannot confirm an outage",t+36,"on");
  db.Append([Reply(50),Loss(51),Loss(52)]);
  Expect(1,"server policy",t+51,"off");
  db.Save(db.State with{Limits=new(Misses:5)},user);
  Expect(1,"settings edit alone cannot recover",t+51,"off");
  db.Append([Reply(53)]);
  Expect(1,"reply after settings edit",t+53,"on");

  // Fail the final ledger write after the outage and recovery would have been stored.
  using(var c=db.Open()){
   using(var q=c.Cmd("create trigger fail_batch before update on ledger begin select raise(abort,'test rollback');end"))
    q.ExecuteNonQuery();
   try{
    db.Append([Loss(54,3),Reply(55,3)]);
    throw new Exception("Rollback fixture did not fail the batch");
   }catch(Microsoft.Data.Sqlite.SqliteException e)when(e.SqliteErrorCode==19&&e.Message.Contains("test rollback")){}
   using(var q=c.Cmd("drop trigger fail_batch"))q.ExecuteNonQuery();
   if(Readings.Read(c,db.State,devices[2],t+54,t+55,1,false,default).Sent!=0)
    errors.Add("failed batch left samples behind");
  }
  Expect(3,"rollback",t+39,"on");
  db.Append([Reply(56,3)]);
  Expect(3,"reply after rollback",t+39,"on");

  // Older schema-122 files have raw status and incidents, but no confirmed uptime anchor.
  using(var c=db.Open())
  using(var q=c.Cmd("drop table if exists device_uptime"))q.ExecuteNonQuery();
  Restart();
  db.Append([Loss(57)]);
  Expect(1,"legacy status is not an uptime anchor",0,"hold");
  db.Append([Reply(58)]);
  Expect(1,"first reply after upgrade",t+58,"on");
  if(errors.Count>0)throw new Exception(string.Join("; ",errors));
  using(var c=db.Open()){
   using(var q=c.Cmd("update device_uptime set id=99 where id=1"))
    if(q.ExecuteNonQuery()!=1)throw new Exception("Missing durable anchor");
   try{Db.ValidateStore(c);throw new Exception("Accepted uptime for a never-issued ID");}catch(Invalid){}
  }
  Console.WriteLine("PASS: uptime, threshold confirmation, acquisition order, restart, pause and independent packet loss");
 }
}
