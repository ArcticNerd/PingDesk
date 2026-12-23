using static InstallerFirewall;

static class WindowsChecks{
 sealed class FakeRules:IFirewallRules{
  public readonly List<FirewallRule> Entries=[];
  public string? Fail;
  public IEnumerable<FirewallRule> Read()=>Fail=="read"?throw new IOException():Entries;
  public void Add(string name,string? description){
   if(Fail!="ignore add")Entries.Add(new(name,description,Fail!="scope"));
   if(Fail=="after add")throw new IOException();
  }
  public void Remove(string name){
   if(Fail=="remove")throw new IOException();
   if(Fail!="ignore remove")Entries.RemoveAll(x=>x.Name==name);
   if(Fail=="after remove")throw new IOException();
  }
 }
 static void Reject(Action action){
  try{action();}catch(Exception e)when(e is Invalid or IOException){return;}
  throw new Exception("Firewall command failure or ownership conflict hidden");
 }
 static void Firewall(string folder){
  string marker=Path.Combine(folder,"PingDesk.Firewall");
  var rules=new FakeRules();
  var fw=new InstallerFirewall(marker,rules);
  var other=new FirewallRule(Web,null,true);
  rules.Entries.Add(other);
  void Check(string? name){
   var stamp=name switch{null=>null,Managed=>Owner,_=>"8843"};
   if(fw.Capture()!=name||(File.Exists(marker)?File.ReadAllText(marker):null)!=stamp)
    throw new Exception("Incorrect firewall state");
  }

  foreach(string fail in new[]{"read","ignore add","after add","scope"}){
   rules.Fail=fail;
   Reject(()=>fw.Reconcile(Managed));
   rules.Fail=null;
   fw.Reconcile(null);Check(null);
   if(!rules.Entries.SequenceEqual([other]))throw new Exception("Unowned rule changed");
  }
  File.WriteAllText(marker,Owner);
  if(fw.Capture()!=null)throw new Exception("Trusted stale marker");
  fw.Reconcile(Managed);Check(Managed);
  rules.Entries[1]=rules.Entries[1] with{Scoped=false};
  if(fw.Capture()!=null)throw new Exception("Accepted disabled or mis-scoped rule");
  fw.Reconcile(Managed);Check(Managed);
  File.Delete(marker);
  fw.Reconcile(Managed);Check(Managed);
  if(rules.Entries.Count!=2)throw new Exception("Created duplicate allowance");
  foreach(string fail in new[]{"remove","ignore remove","after remove"}){
   rules.Fail=fail;
   Reject(()=>fw.Reconcile(null));
   if(!File.Exists(marker))throw new Exception("Lost marker after failed removal");
   rules.Fail=null;
   fw.Reconcile(Managed);Check(Managed);
  }
  fw.Reconcile(null);Check(null);
  if(!rules.Entries.SequenceEqual([other]))throw new Exception("Removed unowned rule");
  rules.Entries.Add(new(Managed,"Administrator",true));
  Reject(()=>fw.Reconcile(null));
  if(rules.Entries.Count!=2)throw new Exception("Removed name collision");

  foreach(string name in new[]{Web,Https}){
   rules.Entries.Clear();
   rules.Entries.Add(new(name,null,true));
   File.WriteAllText(marker,"8843");Check(name);
   rules.Entries.Add(new(name,null,true));
   Reject(()=>fw.Reconcile(null));
   if(rules.Entries.Count!=2)throw new Exception("Removed duplicate legacy rule");
   rules.Entries.RemoveAt(1);
   rules.Entries[0]=new(name,null,false);
   Reject(()=>fw.Reconcile(Managed));
   rules.Entries[0]=new(name,null,true);
   var previous=fw.Capture();
   fw.Reconcile(Managed);Check(Managed);
   rules.Fail="after add";
   Reject(()=>fw.Reconcile(previous));
   rules.Fail=null;
   fw.Reconcile(previous);Check(name);
   fw.Reconcile(null);Check(null);
   if(rules.Entries.Count!=0)throw new Exception("Legacy rule left behind");
  }
  Console.WriteLine("PASS: simulated Windows firewall ownership, scope, interruption, rollback and removal");
 }
 sealed class ProbeFailure:Exception;
 sealed class BrokenMonitor(Db db,CancellationToken stopping,Action<int> exit)
  :WindowsMonitoring(db,Microsoft.Extensions.Logging.Abstractions.NullLogger<Monitoring>.Instance,stopping,exit){
  protected override Task Probe(System.Net.NetworkInformation.Ping ping,Target d,ProbeSchedule schedule,long due,long lag,CancellationToken stop)
   =>throw new ProbeFailure();
 }
 public static async Task Run(){
  var db=new Db(Path.Combine(Directory.GetCurrentDirectory(),"work","qa","windows-"+Guid.NewGuid()));
  Firewall(db.Folder);
  int exits=0;
  void Exit(int code){
   if(code!=1)throw new Exception("Unexpected service exit code");
   exits++;
  }
  using(var clean=new BrokenMonitor(db,default,Exit)){
   await clean.StartAsync(default);
   await clean.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
   if(exits!=0)throw new Exception("Clean service stop requested restart");
  }
  db.Save(db.State with{Devices=[new Target(1,"192.0.2.1","Synthetic",[])]},new Session("Fixture","Admin",DateTime.MaxValue));
  foreach(bool stopping in new[]{false,true}){
   exits=0;
   using var monitor=new BrokenMonitor(db,new CancellationToken(stopping),Exit);
   await monitor.StartAsync(default);
   try{await monitor.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));throw new Exception("Lost probe failure");}
   catch(ProbeFailure){}
   if(exits!=(stopping?0:1))throw new Exception("Wrong service recovery request");
  }
  Console.WriteLine("PASS: unexpected monitoring fault requests Windows recovery, deliberate shutdown does not");
 }
}
