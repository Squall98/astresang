# Maisons : achat, vente, code, coffre, guilde (étape D1b-37)

Code : `Astresang.Server/Astresang/Maisons/` (`Maisons.cs`, `StockMaisons.cs`, `ProtocoleMaisons.cs`,
`RoutesMaisons.cs`, `TextesMaisons.cs`), branché par deux blocs dans `Handlers/HouseHandler.cs` et la
déclaration des compétences dans `Managers/InteractiveRegistry.cs`. Phrases : `datos/textes_maisons.json`.
Tests : `Astresang.Tests/Astresang/MaisonsTests.cs`. Entrer et sortir : `docs/world.md` § 2.7.

## Messages, lus dans le client 3.6.10.11

Lus avec la carte du client et REA (pseudo-code dans le dossier de l'étape, `essais\rea\`) : gestionnaire
réseau des maisons `eqx` (ce qui arrive), traducteur des gestes `equ` (ce qui part), cadre `frx`,
fenêtres `HouseUI`, `PasswordPopup`, `PersonalGuildHouseManagerUi`. **Aucune capture officielle** : les
numéros viennent du code du client, pas d'un échange mesuré.

| Sens | Code | Champs | Rôle |
|---|---|---|---|
| S→C | `khr` | f1 d'occasion, f2 **n° de maison** (celui du `jss` f9, pas le modèle), f3 instance, f4 `khp` 0 acheter / 1 vendre, f5 prix | ouvre l'achat ou la vente (`bxe`) |
| C→S | `izv` | f1 instance (int64), f2 modèle | le client demande la plaque |
| S→C | `izr` | f1 `lnx` | la fenêtre `HouseUI` s'ouvre (`frx.bico` → `OpenHouseSaleWindow`) |
| C→S | `jal` | f1 prix | « Acheter » (`daz`) |
| C→S | `jan` | f1 prix, f2 instance, f3 en vente, f4 depuis l'intérieur | vendre, changer le prix, annuler (`dbd`, `dbe`) |
| S→C | `khx` | f1 d'occasion, f2 n° de maison, f3 achetée, f4 prix, f5 en vente, f6 instance | après achat / vente (cherché dans `jaa`) |
| S→C | `jaa` | f1 (répété) `lpx` | les maisons du compte (« Mes maisons ») |
| S→C | `jss` f9 | (répété) `lpx` | les maisons de la carte |
| S→C | `kia` | f1 `khy` 0 changer / 1 entrer, f3 longueur | fenêtre du code (`PasswordPopup`, 8 chiffres au plus) |
| C→S | `izq` | f1 code (vide : l'enlever) | changer le code (`dbc`) |
| C→S | `khv` | f1 code | entrer avec le code (`dbf`) |
| S→C | `khu` | f1 (rep. int64), f2 `khs` 0 bon / 1 faux / 2 | réponse au code (`bxo`) |
| C→S | `jao` | f1 partager, f2 modèle, f3 instance, f4 droits | droits de guilde (`dbb`) |
| C→S | `jai`, `jad` | (f3, f4 int) ; (f1 int64) | gestes `dba` / `dkf` non identifiés (expulser, téléporter ?) : **non traités** |
| S→C | `jak`, `jac`, `izu` | | mises à jour de la liste (guilde, vendue) : **non envoyés** (le serveur renvoie `jaa` en entier) |

**La plaque `lnx`** (numéros relus dans son écriture `lnx.cuje` ; le fichier `datos/protocolo_3.6.10.10.proto`
prenait pour un champ le « a un prix » de f7, ce qui décalait f8 à f12 : corrigé en D1b-123, avec `khx`) : f1 bool, f2 bool, f3 `les` (guilde), f4 fermée par un code,
f5 bool, f6 int, f7 prix (présent = en vente), f8 `lfi` propriétaire { f1 nom du personnage, f2 pseudo du
compte }, f9 bool, f10 int, f11 compétences, f12 instance. Le client lit f8 sans vérifier dès que f7 est là :
une maison libre part avec un propriétaire vide. Sans f7, la fenêtre s'ouvre en vente (c'est la sienne) ;
avec f7, en vente si le propriétaire est le joueur (nom et pseudo égaux), sinon en achat.

**Compétences** (SkillsDataRoot) : 84 Entrer, 97 Acheter, 98 Vendre, 108 Modifier le prix de vente,
100 Modifier le code, 81 Ajouter un code ; coffre : 104 Ouvrir, 105 Verrouiller, 106 Déverrouiller.
Chaque porte déclare 84, 97, 98, 100 ; le serveur répond selon qui clique. Le coffre de l'intérieur (dessin
12367, type 85) déclare 104 ; il ouvre `kci { f1: 100, f3: 4 }` puis `iwb`, les objets passent par `kcr`
comme la banque, `kla` → `khd`.

