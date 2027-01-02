# Plays a game with the finished program while standing in for the Discord app, and checks what Discord is told.
param([string]$App, [string]$Rom)
$ErrorActionPreference = "Stop"
$env:RICHEMU_HOME = Join-Path ([IO.Path]::GetTempPath()) "richemu-discord"
$env:RICHEMU_DISCORD_APP = "123"
$env:RICHEMU_TEST_SCRIPT = "4000:expect game; 4100:quit"
New-Item -ItemType Directory -Force $env:RICHEMU_HOME | Out-Null
$limit = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(60))

function Start-Game { Start-Process (Resolve-Path $App) "--play-file `"$(Resolve-Path $Rom)`" --windowed" -PassThru }
function Open-Discord { [IO.Pipes.NamedPipeServerStream]::new("discord-ipc-0", "InOut", 1, "Byte", "Asynchronous") }
function Read-Message($pipe) {
    $header = [byte[]]::new(8); $pipe.ReadExactlyAsync($header, 0, 8, $limit.Token).AsTask().GetAwaiter().GetResult()
    $body = [byte[]]::new([BitConverter]::ToInt32($header, 4)); $pipe.ReadExactlyAsync($body, 0, $body.Length, $limit.Token).AsTask().GetAwaiter().GetResult()
    [Text.Encoding]::UTF8.GetString($body) | ConvertFrom-Json
}

# Turned off in Settings: Discord hears nothing.
Set-Content (Join-Path $env:RICHEMU_HOME "settings.json") '{ "ShowOnDiscord": false }'
$discord = Open-Discord
$waiting = $discord.WaitForConnectionAsync($limit.Token)
$game = Start-Game
$game.WaitForExit()
if ($game.ExitCode -or $waiting.IsCompleted) { throw "the setting was ignored, or the game failed" }
$discord.Dispose()
Remove-Item (Join-Path $env:RICHEMU_HOME "settings.json")

# That game left a save, which tells its id. Give it box art, as if the library had found some.
$id = (Get-ChildItem (Join-Path $env:RICHEMU_HOME "saves") -Directory | Select-Object -First 1).Name
$picture = "https://pictures.example/box.png"
New-Item -ItemType Directory -Force (Join-Path $env:RICHEMU_HOME "art/$id") | Out-Null
[IO.File]::WriteAllText((Join-Path $env:RICHEMU_HOME "art/$id/box.url"), $picture)

$discord = Open-Discord
$game = Start-Game
$discord.WaitForConnectionAsync($limit.Token).GetAwaiter().GetResult()
$hello = Read-Message $discord
if ($hello.client_id -ne "123") { throw "wrong greeting: $($hello | ConvertTo-Json)" }
$ready = [Text.Encoding]::UTF8.GetBytes('{"cmd":"DISPATCH","evt":"READY"}')
$discord.Write([byte[]]([BitConverter]::GetBytes(1) + [BitConverter]::GetBytes($ready.Length) + $ready)); $discord.Flush()
$shown = (Read-Message $discord).args
"Discord was told: $($shown | ConvertTo-Json -Compress -Depth 5)"
if ($shown.pid -ne $game.Id -or -not $shown.activity.name -or $shown.activity.details -ne "NES") { throw "wrong game" }
$shown = (Read-Message $discord).args
"Then Discord was told: $($shown | ConvertTo-Json -Compress -Depth 5)"
if ($shown.activity.assets.large_image -ne $picture -or -not $shown.activity.name) { throw "no box art" }
if ($discord.ReadAsync([byte[]]::new(1), 0, 1, $limit.Token).GetAwaiter().GetResult() -ne 0) { throw "expected the game to hang up" }
$game.WaitForExit()
if ($game.ExitCode) { throw "the game failed with $($game.ExitCode)" }
$discord.Dispose()
"ok"
