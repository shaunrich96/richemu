# Two copies of the finished program find each other and play one game together, through their real windows.
# usage: play-together.ps1 <RichEMU.exe> <folder with the test games>
param([string]$App, [string]$Roms)
$ErrorActionPreference = "Stop"
$App = (Resolve-Path $App).Path
$work = Join-Path ([IO.Path]::GetTempPath()) "play-together"
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
function Check($ok, $what) { if ($ok) { "ok: $what" } else { throw "FAILED: $what" } }

function Open-Copy($name, $library, $game) {
  $env:RICHEMU_HOME = "$work\$name"; $env:RICHEMU_APP_SCRIPT = $library; $env:RICHEMU_TEST_SCRIPT = $game
  $env:RICHEMU_TEST_REPORT = "$work\$name.txt"
  New-Item $env:RICHEMU_HOME -ItemType Directory -Force | Out-Null
  $p = Start-Process $App -PassThru -RedirectStandardError "$work\$name-library.txt"
  $null = $p.Handle
  $p
}

$env:RICHEMU_TEST_WINDOWED = "1"; $env:RICHEMU_LOG = "1"
foreach ($rom in "Nes.nes", "Snes.sfc", "Genesis.md") {
  New-Item "$work\games" -ItemType Directory -Force | Out-Null
  Remove-Item "$work\games\*"
  Copy-Item "$Roms\$rom" "$work\games"
  $host1 = Open-Copy "host-$rom" "1000:folder $work\games; 1500:wait Play with someone nearby; 1500:click Play with someone nearby; 3500:words $work\words.txt; 3600:wait Start; 3700:click Start; 30000:quit" "12000:expect game; 12500:quit"
  $guest = Open-Copy "guest-$rom" "1000:folder $work\games; 1500:click Join a nearby game; 1600:wait 1 of; 1700:click 1 of; 30000:quit" "2000:down button:South; 4000:up button:South; 5000:down button:Back; 5000:down button:Start; 6200:up button:Back; 6200:up button:Start; 6400:expect menu; 7000:down button:South; 7200:up button:South; 8000:expect game; 40000:quit"
  foreach ($p in $host1, $guest) { Check $p.WaitForExit(90000) "a copy closed by itself" }
  $a = Get-Content "$work\host-$rom.txt" -Raw; $b = Get-Content "$work\guest-$rom.txt" -Raw
  $report = 'together: player (\d), (\d+) frames, (\d+) matches, (\d+) repairs, delay (\d+)'
  "host:  $a"; "guest: $b"
  Check ($a -match $report) "$rom host played"
  $frames = [int]$Matches[2]
  Check ($b -match $report) "$rom guest played"
  Check ($Matches[1] -eq "2" -and [Math]::Abs([int]$Matches[2] - $frames) -le 20 -and $frames -gt 300) "$rom ran equally far on both ($frames and $($Matches[2]) frames)"
  Check ([int]$Matches[3] -ge 8 -and $Matches[4] -eq "0") "$rom stayed the same on both ($($Matches[3]) comparisons)"
  "::notice title=Together $rom::$($Matches[0])"
}
Get-Content "$work\*-library.txt"
$words = (Get-Content "$work\words.txt") -match "same network"
"::notice title=Wi-Fi Direct here::$($words -join ' ')"
# These machines have no Wi-Fi, so this shows that the Wi-Fi part starts, asks Windows, and explains the answer.
Check ("$words" -match "Wi-Fi") "the Wi-Fi Direct part is included and was asked"
