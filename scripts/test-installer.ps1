param([Parameter(Mandatory)][string]$SetupPath)
$ErrorActionPreference = 'Stop'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{038D459A-5E74-4935-938F-7C0651C78D45}_is1'
if (Test-Path $key) { throw 'NetPulse is already installed. Use a clean test profile.' }
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = Join-Path $temp ('NetPulse-installer-test-' + [Guid]::NewGuid().ToString('N'))
$directory = Join-Path $work 'Custom install path'
New-Item -ItemType Directory -Path $work | Out-Null
$installed = $false
try {
    foreach ($cycle in 1..2) {
        $process = Start-Process -FilePath (Resolve-Path $SetupPath).Path -ArgumentList @(
            '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', "/DIR=`"$directory`""
        ) -Wait -PassThru
        $installed = Test-Path $key
        if ($process.ExitCode -ne 0 -or !(Test-Path "$directory\NetPulse.App.exe") -or
            !(Test-Path "$directory\helper\NetPulse.Helper.exe") -or !(Test-Path "$directory\netpulse-install.ini")) {
            throw "Installation failed on cycle $cycle."
        }
        $sentinel = Join-Path $directory 'test-user-data.txt'
        Set-Content -LiteralPath $sentinel 'preserve'
        $uninstaller = Get-ChildItem -LiteralPath $directory -Filter 'unins*.exe' | Select-Object -First 1
        if (!$uninstaller) { throw 'Uninstaller missing.' }
        $process = Start-Process -FilePath $uninstaller.FullName -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
        $installed = Test-Path $key
        if ($process.ExitCode -ne 0 -or $installed -or !(Test-Path $sentinel)) {
            throw "Uninstall failed on cycle $cycle or removed user data."
        }
    }
    Write-Host 'NetPulse installer tests passed.'
} finally {
    if ($installed) {
        $uninstaller = Get-ChildItem -LiteralPath $directory -Filter 'unins*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($uninstaller) {
            $cleanup = Start-Process -FilePath $uninstaller.FullName -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
            if ($cleanup.ExitCode -ne 0) { throw "Cleanup failed: $work" }
        }
    }
    if (!(Test-Path $key) -and [IO.Path]::GetDirectoryName($work).Equals($temp.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($work) -match '^NetPulse-installer-test-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
