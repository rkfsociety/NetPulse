param([string]$OutputRoot = '.')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
[xml]$props = Get-Content "$root/Directory.Build.props" -Raw
$version = $props.Project.PropertyGroup.Version
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($name in @("netpulse-module-$version-win-x64.zip", 'NetPulse-win-x64.zip')) {
    $path = Join-Path (Join-Path (Join-Path $root $OutputRoot) 'dist') $name
    $expected = (Get-Content -LiteralPath "$path.sha256" -Raw).Split(' ')[0]
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) {
        throw "Неверная контрольная сумма $name."
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $entries = $archive.Entries.FullName
        $required = @('helper/NetPulse.Helper.exe', 'helper/WinDivert.dll', 'helper/WinDivert64.sys', 'helper/WinDivert-LICENSE.txt')
        $required += if ($name.StartsWith('netpulse-module')) {
            @('module.json', 'NetPulse.PulseModule.dll', 'NetPulse.Core.dll')
        } else { @('NetPulse.App.exe') }
        foreach ($entry in $required) {
            if ($entry -notin $entries) { throw "В $name отсутствует $entry." }
        }
        if ($name.StartsWith('netpulse-module') -and 'PCPulse.Contracts.dll' -in $entries) {
            throw 'Модуль не должен содержать копию контракта хоста.'
        }
        Write-Host "Проверен $name"
    }
    finally { $archive.Dispose() }
}
