param([string]$Wix = "artifacts/wix4/wix.exe")
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if (!(Test-Path -LiteralPath $Wix)) {
    throw 'Install WiX first: dotnet tool install wix --tool-path artifacts/wix4 --version 4.0.6'
}
$target = (Resolve-Path 'dist/DXFDoctor').Path
$version = [Reflection.AssemblyName]::GetAssemblyName("$target/DXFDoctor.dll").Version.ToString(3)
$folder = New-Item -ItemType Directory -Force -Path artifacts/installer
$source = Join-Path $folder.FullName 'Files.wxs'
$msi = "dist/DXFDoctor-$version-win-x64.msi"
$wxs = [System.Collections.Generic.List[string]]::new()
$wxs.Add('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs"><Fragment>')
$groups = Get-ChildItem $target -Recurse -File | Group-Object DirectoryName
$components = @()
foreach ($group in $groups) {
    $sub = [IO.Path]::GetRelativePath($target, $group.Name)
    if ($sub.Contains('\')) { throw "Unexpected nested publish directory $sub" }
    $id = 'Payload_' + ($sub -replace '[^A-Za-z0-9]', '_')
    $components += $id
    $dir = 'INSTALLFOLDER'
    if ($sub -ne '.') {
        $dir = "Dir$id"
        $wxs.Add(('<DirectoryRef Id="INSTALLFOLDER"><Directory Id="{0}" Name="{1}"/></DirectoryRef>' -f $dir,$sub))
    }
    $key = [Text.Encoding]::UTF8.GetBytes("lfabe.DXFDoctor.win-x64.$id")
    $hash = [Security.Cryptography.SHA256]::HashData($key)
    $guid = [guid]::new([byte[]]$hash[0..15])
    $wxs.Add(('<Component Id="{0}" Directory="{1}" Guid="{2}">' -f $id,$dir,$guid))
    $wxs.Add(('<RegistryValue Root="HKCU" Key="Software\DXFDoctor\Installer" Name="{0}" Type="string" Value="[ProductVersion]" KeyPath="yes"/>' -f $id))
    $wxs.Add(('<RemoveFolder Id="Remove{0}" On="uninstall"/>' -f $id))
    foreach ($file in $group.Group) {
        $path = [Security.SecurityElement]::Escape($file.FullName)
        $wxs.Add(('<File Source="{0}"/>' -f $path))
    }
    $wxs.Add('</Component>')
}
$wxs.Add('<ComponentGroup Id="PublishFiles">')
foreach ($id in $components) { $wxs.Add(('<ComponentRef Id="{0}"/>' -f $id)) }
$wxs.Add('</ComponentGroup></Fragment></Wix>')
Set-Content -LiteralPath $source -Value $wxs -Encoding utf8
$digest = (Get-FileHash -LiteralPath "$target/DXFDoctor.payload" -Algorithm SHA256).Hash.ToLowerInvariant()
& $Wix build Installer/Doctor.wxs $source -arch x64 -d "Version=$version" -d "PayloadHash=$digest" -pdbtype none -out $msi
if ($LASTEXITCODE -ne 0) { throw 'MSI build failed' }
$archive = "dist/DXFDoctor-$version-win-x64.zip"
Get-FileHash -Algorithm SHA256 -LiteralPath $archive,$msi | ForEach-Object {
    '{0}  {1}' -f $_.Hash.ToLowerInvariant(),[IO.Path]::GetFileName($_.Path)
} | Set-Content -LiteralPath dist/SHA256SUMS.txt -Encoding ascii
Get-Content dist/SHA256SUMS.txt
