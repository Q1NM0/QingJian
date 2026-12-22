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
    # Convert our theme tokens once and compile a WPF resource with the in-box .NET Framework tools.
    # A test executable has its own resource identity but shares the identical compiled markup.
    $uiInput=Get-FileHash -LiteralPath '.\src\Main.xaml'
    $compilerInput=Get-FileHash -LiteralPath $PSCommandPath
    $uiDir="build\layout-"+$uiInput.Hash.Substring(0,14)+$compilerInput.Hash.Substring(0,14)
    if(!$Test){$uiDir+='-'+[guid]::NewGuid().ToString('N').Substring(0,12)}
    $resource="$uiDir\shell.resources"
    $viewCode="$uiDir\Views.g.cs"
    if (!(Test-Path -LiteralPath $resource) -or !(Test-Path -LiteralPath $viewCode)) {
        $null=[IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot $uiDir))
        $markup=[IO.File]::ReadAllText($uiInput.Path)
        $colors=@{Ink='#152F3B';Muted='#586D79';Teal='#007865';Line='#DFE7EB'}
        foreach($pair in $colors.GetEnumerator()){$markup=$markup.Replace('{StaticResource '+$pair.Key+'}',$pair.Value)}
        $inks=[Collections.Generic.HashSet[string]]::new()
        $markup=[regex]::Replace($markup,'(?<prop>Foreground|Background|BorderBrush|TextElement.Foreground|Stroke|Value)="(?<ink>White|#[0-9A-Fa-f]{6})"', [Text.RegularExpressions.MatchEvaluator]{
            param($m)
            $p=$m.Groups['prop'].Value; $x=$m.Groups['ink'].Value
            $bg=$markup.Substring([Math]::Max(0,$m.Index-25),[Math]::Min(25,$m.Index)).Contains('Background')
            if($p -eq 'Stroke' -and $x -notin '#425B66','#41766D','#007865','#008364','#3567BD','#7A54BA','#AD610C','#008268','#476BC2','#8A59BB'){return $m.Value}
            if(($p -eq 'Value' -and (($x -eq '#007865' -and $bg) -or $x -in '#00816C','#00806B')) -or ($p -eq 'Background' -and $x -eq '#007865')){return $p+'="{DynamicResource QJAccentBase}"'}
            if(($p -eq 'Value' -and $x -eq '#BD4140') -or ($p -eq 'Background' -and $x -in '#15575D','#009C7E') -or ($x -eq 'White' -and $p -ne 'Background' -and !($p -eq 'Value' -and $bg))){return $m.Value}
            $null=$inks.Add($x)
            return $p+'="{DynamicResource QJ'+$x.TrimStart('#')+'}"'
        })
        foreach($color in 'E9F8F4','DFF5ED','CFEEE8'){$markup=$markup.Replace('Color="#'+$color+'"','Color="{DynamicResource gradient'+$color+'}"')}
        $generated=[Text.StringBuilder]::new()
        $null=$generated.AppendLine('namespace QingJian { internal sealed partial class Desktop {')
        $null=$generated.AppendLine('static readonly string[] themeKeys={"'+(($inks|Sort-Object) -join '","')+'"};')
        $null=$generated.AppendLine('static readonly string[][] pageNames=new string[][]{')
        foreach($key in 'Home','HealthPage','Results','DriverPage','Progress','ProTools'){
            $space=if($key -eq 'ProTools'){'    '}else{'  '}
            $match=[regex]::Match($markup,'(?ms)^'+$space+'<(Grid|Border|StackPanel) [^>\n]*\bName="'+$key+'"[^>]*>.*?^'+$space+'</\1>')
            if(!$match.Success){throw "Missing standalone view $key"}
            $part=$match.Value
            $names=@([regex]::Matches($part,'\sName="([a-zA-Z0-9_]+)"')|ForEach-Object {$_.Groups[1].Value})
            if($names[0] -ne $key){throw "Bad name scope $key"}
            $null=$generated.AppendLine('new string[]{"'+($names -join '","')+'"},')
            $markup=$markup.Remove($match.Index,$match.Length).Replace('</Window.Resources>','<DataTemplate x:Key="Deferred'+$key+'">'+$part+'</DataTemplate></Window.Resources>')
        }
        $null=$generated.AppendLine('}; } }')
        $utf8=[Text.UTF8Encoding]::new($false)
        [IO.File]::WriteAllText((Join-Path $PSScriptRoot $viewCode),$generated.ToString(),$utf8)
        $project=@'
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003" ToolsVersion="4.0" DefaultTargets="Views">
 <UsingTask TaskName="Microsoft.Build.Tasks.Windows.MarkupCompilePass1" AssemblyFile="$(MSBuildBinPath)\WPF\PresentationBuildTasks.dll"/>
 <ItemGroup>
  <Refs Include="$(MSBuildBinPath)\mscorlib.dll;$(MSBuildBinPath)\System.dll;$(MSBuildBinPath)\System.Core.dll;$(MSBuildBinPath)\System.Xaml.dll;$(MSBuildBinPath)\WPF\PresentationCore.dll;$(MSBuildBinPath)\WPF\PresentationFramework.dll;$(MSBuildBinPath)\WPF\WindowsBase.dll"/>
  <Page Include="Shell.xaml"/>
 </ItemGroup>
 <Target Name="Views">
  <MarkupCompilePass1 Language="C#" LanguageSourceExtension=".cs" PageMarkup="@(Page)" AssemblyName="QingJian" OutputType="winexe" References="@(Refs)" RootNamespace="QingJian" OutputPath="obj\" />
 </Target>
</Project>
'@
        $dir=Join-Path $PSScriptRoot $uiDir
        [IO.File]::WriteAllText("$dir\Shell.xaml",$markup,$utf8)
        [IO.File]::WriteAllText("$dir\Views.proj",$project,$utf8)
        & "$fx\MSBuild.exe" "$dir\Views.proj" /nologo /v:quiet /nodeReuse:false
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath "$dir\obj\Shell.baml")){throw 'WPF layout compilation failed'}
        $writer=[Resources.ResourceWriter]::new("$dir\shell.pending")
        try{$writer.AddResource('shell.baml',[IO.MemoryStream]::new([IO.File]::ReadAllBytes("$dir\obj\Shell.baml")),$true)}finally{$writer.Dispose()}
        [IO.File]::Move("$dir\shell.pending","$dir\shell.resources")
    }
    $identity=[IO.Path]::GetFileNameWithoutExtension($Output)
    $flags+="/resource:$resource,$identity.g.resources"

    $flags += "/resource:$guide,Guide.txt", "/out:$Output", 'src\*.cs',$viewCode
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
