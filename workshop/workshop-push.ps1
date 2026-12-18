param(
    [Parameter(Mandatory=$true)][string]$Vdf,
    [string]$GuardCode,
    [switch]$Force,
    [switch]$GuardsOnly
)
# Per-repo Workshop push shell for sts2-moddeptree (forwards to controlled entry).
# ASCII only, PowerShell 5.1 compatible.

$TargetVdf  = "G:\omp works\Sts\sts2-moddeptree\workshop\workshop_upload.vdf"
$OnlyTarget = "ModDepTree"
$Entry      = "G:\omp works\.tooling\workshop-push-all.ps1"

$given = $Vdf
$expected = $TargetVdf
try { $given = [System.IO.Path]::GetFullPath($Vdf) } catch { }
try { $expected = [System.IO.Path]::GetFullPath($TargetVdf) } catch { }
if (-not $given.Equals($expected, [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Output "REFUSING TO PUSH: -Vdf is not this repo's VDF."
    Write-Output ("  given    : {0}" -f $Vdf)
    Write-Output ("  expected : {0}" -f $TargetVdf)
    exit 11
}

if (-not (Test-Path $Entry)) {
    Write-Output ("FATAL: controlled entry not found at {0} - refusing to push unguarded." -f $Entry)
    exit 12
}

$fwd = @("-Only", $OnlyTarget)
if ($GuardCode) { $fwd += @("--2FACode", $GuardCode) }
if ($Force) { $fwd += "-Force" }
if ($GuardsOnly) { $fwd += "-GuardsOnly" }

Write-Output ("Forwarding to controlled entry: {0} -Only {1}" -f $Entry, $OnlyTarget)
& $Entry @fwd
exit $LASTEXITCODE
