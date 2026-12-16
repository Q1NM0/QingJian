#requires -Version 7.0
param([ValidatePattern('\A[0-9a-fA-F]{40}\z')][string]$SigningThumbprint)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'WindowsSigning.ps1')
$tool=Get-QingJianSignTool
Write-Host "已核验微软 SignTool    $tool"
if ($PSBoundParameters.ContainsKey('SigningThumbprint')) {
    $selection=New-QingJianWindowsSigner $SigningThumbprint
    Write-Host "已在 $($selection.Scope) 证书库中确认指定证书和信任链。正式签名时仍需密钥授权和时间戳服务。"
    return
}
$candidates=@(Get-QingJianWindowsSigners)
if (!$candidates.Count) {
    Write-Host '尚未找到有效期内且关联私钥的非自签名代码签名证书。正式签名尚未就绪。'
    return
}
foreach ($entry in $candidates) {
    [pscustomobject]@{
        Publisher=$entry.Certificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
        Store=$entry.Scope
        Expires=$entry.Certificate.NotAfter
        Thumbprint=$entry.Thumbprint
        TrustedOnThisDevice=$entry.Certificate.Verify()
    }
}
Write-Host '请核对发布者。证书指纹是公开标识，不需要导出私钥或在命令中输入 PIN。'
