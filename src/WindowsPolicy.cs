// Let the monitoring loops finish their normal shutdown and writer drain first.
// StopHost would otherwise report SERVICE_STOPPED before Program sets ExitCode.
class WindowsMonitoring(Db db,ILogger<Monitoring> log,CancellationToken stopping,Action<int> exit):Monitoring(db,log){
 readonly ILogger<Monitoring> fatalLog=log;
 protected override async Task ExecuteAsync(CancellationToken stop){
  try{await base.ExecuteAsync(stop);}
  catch(Exception e)when(!stop.IsCancellationRequested&&!stopping.IsCancellationRequested){
   try{fatalLog.LogCritical(e,"Monitoring failed. Exiting for Windows service recovery.");}
   finally{exit(1);}
   throw;
  }
 }
}

record FirewallRule(string Name,string? Description,bool Scoped);
interface IFirewallRules{
 IEnumerable<FirewallRule> Read();
 void Add(string name,string? description);
 void Remove(string name);
}

sealed class InstallerFirewall(string marker,IFirewallRules rules){
 public const string Managed="PingDesk Web (8843) [PingDesk Installer]",Owner="PingDesk.Web.v1";
 public const string Web="PingDesk Web (8843)",Https="PingDesk HTTPS (8843)";
 public static bool Known(string name)=>new[]{Managed,Web,Https}.Contains(name,StringComparer.OrdinalIgnoreCase);
 string? Marker(){
  try{return File.ReadAllText(marker) switch{
   "8843"=>"8843",Owner=>Owner,_=>throw new Invalid("Unknown PingDesk firewall marker. Check firewall ownership.")
  };}catch(FileNotFoundException){return null;}
 }
 void Publish(string value){
  var temp=marker+".tmp";
  using(var file=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){
   file.Write(System.Text.Encoding.ASCII.GetBytes(value));file.Flush(true);
  }
  File.Move(temp,marker,true);
 }
 FirewallRule? Inspect(bool restoringLegacy=false){
  // COM removal is by display name. Never guess between duplicates or
  // adopt an unmarked legacy rule, even when its filters happen to match.
  var stamp=Marker();
  FirewallRule? owned=null;
  foreach(var rule in rules.Read()){
   if(!Known(rule.Name))continue;
   if(rule.Name.Equals(Managed,StringComparison.OrdinalIgnoreCase)){
    if(rule.Name!=Managed||rule.Description!=Owner)throw new Invalid("Windows firewall rule name conflict: "+rule.Name);
   }else{
    if(stamp!="8843"&&!restoringLegacy)continue;
    if(stamp!="8843"||rule.Name is not (Web or Https)||!rule.Scoped||!string.IsNullOrEmpty(rule.Description))
     throw new Invalid("Check legacy PingDesk firewall rule ownership and scope: "+rule.Name);
   }
   if(owned!=null)throw new Invalid("Multiple PingDesk firewall rules. Resolve the conflict before continuing.");
   owned=rule;
  }
  return owned;
 }
 // Never reinstate an allowance based only on a stale marker or a disabled
 // or misconfigured rule. An owned rule with drift can still be removed.
 public string? Capture()=>Inspect() is {Scoped:true} valid?valid.Name:null;
 public void Reconcile(string? desired){
  if(desired is not (null or Managed or Web or Https))throw new Invalid("Unknown firewall recovery rule.");
  bool legacy=desired is Web or Https;
  var current=Inspect(legacy);
  if(current!=null&&(current.Name!=desired||!current.Scoped)){
   rules.Remove(current.Name);
   if(Inspect(legacy)!=null)throw new Invalid("Windows firewall rule removal failed verification.");
   current=null;
  }
  if(desired==null){File.Delete(marker);return;}
  if(current==null){
   // Only rollback recreates an old-style rule. Publish its ownership
   // before Add so a retry can identify an interrupted legacy restoration.
   if(legacy)Publish("8843");
   rules.Add(desired,legacy?null:Owner);
   if(Capture()!=desired)throw new Invalid("Windows firewall rule failed scope verification.");
  }
  if(!legacy&&Marker()!=Owner)Publish(Owner);
 }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
sealed class WindowsRules:IFirewallRules{
 static dynamic Create(string id)=>Activator.CreateInstance(Type.GetTypeFromProgID(id,true)!)!;
 static dynamic Rules()=>Create("HNetCfg.FwPolicy2").Rules;
 public IEnumerable<FirewallRule> Read(){
  foreach(dynamic rule in (System.Collections.IEnumerable)Rules()){
   string name=rule.Name;
   if(!InstallerFirewall.Known(name))continue;
   // NET_FW_RULE_DIR_IN, NET_FW_ACTION_ALLOW, TCP, Domain | Private.
   bool scoped=rule.Enabled&&rule.Direction==1&&rule.Action==1&&rule.Protocol==6&&rule.Profiles==3&&
    rule.LocalPorts=="8843"&&string.Equals(rule.RemoteAddresses,"LocalSubnet",StringComparison.OrdinalIgnoreCase)&&
    rule.LocalAddresses=="*"&&((string?)rule.RemotePorts is null or "" or "*")&&
    string.IsNullOrEmpty(rule.ApplicationName)&&string.IsNullOrEmpty(rule.ServiceName)&&
    string.IsNullOrEmpty(rule.Grouping)&&!rule.EdgeTraversal&&rule.Interfaces==null&&
    string.Equals(rule.InterfaceTypes,"All",StringComparison.OrdinalIgnoreCase);
   yield return new FirewallRule(name,rule.Description,scoped);
  }
 }
 public void Remove(string name)=>Rules().Remove(name);
 public void Add(string name,string? description){
  var rule=Create("HNetCfg.FWRule");
  rule.Name=name;
  if(description!=null)rule.Description=description;
  rule.Direction=1;rule.Protocol=6;rule.LocalPorts="8843";rule.Profiles=3;
  rule.RemoteAddresses="LocalSubnet";rule.Action=1;rule.Enabled=true;
  Rules().Add(rule);
 }
}
