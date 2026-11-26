
param([string]$MsBuild)
$ErrorActionPreference='Stop'
if (-not $MsBuild) {
    $vswhere = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio with the MSFS 2024 SDK toolset is required.' }
    $MsBuild = & $vswhere -latest -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    if (!$MsBuild) { throw 'MSBuild was not found.' }
}
& $MsBuild (Join-Path $PSScriptRoot 'EfbRoute.vcxproj') /nologo /p:Configuration=Release /p:Platform=MSFS /v:minimal
if ($LASTEXITCODE) { throw 'EFB route bridge build failed.' }
$root = Split-Path $PSScriptRoot -Parent
$package = Join-Path $root 'dist\wsg-stream-feeder-efb-route'
$modules = Join-Path $package 'modules'
New-Item -ItemType Directory -Path $modules -Force | Out-Null
$relative = 'modules/WsgStreamFeederEfbRoute.wasm'
$file = Join-Path $package $relative
Copy-Item -LiteralPath (Join-Path $root 'build\sim-bridge\WsgStreamFeederEfbRoute.wasm') -Destination $file
$item = Get-Item -LiteralPath $file
$utf8 = [System.Text.UTF8Encoding]::new($false)
$manifest = [ordered]@{ dependencies=@(); content_type='MISC'; title='WSG Stream Feeder EFB Route'; manufacturer=''; creator='WeSimGlide'; package_version='0.1.0'; minimum_game_version='1.0.0'; release_notes=@{neutral=@{LastUpdate='';OlderHistory=''}} }
$layout = @{content=@(@{path=$relative;size=$item.Length;date=$item.LastWriteTimeUtc.ToFileTimeUtc()})}
[IO.File]::WriteAllText((Join-Path $package 'manifest.json'), ($manifest | ConvertTo-Json -Depth 8), $utf8)
[IO.File]::WriteAllText((Join-Path $package 'layout.json'), ($layout | ConvertTo-Json -Depth 8), $utf8)
Write-Output "EFB helper package: $package"
