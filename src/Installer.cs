using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
static class Installer {
 const string Service="PingDesk";
 const string Rule="PingDesk Web (8843)";
 static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PingDesk");
 static readonly string Data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"PingDesk");
 static readonly string Source=AppContext.BaseDirectory;
 static readonly string SystemFolder=Environment.SystemDirectory;
 static void Tool(string name,params string[] args){
  var si=new ProcessStartInfo(Path.Combine(SystemFolder,name)){UseShellExecute=false,WorkingDirectory=SystemFolder};
  foreach(var arg in args)si.ArgumentList.Add(arg);
  using var p=Process.Start(si)??throw new Exception(name+" could not be started.");
  p.WaitForExit();if(p.ExitCode!=0)throw new Exception($"{name} failed ({p.ExitCode}). See the message above.");
 }
 static void Sc(params string[] args)=>Tool("sc.exe",args);
 static bool Yes(string question){
  Console.Write(question+" [y/N] ");string? s=Console.ReadLine();
  return s?.Trim().ToLowerInvariant() is "y" or "yes";
 }
 static void CheckFolder(string path){
  if(!Directory.Exists(path))return;
  var dir=new DirectoryInfo(path);
  if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new Exception("Expected a normal directory: "+path);
  var owner=(SecurityIdentifier?)dir.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
  if(owner?.Value is not ("S-1-5-18" or "S-1-5-32-544") && owner!=WindowsIdentity.GetCurrent().User)
   throw new Exception("Check folder ownership before installing: "+path);
 }
 static void ProtectData(){
  Directory.CreateDirectory(Data);
  var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
  var admins=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
  acl.SetOwner(admins);
  foreach(var principal in new IdentityReference[]{admins,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new NTAccount(@"NT SERVICE\PingDesk")}){
   var rights=principal is NTAccount?FileSystemRights.Modify:FileSystemRights.FullControl;
   acl.AddAccessRule(new FileSystemAccessRule(principal,rights,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
  }
  new DirectoryInfo(Data).SetAccessControl(acl);
 }
 static void Stop(){
  using var svc=new ServiceController(Service);
  if(svc.Status==ServiceControllerStatus.Stopped)return;
  if(svc.Status!=ServiceControllerStatus.StopPending)svc.Stop();
  svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(60));
 }
 static void CopyApp(string path){
  if(Directory.Exists(path))throw new Exception("Installation path already exists.");
  foreach(var file in Directory.EnumerateFiles(Source,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint})){
   var dst=Path.Combine(path,Path.GetRelativePath(Source,file));
   Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
   File.Copy(file,dst,false);
  }
 }
 static void Firewall(bool enable){
  const string marker="PingDesk.Firewall";
  string markerPath=Path.Combine(Root,marker);
  if(File.Exists(markerPath)){
   foreach(var oldRule in new[]{Rule,"PingDesk HTTPS (8843)"}){
    var psi=new ProcessStartInfo(Path.Combine(SystemFolder,"netsh.exe")){UseShellExecute=false};
    foreach(var v in new[]{"advfirewall","firewall","delete","rule","name="+oldRule,"dir=in","protocol=TCP","localport=8843"})psi.ArgumentList.Add(v);
    using var proc=Process.Start(psi);proc?.WaitForExit();
   }
   File.Delete(markerPath);
  }
  if(enable){
   Tool("netsh.exe","advfirewall","firewall","add","rule","name="+Rule,"dir=in","action=allow","protocol=TCP","localport=8843","profile=domain,private","remoteip=LocalSubnet","enable=yes");
   File.WriteAllText(markerPath,"8843");
  }
 }
 sealed record Previous(string Id,string? Command,bool Running,bool Firewall,int Start);
 static string Journal=>Path.Combine(Root,"update.json");
 static void Start(){
  Sc("start",Service);
  using var svc=new ServiceController(Service);
  svc.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(45));
 }
 static bool Registered(){
  using var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PingDesk");
  return service!=null;
 }
 static void Recover(Previous previous){
  var deployment=new Deployment(Data);
  if(File.Exists(deployment.Accepted(previous.Id))){
   File.Delete(Journal);Console.WriteLine("The candidate was already accepted. Kept its data.");return;
  }
  Console.Error.WriteLine("Restoring the previous installation...");
  // Keep the candidate from autostarting against restored data after a reboot.
  // The old command and its startup mode are reinstated together below.
  if(Registered()){
   Sc("config",Service,"start=","disabled");
   Stop();
  }
  using(var guard=new FileStream(Path.Combine(Data,"service.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
   deployment.Restore(previous.Id);
  if(previous.Command!=null&&new FileInfo(Path.Combine(Data,"PingDesk.db")) is not {Exists:true,Length:>0})
   throw new Invalid("Previous database missing. Check the data volume before recovery.");
  if(File.Exists(Path.Combine(Root,"PingDesk.Firewall"))!=previous.Firewall)Firewall(previous.Firewall);
  if(previous.Command!=null){
   Sc("config",Service,"binPath=",previous.Command,"start=",previous.Start switch{2=>"auto",3=>"demand",_=>"disabled"});
   if(previous.Running){
    Start();
    deployment.WaitReady(!previous.Command.Contains(" --http ",StringComparison.OrdinalIgnoreCase)&&!previous.Command.EndsWith(" --http",StringComparison.OrdinalIgnoreCase),null);
   }
  }else if(Registered())Sc("delete",Service);
  File.Delete(Journal);
  Console.Error.WriteLine(previous.Running?"Previous service restored and responding.":"Previous installation state restored. Monitoring is stopped.");
 }
 static string? Switch(string path,string command,string? installed,bool plainHttp,bool lan){
  string exe=Path.Combine(path,"PingDesk.exe");
  var deployment=new Deployment(Data);
  string id=Guid.NewGuid().ToString("N");
  bool running=false;
  int mode=2;
  if(installed!=null){
   using var svc=new ServiceController(Service);
   running=svc.Status==ServiceControllerStatus.Running;
   if(!running&&svc.Status!=ServiceControllerStatus.Stopped)throw new Invalid("Wait for the current service operation to complete.");
   using var k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PingDesk");
   mode=(int)k!.GetValue("Start")!;
   if(mode is not (2 or 3))throw new Invalid("Enable the existing service before upgrading.");
  }
  string protocol=plainHttp?"--http":"--https";
  string existing=installed==null?"--new-install":"--existing";
  Directory.CreateDirectory(Data);
  Tool(exe,"--data",Data,"--preflight",protocol,existing);
  var previous=new Previous(id,installed,running,File.Exists(Path.Combine(Root,"PingDesk.Firewall")),mode);
  var staged=Journal+"."+id;
  File.WriteAllText(staged,System.Text.Json.JsonSerializer.Serialize(previous));
  File.Move(staged,Journal);
  try{
   if(installed!=null){
    Stop();
    Sc("config",Service,"start=","disabled");
   }else{
    Sc("create",Service,"binPath=",command,"start=","demand","obj=",@"NT AUTHORITY\LocalService","DisplayName=","PingDesk Network Monitor");
    Sc("sidtype",Service,"unrestricted");
    ProtectData();
    Sc("description",Service,"Stores ICMP ping history and serves the PingDesk browser dashboard.");
    Sc("failure",Service,"reset=","86400","actions=","restart/15000/restart/30000/restart/60000");
   }
   Tool(exe,"--data",Data,"--prepare-update",id,protocol,existing);
   Sc("config",Service,"binPath=",command,"start=",mode==2?"auto":"demand");
   Start();
   var pin=deployment.WaitReady(!plainHttp,id);
   if(lan!=previous.Firewall)Firewall(lan);
   deployment.Accept(id,!plainHttp);
   File.Delete(Journal);
   return pin;
  }catch(Exception failure){
   try{Recover(previous);}
   catch(Exception recovery){throw new Invalid($"Upgrade failed: {failure.Message}. Recovery incomplete: {recovery.Message}. Preserve {Data} and {Journal}. Rerun this installer to retry recovery.");}
   throw;
  }
 }
 public static int Run(bool remove){
  try{
   using var identity=WindowsIdentity.GetCurrent();
   if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))throw new Exception("Right-click the command file and choose Run as administrator.");
   CheckFolder(Root);CheckFolder(Data);
   Directory.CreateDirectory(Root);
   using var installLock=new FileStream(Path.Combine(Root,"installer.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
   if(File.Exists(Journal)){
    Recover(System.Text.Json.JsonSerializer.Deserialize<Previous>(File.ReadAllText(Journal))??throw new Invalid("Invalid recovery journal."));
    Console.WriteLine("Recovery finished. Run setup again for a new installation attempt.");return 1;
   }
   using var k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PingDesk");
   var installed=k?.GetValue("ImagePath") as string;
   if(k!=null&&(installed==null||!installed.TrimStart('"').StartsWith(Root+@"\",StringComparison.OrdinalIgnoreCase)))throw new Exception("A different service already uses the name PingDesk.");
   k?.Close();
   if(remove){
    if(installed==null){Console.WriteLine("No PingDesk service found.");return 0;}
    if(!Yes("Stop monitoring and unregister PingDesk? Files and data will remain."))return 0;
    Stop();Firewall(false);Sc("delete",Service);
    Console.WriteLine("Service removed. Data kept in "+Data);return 0;
   }
   Console.WriteLine($"\nPingDesk {Db.AppVersion} | Windows x64 server setup\n");
   Console.WriteLine("Program: "+Root+"\nDatabase: "+Data+@"\PingDesk.db");
   Console.WriteLine("Automatic Windows service under Local Service. Browser port 8843.");
   if(installed!=null)Console.WriteLine("Monitoring pauses during backup, migration and verification. Allow extra time for large databases.");
   if(!Yes(installed==null?"Install PingDesk?":"Update or reconfigure PingDesk?"))return 0;
   bool plainHttp=Yes("Use unencrypted HTTP instead of HTTPS? Passwords and session cookies will be sent in clear text.");
   string scheme=plainHttp?"http":"https";
   bool lan=Yes("Allow browsers on the local subnet via Windows Firewall (Domain and Private profiles)?");
   if(installed==null && IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(a=>a.Port==8843))throw new Exception("Port 8843 is already occupied.");
   var path=Path.Combine(Root,"Server-"+Db.AppVersion+"-"+Guid.NewGuid().ToString("N"));
   Console.WriteLine("Copying application and offline runtime...");
   CopyApp(path);
   var command=$"\"{Path.Combine(path,"PingDesk.exe")}\" --data \"{Data}\" --existing"+(lan?" --lan":" --local")+(plainHttp?" --http":"");
   string? thumbprint=Switch(path,command,installed,plainHttp,lan);
   var url=$"{scheme}://127.0.0.1:8843/";
   Console.WriteLine("\nPingDesk is running. On this server open "+url);
   Console.WriteLine("Create your first administrator there, or sign in after an update.");
   if(thumbprint!=null)Console.WriteLine("Certificate SHA-256: "+thumbprint);
   if(lan)Console.WriteLine($"Other computers: {scheme}://{Environment.MachineName}:8843/");
   Console.WriteLine(plainHttp?"HTTP is unencrypted. Use only on a trusted network.":"Use a trusted server certificate for shared access. See START HERE.txt.");
   return 0;
  }catch(Exception e){
   Console.Error.WriteLine("\nSetup could not finish. "+e.GetBaseException().Message);
   Console.Error.WriteLine("Check Services and the Windows Application log. Setup does not erase your database.");
   return 1;
  }
 }
}
