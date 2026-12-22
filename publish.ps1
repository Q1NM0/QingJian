param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
    [ValidatePattern('\A[0-9a-fA-F]{40}\z')][string]$SigningThumbprint,
    [switch]$SignFeed, [switch]$InitializeFeedKey,
    [string]$RuleSet,[string]$RulesPage)
$ErrorActionPreference='Stop'

# The feed key is independent from the optional Windows Authenticode certificate.
# Never regenerate it when a build runs under a different Windows account.
function Get-QingJianFeedSignature([string[]]$Fields, [switch]$Initialize,[switch]$Rules) {
    $local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if (!$local -or ![IO.Path]::IsPathRooted($local) -or ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($local))).DriveType -ne 'Fixed') {
        throw 'A local Windows profile on a fixed drive is required'
    }
    $dir=Join-Path $local 'QingJianPublisher'
    $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\QingJian',$false)
    if ($key) {
        try {$custom=$key.GetValue('PublisherDirectory',$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)}
        finally {$key.Dispose()}
        if ($null -ne $custom) {
            if ($custom -isnot [string] -or $custom -notmatch '^[A-Za-z]:\\[^:]+' -or
                [IO.Path]::GetFullPath($custom) -ne $custom -or ([IO.DriveInfo]::new($custom.Substring(0,3))).DriveType -ne 'Fixed' -or
                ![IO.Directory]::Exists($custom)) {throw 'Configured publisher directory unavailable. Preserve the existing signing key.'}
            $dir=$custom
            $acl=Get-Acl -LiteralPath $dir
            $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
            if (!$acl.AreAccessRulesProtected -or !$sid.Equals($acl.GetOwner([Security.Principal.SecurityIdentifier])) -or
                ($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) | Where-Object {
                    $_.AccessControlType -eq 'Allow' -and !$sid.Equals($_.IdentityReference)
                })) {throw 'The publisher directory must be private to the current Windows account.'}
        }
    }
    $path=Join-Path $dir 'feed-v1.dpapi'
    for ($parent=[IO.DirectoryInfo]::new($dir); $parent; $parent=$parent.Parent) {
        if ($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Publisher directory must not contain links'
        }
    }
    if ($Initialize -and [IO.File]::Exists($path)) {throw 'An update key already exists. It will not be replaced.'}
    if (!$Initialize -and ![IO.File]::Exists($path)) {throw 'Use the original Windows publisher account and key to sign updates'}

    $params=[Security.Cryptography.CspParameters]::new(24)
    $params.Flags=[Security.Cryptography.CspProviderFlags]::CreateEphemeralKey -bor [Security.Cryptography.CspProviderFlags]::NoPrompt
    $rsa=[Security.Cryptography.RSACryptoServiceProvider]::new(3072,$params)
    $scope=[Security.Cryptography.DataProtectionScope]::CurrentUser
    $entropy=[Text.Encoding]::ASCII.GetBytes('QingJian.FeedKey.v1')
    $clear=$null
    try {
        $rsa.PersistKeyInCsp=$false
        if ($Initialize) {
            $null=[IO.Directory]::CreateDirectory($dir)
            $clear=$rsa.ExportCspBlob($true)
            $encrypted=[Security.Cryptography.ProtectedData]::Protect($clear,$entropy,$scope)
            $stream=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
            try {$stream.Write($encrypted,0,$encrypted.Length); $stream.Flush($true)} finally {$stream.Dispose()}
        } else {
            $info=[IO.FileInfo]::new($path)
            if (($info.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $info.Length -gt 16384) {throw 'Invalid feed key file'}
            $clear=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($path),$entropy,$scope)
            $rsa.ImportCspBlob($clear)
        }
        $public=[Convert]::ToBase64String($rsa.ExportCspBlob($false))
        if (!$Initialize) {
            $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'src\FeedSignature.cs'))
            if (!$source.Contains('const string PublicKey="'+$public+'";')) {throw 'Publisher key does not match the pinned application public key'}
        }
        $domain=if($Rules){"QingJian/Windows/cache-rules/v1`n"}else{"QingJian/Windows/feed/v1`n"}
        $message=[Text.Encoding]::ASCII.GetBytes($domain+($Fields -join "`n"))
        $signature=$rsa.SignData($message,'SHA256')
        if (!$rsa.VerifyData($message,'SHA256',$signature)) {throw 'Feed signature check failed'}
        if ($Initialize) {Write-Output $public}
        Write-Output ([Convert]::ToBase64String($signature))
    } finally {
        if ($clear) {[Array]::Clear($clear,0,$clear.Length)}
        $rsa.Dispose()
    }
}

