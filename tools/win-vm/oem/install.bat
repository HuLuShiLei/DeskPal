@echo off
rem Runs once at the end of the unattended Windows setup (dockur copies this folder to C:\OEM).
powershell -NoProfile -ExecutionPolicy Bypass -File C:\OEM\setup.ps1 > C:\OEM\setup.log 2>&1
