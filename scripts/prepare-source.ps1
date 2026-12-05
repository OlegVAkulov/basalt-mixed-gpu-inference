[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [ValidateSet('Server', 'Aquarium')][string]$Profile = 'Server',
    [string]$UpstreamRepository
)
$ErrorActionPreference = 'Stop'
$config = Import-PowerShellDataFile "$PSScriptRoot/../configs/peer.psd1"
if (!$UpstreamRepository) { $UpstreamRepository = $config.Upstream }
$Source = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Source)
if (Test-Path -LiteralPath $Source) { throw "Source destination already exists: $Source" }

function Invoke-Git {
    & git @args
    if ($LASTEXITCODE) { throw "git exited with status $LASTEXITCODE" }
}

Invoke-Git init --quiet $Source
Invoke-Git -C $Source -c core.autocrlf=false fetch --quiet --no-tags --depth=1 $UpstreamRepository $config.Revision
Invoke-Git -C $Source -c core.autocrlf=false checkout --quiet --detach FETCH_HEAD
if ((Invoke-Git -C $Source rev-parse HEAD) -ne $config.Revision) { throw 'Unexpected upstream commit' }
$patches = Get-ChildItem -LiteralPath "$PSScriptRoot/../patches" -Filter '*.patch' | Sort-Object Name
$limit = if ($Profile -eq 'Aquarium') { 3 } else { 4 }
if ($patches.Count -ne 4) { throw 'Expected exactly four patches' }
foreach ($patch in $patches | Select-Object -First $limit) {
    Invoke-Git -C $Source -c core.autocrlf=false apply --index --check -- $patch.FullName
    Invoke-Git -C $Source -c core.autocrlf=false apply --index -- $patch.FullName
}
$tree = Invoke-Git -C $Source write-tree
$expectedTree = $config["$($Profile)Tree"]
if ($tree -ne $expectedTree) { throw "Patch replay produced unexpected tree $tree" }
Write-Output $tree
