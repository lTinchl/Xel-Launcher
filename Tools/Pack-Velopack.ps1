# Run from a clean checkout with the release load/ resources supplied.
# Keep the output directory between versions so vpk can build deltas.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$Beta
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'XelLauncher.csproj'
$output = [IO.Path]::GetFullPath($OutputDirectory)
$build = Join-Path $root 'obj\velopack'
$publish = Join-Path $build ([Guid]::NewGuid().ToString('N'))
$tools = Join-Path $build 'tools-1.2.161'
$vpk = Join-Path $tools 'vpk.exe'
if (!(Test-Path $vpk)) {
    dotnet tool install vpk --version 1.2.161 --tool-path $tools
    if ($LASTEXITCODE) { throw 'Could not install vpk' }
}
dotnet publish $project -c Release -r win-x64 -p:Version=$Version -p:XelBeta=$($Beta.IsPresent) -p:XelVelopackSmoke=false -o $publish
if ($LASTEXITCODE) { throw 'Publish failed' }
foreach ($file in 'XelLauncher.exe','Lib\7z.dll','Resources\Icon\icon.ico','Resources\PayloadDefaults\EndOfficial','Resources\PayloadDefaults\EndSteam\steam_api64.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $publish $file))) { throw "Missing published resource $file" }
}
$package = if ($Beta) { @('-u','XelLauncherBeta','--channel','beta','--packTitle','XelLauncher') } else { @('-u','XelLauncher') }
& $vpk pack @package -v $Version -p $publish -e XelLauncher.exe -o $output --runtime win-x64 --icon (Join-Path $root 'Resources\Icon\icon.ico')
if ($LASTEXITCODE) { throw 'Packaging failed' }
if ($Beta) { return }
# Preserve the release attachment naming convention used by the legacy client and CNB.
$index = Join-Path $output 'assets.win.json'
$assets = Get-Content -LiteralPath $index -Raw | ConvertFrom-Json
foreach ($suffix in 'Setup.exe','Portable.zip') {
    $old = "XelLauncher-win-$suffix"
    $new = "XelLauncher-$Version-$suffix"
    Move-Item -LiteralPath (Join-Path $output $old) -Destination (Join-Path $output $new) -Force
    foreach ($item in $assets) {
        if ($item.RelativeFileName -eq $old) { $item.RelativeFileName = $new }
    }
}
[IO.File]::WriteAllText($index, ($assets | ConvertTo-Json -Compress))
