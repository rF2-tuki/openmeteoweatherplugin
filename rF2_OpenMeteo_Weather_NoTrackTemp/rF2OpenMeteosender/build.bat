@echo off
setlocal

rem ============================================================
rem  Lightweight build (default): framework-dependent single file.
rem  The .NET runtime is NOT bundled, so the exe is only a few
rem  hundred KB. Requires the .NET 8 Desktop Runtime on the PC
rem  that runs the tool (any PC with the .NET 8 SDK has it).
rem ============================================================
dotnet publish rF2OpenMeteosender.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish

if errorlevel 1 (
  echo Build failed.
  exit /b 1
)

echo.
echo Build complete: publish\rF2OpenMeteosender.exe (framework-dependent, small)
echo If the tool does not start on another PC (no .NET 8 Desktop Runtime),
echo run build_full.bat to build the self-contained version instead.
endlocal
