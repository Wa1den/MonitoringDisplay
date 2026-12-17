# Снимки для README: окно настроек с холстом, панель основного экрана, во время игры и с плеером,
# формы экрана (большой экран, 9:16, 4:1, 1:4) и два примера сеток 16:9; на русском для
# README.md и на английском для README.en.md.
# Каждый снимок — проба в своей песочнице во временной папке, рабочие настройки не трогаются.
# Графики CPU и GPU заполняются за 10 минут, поэтому пробы одного языка идут одновременно, а
# языки по очереди: восемнадцать копий WebView2 разом заняли бы около 5 ГБ памяти.
# Трек, обложка, игра, процессы и заряд в шапке выдуманные (--fake-media, --fake-game,
# --fake-procs, --fake-batteries). Claude в раскладке нет: на снимке оказались бы имена своих сессий.
# Часть снимков: -Only main переснимает пробу main, то есть settings.png и panel.png.
# Перед запуском: dotnet build MonitoringDisplay.sln -c Release

param(
    [int]$Seconds = 640,
    [string]$City = "Berlin",
    [string[]]$Languages = @("ru", "en"),
    [string[]]$Only = @()
)

$root = Split-Path $PSScriptRoot
$exe = Get-ChildItem (Join-Path $root "src\MonitoringDisplay\bin\x64\Release") -Recurse -Filter MonitoringDisplay.exe | Select-Object -First 1
if (-not $exe) { throw "Нет сборки: dotnet build MonitoringDisplay.sln -c Release" }

function Places([string[]]$ids) { , @($ids | ForEach-Object { @{ Main = $_; Triggers = @() } }) }
$game = Places "fps", "cpu", "gpu", "mem"

# имя пробы, соотношение сторон, размер панели, сетка и раскладка основного экрана, ключи;
# какие файлы из папки пробы забрать и под какими именами
$runs = @(
    @{ Name = "main";   Aspect = "16:9"; Size = "1920x1080"; Grid = "2-3";   Main = (Places "cpu", "gpu", "mem", "disks", "net")
       Args = @("--page", "2", "--place", "main:0"); Take = @{ "settings.png" = "settings"; "panel.png" = "panel" } },
    @{ Name = "game";   Aspect = "16:9"; Size = "1920x1080"; Grid = "2-3";   Main = (Places "cpu", "gpu", "mem", "disks", "net")
       Args = @("--fake-game"); Take = @{ "panel.png" = "panel-game" } },
    @{ Name = "player"; Aspect = "16:9"; Size = "1920x1080"; Grid = "2-3";   Main = (Places "cpu", "gpu", "mem", "player", "net")
       Args = @(); Take = @{ "panel.png" = "panel-player" } },
    @{ Name = "big";    Aspect = "16:9"; Size = "2560x1440"; Grid = "big-1"; Main = (Places "procs", "cpu", "gpu", "mem", "net", "disks")
       Args = @(); Take = @{ "panel.png" = "format-big" } },
    @{ Name = "tall";   Aspect = "9:16"; Size = "1080x1920"; Grid = "2-4";   Main = (Places "cpu", "gpu", "mem", "net", "disks", "player")
       Args = @(); Take = @{ "panel.png" = "format-9x16" } },
    @{ Name = "wide";   Aspect = "4:1";  Size = "1920x480";  Grid = "2-1";   Main = (Places "cpu", "gpu", "mem")
       Args = @(); Take = @{ "panel.png" = "format-4x1" } },
    @{ Name = "strip";  Aspect = "1:4";  Size = "480x1920";  Grid = "w-2";   Main = (Places "cpu", "gpu", "mem")
       Args = @(); Take = @{ "panel.png" = "format-1x4" } },
    @{ Name = "full";   Aspect = "16:9"; Size = "1920x1080"; Grid = "1-3";   Main = (Places "procs", "cpu", "gpu", "mem")
       Args = @(); Take = @{ "panel.png" = "layout-1-3" } },
    @{ Name = "six";    Aspect = "16:9"; Size = "1920x1080"; Grid = "3-3";   Main = (Places "cpu", "gpu", "mem", "net", "disks", "player")
       Args = @(); Take = @{ "panel.png" = "layout-3-3" } }
)

if ($Only) { $runs = @($runs | Where-Object { $_.Name -in $Only }) }

foreach ($lang in $Languages) {
    $started = @()
    foreach ($run in $runs) {
        $dir = Join-Path ([IO.Path]::GetTempPath()) "MonitoringDisplay-shot-$($run.Name)-$lang"
        if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
        New-Item -ItemType Directory -Force $dir | Out-Null
        $a = $run.Aspect
        $cfg = [ordered]@{
            WeatherCity = $City
            Language = $lang
            PanelLanguage = $lang
            PanelAspect = $a
            PanelGrids = @{ "$a|main" = $run.Grid; "16:9|game" = "1-3" }
            PanelLayouts = @{ "$a|main|$($run.Grid)" = $run.Main; "16:9|game|1-3" = $game }
        }
        $cfg | ConvertTo-Json -Depth 10 | Out-File (Join-Path $dir "config.json") -Encoding utf8
        $argv = @("--sandbox", $dir, "--exit-after", $Seconds, "--panel-size", $run.Size,
                  "--fake-batteries", "--fake-media", "--fake-procs") + $run.Args
        $started += @{ Process = (Start-Process $exe.FullName -ArgumentList $argv -PassThru); Dir = $dir; Take = $run.Take }
    }
    foreach ($s in $started) {
        $s.Process | Wait-Process -Timeout ($Seconds + 120)
        foreach ($file in $s.Take.Keys) {
            $name = $s.Take[$file] + $(if ($lang -eq "en") { "-en" } else { "" }) + ".png"
            Copy-Item (Join-Path $s.Dir $file) (Join-Path $PSScriptRoot $name)
        }
    }
}
