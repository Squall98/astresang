# Hôtel de vente (HDV)

Étape D1b-12 (ouvrir et lister), décodé dans le client 3.6.10.11 **sans capture** : formes des messages
lues dans les classes du protocole (`missions\carte-du-client`), sens lus dans le code du jeu par REA
(`emz` = gestionnaires de l'HDV, `emw` = actions de l'interface, `AuctionHouseUI`, `fu.mvm`). Prouvé en
jeu le 04/11/2026 (copie de l'atelier, offres d'essai). Code : `Astresang.Server/Astresang/Hdv/`.
Tests : `Astresang.Tests/Hdv/HdvTests.cs`.

## Les HDV du jeu

- Sept HDV dans `AuctionHousesDataRoot` : 1261 ressources, 1262 équipements, 1263 consommables,
  1264 runes, 1265 créatures, 1266 âmes, 1267 cosmétiques ; lots 1, 10, 100, 1000.
- Un élément de carte est un HDV si son dessin a le type d'interactif 313, 314, 315, 318, 319, 320
  ou 381 (`tipos_interactivos`). 14 éléments connus (dessins vus dans les captures) ; un HDV dont le
  dessin n'y est pas reste un décor.
- Compétences : 97 « Acheter », 98 « Vendre » (`SkillsDataRoot`), déclarées par `InteractiveRegistry`.
- Les types d'objets de chaque HDV (catégories de l'onglet Acheter) : `HotelsDeVente.Types.cs`, fabriqué
  depuis le client par `developpement\D1b-136-nettoyage-des-sources\essais\faire_hdv.py` (étape D1b-136).
  Le client ne dit pas quel type va dans quel HDV ; la règle part de sa catégorie (`ItemTypesDataRoot.categoryId` :
  0 équipement — créatures pour le super-type 12 —, 1 consommables, 2 ressources, 5 cosmétiques ; 3 quête et
  4 autres : aucun HDV), seulement pour les types qui ont au moins un objet échangeable (bit 4 de
  `ItemsDataRoot.m_flags`). Choix du projet : la forgemagie (potions, runes, orbes, runes de transcendance,
  runes astrales, gravures) a l'HDV des runes ; pierres d'âme pleines, âmes de gardien et d'archimonstre
  celui des âmes ; la nourriture boost va aux consommables. Un type vendu avant que la règle enlève ou
  déplace reste où il était (114, 167, 297 ; voir `QUESTIONS.md` de l'étape).
- Les emplacements d'équipement (`ControleEquipement.Emplacements.cs`, même script) : les
  `possiblePositions` des super-types du client (emplacements 0-15). Gardés en plus à l'emplacement 8 :
  les certificats 97, 196, 207 (le serveur les monte encore, `Mounts.RideableTypes`), 197 et 301.

## Messages

| Sens | Code | Forme | Rôle |
|---|---|---|---|
| S→C | `kdw` | `f1 kfw` | ouvre l'HDV, onglet Acheter (le jeu passe en échange de type 9) |
| S→C | `kby` | `f1 [kbw]`, `f3 kfw` | ouvre l'HDV, onglet Vendre (type 8) ; `kbw` = `f2 kfa` (objet : gid, effets, uid, quantité), `f3` prix, `f4` heures restantes |
| — | `kfw` | f1 id (revient dans `iov`), f2 niveau max, f3 places, f4 id de l'HDV, f5 taxe (float), f6 délai d'invendu (h), f7 taxe de modification (float), f9 types d'objets, f10 lots | le descripteur |
| C→S | `kdk` | `f2` suivre, `f4` type d'objet | clic sur une catégorie |
| S→C | `kda` | `f1 [gid]`, `f2` type | les objets de ce type en vente ici (« Afficher uniquement… en vente ») |
| C→S | `keh` | `f1` gid, `f2` suivre | clic sur un objet |
| S→C | `kbt` | `f1` type, `f2` gid, `f3 [kbr]` | ses offres ; `kbr` = `f1` uid, `f4` effets, `f5` gid, `f6 [prix par lot]` (0 = pas de lot) |
| C→S | `iov` | `f1` 6 Acheter / 5 Vendre, `f2` carte, `f3` id du descripteur | changer d'onglet |
| C→S | `kla` | | fermer : route à condition « HDV ouvert » (D1b-13), le serveur oublie l'HDV et répond `khd` |

## Vendre, acheter, retirer (étape D1b-13)

Lu dans le client 3.6.10.11 avec REA (`emz` = gestionnaires, `emw` = actions, `AuctionHouseSell`), le 08/11/2026.
Code : `GestesHdv.cs` (messages, garde, joueur), `VentesHdv.cs` (écriture en base, une transaction par geste).
Tests : `Astresang.Tests/Hdv/HdvVentesTests.cs`.

| Sens | Code | Forme | Rôle |
|---|---|---|---|
| C→S | `kge` | `f1` prix du lot (long), `f2` uid du sac (int), `f3` quantité | **mettre en vente** (« Mettre en vente » puis « Valider » ; vu en jeu le 08/11/2026, pas dans `emw`) ; partagé avec le mode marchand : route à condition « HDV ouvert » |
| C→S | `kch` | `f1` uid de l'offre (int), `f2` nouveau prix, `f3` quantité | changer le prix (`OnConfirmModifyObject` via `emw.zvv`) ; route à condition « HDV ouvert » |
| C→S | `kcr` | `f1` -quantité, `f2` uid de l'offre | retirer (`OnConfirmWithdrawObject` crée un déplacement de quantité négative) ; code partagé : route à condition « HDV ouvert » |
| C→S | `kbm` | `f1` uid de la ligne (`kbr.f1`), `f2` prix vu, `f3` lot | acheter (`AuctionHouseBuy.BuyItem` via `emw.cpw`) |
| C→S | `kbz` | `f1` gid | prix avant de vendre |
| S→C | `kes` | `f1` kfa (gid, effets, uid de l'offre, quantité), `f2` prix, `f4` heures restantes | une offre entre dans « mes ventes » (`emz.zwo`, ajout à la liste du vendeur) |
| S→C | `ken` | `f1` uid de l'offre | une offre sort de « mes ventes » (`emz.bdd`) |
| S→C | `kcq` | `f3` gid, `f4` prix moyen d'une unité, `f5` kco { `f1` [meilleur prix par lot], `f3` tous identiques } | réponse à `kbz` (`emz.lxi` lit f4 et f5.f1) |
| S→C | `kfi` | `f1` effets, `f2` type, `f3` gid, `f4` [prix par lot], `f5` uid, `f6` effets | une ligne ajoutée aux offres d'un objet (`emz.bkl`) ; pas utilisé (on renvoie `kbt` entier) |
| S→C | `kgp` | `f1` kgn, `f2` [prix], `f3` uid, `f4` effets, `f5` gid, `f6` type | une ligne mise à jour (`emz.kv`) ; pas utilisé |
| S→C | `kgv` | `f1` gid, `f2` type, `f4` uid | une ligne retirée, et l'objet de la catégorie s'il n'en reste plus (`emz.hfj`) ; pas utilisé |
| C→S / S→C | `lar` / `las` | `las { f1 [laq], f2 [int], f3 [laq] }`, `laq` à 7 champs | historique des ventes : fait par D1b-66 (ci-dessous) |

Règles (officiel, source Perplexity, tutoriel Dofus Touch « acheter-vendre » et forum) :
- la **taxe** (`hdv.taxe_pourcent`, 2 %, arrondie au kama supérieur) se paie à la mise en vente, jamais rendue ;
  changer un prix coûte `hdv.taxe_modification_pourcent` (1 %) du nouveau prix ;
- les **kamas d'une vente vont à la banque du compte vendeur**, même déconnecté ; s'il est en jeu, une ligne le prévient ;
- un **invendu** (après `hdv.delai_invendu_heures`) revient dans la banque, identique, à l'ouverture d'un HDV ou à
  l'entrée en jeu d'un personnage du compte ;
- lots 1, 10, 100, 1000 ; places : `hdv.places_par_niveau` × niveau, par compte et par HDV ;
- l'objet garde sa chaîne d'effets telle qu'en base (lignes cachées comprises : reliquat `-1`, signatures) de bout en bout ;
  une pile vendue entière garde son uid, une part en prend un neuf ; au retour, un uid repris entre-temps est remplacé ;
- acheter : la moins chère des offres de la même ligne (même objet, mêmes effets), de la taille du lot, **pas plus chère
  que le prix vu** ; sinon « ce lot n'est plus en vente à ce prix » ;
- tout passe par `GardeTransactions` (restrictions des deux comptes, objets liés refusés) puis `Conclure` (frise).
- Ventes notées dans `hdv_ventes` (prix moyen = moyenne par unité des 20 dernières ventes de l'objet).
## Où se brancher

- Aiguillage (`RoutesHdv`) : `kdk`, `keh`, **`iov`**, `kch`, `kbm`, `kbz`, et `kcr`, `kla` seulement HDV ouvert. `iov` est aussi le clic sur un PNJ : ce qui n'est
  pas un onglet de l'HDV ouvert repart tel quel dans `NpcHandler.InteractAsync`. Une autre étape qui veut
  `iov` passe par `NpcHandler`, pas par une seconde route (l'aiguillage refuse deux routes).
- Offres : table `hdv_offres` de `world.db` (`MagasinHdv`, créée au premier besoin). Une offre = un lot,
  vendeur (compte, personnage), uid et effets de l'objet, prix, date de fin.
- Réglages (module « Hôtel de vente ») : `hdv.actif`, `hdv.taxe_pourcent` (2), `hdv.taxe_modification_pourcent` (1),
  `hdv.places_par_niveau` (2), `hdv.delai_invendu_heures` (672), `hdv.niveau_max_objet` (200).
- État par connexion : `EtatModules.De<EtatHdv>` (oublié à la sortie du monde).

## Historique des ventes et prix moyens (étape D1b-66)

Lu dans le client 3.6.10.11 avec REA le 18/11/2026 (`emz.nec`, `emz.zww`, `lc.nyb`, `SalesHistoryUI`, service des prix
moyens `elx`). Code : `GestesHdv.HistoriqueAsync`, `GestesHdv.EnvoyerPrixMoyensAsync`, `VentesHdv.Historique`,
`VentesHdv.PrixMoyens`. Tests : `Astresang.Tests/Hdv/HdvHistoriqueTests.cs`.

| Sens | Code | Forme | Rôle |
|---|---|---|---|
| C→S | `lar` | vide | ouvrir la fenêtre « Historique des ventes » (aussi par un lien du chat, hors HDV) |
| S→C | `las` | `f3 [laq]` (f1, f2 pas lus) ; `laq` = `f1` prix du lot, `f3` date ISO (`DateTime.Parse`), `f4` 0 vendu / 1 invendu, `f5` ldm { `f1` gid, `f2` quantité, `f4` effets }, `f6` id de l'HDV | les listes « Vendus » et « Invendus » (`m_soldItems`, `m_unsoldItems`) ; une ligne sans `f5` est ignorée |
| S→C | `ivi` | `f2 [ivg { f1 gid, f2 prix moyen d'une unité }]` (f1 pas lu) | prix moyens gardés par le jeu pour la journée (option `itemAveragePricesUpdate`) ; colonne « Prix moyen » de l'onglet Acheter |

- `ivi` était pris pour « les compteurs du compte » (`Op.cs`, `docs/opcodes.md`) : ce sont les prix moyens officiels
  (ids 44 à 34 352 = gids, valeurs = prix). Le serveur l'envoie à l'entrée en jeu et à l'ouverture d'un HDV.
- Sans prix du jour, le jeu redemande chaque heure par un message vide (classe non nommée par la carte) : pas branché.
- Invendus gardés dans `hdv_invendus` (écrits avec le retour en banque) ; présence du compte dans `hdv_vu` : à l'entrée
  en jeu, une ligne dit les ventes faites depuis la dernière sortie (réglage `hdv.resume_absence`).
- Niveau maximum contrôlé par le serveur (`level` de l'objet > `hdv.niveau_max_objet` : refus).
- `kge` met toujours en vente, `kch` change toujours un prix (avant, un uid redonné pouvait faire prendre l'un pour l'autre).
- Réglages ajoutés : `hdv.prix_moyen_ventes` (20), `hdv.historique_jours` (30), `hdv.historique_lignes` (500),
  `hdv.resume_absence` (oui). Phrases : `datos/textes_hdv.json` (fr, es, en ; repli `TextesHdv`).


## Numéros d'objet au retour (étape D1b-47)

- Quand une offre revient (retrait, achat, invendu rendu en banque), son uid est gardé seulement s'il n'est porté
  par aucun autre objet : `VentesHdv.UidLibre` demande à `DatabaseManager.UidPris` (sacs, banque, coffre du havre-sac
  et tout rangement inscrit par `DatabaseManager.InscrireTableDObjets`, sauf `hdv_offres`) puis regarde les **autres**
  lignes de `hdv_offres`. Sinon uid neuf. Avant, l'HDV gardait sa propre liste (sac + banque seulement).
- Journal : `[HDV] Prix moyens envoyés au compte … : N objet(s).` à chaque envoi de `ivi` (entrée en jeu, ouverture d'un HDV).
- Tests : `HdvVentesTests` (uid pris par le coffre du havre-sac, uid porté par une autre offre, retrait ordinaire sans uid neuf).
