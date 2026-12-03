# Entrée en jeu : accueil, dernière connexion, file d'attente (étape DP-32)

Code : `Astresang.Server/Admin/Entree/` (`ReglagesEntree`, `Accueil`, `FileAttente`), appelé par
`Network/WorldEntry.cs` (bloc d'entrée reconstruit), `Handlers/CharacterSelectionHandler.cs` (visite précédente)
et `Admin/Ouverture/Ouverture.cs` (point de contrôle de l'entrée, DP-17). Tests : `Astresang.Tests/Admin/EntreeTests.cs`.

## Message d'accueil [3.7, PA-ACCUEIL-01]

- Réglage `accueil.message` (texte, 1 000 caractères au plus, effet immédiat) ; départ : « Bienvenue ! Bon jeu à toutes et à tous. » ; vide = aucun message.
- Le bloc d'entrée capturé contient l'accueil du jeu officiel : `lqn { f1: 1, f2: 89 }` (« Bienvenue sur DOFUS… », lien vers le site d'Ankama). `WorldEntry.Rebuilt` le remplace par le texte du panel, en texte libre (`ConnectionProtocol.BuildNotice`, info 0/0).

## « Dernière connexion : hier à 21 h 04, Lyon » [A13]

- Le bloc capturé contient `lqn { f2: 193 }` (« Dernière connexion à ce compte le … à … », celle du joueur qui a capturé) ; le serveur y mettait celle du personnage, avec l'IP (info 152). Il met maintenant une phrase en clair : jour en mots (aujourd'hui, hier, sinon la date), heure de Paris, et la **ville** de l'IP (listes d'IP de DP-05, `ModuleComptes` branche `Accueil.VilleDe`). L'IP n'est jamais montrée ; ville inconnue (IP locale, privée) : la phrase s'arrête à l'heure.
- La visite précédente est celle du **compte** (le personnage le plus récemment entré, `Characters.LastConnection` / `LastIp`), lue avant d'être écrasée. Base illisible : celle du personnage, comme avant.
- Réglage `accueil.derniere_connexion` (oui par défaut) pour la couper.
- Le site a déjà la sienne (`derniereConnexion` de la connexion, DP-07).

## Plafond et file d'attente [2.11]

- Plafond : `ouverture.plafond` (DP-17), 0 = aucun. Le staff passe toujours ; qui a déjà un personnage en jeu repasse.
- File : `ouverture.file_attente` (oui par défaut ; non = refus « serveur complet » de DP-17), `ouverture.file_garde_minutes` (3).
- Elle tient au **point de contrôle de l'entrée** (launcher et ticket de jeu), en mémoire : premier arrivé, premier servi ; une place libre va au premier de la file ; le joueur refusé lit « Le serveur est complet (N joueurs). Vous êtes 2/5 dans la file d'attente. Réessayez dans un instant : votre place est gardée 3 min. » ; celui qui passe garde sa place 3 min (le launcher demande deux fois) ; celui qui ne redemande plus la perd après 3 min.
- `GET /admin/v1/ouverture` donne `fileAttente { active, attente, comptes, reservees, garde }`.
- **DP-46** : se connecter au launcher (et `reprendre`) ne prend plus de place ni n'est refusé pour « complet » ; seul le ticket de jeu passe par la file (`EntreeLauncher.ConnexionSeulement`). Le refus du ticket dit `place`, `total`, `reessayerDans` (`ouverture.file_relance_secondes`, 20) ; la route `v1/file` garde la place et répond `attente` ou `a-vous` : le launcher n'a plus à faire recliquer le joueur (contrat : `docs/api-launcher.md` § 5). Phrases : `datos/textes_entree.json`.
- Entrée dans le jeu : le ticket (60 s) est donné pendant la réservation (≥ 1 min) ; une fois le personnage en jeu, la réservation tombe et la place reste prise. Rien à changer dans `ConnectionProtocol` ni `CharacterSelectionHandler`.
- Encore à la file : « Se connecter avec le site », au moment où le joueur autorise le launcher sur le site (`ServiceComptes.Launcher`, zone Comptes) ; l'échange du code, lui, n'en prend pas.

## La fenêtre de file du jeu (pas branchée)

Le client 3.6 a une vraie fenêtre de file : `Core.UILogic.Common.QueuePopup` (binding `QueuePopupBinding` : titre, texte,
boutons « Retour », « Retour aux serveurs », « Attendre » ; méthodes `UpdateLoginQueue`, `UpdateShortQueue`, `UpdateLongQueue`),
données `fpa` (deux entiers et un booléen : place, total, file de connexion ou de serveur), service `faa`. Textes : `ui.queue.wait`
« Vous êtes {0}/{1} dans la file d'attente. » (texte n° 1092395 de `fr.bin`), `ui.queue.server`, `ui.queue.timeOut`,
`ui.queue.long`, `ui.queue.back`, `ui.queue.backServer`. Le message du serveur qui l'ouvre n'est pas trouvé : le protocole de
connexion (`datos/protocolo_conexion_3.6.10.10.proto`) n'a aucun message {place, total}. Pour le trouver : décompiler dans
`GameAssembly.dll` la fonction qui construit `fpa` (REA, par une mini-DLL, `outils\rea\LISEZ-MOI.md`), puis remonter au gestionnaire
de message. Ensuite, la file pourra aussi s'afficher dans le jeu (au choix du serveur) au lieu du launcher.
