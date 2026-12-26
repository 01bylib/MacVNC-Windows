param([switch]$Test, [switch]$TestOnly, [switch]$Benchmark, [switch]$DragBenchmark)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $csc = Join-Path $fx 'csc.exe'
    if (!(Test-Path -LiteralPath $csc)) { throw 'Install .NET Framework 4.8 (64-bit Windows).' }
    if (!(Test-Path -LiteralPath '.\assets\MacVNC.ico')) { & '.\build\Icon.ps1' }
    New-Item -ItemType Directory -Path dist -Force | Out-Null
    $common = @('/nologo','/optimize+','/platform:x64','/codepage:65001',
        "/reference:$fx\WPF\WindowsBase.dll","/reference:$fx\WPF\PresentationCore.dll",
        "/reference:$fx\WPF\PresentationFramework.dll","/reference:$fx\System.Xaml.dll",
        "/reference:$fx\System.Runtime.Serialization.dll","/reference:$fx\System.Security.dll",
        '/resource:src\Shell.xaml,Shell.xaml','/resource:assets\Night.jpg,Night.jpg',
        '/resource:assets\MacVNC.ico,MacVNC.ico','/win32icon:assets\MacVNC.ico',
        '/win32manifest:src\app.manifest')
    if ($Benchmark -or $DragBenchmark) {
        $env:MACVNC_TEST_NODE = (Get-Command node.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
        & $csc @common '/target:exe' '/main:MacVNC.Benchmark' '/out:build\Benchmark.exe' 'src\*.cs' 'tests\Benchmark.cs' 'tests\CadenceBenchmark.cs' 'tests\DragLatency.cs'
        if ($LASTEXITCODE) { throw 'Benchmark compile failed' }
        if ($DragBenchmark) { & '.\build\Benchmark.exe' --drag }
        else { & '.\build\Benchmark.exe' }
        if ($LASTEXITCODE) { throw 'Benchmark failed' }
        return
    }
    if (!$TestOnly) {
        & $csc @common '/target:winexe' '/out:dist\MacVNC-1.2.0.exe' 'src\*.cs'
        if ($LASTEXITCODE) { throw 'Compile failed' }
        Write-Host 'Built dist\MacVNC-1.2.0.exe'
    }
    if ($Test -or $TestOnly) {
        $env:MACVNC_TEST_NODE = (Get-Command node.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
        & $csc @common '/target:exe' '/main:MacVNC.Smoke' '/out:build\Smoke.exe' 'src\*.cs' 'tests\*.cs'
        if ($LASTEXITCODE) { throw 'Test compile failed' }
        & '.\build\Smoke.exe'
        if ($LASTEXITCODE) { throw 'Test failed' }
    }
}
finally {
    Pop-Location
}
