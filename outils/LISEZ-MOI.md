# Les outils du développement

Outils écrits pour faire avancer et prouver Astresang. Python 3.14 (bibliothèque standard, sauf mention), Windows.
Chaque dossier a son propre `LISEZ-MOI.md`. Mode d'emploi général : `docs/DEVELOPPER.md`.

| Dossier ou fichier | À quoi il sert |
|---|---|
| `bot-testeur/` | Le bot testeur : un faux joueur qui se connecte à une **copie** du serveur (avec ou sans le jeu), joue des fiches de cas (`cas/`, schéma dans `cas/SCHEMA.md`) et rend un verdict par cas (ok, ko, bot, à voir). Tests : `python -m unittest discover -p "test_*.py"`. |
| `integration/integrer.cmd` | Après le `git merge --ff-only` d'une branche d'étape : compile la solution, publie le serveur et le launcher, recompile le mod (`mod`). |
| `doucement.cmd` | Lance une commande (compilation, tests) en priorité basse, sans télémétrie .NET. |
| `versions/` | Les versions V1, V2… : étiquette git + copie compressée des bases et des programmes ; retour à une version en une commande. |
| `mondes/` | Prépare et lance un **monde de test** (bases à part, mêmes comptes) à côté du monde principal. |
| `lecture/` | Lire ce que le serveur ou le jeu écrivent : actions non gérées (`lire_actions.py`), combats (`lire_combat.py`), journal du client (`lire_journal.py`), surveillance d'un long essai (`surveille.py`). |
| `carte-du-monde/` | Extrait du client les images de la carte du monde (demande `UnityPy`). Le contenu extrait vient d'Ankama : il ne va jamais dans git. |
| `rea/` | Rétro-ingénierie (REA + Ghidra) d'un fichier du client : passe par un sas sur un volume NTFS. REA s'installe à part. |
| `zero-ankama/` | Vérifier et empêcher que le jeu, le launcher ou le serveur n'envoient quoi que ce soit hors du PC (capture réseau, pare-feu, rapports Sentry). |

Les scripts de génération des données du serveur sont dans `tools/` (à la racine du dépôt).

## Ce qui n'est pas ici

- Les rapports, journaux et captures du bot, les sorties d'extraction : produits en local, ignorés par git.
- Le gestionnaire de secrets, le bureau séparé (session Windows où tournaient le jeu et le bot), le générateur de la
  page d'avancement, le site et les bots Discord : outils propres au poste d'origine ou hors du dépôt.
- Les notes de travail des étapes : quand un fichier cite `<notes>\…` ou `developpement\…`, il renvoie à ces notes ;
  ce qu'il faut en savoir est résumé dans `docs/`.

## Chemins

Les chemins sont relatifs à la racine du dépôt. Le client du jeu (`Cliente 3.6.10.11`) est attendu **à côté** du
dépôt (ou là où le disent les réglages de chaque outil). Un « atelier » est une copie du dépôt pour une étape : son
chemin doit contenir un dossier `ateliers` (le bot refuse d'écrire ailleurs, et jamais dans les bases de la racine).
