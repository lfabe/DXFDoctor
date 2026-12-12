param([string]$Wix = "artifacts/wix4/wix.exe")
# Read and extract the cabinet without invoking msiexec or changing the registry.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$target = (Resolve-Path 'dist/DXFDoctor').Path
$version = [Reflection.AssemblyName]::GetAssemblyName("$target/DXFDoctor.dll").Version.ToString(3)
$msi = "dist/DXFDoctor-$version-win-x64.msi"
$test = New-Item -ItemType Directory -Path ("artifacts/verify-" + [guid]::NewGuid().ToString('N'))
$xml = Join-Path $test.FullName 'Product.wxs'
$payload = Join-Path $test.FullName 'payload'
& $Wix msi decompile $msi -x $payload -out $xml
if ($LASTEXITCODE -ne 0) { throw 'Cannot read MSI' }
[xml]$doc = Get-Content -LiteralPath $xml -Raw
$package = $doc.Wix.Package
if ($package.Version -ne $version -or $package.Scope -ne 'perUser') { throw 'Unexpected MSI metadata' }
$values = $doc.GetElementsByTagName('RegistryValue')
if ($values | Where-Object { $_.Root -ne 'HKCU' -or $_.Key -match 'UserChoice|\\\.dxf$' }) { throw 'Unexpected registration' }
if (!($values | Where-Object { $_.Key -eq 'Software\Classes\.dxf\OpenWithProgids' -and $_.Name -eq 'DXFDoctor.Drawing' })) {
    throw 'Missing OpenWith registration'
}
if (!($values | Where-Object { $_.Key -eq 'Software\Classes\DXFDoctor.Drawing\shell\open\command' -and $_.Value -eq '"[INSTALLFOLDER]DXFDoctor.exe" "%1"' })) {
    throw 'Wrong open command'
}
$seen = @{}
foreach ($f in $doc.GetElementsByTagName('File')) {
    $dir = $f.ParentNode.ParentNode
    $relative = $f.GetAttribute('Name')
    if ($dir.Id -ne 'INSTALLFOLDER') { $relative = Join-Path $dir.GetAttribute('Name') $relative }
    if ($seen.ContainsKey($relative)) { throw "Duplicate $relative" }
    $seen[$relative] = $true
    $original = Get-FileHash -LiteralPath (Join-Path $target $relative)
    $stored = Get-FileHash -LiteralPath (Join-Path $payload 'File' $f.Id)
    if ($original.Hash -ne $stored.Hash) { throw "Mismatch in $relative" }
}
if ($seen.Count -ne (Get-ChildItem $target -Recurse -File).Count) { throw 'Incomplete cabinet' }
foreach ($line in Get-Content dist/SHA256SUMS.txt) {
    $hash, $name = $line -split '  '
    if ((Get-FileHash -LiteralPath (Join-Path 'dist' $name)).Hash -ne $hash) { throw "Invalid digest for $name" }
}
Write-Output "Verified $($seen.Count) files, open command, per-user registration and release checksums."
