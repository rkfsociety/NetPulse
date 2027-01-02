# Real isolated clean installation using the newly published exact asset.
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$Product='NetPulse'
$AppId='038D459A-5E74-4935-938F-7C0651C78D45'
$SetupName='NetPulse-Setup-x64.exe'
$Executable='NetPulse.App.exe'
$MaxSetupBytes=536870912L
$repo='rkfsociety/NetPulse'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_OS -cne 'Windows' -or
    $env:GITHUB_REPOSITORY -cne $repo -or $env:GITHUB_REF -cne 'refs/heads/main') {
    throw 'Только новый изолированный Windows GitHub runner NetPulse.'
}
[xml]$props=Get-Content (Join-Path $PSScriptRoot '..\Directory.Build.props') -Raw
$version=[string]$props.Project.PropertyGroup.Version
$tag="v$version"
$raw=& gh api "repos/$repo/releases/tags/$tag"
if ($LASTEXITCODE -ne 0) { throw 'Новый релиз недоступен.' }
$release=($raw -join "`n") | ConvertFrom-Json
$assets=@($release.assets | Where-Object name -CEQ $SetupName)
if ($release.tag_name -cne $tag -or $release.target_commitish -cne $env:GITHUB_SHA -or
    $release.draft -or $release.prerelease -or $assets.Count -ne 1 -or $assets[0].state -cne 'uploaded' -or
    $assets[0].browser_download_url -cne "https://github.com/$repo/releases/download/$tag/$SetupName" -or
    $assets[0].digest -cnotmatch '^sha256:[a-f0-9]{64}$' -or $assets[0].size -lt 1 -or $assets[0].size -gt $MaxSetupBytes) {
    throw 'Новый релиз не соответствует точному коммиту.'
}
$asset=$assets[0]
$key="HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$AppId}_is1"
$data=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) $Product
if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $data)) { throw 'Требуется чистый тестовый профиль.' }
$work=Join-Path $env:RUNNER_TEMP ("netpulse-seed-acceptance-" + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work) | Out-Null
$logs=Join-Path $work 'Logs'
$target=Join-Path $work 'Installed NetPulse'
$setupPath=Join-Path $work $SetupName
$updates=Join-Path $data 'Updates'
$cache=Join-Path $updates 'rollback-v1'
$pair=Join-Path $cache $version
function Assert-True([bool]$condition,[string]$message) { if (!$condition) { throw $message } }
function Hash([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Invoke-Owned([string]$file,[string[]]$arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new($file)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    foreach($arg in $arguments) { $info.ArgumentList.Add($arg) }
    $process=[Diagnostics.Process]::Start($info)
    try {
        if (!$process.WaitForExit(240000)) { $process.Kill($true); throw 'Тайм-аут изолированного тестового процесса.' }
        if ($process.ExitCode -ne 0) { throw "Код тестового процесса: $($process.ExitCode)." }
    } finally { $process.Dispose() }
}
function Assert-Pair {
    $entries=@([IO.Directory]::EnumerateFileSystemEntries($cache))
    Assert-True ($entries.Count -eq 1 -and $entries[0] -ceq $pair) 'Каталог кэша не содержит единственную текущую пару.'
    $files=@([IO.Directory]::EnumerateFileSystemEntries($pair))
    Assert-True ($files.Count -eq 2) 'Кэш не содержит установщик и receipt.'
    $cached=Join-Path $pair $SetupName
    $receipt=Get-Content -LiteralPath (Join-Path $pair 'receipt.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Assert-True ($receipt.schema -eq 1 -and $receipt.product -ceq $Product -and $receipt.appId -ceq $AppId -and
        $receipt.setupName -ceq $SetupName -and $receipt.assetName -ceq $SetupName -and $receipt.version -ceq $version -and
        $receipt.sourceTag -ceq $tag -and [long]$receipt.byteSize -eq [long]$asset.size -and
        $receipt.sha256 -ceq $asset.digest.Substring(7) -and (Hash $cached) -ceq $receipt.sha256 -and
        ([IO.FileInfo]::new($cached)).Length -eq $asset.size) 'Установленная пара отличается от официального нового релиза.'
    Assert-True (!(Test-Path (Join-Path $updates 'installed-admission-v1.json')) -and
        @(Get-ChildItem -LiteralPath $updates -Filter '.seed-*' -Force).Count -eq 0) 'Seed оставил незавершённое состояние.'
}
& gh release download $tag --repo $repo --pattern $SetupName --dir $work
if ($LASTEXITCODE -ne 0) { throw 'Не удалось скачать точный опубликованный установщик.' }
Assert-True (([IO.FileInfo]::new($setupPath)).Length -eq $asset.size -and (Hash $setupPath) -ceq $asset.digest.Substring(7)) 'SHA-256 установщика не совпала.'
$registered=$false
try {
    Invoke-Owned $setupPath @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS',"/DIR=$target")
    $registered=$true
    $entry=Get-ItemProperty -LiteralPath $key
    $uninstaller=([string]$entry.UninstallString).Trim('"')
    Assert-True ($entry.DisplayVersion -ceq $version -and [IO.Path]::GetDirectoryName($uninstaller) -ceq $target) 'Регистрация seed-установки не совпала.'
    foreach($relative in @($Executable,'helper\NetPulse.Helper.exe')) {
        $path=Join-Path $target $relative
        $fileVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($path)
        $actual=[version]::new($fileVersion.FileMajorPart,$fileVersion.FileMinorPart,$fileVersion.FileBuildPart)
        Assert-True ($actual.ToString(3) -ceq $version) 'Версия установленного файла не совпала.'
    }
    Assert-Pair
    # A bad source with no pair must not create one. Move only the proven test
    # pair out of rollback-v1, then exercise the actual private app entrypoint.
    $saved=Join-Path $updates 'acceptance-saved-pair'
    [IO.Directory]::Move($pair,$saved)
    $bad=Join-Path $work 'invalid-source.exe'
    [IO.File]::WriteAllBytes($bad,[byte[]](1..64))
    $app=Join-Path $target $Executable
    Invoke-Owned $app @('--seed-installed-cache',$bad)
    Assert-True (@([IO.Directory]::EnumerateFileSystemEntries($cache)).Count -eq 0) 'Seed принял неподтверждённый источник.'
    Invoke-Owned $app @('--seed-installed-cache',$setupPath)
    Assert-Pair
    # Exercise exact production archive reader against a real published
    # historical archive, without deleting the original release or faking HTTP.
    $pins=@($release.assets | Where-Object name -CMATCH '^NetPulse-Setup-x64-rollback-([0-9]+\.[0-9]+\.[0-9]+)\.exe$')
    Assert-True ($pins.Count -gt 0) 'Нет архивных установщиков для физической проверки.'
    $archiveAsset=$pins[0]
    $old=([regex]::Match($archiveAsset.name,'rollback-([0-9]+\.[0-9]+\.[0-9]+)\.exe$')).Groups[1].Value
    $tokens=$null; $errors=$null
    $ast=[System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'installed-update.ps1'),[ref]$tokens,[ref]$errors)
    if ($errors.Count) { throw ($errors | Out-String) }
    foreach($name in @('Write-UpdateLog','Get-Sha256','Test-StrictVersion','Assert-RegularPath','Open-SafeDirectory','Read-BoundedJson',
        'New-SetupReceipt','Assert-SetupBytes','Save-BoundedDownload','Get-ArchiveAsset','Save-VerifiedArchivedSetup')) {
        $functions=@($ast.FindAll({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$false))
        if($functions.Count -ne 1) { throw "Нет единственной функции $name." }
        Invoke-Expression $functions[0].Extent.Text
    }
    $archived=Join-Path $work 'verified-archive.exe'
    $receipt=Save-VerifiedArchivedSetup $old $version $archived
    Assert-True ($receipt.version -ceq $old -and $receipt.sha256 -ceq $archiveAsset.digest.Substring(7) -and
        (Hash $archived) -ceq $receipt.sha256) 'Реальные архивные байты не подтверждены.'
    Assert-True (@(Get-Process -Name 'NetPulse.App','NetPulse.Helper' -ErrorAction SilentlyContinue).Count -eq 0) 'Seed неожиданно оставил процессы.'
    Write-Host "Clean install seed, tampered-source refusal, reseed and real archive verified. Version=$version SHA=$($asset.digest)"
} finally {
    if (Test-Path -LiteralPath $key) {
        $candidate=([string](Get-ItemProperty -LiteralPath $key).UninstallString).Trim('"')
        if ([IO.Path]::GetDirectoryName($candidate) -ceq $target -and [IO.Path]::GetFileName($candidate) -match '^unins[0-9]+\.exe$') {
            Invoke-Owned $candidate @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
        }
    }
}
