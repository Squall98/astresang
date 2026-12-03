@echo off
rem Lance le monde de test d'Astresang (étape D1b-04) depuis le dossier du serveur donné (défaut <racine du serveur>).
rem Préparer d'abord : python outils\mondes\monde-test.py preparer --racine <dossier>
set RACINE=%~1
if "%RACINE%"=="" set RACINE=%~dp0..\..
if not exist "%RACINE%\instancia-monde-test.json" (
  echo instancia-monde-test.json absent dans %RACINE% : lancer d'abord monde-test.py preparer.
  exit /b 1
)
cd /d "%RACINE%"
set ASTRESANG_INSTANCIA=instancia-monde-test.json
"%RACINE%\Astresang Server.exe"
