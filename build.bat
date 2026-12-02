@echo off
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe

"%CSC%" /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /win32icon:app.ico ^
  /out:ZsGoldBall.exe ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  ZsGoldBall.cs

if errorlevel 1 (
  echo.
  echo Build failed. If the exe is running, quit it first.
  pause
) else (
  echo.
  echo Build OK: ZsGoldBall.exe
)
endlocal
