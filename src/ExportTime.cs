using System.Globalization;
using System.Text.RegularExpressions;

// Resolve once per request. All range, lookup and bucket math remains in Unix time.
sealed class ExportTime {
 readonly TimeZoneInfo zone;
 public string Id{get;}
 public bool IsUtc=>zone==TimeZoneInfo.Utc;
 public static readonly ExportTime Utc=new("UTC",TimeZoneInfo.Utc);
 ExportTime(string id,TimeZoneInfo zone){Id=id;this.zone=zone;}

 public static ExportTime Resolve(string? id){
  if(id is null or "UTC" or "Etc/UTC")return Utc;
  // Zone IDs can become relative paths on Unix. Accept only named zones, never
  // path traversal, alternate zoneinfo trees, or the server's localtime file.
  if(id.Length>64||!Regex.IsMatch(id,@"\A[A-Za-z][A-Za-z0-9_+-]*(/[A-Za-z0-9_+-]+)*\z")||
     id is "localtime" or "posixrules" or "Factory"||id.StartsWith("posix/",StringComparison.Ordinal)||
     id.StartsWith("right/",StringComparison.Ordinal)||!TimeZoneInfo.TryFindSystemTimeZoneById(id,out var zone))
   throw new Invalid("Choose UTC or a supported IANA time zone such as America/Halifax.");
  return new(id,zone);
 }

 DateTimeOffset At(long seconds){
  var utc=DateTimeOffset.FromUnixTimeSeconds(seconds);
  return IsUtc?utc:TimeZoneInfo.ConvertTime(utc,zone);
 }
 public string Format(long seconds,string pattern)=>At(seconds).ToString(pattern,CultureInfo.InvariantCulture);
 public string Offset(long seconds)=>Format(seconds,"zzz");
 public string Stamp(long seconds,int? ms=null){
  var value=At(seconds);
  if(ms.HasValue)value=value.AddMilliseconds(ms.Value);
  string pattern=ms.HasValue
   ?(IsUtc?"yyyy-MM-dd HH:mm:ss.fff":"yyyy-MM-dd HH:mm:ss.fff zzz")
   :(IsUtc?"yyyy-MM-dd HH:mm:ss":"yyyy-MM-dd HH:mm:ss zzz");
  return value.ToString(pattern,CultureInfo.InvariantCulture);
 }
 public string FileId=>Id.Replace('/','_');
 public string FileStamp(long seconds)=>Format(seconds,IsUtc?"yyyyMMdd-HHmmss":"yyyyMMdd-HHmmsszzz").Replace(":","");
}