if ($PSBoundParameters.ContainsKey('RuleSet') -or $PSBoundParameters.ContainsKey('RulesPage')) {
    if ($InitializeFeedKey -or $Certificate -or $SignFeed -or $SigningThumbprint -or !$RulesPage -or
        $RuleSet -cnotmatch '\A[1-9][0-9]{0,8}\|[A-Za-z][A-Za-z0-9]{0,29}(,[A-Za-z][A-Za-z0-9]{0,29}){0,31}\z') {throw 'Invalid rule list or mode'}
    $file=Get-Item -LiteralPath $RulesPage
    if($file.Name -notin @('site-index.html','index.html') -or $file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Invalid rule page'}
    $html=[IO.File]::ReadAllText($file.FullName)
    $pattern='<meta name="qingjian-rules" content="([^"]*)">'
    $hits=[regex]::Matches($html,$pattern)
    if($hits.Count -ne 1){throw 'Missing or duplicate rules'}
    $old=$hits[0].Groups[1].Value
    $parts=$RuleSet.Split('|')
    if([int]$parts[0] -le 1 -or ($old -and [int]$parts[0] -le [int]$old.Split('|')[0])){throw 'Rules must advance'}
    $products=$parts[1].Split(',')
    if(($products|Sort-Object -Unique|Measure-Object).Count -ne $products.Count){throw 'Duplicate product'}
    $source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'src\CachePolicy.cs'))
    foreach($product in $products){if(!$source.Contains('{"'+$product+'",')){throw 'Unknown rule identifier'}}
    $signature=Get-QingJianFeedSignature -Fields @($RuleSet) -Rules
    $next='<meta name="qingjian-rules" content="'+$RuleSet+'|'+$signature+'">'
    [IO.File]::WriteAllText($file.FullName,$html.Replace($hits[0].Value,$next),[Text.UTF8Encoding]::new($false))
    return
}
if ($PSBoundParameters.ContainsKey('SigningThumbprint') -and ($Certificate -or $InitializeFeedKey)) {
    throw 'Do not combine -SigningThumbprint with -Certificate or -InitializeFeedKey'
}
if ($InitializeFeedKey) {
    if ($SignFeed) {throw 'Initialize and sign separately'}
    # Initial provisioning only. The two public outputs pin the key and a non-deployable test vector.
    Get-QingJianFeedSignature -Initialize -Fields @('0.0.0.0',('0'*64),('1'*64),('2'*64))
    return
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $options=@{}
    if ($PSBoundParameters.ContainsKey('SigningThumbprint')) {
        $options.SigningThumbprint=$SigningThumbprint
    } elseif ($Certificate) {
        if ($Certificate.Subject -ne $Certificate.Issuer) {throw 'Use -SigningThumbprint for a CA-issued certificate'}
        $options.Certificate=$Certificate
    }
    .\build.ps1 -Setup @options
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $version=[System.Reflection.AssemblyName]::GetAssemblyName((Resolve-Path '.\build\QingJian.exe').Path).Version
    $setupVersion=[System.Reflection.AssemblyName]::GetAssemblyName((Resolve-Path '.\build\QingJianSetup.exe').Path).Version
    if($version -ne $setupVersion){throw 'Update the version in both App.cs and Setup.cs before publishing'}
    $dir=New-Item -ItemType Directory -Path (".\build\release-"+$version+"-"+[guid]::NewGuid().ToString('N').Substring(0,8))
    $portable=New-Item -ItemType Directory -Path (Join-Path $dir.FullName 'portable')
    $feed=New-Item -ItemType Directory -Path (Join-Path $dir.FullName 'web')
    $guide=(Get-ChildItem -LiteralPath . -File -Filter '*.txt' | Where-Object {$_.BaseName.Length -eq 4} | Select-Object -First 1)
    $name=([string][char]0x8f7b)+([char]0x68c0)+'.exe'
    Copy-Item -LiteralPath .\build\QingJian.exe -Destination (Join-Path $portable.FullName $name)
    $text=[IO.File]::ReadAllText($guide.FullName)
    [IO.File]::WriteAllText((Join-Path $portable.FullName $guide.Name),($text -replace "\r?\n",[Environment]::NewLine),[Text.UTF8Encoding]::new($true))
    $installed=Join-Path $feed.FullName 'QingJianSetup.exe'
    $archive=Join-Path $feed.FullName 'QingJian.zip'
    Copy-Item -LiteralPath .\build\QingJianSetup.exe -Destination $installed
    if ($options.SigningThumbprint) {
        . .\WindowsSigning.ps1
        Assert-QingJianAuthenticode (Join-Path $portable.FullName $name) $SigningThumbprint
        Assert-QingJianAuthenticode $installed $SigningThumbprint
        # Owner-side release metadata. Keep this outside web and portable.
        [IO.File]::WriteAllText((Join-Path $dir.FullName 'windows-signer.txt'),$SigningThumbprint.ToUpperInvariant())
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($portable.FullName,$archive,[IO.Compression.CompressionLevel]::Optimal,$false,[Text.UTF8Encoding]::new($false))
    $description=@($version.ToString(),(Get-FileHash -LiteralPath $installed).Hash,(Get-FileHash -LiteralPath $archive).Hash)
    if ($SignFeed) {
        $fields=$description+@((Get-FileHash -LiteralPath (Join-Path $portable.FullName $name)).Hash)
        $signed=$fields+@(Get-QingJianFeedSignature -Fields $fields)
        if ($signed.Count -ne 5) {throw 'Unexpected feed signature output'}
        [IO.File]::WriteAllLines((Join-Path $feed.FullName 'signed.txt'),[string[]]$signed,[Text.UTF8Encoding]::new($false))
    }
    [IO.File]::WriteAllLines((Join-Path $feed.FullName 'latest.txt'),$description,[Text.UTF8Encoding]::new($false))
    Write-Host 'Release files ready. No files uploaded.'
    Write-Output $dir.FullName
} finally {Pop-Location}
