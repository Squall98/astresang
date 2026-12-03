# AstresangJournal : le journal du client

Mod MelonLoader (0.7.3) pour le client Dofus 3.6.10.11 d'Astresang. Il remplace Sentry (coupé) : chaque session du jeu laisse une trace lisible, nettoyée, sans avoir à reproduire un bug. Étapes 1 et 2 du cahier des charges, chapitre 11.3.

À part de AstresangFix : il marche même si AstresangFix plante, et il voit ses erreurs. Il est chargé le premier (`MelonPriority(-1000)`).

## Les fichiers, dans `<client>\UserData\Journal\`

- `session-AAAAMMJJ-HHMMSS.log` : une ligne par événement ;
- `session-AAAAMMJJ-HHMMSS.json` : le résumé de la session, recopié dans `derniere-session.json` ;
- `unity-AAAAMMJJ-HHMMSS.log` : tous les messages de Unity de la session (INFO compris), nettoyés, comme `Player.log` ; mais `Player.log` est commun à toutes les copies du jeu, ce fichier-là est propre à la copie et à la session ;
- **rotation** : 10 sessions gardées (le journal, son résumé et sa copie de Unity partent ensemble) ; **5 Mo au plus** par session : au-delà, les 3 premiers Mo et les 2 derniers, avec une ligne qui dit combien de lignes ont sauté.

Les fichiers sont ouverts en partage de lecture : on peut les lire pendant que le jeu tourne.

## Une ligne

```
16:46:12.215 | ERREUR | reseau | chat : Unable to write: current state is Disconnected. (x37 depuis 16:45:50) | carte=154010883
    à Ankama.SpinConnection.Network.Layers.TcpConnectionLayer:Write(Byte[])
```

- niveaux : `ETAPE`, `INFO`, `AVERT`, `ERREUR`, `EXCEPTION`, `GEL` ;
- catégories : `lancement`, `fermeture`, `contexte`, `reseau`, `gel`, `jeu`, `unity`, `mod`, `journal` ;
- `(xN depuis HH:MM:SS)` : la même erreur N fois depuis cette heure. Une erreur revue moins de 10 s après la précédente est comptée, pas réécrite (8 séries ouvertes à la fois : la boucle du chat alterne deux erreurs). La ligne de compte porte l'heure de la dernière fois ; une longue série écrit son total cumulé toutes les 10 s, et pour compter on garde le dernier ;
- `à …` : les fonctions de la pile (12 au plus), sans celles du système de journal ;
- `carte=` : la carte du joueur au moment de l'erreur, dès qu'il est en jeu ;
- `┌ … │ …` sous une erreur ou un gel : les derniers messages réseau (heure, `←` reçu / `→` envoyé, trois lettres du message, taille, connexion), seulement ceux arrivés depuis la dernière recopie (au moins les 20 derniers sous un gel).

## Ce qu'il note (étape 1)

