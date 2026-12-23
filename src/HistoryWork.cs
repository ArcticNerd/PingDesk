using Microsoft.Data.Sqlite;

static class HistoryWork {
 static readonly SemaphoreSlim readers=new(3);
 static long active,completed,rejected,cancelled,timedOut,elapsedMs;
 public static object Status()=>new{active=Interlocked.Read(ref active),completed=Interlocked.Read(ref completed),
  rejected=Interlocked.Read(ref rejected),cancelled=Interlocked.Read(ref cancelled),timedOut=Interlocked.Read(ref timedOut),elapsedMs=Interlocked.Read(ref elapsedMs)};
 public static async Task<T> Run<T>(Db db,CancellationToken stop,TimeSpan limit,Func<SqliteConnection,CancellationToken,T> read){
  if(!await readers.WaitAsync(TimeSpan.FromSeconds(5),stop)){
   Interlocked.Increment(ref rejected);
   throw new Invalid("History is busy. Retry shortly.");
  }
  Interlocked.Increment(ref active);
  long start=Environment.TickCount64;
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
  deadline.CancelAfter(limit);
  var ct=deadline.Token;
  try{
   ct.ThrowIfCancellationRequested();
   using var c=db.Open();
   using var snapshot=c.BeginTransaction(deferred:true);
   var handle=c.Handle!;
   SQLitePCL.raw.sqlite3_progress_handler(handle,1000,_=>ct.IsCancellationRequested?1:0,null);
   try{
    using var interrupt=ct.Register(()=>SQLitePCL.raw.sqlite3_interrupt(handle));
    var result=read(c,ct);
    ct.ThrowIfCancellationRequested();
    Interlocked.Increment(ref completed);
    return result;
   }finally{SQLitePCL.raw.sqlite3_progress_handler(handle,0,null,null);}
  }catch(Exception)when(ct.IsCancellationRequested){
   if(stop.IsCancellationRequested){
    Interlocked.Increment(ref cancelled);
    stop.ThrowIfCancellationRequested();
   }
   Interlocked.Increment(ref timedOut);
   throw new Invalid("History request exceeded its time budget. Choose a shorter period or fewer devices.");
  }finally{
   Interlocked.Add(ref elapsedMs,Environment.TickCount64-start);
   Interlocked.Decrement(ref active);
   readers.Release();
  }
 }
}
