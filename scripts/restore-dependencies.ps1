$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$cache = Join-Path $root '.packages'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('NetPulse-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $temp, "$cache/contracts", "$cache/windivert" | Out-Null
try {
    function Get-VerifiedArchive([string]$url, [string]$name, [string]$hash) {
        $file = Join-Path $temp $name
        Invoke-WebRequest -Uri $url -OutFile $file
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) {
            throw "Неверная контрольная сумма $name."
        }
        return $file
    }
    $contract = Join-Path $cache 'contracts/PCPulse.Contracts.1.0.0.nupkg'
    $contractHash = '340E85E56FD8090155646D4AB5567278D0D62947697D97CE992E578D8C9ABB2D'
    if (!(Test-Path -LiteralPath $contract) -or (Get-FileHash -LiteralPath $contract -Algorithm SHA256).Hash -ne $contractHash) {
        $file = Get-VerifiedArchive 'https://github.com/rkfsociety/PCPulse/releases/download/v0.1.2/PCPulse.Contracts.1.0.0.nupkg' 'contract.nupkg' $contractHash
        Copy-Item -LiteralPath $file -Destination $contract -Force
    }
    $archive = Get-VerifiedArchive 'https://github.com/basil00/WinDivert/releases/download/v2.2.2/WinDivert-2.2.2-A.zip' 'windivert.zip' '63CB41763BB4B20F600B6DE04E991A9C2BE73279E317D4D82F237B150C5F3F15'
    Expand-Archive -LiteralPath $archive -DestinationPath "$temp/unpacked"
    $base = Join-Path $temp 'unpacked/WinDivert-2.2.2-A'
    Copy-Item -LiteralPath "$base/x64/WinDivert.dll", "$base/x64/WinDivert64.sys", "$base/LICENSE" -Destination "$cache/windivert" -Force
}
finally {
    # Каталог создан этим запуском и имеет случайное имя.
    Remove-Item -LiteralPath $temp -Recurse -Force
}
