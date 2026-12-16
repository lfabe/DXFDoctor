# Run on the disposable Windows build host, after Bench and Installer/Verify.ps1.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$zip = (Resolve-Path "dist/DXFDoctor-$version-win-x64.zip").Path
$temp = [IO.Directory]::CreateTempSubdirectory('DXF Doctor-').FullName
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $temp)
$folder = Join-Path $temp 'DXFDoctor'
$cli = Join-Path $folder 'DXFDoctor.Cli.exe'
$help = & $cli --help
if ($LASTEXITCODE -ne 0 -or $help[0] -cne "DXF Doctor $version") { throw 'Incorrect CLI version' }

$out = Join-Path $temp 'Проверка CLI'
& $cli artifacts/verified/Plate_checked.dxf --cut CUT --engrave MARK --out $out --export
if ($LASTEXITCODE -ne 0) { throw 'CLI export failed' }
$r = Get-Content "$out/summary.json" -Raw | ConvertFrom-Json
if ($r.Files -ne 1 -or $r.Skipped -ne 0 -or $r.Exported -ne 1 -or
    $r.Results[0].Status -ne 'Passed' -or
    [Math]::Abs($r.Results[0].CutLengthMm - 925.028696) -gt 0.000001 -or
    [Math]::Abs($r.Results[0].EngravingLengthMm - 37.735925) -gt 0.000001 -or
    !(Test-Path -LiteralPath "$out/summary.xlsx" -PathType Leaf) -or
    @(Get-ChildItem -LiteralPath "$out/DXF" -File -Filter '*.dxf').Count -ne 1) {
    throw 'Unexpected plate report or missing CLI outputs'
}

$app = Start-Process -FilePath "$folder/DXFDoctor.exe" -WorkingDirectory $folder -PassThru
try {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 250
        $app.Refresh()
        if ($app.HasExited) { throw "Desktop exited during startup: $($app.ExitCode)" }
        if ($timer.Elapsed.TotalSeconds -gt 30) { throw 'No desktop window after 30 seconds' }
    } until ($app.MainWindowHandle -ne 0 -and $app.MainWindowTitle -eq 'DXF Doctor')
    if (!$app.WaitForInputIdle(10000) -or !$app.CloseMainWindow() -or
        !$app.WaitForExit(10000) -or $app.ExitCode -ne 0) {
        throw 'Desktop did not respond or close normally'
    }
}
finally {
    if (!$app.HasExited) { $app.Kill() }
    $app.Dispose()
}
Write-Output "DXF Doctor $($version): portable CLI export and desktop startup/close OK."
