[CmdletBinding()]
param(
    [switch]$WriteTest,
    [switch]$WmiOnly,
    [switch]$Simulate,
    [string]$OutDir = "",
    [int]$Samples = 15,
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProbeExe = Join-Path $Root 'bin\ThinkFan.Probe.exe'
$PawnIoSetup = Join-Path $Root 'redist\PawnIO_setup.exe'
$ExpectedPawnIoSha256 = '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032'

function Pause-IfNeeded {
    if (-not $NoPause) {
        Write-Host ""
        if ([Console]::IsInputRedirected) { [void][Console]::In.ReadLine() } else { Read-Host "Press Enter to close" | Out-Null }
    }
}

function Read-PromptLine([string]$Prompt) {
    if ([Console]::IsInputRedirected) {
        Write-Host "${Prompt}: " -NoNewline
        return [Console]::In.ReadLine()
    }
    return (Read-Host $Prompt)
}

try {
    if (-not [Environment]::Is64BitOperatingSystem) {
        throw "ThinkFan Probe requires 64-bit Windows."
    }
    if (-not (Test-Path -LiteralPath $ProbeExe)) {
        throw "Missing probe binary: $ProbeExe. Extract the full ZIP before running."
    }

    if ([string]::IsNullOrWhiteSpace($OutDir)) {
        $OutDir = Join-Path $Root 'reports'
    }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

    # Elevate automatically for live hardware probing (not needed for -WmiOnly or -Simulate).
    if (-not $WmiOnly -and -not $Simulate) {
        $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            Write-Host "Requesting administrator elevation for read-only EC access..." -ForegroundColor Cyan
            $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-OutDir', "`"$OutDir`"", '-Samples', "$Samples")
            if ($WriteTest) { $argList += '-WriteTest' }
            if ($NoPause) { $argList += '-NoPause' }
            $proc = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $argList -Verb RunAs -PassThru -Wait
            exit $proc.ExitCode
        }
    }

    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host " ThinkFan Hardware Discovery & Compatibility Probe (v0.4.1)" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host ""

    if (-not $WmiOnly -and -not $Simulate) {
        $competing = Get-Process -ErrorAction SilentlyContinue | Where-Object {
            $_.ProcessName -match '^(TPFanCtrl|TPFanControl|ThinkPadFanControl|FanControl|nbfc)'
        } | Select-Object -ExpandProperty ProcessName -Unique
        if ($competing) {
            Write-Host "WARNING: Competing fan control software detected: $($competing -join ', ')" -ForegroundColor Yellow
            Write-Host "Close it completely before running ThinkFan Probe (especially before any write test)." -ForegroundColor Yellow
            Write-Host ""
        }

        $pawnDll = Join-Path ${env:ProgramFiles} 'PawnIO\PawnIOLib.dll'
        $scOut = & sc.exe query PawnIO 2>$null
        $pawnSvcOk = ($LASTEXITCODE -eq 0)

        if (-not $pawnSvcOk -or -not (Test-Path -LiteralPath $pawnDll)) {
            Write-Host "PawnIO driver/library is not currently installed on this laptop." -ForegroundColor Yellow
            Write-Host "ThinkFan uses the official signed PawnIO driver (by namazso) to read EC registers."
            Write-Host ""
            $ans = Read-PromptLine "Install the bundled signed PawnIO driver now? [Y/N] (N = WMI-only report)"
            if ($ans -match '^(Y|YES)$') {
                if (-not (Test-Path -LiteralPath $PawnIoSetup)) {
                    throw "Bundled PawnIO_setup.exe not found at $PawnIoSetup"
                }
                $actualHash = (Get-FileHash -LiteralPath $PawnIoSetup -Algorithm SHA256).Hash.ToUpperInvariant()
                if ($actualHash -ne $ExpectedPawnIoSha256) {
                    throw "PawnIO_setup.exe SHA-256 mismatch ($actualHash != $ExpectedPawnIoSha256). Aborting."
                }
                $sig = Get-AuthenticodeSignature -LiteralPath $PawnIoSetup
                if ($sig.Status -ne 'Valid') {
                    throw "PawnIO_setup.exe signature check failed ($($sig.Status)). Aborting."
                }
                Write-Host "Installing signed PawnIO driver silently..." -ForegroundColor Cyan
                $p = Start-Process -FilePath $PawnIoSetup -ArgumentList '-install', '-silent' -Wait -PassThru
                if ($p.ExitCode -eq 3010) {
                    Write-Host "PawnIO installed, but Windows requested a reboot. Please reboot and run Run-Probe.cmd again." -ForegroundColor Yellow
                    Pause-IfNeeded
                    exit 3010
                }
                if ($p.ExitCode -ne 0) {
                    throw "PawnIO_setup.exe exited with code $($p.ExitCode)."
                }
                Write-Host "PawnIO installed successfully." -ForegroundColor Green
            }
            else {
                Write-Host "Continuing in WMI-only mode (no EC driver installed)." -ForegroundColor Yellow
                $WmiOnly = $true
            }
        }
    }

    $probeArgs = @('--out', $OutDir, '--samples', "$Samples")
    if ($WmiOnly) {
        $probeArgs += '--wmi-only'
    }
    elseif ($Simulate) {
        $probeArgs += '--simulate'
        $probeArgs += '--interval-ms'
        $probeArgs += '20'
    }

    Write-Host ""
    Write-Host "Step 1: Running read-only hardware & EC probe..." -ForegroundColor Cyan
    $roOutput = & $ProbeExe @probeArgs
    if ($LASTEXITCODE -ne 0) {
        throw "ThinkFan.Probe.exe failed with exit code $LASTEXITCODE."
    }
    $roOutput | ForEach-Object { Write-Host $_ }

    $jsonLine = ($roOutput | Where-Object { $_ -like 'JSON:*' } | Select-Object -Last 1)
    $mdLine = ($roOutput | Where-Object { $_ -like 'MD:*' } | Select-Object -Last 1)
    $zipLine = ($roOutput | Where-Object { $_ -like 'ZIP:*' } | Select-Object -Last 1)
    $jsonPath = if ($jsonLine) { $jsonLine.Substring(5).Trim() } else { $null }
    $mdPath = if ($mdLine) { $mdLine.Substring(5).Trim() } else { $null }
    $zipPath = if ($zipLine) { $zipLine.Substring(5).Trim() } else { $null }

    if (-not $WmiOnly -and $jsonPath -and (Test-Path -LiteralPath $jsonPath)) {
        $report = Get-Content -LiteralPath $jsonPath -Raw | ConvertFrom-Json
        $ecWorked = ($null -ne $report.Probe -and -not [string]::IsNullOrWhiteSpace($report.Probe.TransportWorked))
        $alwaysBios = ($ecWorked -and $report.Probe.Control.AlwaysBiosAuto)
        $maxTemp = ($report.Probe.SensorSummaries | Where-Object { $null -ne $_.MaxCelsius } | Measure-Object -Property MaxCelsius -Maximum).Maximum
        $hasCompeting = ($report.Environment.CompetingFanTools.Count -gt 0)

        if ($ecWorked -and $alwaysBios -and -not $hasCompeting -and ($null -ne $maxTemp -and $maxTemp -lt 75)) {
            Write-Host ""
            Write-Host "================ OPTIONAL WRITE VERIFICATION ================" -ForegroundColor Yellow
            Write-Host "Read-only EC probing succeeded (Transport: $($report.Probe.TransportWorked), max temp: $maxTemp C)."
            Write-Host ""
            Write-Host "DISCLAIMER & SAFETY NOTICE:" -ForegroundColor Yellow
            Write-Host " - This optional test briefly writes ONLY fan levels 2 and 5 to EC register 0x2F"
            Write-Host "   (5 seconds each), optionally reads Fan 2 via 0x31, and restores BIOS auto (0x80)."
            Write-Host " - It NEVER writes level 0 (fan off) or 0x40 (disengaged)."
            Write-Host " - It aborts immediately back to BIOS auto (0x80) if temperature reaches >= 80 C."
            Write-Host " - Only run this on an idle laptop while observing fan behaviour."
            Write-Host "=============================================================" -ForegroundColor Yellow
            Write-Host ""

            $confirm = Read-PromptLine "Type YES (all caps) to run the guarded write test, or press Enter to skip"
            if ($confirm -ceq 'YES') {
                Write-Host ""
                Write-Host "Step 2: Running guarded write verification..." -ForegroundColor Cyan
                $wtArgs = @('--out', $OutDir, '--samples', "$Samples", '--write-test', '--confirm-write-test')
                if ($Simulate) {
                    $wtArgs += '--simulate'
                    $wtArgs += '--interval-ms'
                    $wtArgs += '20'
                }
                $wtOutput = & $ProbeExe @wtArgs
                if ($LASTEXITCODE -ne 0) {
                    throw "ThinkFan.Probe.exe (--write-test) failed with exit code $LASTEXITCODE."
                }
                $wtOutput | ForEach-Object { Write-Host $_ }
                $mdLine = ($wtOutput | Where-Object { $_ -like 'MD:*' } | Select-Object -Last 1)
                $zipLine = ($wtOutput | Where-Object { $_ -like 'ZIP:*' } | Select-Object -Last 1)
                if ($mdLine) { $mdPath = $mdLine.Substring(5).Trim() }
                if ($zipLine) { $zipPath = $zipLine.Substring(5).Trim() }
            }
            else {
                Write-Host "Skipped write verification." -ForegroundColor Gray
            }
        }
        elseif ($WriteTest) {
            Write-Host ""
            Write-Host "Write test skipped because pre-flight conditions were not met (EC worked=$ecWorked, BIOS 0x80=$alwaysBios, maxTemp=$maxTemp C, competing=$hasCompeting)." -ForegroundColor Yellow
        }
    }

    Write-Host ""
    Write-Host "Done! Share your report on GitHub Issues:" -ForegroundColor Green
    if ($mdPath) { Write-Host "  Markdown summary (paste into issue): $mdPath" }
    if ($zipPath) { Write-Host "  Full ZIP archive (attach to issue):  $zipPath" }
    Pause-IfNeeded
    exit 0
}
catch {
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Pause-IfNeeded
    exit 1
}
