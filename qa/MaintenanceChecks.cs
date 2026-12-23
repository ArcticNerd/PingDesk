static class MaintenanceChecks {
 public static void Run(string folder){
  var user=new Session("test","Admin",DateTime.MaxValue);
  var db=new Db(folder);
  long now=Db.Time;
  db.Save(db.State with{Keep=1,Devices=[new(1,"127.0.0.1","Fixture",[])]},user);
  db.Append([new(1,now-5*86400,1,"",5),new(1,now,2,"",5)]);
  using var c=db.Open();
  using(var cmd=c.Cmd("update ledger set safe=$s",("$s",now-10*86400)))cmd.ExecuteNonQuery();
  long Count(){
   using var cmd=c.Cmd("select count(*) from samples");
   return (long)cmd.ExecuteScalar()!;
  }
  db=new Db(folder);
  db.Clean(default);
  if(Count()!=2||now-db.SafeTime<9*86400)throw new Exception("Untrusted time deleted old data");
  Console.WriteLine("Observed retention delay of "+(now-db.SafeTime)+" seconds on reopen.");
  var stopped=new Db(folder,maintenanceOnly:true);
  try{stopped.ConfirmRetentionClock("2000-01-01");throw new Exception("Wrong day accepted");}catch(Invalid){}
  if(Count()!=2||now-new Db(folder).SafeTime<9*86400)throw new Exception("Failed confirmation changed cutoff");
  stopped.ConfirmRetentionClock(DateTime.UtcNow.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
  db=new Db(folder);
  if(Count()!=2||Db.Time-db.SafeTime>10)throw new Exception("Clock acknowledgement mutated history or failed to persist");
  db.Clean(default);
  if(Count()!=1)throw new Exception("Confirmed retention cutoff was not applied");
  Console.WriteLine("PASS: retention lag, invalid acknowledgement, explicit trusted clock and cleanup");
 }
}
