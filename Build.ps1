#requires -Version 7.4
param(
    [ValidateSet('all','linux-x64','win-x64')][string]$Target = 'all',
    [string]$DotNetRoot,
    [ValidatePattern('^[0-9a-fA-F]{7,64}$')][string]$SourceRevision
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if ($DotNetRoot) {
    $env:DOTNET_ROOT = $DotNetRoot
    $dotnet = Join-Path $DotNetRoot $(if ($IsWindows) {'dotnet.exe'} else {'dotnet'})
}
if (!$dotnet) { throw 'Install the .NET 10 SDK or specify -DotNetRoot.' }
$project = "$PSScriptRoot/src/PingDesk.csproj"
$version = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version
$dist = "$PSScriptRoot/dist"
$pack = "$PSScriptRoot/packaging"
New-Item -ItemType Directory -Force $dist | Out-Null

# Write portable modes even when cross-publishing from NTFS. Do not include host account metadata.
function Write-LinuxArchive($root, $output) {
    $stream = [IO.File]::Create($output)
    $gzip = [IO.Compression.GZipStream]::new($stream, [IO.Compression.CompressionLevel]::Optimal)
    $tar = [System.Formats.Tar.TarWriter]::new($gzip)
    try {
        foreach ($item in Get-ChildItem -LiteralPath $root -File -Recurse) {
            $name = [IO.Path]::GetRelativePath($root,$item.FullName).Replace('\','/')
            $entry = [System.Formats.Tar.UstarTarEntry]::new('RegularFile',"PingDesk/$name")
            $entry.Mode = if ($name -in 'App/PingDesk','App/createdump','install.sh') { 493 } else { 420 } # 0755 / 0644
            $entry.DataStream = $item.OpenRead()
            try { $tar.WriteEntry($entry) } finally { $entry.DataStream.Dispose() }
        }
    } finally { $tar.Dispose(); $gzip.Dispose(); $stream.Dispose() }
}

# Include local changes in the identity without embedding paths or author details.
if (!$SourceRevision -and (Test-Path "$PSScriptRoot/.git") -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $SourceRevision = git -C $PSScriptRoot rev-parse HEAD
}
$revision = if ($SourceRevision) { $SourceRevision } else { 'local' }
$inputs = @('Build.ps1') + @(Get-ChildItem -File -Include *.cs,*.csproj,*.html,*.json -Path "$PSScriptRoot/src/*" | ForEach-Object { "src/$($_.Name)" })
$inputs += Get-ChildItem $pack -Recurse -File | ForEach-Object { [IO.Path]::GetRelativePath($PSScriptRoot,$_.FullName).Replace('\','/') }
$manifest = ($inputs | Sort-Object | ForEach-Object { "$_ $((Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $_) -Algorithm SHA256).Hash)" }) -join "`n"
$fingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($manifest))).ToLowerInvariant()
$identity = "$version+$revision.$fingerprint"
Write-Host "PingDesk $identity"
& $dotnet restore $project --locked-mode
$targets = if ($Target -eq 'all') { 'win-x64','linux-x64' } else { $Target }
foreach ($rid in $targets) {
    $root = "$PSScriptRoot/work/build/$([guid]::NewGuid())/PingDesk"
    $app = "$root/App"
    & $dotnet publish $project -r $rid --self-contained true --no-restore -c Release -o $app -p:UseSharedCompilation=false "-p:InformationalVersion=$identity"
    Copy-Item "$pack/App/*.txt" $app
    # Take the notices from the same runtime pack used for this publish.
    $assets = Get-Content -Raw "$PSScriptRoot/src/obj/project.assets.json" | ConvertFrom-Json -AsHashtable
    $runtimeVersion = (Get-Content -Raw "$app/PingDesk.runtimeconfig.json" | ConvertFrom-Json).runtimeOptions.includedFrameworks |
        Where-Object name -eq 'Microsoft.NETCore.App' | Select-Object -ExpandProperty version
    $licenses = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ "microsoft.netcore.app.runtime.$rid/$runtimeVersion" } |
        Where-Object { Test-Path "$_/LICENSE.TXT" } | Select-Object -First 1
    if (!$licenses) { throw "Runtime notices missing for $rid $runtimeVersion" }
    $nuget = Split-Path (Split-Path $licenses)
    Copy-Item "$nuget/skiasharp/3.119.4/LICENSE.txt" "$app/SkiaSharp-LICENSE.txt"
    $skiaPlatform=if($rid -eq 'win-x64'){'win32'}else{'linux'}
    Copy-Item "$nuget/skiasharp.nativeassets.$skiaPlatform/3.119.4/THIRD-PARTY-NOTICES.txt" "$app/SkiaSharp-NOTICES.txt"
    Copy-Item "$licenses/LICENSE.TXT","$licenses/THIRD-PARTY-NOTICES.TXT" $app
    $asp = Join-Path (Split-Path (Split-Path $licenses)) "microsoft.aspnetcore.app.runtime.$rid/$runtimeVersion"
    Copy-Item "$asp/LICENSE.txt" "$app/ASP.NET-LICENSE.txt"
    Copy-Item "$asp/THIRD-PARTY-NOTICES.TXT" "$app/ASP.NET-THIRD-PARTY-NOTICES.txt"
    if ($rid -eq 'win-x64') {
        Copy-Item "$pack/*.cmd","$pack/START HERE.txt" $root
        $file = "PingDesk-v$version-Windows-x64.zip"
        $archive = "$root.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($root,$archive,'Optimal',$true)
    } else {
        Copy-Item "$pack/linux/*" $root
        $file = "PingDesk-v$version-Linux-x64.tar.gz"
        $archive = "$root.tar.gz"
        Write-LinuxArchive $root $archive
    }
    Move-Item -LiteralPath $archive -Destination "$dist/$file" -Force
    $hash = (Get-FileHash "$dist/$file" -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$dist/$file.sha256","$hash  $file`n")
    Write-Host "Built $file with .NET $runtimeVersion"
}
