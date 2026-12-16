# Disposable GitHub Windows host only. Never install into a developer's profile.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (!$IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'The upgrade test requires a disposable GitHub-hosted Windows runner.'
}
Set-Location -LiteralPath (Split-Path $PSScriptRoot -Parent)
$local = [Environment]::GetFolderPath('LocalApplicationData')
$installed = Join-Path $local 'Programs/DXF Doctor'
$settings = Join-Path $local 'DXFDoctor'
$key = 'HKCU:\Software\DXFDoctor\Installer'
if ((Test-Path -LiteralPath $installed) -or (Test-Path -LiteralPath $settings) -or (Test-Path $key) -or
    (Get-Process DXFDoctor -ErrorAction SilentlyContinue)) {
    throw 'Refusing to modify an existing installation, settings folder or session.'
}

$work = (New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP "dxf-$([guid]::NewGuid().ToString('N'))")).FullName
$source = Join-Path $work 'source'
$fixture = Join-Path $source 'dist'
$dist = (Resolve-Path 'dist').Path
$current = [Reflection.AssemblyName]::GetAssemblyName("$dist/DXFDoctor/DXFDoctor.dll").Version.ToString(3)
$v = [version]$current
$next = "$($v.Major).$($v.Minor).$($v.Build + 1)"
$newMsi = "$fixture/DXFDoctor-$next-win-x64.msi"
$oldMsi = "$work/DXFDoctor-1.1.0-win-x64.msi"
$wix = (Resolve-Path 'artifacts/wix4/wix.exe').Path
$report = Join-Path $PWD 'artifacts/update-results.txt'

function Record([string]$message) {
    Write-Host $message
    Add-Content -LiteralPath $report -Value $message -Encoding utf8
}

function Invoke-Installer([ValidateSet('i','x')][string]$action, [string]$path) {
    # Windows Installer may accept / as an option separator, not a path
    # separator. Get-Item checks the file exists; GetFullPath canonicalizes it.
    $package = [IO.Path]::GetFullPath((Get-Item -LiteralPath $path).FullName)
    $log = [IO.Path]::GetFullPath((Join-Path $work "msi-$action.log"))
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path ([Environment]::SystemDirectory) 'msiexec.exe'))
    $start.WorkingDirectory = [IO.Path]::GetDirectoryName($package)
    $start.UseShellExecute = $false
    foreach ($argument in "/$action", $package, '/qn', '/norestart', '/L*v', $log) {
        $start.ArgumentList.Add($argument)
    }
    $p = [Diagnostics.Process]::Start($start)
    try {
        if (!$p.WaitForExit(120000)) { $p.Kill(); throw "msiexec /$action timed out: $package" }
        if ($p.ExitCode -ne 0) {
            if (Test-Path -LiteralPath $log -PathType Leaf) {
                Get-Content -LiteralPath $log -Tail 70 | ForEach-Object { Write-Host $_ }
            }
            else { Write-Host "Windows Installer did not create $log" }
            throw "msiexec /$action $package exited $($p.ExitCode)"
        }
    }
    finally { $p.Dispose() }
}

function Assert-Installed($version) {
    $exe = Join-Path $installed 'DXFDoctor.exe'
    $cmd = (Get-Item -LiteralPath 'HKCU:\Software\Classes\DXFDoctor.Drawing\shell\open\command').GetValue('')
    if ((Get-ItemPropertyValue $key 'Payload__') -ne $version -or $cmd -ne "`"$exe`" `"%1`"" -or
        [Reflection.AssemblyName]::GetAssemblyName("$installed/DXFDoctor.dll").Version.ToString(3) -ne $version) {
        throw "Missing or inconsistent per-user installation of $version"
    }
}

function Assert-Profile {
    if ((Get-FileHash "$settings/laser.json").Hash -ne $laser -or
        (Get-FileHash "$settings/indicators.json").Hash -ne $digits) {
        throw 'User laser profile or precision preferences were modified'
    }
}

function Snapshot($folder) {
    Get-ChildItem -LiteralPath $folder -Force -File -Recurse | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName).Hash, [IO.Path]::GetRelativePath($folder, $_.FullName)
    }
}

function Assert-Snapshot($folder, $expected) {
    $diff = Compare-Object $expected @(Snapshot $folder) -CaseSensitive
    if ($diff) { throw "Unexpected content in $folder : $($diff | Select-Object -First 5 | Out-String)" }
}

