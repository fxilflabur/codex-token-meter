param([switch]$Test)
$ErrorActionPreference = 'Stop'
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$bin = Join-Path $PSScriptRoot 'token-meter\bin'
[void](New-Item -ItemType Directory -Force -Path $bin)
$sources = (Get-ChildItem -LiteralPath "$PSScriptRoot\token-meter\src" -Filter '*.cs' -File).FullName
$refs = 'System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll','WPF\WindowsBase.dll','WPF\UIAutomationClient.dll','WPF\UIAutomationTypes.dll'
$refArgs = $refs | ForEach-Object { "/r:$fx\$_" }
$mode = @('/target:winexe', "/out:$bin\TokenMeter.exe")
if ($Test) {
    $mode = @('/target:exe', "/out:$PSScriptRoot\Checks.exe", '/main:TokenMeter.Checks')
    $sources = @($sources) + (Get-ChildItem -LiteralPath "$PSScriptRoot\tests" -Filter '*.cs' -File).FullName
}
& "$fx\csc.exe" /nologo /utf8output /codepage:65001 /platform:x64 /optimize+ /warn:4 /warnaserror+ @mode @refArgs @sources
if ($LASTEXITCODE -ne 0) { throw 'Token Meter compilation failed' }
