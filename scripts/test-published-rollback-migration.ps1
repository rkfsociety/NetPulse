param([Parameter(Mandatory)][string]$PublishedRoot,
      [Parameter(Mandatory)][string]$EvidenceDirectory)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_OS -cne 'Windows' -or
    $env:GITHUB_REPOSITORY -cne 'rkfsociety/NetPulse' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch') { throw 'Только ручная проверка в изолированном GitHub Windows runner.' }

$Product = 'NetPulse'
$AppId = '038D459A-5E74-4935-938F-7C0651C78D45'
$SetupName = 'NetPulse-Setup-x64.exe'
$Executable = 'NetPulse.App.exe'
$Version = '0.1.18'
$oldVersion = '0.1.17'
$commit = '8d23e7d3c524fbb13d24cc730e4f66f419a6a70d'
$oldCommit = '4d11eb6c10b66fefd0c3a9bf715e757eca2043e5'
$oldSha = '04d3ffd43adaac7fe2905b79bfaa35ba0931a72f994939dc1390c512ed1b7cae'
$oldSize = 77919910L
$MaxSetupBytes = 536870912L
$published = (Resolve-Path -LiteralPath $PublishedRoot).Path
$source = Join-Path $published 'scripts/installed-update.ps1'
$sourceBlob = & git -C $published rev-parse 'HEAD:scripts/installed-update.ps1'
if ($LASTEXITCODE -ne 0 -or $sourceBlob -cne '71b6cc18e3b1c92debc36e9793da528b4a770ea7') { throw 'Неверный blob опубликованного helper.' }
$dirty = & git -C $published status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Опубликованный fixture изменён.' }
$actual = & git -C $published rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actual -cne $commit) { throw 'Неверный исходный коммит релиза.' }
$release = (& gh api "repos/rkfsociety/NetPulse/releases/tags/v$Version" | ConvertFrom-Json)
if ($LASTEXITCODE -ne 0 -or $release.tag_name -cne "v$Version" -or $release.draft -or $release.prerelease -or
    $release.target_commitish -cne $commit) { throw 'Не подтверждён точный опубликованный релиз.' }
$reference = (& gh api "repos/rkfsociety/NetPulse/git/ref/tags/v$oldVersion" | ConvertFrom-Json)
if ($LASTEXITCODE -ne 0 -or $reference.ref -cne "refs/tags/v$oldVersion" -or
    $reference.object.type -cne 'commit' -or $reference.object.sha -cne $oldCommit) { throw 'Не подтверждён исходный старый тег.' }

$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$AppId}_is1"
$appRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NetPulse'
if (Test-Path -LiteralPath $key -ErrorAction Stop) { throw 'Приложение уже зарегистрировано.' }
if ((Test-Path -LiteralPath $appRoot) -or @(Get-Process -Name 'NetPulse.App','NetPulse.Helper' -ErrorAction SilentlyContinue).Count -ne 0) { throw 'Профиль или процессы NetPulse уже существуют.' }
$work = Join-Path $env:RUNNER_TEMP ("netpulse-published-" + [Guid]::NewGuid().ToString('N'))
$target = Join-Path $work 'Custom install path'
$logs = Join-Path $appRoot 'Logs'
$cacheRoot = Join-Path $appRoot 'Updates\rollback-v1'
[IO.Directory]::CreateDirectory($work) | Out-Null
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
[IO.Directory]::CreateDirectory($evidence) | Out-Null
$evidenceLog = Join-Path $evidence 'migration.txt'

