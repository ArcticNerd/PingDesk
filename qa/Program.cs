var db=new Db(Path.Combine(Directory.GetCurrentDirectory(),"work","qa","data-"+Guid.NewGuid()));
long t=Db.Time;
var d=new Target(1,"127.0.0.1","QA",[]);
var user=new Session("admin","Admin",DateTime.UtcNow.AddDays(1));
var config=db.Save(new Config(1,2,5,90,100,[d],[]),user);
db.Append([new(1,t-95*86400,1,"",5),new(1,t-30,5,"",5),new(1,t-25,null,"Request timed out",5),new(1,t-20,null,"Request timed out",5),new(1,t-15,null,"Host unreachable",5),new(1,t-10,23,"",5),new(1,t-5,11,"",5)]);
db.Clean(default);
using var c=db.Open();
var s=Readings.Read(c,config,d,0,t,30,true,default);
if(s.Sent!=6||s.Success!=3||s.Lost!=3||s.Min!=5||s.Max!=23||s.Avg!=13||s.Median!=11||s.Loss!=50||s.DownSecs!=15)throw new Exception("Stats or cleanup");
var ev=Readings.Events(c,t-35,t,[1]).Single();
if(ev.Lost!=3||ev.A!=t-25||ev.Z!=t-10)throw new Exception("Event");
db.Append([new(1,t,null,"Timeout",5)]);
db.OnStart();
if(Readings.Events(c,t-35,t,[1]).First().Ended==null)throw new Exception("Interrupted check");
Console.WriteLine("PASS: window history, expiry cleanup, 3 failures, recovery, percentages, min/avg/max, median, service interruption");

var alias=db.Save(config with{Devices=[d with{Name="   "}]},user);
if(alias.Devices.Single().Name!=d.Ip)throw new Exception("Blank alias");
db.Append([new(1,t+1,1.23342,"",5)]);
var sample=Readings.Read(c,alias,d,t+1,t+1,1,true,default);
if(sample.Value!=1.23342)throw new Exception("Lost decimal precision");
Console.WriteLine("PASS: whitespace alias defaults to address, 1.23342 ms stored intact");

// Exercise the production scheduler with no network access. Leave twenty
// checks pending throughout, while the other eighty complete after 100 ms.
var targets=Enumerable.Range(1,100).Select(i=>new Target(i,"host"+i,"target"+i,[])).ToArray();
var schedule=new Config(1,101,1,90,100,targets,[]);
var runs=targets.ToDictionary(x=>x.Id,x=>new List<double>());
var clock=System.Diagnostics.Stopwatch.StartNew();
using var end=new CancellationTokenSource(4900);
await DeviceScheduler.Run(()=>schedule,async (_,target,step,ct)=>{
 runs[target.Id].Add(clock.Elapsed.TotalMilliseconds);
 await Task.Delay(target.Id<=20?Timeout.Infinite:100,ct);
},end.Token);
var fast=runs.Where(x=>x.Key>20).Select(x=>x.Value).ToArray();
var intervals=fast.SelectMany(x=>x.Zip(x.Skip(1),(a,b)=>b-a)).Order().ToArray();
Console.WriteLine($"Fast targets: {fast.Length}, checks: {fast.Sum(x=>x.Count)}, interval median {intervals[intervals.Length/2]:F2} ms, max {intervals.Last():F2} ms");
if(runs.Any(x=>x.Key<=20?x.Value.Count!=1:x.Value.Count<4)||intervals.Last()>1500||Math.Abs(intervals.Average()-1000)>50)
 throw new Exception("Scheduling drift or cross-target blocking");
Console.WriteLine("PASS: 20 stalled probes did not block 80 responsive devices");
