param(
    [string]$Server = 'http://127.0.0.1:5341',
    [ValidateRange(1, 90)][int]$RetentionDays = 7
)
$ErrorActionPreference = 'Stop'
$Server = $Server.TrimEnd('/')
if (([Uri]$Server).IsLoopback) { [System.Net.WebRequest]::DefaultWebProxy = $null }
$ready = $false
foreach ($attempt in 1..30) {
    try { $null = Invoke-RestMethod "$Server/api" -TimeoutSec 2; $ready = $true; break }
    catch { Start-Sleep -Milliseconds 500 }
}
if (-not $ready) { throw "Seq is not ready at $Server. Start it with: docker compose up -d seq" }

$retention = "${RetentionDays}.00:00:00"
$policies = Invoke-RestMethod "$Server/api/retentionpolicies"
if (-not ($policies | Where-Object { $_.RetentionTime -eq $retention -and -not $_.RemovedSignalExpression -and $_.DataSource -eq 'Stream' })) {
    $body = @{ RetentionTime = $retention; RemovedSignalExpression = $null; DataSource = 'Stream' } | ConvertTo-Json
    $null = Invoke-RestMethod "$Server/api/retentionpolicies" -Method Post -ContentType 'application/json' -Body $body
}

$existing = Invoke-RestMethod "$Server/api/signals?shared=true"
$signals = @(
    @{ Title = 'IOC - Warnings and Errors'; Filter = "Application = 'Ioc.Api' and @Level in ['Warning', 'Error', 'Fatal']" },
    @{ Title = 'IOC - Commands'; Filter = "Application = 'Ioc.Api' and has(CommandId)" },
    @{ Title = 'IOC - Slow requests'; Filter = "Application = 'Ioc.Api' and Elapsed > 1000" }
)
foreach ($signal in $signals) {
    if ($existing | Where-Object Title -eq $signal.Title) { continue }
    $body = @{
        Title = $signal.Title; Description = 'IOC local diagnostics'; OwnerId = $null
        Filters = @(@{ Filter = $signal.Filter }); Columns = @(); Grouping = 'Explicit'; ExplicitGroupName = 'IOC'
    } | ConvertTo-Json -Depth 5
    $null = Invoke-RestMethod "$Server/api/signals" -Method Post -ContentType 'application/json' -Body $body
}
Write-Output "Seq ready: $Server (log retention: $RetentionDays days; IOC signals initialized)."