function Record([string]$message) {
    Add-Content -LiteralPath $evidenceLog -Value $message -Encoding utf8
    Write-Host $message
}
function Require([bool]$condition, [string]$message) {
    if (!$condition) { throw $message }
}
function Invoke-OwnedProcess([string]$file, [string[]]$arguments, [int]$timeoutSeconds, [int]$expectedExit = 0) {
    $psi = [Diagnostics.ProcessStartInfo]::new($file)
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    foreach ($arg in $arguments) { $psi.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($psi)
    if (!$process) { throw "Не запущен $file." }
    try {
        if (!$process.WaitForExit($timeoutSeconds * 1000)) { throw "Тайм-аут $file; повторный установщик запрещён." }
        if ($process.ExitCode -ne $expectedExit) { throw "Неожиданный код процесса $($process.ExitCode), ожидался $expectedExit — $file." }
    } finally { $process.Dispose() }
}
function Invoke-Installer([string]$file) {
    Invoke-OwnedProcess $file @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS',"/DIR=$target") 180
}
$updates = Join-Path $appRoot 'Updates'
$marker = Join-Path $updates 'installed-admission-v1.json'
function Assert-NoFilter {
    Require (@(Get-Process -Name 'NetPulse.Helper' -ErrorAction SilentlyContinue).Count -eq 0) 'Неожиданный сетевой помощник.'
    Require ($null -eq (Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name NetPulse -ErrorAction SilentlyContinue)) 'Изменён автозапуск.'
}
function Prepare-FixtureAdmission($process) {
    $expected=Join-Path $target $Executable
    $process.Refresh()
    Require (!$process.HasExited -and [string]::Equals($process.Path,$expected,[StringComparison]::OrdinalIgnoreCase)) 'Неверный процесс fixture.'
    Assert-NoFilter
    Assert-InstalledVersion $oldVersion
    Require (!(Test-Path -LiteralPath $marker)) 'Уже существует admission.'
    [IO.Directory]::CreateDirectory($updates) | Out-Null
    $nonce=[Guid]::NewGuid().ToString('N')
    $data=[ordered]@{schema=1;product=$Product;appId=$AppId;setupName=$SetupName;executable=$Executable;version=$Version;
        previousVersion=$oldVersion;targetDirectory=$target;nonce=$nonce;parentPid=$process.Id;parentStartTicks=$process.StartTime.ToUniversalTime().Ticks}
    $temp=Join-Path $updates ".admission-$nonce.tmp"
    $stream=[IO.File]::Open($temp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $bytes=[Text.UTF8Encoding]::new($false).GetBytes(($data|ConvertTo-Json -Compress));$stream.Write($bytes,0,$bytes.Length);$stream.Flush($true) }
    finally {$stream.Dispose()}
    [IO.File]::Move($temp,$marker)
    return $nonce
}
function Stop-OwnedApp([int]$expectedId = 0) {
    $expected = Join-Path $target $Executable
    $owned = @(Get-Process -Name 'NetPulse.App' -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and [string]::Equals($_.Path,$expected,[StringComparison]::OrdinalIgnoreCase)
    })
    Assert-NoFilter
    if ($expectedId -gt 0) {
        Require ($owned.Count -eq 1 -and $owned[0].Id -eq $expectedId) 'Процесс fixture не совпадает с marker.'
        $admission = Get-Content -LiteralPath $marker -Raw -Encoding utf8 | ConvertFrom-Json
        Require ($owned[0].StartTime.ToUniversalTime().Ticks -eq [long]$admission.parentStartTicks -and $admission.parentPid -eq $expectedId) 'PID/время fixture изменились.'
        $identity = Get-CimInstance Win32_Process -Filter "ProcessId=$expectedId"
        Require ($identity -and [string]::Equals($identity.ExecutablePath,$expected,[StringComparison]::OrdinalIgnoreCase) -and
            $identity.CommandLine -match ('^\s*"?'+[regex]::Escape($expected)+'"?\s*$')) 'Команда процесса fixture не соответствует пассивному приложению.'
    }
    foreach ($p in $owned) {
        try {
            if (!$p.HasExited) { $p.Kill(); Require ($p.WaitForExit(10000)) 'Приложение runner не остановлено.' }
        } finally { $p.Dispose() }
    }
}
function Get-OwnedApp {
    $expected = Join-Path $target $Executable
    $owned = @(Get-Process -Name 'NetPulse.App' -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and [string]::Equals($_.Path,$expected,[StringComparison]::OrdinalIgnoreCase)
    })
    Assert-NoFilter
    Require ($owned.Count -eq 1) 'Ожидался один реальный процесс приложения runner.'
    return $owned[0]
}
function Assert-LogSince([int]$start, [string[]]$markers) {
    $lines = @(Get-Content -LiteralPath (Join-Path $logs 'installed-update.log'))
    Require ($lines.Count -gt $start) 'Нет новых сообщений updater.'
    $segment = $lines[$start..($lines.Count-1)] -join [Environment]::NewLine
    foreach ($marker in $markers) { Require ($segment.Contains($marker)) "Не подтверждён маркер: $marker" }
    return $lines.Count
}
function Invoke-Helper([string]$script, [string[]]$additional, [int]$expectedExit = 0) {
    $windowsPS = Join-Path ([Environment]::GetFolderPath('System')) 'WindowsPowerShell\v1.0\powershell.exe'
    $arguments = @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$script,
        '-Product',$Product,'-AppId',$AppId,'-SetupName',$SetupName,'-Executable',$Executable,
        '-Version',$Version,'-TargetDirectory',$target) + $additional
    Invoke-OwnedProcess $windowsPS $arguments 900 $expectedExit
}
function Assert-NoStages {
    Require (@(Get-ChildItem -LiteralPath $cacheRoot -Force | Where-Object {$_.Name -like '.*'}).Count -eq 0) 'Остался незавершённый stage.'
    Require (!(Test-Path -LiteralPath $marker)) 'Не очищена точная fixture admission.'
}

