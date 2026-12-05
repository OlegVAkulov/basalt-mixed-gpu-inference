[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Model,
    [Parameter(Mandatory)][string]$Reference,
    [Parameter(Mandatory)][string]$Out,
    [Parameter(Mandatory)][string]$CudaToolkit,
    [Parameter(Mandatory)][string]$Python,
    [ValidateRange(1,100)][int]$Windows = 100
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/gpu-selection.ps1"
$config = Import-PowerShellDataFile "$PSScriptRoot/../configs/peer.psd1"
$Source = (Resolve-Path -LiteralPath $Source).Path
$Model = (Resolve-Path -LiteralPath $Model).Path
$Reference = (Resolve-Path -LiteralPath $Reference).Path
$CudaToolkit = (Resolve-Path -LiteralPath $CudaToolkit).Path
$Python = (Resolve-Path -LiteralPath $Python).Path
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
if (Test-Path -LiteralPath $Out) { throw 'Choose a new output directory' }
if ((Get-FileHash -LiteralPath $Model -Algorithm SHA256).Hash -ne $config.ModelSha256) { throw 'Model hash mismatch' }
if ((Get-FileHash -LiteralPath $Reference -Algorithm SHA256).Hash -ne $config.ReferenceSha256) { throw 'Reference hash mismatch' }
$cards = @(Resolve-BasaltGpu -Config $config)
$gate = "$Source/tools/ppl_gate.py"
$engine = "$Source/bin/basalt.exe"
if (!(Test-Path -LiteralPath $engine)) { throw 'Build the prepared Basalt checkout first' }
New-Item -ItemType Directory -Path $Out | Out-Null
$previousPath = $env:PATH
$previousDevices = $env:CUDA_VISIBLE_DEVICES
$previousOrder = $env:CUDA_DEVICE_ORDER
Push-Location -LiteralPath $Source
try {
    $env:PATH = "$CudaToolkit/bin/x64;$CudaToolkit/bin;$env:PATH"
    $env:CUDA_DEVICE_ORDER = 'PCI_BUS_ID'
    foreach ($mode in @('single','peer')) {
        $extra = @('--gpu', '0')
        $env:CUDA_VISIBLE_DEVICES = $cards[0]
        if ($mode -eq 'peer') {
            $extra = @('--gpu', '0,1', '--gpu-mode', 'peer')
            $env:CUDA_VISIBLE_DEVICES = $cards -join ','
        }
        & $Python -u $gate --architecture inkling2 --engine-bin $engine --model $Model --base $Reference --out "$Out/$mode" --chunks $Windows --t 3 --progress 5 --kv $config.Kv --max-context $config.Context --spec $config.Spec --max-running $config.Slots --vision --grammar on @extra |
            Tee-Object -FilePath "$Out/$mode-score.txt"
        if ($LASTEXITCODE) { throw "Basalt KLD gate failed for $mode" }
    }
    & $Python $gate --diff "$Out/single/rows.tsv" "$Out/peer/rows.tsv" | Tee-Object -FilePath "$Out/paired.txt"
    if ($LASTEXITCODE) { throw 'The KLD row comparison failed' }
} finally {
    Pop-Location
    $env:PATH = $previousPath
    $env:CUDA_VISIBLE_DEVICES = $previousDevices
    $env:CUDA_DEVICE_ORDER = $previousOrder
}
