# Builds the app with the C# compiler that comes with Windows. Nothing is downloaded.
param([string]$TestDir = $env:TEMP)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
$common = '/nologo', '/optimize+', '/platform:x64', '/warn:4', "/r:$fw\System.Web.Extensions.dll"

& "$fw\csc.exe" @common /target:exe "/out:$TestDir\PadTunerTests.exe" "$root\src\Core.cs" "$root\src\VirtualPad.cs" "$root\src\GameTypes.cs" "$root\src\Tests.cs"
if ($LASTEXITCODE) { throw 'The test build failed.' }
& "$TestDir\PadTunerTests.exe" $TestDir
if ($LASTEXITCODE) { throw 'Some checks failed, so the app was not built.' }

$icon = @(if (Test-Path "$root\src\logo.ico") { "/win32icon:$root\src\logo.ico" })
& "$fw\csc.exe" @common @icon /target:winexe "/r:$fw\System.Windows.Forms.dll" "/r:$fw\System.Drawing.dll" "/r:$fw\Microsoft.CSharp.dll" "/resource:$root\src\logo.ico,logo.ico" "/out:$root\3C+ Tuner.exe" "/resource:$root\src\Main.xaml,Main.xaml" `
    "/r:$wpf\PresentationFramework.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\WindowsBase.dll" "/r:$fw\System.Xaml.dll" `
    "$root\src\Core.cs" "$root\src\VirtualPad.cs" "$root\src\Visuals.cs" "$root\src\Model3D.cs" "$root\src\Desktop.cs" "$root\src\Mapping.cs" "$root\src\Bluetooth.cs" "$root\src\GameTypes.cs" "$root\src\App.cs"
if ($LASTEXITCODE) { throw 'The app build failed.' }
'Built 3C+ Tuner.exe'
