param([string]$DotNetRoot = "$env:ProgramFiles\dotnet")
$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $DotNetRoot 'dotnet.exe'
$env:DOTNET_ROOT = $DotNetRoot
$project = "$PSScriptRoot\src\PingDesk.csproj"
$package = "$PSScriptRoot\dist\PingDesk"
$app = "$package\App"
$runtime = "$app\Runtime"
if (Test-Path -LiteralPath $package) { throw 'Move the existing dist\PingDesk folder before rebuilding.' }
$components = @('host\fxr','shared\Microsoft.NETCore.App','shared\Microsoft.AspNetCore.App')
$versions = Get-ChildItem -Directory "$DotNetRoot\shared\Microsoft.NETCore.App" |
    Where-Object { $_.Name -match '^10\.0\.\d+$' -and [version]$_.Name -ge [version]'10.0.16' } |
    Sort-Object { [version]$_.Name } -Descending
$version = $versions | Where-Object {
    (Test-Path "$DotNetRoot\host\fxr\$($_.Name)\hostfxr.dll") -and
    (Test-Path "$DotNetRoot\shared\Microsoft.AspNetCore.App\$($_.Name)\Microsoft.AspNetCore.dll")
} | Select-Object -First 1 -ExpandProperty Name
if (!$version) { throw 'Install the x64 .NET 10 SDK with matching ASP.NET Core and .NET runtimes (10.0.16 or later).' }
& $dotnet restore $project --locked-mode
if ($LASTEXITCODE) { throw 'Restore failed.' }
& $dotnet publish $project --no-restore -c Release -o $app -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Publish failed.' }
Copy-Item "$PSScriptRoot\packaging\*" $package -Recurse -Force
New-Item -ItemType Directory -Path $runtime | Out-Null
foreach ($name in 'dotnet.exe','LICENSE.txt','ThirdPartyNotices.txt') {
    Copy-Item -LiteralPath "$DotNetRoot\$name" -Destination $runtime
}
foreach ($component in $components) {
    New-Item -ItemType Directory -Path "$runtime\$component" -Force | Out-Null
    Copy-Item -LiteralPath "$DotNetRoot\$component\$version" -Destination "$runtime\$component" -Recurse
}
Write-Host "Built $package using the bundled Windows x64 runtime $version."
