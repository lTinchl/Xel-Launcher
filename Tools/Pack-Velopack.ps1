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
$iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (!$iscc) {
    $inno = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object DisplayName -like 'Inno Setup*' | Select-Object -First 1
    if ($inno.InstallLocation) { $iscc = Join-Path $inno.InstallLocation 'ISCC.exe' }
}
if (!$iscc -or !(Test-Path -LiteralPath $iscc)) { throw 'Inno Setup 6 (ISCC.exe) is required.' }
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
foreach ($file in 'XelLauncher.exe','Lib\7z.dll','Resources\Icon\icon.ico','Data\load\EndOfficial','Data\load\EndSteam\steam_api64.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $publish $file))) { throw "Missing published resource $file" }
}
# Keep the online-managed channels out of Velopack releases.
$initialData = "$publish-data"
Move-Item -LiteralPath "$publish\Data" -Destination $initialData
Move-Item -LiteralPath "$initialData\load\EndSteam" -Destination "$publish\EndSteam"
$package = if ($Beta) { @('-u','XelLauncherBeta','--channel','beta','--packTitle','XelLauncher') } else { @('-u','XelLauncher') }
# The launcher stub inherits ApplicationIcon. Passing --icon also brands Update.exe.
& $vpk pack @package -v $Version -p $publish -e XelLauncher.exe -o $output --runtime win-x64
if ($LASTEXITCODE) { throw 'Packaging failed' }
$prefix = if ($Beta) { "XelLauncherBeta-beta" } else { "XelLauncher-win" }
$portable = "$publish-portable"
$archive = Join-Path $output "$prefix-Portable.zip"
Move-Item -LiteralPath (Join-Path $output "$prefix-Setup.exe") -Destination "$publish-Setup.exe"
Move-Item -LiteralPath $archive -Destination "$publish-Portable.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory("$publish-Portable.zip", $portable)
Move-Item -LiteralPath $initialData -Destination "$portable\Data"
Move-Item -LiteralPath "$portable\current\EndSteam" -Destination "$portable\Data\load\EndSteam"
foreach ($file in '.portable','XelLauncher.exe','Update.exe','current\sq.version','current\XelLauncher.exe','Data\load\EndSteam\steam_api64.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $portable $file))) { throw "Missing portable file $file" }
}
[IO.Compression.ZipFile]::CreateFromDirectory($portable, $archive)
$options = if ($Beta) { "/DBeta" } else { "/FXelLauncher-$Version-Setup" }
& $iscc /Qp $options "/DMyAppVersion=$Version" "/DPortableDir=$portable" "/O$output" (Join-Path $root 'XelLauncher.iss')
if ($LASTEXITCODE) { throw 'Inno Setup failed' }
if ($Beta) { return }
# Preserve the release attachment naming convention used by the legacy client and CNB.
$index = Join-Path $output 'assets.win.json'
$assets = Get-Content -LiteralPath $index -Raw | ConvertFrom-Json
foreach ($suffix in 'Setup.exe','Portable.zip') {
    $old = "XelLauncher-win-$suffix"
    $new = "XelLauncher-$Version-$suffix"
    if ($suffix -eq 'Portable.zip') {
        Move-Item -LiteralPath (Join-Path $output $old) -Destination (Join-Path $output $new) -Force
    }
    foreach ($item in $assets) {
        if ($item.RelativeFileName -eq $old) { $item.RelativeFileName = $new }
    }
}
[IO.File]::WriteAllText($index, ($assets | ConvertTo-Json -Compress))
