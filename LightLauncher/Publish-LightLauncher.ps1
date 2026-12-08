# LightLauncher をビルドし直して、常駐させ直す(.NET SDK が必要)。
# 常駐中の exe・dll はロックされて上書きできないので、先に --exit で終了させてからビルドする。
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$project = Join-Path $PSScriptRoot 'LightLauncher\LightLauncher.csproj'
$exe = Join-Path $PSScriptRoot 'LightLauncher\bin\Release\net10.0-windows\LightLauncher.exe'

# 1. 動いている LightLauncher を終了させる
if (@(Get-Process -Name 'LightLauncher' -ErrorAction SilentlyContinue).Count -gt 0) {
    $running = (Get-Process -Name 'LightLauncher' | Select-Object -First 1).Path
    Start-Process -FilePath $running -ArgumentList '--exit' -Wait
    for ($i = 0; $i -lt 40 -and @(Get-Process -Name 'LightLauncher' -ErrorAction SilentlyContinue).Count -gt 0; $i++) {
        Start-Sleep -Milliseconds 250
    }
    if (@(Get-Process -Name 'LightLauncher' -ErrorAction SilentlyContinue).Count -gt 0) {
        Write-Output 'LightLauncher が終了しませんでした。トレイのメニューから「終了」してから、もう一度実行してください。'
        exit 1
    }
}

# 2. ビルド
dotnet build $project -c Release -nologo -v q
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exe)) {
    Write-Output 'ビルドに失敗しました。中止します。'
    exit 1
}

# 3. 常駐させ直す(窓は出さない)
Start-Process -FilePath $exe -ArgumentList '--tray'
Write-Output 'LightLauncher をビルドし直して常駐させました。'
exit 0
