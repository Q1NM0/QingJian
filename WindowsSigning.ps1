# Windows Authenticode and QingJian feed signatures use independent keys.
# Only public certificate identifiers are passed to SignTool.
function Get-QingJianSignTool {
    $candidates = @((Join-Path $PSScriptRoot 'tools\signtool\x64\signtool.exe'))
    $sdkRoot = [Environment]::GetFolderPath('ProgramFilesX86')
    if ($sdkRoot) {
        $sdk = Join-Path $sdkRoot 'Windows Kits\10\bin'
        if (Test-Path -LiteralPath $sdk) {
            $candidates += Get-ChildItem -LiteralPath $sdk -Directory |
                Where-Object Name -Match '^\d+\.\d+\.\d+\.\d+$' |
                Sort-Object { [version]$_.Name } -Descending |
                ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' }
        }
    }
    foreach ($file in $candidates) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) {continue}
        $sig = Get-AuthenticodeSignature -LiteralPath $file
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)' -or
            [Diagnostics.FileVersionInfo]::GetVersionInfo($file).OriginalFilename -ne 'signtool.exe') {
            throw "SignTool did not pass Microsoft publisher verification: $file"
        }
        return $file
    }
    throw 'Microsoft SignTool not found. Install Windows SDK Signing Tools on the x64 build machine.'
}

function Get-QingJianWindowsSigners {
    foreach ($scope in 'CurrentUser','LocalMachine') {
        foreach ($cert in Get-ChildItem -LiteralPath "Cert:\$scope\My" -CodeSigningCert -ErrorAction Stop) {
            $now = Get-Date
            if (!$cert.HasPrivateKey -or $cert.NotBefore -gt $now -or $cert.NotAfter -le $now -or
                $cert.Subject -eq $cert.Issuer -or '1.3.6.1.5.5.7.3.3' -notin $cert.EnhancedKeyUsageList.ObjectId) {continue}
            [pscustomobject]@{Scope=$scope; Certificate=$cert; Thumbprint=$cert.Thumbprint}
        }
    }
}

function New-QingJianWindowsSigner([string]$Thumbprint) {
    if ($Thumbprint -notmatch '\A[A-Fa-f0-9]{40}\z') {throw 'A 40-digit Windows certificate thumbprint is required.'}
    $selected = Get-QingJianWindowsSigners | Where-Object Thumbprint -EQ $Thumbprint | Select-Object -First 1
    if (!$selected) {throw 'No matching in-date, non-self-issued code signing certificate with private key in the Windows My stores.'}
    if (!$selected.Certificate.Verify()) {throw 'Windows could not verify the selected signing certificate chain.'}
    [pscustomobject]@{Tool=Get-QingJianSignTool; Thumbprint=$selected.Thumbprint; Scope=$selected.Scope}
}

function Assert-QingJianAuthenticode([string]$Path, [string]$Thumbprint) {
    $file = (Resolve-Path -LiteralPath $Path -ErrorAction Stop).Path
    $sig = Get-AuthenticodeSignature -LiteralPath $file -ErrorAction Stop
    if ($sig.Status -ne 'Valid' -or $sig.SignatureType -ne 'Authenticode' -or !$sig.SignerCertificate -or
        $sig.SignerCertificate.Subject -eq $sig.SignerCertificate.Issuer -or
        $sig.SignerCertificate.Thumbprint -ne $Thumbprint -or !$sig.TimeStamperCertificate) {
        throw "Expected a trusted, timestamped Authenticode signature by the selected publisher: $file"
    }
    $tool = Get-QingJianSignTool
    & $tool verify /pa /all /tw /q $file | Out-Host
    if ($LASTEXITCODE -ne 0) {throw "SignTool verification failed or warned: $file"}
}

function Set-QingJianAuthenticode([string]$Path, $Signer) {
    $file = (Resolve-Path -LiteralPath $Path -ErrorAction Stop).Path
    # /sha1 selects the certificate by thumbprint. Both message digests use SHA-256.
    $options = @('sign','/s','My','/sha1',$Signer.Thumbprint,'/fd','SHA256',
        '/tr','http://timestamp.digicert.com','/td','SHA256','/d','QingJian')
    if ($Signer.Scope -eq 'LocalMachine') {$options += '/sm'}
    & $Signer.Tool @options $file | Out-Host
    if ($LASTEXITCODE -ne 0) {throw "SignTool signing or timestamping failed: $file"}
    Assert-QingJianAuthenticode $file $Signer.Thumbprint
}
