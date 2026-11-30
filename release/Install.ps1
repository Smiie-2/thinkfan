# Run only on the supported laptop, from an elevated Windows PowerShell 5.1 (64-bit).
# This script never installs or modifies the PawnIO driver.
[CmdletBinding()]
param(
    [string] $PawnIoSource = (Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'PawnIO'),
    [string] $ClientAccount,
    [switch] $ReadOnly
)
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not [Environment]::Is64BitProcess) { throw 'This is 32-bit PowerShell. Open Windows PowerShell (not x86) and rerun Install.ps1.' }
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'This PowerShell process is not elevated. Choose Run as administrator and rerun Install.ps1.'
}
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Run this script in Windows PowerShell 5.1 (powershell.exe).' }
$pf = [Environment]::GetFolderPath('ProgramFiles')
$root = Join-Path $pf 'ThinkFan'
$svcName = 'ThinkFan'
$exe = Join-Path $root 'ThinkFan.Service.exe'
$image = '"' + $exe + '"'
if ((Get-CimInstance Win32_ComputerSystem).Model.Trim() -ine '21M7CTO1WW' -or
    (Get-CimInstance Win32_BIOS).SMBIOSBIOSVersion.Trim() -inotmatch '^R2JET48W\(1\.25 ?\)$') {
    throw 'Unsupported model/BIOS. Nothing was installed.'
}
if (Get-Service -Name $svcName -ErrorAction SilentlyContinue) { throw 'ThinkFan service already exists; uninstall the current release first.' }
if (Test-Path -LiteralPath $root) { throw "Install path already exists: $root. The installer will not reuse it." }
if ((Get-Item -LiteralPath $pf).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Program Files must not be a reparse point.' }
$dotnet = Join-Path $pf 'dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) { throw 'Install the machine-wide Microsoft .NET 10 Desktop Runtime (Windows x64) first.' }
$runtimes = @(& $dotnet --list-runtimes)
if ($LASTEXITCODE -ne 0 -or -not ($runtimes -match '^Microsoft.WindowsDesktop.App 10\.0\.\d+ \[')) {
    throw 'Install the machine-wide Microsoft .NET 10 Desktop Runtime (Windows x64) first.'
}
if (Get-Process -ErrorAction Stop | Where-Object { $_.Name -match '^(TPFanCtrl|TPFanControl|ThinkPadFanControl|FanControl$)' }) {
    throw 'Close TPFanControl/ThinkPadFanControl/FanControl completely (including its tray app or service) before installing.'
}
$sid = if ($ClientAccount) {
    $resolved = ([Security.Principal.NTAccount]::new($ClientAccount)).Translate([Security.Principal.SecurityIdentifier]).Value
    $accounts = @(Get-CimInstance Win32_UserAccount -Filter "SID='$resolved'")
    if ($accounts.Count -ne 1 -or $accounts[0].Disabled) { throw '-ClientAccount must resolve to an enabled Windows user, not a group.' }
    $resolved
} else { $identity.User.Value }
$payload = Join-Path $PSScriptRoot 'payload'
$dll = Join-Path $PawnIoSource 'PawnIOLib.dll'
$module = Join-Path $PawnIoSource 'LpcACPIEC.bin'
if (-not (Test-Path -LiteralPath $module -PathType Leaf)) { $module = Join-Path $PawnIoSource 'modules\LpcACPIEC.bin' }
foreach ($f in @($dll, $module)) {
    if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { throw "Missing $f. Supply -PawnIoSource pointing to your trusted PawnIO DLL and module files." }
    if ((Get-Item -LiteralPath $f).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing a reparse point: $f" }
}
if ((Get-FileHash -LiteralPath $module -Algorithm SHA256).Hash -ine 'c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906') {
    throw 'LpcACPIEC.bin does not match the pinned PawnIO.Modules v0.2.12 SHA-256.'
}
$dllHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
Write-Host "Staging your trusted PawnIOLib.dll (SHA256 $dllHash) and pinned LpcACPIEC.bin. No driver changes."
if (-not (Test-Path -LiteralPath (Join-Path $payload 'ThinkFan.Service.exe') -PathType Leaf) -or
    -not (Test-Path -LiteralPath (Join-Path $payload 'ThinkFan.App.exe') -PathType Leaf)) { throw 'Extract the complete release ZIP first.' }
# WinUI 3 dashboard prerequisite: the Windows App Runtime 1.8 x64 (framework-dependent build).
$runtime = @(Get-AppxPackage -AllUsers -Name 'Microsoft.WindowsAppRuntime.1.8' -ErrorAction SilentlyContinue | Where-Object { $_.Architecture -eq 'X64' })
if (-not $runtime) {
    throw 'Install the Windows App Runtime 1.8 (x64) first: https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe'
}

# Explicit DACL, applied at creation: inherited full control for SYSTEM/Admins, read/execute for Users.
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetSecurityDescriptorSddlForm('O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)')
[void][IO.Directory]::CreateDirectory($root, $acl)
function Copy-Bytes([string] $From, [string] $To) {
    $item = Get-Item -LiteralPath $From
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Not a regular file: $From" }
    [IO.File]::WriteAllBytes($To, [IO.File]::ReadAllBytes($item.FullName))
    $fileAcl = Get-Acl -LiteralPath $To
    $fileAcl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    Set-Acl -LiteralPath $To -AclObject $fileAcl
}
function Write-Config([string] $Name, [string] $Value) {
    $target = Join-Path $root $Name
    [IO.File]::WriteAllText($target, $Value, [Text.Encoding]::ASCII)
    $fileAcl = Get-Acl -LiteralPath $target
    $fileAcl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    Set-Acl -LiteralPath $target -AclObject $fileAcl
}
try {
    foreach ($file in (Get-ChildItem -LiteralPath $payload -Force)) {
        if ($file.Name -notmatch '^[A-Za-z0-9_.-]+$' -or $file.Name -in 'PawnIOLib.dll','LpcACPIEC.bin','client.sid','control.mode','Uninstall.ps1') {
            throw "Unexpected payload entry: $($file.Name)"
        }
        Copy-Bytes $file.FullName (Join-Path $root $file.Name)
    }
    Copy-Bytes $dll (Join-Path $root 'PawnIOLib.dll')
    Copy-Bytes $module (Join-Path $root 'LpcACPIEC.bin')
    if ((Get-FileHash -LiteralPath (Join-Path $root 'PawnIOLib.dll') -Algorithm SHA256).Hash -ine $dllHash) {
        throw 'PawnIOLib.dll changed while staging.'
    }
    if ((Get-FileHash -LiteralPath (Join-Path $root 'LpcACPIEC.bin') -Algorithm SHA256).Hash -ine 'c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906') {
        throw 'LpcACPIEC.bin changed while staging.'
    }
    Copy-Bytes (Join-Path $PSScriptRoot 'Uninstall.ps1') (Join-Path $root 'Uninstall.ps1')
    Write-Config 'client.sid' $sid
    $mode = if ($ReadOnly) { 'readonly' } else { 'live' }
    Write-Config 'control.mode' $mode
    New-Service -Name $svcName -DisplayName 'ThinkFan (ThinkPad E14 Gen 6)' -BinaryPathName $image -StartupType Manual | Out-Null
    $info = Get-CimInstance Win32_Service -Filter "Name='ThinkFan'"
    if ($info.PathName -cne $image -or $info.StartMode -ne 'Manual' -or $info.StartName -ne 'LocalSystem') {
        throw 'SCM path, startup mode or account did not match; service was not started.'
    }
    Start-Service -Name $svcName
    (Get-Service -Name $svcName).WaitForStatus('Running', [TimeSpan]::FromSeconds(15))
    $check = Start-Process -FilePath (Join-Path $root 'ThinkFan.App.exe') -ArgumentList '--check' -PassThru -Wait
    if ($check.ExitCode -ne 0 -or (Get-Service $svcName).Status -ne 'Running') {
        throw "Startup was not verified (IPC check exit $($check.ExitCode)); see Event Viewer > Windows Logs > Application."
    }
    Write-Host "Installed and verified: service running, live temperatures and BIOS control (0x80). Mode: $mode."
    Write-Host "Open unelevated: $root\ThinkFan.App.exe (allowed SID: $sid)."
} catch {
    $svc = Get-CimInstance Win32_Service -Filter "Name='ThinkFan'" -ErrorAction SilentlyContinue
    if ($svc -and $svc.PathName -ceq $image -and $svc.State -ne 'Stopped') {
        try {
            Stop-Service -Name $svcName
            (Get-Service -Name $svcName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(15))
        } catch { Write-Warning "Could not confirm graceful stop: $_" }
    }
    Write-Warning "Install did not complete. Review the error and run the release Uninstall.ps1 to remove staged files/service."
    throw
}
