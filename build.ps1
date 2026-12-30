# Builds "CropScan.exe" with the C# compiler that comes with Windows. Nothing to install.
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"; $md = "$env:WINDIR\System32\WinMetadata"; $here = Split-Path $MyInvocation.MyCommand.Path
& "$fw\csc.exe" /nologo /optimize+ /platform:x64 /target:winexe "/win32icon:$here\CropScan.ico" "/out:$here\CropScan.exe" `
  "/r:$fw\WPF\PresentationCore.dll" "/r:$fw\WPF\WindowsBase.dll" "/r:$fw\System.Xaml.dll" "/r:$fw\System.Runtime.dll" `
  "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll" "/r:$fw\System.Threading.Tasks.dll" "/r:$fw\System.Runtime.WindowsRuntime.dll" `
  "/r:$md\Windows.Foundation.winmd" "/r:$md\Windows.Graphics.winmd" "/r:$md\Windows.Media.winmd" "/r:$md\Windows.Storage.winmd" "/r:$md\Windows.AI.winmd" `
  "$here\Core.cs" "$here\Faces.cs" "$here\Controls.cs" "$here\MainForm.cs" "$here\TagTab.cs" "$here\Dupes.cs" "$here\DupTab.cs" "$here\Borders.cs" "$here\Scanner.cs" "$here\Button.cs" "$here\DeleteScan.cs" "$here\ScanTab.cs"
exit $LASTEXITCODE
