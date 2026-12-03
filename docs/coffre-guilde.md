# Coffre de guilde et ressources de guilde (étape D1b-17)

Code : `Astresang.Server/Astresang/CoffreGuilde/`. Tests : `Astresang.Tests/CoffreGuilde/`.
Une ligne dans `Handlers/GuildHandler.cs` : la fenêtre des rangs reçoit aussi la liste des onglets.

## Ce que voit le joueur

- `.coffre` ouvre le coffre de sa guilde sur le premier onglet que son rang peut consulter ;
  `.coffre 2` sur un autre onglet ; `.coffre journal` : les 20 derniers dépôts et retraits des onglets
  qu'il peut voir (le nom de celui qui a bougé l'objet seulement avec le droit « Afficher le nom dans
  les transactions ») ; `.coffre ressources` : les ressources de la guilde.
- **4 onglets de 100 cases**, des **objets seulement** (pas de kamas, comme l'officiel). Un objet
  identique (même modèle, mêmes effets) déjà dans l'onglet reçoit la quantité au lieu de prendre une case.
- **Droits par rang et par onglet**, ceux de la fenêtre des rangs du jeu (Consulter, Déposer, Retirer) ;
  le meneur a tout. Rangs de départ du jeu : le bras droit a l'onglet 1 en entier, le nouveau venu rien.
  Les droits sont relus en base à chaque geste : un membre rétrogradé est refusé dès son geste suivant ;
  un membre exclu voit la fenêtre se fermer.
- **Mise à jour en direct** : un dépôt ou un retrait est envoyé aux autres membres qui regardent le même
  onglet (`itd` / `itc`).
- Garde des transactions (`GenreTransaction.Coffre`) : un objet lié (au personnage ou au compte) ne va pas
  au coffre ; les restrictions du compte s'appliquent.

## Réglages (panel, module « Coffre de guilde »)

| Clé | Départ | Pourquoi |
|---|---|---|
| `coffre_guilde.actif` | oui | — |
| `coffre_guilde.onglets` | 4 | le jeu en a 4 ; sur les serveurs classiques les données du client les donnent tous gratuits (`GuildChestTabs`, type de serveur -1, coût 0) |
| `coffre_guilde.cases` | 100 | officiel |
| `coffre_guilde.apres_banque_ms` | 600 | de la banque au coffre (`.coffre`) : le jeu répond `kla` à la fermeture de la banque et refermait un coffre ouvert dans le même envoi (trames lues à l'étape D1b-122) |

## Messages (lus dans le client 3.6.10.11, `developpement/D1b-17-coffre-de-guilde/essais/rea/`)

| Code | Sens | Contenu | Où dans le client |
|---|---|---|---|
| `kbk` | S→C | f1 type 22, f2 onglet, f3 cases | `emr.ztc` → `bjo(type, f3, f2)` ; 22 réseau = 28 client (`gjp.bkme`, table de saut lue octet par octet) ; `fwy.bivr` n'ouvre la fenêtre `GuildChestUi` que pour 28, `GuildChestUi.OpenNewChestTab(maxSlots, tabNumber)` |
| `ivl` | S→C | f1 (rep) `ito` | `eqq.mxf` → `StorageTabInformationWrapper.Create` → message interne `bkq`, écouté par la fenêtre du coffre (`fwy.bixd`) et par celle des rangs (`GuildRightsAndRanksUI.OnMultiTabStorage`) |
| `ito` | — | f1 (rep) types acceptés, f2 numéro, f3 droit retirer, f4 droit déposer, f5 icône, f6 droit consulter, f7 nom | `StorageTabInformationWrapper.Create` (offsets lus) |
| `iwb` | S→C | le contenu de l'onglet | comme la banque |
| `jll` | C→S | f2 numéro de l'onglet cliqué | **mesuré en jeu** (08/11/2026) ; le serveur répond `kbk` + `ivl` + `iwb` de l'onglet, ou refuse (texte) si le rang ne peut pas le consulter |
| `ivj` | S→C | f1 uid, quantité totale | le reste d'une pile du sac après un dépôt partiel (`iua` l'ajouterait à ce que le jeu affiche : vu en jeu, 37 blés − 10 déposés affichait 64) |
| `kcr` | C→S | f1 combien (-1 = la pile), f2 uid | comme la banque : le sens se lit à l'endroit où est l'objet |
| `itd` / `itc` | S→C | arrivé (ou pile changée) / parti du coffre | comme la banque |
| `kla` → `khd` | | fermer | comme la banque |

Types d'échange réseau → client (`gjp.bkme`) : 0-12 identiques, 14→18, 15→19, 16→20 (banque), 17→21,
18→22, 19→23, 20→26, 21→27, 22→28 (coffre de guilde). Droits (données `GuildRights`) : onglet 1 = 8, 24, 23 ;
onglet 2 = 31, 30, 29 ; onglet 3 = 32, 33, 34 ; onglet 4 = 35, 36, 37 (consulter, déposer, retirer) ;
2 = gérer le coffre ; 25 = nom dans le journal.

## Base (world.db)

- `CoffreGuildeObjets (Uid, Guilde, Onglet, Gid, Quantite, Effets)` : un objet est ici OU dans un sac ;
  inscrite au donneur d'uid (`DatabaseManager.InscrireTableDObjets`, au chargement du serveur).
- `CoffreGuildeOnglets (Guilde, Onglet, Nom, Picto)` : noms et icônes choisis (pas encore de message pour les changer). Sans nom choisi, le serveur envoie « Coffre n » (« Chest n », « Cofre n ») : le jeu affiche « Coffre : {nom} » et ne le remplit pas seul.
- `CoffreGuildeJournal` : chaque dépôt et retrait (onglet, quand, qui, objet, quantité).
- `GuildeRessources (Guilde, Ressource, Quantite)` et `GuildeRessourcesJournal` : la **table générique des
  ressources de guilde** (S6.14), pour les futurs dons (kamas, Osatons, ogrines, autres) : n'importe quel nom
  de ressource (minuscules, chiffres, `_ - .`), jamais sous zéro, chaque mouvement journalisé. Aucun don ni
  bonus branché : ce sera un choix de la fin du projet. (Les « kamas de guilde » des contributions existants,
  `Guilds.GuildKamas`, restent à part.)

## Ce que le jeu vérifie lui-même

Le jeu connaît les droits de son rang depuis la connexion : un onglet sans « Consulter » est cadenassé, et sans
« Déposer » / « Retirer » il refuse le geste avant d'envoyer quoi que ce soit. Un rang changé pendant que le membre
est connecté lui part tout de suite depuis D1b-122 (`jgz` + `jco`).

## Reprise D1b-73 (déplacer, modifier, niveaux, banque)

Lu dans le client 3.6.10.11 (carte du client + REA, `developpement/D1b-73-…/essais/rea/`) :

| Geste | Message | Ce qu'en fait le serveur |
|---|---|---|
| « Déplacer l'objet vers › Coffre : … » | C `kgy { f1 uid, f2 onglet d'arrivée, f3 quantité }` (action `cyc` → `emq.zsz`) | `CoffreGuilde.DeplacerEntreOngletsAsync` → `TransfererAsync` : droit « retirer » de l'onglet de départ et « déposer » de l'arrivée, onglet ouvert par le niveau, type accepté ; même uid pour une pile entière, pile identique regroupée |
| Clic droit sur un onglet › Enregistrer | C `jlp { f1 nom, f2 onglet, f3 (rep) types acceptés, f4 icône }` (`UpdateStorageTabUI.Save` → action `dci` → `eql`) | `ModifierOngletAsync` : droit 2 « gérer le coffre » ; nom ≤ `coffre_guilde.nom_max` ; tous les types cochés = pas de limite ; la liste `ivl` est renvoyée aux membres qui ont le coffre ouvert |

- **Pourquoi le menu était grisé** : `ito.f1` n'est pas une liste de types refusés mais `dropTypeLimitation`, la liste
  des types **acceptés** ; `GuildChestStorageUI.IsTransferTabDisabled` grise l'onglet visé si le type de l'objet n'y est
  pas. Le serveur envoie donc tous les types (`ItemTemplates.Type`) pour un onglet sans limite.
- L'ordre f2/f4 de `jlp` (onglet puis icône) suit `StorageTabInformationWrapper` ; la décompilation de `Save` a échoué
  (2 essais) : si f2 n'est pas un numéro d'onglet, f4 est pris comme onglet. À confirmer à l'écran (ESSAIS-BETA).
- **Niveau de guilde** (récompenses `GuildLevelRewards` du client) : onglet 1 au niveau 1, 2 au 3, 3 au 7, 4 au 11
  (`coffre_guilde.niveaux_onglets`, « 1,1,1,1 » = tout ouvert). Un onglet fermé n'est pas montré s'il est vide ; s'il
  garde des objets il reste visible, on en retire, rien n'y entre (texte du client « Vous ne pouvez que retirer… »).
- **Chez le banquier** : `.coffre` ferme la banque ouverte et ouvre le coffre ; `coffre_guilde.seulement_a_la_banque`
  (non par défaut) exige d'avoir ouvert sa banque sur la carte où l'on est. Le client 3.6 n'a pas de réponse de banquier
  « coffre de guilde » ni de bouton dans la fenêtre de la banque (`BankUi` et `GuildChestUi` sont deux fenêtres).
- Textes : `datos/textes_coffre_guilde.json` (fr, es, en).
- Banque : le reste d'une pile déposée part en `ivj` (quantité totale) au lieu de `iua` (qui additionnait).

## Reprise D1b-122 (banques, journal, suite d'onglets)

- **Le coffre des banques se clique** : sur l'officiel ce n'est pas une réplique du banquier. Le dessin 70671
  (type 388 « Coffre de guilde ») est posé sur 24 cartes, banques et halls. `CoffreDesBanques` le redéclare à
  l'arrivée sur la carte (`iwm`) et prend son `iwo`. Réglages `coffre_guilde.dessin`, `.type_interactif`,
  `.competence` (184, « Utiliser » : la compétence officielle n'est dans aucune capture). `.coffre` reste.
- **Journal** : onglet « Coffre » de la fenêtre Journal (`jil` f5), les 50 dernières lignes
  (`coffre_guilde.journal_lignes`) ; les déplacements d'onglet à onglet y sont aussi (colonne `Vers`).
- **Suite d'onglets sans trou** : le menu « Déplacer l'objet vers » lit l'onglet courant par sa place dans la
  liste (`liste[courant - 1]`). Un onglet fermé qui précède un onglet encore plein est donc montré, fermé.
- Un membre exclu ou parti voit son coffre se fermer ; un rang changé part tout de suite au jeu.
