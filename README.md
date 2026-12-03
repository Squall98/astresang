# Astresang

Serveur privé pour le client Dofus 3 (version 3.6.10.11), écrit en C# (.NET).

## Contenu
- `Astresang.sln` : la solution (serveur, launcher, outils, tests).
- `Astresang.Server` : le serveur de jeu.
- `Astresang.Launcher` : le launcher.
- `AstresangFix` : le mod du client (à compiler puis à installer dans le client).
- `datos`, `content` : les données du serveur (monde, quêtes, réglages).
- `Astresang.Tests` : les tests (`dotnet test Astresang.Tests`).

## Compiler
```
dotnet build Astresang.sln -c Release
dotnet publish Astresang.Server -c Release -p:SkipTests=true
```

## Ce dépôt ne contient pas
- le client du jeu (propriété d'Ankama, à se procurer soi-même) ;
- aucun compte, aucune base de joueurs, aucun secret : créez vos propres comptes et réglages au premier lancement ;
- ni site ni bot Discord.
