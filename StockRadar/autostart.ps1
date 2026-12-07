# 窓なしで裏起動する。何度呼んでも安全(動いていれば何もしない)。
# 呼ばれ方: 秘書さんの起動時(settings.json の StartupLaunch)と、秘書さんの「株レーダー」メニュー(open.ps1 経由)。
# ①サーバーが動いていなければ起動 ②スマホ用の設定済み(config.json に allowedHosts がある)なら、
# Tailscale の中継(tailscale serve)が張られているか見て、無ければ張り直す。Tailscale が動いていなければ何もしない。
$port = 8766
$dataDir = if ($env:STOCK_RADAR_DATA) { $env:STOCK_RADAR_DATA } else { Join-Path $env:LOCALAPPDATA 'StockRadar' }

function Confirm-TailscaleServe {
    $config = Join-Path $dataDir 'config.json'
    if (-not (Test-Path $config)) { return }
    try { $hosts = @((Get-Content $config -Raw -Encoding UTF8 | ConvertFrom-Json).allowedHosts | Where-Object { $_ }) } catch { return }
    if ($hosts.Count -eq 0) { return }
    $ts = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
    if (-not (Test-Path $ts)) { return }
    try {
        $status = & $ts status --json | Out-String | ConvertFrom-Json
        if ($status.BackendState -ne 'Running') { return }
        $serve = (& $ts serve status | Out-String)
        if ($serve -notmatch "127\.0\.0\.1:$port") {
            & $ts serve --bg "http://127.0.0.1:$port" | Out-Null
        }
    } catch { }
}

$listening = Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort $port -State Listen -ErrorAction SilentlyContinue
if ($listening) {
    Confirm-TailscaleServe
    exit 0
}
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$log = Join-Path $dataDir 'server.log'
# 1MB を超えたら作り直す
if ((Test-Path $log) -and ((Get-Item $log).Length -gt 1MB)) {
    Remove-Item $log -Force
}
$server = Join-Path $PSScriptRoot 'server.js'
# cmd は外側の " を外すので二重に囲む
$command = "/c `"`"node`" `"$server`" >> `"$log`" 2>&1`""
Start-Process -FilePath 'cmd.exe' -ArgumentList $command -WorkingDirectory $PSScriptRoot -WindowStyle Hidden
Confirm-TailscaleServe
