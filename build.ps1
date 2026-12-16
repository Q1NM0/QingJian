param([string]$Test, [string]$Output, [switch]$Setup, [System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
    [ValidatePattern('\A[0-9a-fA-F]{40}\z')][string]$SigningThumbprint)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $windowsSigner=$null
    if ($Certificate -and $Certificate.Subject -ne $Certificate.Issuer) {throw 'Use -SigningThumbprint for a CA-issued certificate'}
    if ($PSBoundParameters.ContainsKey('SigningThumbprint')) {
        if ($Certificate -or $Test) {throw 'Use -SigningThumbprint only for a non-test build without -Certificate'}
        . .\WindowsSigning.ps1
        $windowsSigner=New-QingJianWindowsSigner $SigningThumbprint
    }
    if (![Environment]::Is64BitOperatingSystem) { $fx = "$env:windir\Microsoft.NET\Framework\v4.0.30319" }
    else { $fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319" }
    if (!(Test-Path -LiteralPath "$fx\csc.exe")) { throw 'Requires .NET Framework 4.8' }
    if (!(Test-Path -LiteralPath '.\build')) { New-Item -ItemType Directory -Path '.\build' | Out-Null }
    if ($Setup -and $Test) {throw 'Use -Setup or -Test separately'}
    function Set-QingJianSignature([string]$Path) {
        if ($windowsSigner) {
            Set-QingJianAuthenticode $Path $windowsSigner
        } elseif ($Certificate) {
            $result = Set-AuthenticodeSignature -LiteralPath (Resolve-Path -LiteralPath $Path).Path -Certificate $Certificate -HashAlgorithm SHA256 -IncludeChain Signer
            if ($result.SignerCertificate.Thumbprint -ne $Certificate.Thumbprint) {throw 'Missing Authenticode signature'}
            Write-Host "Signed $Path ($($result.Status))"
        }
    }
    $guide = (Get-ChildItem -LiteralPath . -Filter '*.txt' -File | Where-Object { $_.BaseName.Length -eq 4 } | Select-Object -First 1).Name
    if (!$guide) {throw 'Missing guide'}
    $flags = @('/nologo','/noconfig','/utf8output','/codepage:65001','/platform:anycpu','/optimize+','/warn:4','/resource:src\Main.xaml,Main.xaml','/win32manifest:app.manifest')
    foreach ($lib in 'System','System.Core','System.Xml','System.Xaml','System.Management','System.Windows.Forms','System.Drawing','System.Net.Http','Microsoft.CSharp','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework') {
        $flags += "/reference:$fx\$lib.dll"
    }
    foreach ($lib in 'System.Security','System.IO.Compression','System.IO.Compression.FileSystem') { $flags += "/reference:$fx\$lib.dll" }
    if (Test-Path -LiteralPath '.\QingJian.ico') { $flags += '/win32icon:QingJian.ico' }
    if ($Test) {
        $flags += '/target:exe',"/main:QingJian.$Test"
        if (!$Output) { $Output = "build\$Test.exe" }
    } else {
        $flags += '/target:winexe','/main:QingJian.Desktop'
        if (!$Output) { $Output = 'build\QingJian.exe' }
    }
    $flags += "/resource:$guide,Guide.txt", "/out:$Output", 'src\*.cs'
    if ($Test) { $flags += "tests\$Test.cs" }
    & "$fx\csc.exe" @flags
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    Write-Host "Built $Output"
    if (!$Test) { Set-QingJianSignature $Output }
    if ($Setup) {
        $installer = 'build\QingJianSetup.exe'
        & "$fx\csc.exe" /nologo /utf8output /codepage:65001 /target:winexe /platform:anycpu /optimize+ /win32manifest:app.manifest /win32icon:QingJian.ico /main:QingJianSetup.Program /reference:System.Security.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.dll /reference:Microsoft.CSharp.dll "/resource:$Output,QingJian.exe" "/resource:$guide,Guide.txt" "/out:$installer" setup\Setup.cs
        if ($LASTEXITCODE -ne 0) {throw 'Installer build failed'}
        Set-QingJianSignature $installer
        Write-Host "Built $installer"
    }
} finally { Pop-Location }