# Load exact released helper functions without executing its top-level setup.
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
Require ($errors.Count -eq 0) 'Опубликованный helper не разбирается.'
foreach ($function in $ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.FunctionDefinitionAst] }) {
    Invoke-Expression $function.Extent.Text
}

$newSetup = Join-Path $work 'published-current.exe'
$oldSetup = Join-Path $work 'published-archive.exe'
$sentinel = Join-Path $target 'migration-user-data-sentinel.txt'
$completed = $false
try {
    Record "Released helper commit=$commit; historical source=$oldCommit."
    $newReceipt = Save-VerifiedSetup $Version $newSetup $null
    Require ($newReceipt.digestSource -ceq 'github-api') 'Текущий digest не получен из API.'
    $oldReceipt = Save-VerifiedArchivedSetup $oldVersion $Version $oldSetup
    Require ($oldReceipt.sourceTag -ceq "v$oldVersion" -and $oldReceipt.assetName -ceq $SetupName -and
        $oldReceipt.digestSource -ceq 'github-api' -and [long]$oldReceipt.byteSize -eq $oldSize -and
        $oldReceipt.sha256 -ceq $oldSha) 'Неверные точные архивные байты/происхождение.'
    Assert-SetupBytes $oldSetup $oldReceipt
    Record "Live archive fetched by released helper; sourceTag=v$oldVersion; bytes=$oldSize; SHA256=$oldSha."

    # The published release job already physically verified .18 clean install seed.
    # Start instead from a truly cold installed .17 profile to prove archive-backed rollback.
    Invoke-Installer $oldSetup
    Assert-InstalledVersion $oldVersion
    Require (!(Test-Path -LiteralPath (Join-Path $cacheRoot $oldVersion))) 'Нет холодного cache предыдущей версии.'
    [IO.File]::WriteAllText($sentinel,'preserve')
    [IO.Directory]::CreateDirectory($appRoot) | Out-Null
    $dataSentinel = Join-Path $appRoot 'migration-user-data-sentinel.txt'
    [IO.File]::WriteAllText($dataSentinel,'preserve')
    $settingsFile = Join-Path $appRoot 'settings.json'
    [IO.File]::WriteAllText($settingsFile,'{"Mode":0,"DownloadBytesPerSecond":null,"UploadBytesPerSecond":null,"Rules":[],"Autostart":false,"CheckForUpdates":false}',[Text.UTF8Encoding]::new($false))
    Assert-NoFilter
    $oldApp = Start-Process -FilePath (Join-Path $target $Executable) -PassThru
    Require (!$oldApp.WaitForExit(10000)) 'Старая версия не запустилась.'
    $oldPid = $oldApp.Id
    $nonce = Prepare-FixtureAdmission $oldApp
    Record "Fixture admission created for actual passive old app PID=$oldPid; this is not proof of natural UI handoff."
    Stop-OwnedApp $oldPid
    $oldApp.Dispose()

    # A test-only copy of the exact published helper: only old release API 404
    # and health rejection after a genuine ACK are injected. Other API calls,
    # archive download, both Inno installers, health ACK, rollback and old UI
    # liveness are real. No GitHub release or tag is deleted.
    $text = [IO.File]::ReadAllText($source)
    $insertion = @'
class MigrationSynthetic404 : System.Exception {
    [object]$Response
    MigrationSynthetic404() : base('CI exact historical release HTTP 404') {
        $this.Response = [pscustomobject]@{ StatusCode = 404 }
    }
}
function Invoke-RestMethod {
    param([string]$Uri, $Headers, [int]$TimeoutSec)
    if ($Uri -ceq 'https://api.github.com/repos/rkfsociety/NetPulse/releases/tags/v0.1.17') {
        Write-UpdateLog 'CI_INJECTED_OLD_RELEASE_HTTP_404'
        throw [MigrationSynthetic404]::new()
    }
    Microsoft.PowerShell.Utility\Invoke-RestMethod -Uri $Uri -Headers $Headers -TimeoutSec $TimeoutSec
}
'@
    $seam = 'if ($SeedCurrent) {'
    $health = '    Wait-InstalledHealth $stage $nonce $Version $child'
    Require (([regex]::Matches($text,[regex]::Escape($seam))).Count -eq 1) 'Неоднозначная граница seam.'
    Require (([regex]::Matches($text,[regex]::Escape($health))).Count -eq 1) 'Неоднозначная граница health.'
    $modified = $text.Replace($seam,($insertion + [Environment]::NewLine + $seam))
    $modified = $modified.Replace($health,($health + [Environment]::NewLine +
        "    throw 'CI_FORCED_REJECTION_AFTER_REAL_ACK'"))
    $injected = Join-Path $work 'test-fault-helper.ps1'
    [IO.File]::WriteAllText($injected,$modified,[Text.UTF8Encoding]::new($true))
    $faultTokens=$null; $faultErrors=$null
    $null=[System.Management.Automation.Language.Parser]::ParseFile($injected,[ref]$faultTokens,[ref]$faultErrors)
    Require ($faultErrors.Count -eq 0) 'Fault helper не разбирается.'
    $before = @(Get-Content -LiteralPath (Join-Path $logs 'installed-update.log')).Count
    Invoke-Helper $injected @('-ParentId',"$oldPid",'-AdmissionNonce',$nonce,'-SetupPath',$newSetup) 1
    Assert-InstalledVersion $oldVersion
    $rolledBack = Read-ExactCachePair (Join-Path $cacheRoot $oldVersion) $oldVersion
    Assert-SameCacheReceipt $rolledBack $oldReceipt
    Assert-NoStages
    Require (@(Get-ChildItem -LiteralPath $cacheRoot -Force).Count -eq 1 -and
        !(Test-Path -LiteralPath (Join-Path $cacheRoot $Version))) 'После отвергнутого ACK должна остаться только старая пара.'
    $restored = Get-OwnedApp
    $restoredId = $restored.Id
    $nonce = Prepare-FixtureAdmission $restored
    $restored.Dispose()
    Require ([IO.File]::ReadAllText($sentinel) -ceq 'preserve' -and [IO.File]::ReadAllText($dataSentinel) -ceq 'preserve') 'Rollback изменил пользовательские данные.'
    $before = Assert-LogSince $before @('CI_INJECTED_OLD_RELEASE_HTTP_404',
        "Предыдущий установщик проверен из архива официального релиза v$Version.",
        "Регистрация и файл подтверждены: $Version.",'CI_FORCED_REJECTION_AFTER_REAL_ACK',
        "Старая версия $oldVersion восстановлена; процесс оставался жив 10 секунд")
    Record "REAL .17 archive fallback and rollback with ONLY old HTTP404 and post-ACK rejection injected; restored registration/executables/cache; previous process alive PID=$restoredId."

    Stop-OwnedApp $restoredId
    Invoke-Helper $source @('-ParentId',"$restoredId",'-AdmissionNonce',$nonce,'-SetupPath',$newSetup)
    Assert-InstalledVersion $Version
    Require (@(Get-ChildItem -LiteralPath $cacheRoot -Force).Count -eq 2) 'После успешного ACK ожидаются только две точные пары.'
    $prior = Read-ExactCachePair (Join-Path $cacheRoot $oldVersion) $oldVersion
    $current = Read-ExactCachePair (Join-Path $cacheRoot $Version) $Version
    Assert-SameCacheReceipt $prior $oldReceipt
    Assert-SameCacheReceipt $current $newReceipt
    Assert-NoStages
    $running = Get-OwnedApp
    $running.Dispose()
    Require ([IO.File]::ReadAllText($sentinel) -ceq 'preserve' -and [IO.File]::ReadAllText($dataSentinel) -ceq 'preserve') 'Upgrade изменил данные.'
    $null = Assert-LogSince $before @('Предыдущий установщик проверен из локального кэша.',
        "Обновление $oldVersion -> $Version завершено, подтверждён новый процесс PID")
    Record 'REAL unchanged published helper upgrade completed from restored .17 cache, real UI ACK and retained both exact pairs.'
    $completed = $true
} finally {
    # Never perform speculative cleanup after uncertain process/installer failures.
    # Hosted runner is ephemeral; preserve logs for inspection.
    if (Test-Path -LiteralPath (Join-Path $logs 'installed-update.log')) {
        Copy-Item -LiteralPath (Join-Path $logs 'installed-update.log') -Destination (Join-Path $evidence 'installed-update.log')
    }
    if ($completed) {
        Stop-OwnedApp
        $entry = Get-Registration
        $uninstaller = ([string]$entry.UninstallString).Trim('"')
        Invoke-OwnedProcess $uninstaller @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') 180
        Require (!(Test-Path -LiteralPath $key)) 'Деинсталлятор не удалил регистрацию.'
        Require ([IO.File]::ReadAllText($sentinel) -ceq 'preserve' -and [IO.File]::ReadAllText($dataSentinel) -ceq 'preserve') 'Деинсталлятор удалил тестовые данные.'
        Record 'Installed release smoke completed; registration removed, sentinel preserved.'
    }
}
