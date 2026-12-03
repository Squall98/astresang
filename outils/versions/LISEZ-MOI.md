L'outil des versions V1, V2… d'Astresang : chaque version garde le code, les bases, le monde, le mod et les programmes, et on revient à n'importe laquelle en une commande.

Étape D0-03 (25/10/2026), décisions S9.35, IV.11, RF.19, MA.9. Conversation : « developpement/D0-03-versions-v1-v2-et-retour-en-une-commande ».

## Les commandes

Depuis la racine du projet (`E:\`) :

| Commande | Ce qu'elle fait |
|---|---|
| `outils\versions\versions liste` | les versions, celle qui est en place, les sauvegardes d'avant retour |
| `outils\versions\versions nouvelle -m "ce qui a changé"` | nouvelle version Vn (après une réussite prouvée) |
| `outils\versions\versions retour V1` | remet tout comme à V1 (ce qui était en place est sauvegardé avant) |
| `outils\versions\versions annuler` | défait le dernier retour ; relancée, défait l'annulation |
| `outils\versions\versions verifier [Vn]` | relit toutes les copies et contrôle leurs empreintes |
| `outils\versions\versions place` | place prise par les copies, et ce qui pourrait partir |

`versions.cmd` lance `versions.py` avec le bon Python (`"C:\Program Files\Python314\python.exe" -I outils\versions\versions.py …` marche aussi). Options : `--racine DOSSIER` (racine du projet, pour un essai), `--config DOSSIER` (où lire les deux fichiers de réglages).

## Ce qu'une version garde

- **Le code** : une étiquette annotée `Vn` sur le commit en place de chaque dépôt de `reglages.json` › `depots` (aujourd'hui `Astresang`, branche `astresang`). C'est ce qui ira sur GitHub avec le code (IV.11) ; le message est contrôlé par `outils\anonymat` (noms et chemins interdits) avant d'être posé.
- **Les bases** de `bases.json` (comptes, monde et personnages, diagnostic…) : copie cohérente par l'API de sauvegarde de SQLite (marche même si le serveur tourne), contrôlée par `PRAGMA quick_check`.
- **Les fichiers** de `reglages.json` › `fichiers` : `datos/world.zip` et les trois programmes compilés de la racine de `Astresang` (serveur, launcher, Studio), pour qu'un retour soit jouable tout de suite.
- **Les dossiers** de `reglages.json` › `dossiers` : `Cliente 3.6.10.11/Mods` (le mod AstresangFix).

Tout est copié dans `versions\objets\<sha256>.zst` (zstd niveau 9 : `world.db` 238 Mo → 19 Mo), **une seule fois par contenu** : deux versions qui ont la même base ou le même programme partagent la copie. Chaque copie neuve est relue (décompressée, empreinte comparée) avant d'être gardée. Le dossier `versions\` est hors du dépôt : rien n'en part sur GitHub (MA.9).

**Une étape qui crée une base l'ajoute à `bases.json`** (chemin depuis la racine, nom en mots simples, étape). Une base absente d'une ancienne version est mise de côté lors d'un retour à cette version, puis remise au retour suivant.

## Les règles de sûreté

- `nouvelle` refuse si un fichier suivi par git est modifié (une version ne garde que le code enregistré) ; elle prévient si des fichiers ne sont pas suivis. Si ces changements sont ceux d'une autre étape en cours dans un autre dépôt : `nouvelle -m "…" --sauf Astresang-Web` (31/10/2026) : ce dépôt garde son dernier enregistrement dans la version. Jamais pour ton propre travail non enregistré.
- `retour` refuse, **sans rien toucher**, si : le code a des changements non enregistrés, un programme tourne depuis `Astresang` ou le client (serveur, launcher, Studio, jeu), une copie est abîmée, une base est ouverte par un autre programme (dans ce dernier cas il défait ce qu'il avait commencé).
- Ordre d'un retour : relecture de toutes les copies → **sauvegarde de ce qui est en place** (`versions\avant-retour\<date>\`) → code (`git switch`) → fichiers en place mis de côté → nouveaux fichiers posés → **vérification de chaque empreinte** et du code.
- Les bases d'avant sont gardées **octet pour octet** dans `avant-retour\<date>\brut\` en plus de leur copie ; les autres fichiers y sont en copie exacte, relue avant que leur exemplaire mis de côté parte.
- Le code revient sur la branche si la version est sa pointe, sinon **hors branche** (la branche ne bouge pas, aucun commit n'est perdu) ; pour coder à partir d'une vieille version, créer une branche.
- Une seule commande des versions à la fois (`versions\verrou.json`). Un retour interrompu laisse `versions\retour-en-cours.json` : `annuler` remet tout.
- L'outil **ne supprime jamais** une version ni une sauvegarde : `place` dit ce qui pourrait partir, le responsable décide.

## Le dossier des versions (`<versions>\`)

`VERSIONS.md` (la liste : numéro, date, ce qui a changé, code, taille), `V1\version.json`… (contenu et empreintes de chaque version), `objets\`, `avant-retour\`, `etat.json` (version en place), `journal.log` (chaque commande).

## L'essai

`essai\essai_aller_retour.py` refait une copie du projet dans `essai\bac-a-sable\` (dépôt cloné, bases, programmes, mod), y crée V1 et V2, fait V1 → V2 → V1 → V2 en recalculant chaque empreinte sans l'outil, essaie les refus et l'annulation, et contrôle que le vrai projet n'a pas bougé (AstresangFix.dll du vrai client compris). Résultat dans `essai\resultat.log` et `essai\resultat.json`.
