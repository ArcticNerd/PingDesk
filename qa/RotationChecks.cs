using Microsoft.Data.Sqlite;

static class RotationChecks {
 public static void Run(){
  var dir=Directory.CreateTempSubdirectory("PingDesk-rotation-");
  try{
   var db=new Db(dir.FullName);
   db.Save(db.State with{Devices=[new(1,"192.0.2.1","Fixture",[])]},new("tester","Admin",DateTime.MaxValue));
   var backups=dir.CreateSubdirectory("Backups");
   string FileAt(string name)=>Path.Combine(backups.FullName,name);
   var keep=new List<string>();
   keep.Add(db.Backup(FileAt("Daily-20010101.db")));
   keep.Add(db.Backup(FileAt("Daily-20010102.db"),"upgrade"));
   var unmarked=db.Backup(FileAt("Daily-20010103.db"));
   using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=unmarked,Pooling=false}.ToString())){
    c.Open();
    using var q=c.Cmd("drop table pingdesk_backup");q.ExecuteNonQuery();
   }
   keep.Add(unmarked);
   var invalid=db.Backup(FileAt("Daily-20010105.db"),"daily");
   using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=invalid,Pooling=false}.ToString())){
    c.Open();
    using var q=c.Cmd("update pingdesk_backup set created_utc=NULL");q.ExecuteNonQuery();
   }
   keep.Add(invalid);
   foreach(string name in new[]{"Daily-20010104.db","Daily-20230229.db","Daily-ZZZZZZZZ.db","Daily-20200101.db.partial"}){
    File.WriteAllText(FileAt(name),"unrelated");keep.Add(FileAt(name));
   }
   keep.Add(db.Backup(FileAt("Daily-99991231.db"),"daily"));
   if(db.LatestBackup()!=null)throw new Exception("An unrelated entry was reported as a daily backup");
   var first=DateTime.Today.AddDays(-5).AddHours(12);
   string Daily(int day)=>FileAt("Daily-"+first.AddDays(day).ToString("yyyyMMdd",System.Globalization.CultureInfo.InvariantCulture)+".db");
   db.DailyBackup(first.Date.AddHours(1));
   if(File.Exists(Daily(0)))throw new Exception("Daily backup before 02:00");
   for(int i=0;i<4;i++){
    db.DailyBackup(first.AddDays(i));
    if(db.LatestBackup()!=Path.GetFileName(Daily(i))||Db.InspectBackup(Daily(i)).Kind!="daily")
     throw new Exception("Missing verified daily copy");
   }
   if(File.Exists(Daily(0))||Enumerable.Range(1,3).Any(i=>!File.Exists(Daily(i)))||!keep.All(File.Exists))
    throw new Exception("Daily rotation changed a protected file or retained the wrong count");
   var modified=File.GetLastWriteTimeUtc(Daily(3));
   using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Daily(3),Pooling=false}.ToString())){
    c.Open();
    using var q=c.Cmd("update pingdesk_backup set kind='manual'");q.ExecuteNonQuery();
   }
   File.SetLastWriteTimeUtc(Daily(3),modified);
   if(db.LatestBackup()!=Path.GetFileName(Daily(2)))throw new Exception("Cached a changed backup kind");
   File.WriteAllText(Daily(3),"damaged");
   if(db.LatestBackup()!=Path.GetFileName(Daily(2)))throw new Exception("Cached a damaged backup");
   string conflict=db.Backup(Daily(4));
   try{db.DailyBackup(first.AddDays(4));throw new Exception("Silent backup conflict");}
   catch(IOException){}
   if(Db.InspectBackup(conflict).Kind!="manual")throw new Exception("Overwrote manual backup");
   Console.WriteLine("PASS: verified daily ownership, rotation, collision, invalid and custom backup protection");
  }finally{
   SqliteConnection.ClearAllPools();
   dir.Delete(true);
  }
 }
}
