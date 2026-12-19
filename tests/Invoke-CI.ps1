#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('All', 'Build', 'Test')]
    [string]$Stage = 'All'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root 'build'
$logRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { Join-Path $root 'artifacts' }
$logs = Join-Path $logRoot 'qingjian-ci-logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$summary = Join-Path $logs 'summary.log'
# A separate Test step on Actions appends to the preceding Build step.
if ($Stage -ne 'Test' -or -not $env:RUNNER_TEMP) {
    Set-Content -LiteralPath $summary -Value '' -NoNewline -Encoding utf8
}

# Opt in only after reviewing the entry point. Never forward arbitrary CLI flags.
$tests = [ordered]@{
    FeedSignatureTests    = @()
    ChannelTests          = @()
    MaintenanceTests      = @()
    UpdateBundleTests     = @()
    FileScannerTests      = @()
    ScanReviewTests       = @()
    KeyUsageInventoryTests = @()
    EmptyKeyReceiptTests   = @()
    EmptyKeyUsageTests     = @()
    HistoryProbeTests      = @()
    PastInstallTests       = @()
    DeletedKeyIndexTests   = @()
    EmbeddedBrowserTests   = @()
    RemovalReviewTests     = @()
    RegistryOriginTests    = @()
    RegistryTraceTests     = @()
    AppCacheScannerTests  = @()
    DriveJunkScannerTests = @()
    FolderScannerTests    = @()
    ReportTests           = @()
    VaultTests            = @()
    StoragePlusTests      = @('--data-only') # The default also opens WPF windows.
    ServiceTests          = @()
    HardwareTests         = @()
    HealthEventsTests     = @() # Synthetic log entries only.
    UpgradeTests          = @()
    DriverInventoryTests  = @()
    DriverReportTests     = @()
    DriverSearchTests     = @()
    DriverPolicyTests     = @()
    DriverInstallerTests  = @() # In-memory installer, no Windows Update session.
}

function Write-Status([string]$Message) {
    Write-Host $Message
    Add-Content -LiteralPath $summary -Value $Message -Encoding utf8
}

function Invoke-CheckedProcess {
    param(
        [string]$Label, [string]$Command, [string]$Directory,
        [string[]]$Arguments, [string[]]$ExpectedFiles = @()
    )

    $stdout = Join-Path $logs "$Label.stdout.log"
    $stderr = Join-Path $logs "$Label.stderr.log"
    $options = @{
        FilePath = $Command
        WorkingDirectory = $Directory
        RedirectStandardOutput = $stdout
        RedirectStandardError = $stderr
        NoNewWindow = $true
        PassThru = $true
    }
    if ($Arguments.Count) { $options.ArgumentList = $Arguments }

    Write-Status "START $Label"
    $child = $null
    try {
        $child = Start-Process @options
        if (-not $child.WaitForExit(120000)) {
            $child.Kill($true)
            $null = $child.WaitForExit(5000)
            throw 'Timed out after 120 seconds'
        }
        $child.WaitForExit() # Drain both redirected streams.
        if ($child.ExitCode -ne 0) { throw "Exit code $($child.ExitCode)" }
        foreach ($file in $ExpectedFiles) {
            if (-not (Test-Path -LiteralPath (Join-Path $build $file) -PathType Leaf)) {
                throw "Missing build output: $file"
            }
        }
    } catch {
        Write-Status "FAIL  $Label - $($_.Exception.Message)"
        throw
    } finally {
        if ($child) { $child.Dispose() }
        foreach ($stream in $stdout, $stderr) {
            if (Test-Path -LiteralPath $stream) {
                Get-Content -LiteralPath $stream | ForEach-Object { Write-Host "  | $_" }
            }
        }
    }
    Write-Status "PASS  $Label"
}

# Separate pwsh processes keep compiler exit codes and timeouts independent.
$pwsh = [Environment]::ProcessPath
$compile = @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', './build.ps1')
if ($Stage -ne 'Test') {
    Invoke-CheckedProcess -Label 'build-app' -Command $pwsh -Directory $root `
        -Arguments ($compile + '-Setup') -ExpectedFiles @('QingJian.exe', 'QingJianSetup.exe')
}

if ($Stage -ne 'Build') {
    $failed = @()
    foreach ($name in $tests.Keys) {
        try {
            Invoke-CheckedProcess -Label "build-$name" -Command $pwsh -Directory $root `
                -Arguments ($compile + @('-Test', $name)) -ExpectedFiles "$name.exe"
            Invoke-CheckedProcess -Label "run-$name" -Command (Join-Path $build "$name.exe") `
                -Directory $build -Arguments $tests[$name]
        } catch {
            $failed += $name
        }
    }
    Write-Status "Passed $($tests.Count - $failed.Count) of $($tests.Count) offline test suites."
    if ($failed.Count) { throw "Failed suites: $($failed -join ', ')" }
}
