using Microsoft.Data.Sqlite;
static class IncidentChecks {
 public static void Run(){
  using var db=new SqliteConnection("Data Source=:memory:");
  db.Open();
  using(var q=db.Cmd("""
   create table incidents(id,a,z,last,reason,lost,ended,incident integer primary key,start_ms,end_ms,tick,elapsed,uncertain);
   with recursive numbers(n) as (select 1 union all select n+1 from numbers where n<10001)
   insert into incidents select 1,n*100,n*100+case n when 1 then 90 else 1 end,n*100,'timeout',1,null,n,0,0,1,
     case n when 1 then 90000 else 1000 end,0 from numbers;
   """))q.ExecuteNonQuery();
  foreach(int n in new[]{9999,10000,10001}){
   var view=Readings.EventWindow(db,0,n*100+99,[1],default,e=>e.DurationMs);
   if(view.Total!=n||view.LongestMs!=90000||view.Rows.Count!=Math.Min(n,10000)||view.Rows.First().Key!=n||
      view.Rows.Last().Key!=Math.Max(1,n-9999))throw new Exception("Outage aggregate or ordering");
   try{
    var rows=Readings.ReportEvents(db,0,n*100+99,[1],1,default);
    if(rows.Count!=n||n>10000)throw new Exception("Incomplete outage report");
   }catch(Invalid e)when(n>10000&&e.Message.Contains("10,000")){}
  }
  using(var q=db.Cmd("update incidents set a=100,uncertain=1 where incident=2"))q.ExecuteNonQuery();
  var ties=Readings.EventWindow(db,100,150,[1],default,e=>e.Key==1?null:e.DurationMs);
  if(!ties.Estimated||ties.Total!=2||ties.Rows[0].Key!=2||ties.LongestMs!=null)throw new Exception("Outage ties or unknown duration");
  Console.WriteLine("PASS: outage aggregate, report ceiling, tie order and uncertainty");
 }
}
