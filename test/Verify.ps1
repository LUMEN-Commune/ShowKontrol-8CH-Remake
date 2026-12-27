param([string]$ReportDirectory=(Join-Path $PSScriptRoot ('run-'+ (Get-Date -Format 'yyyyMMdd-HHmmss'))),
      [ValidateRange(9,120)][int]$Seconds=12)
$ErrorActionPreference='Stop'
$src=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src'))
$fw=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler=Join-Path $fw 'csc.exe'
$testroot=[IO.Path]::GetFullPath($ReportDirectory)
if (Test-Path -LiteralPath $testroot) { throw 'An empty, new test directory is required. No files were overwritten.' }
[void][IO.Directory]::CreateDirectory($testroot)
$files=@('Time','Source','Library','Media','Network','Hardware','Outputs','Demo','Config','SelfTest','TimingNet','Titles','TcTitles','OscWire','OscConfig','OscContext','OscLogic','OscSession','OscProof','ResQuick','WaveAudio','CueBook','CuePlayback') | ForEach-Object { Join-Path $src ($_+'.cs') }
foreach($test in @('TestCases','MediaTest','OscTests','Signals','TimeLoop','LiveLoop')){
    $exe=Join-Path $testroot ($test+'.exe')
    $source=Join-Path $PSScriptRoot ($test+'.cs')
    & $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 /optimize+ /nowarn:0649 "/out:$exe" $files $source
    if ($LASTEXITCODE) {throw "$test failed to compile."}
    $paramList=@()
    if ($test -in @('TestCases','MediaTest','OscTests','Signals')) {$paramList=@((Join-Path $testroot $test))}
    if ($test -eq 'LiveLoop') {$paramList=@($Seconds*1000)}
    & $exe @paramList | Tee-Object -FilePath (Join-Path $testroot ($test+'.txt'))
    if ($LASTEXITCODE) { throw "$test failed." }
}
if(Get-Command -Name 'node.exe' -ErrorAction SilentlyContinue){
    $udp=Join-Path $testroot 'OscPortTest.exe'
    & $compiler /nologo /utf8output /codepage:65001 /target:exe /platform:x64 /optimize+ /nowarn:0649 "/out:$udp" $files (Join-Path $PSScriptRoot 'OscPortTest.cs')
    if ($LASTEXITCODE) {throw 'Cannot build independent receiver check.'}
    & node.exe (Join-Path $PSScriptRoot 'osc_interop.cjs') $udp
    if($LASTEXITCODE){throw 'OSC interop check failed.'}
}else{Write-Output 'Node.js not found. Optional independent OSC verifier skipped.'}
Write-Output 'PASS. Only loopback UDP and offline fixtures were used. No external device was opened.'

