function Resolve-BasaltGpu {
    param([hashtable]$Config, [switch]$Single)
    $cards = & nvidia-smi --query-gpu=name,uuid --format=csv,noheader
    if ($LASTEXITCODE) { throw 'nvidia-smi GPU query failed' }
    $names = @($Config.PrimaryCard)
    if (!$Single) { $names += $Config.SecondaryCard }
    foreach ($name in $names) {
        $matches = @($cards | Where-Object { ($_ -split ',', 2)[0].Trim() -eq $name })
        if ($matches.Count -ne 1) { throw "Expected one GPU matching $name, found $($matches.Count)" }
        ($matches[0] -split ',', 2)[1].Trim()
    }
}
