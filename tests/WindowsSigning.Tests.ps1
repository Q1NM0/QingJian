#requires -Version 7.0
# Local checks only. No signing key, timestamp request, signing operation or trust-store changes.
param([string]$SelfSignedSample)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
. (Join-Path $project 'WindowsSigning.ps1')
function Expect-QingJianRefusal([scriptblock]$Action,[string]$Reason) {
    try {& $Action}
    catch {
        if ($_.Exception.Message -notlike $Reason) {throw}
        return
    }
    throw "Expected refusal matching $Reason"
}
$tool=Get-QingJianSignTool
$thumb=(Get-AuthenticodeSignature -LiteralPath $tool).SignerCertificate.Thumbprint
Assert-QingJianAuthenticode $tool $thumb
Expect-QingJianRefusal {Assert-QingJianAuthenticode $tool ('0'*40)} 'Expected a trusted*'
Expect-QingJianRefusal {New-QingJianWindowsSigner 'invalid'} 'A 40-digit*'
Expect-QingJianRefusal {& (Join-Path $project 'publish.ps1') -SignFeed -SigningThumbprint ('0'*40)} 'No matching*'
Expect-QingJianRefusal {& (Join-Path $project 'build.ps1') -Test ChannelTests -SigningThumbprint ('0'*40)} 'Use -SigningThumbprint*'
if ($SelfSignedSample) {
    $sample=(Get-AuthenticodeSignature -LiteralPath $SelfSignedSample).SignerCertificate
    if (!$sample -or $sample.Subject -ne $sample.Issuer) {throw 'Expected self-signed sample'}
    Expect-QingJianRefusal {Assert-QingJianAuthenticode $SelfSignedSample $sample.Thumbprint} 'Expected a trusted*'
}
Write-Host 'Windows signing checks passed. No release created.'
