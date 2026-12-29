@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "fx=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%fx%\csc.exe" set "fx=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%fx%\csc.exe" (
  echo The .NET Framework 4.x C# compiler was not found.
  popd
  exit /b 1
)
if not exist dist mkdir dist
"%fx%\csc.exe" /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /debug- /out:dist\AI-Assets.exe /lib:"%fx%\WPF" /r:WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll Widget.cs Inventory.cs
set "result=%errorlevel%"
popd
exit /b %result%