**Droits de guilde** (`ComputeRightsAsInt`) : 1 partager, 8 entrer (guilde), 16 entrer (hors guilde),
32 coffre (guilde), 64 coffre (hors guilde), 128 téléporter, 256 se reposer. Le serveur applique 8 et 32.

## La fenêtre d'achat plantait : correctif du 21/11 (reprise D1b-37)

Vu en jeu le 20/11 : `NullReferenceException` du client sur `khr` (`eqx.bbob` → `frx.bicn`) et sur `khx`
(`eqx.bbnz`). Lu avec REA (pseudo-code dans le dossier de l'étape, `essais\rea2\`) :

- `khr` : le client cherche la maison **f2** parmi les maisons de la carte (`RoleplayEntitiesService`,
  dictionnaire rempli par le champ **9 du `jss`**, `eqx.bbny`). Rien trouvé → `bxe` sans maison → `frx.bicn`
  plante avant d'envoyer `izv`.
- `khx` : il cherche f2 / f6 dans la liste des maisons du compte (`eqy`, remplie par **`jaa`**, `eqx.bboa`).
  Jamais reçue → liste nulle → `eqx.bbnz` plante.
- `lpx` (une maison, `mz..ctor`) : f2 n° de maison, f4 modèle (HousesDataRoot, donne nom et pièces), puis un
  seul des cas : **f7 `lpt`** (sur la carte : f1 éléments des portes, f2 plaques `lnx`) ou **f1 `lpu`** (du
  compte : f1 `lfe` { x, y }, f2 plaque). `my..ctor` lit le propriétaire (`lnx` f8) sans vérifier : toujours
  présent, vide pour une maison libre.

Le serveur envoie donc : les maisons de la carte dans le `jss` (accroche `Accroches.AjouterComplementCarte`,
une ligne à la fin de `ConnectionProtocol.BuildMapActors`), `jaa` à l'entrée dans le monde, avant chaque `khr`
et chaque `khx`, et au vendeur connecté quand sa maison est rachetée. Ici une porte = une maison = une
instance : le n° de maison et l'instance sont le même nombre (`Maisons.Instance`).

## Ce que fait le serveur

- Une maison = une porte (carte, élément), table `Maisons` ; son numéro d'instance (auto-incrémenté) est
  celui que voit le client. Elle appartient à un **compte** (nom et pseudo de l'acheteur gardés pour la plaque).
- **Prix des données** : celui de la porte (37 portes identifiées), sinon **celui de sa taille dans sa ville**
  (étape D1b-102, ci-dessous), sinon celui de son modèle (`datos/casas_3.6.10.10.json`), sinon le réglage
  `maisons.modele_par_defaut` (263, la moins chère, 1 000 000 kamas).
- **Achat** : garde des transactions (`Echange`, vers le vendeur), prix relu en base et égal à celui vu,
  kamas de la session ; une seule transaction SQLite. Revente : l'argent et le contenu du coffre vont à la
  **banque** du vendeur (rien ne se perd), code, prix et partage remis à zéro.
- **Code** : 1 à 8 chiffres ; le propriétaire et la guilde avec le droit 8 entrent sans code ; le bon code
  ouvre la porte une fois (le personnage entre tout de suite).
- **Coffre** : propriétaire, ou guilde avec le droit 32 ; table `MaisonCoffreObjets` (inscrite au donneur
  d'uid), uid et effets gardés, pile partagée = uid neuf ; garde `Coffre` (objet lié refusé).
- `.maison` : la liste de ses maisons ; `.maison guilde` / `.maison seul` dans sa maison.
- Réglages (panel, module « Maisons ») : `maisons.actif`, `maisons.modele_par_defaut`,
  `maisons.prix_par_defaut`, `maisons.prix_max`, `maisons.taille_code`, `maisons.cases_coffre`,
  `maisons.prix_selon_taille`.

## Prix selon la taille (étape D1b-102)

Décision du responsable (21/11) : une porte dont le modèle n'est pas connu coûte selon la taille de la maison, au
plus près de l'officiel. Code : `Astresang/Maisons/PrixSelonTaille.cs` ; tests `PrixSelonTailleTests`.

- `datos/prix_maisons.json` : des **groupes** de sous-zones (une ville, un village : Astrub, Bonta, Frigost…), chacun
  avec ses **paliers** de taille du plus petit au plus grand : pièces, **prix officiel** et modèle montré (nom de la
  maison). Tout vient des 261 modèles du client (HousesDataRoot) dont le nom porte la zone ; rien n'est inventé.
- `datos/casas_mundo_3.6.10.10.json` : chaque porte sans modèle a un champ `taille` (son palier) et `taille_selon`
  (comment il a été trouvé). Les 37 portes mesurées n'en ont pas et gardent leur prix officiel.
- La taille est estimée par un script (dossier de l'étape, `essais\scripts\taille_maisons.py`, à relancer si les
  données changent) : même bâtiment qu'une porte connue sur la carte voisine, sinon dessin de porte qui donne la taille
  dans le groupe (au moins 2 bâtiments connus d'accord), sinon le **plan** du bâtiment sur la carte du client (cases
  non marchables autour de la porte et plus grand dessin qui la couvre) rangé parmi les bâtiments du groupe et
  rapporté à la répartition des modèles officiels du groupe.
- Le lien porte → intérieur n'est pas dans le client (voir `Managers/Houses.cs`) : le nombre de cartes intérieures
  ne peut donc pas servir de mesure ; le nombre de coffres non plus (HousesDataRoot n'a que pièces et prix).
- Réglage `maisons.prix_selon_taille` (oui) : non = toutes les portes sans modèle au modèle par défaut, comme avant.
  Un prix se corrige à la main dans `prix_maisons.json` (relu au démarrage).

## Pas fait

La fenêtre « Mes maisons » elle-même (la liste `jaa` part, la fenêtre n'a pas été vue), le
verrou du coffre (105/106), expulser et téléporter, les instances multiples d'un même bâtiment (une porte =
une maison), la fenêtre de guilde du jeu (elle a besoin de `jaa` pour s'ouvrir : `.maison guilde` en attendant).

## Essai en jeu du 21/11 : la carte du monde du client et le coffre après reconnexion

- La fenêtre d'achat s'ouvre et l'achat par le bouton passe (V216). Mais `jaa` envoyait chaque maison du compte au
  cas 1 de `mz..ctor` (`lpu` : x et y seuls) : la sous-zone de la maison restait 0 et la carte du monde du client
  (`etw.bcin` → `eui.bcqu`, icônes des maisons) cherchait la sous-zone 0 (`SubAreasDataRoot.GetSubAreaById`) →
  NullReference à chaque `jaa` et `khx` dès que le compte a une maison. Maintenant : cas 6, `lpx f6: lps { f1: lgl
  { f1: carte, f2: x, f4: sous-zone, f5: y }, f2: plaque }` (offsets relus : `lgl+0x20` x, `+0x30` sous-zone en short,
  `+0x34` y). Pseudo-code : dossier de l'étape, `essais\rea3\`.
- Revenu dans l'intérieur sans la porte (reconnexion, redémarrage) : `MaisonDeLInterieur` prend la maison du compte
  dont la porte mène à cet intérieur avant la porte de retour (« Cette maison n'a pas de propriétaire » sinon).
- Le nom de la maison dans les messages vient des textes du jeu (`nameId` du modèle), comme la fenêtre ; le nom des
  données (en espagnol) n'est plus qu'un repli.
- Le premier achat demande le code PIN du compte (garde des transactions, `docs/pin.md`) : voulu.
- La fenêtre « Saisie du code » (kia f1 = 1) envoie `khw { f1: code }`, pas `khv` (trafic de l'essai) : le PIN tapé
  restait sans réponse (« Echange refusé : CodePin ») et le paquet non géré recopiait le code en clair dans le journal.
  `khw` est maintenant écouté par la fenêtre du PIN (`RoutesPinEnJeu`) et par les portes (`RoutesMaisons`).

## Étape D1b-221 : l'onglet Maisons de la fenêtre de guilde

`jjs { f2 (répété) : lpx }`, chaque `lpx` au cas 5 : `lpv { f2 plaque lnx, f3 droits, f5 lgl { carte, x, sous-zone,
y } }` (lu dans le client : `fft.gxj`, `iw.Update`). Les maisons dont `Maisons.Guilde` est la guilde du joueur
(`StockMaisons.DeLaGuilde`). Envoyé à l'entrée dans le monde (si le joueur a une guilde), en rejoignant une guilde
(`GuildHandler.JoinFrames`), vide en la quittant ou en étant exclu (`GoneAsync`), et à tous les membres connectés
après un partage, un retrait ou une revente. Vu en jeu le 26/11/2026 : nom, « Astrub [5,-18] Cité d'Astrub »,
propriétaire.
