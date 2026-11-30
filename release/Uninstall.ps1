# Run in elevated Windows PowerShell after selecting BIOS and closing ThinkFan Desktop.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not [Environment]::Is64BitProcess) { throw 'This is 32-bit PowerShell. Open Windows PowerShell (not x86) and rerun Uninstall.ps1.' }
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'This PowerShell process is not elevated. Choose Run as administrator and rerun Uninstall.ps1.'
}
$pf = [Environment]::GetFolderPath('ProgramFiles')
$root = Join-Path $pf 'ThinkFan'
$image = '"' + (Join-Path $root 'ThinkFan.Service.exe') + '"'
$svc = Get-CimInstance Win32_Service -Filter "Name='ThinkFan'"
if ($svc -and ($svc.PathName -cne $image -or $svc.StartName -ne 'LocalSystem')) {
    throw 'Refusing to touch a service that is not this ThinkFan installation.'
}
if (Test-Path -LiteralPath $root) {
    foreach ($item in @((Get-Item -LiteralPath $pf), (Get-Item -LiteralPath $root))) {
        if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unexpected path: $($item.FullName)" }
    }
    $acl = Get-Acl -LiteralPath $root
    $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
    if (-not $acl.AreAccessRulesProtected -or $owner -notin 'S-1-5-18','S-1-5-32-544') { throw 'Refusing to remove an unrecognized install folder.' }
    if (Get-ChildItem -LiteralPath $root -Force | Where-Object { $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }) {
        throw 'Unexpected directory or link in the ThinkFan install folder; nothing was removed.'
    }
}
if (Get-Process -Name ThinkFan.Desktop -ErrorAction SilentlyContinue) { throw 'Close the ThinkFan window first.' }
if ($svc) {
    $controller = Get-Service 'ThinkFan'
    try {
        if ($controller.Status -ne 'Stopped') {
            Stop-Service -Name 'ThinkFan'
            $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
        }
    } finally { $controller.Dispose() }
    $svc = Get-CimInstance Win32_Service -Filter "Name='ThinkFan'"
    if (-not $svc -or $svc.State -ne 'Stopped' -or $svc.PathName -cne $image) { throw 'Service identity or stop state changed.' }
    $deleted = Invoke-CimMethod -InputObject $svc -MethodName Delete
    if ($deleted.ReturnValue -ne 0 -or (Get-CimInstance Win32_Service -Filter "Name='ThinkFan'")) {
        throw 'SCM has not removed ThinkFan yet. Close Services.msc if open and retry.'
    }
}
if (Test-Path -LiteralPath $root) {
    Get-ChildItem -LiteralPath $root -Force | Remove-Item -Force
    Remove-Item -LiteralPath $root
    if (Test-Path -LiteralPath $root) { throw 'Install folder still exists.' }
}
Write-Host 'ThinkFan removed. PawnIO and .NET were not changed.'
