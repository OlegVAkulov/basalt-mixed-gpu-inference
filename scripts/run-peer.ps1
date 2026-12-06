[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Model,
    [Parameter(Mandatory)][string]$CudaToolkit,
    [Parameter(Mandatory)][string]$Python,
    [ValidateSet('Release', 'Working370688')][string]$Profile = 'Release',
    [ValidateRange(1024,65535)][int]$Port = 18096,
    [switch]$WithoutDSpark
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/gpu-selection.ps1"
$config = Import-PowerShellDataFile "$PSScriptRoot/../configs/peer.psd1"
$context = $config.Context
if ($Profile -eq 'Working370688') {
    $context = $config.WorkingContext
    if (!$PSBoundParameters.ContainsKey('Port')) { $Port = $config.WorkingPort }
}
$Source = (Resolve-Path -LiteralPath $Source).Path
$Model = (Resolve-Path -LiteralPath $Model).Path
$Python = (Resolve-Path -LiteralPath $Python).Path
$CudaToolkit = (Resolve-Path -LiteralPath $CudaToolkit).Path

if (!(Test-Path -LiteralPath "$Source/bin/basalt.exe")) { throw 'Build the prepared Basalt checkout first' }
if ((Get-FileHash -LiteralPath $Model -Algorithm SHA256).Hash -ne $config.ModelSha256) {
    throw 'Model SHA-256 differs from the release pin'
}
$cards = @(Resolve-BasaltGpu -Config $config)
$spec = if ($WithoutDSpark) { 1 } else { $config.Spec }
$opts = @(
    'serve', $Model, '--python', $Python, '--alias', $config.Alias,
    '--host', $config.HostAddress, '--port', "$Port",
    '--gpu', '0,1', '--gpu-mode', 'peer', '--max-running', "$($config.Slots)",
    '--max-context', "$context", '--kv', $config.Kv,
    '--vision', $config.Vision, '--spec', "$spec", '--request-lines'
)

$previousPath = $env:PATH
$previousDevices = $env:CUDA_VISIBLE_DEVICES
$previousOrder = $env:CUDA_DEVICE_ORDER
Push-Location -LiteralPath $Source
try {
    $env:PATH = "$CudaToolkit/bin/x64;$CudaToolkit/bin;$env:PATH"
    $env:CUDA_DEVICE_ORDER = 'PCI_BUS_ID'
    $env:CUDA_VISIBLE_DEVICES = $cards -join ','
    & "$Source/bin/basalt.exe" @opts
    if ($LASTEXITCODE) { throw "Basalt server exited with status $LASTEXITCODE" }
} finally {
    Pop-Location
    $env:PATH = $previousPath
    $env:CUDA_VISIBLE_DEVICES = $previousDevices
    $env:CUDA_DEVICE_ORDER = $previousOrder
}
