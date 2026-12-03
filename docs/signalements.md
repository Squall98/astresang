# Signalements des joueurs (étape DP-22)

Un joueur en signale un autre ; le staff lit, juge et sanctionne. Cahier 5.7 et 10.2, décisions C9, S4.26, S5.68.

## D'où ils viennent (même formulaire, même table)

- **Jeu** : `.signaler <personnage> <raison>` (alias `.report`), ouverte à tous ; et, depuis DL-05, le **clic droit « Signaler »** du jeu sur un joueur (pseudo du chat, joueur croisé, joueur de la fin de combat) : le mod (`AstresangFix/Astresang/Signaler.cs`) intercepte la petite fenêtre du jeu et envoie `POST /api/lanceur/v1/signalements` (`Network/LauncherApi/Signalements.cs`, `docs/api-launcher.md` § 9), qui appelle `ServiceSignalements.DepuisLeMod` avec le personnage de la session et le lieu (`combat`, `chat`, `monde`). Pour `combat`, le serveur retrouve le combat commun (en cours, ou fini depuis au plus 30 min) et le marque signalé dans `combats.db` ; sans combat commun, le signalement est rangé `monde`. La réponse est dite au joueur dans le chat du jeu.
- **Site** : page `/signaler` (module du site `signalements`, coupable dans le panel), connecté seulement. Routes `GET` et `POST /site/v1/signalements`.
- **Discord** (DP-24) : `ServiceSignalements.Deposer` avec `SourceSignalement.Discord`.

## Les règles

- Le personnage visé doit exister (nom exact, sans la casse) et être à un **autre compte**.
- **3 par 24 heures** et par compte, tous moyens confondus (réglage `signalements.par_jour`).
- Le même joueur une seule fois tant que le premier signalement n'est pas jugé (24 h).
- **Messages joints** : les derniers messages des deux comptes (canaux, guilde, groupe, combat…) et leurs messages privés entre eux, sur 24 h (réglages `signalements.messages_joints` = 20, `signalements.messages_heures` = 24). Ils sont **copiés** dans `SignalementsMessages` : le journal du chat peut être archivé, la preuve reste.
- Une **alerte du staff** part à chaque signalement (réglage `signalements.alerte`), par `AlertesDuStaff` (panel et salon Discord du staff).

## Le score de fiabilité (staff seulement)

Calculé à partir des **seuls jugements du staff** :
- **celui qui signale** : part de ses signalements jugés fondés ; un « abusif » (faux exprès) pèse comme deux non fondés ;
- **celui qui est signalé** : part des signalements jugés contre lui qui étaient fondés, et combien de joueurs différents l'ont signalé en 30 jours.

Formule : `(fondés + 1) / (jugés + 2)` en %, on part donc de 50 % ; affiché à partir de 3 jugements (`signalements.fiabilite_recul`) ; sous 30 % (`signalements.fiabilite_seuil`), celui qui signale est marqué « peu fiable ». **Rien d'automatique** : c'est une indication pour le staff.

## Le panel

Rubrique « Sanctions et signalements », page `/r/moderation/signalements` (droit « Appliquer un malus ») : la liste (à traiter d'abord), puis un signalement avec ses messages, la fiabilité des deux côtés, les autres signalements des deux comptes, et le jugement : **fondé** (avec la sanction dans le même geste, la marche du barème présélectionnée ; un bannissement demande le droit de bannir), **non fondé** ou **abusif**. Les messages privés joints s'ouvrent au seul droit « Lire les messages privés », chaque lecture notée au journal du staff.

Routes : `GET /admin/v1/signalements[?etat=nouveau]`, `GET …/{n}`, `GET …/{n}/prives`, `POST …/{n}/juger` (`decision`, `note`, `type`, `motif`), `GET …/compte/{n}`.

## Ce que lit le joueur

En jeu : la réponse de la commande (numéro, nombre de messages joints, ce qu'il lui reste). Sur le site : ses signalements, « Reçu », « Traité : retenu » ou « Traité : non retenu ». Jamais la sanction ni la note du staff.

## Fichiers

`Astresang.Server/Admin/Signalements/` (magasin, service, commande, routes, réglages, module), `Comptes/RoutesSite.cs` (deux routes), `Admin/Socle/ApiAdmin.cs` (une route) ; côté web `Site/Modules/Signalements/`, `Panel/Modules/Signalements/`. Tests : `Astresang.Tests/Admin/SignalementsTests.cs`, `Astresang-Web/Tests/SiteSignalementsTests.cs`, `PanelSignalementsTests.cs`.
