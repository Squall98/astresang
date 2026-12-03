# Astresang

Serveur privé pour le client **Dofus 3 version 3.6.10.11**, écrit en C# (.NET 10), avec son launcher, un mod du
client et les outils qui ont servi à le prouver (bot testeur, bancs d'essai). But de la « V1 » : un Dofus standard
complet, joué en local entre amis, qui sert de base propre à des serveurs saisonniers plus tard.

## Où en est le projet (3/12/2026)

| Chiffre | Valeur |
|---|---|
| Jeu standard (plan de la V1) | **96,1 %** (438 / 456 unités) |
| Contenu prouvé (moyenne des 15 blocs) | **94,1 %** |
| Classes et sorts | 836 / 836 (100 %) |
| Quêtes jouées de bout en bout | 1 933 / 1 964 (98,4 %) |
| Donjons gagnés pour de vrai par le bot | 80 / 127 (63 %) |
| Succès | 1 898 / 1 921 (98,8 %) |
| PNJ | 4 405 / 4 415 (99,8 %) |
| Monstres et boss (banc de combat) | 1 601 / 1 669 (95,9 %) |
| Équipements · objets utilisables | 98,3 % · 98,5 % |
| 12 systèmes ajoutés à la V1 | 108 / 113 (95,6 %) |
| Tests du projet | 8 170 réussis sur 8 171 (1 ignoré) |

Un pourcentage compte du **contenu réel prouvé** (banc, bot ou essai avec le jeu), jamais des étapes cochées.
Détail bloc par bloc : [`docs/AVANCEMENT.md`](docs/AVANCEMENT.md).

## Démarrer

**Jouer en local**
1. Se procurer le client 3.6.10.11 (propriété d'Ankama, absent du dépôt) et le poser à côté du dépôt.
2. Compiler et publier (ci-dessous), puis lancer `Astresang Server.exe` : au premier démarrage, il crée ses bases
   depuis `datos/world.zip`.
3. Installer le mod (`AstresangFix`, avec MelonLoader) dans le client, créer son compte, se connecter par le launcher.

**Développer**
```
dotnet build Astresang.sln -c Release -p:DofusClientDir="<dossier du client>" -p:SkipModDeploy=true
dotnet test Astresang.Tests -c Release --no-build
dotnet publish Astresang.Server -c Release -p:SkipTests=true
```
Tout le détail (prérequis, tests instables connus, bot testeur, méthode par étapes) : [`docs/DEVELOPPER.md`](docs/DEVELOPPER.md).

## La documentation

| Document | Pour… |
|---|---|
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | comprendre le code : projets, serveur, monde, combat, quêtes, mod, launcher, données ; où modifier quoi |
| [`docs/DEVELOPPER.md`](docs/DEVELOPPER.md) | compiler, tester, lancer en local, utiliser le bot testeur, travailler par étapes |
| [`docs/AVANCEMENT.md`](docs/AVANCEMENT.md) | savoir où en est chaque bloc, avec les chiffres |
| [`docs/BUGS-ET-LIMITES.md`](docs/BUGS-ET-LIMITES.md) | bugs connus, ce que seuls des humains peuvent tester, valeurs supposées, hors V1 |
| [`docs/DECISIONS.md`](docs/DECISIONS.md) | les décisions de jeu prises |
| [`docs/HISTORIQUE.md`](docs/HISTORIQUE.md) | les grandes étapes et versions |
| [`docs/README.md`](docs/README.md) | la documentation technique d'origine (protocole, opcodes, données ; en anglais) |
| [`outils/LISEZ-MOI.md`](outils/LISEZ-MOI.md) | les outils : bot testeur, intégration, versions, monde de test, lecture des journaux, REA |

## Ce que contient le dépôt

- `Astresang.sln` et ses projets : `Astresang.Server` (le serveur), `Astresang.World`, `Astresang.Core`,
  `Astresang.Protocol`, `Astresang.Launcher`, `AstresangFix` (mod du client), `Astresang.Tests`, `Astresang.Rejeu`
  (banc de rejeu), `Astresang.Studio`…
- `datos/`, `content/` : les données du serveur (monde, quêtes, réglages). `tools/` : scripts de génération.
- `outils/` : les outils du développement. `docs/` : la documentation.

## Ce que le dépôt ne contient pas

- le client du jeu ni aucun de ses fichiers (images, sons, bundles, DLL) : propriété d'Ankama, à se procurer soi-même ;
- aucun binaire compilé, ni MelonLoader, ni REA : à compiler ou installer soi-même ;
- aucun compte, aucune base de joueurs, aucun secret (mots de passe, clés, jetons) : créez les vôtres au premier lancement ;
- ni le site, ni le panel web, ni les bots Discord ;
- ni les notes de travail des étapes : leur résumé est dans `docs/`.
