@echo off
setlocal

rem ============================================================
rem  Self-contained build: bundles the whole .NET 8 runtime into
rem  one exe (tens of MB even with compression), but runs on PCs
rem  without the .NET 8 Desktop Runtime installed.
rem ============================================================
dotnet publish rF2OpenMeteosender.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish_full

if errorlevel 1 (
  echo Build failed.
  exit /b 1
)

echo.
echo Build complete: publish_full\rF2OpenMeteosender.exe (self-contained)
endlocal
