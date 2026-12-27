param([switch]$Dev)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$cscDll = Get-ChildItem 'C:\Program Files\dotnet\sdk\*\Roslyn\bincore\csc.dll' | Sort-Object FullName -Descending | Select-Object -First 1
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$refs = @(
  "$fw\mscorlib.dll","$fw\System.dll","$fw\System.Core.dll","$fw\System.Xaml.dll",
  "$fw\System.Xml.dll","$fw\System.Drawing.dll","$fw\Microsoft.CSharp.dll",
  "$fw\WPF\WindowsBase.dll","$fw\WPF\PresentationCore.dll","$fw\WPF\PresentationFramework.dll",
  "$fw\System.Runtime.Serialization.dll","$fw\System.Net.Http.dll","$fw\System.Management.dll","$fw\System.Windows.Forms.dll",
  "$fw\System.IO.Compression.dll","$fw\System.IO.Compression.FileSystem.dll"
) | ForEach-Object { "/reference:$_" }
$outName = if ($Dev) { "DjooDz-Dev.exe" } else { "DjooDz.exe" }
$define = if ($Dev) { "/define:DEVBUILD" } else { "" }
& dotnet $cscDll.FullName /nologo /target:winexe /platform:anycpu /optimize+ /langversion:latest /nullable:disable `
  $define "/out:$here\$outName" "/win32icon:$here\djoodz.ico" "/resource:$here\MainWindow.xaml,MainWindow.xaml" "/resource:$here\logo.png,logo.png" $refs `
  "$here\Launcher.cs"
if ($LASTEXITCODE -ne 0) { throw "csc failed" }
Get-Item "$here\$outName" | Select-Object FullName, Length