| Quoi | D'où |
|---|---|
| Erreurs et exceptions du jeu et de Unity, avec la pile | `Application.logMessageReceivedThreaded` (les journaux d'Ankama y arrivent avec leur tag) |
| Avertissements et erreurs des mods (AstresangFix…), lignes `[Astresang]` | rappels de `MelonLogger` |
| Exceptions .NET non gérées | `AppDomain.UnhandledException` |
| Temps du lancement | heure du processus, `MelonLoader\Latest.log` (début, chargement des mods, Il2Cpp prêt), rappels du mod, première image, catalogue et données chargés (lignes `Addressables` et `DataCenterModule`), première carte |
| Carte du joueur | préfixe Harmony sur `MapInfoUI.UpdateContextualOptions(long)`, posé à la main dans un `try` |
| Fermeture | `OnApplicationQuit`, `Application.quitting`, `OnDeinitializeMelon`, `OnApplicationDefiniteQuit` (juste avant la sortie immédiate de AstresangFix), puis « toujours vivant +N s » chaque seconde tant que le processus vit |
| Contexte | versions du client (`Dofus_Data\StreamingAssets\version`), de Unity, de MelonLoader et des mods ; langue (`--langCode`) ; résolution |

Le résumé JSON garde aussi : nombre d'erreurs par niveau et par catégorie, première erreur, en jeu ou non, fin (`en_cours`, `normale`, `anormale`), durée de la fermeture. Si le jeu plante ou est tué, le résumé reste `en_cours` ; au lancement suivant, il passe à `anormale` et le nouveau journal le dit en première ligne.

## Ce qu'il note en plus (étape 2)

| Quoi | D'où |
|---|---|
| Connexion du jeu (« jeu », DotNetty) : vers où, connectée en N ms, ratée, fermée après N s | `Bootstrap.DoResolveAndConnectAsync` (adresse ; préfixe et suffixe), puis la tâche et `IChannel.Active` relus à chaque image ; erreurs du canal par `gjo.ExceptionCaught` |
| Connexion du chat (« chat », Spin) : pareil | préfixe sur `TcpConnectionLayer.ConnectAsync` (hôte, port), puis `m_status` relu à chaque image |
| Déconnexion demandée par le jeu, lecture coupée (chat) | préfixes sur `TcpConnectionLayer.Disconnect` et `ReaderThreadExceptionHandler` |
| Échecs d'authentification | le texte « Authentication failed » du journal de Unity (compté dans le résumé) |
| Requêtes HTTP du jeu : adresse, code, durée | `Il2CppSystem.Net.Http.HttpClient.SendAsync`, `UnityWebRequest.SendWebRequest` (les fichiers lus sur le disque seulement s'ils échouent) |
| Les 200 derniers messages réseau | jeu : décodeur `gjj.Decode` (reçus) et sortie de l'encodeur `gjk.Encode` (envoyés) ; chat : `TcpConnectionLayer.Write` (envoyés) et son codec `erq.TryDeserialize` (reçus). Nom lu après `type.ankama.com/` dans les premiers octets, sens, taille ; « ? » pour les messages sans nom (connexion et choix du serveur) ; battements de cœur et pings du chat non gardés |
| Écran de sélection du personnage | premier message `kvi` reçu (repère `ecran_selection` du lancement) |
| Gels | un fil de veille : plus de 5 s sans image (`OnUpdate`) → ligne `GEL` avec la scène et les derniers messages, puis « fin du gel : N s » ; suspendu sans le focus (`Application.focusChanged`, sauf `runInBackground`) et pendant la fermeture ; « pendant un chargement » si une scène ou des données lues d'un coup viennent de commencer |

Toutes les accroches sont posées à la main dans un `try` : si l'une manque, le journal le dit (« … : non suivies ») et le reste marche. Le résumé JSON (format 2) ajoute `reseau` (connexions, connexions_ratees, deconnexions, deconnexions_demandees, lectures_coupees, echecs_authentification, requetes_http, requetes_http_ratees) et `gels` (nombre, pendant_chargement, plus_long_s).

Plus tard : touche « Signaler un bug » (étape 3), lecture par le launcher (étape 4).

## Nettoyage

Avant d'être écrite, chaque ligne perd : le nom du profil Windows dans les chemins, le nom d'utilisateur et le nom du PC où qu'ils soient, le hash du Zaap (`ZAAP_HASH = …`, `hash=…`, `--hash, …`), les jetons, mots de passe, clés et tickets (`token=…`, `Bearer …`), les adresses IP hors de ce PC et du réseau local, les adresses de courriel. Les numéros de version et les noms de dossier du type `3.6.10.11` restent.

## Règles du fil d'écriture

Le rappel de Unity peut venir de n'importe quel fil : il ne fait que poser l'entrée dans une file en mémoire plafonnée (20 000 ; ce qui déborde est compté et noté). Un fil .NET en arrière-plan nettoie, regroupe et écrit toutes les 500 ms, et tout de suite après une exception. Il ne touche jamais un objet IL2CPP ni Unity, toutes ses attentes sont bornées, et il ne retient pas la fermeture du jeu.

## Compiler

Dans la solution (`Astresang.sln`). Comme AstresangFix : `-p:DofusClientDir=<client>` pour les références ; la DLL se dépose dans `<client>\Mods` sauf avec `-p:SkipModDeploy=true`. Sans client trouvé, seul le noyau (`Noyau\`) se compile, avec un avertissement.

Le dossier `Noyau\` ne dépend ni de Unity ni de MelonLoader : les tests (`Astresang.Tests\JournalClient`) le compilent tel quel.

## Lire le journal

`lire_journal.py` (dans les outils du projet) résume les 10 dernières sessions et regroupe les erreurs de toutes les sessions, avec les fonctions de la pile nommées par la carte du client.
