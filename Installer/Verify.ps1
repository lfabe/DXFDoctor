param([string]$Wix = "artifacts/wix4/wix.exe")
# Read and extract the cabinet without invoking msiexec or changing the registry.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$target = (Resolve-Path 'dist/DXFDoctor').Path
$version = [Reflection.AssemblyName]::GetAssemblyName("$target/DXFDoctor.dll").Version.ToString(3)
$msi = "dist/DXFDoctor-$version-win-x64.msi"
# Read the compiled sequence, not a reconstructed MajorUpgrade element. Removal
# before InstallInitialize cannot be rolled back if the new install fails.
$engine = New-Object -ComObject WindowsInstaller.Installer
$db = $view = $property = $payloadRow = $null
try {
    $db = $engine.OpenDatabase((Resolve-Path -LiteralPath $msi).Path, 0)
    $view = $db.OpenView('SELECT `Action`, `Sequence` FROM `InstallExecuteSequence`')
    $view.Execute()
    $seq = @{}
    while ($null -ne ($row = $view.Fetch())) {
        $seq[$row.StringData(1)] = $row.IntegerData(2)
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($row)
    }
    $view.Close()
    if (!($seq.InstallInitialize -gt 0 -and
          $seq.InstallInitialize -lt $seq.RemoveExistingProducts -and
          $seq.RemoveExistingProducts -lt $seq.ProcessComponents)) {
        throw 'MSI must remove previous versions after InstallInitialize and before ProcessComponents.'
    }
    $property = $db.OpenView('SELECT `Value` FROM `Property` WHERE `Property` = ''DXFDoctorPayloadHash''')
    $property.Execute()
    $payloadRow = $property.Fetch()
    if ($null -eq $payloadRow -or $payloadRow.StringData(1) -ne (Get-FileHash "$target/DXFDoctor.payload").Hash) {
        throw 'MSI does not bind the published file inventory.'
    }
    $property.Close()
    Write-Output "MSI transaction: InstallInitialize $($seq.InstallInitialize), RemoveExistingProducts $($seq.RemoveExistingProducts), ProcessComponents $($seq.ProcessComponents)."
}
finally {
    foreach ($com in $payloadRow, $property, $view, $db, $engine) {
        if ($null -ne $com) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) }
    }
}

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

# Derive both names from the build, not from the untrusted list of checksums.
$archive = "dist/DXFDoctor-$version-win-x64.zip"
$expected = Get-FileHash -LiteralPath $archive,$msi -Algorithm SHA256 | ForEach-Object {
    '{0}  {1}' -f $_.Hash.ToLowerInvariant(), [IO.Path]::GetFileName($_.Path)
}
if (Compare-Object $expected @(Get-Content -LiteralPath dist/SHA256SUMS.txt) -CaseSensitive) {
    throw 'Expected exactly one matching SHA-256 digest for each of the MSI and ZIP.'
}

# A correct archive hash does not prove the portable files match the MSI.
$files = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($file in Get-ChildItem -LiteralPath $target -File -Recurse) {
    $name = [IO.Path]::GetRelativePath($target, $file.FullName).Replace('\', '/')
    $files.Add("DXFDoctor/$name", $file.FullName)
}
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $archive).Path)
try {
    foreach ($entry in $zip.Entries) {
        $name = $entry.FullName.Replace('\', '/')
        if (!$files.ContainsKey($name)) { throw "Unexpected or duplicate ZIP entry: $name" }
        $stream = $entry.Open()
        try { $stored = Get-FileHash -InputStream $stream -Algorithm SHA256 }
        finally { $stream.Dispose() }
        if ($stored.Hash -ne (Get-FileHash -LiteralPath $files[$name]).Hash) { throw "ZIP mismatch: $name" }
        [void]$files.Remove($name)
    }
    if ($files.Count) { throw "Missing ZIP entries: $($files.Count)" }
}
finally { $zip.Dispose() }
Write-Output "Verified $($seen.Count) files in MSI and ZIP, open command, per-user registration and release checksums."
