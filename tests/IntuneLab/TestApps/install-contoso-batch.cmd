@echo off
rem Copyright (c) 2026 Carlo Cunanan.
rem SPDX-License-Identifier: Apache-2.0
rem Test installer for PackagePilot's batch-installer support: installs "Contoso Batch Tool" (fictional) by copying
rem its sibling files (supporting files in the package) to %ProgramData%\Contoso\BatchTool.
setlocal
set "TARGET=%ProgramData%\Contoso\BatchTool"
if not exist "%TARGET%" mkdir "%TARGET%" || exit /b 3
copy /y "%~dp0batch-tool.txt" "%TARGET%\batch-tool.txt" >nul || exit /b 4
copy /y "%~dp0uninstall-contoso-batch.cmd" "%TARGET%\uninstall-contoso-batch.cmd" >nul || exit /b 5
echo Contoso Batch Tool installed to %TARGET%.
exit /b 0
