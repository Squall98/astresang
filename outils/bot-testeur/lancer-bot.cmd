@echo off
rem Lance le bot testeur (dans le bureau séparé : le serveur et le jeu qu'il démarre y restent).
rem   lancer-bot.cmd <atelier> [autres options de bot.py]
cd /d "%~dp0"
title Bot testeur Astresang
"C:\Program Files\Python314\python.exe" "%~dp0bot.py" --atelier %*
