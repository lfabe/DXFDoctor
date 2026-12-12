$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$target = Join-Path $PSScriptRoot 'dist/DXFDoctor'
dotnet publish Desktop -c Release -m:1 -r win-x64 --self-contained true -p:UseSharedCompilation=false -p:DebugType=None -o $target
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
dotnet publish Cli -c Release -m:1 -r win-x64 --self-contained true -p:UseSharedCompilation=false -p:DebugType=None -o $target
if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed' }

$config = Get-Content -LiteralPath "$target/DXFDoctor.runtimeconfig.json" -Raw | ConvertFrom-Json
$packages = Join-Path $HOME '.nuget/packages'
if ($env:NUGET_PACKAGES) { $packages = $env:NUGET_PACKAGES }
foreach ($framework in $config.runtimeOptions.includedFrameworks) {
    $name = $framework.name
    $package = Join-Path $packages "$name.runtime.win-x64/$($framework.version)"
    foreach ($file in Get-ChildItem -LiteralPath $package -File) {
        if ($file.BaseName -in 'LICENSE','THIRD-PARTY-NOTICES') {
            Copy-Item -LiteralPath $file.FullName -Destination "$target/$name-$($file.BaseName).txt"
        }
    }
}
Get-Content -LiteralPath README.md | Where-Object { $_ -notlike '![[]*' } | Set-Content -LiteralPath "$target/README.txt" -Encoding utf8
$version = [Reflection.AssemblyName]::GetAssemblyName("$target/DXFDoctor.dll").Version.ToString(3)
$archive = Join-Path $PSScriptRoot "dist/DXFDoctor-$version-win-x64.zip"
$files = Get-ChildItem -LiteralPath $target -Recurse -File
if ($files.Extension -contains '.pdb') { throw 'Unexpected debug symbols in dist/DXFDoctor. Use a clean publish folder.' }
Compress-Archive -LiteralPath $target -DestinationPath $archive -Force
$hash = Get-FileHash -LiteralPath $archive -Algorithm SHA256
"$($hash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($archive))" |
    Set-Content -LiteralPath "$PSScriptRoot/dist/SHA256SUMS.txt" -Encoding ascii
$hash
