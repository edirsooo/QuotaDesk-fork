$ErrorActionPreference = 'Stop'
try {
    $inputJson = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $limits = $inputJson.rate_limits
    if ($null -ne $limits) {
        $dataDir = Join-Path $env:LOCALAPPDATA 'AIUsageMonitor'
        [System.IO.Directory]::CreateDirectory($dataDir) | Out-Null
        $destination = Join-Path $dataDir 'claude-limits.json'
        $payload = [pscustomobject]@{
            captured_at = [DateTimeOffset]::UtcNow.ToString('o')
            rate_limits = [pscustomobject]@{
                five_hour = $limits.five_hour
                seven_day = $limits.seven_day
            }
        }
        $json = $payload | ConvertTo-Json -Depth 6 -Compress
        # Claude Code runs this at every refresh of its status line (several a second while it answers).
        # The same limits are not written again within 15 seconds: each write wakes QuotaDesk, which reads and repaints.
        # After that they are, so the time of the reading goes on being current.
        $write = $true
        try {
            if ([System.IO.File]::Exists($destination)) {
                $old = [System.IO.File]::ReadAllText($destination)
                $mark = '"rate_limits":'
                $at = $json.IndexOf($mark)
                $oldAt = $old.IndexOf($mark)
                if ($at -gt 0 -and $oldAt -gt 0 -and $json.Substring($at) -ceq $old.Substring($oldAt) -and $old -match '"captured_at":"([^"]+)"') {
                    $then = [DateTimeOffset]::Parse($Matches[1], [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind)
                    $age = ([DateTimeOffset]::UtcNow - $then).TotalSeconds
                    if ($age -ge 0 -and $age -lt 15) { $write = $false }
                }
            }
        } catch { $write = $true }
        if ($write) {
            $temporary = Join-Path $dataDir ("claude-limits.{0}.tmp" -f [guid]::NewGuid().ToString('N'))
            [System.IO.File]::WriteAllText($temporary, $json, [System.Text.UTF8Encoding]::new($false))
            if ([System.IO.File]::Exists($destination)) {
                $backup = Join-Path $dataDir ("claude-limits.{0}.bak" -f [guid]::NewGuid().ToString('N'))
                [System.IO.File]::Replace($temporary, $destination, $backup)
                [System.IO.File]::Delete($backup)
            } else {
                [System.IO.File]::Move($temporary, $destination)
            }
        }
    }
    if ($null -ne $limits.five_hour.used_percentage) {
        $remaining = [math]::Round([math]::Max(0, 100 - [double]$limits.five_hour.used_percentage))
        "Claude 5h: $remaining% restante"
    } else {
        'Claude | AI Usage Monitor'
    }
} catch {
    'Claude | AI Usage Monitor'
}
