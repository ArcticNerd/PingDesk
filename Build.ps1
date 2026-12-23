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

function FileHash($path) {
    (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function ProjectInputs($evaluation) {
    $paths = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($path in @('Build.ps1', 'src/PingDesk.csproj', 'src/packages.lock.json', 'global.json')) {
        if (Test-Path -LiteralPath (Join-Path $PSScriptRoot $path) -PathType Leaf) { [void]$paths.Add($path) }
    }
    foreach ($item in Get-ChildItem -LiteralPath $pack -Recurse -File) {
        [void]$paths.Add([IO.Path]::GetRelativePath($PSScriptRoot, $item.FullName).Replace('\', '/'))
    }
    foreach ($path in $evaluation.Properties.MSBuildAllProjects.Split(';') + @(
        $evaluation.Properties.DirectoryBuildPropsPath, $evaluation.Properties.DirectoryBuildTargetsPath,
        $evaluation.Properties.DirectoryPackagesPropsPath
    )) {
        if (!$path -or ![IO.Path]::IsPathFullyQualified($path)) { continue }
        $relative = [IO.Path]::GetRelativePath($PSScriptRoot, $path).Replace('\', '/')
        if ($relative -notmatch '^(\.\./|/|[a-z]:)' -and $relative -notmatch '(^|/)(bin|obj)/') {
            [void]$paths.Add($relative)
        }
    }
    $included = @($evaluation.Items.None | Where-Object {
        ($_.CopyToOutputDirectory -and $_.CopyToOutputDirectory -ne 'Never') -or
        ($_.CopyToPublishDirectory -and $_.CopyToPublishDirectory -ne 'Never')
    })
    $included += $evaluation.Items.GetEnumerator() | Where-Object Key -ne 'None' | ForEach-Object { $_.Value }
    foreach ($item in $included) {
        $relative = [IO.Path]::GetRelativePath($PSScriptRoot, $item.FullPath).Replace('\', '/')
        if ($relative -match '^(\.\./|/|[a-z]:)') { throw 'A project input is outside the package source tree.' }
        [void]$paths.Add($relative)
    }
    $ordered = [string[]]@($paths)
    [Array]::Sort($ordered, [StringComparer]::Ordinal)
    foreach ($path in $ordered) {
        [ordered]@{path = $path; sha256 = FileHash (Join-Path $PSScriptRoot $path)}
    }
}

function RuntimeVersion($framework, $name) {
    $download = $framework.downloadDependencies | Where-Object name -eq $name
    if (!$download -or $download.version -notmatch '^\[([^,]+), \1\]$') {
        throw "Expected one resolved runtime version for $name."
    }
    $Matches[1]
}

function CopyNotice($assets, $package, $version, $name, $destination) {
    $packagePath = "$($package.ToLowerInvariant())/$($version.ToLowerInvariant())/$name"
    foreach ($folder in $assets.packageFolders.Keys) {
        $file = Join-Path $folder $packagePath
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            Copy-Item -LiteralPath $file -Destination $destination
            return
        }
    }
    throw "Missing notice $name from $package $version."
}

# Include local changes without recording checkout paths or local account details.
if (!$SourceRevision -and (Test-Path "$PSScriptRoot/.git") -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $SourceRevision = git -C $PSScriptRoot rev-parse HEAD
}
$revision = if ($SourceRevision) { $SourceRevision.ToLowerInvariant() } else { 'local' }
$sdk = (& $dotnet --version).Trim()
& $dotnet restore $project --locked-mode
$targets = if ($Target -eq 'all') { 'win-x64','linux-x64' } else { $Target }
foreach ($rid in $targets) {
    $properties = @('-p:Configuration=Release', "-p:RuntimeIdentifier=$rid", '-p:SelfContained=true')
    $getProperties = '-getProperty:TargetFramework,Version,ProjectAssetsFile,MSBuildAllProjects,DirectoryBuildPropsPath,DirectoryBuildTargetsPath,DirectoryPackagesPropsPath'
    $getItems = '-getItem:Compile,EmbeddedResource,Content,AdditionalFiles,AnalyzerConfigFiles,None'
    $evaluation = (& $dotnet msbuild $project @properties $getProperties $getItems) | ConvertFrom-Json -AsHashtable
    $targetFramework = $evaluation.Properties.TargetFramework
    if ($version -cne $evaluation.Properties.Version) { throw 'Evaluated package version does not match the project version.' }
    $assets = Get-Content -Raw -LiteralPath $evaluation.Properties.ProjectAssetsFile | ConvertFrom-Json -AsHashtable
    $framework = $assets.project.frameworks[$targetFramework]
    $runtimes = [ordered]@{
        'Microsoft.NETCore.App' = RuntimeVersion $framework "Microsoft.NETCore.App.Runtime.$rid"
        'Microsoft.AspNetCore.App' = RuntimeVersion $framework "Microsoft.AspNetCore.App.Runtime.$rid"
    }
    $dependencies = [ordered]@{}
    $resolved = $assets.targets["$targetFramework/$rid"]
    if (!$resolved) { throw "Missing restored dependencies for $targetFramework/$rid." }
    $libraries = [string[]]@($resolved.Keys)
    [Array]::Sort($libraries, [StringComparer]::Ordinal)
    foreach ($library in $libraries) {
        if ($resolved[$library].type -ne 'package') { continue }
        $name, $number = $library -split '/', 2
        $dependencies[$name] = $number
    }
    $inputs = @(ProjectInputs $evaluation)
    $manifest = [ordered]@{
        format = 1
        version = $version
        revision = $revision
        rid = $rid
        targetFramework = $targetFramework
        sdk = $sdk
        powershell = $PSVersionTable.PSVersion.ToString()
        runtimes = $runtimes
        dependencies = $dependencies
        inputs = $inputs
    }
    # The identity covers the exact SDK, RID, restored dependencies and inputs.
    $identityRecord = $manifest | ConvertTo-Json -Depth 8 -Compress -EscapeHandling EscapeNonAscii
    $fingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identityRecord))).ToLowerInvariant()
    $identity = "$version+$revision.$fingerprint"
    Write-Host "PingDesk $rid $identity"

    $root = "$PSScriptRoot/work/build/$([guid]::NewGuid())/PingDesk"
    $app = "$root/App"
    & $dotnet publish $project -r $rid --self-contained true --no-restore -c Release -o $app -p:UseSharedCompilation=false "-p:InformationalVersion=$identity"
    $runtimeConfig = Get-Content -Raw -LiteralPath "$app/PingDesk.runtimeconfig.json" | ConvertFrom-Json -AsHashtable
    foreach ($runtime in $runtimes.GetEnumerator()) {
        $included = $runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq $runtime.Key
        if ($included.version -cne $runtime.Value) { throw "Published runtime $($runtime.Key) differs from restore." }
    }
    Copy-Item "$pack/App/*.txt" $app
    $skiaPlatform = if ($rid -eq 'win-x64') { 'Win32' } else { 'Linux' }
    $skiaNative = "SkiaSharp.NativeAssets.$skiaPlatform"
    CopyNotice $assets 'SkiaSharp' $dependencies['SkiaSharp'] 'LICENSE.txt' "$app/SkiaSharp-LICENSE.txt"
    CopyNotice $assets $skiaNative $dependencies[$skiaNative] 'THIRD-PARTY-NOTICES.txt' "$app/SkiaSharp-NOTICES.txt"
    CopyNotice $assets "Microsoft.NETCore.App.Runtime.$rid" $runtimes['Microsoft.NETCore.App'] 'LICENSE.TXT' "$app/LICENSE.TXT"
    CopyNotice $assets "Microsoft.NETCore.App.Runtime.$rid" $runtimes['Microsoft.NETCore.App'] 'THIRD-PARTY-NOTICES.TXT' "$app/THIRD-PARTY-NOTICES.TXT"
    CopyNotice $assets "Microsoft.AspNetCore.App.Runtime.$rid" $runtimes['Microsoft.AspNetCore.App'] 'LICENSE.txt' "$app/ASP.NET-LICENSE.txt"
    CopyNotice $assets "Microsoft.AspNetCore.App.Runtime.$rid" $runtimes['Microsoft.AspNetCore.App'] 'THIRD-PARTY-NOTICES.TXT' "$app/ASP.NET-THIRD-PARTY-NOTICES.txt"
    $noticeNames = @('Notices.txt','Apache-2.0.txt','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT',
        'ASP.NET-LICENSE.txt','ASP.NET-THIRD-PARTY-NOTICES.txt','SkiaSharp-LICENSE.txt','SkiaSharp-NOTICES.txt')
    $notices = [ordered]@{}
    foreach ($name in $noticeNames) {
        $notice = Get-Item -LiteralPath "$app/$name"
        if ($notice.Length -eq 0) { throw "Empty packaged notice $name." }
        $notices[$name] = FileHash $notice.FullName
    }
    [IO.File]::WriteAllText("$root/BuildManifest.json", ([ordered]@{
        identity = $identity
        fingerprint = $fingerprint
        provenance = $manifest
        notices = $notices
    } | ConvertTo-Json -Depth 8) + [Environment]::NewLine)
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
    Write-Host "Built $file with .NET $($runtimes['Microsoft.NETCore.App'])"
}
