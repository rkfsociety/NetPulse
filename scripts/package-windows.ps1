param([string]$Configuration = 'Release', [string]$OutputRoot = '.')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root
[xml]$props = Get-Content Directory.Build.props -Raw
$version = $props.Project.PropertyGroup.Version
$base = [IO.Path]::GetFullPath((Join-Path $root $OutputRoot))
$out = Join-Path $base 'publish'
$dist = Join-Path $base 'dist'
$app = Join-Path $out 'standalone'
$module = Join-Path $out 'module'
if ((Test-Path $app) -or (Test-Path $module)) {
    throw 'Каталоги publish/standalone и publish/module должны отсутствовать перед упаковкой.'
}
function Invoke-Dotnet([string[]]$arguments) {
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet завершился с кодом $LASTEXITCODE" }
}
Invoke-Dotnet @('publish', 'src/NetPulse.App', '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true', '-o', $app)
Invoke-Dotnet @('publish', 'src/NetPulse.Helper', '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true', '-o', "$app/helper")
Invoke-Dotnet @('build', 'src/NetPulse.PulseModule', '-c', $Configuration)
New-Item -ItemType Directory -Force $module, $dist | Out-Null
$built = "src/NetPulse.PulseModule/bin/$Configuration/net10.0"
foreach ($name in @('NetPulse.PulseModule.dll', 'NetPulse.PulseModule.deps.json', 'NetPulse.Core.dll', 'module.json')) {
    Copy-Item -LiteralPath (Join-Path $built $name) -Destination $module
}
Copy-Item -LiteralPath "$app/helper" -Destination "$module/helper" -Recurse
foreach ($directory in @($app, $module)) { Copy-Item THIRD-PARTY-NOTICES.md -Destination $directory }
Compress-Archive -Path "$app/*" -DestinationPath "$dist/NetPulse-win-x64.zip"
Compress-Archive -Path "$module/*" -DestinationPath "$dist/netpulse-module-$version-win-x64.zip"
Copy-Item src/NetPulse.PulseModule/module.json "$dist/netpulse-module-$version.manifest.json"
Get-ChildItem "$dist/*.zip" | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath ($_.FullName + '.sha256') -Value "$hash  $($_.Name)" -Encoding ascii
}