function Invoke-Update($folder, $scenario) {
    $receipt = Join-Path $work "$scenario.json"
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $folder 'DXFDoctor.exe'))
    $start.WorkingDirectory = $folder
    $start.UseShellExecute = $false
    $start.Environment['DOTNET_STARTUP_HOOKS'] = $hook
    $start.Environment['DXF_TEST_FIXTURE'] = $fixture
    $start.Environment['DXF_TEST_RECEIPT'] = $receipt
    $start.Environment['DXF_TEST_CASE'] = $scenario
    $parent = [Diagnostics.Process]::Start($start)
    try {
        if (!$parent.WaitForExit(90000)) { $parent.Kill(); throw "Handoff timed out: $scenario" }
        if (!(Test-Path -LiteralPath $receipt)) { throw "$scenario had no handoff receipt (exit $($parent.ExitCode))" }
        $text = Get-Content -LiteralPath $receipt -Raw
        if ($parent.ExitCode -ne 0) { throw "Handoff failed: $scenario : $text" }
    }
    finally { $parent.Dispose() }

    $result = $text | ConvertFrom-Json
    if ($result.current -ne $current -or $result.next -ne $next) { throw 'Wrong update version' }
    if ($scenario -in 'cancel','tamper') {
        if (!$result.refused -or (Test-Path -LiteralPath $result.package) -or
            (Get-Process DXFDoctor -ErrorAction SilentlyContinue)) { throw "Failed refusal: $scenario" }
        Assert-Snapshot $folder $published
        Assert-Profile
        Record "$scenario refused; original installation and settings unchanged, staged package removed."
        return
    }

    $id = Split-Path -Leaf (Split-Path $result.package -Parent)
    $target = if ($scenario -eq 'side') { Join-Path $settings "Portable/DXFDoctor-$next-$id" } else { $folder }
    if ($result.refused -or $id -cnotmatch '^[a-f0-9]{32}$' -or
        [IO.Path]::TrimEndingDirectorySeparator($result.destination) -ne $target) { throw "Bad handoff: $text" }

    # Do not start the new application ourselves. It must be opened by the helper.
    $deadline = [datetime]::UtcNow.AddSeconds(90)
    $exe = Join-Path $target 'DXFDoctor.exe'
    do {
        Start-Sleep -Milliseconds 250
        $app = Get-Process DXFDoctor -ErrorAction SilentlyContinue | Where-Object {
            $_.Path -eq $exe -and $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -eq 'DXF Doctor'
        }
        if ([datetime]::UtcNow -gt $deadline) { throw "No successful restart: $scenario ($exe)" }
    } until ($app)
    try {
        [void]$app.Handle # Keep a process handle through exit, even if the WPF window closes immediately.
        if (!$app.WaitForInputIdle(10000)) { throw 'Updated WPF window was not responsive' }
        # Keep WPF alive through helper acknowledgement and the new app's deferred cleanup.
        $deadline = [datetime]::UtcNow.AddSeconds(45)
        $stage = Split-Path -Parent $result.package
        while (Test-Path -LiteralPath $stage) {
            if ($app.HasExited) { throw "Updated $scenario process exited prematurely" }
            if ([datetime]::UtcNow -gt $deadline) { throw "Staged update was not removed: $stage" }
            Start-Sleep -Milliseconds 250
        }
        if (!$app.CloseMainWindow() -or !$app.WaitForExit(15000) -or $app.ExitCode -ne 0) {
            throw "Updated app did not close cleanly: $scenario"
        }
    }
    finally {
        if (!$app.HasExited) { $app.Kill() }
        $app.Dispose()
    }
    Assert-Snapshot $target $future
    Assert-Profile
    if ($scenario -eq 'portable') { Assert-Snapshot "$folder.backup-$id" $published }
    if ($scenario -eq 'side') { Assert-Snapshot $folder $personal }
    if ($scenario -eq 'msi') { Assert-Installed $next }
    Record "$scenario $current -> $next : verified $($future.Count) files, relaunch and profile preservation."
}

