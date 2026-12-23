using System.Diagnostics;
using System.Runtime.InteropServices;
using SkiaSharp;

record ExportGraphics(bool GraphicsReady,string GraphicsMessage){
 public static string Family=>OperatingSystem.IsWindows()?"Segoe UI":"DejaVu Sans";
 static readonly ExportGraphics Ready=new(true,"PDF and PNG rendering passed.");
 static ExportGraphics Failed(string reason)=>new(false,"PDF and PNG unavailable. "+reason+" Restart PingDesk after repair. CSV does not require graphics.");
 static readonly ExportGraphics Fonts=Failed(OperatingSystem.IsLinux()
  ?"Install libfontconfig1 and fonts-dejavu-core. Check fontconfig can find DejaVu Sans."
  :"Restore the Windows Segoe UI system fonts.");
 static readonly string Library=OperatingSystem.IsWindows()?"libSkiaSharp.dll":"libSkiaSharp.so";
 static readonly ExportGraphics Missing=Failed($"Missing {Library}. Extract the full PingDesk package.");
 static readonly ExportGraphics Native=Failed("Restore the matching PingDesk package including native SkiaSharp libraries."+
  (OperatingSystem.IsLinux()?" Check libfontconfig1 and its dependencies.":""));

 // Isolate the native probe from monitoring. Share one bounded check per process,
 // including concurrent health requests and the first graphical export.
 static readonly Lazy<Task<ExportGraphics>> cached=new(CheckProcess);
 public static Task<ExportGraphics> Status=>cached.Value;
 static async Task<ExportGraphics> CheckProcess(){
  var failure=Failed("Run PingDesk --check-exports under the service account and check the service logs.");
  try{
   var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
   if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
    start.ArgumentList.Add(typeof(ExportGraphics).Assembly.Location);
   start.ArgumentList.Add("--check-exports");
   using var child=Process.Start(start)!;
   using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
   try{
    await child.WaitForExitAsync(timeout.Token);
    var message=(await child.StandardOutput.ReadToEndAsync(timeout.Token)).Trim();
    // Only expose known messages to API clients.
    if(child.ExitCode==0&&message==Ready.GraphicsMessage)return Ready;
    if(message==Fonts.GraphicsMessage)return Fonts;
    if(message==Missing.GraphicsMessage)return Missing;
    if(message==Native.GraphicsMessage)return Native;
   }catch(OperationCanceledException){child.Kill();}
  }catch(Exception e){Console.Error.WriteLine("Export check failed: "+e.Message);}
  return failure;
 }

 public static ExportGraphics Check(){
  try{
   if(OperatingSystem.IsLinux()){
    if(!NativeLibrary.TryLoad("libfontconfig.so.1",out var handle))return Fonts;
    NativeLibrary.Free(handle);
   }
   // A machine-wide library can mask a broken archive. Verify the absolute
   // path before SkiaSharp can fall back to the process library search path.
   if(OperatingSystem.IsWindows()||OperatingSystem.IsLinux()){
    var path=Path.Combine(AppContext.BaseDirectory,Library);
    if(!File.Exists(path)){
     // Framework-dependent development builds retain the NuGet RID layout.
     path=Path.Combine(AppContext.BaseDirectory,"runtimes",RuntimeInformation.RuntimeIdentifier,"native",Library);
     if(!File.Exists(path))return Missing;
    }
    if(!NativeLibrary.TryLoad(path,out var bundled))return Native;
    try{return Draw();}
    finally{NativeLibrary.Free(bundled);}
   }
   return Draw();
  }catch(Exception){return Native;}
 }
 static ExportGraphics Draw(){
  const string sample="PingDesk 123";
  using var paint=new SKPaint{Color=SKColors.Black,IsAntialias=true};
  using var bitmap=new SKBitmap(192,40);
  using var canvas=new SKCanvas(bitmap);
  using var stream=new MemoryStream();
  using var pdf=SKDocument.CreatePdf(stream);
  foreach(var style in new[]{SKFontStyle.Normal,SKFontStyle.Bold}){
   using var face=SKTypeface.FromFamilyName(Family,style);
   if(face==null||!Family.Equals(face.FamilyName,StringComparison.OrdinalIgnoreCase))return Fonts;
   using var font=new SKFont(face,20);
   if(!font.ContainsGlyphs(sample)||font.MeasureText(sample)<=0)return Fonts;
   canvas.Clear(SKColors.White);
   canvas.DrawText(sample,4,28,SKTextAlign.Left,font,paint);
   if(!bitmap.Pixels.Any(pixel=>pixel!=SKColors.White))return Fonts;
   using var png=bitmap.Encode(SKEncodedImageFormat.Png,100);
   if(png==null||!png.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10}))return Native;
   var page=pdf.BeginPage(bitmap.Width,bitmap.Height);
   page.DrawText(sample,4,28,SKTextAlign.Left,font,paint);
   pdf.EndPage();
  }
  pdf.Close();
  var bytes=stream.GetBuffer().AsSpan(0,(int)stream.Length);
  return bytes.StartsWith("%PDF-"u8)&&bytes.IndexOf("%%EOF"u8)>0?Ready:Native;
 }
}
