# Снимки для README: окно настроек с холстом, панель основного экрана и панель во время игры.
# Каждый снимок — проба в песочнице во временной папке, рабочие настройки не трогаются.
# В раскладке нет плеера и Claude: на снимке оказались бы свой трек и имена своих сессий.
# Заряд в шапке выдуманный (--fake-batteries), чтобы снимок не зависел от подключённых устройств.
# Графики CPU и GPU идут за 10 минут, поэтому основной экран снимается после нескольких минут
# работы. Перед запуском: dotnet build MonitoringDisplay.sln -c Release

param(
    [int]$Seconds = 240,
    [string]$City = "Berlin"
)

$root = Split-Path $PSScriptRoot
$exe = Get-ChildItem (Join-Path $root "src\MonitoringDisplay\bin\x64\Release") -Recurse -Filter MonitoringDisplay.exe | Select-Object -First 1
if (-not $exe) { throw "Нет сборки: dotnet build MonitoringDisplay.sln -c Release" }

function Invoke-Run([string]$Name, [int]$For, [string[]]$Extra) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) "MonitoringDisplay-shot-$Name"
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    New-Item -ItemType Directory -Force $dir | Out-Null
    $cfg = [ordered]@{
        WeatherCity = $City
        Language = "ru"
        PanelLanguage = "en"
        PanelLayout = @{
            main = @(@{Main="cpu"}, @{Main="gpu"}, @{Main="mem"}, @{Main="disks"}, @{Main="net"})
            game = @(@{Main="fps"}, @{Main="cpu"}, @{Main="gpu"}, @{Main="mem"})
        }
    }
    $cfg | ConvertTo-Json -Depth 10 | Out-File (Join-Path $dir "config.json") -Encoding utf8
    $argv = @("--sandbox", $dir, "--exit-after", $For) + $Extra
    Start-Process $exe.FullName -ArgumentList $argv -PassThru | Wait-Process -Timeout ($For + 60)
    return $dir
}

$main = Invoke-Run "main" $Seconds @("--page", "0", "--place", "main:0", "--fake-batteries")
Copy-Item (Join-Path $main "settings.png") (Join-Path $PSScriptRoot "settings.png")
Copy-Item (Join-Path $main "panel.png") (Join-Path $PSScriptRoot "panel.png")

$game = Invoke-Run "game" 45 @("--fake-game", "--fake-batteries")
Copy-Item (Join-Path $game "panel.png") (Join-Path $PSScriptRoot "panel-game.png")
