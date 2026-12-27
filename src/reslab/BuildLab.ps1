param([string]$Destination=(Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference='Stop'
$fw=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if(-not (Test-Path -LiteralPath $Destination)){[void][IO.Directory]::CreateDirectory($Destination)}
$exe=Join-Path $Destination '生成本机工程.exe'
if(Test-Path -LiteralPath $exe){throw 'Output exists. Use another destination.'}
& "$fw\csc.exe" /nologo /utf8output /platform:x64 /optimize+ /codepage:65001 /target:winexe /r:System.Windows.Forms.dll /r:System.Xml.dll "/resource:$PSScriptRoot\Composition.xml,Composition.xml" "/win32icon:$PSScriptRoot\..\DeckTime.ico" "/out:$exe" "$PSScriptRoot\MakeLab.cs"
if($LASTEXITCODE){throw 'Build failed.'}

