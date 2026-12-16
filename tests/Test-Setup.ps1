#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$framework = if ([Environment]::Is64BitOperatingSystem) { "Framework64" } else { "Framework" }
$compiler = Join-Path $env:windir "Microsoft.NET\$framework\v4.0.30319\csc.exe"
Push-Location -LiteralPath $root
try {
    .\build.ps1 -Setup
    foreach ($test in "SetupTest", "SetupUiTest") {
        $options = @(
            "/nologo", "/utf8output", "/codepage:65001", "/target:exe", "/platform:anycpu", "/optimize+",
            "/win32manifest:app.manifest", "/win32icon:QingJian.ico", "/main:QingJianSetup.$test",
            "/reference:System.Security.dll", "/reference:System.Windows.Forms.dll", "/reference:System.Drawing.dll",
            "/reference:System.Xml.dll", "/reference:Microsoft.CSharp.dll",
            "/resource:build\QingJian.exe,QingJian.exe", "/resource:使用说明.txt,Guide.txt",
            "/out:build\$test.exe", "setup\Setup.cs", "setup\$test.cs"
        )
        & $compiler @options
        if ($LASTEXITCODE -ne 0) { throw "Failed to build $test" }
        Push-Location -LiteralPath "build"
        try {
            & ".\$test.exe"
            if ($LASTEXITCODE -ne 0) { throw "Failed $test" }
        } finally { Pop-Location }
    }
} finally { Pop-Location }
