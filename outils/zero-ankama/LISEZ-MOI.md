Outils « zéro Ankama » : relever, preuves à l'appui, tout ce que le jeu, ses mods, le launcher et le serveur envoient hors du PC, et mettre à l'abri les rapports Sentry.

Créé le 24/10/2026 par l'étape D0-01 (conversation « developpement/D0-01-inventaire-prouve-des-envois-vers-ankama-o »). Résultats de cette étape : `developpement\D0-01-inventaire-prouve-des-envois-vers-ankama-o\RAPPORT.md`.

## Les fichiers

| Fichier | Rôle |
|---|---|
| `surveiller.ps1` | Enregistre une séance : capture pktmon + trace ETW (qui envoie quoi à qui, par programme ; quel programme demande quel nom DNS ; programmes lancés). **Administrateur obligatoire.** |
| `analyser_capture.py` | Lancé à la fin par `surveiller.ps1` (ou à la main) : ne garde que les programmes du projet, écrit `RESUME.md`, `resume.json` et `capture-filtree.pcapng`. |
| `abriter_sentry.py` | Déplace les rapports Sentry en attente du client (copie, vérification SHA-256, puis retrait). |
| `couper_client.py` | (étape D0-05) Coupe dans les **fichiers** d'un client ce qu'un mod ne peut pas couper : Sentry éteint et son adresse neutralisée (`Dofus_Data\resources.assets`), MelonLoader hors ligne (`UserData\Loader.cfg`), configuration vers le serveur local (`StreamingAssets\version`) et, avec `--sans-rapporteurs`, `crashpad_handler.exe` et `UnityCrashHandler64.exe` renommés en `.coupe`. `--verifier` dit où en est chaque coupure ; pour modifier, `--sauvegarde <dossier>` garde d'abord chaque fichier d'origine (SHA-256 dans `sauvegarde.json`). |

Le garde d'essai (mod qui note et bloque les requêtes du jeu dans une **copie** du client) est dans `banc-essai\garde-envois\`. **Depuis l'étape D0-05, le vrai garde est dans AstresangFix** (`Astresang\AstresangFix\Astresang\ZeroAnkama.cs`, liste blanche réglable dans `UserData\MelonPreferences.cfg`, catégorie `[ZeroAnkama]`, journal `UserData\zero-ankama.log`).

## Couper un client (vrai client, copie, ou client à distribuer)

```
"C:\Program Files\Python314\python.exe" -I outils\zero-ankama\couper_client.py "Cliente 3.6.10.11" --verifier
"C:\Program Files\Python314\python.exe" -I outils\zero-ankama\couper_client.py "<client>" --sauvegarde "<dossier de sauvegarde>" --sans-rapporteurs
```

Pour revenir en arrière : recopier les fichiers du dossier de sauvegarde à leur place (et renommer les `.coupe`). Les fichiers d'origine du vrai client (25/10/2026) sont dans `developpement\D0-05-tout-couper-et-le-prouver-essai-7\essais\client-avant\`.

Sans droits administrateur, `developpement\D0-05-…\essais\outils\veille_connexions.py` relève toutes les 20 ms les connexions TCP des programmes du projet et le cache DNS : moins complet que pktmon (une connexion de moins de 20 ms peut lui échapper), mais sans accord de Windows.

## Marche à suivre : une séance surveillée

1. Fermer le jeu. Mettre les rapports Sentry à l'abri (sinon le jeu les renvoie au lancement) :

   ```
   "C:\Program Files\Python314\python.exe" -I outils\zero-ankama\abriter_sentry.py --vers <dossier d'essais>\sentry-a-l-abri
   ```

2. Dans un terminal **administrateur** (PowerShell) :

   ```
   powershell -ExecutionPolicy Bypass -File outils\zero-ankama\surveiller.ps1 -Sortie <dossier d'essais>\seance-x
   ```

   Il affiche « Surveillance en cours ». Option `-Duree 300` pour s'arrêter seul après 300 s.

3. Jouer la séance (dans le bureau séparé, par le launcher).
4. Arrêter : créer un fichier `STOP` dans le dossier de la séance (`New-Item <dossier>\STOP`), ou Ctrl+C.
5. Le script convertit tout et lance l'analyse. Lire `RESUME.md` :
   - « Vers Internet » : chaque destination, avec le programme, le nom DNS, le port, les octets ;
   - `capture-filtree.pcapng` : **seulement** les paquets de ces programmes vers Internet et leurs requêtes DNS (s'ouvre dans Wireshark).

Les fichiers bruts (`paquets*.etl`, `paquets*.pcapng`, `etw.etl`, `etw.xml`) contiennent **tout** le trafic du PC pendant la séance, y compris le trafic personnel : ils ne servent qu'à refaire l'analyse, puis partent dans `_a-supprimer\`.

### Les commandes pktmon à la main (si le script ne convient pas)

```
pktmon stop
pktmon start --capture --comp nics --pkt-size 512 --file-name C:\chemin\paquets.etl --file-size 2048 --log-mode multi-file
   ... la séance ...
pktmon stop
pktmon etl2pcap C:\chemin\paquets1.etl -o C:\chemin\paquets1.pcapng
```

`--comp nics` : seulement les cartes réseau (pas de doublons) ; `--pkt-size 512` : en-têtes, DNS et début du TLS ; en Wi-Fi, pktmon écrit des trames 802.11 annoncées comme Ethernet (l'analyseur le gère). pktmon ne dit pas quel programme envoie : c'est la trace ETW (`logman`, fournisseurs dans `fournisseurs.txt` du dossier de séance) qui le donne.

## Pièges rencontrés

- **Sans droits administrateur**, `logman` et `pktmon` répondent « Accès refusé » : vérifier avec `whoami /groups` (niveau « élevé »).
- Sous Windows PowerShell 5.1, `$ErrorActionPreference = "Stop"` fait échouer le script à la moindre ligne d'erreur de pktmon : le script garde « Continue » et vérifie les codes de sortie.
- En mode `multi-file`, pktmon numérote le fichier : `paquets1.etl`, pas `paquets.etl`.

## Blocage Internet du projet (23/11/2026)

`bloquer_internet.ps1` (administrateur) : règles du pare-feu « Astresang - zero envoi » qui bloquent toute sortie vers Internet (pas le réseau local ni Tailscale) du serveur, du launcher, du Studio et du jeu ; journal des blocages `C:\ProgramData\Astresang\pare-feu\pfirewall.log` et audit 5157 (nom du programme, journal Sécurité). `-Retirer` pour tout enlever. Lecture sans admin : `lire_blocages.py`. Veille des connexions sans admin, compilations comprises : `veille_projet.py <dossier>`.
