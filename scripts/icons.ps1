<#
.SYNOPSIS
Draws the app icon in all sizes from assets\icon.svg, using Microsoft Edge.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'src\Wintools.App\Assets'
$svg = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $root 'assets\icon.svg')))
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Microsoft Edge was not found.' }

New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item (Join-Path $out 'App.*') -Force -ErrorAction SilentlyContinue
$temporary = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "wintools-icon-$([guid]::NewGuid())")

function Render([int]$size) {
    $page = Join-Path $temporary "$size.html"
    $image = Join-Path $temporary "$size.png"
    Set-Content $page "<!doctype html><style>html,body{margin:0;overflow:hidden}img{display:block}</style><img width=$size height=$size src='data:image/svg+xml;base64,$svg'>"
    # Small windows get a minimum size, so the picture is cut out by the screenshot of a page of exactly that size.
    Start-Process $edge -Wait -WindowStyle Hidden -ArgumentList '--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1',
        '--default-background-color=00000000', "--user-data-dir=`"$temporary\profile`"", "--window-size=$size,$size", "--screenshot=`"$image`"", "file:///$($page -replace '\\', '/')"
    for ($i = 0; $i -lt 100 -and -not (Test-Path $image); $i++) { Start-Sleep -Milliseconds 100 }
    , [IO.File]::ReadAllBytes($image)
}

try {
    $sizes = 16, 20, 24, 32, 40, 48, 64, 256
    $images = $sizes | ForEach-Object { , (Render $_) }
    [IO.File]::WriteAllBytes((Join-Path $out 'App.png'), $images[-1])

    $writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $out 'App.ico')))
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $side = [byte]($sizes[$i] % 256) # 0 stands for 256.
        $writer.Write($side); $writer.Write($side); $writer.Write([uint16]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    $images | ForEach-Object { $writer.Write([byte[]]$_) }
    $writer.Dispose()
}
finally {
    Remove-Item $temporary -Recurse -Force -ErrorAction SilentlyContinue
}
