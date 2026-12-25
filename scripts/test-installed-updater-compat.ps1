$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Run with Windows PowerShell 5.1.' }
$path = Join-Path $PSScriptRoot 'installed-update.ps1'
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
foreach ($name in @('Test-AbsoluteWindowsPath', 'Get-Sha256')) {
    $functions = @($ast.FindAll({ param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false))
    if ($functions.Count -ne 1) { throw "Missing function $name" }
    Invoke-Expression $functions[0].Extent.Text
}
foreach ($value in @('C:\Users\test\unins000.exe', '\\server\share\unins000.exe')) {
    if (!(Test-AbsoluteWindowsPath $value)) { throw "Rejected absolute path $value" }
}
foreach ($value in @('', 'C:relative', '\relative', 'relative.exe')) {
    if (Test-AbsoluteWindowsPath $value) { throw "Accepted relative path $value" }
}
$temp = [IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllBytes($temp, [Text.Encoding]::ASCII.GetBytes('abc'))
    if ((Get-Sha256 $temp) -ne 'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD') {
        throw 'SHA-256 mismatch.'
    }
} finally { [IO.File]::Delete($temp) }
Write-Host 'Windows PowerShell updater compatibility checks passed.'

# Тестируем реальные функции переходов без запуска установщика, процессов и реестра.
function Check-Transitions([string]$name, [string[]]$phases) {
    $script:updatePhase = 'idle'
    foreach ($phase in $phases) {
        Set-UpdatePhase $phase
        if ($script:updatePhase -ne $phase) { throw "Wrong phase in $name." }
    }
    $rejected = $false
    try { Set-UpdatePhase 'install' } catch { $rejected = $true }
    if (!$rejected) { throw "Accepted an invalid transition in $name." }
}
function Write-UpdateLog([string]$message) {}
function Log-Update([string]$message) {}
foreach ($scriptName in @('installed-update.ps1', 'apply-update.ps1')) {
    $stateAst = [System.Management.Automation.Language.Parser]::ParseFile(
        (Join-Path $PSScriptRoot $scriptName), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw ($errors | Out-String) }
    $function = @($stateAst.FindAll({ param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Set-UpdatePhase'
    }, $false))
    if ($function.Count -ne 1) { throw "Missing or duplicate state machine: $scriptName" }
    Invoke-Expression $function[0].Extent.Text
    if ($scriptName -eq 'installed-update.ps1') {
        Check-Transitions 'installed-success' @('download', 'verify', 'install', 'await-startup', 'complete')
        Check-Transitions 'installed-rollback' @('download', 'verify', 'install', 'rollback', 'complete')
    } else {
        Check-Transitions 'portable-success' @('verify', 'stage', 'install', 'await-startup', 'complete')
        Check-Transitions 'portable-rollback' @('verify', 'stage', 'install', 'await-startup', 'rollback', 'complete')
        Check-Transitions 'portable-recover' @('recover', 'rollback', 'complete')
        Check-Transitions 'portable-recover-confirmed' @('recover', 'complete')
    }
    $script:updatePhase = 'idle'
    $rejected = $false
    try { Set-UpdatePhase 'complete' } catch { $rejected = $true }
    if (!$rejected -or $script:updatePhase -ne 'idle') { throw "Skipped verification: $scriptName" }
}
Write-Host 'Updater transition checks passed.'

# Проверка формата конфигурации подписи сама по себе не обращается к сети.
$signatureAst = [System.Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot 'restore-dependencies.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
foreach ($name in @('Assert-CertificateFingerprint', 'Assert-AuthenticodePublisher')) {
    $function = @($signatureAst.FindAll({ param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false))
    if ($function.Count -ne 1) { throw "Missing or duplicate signature function: $name" }
    Invoke-Expression $function[0].Extent.Text
}
Assert-CertificateFingerprint ('A' * 64)
foreach ($fingerprint in @('', ('G' * 64), ('A' * 40))) {
    $rejected = $false
    try { Assert-CertificateFingerprint $fingerprint } catch { $rejected = $true }
    if (!$rejected) { throw 'Accepted an invalid certificate fingerprint.' }
}
# Отсутствующая подпись и подпись с чужим сертификатом не должны проходить strict.
function Get-AuthenticodeSignature([string]$LiteralPath) {
    return $script:mockSignature
}
$script:mockSignature = @{ Status = 'NotSigned'; SignerCertificate = $null }
$rejected = $false
try { Assert-AuthenticodePublisher 'fixture' ('A' * 64) } catch { $rejected = $true }
if (!$rejected) { throw 'Accepted absent signature.' }
$script:mockSignature = @{ Status = 'Valid'; SignerCertificate = @{ RawData = [byte[]](97,98,99) } }
$rejected = $false
try { Assert-AuthenticodePublisher 'fixture' ('A' * 64) } catch { $rejected = $true }
if (!$rejected) { throw 'Accepted wrong publisher.' }
Assert-AuthenticodePublisher 'fixture' 'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD'
Write-Host 'Publisher signature policy checks passed.'
