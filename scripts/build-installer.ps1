param([string]$PublishDirectory, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
$version = $props.Project.PropertyGroup.Version
$compiler = Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (!$compiler) {
    $compiler = @(
        (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (!$compiler) { throw 'Inno Setup compiler not found.' }
$arguments = @("/DAppVersion=$version")
if ($PublishDirectory) { $arguments += "/DPublishDir=$((Resolve-Path $PublishDirectory).Path)" }
if ($OutputDirectory) { $arguments += "/O$((Resolve-Path $OutputDirectory).Path)" }
& $compiler @arguments (Join-Path $root 'installer/NetPulse.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
$setup = Join-Path $(if ($OutputDirectory) { $OutputDirectory } else { Join-Path $root 'dist' }) 'NetPulse-Setup-x64.exe'
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$setup.sha256" -Value "$hash  NetPulse-Setup-x64.exe" -Encoding ascii
