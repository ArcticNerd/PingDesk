using System.Runtime.CompilerServices;

sealed class ExportStorage(string folder,Func<long>? available=null,long limit=long.MaxValue){
 static readonly ConditionalWeakTable<Db,ExportStorage> stores=new();
 public static ExportStorage For(Db db)=>stores.GetValue(db,key=>new(Path.Combine(key.Folder,"Exports")));
 public const long Reserve=256L*1024*1024;
 readonly string scratch=Path.Combine(folder,".pingdesk-tmp");
 const string MarkerPrefix="PingDesk export scratch ";
 string? ownerToken;
 string Marker=>Path.Combine(scratch,".owner");
 readonly object gate=new();
 readonly Dictionary<string,long> sizes=new();
 readonly HashSet<string> pending=new();
 long bytes,cleanupFailures,capacity;
 int downloads;
 bool initialized;
 void EnsureScratch(){
  var root=Directory.CreateDirectory(folder);
  if((root.Attributes&FileAttributes.ReparsePoint)!=0)throw new Invalid("The export root must be an ordinary directory.");
  var dir=Directory.CreateDirectory(scratch);
  if((dir.Attributes&FileAttributes.ReparsePoint)!=0)
   throw new Invalid("Export storage and its scratch directory must be ordinary directories.");
  string? current=null;
  if(Path.Exists(Marker)){
   var info=new FileInfo(Marker);
   if(!Ordinary(info.Attributes)||info.Length!=MarkerPrefix.Length+32)
    throw new Invalid("The export scratch ownership marker is invalid.");
   current=File.ReadAllText(Marker);
   if(!current.StartsWith(MarkerPrefix,StringComparison.Ordinal)||!Guid.TryParseExact(current[MarkerPrefix.Length..],"N",out _))
    throw new Invalid("The export scratch ownership marker is invalid.");
  }
  if(ownerToken!=null){
   if(current!=ownerToken)throw new Invalid("The export scratch directory changed while files were in use.");
   return;
  }
  // Never adopt old files just because the directory and names match our convention.
  if(current==null&&Directory.EnumerateFileSystemEntries(scratch).Any())
   throw new Invalid("Export scratch contains unrecognized files. Preserve those files and provide an empty directory.");
  string token=MarkerPrefix+Guid.NewGuid().ToString("N");
  string staged=Path.Combine(scratch,".owner-"+Guid.NewGuid().ToString("N")+".new");
  using(var file=new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
  using(var writer=new StreamWriter(file))writer.Write(token);
  try{File.Move(staged,Marker,current!=null);}
  finally{File.Delete(staged);}
  ownerToken=token;
 }
 static bool Ordinary(FileAttributes attributes)=>
  (attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))==0;
 ILogger? log;
 public string PathFor(string id)=>Path.Combine(scratch,id+".tmp");
 long Available()=>available?.Invoke()??new DriveInfo(OperatingSystem.IsLinux()?scratch:Path.GetPathRoot(Path.GetFullPath(scratch))!).AvailableFreeSpace;
 public object Status(){
  lock(gate)return new{bytes,limit=capacity,reserve=Reserve,files=sizes.Count,pending=pending.Count,cleanupFailures,downloads};
 }
 void RequireSpace(long growth){
  long free=Available()-Reserve;
  if(!initialized||bytes==0){
   capacity=Math.Min(limit,bytes+Math.Max(0,free));
   initialized=true;
  }
  if(growth>capacity-bytes||free<growth)
   throw new Invalid("Export storage reached its shared limit or free space reserve. Wait for files to expire or choose a smaller range.");
 }
 public void Require(){
  lock(gate){
   EnsureScratch();
   RequireSpace(1);
  }
 }
 public FileStream OpenDownload(string path){
  lock(gate){
   EnsureScratch();
   if(!sizes.TryGetValue(path,out var length))throw new Invalid("File is not available.");
   var info=new FileInfo(path);
   if(!info.Exists||!Ordinary(info.Attributes)||info.Length!=length)throw new Invalid("File is not available.");
   return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous);
  }
 }
 public void BeginDownload(){
  lock(gate){
   if(downloads>=16)throw new Invalid("Too many export downloads. Retry shortly.");
   downloads++;
  }
 }
 public void EndDownload(){lock(gate)downloads--;}
 public void CheckWritable(){
  lock(gate){
   Require();
   using var probe=new FileStream(Path.Combine(scratch,Path.GetRandomFileName()),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
   probe.WriteByte(1);
  }
 }
 public void Prepare(ILogger logger){
  lock(gate){
   log=logger;
   try{
    EnsureScratch();
    foreach(var file in Directory.EnumerateFiles(scratch,"*.tmp")){
     if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out _))continue;
     var info=new FileInfo(file);
     // Zero-length entries on Unix include special files such as sockets and FIFOs.
     if(!Ordinary(info.Attributes)||OperatingSystem.IsLinux()&&info.Length==0)continue;
     sizes[file]=info.Length;bytes+=info.Length;
     Delete(file);
    }
   }catch(Exception e)when(e is IOException or UnauthorizedAccessException or Invalid){
    cleanupFailures++;log.LogWarning(e,"Cannot reconcile export files");
   }
  }
 }
 public Stream Create(string path){
  lock(gate){
   Require();
   var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,1);
   sizes.Add(path,0);
   return new BudgetFile(this,path,file);
  }
 }
 public void Delete(string path){
  lock(gate){
   if(!sizes.ContainsKey(path))return;
   try{
    EnsureScratch();
    if(Path.Exists(path)&&!Ordinary(File.GetAttributes(path)))throw new IOException("Export path is no longer a regular file.");
    File.Delete(path);
    if(sizes.Remove(path,out var size))bytes-=size;
    pending.Remove(path);
   }catch(Exception e)when(e is IOException or UnauthorizedAccessException or Invalid){
    pending.Add(path);cleanupFailures++;
    log?.LogWarning(e,"Cannot remove export file {Export}",Path.GetFileName(path));
   }
  }
 }
 public void Reconcile(){
  lock(gate)foreach(var path in pending.ToArray())Delete(path);
 }
 public void Close(){
  lock(gate){
   if(ownerToken==null||sizes.Count!=0)return;
   try{EnsureScratch();File.Delete(Marker);ownerToken=null;}
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or Invalid){
    log?.LogWarning(e,"Cannot remove export scratch ownership marker");
   }
  }
 }
 sealed class BudgetFile(ExportStorage owner,string path,FileStream file):Stream{
  public override bool CanRead=>file.CanRead;
  public override bool CanSeek=>file.CanSeek;
  public override bool CanWrite=>file.CanWrite;
  public override long Length=>file.Length;
  public override long Position{get=>file.Position;set=>file.Position=value;}
  public override long Seek(long offset,SeekOrigin origin)=>file.Seek(offset,origin);
  public override int Read(byte[] buffer,int offset,int count)=>file.Read(buffer,offset,count);
  public override Task CopyToAsync(Stream destination,int bufferSize,CancellationToken ct)=>file.CopyToAsync(destination,bufferSize,ct);
  public override void Flush()=>file.Flush();
  protected override void Dispose(bool disposing){if(disposing)file.Dispose();base.Dispose(disposing);}
  void Charge(long length){
   long growth=length-owner.sizes[path];
   if(growth<=0)return;
   owner.RequireSpace(growth);
   owner.sizes[path]=length;
   owner.bytes+=growth;
  }
  public override void SetLength(long value){
   lock(owner.gate){
    Charge(value);
    file.SetLength(value);
    owner.bytes+=value-owner.sizes[path];
    owner.sizes[path]=value;
   }
  }
  public override void Write(byte[] buffer,int offset,int count)=>Write(buffer.AsSpan(offset,count));
  public override void Write(ReadOnlySpan<byte> buffer){
   lock(owner.gate){Charge(checked(file.Position+buffer.Length));file.Write(buffer);}
  }
 }
}
