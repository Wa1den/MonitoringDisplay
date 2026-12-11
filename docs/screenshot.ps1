# Снимки для README: окно настроек с холстом, панель основного экрана, панель во время игры и
# панель с плеером, на русском для README.md и на английском для README.en.md.
# Каждый снимок — проба в своей песочнице во временной папке, рабочие настройки не трогаются.
# Пробы идут одновременно: графики CPU и GPU заполняются за 10 минут, по очереди это заняло бы час.
# Трек, обложка, игра и заряд в шапке выдуманные (--fake-media, --fake-game, --fake-batteries).
# Claude в раскладке нет: на снимке оказались бы имена своих сессий.
# Перед запуском: dotnet build MonitoringDisplay.sln -c Release

param(
    [int]$Seconds = 640,
    [string]$City = "Berlin"
)

$root = Split-Path $PSScriptRoot
$exe = Get-ChildItem (Join-Path $root "src\MonitoringDisplay\bin\x64\Release") -Recurse -Filter MonitoringDisplay.exe | Select-Object -First 1
if (-not $exe) { throw "Нет сборки: dotnet build MonitoringDisplay.sln -c Release" }

$main = @(@{Main="cpu"}, @{Main="gpu"}, @{Main="mem"}, @{Main="disks"}, @{Main="net"})
$player = @(@{Main="cpu"}, @{Main="gpu"}, @{Main="mem"}, @{Main="player"}, @{Main="net"})
$game = @(@{Main="fps"}, @{Main="cpu"}, @{Main="gpu"}, @{Main="mem"})

# имя пробы, раскладка основного экрана, ключи; какие файлы из папки пробы забрать и под какими именами
$runs = @(
    @{ Name = "main";   Main = $main;   Args = @("--page", "0", "--place", "main:0"); Take = @{ "settings.png" = "settings"; "panel.png" = "panel" } },
    @{ Name = "game";   Main = $main;   Args = @("--fake-game");                      Take = @{ "panel.png" = "panel-game" } },
    @{ Name = "player"; Main = $player; Args = @("--fake-media");                     Take = @{ "panel.png" = "panel-player" } }
)

$started = @()
foreach ($lang in "ru", "en") {
    foreach ($run in $runs) {
        $dir = Join-Path ([IO.Path]::GetTempPath()) "MonitoringDisplay-shot-$($run.Name)-$lang"
        if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
        New-Item -ItemType Directory -Force $dir | Out-Null
        $cfg = [ordered]@{
            WeatherCity = $City
            Language = $lang
            PanelLanguage = $lang
            PanelLayout = @{ main = $run.Main; game = $game }
        }
        $cfg | ConvertTo-Json -Depth 10 | Out-File (Join-Path $dir "config.json") -Encoding utf8
        $argv = @("--sandbox", $dir, "--exit-after", $Seconds, "--fake-batteries") + $run.Args
        $started += @{ Process = (Start-Process $exe.FullName -ArgumentList $argv -PassThru); Dir = $dir; Take = $run.Take; Lang = $lang }
    }
}

foreach ($s in $started) {
    $s.Process | Wait-Process -Timeout ($Seconds + 120)
    foreach ($file in $s.Take.Keys) {
        $name = $s.Take[$file] + $(if ($s.Lang -eq "en") { "-en" } else { "" }) + ".png"
        Copy-Item (Join-Path $s.Dir $file) (Join-Path $PSScriptRoot $name)
    }
}
