@echo off
REM ============================================================================
REM  Build AutoCleanup.dll with the Roslyn C# compiler directly.
REM  This machine has the .NET *runtime* but no .NET *SDK*, so the SDK-style
REM  .csproj cannot be built by `dotnet build` / VS MSBuild here. csc compiles
REM  the three sources against the real game + RocketMod DLLs with no SDK.
REM  (If you have the .NET SDK installed, `dotnet build AutoCleanup.csproj -c
REM   Release` works too and produces the same DLL.)
REM ============================================================================
setlocal

set CSC="C:\Program Files\Microsoft Visual Studio\2022\Preview\MSBuild\Current\Bin\Roslyn\csc.exe"
set UM=D:\SteamLibrary\steamapps\common\Unturned\Unturned_Data\Managed
set RD=D:\SteamLibrary\steamapps\common\Unturned\Extras\Rocket.Unturned
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319

if not exist "%~dp0bin" mkdir "%~dp0bin"

%CSC% /nologo /noconfig /nostdlib+ /target:library /langversion:latest /optimize+ ^
  /out:"%~dp0bin\AutoCleanup.dll" ^
  /reference:"%FW%\mscorlib.dll" ^
  /reference:"%FW%\System.dll" ^
  /reference:"%FW%\System.Core.dll" ^
  /reference:"%FW%\System.Xml.dll" ^
  /reference:"%UM%\netstandard.dll" ^
  /reference:"%UM%\Assembly-CSharp.dll" ^
  /reference:"%UM%\SDG.NetTransport.dll" ^
  /reference:"%UM%\UnityEngine.dll" ^
  /reference:"%UM%\UnityEngine.CoreModule.dll" ^
  /reference:"%UM%\com.rlabrecque.steamworks.net.dll" ^
  /reference:"%~dp0lib\0Harmony.dll" ^
  /reference:"%RD%\Rocket.API.dll" ^
  /reference:"%RD%\Rocket.Core.dll" ^
  /reference:"%RD%\Rocket.Unturned.dll" ^
  "%~dp0AutoCleanup.cs" "%~dp0AutoCleanupConfiguration.cs" "%~dp0CommandAutoCleanup.cs" "%~dp0AssemblyInfo.cs"

if errorlevel 1 ( echo BUILD FAILED & exit /b 1 )

if not exist "%~dp0dist" mkdir "%~dp0dist"
copy /Y "%~dp0bin\AutoCleanup.dll" "%~dp0dist\AutoCleanup.dll" >nul
copy /Y "%~dp0lib\0Harmony.dll" "%~dp0dist\0Harmony.dll" >nul
echo.
echo Built: dist\AutoCleanup.dll  (+ dist\0Harmony.dll dependency)
endlocal
