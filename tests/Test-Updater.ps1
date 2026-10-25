# Runs only on a disposable runner: exercises real process exit, replacement, restart and setup.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or -not $env:RUNNER_TEMP) { throw 'Updater integration tests require a disposable GitHub runner.' }
$projectRoot = Split-Path -Parent $PSScriptRoot
$version = (Get-Content (Join-Path $projectRoot 'VERSION') -Raw).Trim()
$scratch = Join-Path $env:RUNNER_TEMP ('QuickLauncher-updater-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$baseline = Join-Path $scratch 'baseline'
$baselineInfo = Join-Path $scratch 'AssemblyInfo.cs'
$assemblyText = [IO.File]::ReadAllText((Join-Path $projectRoot 'src\AssemblyInfo.cs'))
[IO.File]::WriteAllText($baselineInfo, $assemblyText.Replace($version + '.0', '0.8.0.0'))
& (Join-Path $projectRoot 'build.ps1') -OutputDirectory $baseline -AssemblyInfo $baselineInfo
$packageRoot = Join-Path $projectRoot 'dist\release'
$newBinary = Join-Path $projectRoot 'dist\QuickLauncher.exe'
$expectedHash = (Get-FileHash $newBinary -Algorithm SHA256).Hash

function Invoke-Upgrade([bool]$Portable) {
    $edition = if ($Portable) { 'portable' } else { 'installed' }
    $target = Join-Path $scratch ($edition + ' 中文 space')
    New-Item -ItemType Directory -Path $target | Out-Null
    $setup = Join-Path $packageRoot "QuickLauncher-$version-windows-setup.exe"
    if (-not $Portable) {
        $installed = Start-Process $setup -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/DIR="' + $target + '"')) -WindowStyle Hidden -Wait -PassThru
        if ($installed.ExitCode -ne 0) { throw 'Initial installation failed' }
    }
    Copy-Item (Join-Path $baseline 'QuickLauncher.exe') (Join-Path $target 'QuickLauncher.exe') -Force
    Copy-Item (Join-Path $baseline 'QuickLauncher.exe.config') (Join-Path $target 'QuickLauncher.exe.config') -Force
    $configDir = Join-Path $env:LOCALAPPDATA 'QuickLauncher'
    New-Item -ItemType Directory -Path $configDir -Force | Out-Null
    if ($Portable) { [IO.File]::WriteAllText((Join-Path $target 'portable.flag'), '') }
    $config = Join-Path $configDir 'items.xml'
    # A nonexistent target would cause a dialog if --updated accidentally ran automatic startup.
    [IO.File]::WriteAllText($config, '<launcher autoOpen="true" language="en"><item path="Z:\missing-update-test.exe" /></launcher>')
    $originalConfig = (Get-FileHash $config -Algorithm SHA256).Hash
    $work = Join-Path ([IO.Path]::GetTempPath()) ('QuickLauncher-update-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    $helper = Join-Path $work 'UpdateHelper.exe'
    Copy-Item $newBinary $helper
    Copy-Item ($newBinary + '.config') ($helper + '.config')
    $packageName = if ($Portable) { "QuickLauncher-$version-windows-portable.zip" } else { "QuickLauncher-$version-windows-setup.exe" }
    $package = Join-Path $work $packageName
    Copy-Item (Join-Path $packageRoot $packageName) $package
    $oldProcess = Start-Process (Join-Path $target 'QuickLauncher.exe') -ArgumentList '--updated' -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 2
    $oldProcess.Refresh()
    if ($oldProcess.HasExited) { throw 'Baseline launcher did not remain running' }
    $plan = New-Object Xml.XmlDocument
    $root = $plan.CreateElement('update'); $plan.AppendChild($root) | Out-Null
    $values = @{
        target = $target; package = $package; hash = (Get-FileHash $package -Algorithm SHA256).Hash
        version = $version; portable = $Portable.ToString().ToLowerInvariant(); restart = 'true'; english = 'true'
        parent = $oldProcess.Id; started = $oldProcess.StartTime.ToUniversalTime().Ticks
    }
    foreach ($key in $values.Keys) { $root.SetAttribute($key, [string]$values[$key]) }
    $planPath = Join-Path $work 'update.xml'; $plan.Save($planPath)
    $helperProcess = Start-Process $helper -ArgumentList ('--apply-update "' + $planPath + '"') -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 1
    if ($helperProcess.HasExited) { throw 'Updater did not wait for old process' }
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $target 'QuickLauncher.exe')).FileVersion -ne '0.8.0.0') { throw 'Replaced a running launcher' }
    if (-not $oldProcess.CloseMainWindow() -or -not $oldProcess.WaitForExit(10000)) { throw 'Could not close baseline launcher' }
    if (-not $helperProcess.WaitForExit(60000) -or $helperProcess.ExitCode -ne 0) {
        if (Test-Path (Join-Path $work 'result.txt')) { Get-Content (Join-Path $work 'result.txt') }
        throw 'Updater helper failed'
    }
    if ((Get-FileHash (Join-Path $target 'QuickLauncher.exe') -Algorithm SHA256).Hash -ne $expectedHash) { throw 'Updated binary mismatch' }
    if ((Get-FileHash $config -Algorithm SHA256).Hash -ne $originalConfig) { throw 'Update changed user configuration' }
    $restarted = $null
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $restarted = Get-Process QuickLauncher -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $target 'QuickLauncher.exe') }
        if ($restarted -and $restarted.MainWindowHandle -ne 0) { break }
        Start-Sleep -Milliseconds 200
    }
    if (-not $restarted -or $restarted.MainWindowTitle -ne "Quick Launcher v$version") { throw 'New version did not restart with saved language and version' }
    if (-not $restarted.CloseMainWindow() -or -not $restarted.WaitForExit(10000)) { throw 'Restarted app did not close normally (possible startup error dialog)' }
    if (-not $Portable) {
        $uninstall = Start-Process (Join-Path $target 'unins000.exe') -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -Wait -PassThru
        if ($uninstall.ExitCode -ne 0 -or (Test-Path (Join-Path $target 'QuickLauncher.exe'))) { throw 'Upgraded app uninstall failed' }
        if ((Get-FileHash $config -Algorithm SHA256).Hash -ne $originalConfig) { throw 'Uninstall removed personal settings' }
    }
    Write-Output "PASS: $edition update from 0.8.0 to $version, wait for exit, restart, user settings and language preservation."
}
Invoke-Upgrade $true
Invoke-Upgrade $false

