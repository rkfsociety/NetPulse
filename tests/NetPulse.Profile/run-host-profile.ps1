param([string]$ProfileBin,[string]$Root,[string]$HostExe,[switch]$Normal)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($Root) -or (Test-Path -LiteralPath $Root)) { throw "Root must be a new, nonexistent directory." }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
New-Item -ItemType Directory "$Root/modules/netpulse/0.1.8" -Force | Out-Null
$moduleDir="$Root/modules/netpulse/0.1.8"
foreach($f in 'NetPulse.Profile.dll','NetPulse.Profile.deps.json','NetPulse.PulseModule.dll','NetPulse.Core.dll') { Copy-Item -LiteralPath (Join-Path $ProfileBin $f) -Destination $moduleDir -Force }
@{id='netpulse';name='NetPulse';description='Profile fixture';version='0.1.8';contractVersion='1.0';platforms=@('windows');entryAssembly='NetPulse.Profile.dll';entryType='ProfileModule'} | ConvertTo-Json | Set-Content "$moduleDir/module.json" -Encoding UTF8
$records=@(@{id='netpulse';name='NetPulse';description='Profile fixture';version='0.1.8';contractVersion='1.0';installDirectory=$moduleDir;enabled=$true}); ConvertTo-Json -InputObject $records | Set-Content "$Root/installed-modules.json" -Encoding UTF8
if ($Normal) { $env:NETPULSE_PROFILE_STRESS='0' } else { $env:NETPULSE_PROFILE_STRESS='1' }
$env:NETPULSE_PROFILE_OUTPUT="$Root/result.txt"
$p=Start-Process -FilePath $HostExe -ArgumentList @('--data-root',"`"$Root`"") -WindowStyle Hidden -PassThru
try {
 $button=$null
 for($i=0;$i -lt 80 -and !$button;$i++){
  Start-Sleep -Milliseconds 250
  $condition=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$p.Id)
  $windows=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$condition)
  foreach($window in $windows) {
   $name=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty,'NetPulse')
   $candidate=$window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$name)
   if($candidate){$button=$candidate;break}
  }
 }
 if(!$button){throw 'NetPulse navigation button not found'}
 $pattern=$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
 $pattern.Invoke()
 for($i=0;$i -lt 120 -and !(Test-Path "$Root/result.txt");$i++){Start-Sleep -Milliseconds 250}
 if(!(Test-Path "$Root/result.txt")){throw 'Profile result not received'}
 Get-Content "$Root/result.txt"
} finally { if(!$p.HasExited){Stop-Process -Id $p.Id} }
