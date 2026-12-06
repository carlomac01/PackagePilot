@echo off
rem Copyright (c) 2026 Carlo Cunanan.
rem SPDX-License-Identifier: Apache-2.0
rem Uninstaller for the "Contoso Batch Tool" test app. It lives in the folder it removes, so it changes directory
rem first and removes the folder as its very last command.
cd /d "%ProgramData%"
del /q "%ProgramData%\Contoso\BatchTool\batch-tool.txt" 2>nul
echo Contoso Batch Tool removed.
(goto) 2>nul & rd /s /q "%ProgramData%\Contoso\BatchTool"
