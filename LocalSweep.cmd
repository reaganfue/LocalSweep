@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Use the system Windows PowerShell modules even when called from pwsh.
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -File "%~dp0packaging\Launch.ps1"
if "%errorlevel%"=="0" exit /b 0
echo LocalSweep could not start. See README.md for package setup.
if not defined LOCALSWEEP_CHECK_ONLY pause
exit /b 1
