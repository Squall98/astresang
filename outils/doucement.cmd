@echo off
rem Lance une commande en priorite basse, sur une partie des coeurs (le PC reste utilisable pendant une compilation).
rem Exemple : outils\doucement.cmd dotnet test Astresang.Tests -c Release
rem Masque d'affinite : FFFFFC = coeurs 2 a 23 (PC a 24 coeurs) ; a adapter au PC (ex. FF00 = 8 coeurs).
rem Aucune telemetrie de build (SDK .NET, Avalonia) ne sort du PC.
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set AVALONIA_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
set "ASTRESANG_TMP=%TEMP%\astresang-tests"
if not exist "%ASTRESANG_TMP%" mkdir "%ASTRESANG_TMP%"
set "TEMP=%ASTRESANG_TMP%"
set "TMP=%ASTRESANG_TMP%"
start "" /belownormal /affinity FFFFFC /b /wait %*
exit /b %errorlevel%
