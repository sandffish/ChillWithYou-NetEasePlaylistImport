param([string]$GameDirectory = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath (Join-Path $GameDirectory 'Chill With You.exe'))) {
    throw 'Select the Chill with You Lo-Fi Story game directory.'
}
if (!(Test-Path -LiteralPath (Join-Path $GameDirectory 'BepInEx/core/BepInEx.dll'))) {
    throw 'Install BepInEx 5 x64 Mono and start the game once before installing this mod.'
}
if (Get-Process -Name 'Chill With You' -ErrorAction SilentlyContinue) {
    throw 'Close the game before installing.'
}
$source = Join-Path $PSScriptRoot 'BepInEx/plugins/NetEasePlaylistImport/NetEasePlaylistImport.dll'
$destination = Join-Path $GameDirectory 'BepInEx/plugins/NetEasePlaylistImport'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Copy-Item -LiteralPath $source -Destination $destination -Force
Write-Output 'Installed NetEase Playlist Import. Start the game to use it.'
