#requires -Version 7.4
# Assemble an isolated candidate without changing the recovery page or release inputs.
param([ValidateSet('win-x64','linux-x64','all')][string]$Target='all')
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    if ((git branch --show-current) -ne 'development-ui') { throw 'Expected development-ui.' }
    node frontend/scripts/baseline.mjs
    $revision=git rev-parse HEAD
    $root=New-Item -ItemType Directory -Path ('work/ui-'+[guid]::NewGuid().ToString('N').Substring(0,8))
    foreach ($file in git ls-files -- src packaging Build.ps1) {
        if ($file -eq 'src/index.html') { continue }
        $dest=Join-Path $root.FullName $file
        New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
        Copy-Item -LiteralPath $file -Destination $dest
        if ((Get-FileHash $file).Hash -ne (Get-FileHash $dest).Hash) { throw "Copy changed $file" }
    }
    Copy-Item -LiteralPath frontend/dist/index.html -Destination (Join-Path $root.FullName src/index.html)
    $hash=(Get-FileHash frontend/dist/index.html).Hash
    & (Join-Path $root.FullName Build.ps1) -Target $Target -SourceRevision $revision
    $manifests=@(Get-ChildItem (Join-Path $root.FullName work) -Recurse -Filter BuildManifest.json)
    $expected=if ($Target -eq 'all') { 2 } else { 1 }
    if ($manifests.Count -ne $expected) { throw 'Missing or duplicate build manifests.' }
    foreach ($manifest in $manifests) {
        $inputs=(Get-Content -Raw $manifest.FullName | ConvertFrom-Json).provenance.inputs
        $page=@($inputs | Where-Object path -EQ 'src/index.html')
        if ($page.Count -ne 1 -or $page[0].sha256 -ne $hash) { throw "Unexpected HTML in $manifest" }
    }
    node frontend/scripts/baseline.mjs
    Write-Host "Candidate directory $($root.FullName)"
} finally {
    Pop-Location
}
