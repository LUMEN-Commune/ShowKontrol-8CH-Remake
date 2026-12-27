param([string]$Destination = (Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference = 'Stop'
$fw = [IO.Path]::Combine([Environment]::GetEnvironmentVariable('WINDIR'),'Microsoft.NET\Framework64\v4.0.30319')
$csc = Join-Path $fw 'csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw 'Requires 64-bit Windows and Microsoft .NET Framework 4.8 or newer.' }
$Destination = [IO.Path]::GetFullPath($Destination)
if (-not (Test-Path -LiteralPath $Destination)) { [void][IO.Directory]::CreateDirectory($Destination) }
if ((Get-Item -LiteralPath $Destination).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Output directory cannot be a link.' }
$exe = Join-Path $Destination 'DeckTime8.exe'
if (Test-Path -LiteralPath $exe) { throw 'Choose an empty output directory. An existing build will not be overwritten.' }
$opts = @('/nologo','/platform:x64','/target:winexe','/optimize+','/utf8output','/codepage:65001','/warn:4',"/out:$exe",
"/r:$fw\WPF\PresentationCore.dll","/r:$fw\WPF\PresentationFramework.dll","/r:$fw\WPF\WindowsBase.dll",
"/r:$fw\System.Xaml.dll","/r:$fw\System.Xml.dll","/r:$fw\System.Core.dll","/r:$fw\System.dll",
"/resource:$PSScriptRoot\Theme.xaml,Theme.xaml","/win32manifest:$PSScriptRoot\DeckTime.manifest")
if (Test-Path -LiteralPath "$PSScriptRoot\DeckTime.ico") { $opts += "/win32icon:$PSScriptRoot\DeckTime.ico" }
foreach ($name in @('Main','Time','Source','Library','Media','Network','Hardware','Outputs','Demo','Config','Widgets','Forms','ConsoleView','Control','Files','Display','Monitor','TimingNet','SelfTest','Titles','TcTitles','OscWire','OscConfig','OscContext','OscLogic','OscSession','OscProof','SongsPage','OscView','OscEditor','OscControl','ResQuick','WaveAudio','WavePlot','CueBook','CuePlayback','CuePages','CueEditor','BookControl')) {
    $opts += (Join-Path $PSScriptRoot ($name+'.cs'))
}
& $csc @opts
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Get-FileHash -LiteralPath $exe -Algorithm SHA256 | Select-Object Hash, Path

