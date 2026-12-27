param([Parameter(Mandatory)][ValidateSet('LegacyUi','ModernSuccess','ModernRejectHealth')][string]$Scenario)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_OS -cne 'Windows' -or
    $env:GITHUB_REPOSITORY -cne 'rkfsociety/NetPulse' -or $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or
    $env:GITHUB_REF -cne 'refs/heads/main' -or [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP) -or
    $PSVersionTable.PSEdition -cne 'Desktop') {
    throw 'Только изолированный Windows GitHub runner, ручная проверка main.'
}
$Product = 'NetPulse'
$AppId = '038D459A-5E74-4935-938F-7C0651C78D45'
$SetupName = 'NetPulse-Setup-x64.exe'
$Executable = 'NetPulse.App.exe'
$A = '0.1.16'
$B = '0.1.17'
$pins = @{
    '0.1.16' = @{ commit='546d87fc6fde969635f4e3a596dcc9869e284245'; size=77898066L; sha='0c4032f3f86ce056cc4e0c9934edb9431acc6d480dbce9d34af21b1f254ec8b1'; sideSize=90L; sideSha='7f4a0d3900401ac2967bcbbf75d755df552feae1e5b9cab1c560cfdbe71d9e26' }
    '0.1.17' = @{ commit='4d11eb6c10b66fefd0c3a9bf715e757eca2043e5'; size=77919910L; sha='04d3ffd43adaac7fe2905b79bfaa35ba0931a72f994939dc1390c512ed1b7cae'; sideSize=90L; sideSha='35a004f334e3273b3c9cd8bcb040f22cb8973ed11b16a18c1c5989f2ddeecfd4' }
}
$root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NetPulse'
$updates = Join-Path $root 'Updates'
$cache = Join-Path $updates 'rollback-v1'
$marker = Join-Path $updates 'installed-admission-v1.json'
$logs = Join-Path $root 'Logs'
$logPath = Join-Path $logs 'installed-update.log'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{$AppId}_is1"
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$work = Join-Path ([IO.Path]::GetFullPath($env:RUNNER_TEMP)) ('netpulse-integration-' + [Guid]::NewGuid().ToString('N'))
$target = Join-Path $work 'Custom install path'
$targetExe = Join-Path $target $Executable
$setupArg = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /DIR="' + $target + '"'
$legacy = $Scenario -ceq 'LegacyUi'
$reject = $Scenario -ceq 'ModernRejectHealth'
$settled = $false
$helper = $null
$app = $null
$child = $null
$legacyHelper = $null
function Assert-True([bool]$condition,[string]$message) { if (!$condition) { throw $message } }
function Assert-Directory([string]$path) {
    $directory = [IO.DirectoryInfo]::new([IO.Path]::GetFullPath($path))
    while ($null -ne $directory) {
        $attr = [IO.File]::GetAttributes($directory.FullName)
        if (($attr -band [IO.FileAttributes]::Directory) -eq 0 -or ($attr -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Небезопасный каталог fixture.' }
        $directory = $directory.Parent
    }
}
function Assert-File([string]$path) {
    Assert-Directory ([IO.Path]::GetDirectoryName($path))
    $attr = [IO.File]::GetAttributes($path)
    Assert-True (($attr -band ([IO.FileAttributes]::Directory -bor [IO.FileAttributes]::ReparsePoint)) -eq 0) 'Небезопасный файл fixture.'
}
function Hash([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Invoke-GhJson([string[]]$arguments) {
    $result = & gh @arguments
    if ($LASTEXITCODE -ne 0) { throw 'GitHub API недоступен.' }
    return ($result -join "`n" | ConvertFrom-Json)
}
function Assert-LatestB {
    $release = Invoke-GhJson @('api','repos/rkfsociety/NetPulse/releases/latest')
    Assert-True ($release.tag_name -ceq "v$B" -and $release.target_commitish -ceq $pins[$B].commit -and
        !$release.draft -and !$release.prerelease) 'Legacy UI не запускается: latest не является закреплённым B.'
}
function Get-PinnedSetup([string]$version) {
    $pin = $pins[$version]
    $tag = Invoke-GhJson @('api',"repos/rkfsociety/NetPulse/git/ref/tags/v$version")
    $release = Invoke-GhJson @('api',"repos/rkfsociety/NetPulse/releases/tags/v$version")
    Assert-True ($tag.object.type -ceq 'commit' -and $tag.object.sha -ceq $pin.commit -and
        $release.tag_name -ceq "v$version" -and $release.target_commitish -ceq $pin.commit -and
        !$release.draft -and !$release.prerelease) 'Неверный закреплённый тег или релиз.'
    $asset = @($release.assets | Where-Object name -CEQ $SetupName)
    $side = @($release.assets | Where-Object name -CEQ "$SetupName.sha256")
    $url = "https://github.com/rkfsociety/NetPulse/releases/download/v$version/$SetupName"
    Assert-True ($asset.Count -eq 1 -and $side.Count -eq 1 -and $asset[0].browser_download_url -ceq $url -and
        $side[0].browser_download_url -ceq "$url.sha256" -and $asset[0].state -ceq 'uploaded' -and
        $side[0].state -ceq 'uploaded' -and $asset[0].size -eq $pin.size -and $side[0].size -eq $pin.sideSize -and
        $asset[0].digest -ceq ('sha256:' + $pin.sha) -and $side[0].digest -ceq ('sha256:' + $pin.sideSha)) 'Метаданные fixture изменены.'
    $folder = Join-Path $work $version
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    Assert-Directory $folder
    & gh release download "v$version" --repo rkfsociety/NetPulse --pattern $SetupName --pattern "$SetupName.sha256" --dir $folder | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Не удалось скачать официальные fixture.' }
    $file = Join-Path $folder $SetupName
    $sum = "$file.sha256"
    Assert-File $file; Assert-File $sum
    $content = [IO.File]::ReadAllText($sum,[Text.UTF8Encoding]::new($false,$true)).Trim()
    $pattern = '^([a-fA-F0-9]{64})\s+\*?' + [regex]::Escape($SetupName) + '$'
    $match = [regex]::Match($content,$pattern)
    Assert-True (([IO.FileInfo]::new($file)).Length -eq $pin.size -and ([IO.FileInfo]::new($sum)).Length -eq $pin.sideSize -and
        (Hash $file) -ceq $pin.sha -and (Hash $sum) -ceq $pin.sideSha -and $match.Success -and
        $match.Groups[1].Value -ieq $pin.sha) 'Байты или sidecar fixture не совпадают.'
    return $file
}
function Invoke-OwnedInstaller([string]$file,[string]$arguments) {
    Assert-File $file
    $process = Start-Process -FilePath $file -ArgumentList $arguments -PassThru
    try {
        Assert-True ($process.WaitForExit(180000)) 'Установщик fixture не завершён; не запускаем другой.'
        Assert-True ($process.ExitCode -eq 0) 'Установщик fixture завершился ошибкой.'
    } finally { $process.Dispose() }
}
function Assert-Installed([string]$version) {
    $reg = Get-ItemProperty -LiteralPath $key
    $uninstaller = ([string]$reg.UninstallString).Trim('"')
    Assert-True ($reg.DisplayVersion -ceq $version -and [string]::Equals([IO.Path]::GetDirectoryName($uninstaller),$target,[StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($uninstaller) -cmatch '^unins[0-9]+\.exe$') 'Реестр fixture не соответствует версии или пути.'
    Assert-File $uninstaller
    foreach ($relative in @($Executable,'helper\NetPulse.Helper.exe')) {
        $file = Join-Path $target $relative
        Assert-File $file
        $actual = [Diagnostics.FileVersionInfo]::GetVersionInfo($file)
        $expected = [version]$version
        Assert-True ($actual.FileMajorPart -eq $expected.Major -and $actual.FileMinorPart -eq $expected.Minor -and
            $actual.FileBuildPart -eq $expected.Build) "Неверная версия $relative."
    }
    return $uninstaller
}
function Assert-OwnedProcess($process) {
    $process.Refresh()
    Assert-True (!$process.HasExited -and [string]::Equals($process.Path,$targetExe,[StringComparison]::OrdinalIgnoreCase)) 'Процесс не принадлежит точному fixture.'
}
function Wait-OwnedWindow($process) {
    $deadline = [DateTime]::UtcNow.AddSeconds(35)
    while ([DateTime]::UtcNow -lt $deadline) {
        Assert-OwnedProcess $process
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            $element = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            if ($element -and $element.Current.ProcessId -eq $process.Id -and !$element.Current.IsOffscreen) { return $element }
        }
        Start-Sleep -Milliseconds 200
    }
    throw 'Нет видимого реального окна fixture.'
}
function Find-Named($scope,[string]$name,[int]$processId,[bool]$enabled=$true,[int]$seconds=20,$controlType=$null) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $matches = @($scope.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition) | Where-Object {
                ($processId -eq 0 -or $_.Current.ProcessId -eq $processId) -and !$_.Current.IsOffscreen -and
                    (!$enabled -or $_.Current.IsEnabled) -and ($null -eq $controlType -or $_.Current.ControlType -eq $controlType)
            })
            if ($matches.Count -eq 1) { return $matches[0] }
            if ($matches.Count -gt 1) { throw "Неоднозначный UIA элемент: $name" }
        } catch [System.Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 150
    }
    throw "Не найден единственный доступный UIA элемент: $name"
}
function Invoke-ExactButton($scope,[string]$name,[int]$processId,[int]$seconds=20) {
    $element = Find-Named $scope $name $processId $true $seconds ([System.Windows.Automation.ControlType]::Button)
    Assert-True ($element.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) "Не кнопка: $name"
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}
function Stop-OwnedNatural($process) {
    Assert-OwnedProcess $process
    # NetPulse's CloseMainWindow hides it, so do not equate window close to exit.
    # Right click only the uniquely identified own tray button on this disposable runner.
    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
    try { $tray = Find-Named $desktop 'NetPulse' 0 $true 5 ([System.Windows.Automation.ControlType]::Button) }
    catch {
        # The Windows taskbar may hide notified icons. Only the exact shell
        # overflow button is permitted; never search by coordinates or guess.
        $overflow = Find-Named $desktop 'Show hidden icons' 0 $true 5
        Assert-True ($overflow.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) 'Не кнопка области уведомлений.'
        $overflow.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $tray = Find-Named $desktop 'NetPulse' 0 $true 8 ([System.Windows.Automation.ControlType]::Button)
    }
    Assert-True ($tray.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) 'Не кнопка трея NetPulse.'
    $point = $tray.GetClickablePoint()
    $hit = [System.Windows.Automation.AutomationElement]::FromPoint($point)
    Assert-True ([System.Windows.Automation.Automation]::Compare($tray,$hit)) 'Точка не принадлежит указанному значку NetPulse.'
    [NetPulseFixtureMouse]::RightClick([int]$point.X,[int]$point.Y)
    $exit = Find-Named $desktop 'Выход' $process.Id $true 10
    $exit.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Assert-True ($process.WaitForExit(15000) -and $process.ExitCode -eq 0) 'Штатный выход NetPulse не подтверждён.'
}
function Stop-OwnedModernParent($process,$updater,$admission,[string]$settingsFile,[string]$settingsHash) {
    try {
        Stop-OwnedNatural $process
        Write-Host 'Modern fixture: A завершился через штатный UI Exit.'
        return
    } catch {
        # This is isolated test preparation, NOT a production handoff success.
        # The real legacy UI case already exercises natural parent shutdown.
        # Never kill a process that merely happens to have the expected name.
        if ($process.HasExited) { throw 'Штатный выход A не подтверждён; процесс уже завершён.' }
        Assert-OwnedProcess $process
        $null = Assert-Installed $A
        Assert-NoFilter
        Assert-True (!$updater.HasExited -and $process.Id -eq $admission.parentPid -and
            $process.StartTime.ToUniversalTime().Ticks -eq $admission.parentStartTicks -and
            (Hash $settingsFile) -ceq $settingsHash) 'Подготовка fixture изменилась; завершение A запрещено.'
        $identity = Get-CimInstance Win32_Process -Filter "ProcessId=$($process.Id)"
        $expectedCommand = '^\s*"?' + [regex]::Escape($targetExe) + '"?\s*$'
        Assert-True ($null -ne $identity -and $identity.ProcessId -eq $admission.parentPid -and
            [string]::Equals($identity.ExecutablePath,$targetExe,[StringComparison]::OrdinalIgnoreCase) -and
            $identity.CommandLine -match $expectedCommand) 'Команда процесса fixture не соответствует пассивному A.'
        # Recheck the retained exact process handle and no filter immediately
        # before terminating only this passive A on the disposable runner.
        Assert-OwnedProcess $process
        Assert-True ($process.StartTime.ToUniversalTime().Ticks -eq $admission.parentStartTicks) 'PID fixture изменился.'
        Assert-NoFilter
        Write-Host "Modern fixture: штатный UI Exit недоступен; искусственно завершаю только пассивный A PID $($process.Id). Это не доказательство штатного handoff."
        $process.Kill()
        Assert-True ($process.WaitForExit(10000)) 'Тестовый A не завершился.'
        Assert-NoFilter
    }
}
function Stop-OwnedTeardown($process) {
    if (!$process -or $process.HasExited) { return }
    try { Stop-OwnedNatural $process }
    catch {
        # Cleanup only after proven settled update, and only the exact fixture.
        Assert-OwnedProcess $process
        $process.Kill()
        Assert-True ($process.WaitForExit(10000)) 'Процесс fixture не завершён.'
    }
}
function Assert-NoFilter {
    Assert-True (@(Get-Process -Name 'NetPulse.Helper' -ErrorAction SilentlyContinue).Count -eq 0) 'Неожиданный сетевой помощник; проверка остановлена.'
    Assert-True ($null -eq (Get-ItemProperty -LiteralPath $runKey -Name NetPulse -ErrorAction SilentlyContinue)) 'Изменён автозапуск; проверка остановлена.'
}
function Read-FixtureLog {
    Assert-File $logPath
    Assert-True (([IO.FileInfo]::new($logPath)).Length -le 131072) 'Некорректный объём журнала fixture.'
    return [IO.File]::ReadAllText($logPath)
}
function Assert-Pair([string]$version) {
    $directory = Join-Path $cache $version
    Assert-Directory $directory
    $file = Join-Path $directory $SetupName
    $receiptPath = Join-Path $directory 'receipt.json'
    Assert-File $file; Assert-File $receiptPath
    Assert-True (([IO.FileInfo]::new($receiptPath)).Length -le 8192) 'Некорректный receipt.'
    $receipt = [IO.File]::ReadAllText($receiptPath) | ConvertFrom-Json
    $pin = $pins[$version]
    Assert-True (@([IO.Directory]::EnumerateFileSystemEntries($directory)).Count -eq 2 -and $receipt.schema -eq 1 -and
        $receipt.product -ceq $Product -and $receipt.appId -ceq $AppId -and $receipt.setupName -ceq $SetupName -and
        $receipt.assetName -ceq $SetupName -and $receipt.version -ceq $version -and $receipt.sourceTag -ceq "v$version" -and
        $receipt.byteSize -eq $pin.size -and $receipt.sha256 -ceq $pin.sha -and
        ([IO.FileInfo]::new($file)).Length -eq $pin.size -and (Hash $file) -ceq $pin.sha) 'Кэш fixture не соответствует официальной паре.'
}
function Assert-CacheSet([string[]]$versions) {
    Assert-True (@([IO.Directory]::EnumerateFileSystemEntries($cache)).Count -eq $versions.Count) 'Неверный состав кэша.'
    foreach ($v in $versions) { Assert-Pair $v }
}
Assert-True (!(Test-Path -LiteralPath $key) -and ![IO.Directory]::Exists($root) -and ![IO.File]::Exists($root) -and
    @(Get-Process -Name 'NetPulse.App','NetPulse.Helper' -ErrorAction SilentlyContinue).Count -eq 0) 'Runner не чистый.'
Assert-NoFilter
Assert-Directory $env:RUNNER_TEMP
Assert-True (!(Test-Path -LiteralPath $work)) 'Fixture уже существует.'
[IO.Directory]::CreateDirectory($work) | Out-Null
Assert-Directory $work
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NetPulseFixtureMouse {
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    public static void RightClick(int x,int y) {
        if(!SetCursorPos(x,y)) throw new InvalidOperationException("SetCursorPos failed.");
        mouse_event(0x0008,0,0,0,UIntPtr.Zero);
        mouse_event(0x0010,0,0,0,UIntPtr.Zero);
    }
}
'@
try {
    # The independent fixture checkouts must map to exact immutable commits
    # and the helper source blob, with no working-tree modifications.
    $sourceA = Join-Path $env:GITHUB_WORKSPACE 'fixture-a'
    $sourceB = Join-Path $env:GITHUB_WORKSPACE 'fixture-b'
    foreach ($fixture in @(@{root=$sourceA;version=$A;blob='e2acc68f15ab1598f0c59ee2b681c443d3d951f5'},
        @{root=$sourceB;version=$B;blob='fe0df5855d7a7578ae6737a3a713f68c3b1a98f7'})) {
        $head = & git -C $fixture.root rev-parse HEAD
        Assert-True ($LASTEXITCODE -eq 0 -and $head -ceq $pins[$fixture.version].commit) 'Неверный checkout исходника fixture.'
        $blob = & git -C $fixture.root rev-parse 'HEAD:scripts/installed-update.ps1'
        Assert-True ($LASTEXITCODE -eq 0 -and $blob -ceq $fixture.blob) 'Неверный исходник helper fixture.'
        $dirty = & git -C $fixture.root status --porcelain
        Assert-True ($LASTEXITCODE -eq 0 -and !$dirty) 'Исходник fixture модифицирован.'
    }
    $old = Get-PinnedSetup $A
    $new = Get-PinnedSetup $B
    Invoke-OwnedInstaller $old $setupArg
    $null = Assert-Installed $A
    $sentinel = Join-Path $target 'installed-integration-fixture.txt'
    [IO.File]::WriteAllText($sentinel,'preserve-install')
    [IO.Directory]::CreateDirectory($root) | Out-Null
    Assert-Directory $root
    $dataSentinel = Join-Path $root 'installed-integration-fixture.txt'
    [IO.File]::WriteAllText($dataSentinel,'preserve-data')
    # Fresh fixture settings explicitly disable periodic release checks
    # (the LegacyUi scenario uses the one manual check) and OS autostart.
    $settingsFile = Join-Path $root 'settings.json'
    [IO.File]::WriteAllText($settingsFile,'{"Mode":0,"DownloadBytesPerSecond":null,"UploadBytesPerSecond":null,"Rules":[],"Autostart":false,"CheckForUpdates":false}',[Text.UTF8Encoding]::new($false))
    $settingsHash = Hash $settingsFile
    $app = Start-Process -FilePath $targetExe -PassThru
    $null = $app.Handle
    $window = Wait-OwnedWindow $app
    Assert-NoFilter
    if ($legacy) {
        Assert-LatestB
        Invoke-ExactButton $window 'О программе' $app.Id
        Invoke-ExactButton $window 'Проверить обновления' $app.Id
        $null = Find-Named $window 'Скачать и установить обновление' $app.Id $true 120
        # The old UI's status includes a timestamp. Match the exact pinned
        # version prefix, never install an arbitrary selected release.
        $all = @($window.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) | Where-Object {
            $_.Current.ProcessId -eq $app.Id -and $_.Current.Name -match '^Доступна версия 0\.1\.17 · Проверено '
        })
        Assert-True ($all.Count -eq 1) 'UI не показывает единственный закреплённый B.'
        Assert-LatestB
        Invoke-ExactButton $window 'Скачать и установить обновление' $app.Id
        $deadline = [DateTime]::UtcNow.AddSeconds(300)
        $embeddedVerified = $false
        $legacyHelper = $null
        while ([DateTime]::UtcNow -lt $deadline) {
            Assert-NoFilter
            if (!$embeddedVerified) {
                $candidates = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($app.Id)" | Where-Object {
                    $_.Name -ieq 'powershell.exe' -and $_.CommandLine -match ('-ParentId\s+"?' + $app.Id + '"?(?:\s|$)')
                })
                if ($candidates.Count -gt 1) { throw 'Несколько updater fixture.' }
                if ($candidates.Count -eq 1) {
                    $match = [regex]::Match($candidates[0].CommandLine,'(?i)-File\s+"?([^"]*?NetPulse-updater-[a-f0-9]{32}\\installed-update\.ps1)"?(?:\s|$)')
                    if ($match.Success) {
                        $extracted = [IO.Path]::GetFullPath($match.Groups[1].Value)
                        $parentDir = [IO.Path]::GetDirectoryName([IO.Path]::GetDirectoryName($extracted))
                        Assert-True ([string]::Equals($parentDir,[IO.Path]::GetTempPath().TrimEnd('\'),[StringComparison]::OrdinalIgnoreCase)) 'Helper не извлечён из каталога fixture.'
                        Assert-File $extracted
                        $payload = Join-Path ([IO.Path]::GetDirectoryName($extracted)) $SetupName
                        Assert-File $payload
                        Assert-True (([IO.FileInfo]::new($payload)).Length -eq $pins[$B].size -and
                            (Hash $payload) -ceq $pins[$B].sha) 'Payload реального legacy UI не соответствует закреплённому B.'
                        $expected = Join-Path $env:GITHUB_WORKSPACE 'fixture-a\scripts\installed-update.ps1'
                        Assert-True (([IO.File]::ReadAllText($extracted)).Replace("`r`n","`n") -ceq
                            ([IO.File]::ReadAllText($expected)).Replace("`r`n","`n")) 'Извлечённый legacy helper отличается от A.'
                        $legacyHelper = Get-Process -Id $candidates[0].ProcessId -ErrorAction Stop
                        $null = $legacyHelper.Handle
                        $embeddedVerified = $true
                    }
                }
            }
            if ($app.HasExited -and $embeddedVerified -and $legacyHelper.HasExited -and [IO.File]::Exists($logPath)) { break }
            Start-Sleep -Milliseconds 100
        }
        Assert-True ($embeddedVerified -and $app.HasExited -and $app.ExitCode -eq 0 -and $legacyHelper.HasExited -and $legacyHelper.ExitCode -eq 0) 'Реальная передача legacy updater не подтверждена.'
        $legacyHelper.Dispose()
        $legacyHelper = $null
        $log = Read-FixtureLog
        $match = [regex]::Matches($log,'Обновление 0\.1\.16 -> 0\.1\.17 завершено, новый процесс PID ([1-9][0-9]*)\.')
        Assert-True ($match.Count -eq 1 -and !$log.Contains('Ошибка:')) 'Нет единственного подтверждения legacy.'
        $child = Get-Process -Id ([int]$match[0].Groups[1].Value) -ErrorAction Stop
        $null = Wait-OwnedWindow $child
        $null = Assert-Installed $B
        Assert-True (![IO.Directory]::Exists($cache) -and ![IO.File]::Exists($marker)) 'Legacy неожиданно сформировал новый кэш.'
        Write-Host 'Legacy embedded A→B: естественный выход A, реальный пассивный B, 10 секунд наблюдения старым helper; не новый ACK.'
    } else {
        [IO.Directory]::CreateDirectory($cache) | Out-Null
        Assert-Directory $cache
        $oldPair = Join-Path $cache $A
        [IO.Directory]::CreateDirectory($oldPair) | Out-Null
        [IO.File]::Copy($old,(Join-Path $oldPair $SetupName),$false)
        $receipt = [ordered]@{schema=1;product=$Product;appId=$AppId;setupName=$SetupName;version=$A;
            byteSize=$pins[$A].size;sha256=$pins[$A].sha;sourceTag="v$A";assetName=$SetupName;digestSource='github-api'}
        [IO.File]::WriteAllText((Join-Path $oldPair 'receipt.json'),($receipt | ConvertTo-Json -Compress),[Text.UTF8Encoding]::new($false))
        Assert-CacheSet @($A)
        $nonce = [Guid]::NewGuid().ToString('N')
        $admission = [ordered]@{schema=1;product=$Product;appId=$AppId;setupName=$SetupName;executable=$Executable;version=$B;
            previousVersion=$A;targetDirectory=$target;nonce=$nonce;parentPid=$app.Id;parentStartTicks=$app.StartTime.ToUniversalTime().Ticks}
        # External helper test supplies a fixture admission record, not a C# handoff or positive ACK.
        $markerTmp = Join-Path $updates ".admission-$nonce.tmp"
        $f = [IO.File]::Open($markerTmp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try { $bytes=[Text.UTF8Encoding]::new($false).GetBytes(($admission|ConvertTo-Json -Compress));$f.Write($bytes,0,$bytes.Length);$f.Flush($true) } finally { $f.Dispose() }
        [IO.File]::Move($markerTmp,$marker)
        $script = Join-Path $env:GITHUB_WORKSPACE 'fixture-b\scripts\installed-update.ps1'
        Assert-File $script
        $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $script + '"' +
            ' -Product NetPulse -AppId ' + $AppId + ' -SetupName ' + $SetupName + ' -Executable ' + $Executable +
            ' -Version ' + $B + ' -ParentId ' + $app.Id + ' -AdmissionNonce ' + $nonce +
            ' -TargetDirectory "' + $target + '" -SetupPath "' + $new + '"'
        $helper = Start-Process -FilePath $powershell -ArgumentList $arguments -PassThru
        Stop-OwnedModernParent $app $helper $admission $settingsFile $settingsHash
        $stage = Join-Path $cache ".stage-$nonce"
        $injected = $false
        $seenStage = $false
        $deadline = [DateTime]::UtcNow.AddSeconds(300)
        while (!$helper.HasExited -and [DateTime]::UtcNow -lt $deadline) {
            Assert-NoFilter
            if ([IO.Directory]::Exists($stage)) {
                $seenStage = $true
                if ($reject -and !$injected -and [IO.File]::Exists((Join-Path $stage 'transaction.json'))) {
                    # Intentional negative receipt only; never manufacture success.
                    Assert-Directory $stage
                    $bad = [IO.File]::Open((Join-Path $stage 'healthy.json'),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
                    try { $bytes=[Text.UTF8Encoding]::new($false).GetBytes('{"schema":1,"fixtureReject":true}');$bad.Write($bytes,0,$bytes.Length);$bad.Flush($true) } finally { $bad.Dispose() }
                    $injected = $true
                }
            }
            Start-Sleep -Milliseconds 50
        }
        Assert-True ($helper.HasExited -and $seenStage) 'Helper fixture/транзакция не завершены.'
        $log=Read-FixtureLog
        Assert-True ($log.Contains('Предыдущий установщик проверен из локального кэша.') -and
            $log.Contains("Регистрация и файл подтверждены: $B.") -and ![IO.File]::Exists($marker) -and ![IO.Directory]::Exists($stage)) 'Не доказано завершение точной транзакции.'
        if (!$reject) {
            Assert-True ($helper.ExitCode -eq 0) 'Helper не подтвердил B.'
            $null=Assert-Installed $B
            Assert-CacheSet @($A,$B)
            $match=[regex]::Matches($log,'Обновление 0\.1\.16 -> 0\.1\.17 завершено, подтверждён новый процесс PID ([1-9][0-9]*)\.')
            Assert-True ($match.Count -eq 1 -and ![IO.File]::Exists((Join-Path $logs 'failed-update-version.txt'))) 'Нет реального B ACK.'
            $child=Get-Process -Id ([int]$match[0].Groups[1].Value) -ErrorAction Stop
            $null=Wait-OwnedWindow $child
            $cim=Get-CimInstance Win32_Process -Filter "ProcessId=$($child.Id)"
            Assert-True ([string]::Equals($cim.ExecutablePath,$targetExe,[StringComparison]::OrdinalIgnoreCase) -and
                $cim.CommandLine -match ('--installed-update-ack\s+"?' + [regex]::Escape($nonce) + '"?(?:\s|$)')) 'PID/nonce реального B не совпали.'
            Write-Host 'Modern external helper: реальный ACK B, две закреплённые пары, marker/stage завершены.'
        } else {
            Assert-True ($helper.ExitCode -eq 1 -and $injected -and $log.Contains('Подтверждение запуска не относится к новому процессу.') -and
                $log.Contains("Старая версия $A восстановлена; процесс оставался жив 10 секунд (UI ACK недоступен).")) 'Неверный ACK не доказал откат.'
            $null=Assert-Installed $A
            Assert-CacheSet @($A)
            Assert-True ([IO.File]::ReadAllText((Join-Path $logs 'failed-update-version.txt')) -ceq $B) 'Нет marker отказа.'
            $owned=@(Get-Process -Name 'NetPulse.App' -ErrorAction SilentlyContinue | Where-Object {
                [string]::Equals($_.Path,$targetExe,[StringComparison]::OrdinalIgnoreCase)
            })
            Assert-True ($owned.Count -eq 1) 'Нет единственного реально восстановленного A.'
            $child=$owned[0]
            $null=Wait-OwnedWindow $child
            Write-Host 'Modern external helper: отклонён только намеренно неверный ACK, восстановлен A из закреплённого кэша.'
        }
    }
    Assert-NoFilter
    Assert-True ([IO.File]::ReadAllText($sentinel) -ceq 'preserve-install' -and
        [IO.File]::ReadAllText($dataSentinel) -ceq 'preserve-data' -and (Hash $settingsFile) -ceq $settingsHash) 'Потерян sentinel или изменены настройки fixture.'
    $settled=$true
    Stop-OwnedTeardown $child
    Assert-NoFilter
    $expected=if ($reject) { $A } else { $B }
    $uninstaller=Assert-Installed $expected
    Invoke-OwnedInstaller $uninstaller '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    Assert-True (!(Test-Path -LiteralPath $key) -and [IO.File]::ReadAllText($dataSentinel) -ceq 'preserve-data') 'Удаление нарушило контракт fixture.'
    Assert-NoFilter
    Write-Host "PASS NetPulse $Scenario (no filtering/driver/autostart activated)."
} finally {
    # Never run another installer during unknown handoff. Disposable runner
    # preserves own evidence until teardown; no arbitrary process/service kill.
    $evidence=Join-Path $env:RUNNER_TEMP ('netpulse-evidence-' + $Scenario)
    if (![IO.Directory]::Exists($evidence)) { [IO.Directory]::CreateDirectory($evidence) | Out-Null }
    if ([IO.File]::Exists($logPath)) { Assert-File $logPath; [IO.File]::Copy($logPath,(Join-Path $evidence 'installed-update.log'),$false) }
    if ($helper) { $helper.Dispose() }
    if ($legacyHelper) { $legacyHelper.Dispose() }
    if ($app) { $app.Dispose() }
    if ($child) { $child.Dispose() }
}