$uninstall = $null
try {
    # No interim release and no edits to dist/. Build an isolated next patch
    # from the exact checkout and run the same independent package checks.
    dotnet build tools/UpdateAcceptance -c Release -m:1
    if ($LASTEXITCODE) { throw 'Failed to build the updater acceptance driver' }
    $hook = (Resolve-Path 'tools/UpdateAcceptance/bin/Release/net10.0-windows/UpdateAcceptance.dll').Path
    git archive HEAD --format=zip --output="$work/src.zip"
    if ($LASTEXITCODE) { throw 'Cannot create isolated source snapshot' }
    [IO.Compression.ZipFile]::ExtractToDirectory("$work/src.zip", $source)
    $props = [xml](Get-Content "$source/Directory.Build.props" -Raw)
    $props.Project.PropertyGroup.Version = $next
    $props.Save("$source/Directory.Build.props")
    Push-Location $source
    try {
        ./package.ps1
        ./Installer/Build.ps1 -Wix $wix
        ./Installer/Verify.ps1 -Wix $wix
    }
    finally { Pop-Location }
    $published = @(Snapshot "$dist/DXFDoctor")
    $future = @(Snapshot "$fixture/DXFDoctor")
    Invoke-WebRequest -Uri 'https://github.com/lfabe/DXFDoctor/releases/download/v1.1.0/DXFDoctor-1.1.0-win-x64.msi' -OutFile $oldMsi -MaximumRetryCount 2
    if ((Get-FileHash $oldMsi).Hash -ne '0a7f5db636da042516a0b77ceca1a363317abdb57100f2461ab1eab9ea536697') {
        throw 'Published v1.1.0 MSI digest mismatch.'
    }
    Invoke-Installer i $oldMsi
    $uninstall = $oldMsi
    Assert-Installed '1.1.0'
    [void][IO.Directory]::CreateDirectory($settings)
    Set-Content "$settings/laser.json" '{"Layers":{},"Gap":0.137,"Budget":0.042}' -NoNewline
    Set-Content "$settings/indicators.json" '{"Digits":5}' -NoNewline
    $laser = (Get-FileHash "$settings/laser.json").Hash
    $digits = (Get-FileHash "$settings/indicators.json").Hash

    # 1.1.0 lacks in-app installation; this first upgrade is a normal MSI.
    $candidate = "$dist/DXFDoctor-$current-win-x64.msi"
    Invoke-Installer i $candidate
    $uninstall = $candidate
    Assert-Installed $current
    Assert-Snapshot $installed $published
    Assert-Profile
    Record "Published 1.1.0 -> $current MSI : verified installation, registration and unchanged settings."
    Invoke-Update $installed 'msi'
    $uninstall = $newMsi

    # Leave MSI registered to ensure a portable copy cannot upgrade it by mistake.
    foreach ($mode in 'portable','side') {
        $parentDir = Join-Path $work "Чертежи $mode"
        [IO.Compression.ZipFile]::ExtractToDirectory("$dist/DXFDoctor-$current-win-x64.zip", $parentDir)
        $folder = Join-Path $parentDir 'DXFDoctor'
        if ($mode -eq 'portable') {
            Invoke-Update $folder 'cancel'
            Invoke-Update $folder 'tamper'
        }
        else {
            Set-Content "$folder/Мой проект.dxf" 'keep this file'
            Add-Content "$folder/Plate.dxf" 'preserve local changes'
            Set-Content "$folder/obsolete.dll" 'old file, must not follow the application'
            $personal = @(Snapshot $folder)
        }
        Invoke-Update $folder $mode
        Assert-Installed $next
    }
    Invoke-Installer x $uninstall
    $uninstall = $null
    $remaining = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    $command = Get-Item -LiteralPath 'HKCU:\Software\Classes\DXFDoctor.Drawing\shell\open\command' -ErrorAction SilentlyContinue
    if ((Test-Path "$installed/DXFDoctor.exe") -or $remaining.Payload__ -or ($command -and $command.GetValue(''))) {
        throw 'MSI uninstall did not remove registration or EXE.'
    }
    Assert-Profile
    Record 'Uninstall removed program but kept both user preferences files.'
}
finally {
    if ($uninstall) {
        # The helper can already have changed the registered version before a
        # failed restart assertion. Preserve the original failure for diagnosis.
        try {
            $registration = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
            if ($registration.Payload__ -eq $next) { $uninstall = $newMsi }
            Invoke-Installer x $uninstall
        }
        catch { Write-Warning "Failed to uninstall test product: $_" }
    }
    if (Test-Path -LiteralPath $settings) { Remove-Item -LiteralPath $settings -Recurse -Force }
    Remove-Item -LiteralPath $work -Recurse -Force
}
