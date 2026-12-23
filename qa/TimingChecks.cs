static class TimingChecks {
 public static void Run(Db db,Session user){
  var target=new Target(1,"192.0.2.1","Timing trace",[]);
  var cfg=db.Save(db.State with{Devices=[target]},user);
  using var c=db.Open();
  long t=Db.Time;
  Summary Read(long from,long to)=>Readings.Read(c,cfg,target,from,to,10,false,default);
  void Gap(long a,long z,int step,string reason){
   using var cmd=c.Cmd("insert into monitoring_gaps values(1,$a,$z,$step,$reason)",("$a",a),("$z",z),("$step",step),("$reason",reason));
   cmd.ExecuteNonQuery();
  }
  db.Append([new(1,t-140,1,"",5),new(1,t-110,1,"",5),new(1,t-105,null,Sample.DnsError,5),new(1,t-100,null,Sample.LocalError,5)]);
  Gap(t-159,t-156,0,"Paused");
  bool hidUncertainty=!Read(t-159,t-100).Unknown;
  db.Append([new(1,t-90,1,"",1){Millisecond=990},new(1,t-88,1,"",1){Millisecond=1},new(1,t-88,1,"",1){Millisecond=994}]);
  bool jitterInventedGap=Read(t-90,t-87).Unknown;
  if(hidUncertainty||jitterInventedGap)
   throw new Exception($"Coverage inferred incorrectly: unrelated pause hid uncertainty={hidUncertainty}, timestamp jitter invented gap={jitterInventedGap}");
  if(!Read(t-159,t-100).Bins.Any(b=>b.Unknown)||Read(t-159,t-145) is not {Unknown:false,Scheduled:0,Coverage:null})
   throw new Exception("Unexplained slots and paused bins were not separated");
  Gap(t-135,t-125,5,"Probe or writer busy");
  Gap(t-120,t-115,0,"Paused");
  if(Read(t-159,t-100) is not {Unknown:false,Sent:2,CheckErrors:2,Skip:3,Scheduled:7,Loss:0}
     ||Read(t-134,t-128) is not {Skip:1,Coverage:0})
   throw new Exception("Local pause and compressed skips failed to explain and clip the missing slots");
  db.Append([new(1,t-80,1,"",5),new(1,t-65,1,"",5)]);
  Gap(t-75,t-75,5,"Scheduler delayed");
  Gap(t-75,t-75,5,"Scheduler delayed");
  if(Read(t-80,t-65) is not {Unknown:true,Skip:2})
   throw new Exception("Two records for one deadline hid a different missing deadline");
  Gap(t-70,t-70,5,"Timestamp collision");
  if(Read(t-80,t-65) is not {Unknown:false,Collisions:1})
   throw new Exception("Explicit collision did not explain its deadline");
  db.Append([new(1,t-60,1,"",1),new(1,t-50,1,"",5)]);
  if(Read(t-60,t-50).Unknown)throw new Exception("A cadence change incorrectly inferred a common schedule");
  using(var clock=c.Cmd("insert into clock_events(at,delta) values($a,3000),($z,-4000)",("$a",(t-60)*1000),("$z",(t-50)*1000)))
   clock.ExecuteNonQuery();
  if(Read(t-60,t-50) is not {Unknown:true,Adjustments.Count:2})
   throw new Exception("Known forward and backward clock adjustments were not marked uncertain");

  const string timeout="Request timed out";
  string[] Reasons(string filter,long a,long z){
   List<string> reasons=[];
   using var q=Readings.Query(c,1,a,z,filter);using var rows=q.ExecuteReader();
   while(rows.Read())reasons.Add(rows.GetString(2));
   return reasons.ToArray();
  }
  if(!Reasons("Check errors",t-110,t-100).SequenceEqual([Sample.DnsError,Sample.LocalError])
     ||!Reasons("Failures only",t-110,t-100).SequenceEqual(Reasons("No reply or check error",t-110,t-100))
     ||Reasons("Network failures",t-110,t-100).Length!=0)
   throw new Exception("DNS or local errors appeared as network failures or vanished from the legacy filter");
  long tick=Environment.TickCount64;
  db.Append([new(1,t-2,null,timeout,3600){Millisecond=900,Tick=tick},
   new(1,t-1,1,"",5){Millisecond=100,Tick=tick+200}]);
  if(Read(t-2,t-2) is not {Sent:1,Lost:1,DownSecs:3600}||!Reasons("Network failures",t-2,t-2).SequenceEqual([timeout]))
   throw new Exception("A network failure did not contribute its configured interval in a partial window");
  var incident=Readings.Events(c,t-2,t-1,[1]).Single();
  if(incident is not {DurationMs:200,LegacyCount:false}
     ||incident.OverlapMs(t-2,t-1,t*1000)!=200
     ||incident.OverlapMs(t-1,t-1,t*1000)!=100
     ||incident.OverlapMs(t-2,t-2,t*1000)!=100)
   throw new Exception("Fractional incident overlap was not clipped to 100 ms");
  var forward=incident with{Z=t+2};
  var backward=incident with{Z=t-4};
  if(forward.OverlapMs(t-2,t,t*1000)!=null||backward.OverlapMs(t-3,t,t*1000)!=null
     ||forward.OverlapMs(t-2,t+2,t*1000)!=200||backward.OverlapMs(t-4,t,t*1000)!=200)
   throw new Exception("Clock adjustment incorrectly apportioned or erased the monotonic incident duration");
  var stopped=incident with{Z=null,Ended=t-1};
  var ongoing=incident with{Z=null,EndMs=null};
  if(stopped.OverlapMs(t-1,t-1,t*1000)!=100||ongoing.OverlapMs(t-1,t-1,(t-1)*1000+100)!=100)
   throw new Exception("Stopped or ongoing incident fraction was lost");
  using(var cmd=c.Cmd("insert into incidents(id,a,z,last,reason,lost,elapsed,uncertain) values(1,$a,$z,$a,$reason,2,1000,1)",("$a",t-10),("$z",t-9),("$reason",Sample.DnsError)))
   cmd.ExecuteNonQuery();
  var legacy=Readings.Events(c,t-10,t-9,[1]).Single();
  if(legacy is not {LegacyCount:true,Lost:2,Uncertain:true}||legacy.OverlapMs(t-9,t-9,t*1000)!=null
     ||legacy.OverlapMs(t-10,t-9,t*1000)!=1000)
   throw new Exception("Legacy failed-check count or duration provenance was lost");
  Console.WriteLine("PASS: pause and skip locality, jitter, collision and clock uncertainty, outcome filters, interval estimate and fractional incident overlap");
 }
}
