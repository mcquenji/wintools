<#
.SYNOPSIS
Builds the installer and the update package into artifacts\releases. Packages of earlier versions that are already
there become the base of a small delta update.
#>
param([string]$Version = (Get-Content (Join-Path $PSScriptRoot '..\version.txt') -Raw).Trim())

$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $build = 'artifacts\app'
    if (Test-Path $build) { Remove-Item $build -Recurse -Force }
    dotnet publish src\Wintools.App -c Release -r win-x64 -p:Platform=x64 -p:PublishReadyToRun=true "-p:Version=$Version" -o $build
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

    dotnet tool restore
    # The ID names the install folder in %LOCALAPPDATA%. It must differ from Wintools, where the app keeps its data.
    dotnet vpk pack --packId McQuenji.Wintools --packVersion $Version --packDir $build --mainExe Wintools.exe `
        --packTitle Wintools --packAuthors McQuenji --icon src\Wintools.App\Assets\App.ico `
        --shortcuts StartMenuRoot --noPortable --outputDir artifacts\releases
    if ($LASTEXITCODE -ne 0) { throw 'Packing failed.' }
}
finally {
    Pop-Location
}
