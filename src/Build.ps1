param([switch]$Test, [string]$Destination, [switch]$RebuildIcon)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not $Destination) {
    if ($Test) { $Destination=Join-Path $env:TEMP 'Into.LocalTests' }
    else { $Destination=Split-Path -Parent $PSScriptRoot }
}
$dir= [System.IO.Path]::GetFullPath($Destination)
[void][System.IO.Directory]::CreateDirectory($dir)
$refs=@('System.Net.Http','System.Web.Extensions','System.Security','System.Windows.Forms','System.Drawing','System.Xaml','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework','WPF\UIAutomationClient','WPF\UIAutomationTypes')
$assets=Join-Path (Split-Path -Parent $PSScriptRoot) 'assets'
$icon=Join-Path $assets 'Into.ico'
if ($RebuildIcon -or !(Test-Path -LiteralPath $icon)) {
    $exporter=Join-Path $env:TEMP ('Into.IconBuild.'+[Guid]::NewGuid().ToString('N')+'.exe')
    try {
        & "$fx\csc.exe" /nologo /optimize+ /codepage:65001 /target:exe "/out:$exporter" /r:System.Xml.Linq.dll /r:System.Xaml.dll "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "$PSScriptRoot\tools\IconBuild.cs"
        if ($LASTEXITCODE -ne 0) {throw 'Icon compiler failed'}
        & $exporter $assets
        if ($LASTEXITCODE -ne 0) {throw 'Icon export failed'}
    } finally {
        if(Test-Path -LiteralPath $exporter){ Remove-Item -LiteralPath $exporter -Force }
    }
}
$opts=@('/nologo','/optimize+','/codepage:65001','/platform:x64','/warn:4',"/win32manifest:$PSScriptRoot\app.manifest","/win32icon:$icon")
$opts+="/resource:$icon,logo.ico"
foreach ($ref in $refs) { $opts+="/reference:$fx\$ref.dll" }
foreach ($x in (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.xaml')) { $opts+="/resource:$($x.FullName),$($x.Name)" }
$sources=Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | Select-Object -ExpandProperty FullName
if ($Test) { $opts+=@('/target:exe','/main:Into.Checks',"/out:$dir\Checks.exe","$PSScriptRoot\tests\Checks.cs") }
else { $opts+=@('/target:winexe','/main:Into.Program',"/out:$dir\Into.exe") }
& "$fx\csc.exe" @opts @sources
if ($LASTEXITCODE -ne 0) { throw 'Compile failed' }
if ($Test) { & "$dir\Checks.exe"; if ($LASTEXITCODE -ne 0) { throw 'Tests failed' } }
else { Write-Output "$dir\Into.exe" }
