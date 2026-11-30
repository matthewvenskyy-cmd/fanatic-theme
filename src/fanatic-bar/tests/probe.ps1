# Read-only interactive-taskbar geometry and offscreen width measurements; never starts the bar runtime.
param([Parameter(Mandatory=$true)][string]$Root)
$ErrorActionPreference = 'Stop'
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$source = Join-Path $PSScriptRoot '..\src'
$refs = 'System.Windows.Forms.dll','System.Drawing.dll','System.Management.dll','Accessibility.dll','System.Web.Extensions.dll',
  "$fw\System.Runtime.dll","$fw\System.Runtime.WindowsRuntime.dll","$fw\System.Runtime.InteropServices.WindowsRuntime.dll","$fw\System.Threading.Tasks.dll",
  "$fw\WPF\UIAutomationClient.dll","$fw\WPF\UIAutomationTypes.dll","$fw\WPF\WindowsBase.dll",
  'C:\Windows\System32\WinMetadata\Windows.Networking.winmd','C:\Windows\System32\WinMetadata\Windows.Foundation.winmd' | ForEach-Object { "/r:$_" }
$out = Join-Path $Root 'fanatic-bar\taskbar-probe.exe'
& "$fw\csc.exe" /nologo /codepage:65001 /optimize+ /warnaserror+ /main:TaskbarProbe "/out:$out" @refs (Get-ChildItem "$source\*.cs" | ForEach-Object FullName) (Join-Path $PSScriptRoot 'TaskbarProbe.cs')
if ($LASTEXITCODE -ne 0) { throw 'probe compilation failed' }
& $out
if ($LASTEXITCODE -ne 0) { throw 'probe failed' }