# Exercise the packaged portable executable's real startup and migration path.
$sharedConfig = Join-Path $env:LOCALAPPDATA 'QuickLauncher\items.xml'
$savedShared = [IO.File]::ReadAllBytes($sharedConfig)
$migrationTarget = Join-Path $scratch 'migration portable'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $packageRoot "QuickLauncher-$version-windows-portable.zip"), $migrationTarget)
$legacyDir = Join-Path $migrationTarget 'data'
New-Item -ItemType Directory -Path $legacyDir | Out-Null
$legacyConfig = Join-Path $legacyDir 'items.xml'
$legacyText = '<launcher autoOpen="true" language="en" advanced="true"><item path="Z:\missing-migration-test.exe" delay="10" /><plans selected="1"><plan name="Work" number="1"><item path="https://example.com/" delay="0" /></plan><plan name="Read" number="2"><item path="Z:\missing-migration-test.exe" delay="10" /></plan></plans></launcher>'
[IO.File]::WriteAllText($legacyConfig, $legacyText)
$legacyHash = (Get-FileHash -LiteralPath $legacyConfig -Algorithm SHA256).Hash
$migrationProcess = $null
try {
    Remove-Item -LiteralPath $sharedConfig
    $migrationProcess = Start-Process (Join-Path $migrationTarget 'QuickLauncher.exe') -ArgumentList '--updated' -WindowStyle Hidden -PassThru
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        Start-Sleep -Milliseconds 200
        $migrationProcess.Refresh()
        if ($migrationProcess.HasExited) { throw 'Portable migration exited unexpectedly' }
        if ($migrationProcess.MainWindowHandle -ne 0 -and (Test-Path -LiteralPath $sharedConfig)) { break }
    }
    if ($migrationProcess.MainWindowTitle -ne "Quick Launcher v$version") { throw 'Migrated language or version was not restored' }
    if ((Get-FileHash -LiteralPath $sharedConfig -Algorithm SHA256).Hash -ne $legacyHash) { throw 'Legacy plans or settings were not migrated intact' }
    if ((Get-FileHash -LiteralPath $legacyConfig -Algorithm SHA256).Hash -ne $legacyHash) { throw 'Legacy portable list was modified' }
    if (-not $migrationProcess.CloseMainWindow() -or -not $migrationProcess.WaitForExit(10000)) { throw 'Migrated launcher did not close normally' }
    $migrationProcess = $null
    [IO.File]::WriteAllBytes($sharedConfig, $savedShared)
    $migrationProcess = Start-Process (Join-Path $migrationTarget 'QuickLauncher.exe') -ArgumentList '--updated' -WindowStyle Hidden -PassThru
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        Start-Sleep -Milliseconds 200
        $migrationProcess.Refresh()
        if ($migrationProcess.HasExited) { throw 'Shared-storage portable launch exited unexpectedly' }
        if ($migrationProcess.MainWindowHandle -ne 0) { break }
    }
    if ($migrationProcess.MainWindowTitle -ne "Quick Launcher v$version") { throw 'Existing shared settings were not read' }
    if (-not $migrationProcess.CloseMainWindow() -or -not $migrationProcess.WaitForExit(10000)) { throw 'Shared-storage launcher did not close normally' }
    $migrationProcess = $null
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($sharedConfig)) -ne [Convert]::ToBase64String($savedShared)) { throw 'Old portable data overwrote the existing shared list' }
    Write-Output 'PASS: packaged portable legacy migration, all plans and settings retained, original preserved, existing shared list takes priority.'
}
finally {
    if ($migrationProcess -and -not $migrationProcess.HasExited) { $migrationProcess.Kill(); $migrationProcess.WaitForExit(10000) | Out-Null }
    [IO.File]::WriteAllBytes($sharedConfig, $savedShared)
}
