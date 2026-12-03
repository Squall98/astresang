@echo off
rem integrer.cmd <nom> [mod] : apres un "git merge --ff-only" d'une branche d'etape dans main,
rem compile la solution, publie le serveur et le launcher a la racine du depot, et recompile le mod si "mod".
rem Le client se donne par la variable ASTRESANG_CLIENT (defaut : "Cliente 3.6.10.11" a cote du depot).
rem Les journaux de compilation vont dans outils\integration\integ-*-<nom>.log (non suivis par git).
setlocal
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set "ICI=%~dp0"
set "RACINE=%~dp0..\.."
if "%ASTRESANG_CLIENT%"=="" set "ASTRESANG_CLIENT=%RACINE%\..\Cliente 3.6.10.11"
if "%~1"=="" (echo usage : integrer.cmd ^<nom^> [mod] & exit /b 2)
cd /d "%RACINE%"
call "%ICI%..\doucement.cmd" dotnet build Astresang.sln -c Release -m:6 -p:DofusClientDir="%ASTRESANG_CLIENT%" -p:SkipModDeploy=true -v q -nologo > "%ICI%integ-build-%~1.log" 2>&1 || (echo BUILD RATE & exit /b 1)
call "%ICI%..\doucement.cmd" dotnet publish Astresang.Server -c Release -m:6 -p:SkipModDeploy=true -p:SkipTests=true -v q -nologo > "%ICI%integ-publish-%~1.log" 2>&1 || (echo PUBLISH RATE & exit /b 1)
call "%ICI%..\doucement.cmd" dotnet publish Astresang.Launcher -c Release -m:6 -p:SkipModDeploy=true -v q -nologo > "%ICI%integ-launcher-%~1.log" 2>&1 || (echo PUBLISH LAUNCHER RATE & exit /b 1)
if /i "%~2"=="mod" (call "%ICI%..\doucement.cmd" dotnet build AstresangFix -c Release -p:DofusClientDir="%ASTRESANG_CLIENT%" -v q -nologo > "%ICI%integ-mod-%~1.log" 2>&1 || (echo MOD RATE & exit /b 1))
echo INTEGRATION FINIE
