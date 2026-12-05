[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Build,
    [Parameter(Mandatory)][string]$CudaToolkit,
    [ValidateRange(1,32)][int]$Jobs = 8,
    [switch]$WithParity
)
$ErrorActionPreference = 'Stop'
$Source = (Resolve-Path -LiteralPath $Source).Path
$CudaToolkit = (Resolve-Path -LiteralPath $CudaToolkit).Path
$Build = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Build)
foreach ($path in @($Source, $Build, $CudaToolkit)) {
    if ($path -match '[^\x20-\x7e]') { throw "Use ASCII paths for CUDA and the CMake build: $path" }
}
if (!(Test-Path "$Source/serve/service.py")) { throw 'Expected a prepared Basalt source directory' }
if (Test-Path -LiteralPath $Build) { throw 'Choose a new build directory for clean Ninja dependencies' }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio Build Tools with Desktop development with C++' }
$cmakeTools = Join-Path $vs 'Common7/IDE/CommonExtensions/Microsoft/CMake'
$cmake = Join-Path $cmakeTools 'CMake/bin/cmake.exe'
$ninja = Join-Path $cmakeTools 'Ninja/ninja.exe'
$nvcc = Join-Path $CudaToolkit 'bin/nvcc.exe'
foreach ($file in @($cmake, $ninja, $nvcc)) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
}

$envNames = @('PATH','INCLUDE','LIB','LIBPATH','CUDA_PATH','VSLANG','TEMP','TMP')
$saved = @{}
foreach ($name in $envNames) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    & "$vs/Common7/Tools/Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
    $env:VSLANG = '1033'
    $env:CUDA_PATH = $CudaToolkit
    $env:PATH = "$CudaToolkit/bin;$env:PATH"
    $env:TEMP = (New-Item -ItemType Directory -Path "$Build/temp" -Force).FullName
    $env:TMP = $env:TEMP
    $test = if ($WithParity) { 'ON' } else { 'OFF' }
    $flags = @(
        '-DBASALT_MODELS=inkling2'
        '-DCMAKE_BUILD_TYPE=Release'
        '-DCMAKE_CUDA_ARCHITECTURES=120'
        '-DPEER_AMPERE=ON'
        '-DBASALT_NVTX=OFF'
        "-DBUILD_TESTING=$test"
        "-DCMAKE_CUDA_COMPILER=$nvcc"
        "-DCUDAToolkit_ROOT=$CudaToolkit"
        "-DCMAKE_MAKE_PROGRAM=$ninja"
    )
    & $cmake -S $Source -B $Build -G Ninja @flags
    if ($LASTEXITCODE) { throw 'CMake configure failed' }
    $targets = @('basalt')
    if ($WithParity) { $targets += 'inkling2_prompt_parity' }
    & $cmake --build $Build --target @targets --parallel $Jobs
    if ($LASTEXITCODE) { throw 'Basalt build failed' }
    Get-FileHash -LiteralPath "$Source/bin/basalt.exe" -Algorithm SHA256
} finally {
    foreach ($name in $envNames) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
