# Messages réseau des systèmes V1 (montures, classe, altérations, anomalies, agression, arène, guilde, compagnons)

Étape D1b-271, 30/11/2026. Client **3.6.10.11**. Données machine : `datos/v1-systemes/messages.json` (même contenu).

## Comment c'est prouvé

- **Code et champs** : lus dans le client lui-même. Chaque champ protobuf a une constante « numéro de champ » juste avant lui ;
  on aligne ces constantes sur les propriétés du message (ordre de déclaration). Les propriétés en lecture seule de type booléen
  sont des `Has…` (champ facultatif) et ne sont **pas** des champs ; un `oneof` n'a pas de stockage propre (marqué « oneof »).
- **Attention** : `datos/protocolo_3.6.10.10.proto` compte ces `Has…` comme des champs et se décale (ex. `hqu`, `htu`, `hsa`) :
  pour ces messages, **suivre ce document**, pas le .proto. La colonne « écart » le signale.
- **Sens** : la fonction du client qui reçoit le message (gestionnaire) lance un petit événement, et la fenêtre qui l'écoute garde son
  vrai nom (`PaddockUi.OnPaddockInfoUpdateEvent`…). Pour une demande, c'est l'inverse : la fenêtre crée une « action » que le service
  transforme en message. Index complet fonction → classes lues (jetons IL2CPP) : `essais/outils/refs.db` de l'étape.
- **REA (Ghidra 12.2)**, une décompilation à la fois, pour les points qui comptent : `eex.egj`, `eex.cuh` (altérations),
  `fqb.bhqx`, `eqq.bbez`, `fqb.bhsc` (changement de classe), `eoy.bang` (agression), `ehl.xww` (anomalies),
  `PaddockUi.OnGaugeClicked`, `mk.md` (champs de `Ride`), `GuildMissions.OnEnable`, `gim.bkiy`, `gim.bkix`, `fkv.cyw` (compagnons).
  Sorties brutes : `developpement/D1b-271-…/essais/rea/`.
- **Noms** : *attesté* = nom de la liste fermée des noms réels du client (`datos/nombres_reales_3.6.10.10.tsv`) et rôle qui colle ;
  *probable* = nom de la liste mais deux candidats ; *déduit* = nom absent de la liste, choisi d'après le rôle.
- **Réponses** : le modèle des réponses est `oneof { code d'erreur, résultat }`. Un `…Response` part en racine 3 avec l'id de la demande ;
  un `…Event` en racine 1 (`docs/protocol.md`).


## Montures, étable et enclos (Ride, Paddock)

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `hqx` | C→S | GetStableRidesRequest *(déduit)* | Ouverture de la fenêtre d'élevage : demande le contenu de l'étable. |
| `huz` | S→C | GetStableRidesResponse *(attesté)* | Réponse : les montures de l'étable (ou une erreur). |
| `hrl` | C→S | PaddockOpenRequest *(attesté)* | Choix d'un enclos dans la fenêtre des enclos. |
| `hrc` | S→C | PaddockOpenResponse *(probable)* | Réponse à l'ouverture d'un enclos : état et contenu de l'enclos (fenêtre « enclos ouvert »). |
| `hql` | S→C | (enclos ouvert depuis la carte) *(déduit)* | Ouverture d'un enclos avec l'étable : état, contenu de l'enclos et montures de l'étable (remplit les deux listes de la fenêtre). |
| `hue` | C→S | PaddockAccessibilityRequest *(attesté)* | Ouverture de la fenêtre des enclos : demande les enclos accessibles. |
| `hus` | S→C | PaddockAccessibilityResponse *(déduit)* | Réponse : quels enclos sont accessibles. |
| `hsy` | S→C | PaddockAccessibilityUpdateEvent *(attesté)* | Mise à jour des enclos accessibles (et de leurs informations). |
| `hqq` | C→S | PaddockCloseRequest *(déduit)* | Fermeture de la fenêtre des enclos (vide). |
| `hsz` | S→C | PaddockStateUpdateEvent *(déduit)* | Changement d'état de l'enclos ouvert. |
| `hua` | S→C | PaddockInformationUpdateEvent *(déduit)* | Mise à jour du contenu de l'enclos (jauges, montures) ; rafraîchit aussi la fenêtre de remplissage des jauges. |
| `hun` | C→S | ActivatePaddockGaugeRequest *(déduit)* | Clic sur une jauge pas encore active : l'activer (PaddockUi.OnGaugeClicked, branche « absente de la liste active », lu par REA). |
| `htr` | S→C | ActivatePaddockGaugeResponse *(attesté)* | Réponse : jauge activée. |
| `hqw` | C→S | DeactivatePaddockGaugeRequest *(déduit)* | Clic sur une jauge active : la désactiver (branche « déjà dans la liste active »). |
| `hsh` | S→C | DeactivatePaddockGaugeResponse *(attesté)* | Réponse : jauge désactivée. |
| `htl` | C→S | SimulatePaddockGaugeBoostRequest *(attesté)* | Fenêtre de remplissage : simule l'effet des objets posés sur les jauges. |
| `hum` | S→C | SimulatePaddockGaugeBoostResponse *(attesté)* | Réponse : valeurs simulées des jauges. |
| `hub` | C→S | ApplyPaddockGaugeBoostRequest *(déduit)* | Applique des objets d'élevage aux jauges (bouton « Appliquer », double clic ou glisser d'un objet). |
| `htf` | S→C | ApplyPaddockGaugeBoostResponse *(probable)* | Nouvelles valeurs des jauges de l'enclos (après application). |
| `hse` | C→S | AddRidesFromItemRequest *(attesté)* | Met en étable/enclos des montures depuis l'inventaire (certificats). |
| `hty` | S→C | AddRidesFromItemResponse *(attesté)* | Réponse : montures ajoutées. |
| `hsn` | C→S | GetRidesAsItemRequest *(déduit)* | Renvoie des montures dans l'inventaire (en certificats). |
| `hti` | S→C | GetRidesAsItemResponse *(attesté)* | Réponse : montures retirées (passées en objets). |
| `huh` | C→S | MoveRidesRequest *(attesté)* | Déplace des montures entre étable, enclos et monture portée (glisser, double clic, menus). |
| `hur` | S→C | MoveRidesResponse *(attesté)* | Réponse : montures déplacées (ajout/retrait dans les listes). |
| `hut` | C→S | RideRenameRequest *(déduit)* | Renomme une monture. |
| `hqp` | S→C | RideRenameResponse *(attesté)* | Réponse au renommage. |
| `hqv` | C→S | CloneRidesRequest *(déduit)* | Clonage : deux montures choisies dans la fenêtre de clonage. |
| `hsm` | S→C | CloneRidesResponse *(attesté)* | Résultat du clonage (nouvelle monture). |
| `hsv` | C→S | ExtractRidesRequest *(déduit)* | Extraction (bouton « tout extraire ») des montures choisies. |
| `hrh` | S→C | ExtractRidesResponse *(attesté)* | Résultat de l'extraction. |
| `htu` | C→S | BreedRideRequest *(attesté)* | Accouplement validé (fenêtre d'accouplement). |
| `hsu` | S→C | BreedRideResponse *(attesté)* | Résultat de l'accouplement (petits, parents). |
| `hsa` | C→S | BreedRideSimulationRequest *(déduit)* | Accouplement en préparation : demande les probabilités. |
| `hrz` | S→C | BreedRideSimulationResponse *(attesté)* | Probabilités de l'accouplement (aperçu, potions de capacité). |
| `hsb` | S→C | (non nommé) *(déduit)* | Deux entiers gardés par le service des montures, sans fenêtre au bout (sens non lu). |
| `hqu` | donnée | Ride *(attesté)* | Une monture (lue par mk.md, REA). |
| `hta` | donnée | (contenu d'un enclos) *(déduit)* | Jauges, jauges actives et montures d'un enclos. |

### `hqx` — GetStableRidesRequest (C→S, nom déduit)

Ouverture de la fenêtre d'élevage : demande le contenu de l'étable.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `bool` |  | booléen (vrai à l'ouverture ; sens exact non lu) |

- **Fonctions du client** : `eqa.baxd (0x1855770)`, `eqa.fad (0x1856150)`, `eqa.gly (0x18561e0)`
- **Écran** : Breeding.BreedingUi..ctor → `dfv`

### `huz` — GetStableRidesResponse (S→C, nom attesté)

Réponse : les montures de l'étable (ou une erreur).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `huw (oneof)` | énuméré huw | code d'erreur (énuméré huw) |
| 2 | `hux (oneof)` | hux { 1: dict<string, hqu> } | les montures de l'étable (hux : dictionnaire id texte → Ride) |

- **Fonctions du client** : `eqc.baxx (0x185e060)`, `eqc.cnj (0x185f700)`, `eqc.mmy (0x18698c0)`
- **Écran** : `cdi` → Breeding.BreedingUi.OnStableRideList
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 1: huw, 2: bool

### `hrl` — PaddockOpenRequest (C→S, nom attesté)

Choix d'un enclos dans la fenêtre des enclos.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hrj (oneof)` | hrj vide | repère vide (hrj) : l'enclos courant |
| 2 | `int (oneof)` |  | rang de l'enclos choisi dans la liste |

- **Fonctions du client** : `eqa.bawy (0x1854da0)`, `eqa.cdt (0x1855b80)`, `eqa.cgi (0x1855c30)`
- **Écran** : Breeding.PaddockUi.OnPaddockSelected → `dgi`

### `hrc` — PaddockOpenResponse (S→C, nom probable)

Réponse à l'ouverture d'un enclos : état et contenu de l'enclos (fenêtre « enclos ouvert »).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hqz (oneof)` | énuméré hqz | code d'erreur (énuméré hqz) |
| 2 | `hra (oneof)` | hra { 1: hqi, 2: hta } | résultat (hra : état hqi + contenu hta) |
| 3 | `int` |  | entier (id de l'enclos, supposé) |
| 4 | `hra` | hra { 1: hqi, 2: hta } | contenu (hra) |

- **Fonctions du client** : `eqc.baxs (0x185c1a0)`, `eqc.dxp (0x1860570)`, `eqc.hjk (0x18648a0)`
- **Écran** : `ceh` → Breeding.BreedingUi.OnOpenedPaddockInfo ; `ceh` → Breeding.PaddockUi.OnOpenedPaddockInfo
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 3: int, 4: bool, 1: hra, 2: hqz
- **Note** : hql envoie le même événement d'écran (ceh) : l'un des deux est la réponse, l'autre un envoi du serveur (ouverture depuis la carte).

### `hql` — (enclos ouvert depuis la carte) (S→C, nom déduit)

Ouverture d'un enclos avec l'étable : état, contenu de l'enclos et montures de l'étable (remplit les deux listes de la fenêtre).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hqj` | énuméré hqj | état (énuméré hqj) |
| 2 | `hta` | hta { 1: liste<htz>, 2: liste<hqf>, 3: dict<string, hqu> } | contenu de l'enclos (hta) |
| 3 | `dict<string, hqu>` | hqu { 1: int, 2: liste<lng>, 3: int, 4: bool, 5: string, 6: liste<hqr>, 7: bool, 8: liste<hqe>, 9: hqs, 10: bool, 11: int, 12: int } | montures de l'étable (id texte → Ride) |

- **Fonctions du client** : `eqc.baxn (0x185aeb0)`, `eqc.hl (0x1864ca0)`, `eqc.iqk (0x18663d0)`
- **Écran** : `cdi` → Breeding.BreedingUi.OnStableRideList ; `ceh` → Breeding.BreedingUi.OnOpenedPaddockInfo ; `ceh` → Breeding.PaddockUi.OnOpenedPaddockInfo

### `hue` — PaddockAccessibilityRequest (C→S, nom attesté)

Ouverture de la fenêtre des enclos : demande les enclos accessibles.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `huc` | huc { 1: bool, 2: string } | filtre (huc : booléen + texte) |

- **Fonctions du client** : `eqa.bawz (0x1854e50)`
- **Écran** : Breeding.PaddockUi.OnEnable → `dgf`

### `hus` — PaddockAccessibilityResponse (S→C, nom déduit)

Réponse : quels enclos sont accessibles.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<int, bool>` |  | id d'enclos → accessible oui/non |

- **Fonctions du client** : `eqc.baxt (0x185c5a0)`, `eqc.eho (0x18610b0)`, `eqc.lix (0x1868b00)`, `emc.ndc (0x176e290)`
- **Écran** : `cef` → Breeding.PaddockUi.OnAccessiblePaddocks

### `hsy` — PaddockAccessibilityUpdateEvent (S→C, nom attesté)

Mise à jour des enclos accessibles (et de leurs informations).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<int, bool>` |  | id → accessible |
| 2 | `hsw` | hsw { 1: long, 2: long, 3: long, 4: long, 5: string, 6: string } | informations (hsw : 4 entiers longs, 2 textes) |
| 3 | `dict<int, bool>` |  | id → booléen |

- **Fonctions du client** : `eqc.baxl (0x185ab20)`, `eqc.bsa (0x185efc0)`, `eqc.ebv (0x1860970)`
- **Écran** : `ceg` → Breeding.PaddockUi.OnAccessiblePaddocksUpdate

### `hqq` — PaddockCloseRequest (C→S, nom déduit)

Fermeture de la fenêtre des enclos (vide).

Aucun champ.

- **Fonctions du client** : `eqa.bawx (0x1854d20)`
- **Écran** : Breeding.PaddockUi.OnDisable → `dgg`

### `hsz` — PaddockStateUpdateEvent (S→C, nom déduit)

Changement d'état de l'enclos ouvert.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hqi` | énuméré hqi | état (énuméré hqi) |

- **Fonctions du client** : `eqc.baxm (0x185ae10)`, `eqc.fdj (0x1862e50)`, `eqc.hat (0x1864510)`
- **Écran** : `cel` → Breeding.PaddockUi.OnPaddockStateUpdate

### `hua` — PaddockInformationUpdateEvent (S→C, nom déduit)

Mise à jour du contenu de l'enclos (jauges, montures) ; rafraîchit aussi la fenêtre de remplissage des jauges.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hta` | hta { 1: liste<htz>, 2: liste<hqf>, 3: dict<string, hqu> } | contenu (hta : jauges htz, jauges actives, montures) |
| 2 | `long` |  | entier long (date, supposé) |

- **Fonctions du client** : `eqc.baxr (0x185be20)`, `eqc.flp (0x1862ef0)`, `eqc.got (0x1863d30)`
- **Écran** : `cek` → Breeding.PaddockGaugeFillUi.OnPaddockInfoUpdate ; `cek` → Breeding.PaddockUi.OnPaddockInfoUpdateEvent
- **Note** : Candidat possible pour RideRefreshEvent (attesté, non placé).

### `hun` — ActivatePaddockGaugeRequest (C→S, nom déduit)

Clic sur une jauge pas encore active : l'activer (PaddockUi.OnGaugeClicked, branche « absente de la liste active », lu par REA).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hqf` | énuméré hqf | jauge (énuméré hqf) |

- **Fonctions du client** : `eqa.baww (0x1854c00)`, `eqa.lxp (0x1857250)`, `eqa.lxs (0x1857370)`
- **Écran** : Breeding.PaddockUi.OnGaugeClicked → `dgj`

### `htr` — ActivatePaddockGaugeResponse (S→C, nom attesté)

Réponse : jauge activée.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | entier |
| 2 | `htp (oneof)` | htp { 1: liste<hqf> } | jauges actives (htp) [oneof] |
| 3 | `htn (oneof)` | énuméré htn | code d'erreur [oneof] |
| 4 | `hto` | hto { 1: long, 2: liste<bool>, 3: long, 4: bool, 5: string, 6: bool, 7: liste<long> } | informations (hto) |

- **Fonctions du client** : `eqc.baxq (0x185bab0)`
- **Écran** : `cem` → Breeding.PaddockUi.OnEnabledGauge

### `hqw` — DeactivatePaddockGaugeRequest (C→S, nom déduit)

Clic sur une jauge active : la désactiver (branche « déjà dans la liste active »).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hqf` | énuméré hqf | jauge (énuméré hqf) |

- **Fonctions du client** : `eqa.bawv (0x1854ae0)`, `eqa.ekj (0x1855f60)`, `eqa.hhz (0x1856270)`
- **Écran** : Breeding.PaddockUi.OnGaugeClicked → `dgk`

### `hsh` — DeactivatePaddockGaugeResponse (S→C, nom attesté)

Réponse : jauge désactivée.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hsf` | énuméré hsf | résultat (hsf) |

- **Fonctions du client** : `eqc.baxp (0x185b9a0)`, `eqc.brw (0x185eeb0)`, `eqc.dpx (0x1860350)`
- **Écran** : `cen` → Breeding.PaddockUi.OnDisabledGauge

### `htl` — SimulatePaddockGaugeBoostRequest (C→S, nom attesté)

Fenêtre de remplissage : simule l'effet des objets posés sur les jauges.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<int, int>` |  | uid d'objet → quantité |
| 2 | `htj` | énuméré htj | repère (htj) |

- **Fonctions du client** : `eqa.bawo (0x1853f20)`
- **Écran** : Breeding.PaddockGaugeFillUi.OnPaddockInfoUpdate → `dfx` ; Breeding.PaddockGaugeFillUi.SendSimulationRequest → `dfx`

### `hum` — SimulatePaddockGaugeBoostResponse (S→C, nom attesté)

Réponse : valeurs simulées des jauges.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `huj (oneof)` | énuméré huj | code d'erreur [oneof] |
| 2 | `bool` |  | booléen |
| 3 | `huk (oneof)` | huk { 1: dict<int, int>, 2: liste<htz> } | valeurs simulées (huk : jauge → valeur, jauges) [oneof] |

- **Fonctions du client** : `eqc.baxe (0x1858150)`, `eqc.bcx (0x185e470)`, `eqc.mn (0x1869c20)`
- **Écran** : `cej` → Breeding.PaddockGaugeFillUi.OnPaddockGaugesSimulationValues
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 2: bool, 1: huj, 3: bool

### `hub` — ApplyPaddockGaugeBoostRequest (C→S, nom déduit)

Applique des objets d'élevage aux jauges (bouton « Appliquer », double clic ou glisser d'un objet).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<int, int>` |  | uid d'objet → quantité |

- **Fonctions du client** : `eqa.bawp (0x18541b0)`, `eqa.lou (0x1856d80)`
- **Écran** : Breeding.PaddockGaugeFillUi.OnApply → `dfw` ; Breeding.PaddockUi.<>c__DisplayClass34_0.<DragAndDropReceived>b__0 → `dfw` ; Breeding.PaddockUi.DragAndDropReceived → `dfw` ; Inventory.Behaviours.BreedingBehavior.<>c__DisplayClass14_0.<DoubleClickGridItem>b__0 → `dfw` ; Inventory.Behaviours.BreedingBehavior.DoubleClickGridItem → `dfw`

### `htf` — ApplyPaddockGaugeBoostResponse (S→C, nom probable)

Nouvelles valeurs des jauges de l'enclos (après application).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `htc (oneof)` | énuméré htc | code d'erreur [oneof] |
| 2 | `htd (oneof)` | htd { 1: liste<htz>, 2: dict<int, int> } | valeurs (htd : jauges, jauge → valeur) [oneof] |

- **Fonctions du client** : `eqc.baxf (0x1858450)`, `eqc.jxk (0x18676a0)`
- **Écran** : `cei` → Breeding.PaddockGaugeFillUi.OnPaddockGaugesValuesUpdate ; `cei` → Breeding.PaddockUi.OnPaddockGaugesValuesUpdate
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 1: htc, 2: bool

### `hse` — AddRidesFromItemRequest (C→S, nom attesté)

Met en étable/enclos des montures depuis l'inventaire (certificats).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<int>` |  | uid des objets |
| 2 | `hsc` | hsc vide | repère vide (hsc) |
| 3 | `hqh` | énuméré hqh | destination (énuméré hqh : étable, enclos…) |

- **Fonctions du client** : `eqa.baxb (0x18551d0)`, `eqa.kma (0x1856930)`, `eqa.lwa (0x1856fd0)`
- **Écran** : Inventory.Behaviours.BreedingBehavior.DoubleClickGridItem → `dfz` ; Inventory.Uis.BreedingStorageUi.<>c__DisplayClass3_0.<FillContextMenu>b__0 → `dfz` ; Inventory.Uis.BreedingStorageUi.<>c__DisplayClass3_0.<FillContextMenu>b__1 → `dfz` ; Inventory.Uis.BreedingStorageUi.<>c__DisplayClass3_1.<FillContextMenu>b__3 → `dfz` ; Inventory.Uis.BreedingStorageUi.<>c__DisplayClass3_1.<FillContextMenu>b__4 → `dfz` ; Inventory.Uis.BreedingStorageUi.<>c__DisplayClass3_1.<FillContextMenu>b__5 → `dfz`

### `hty` — AddRidesFromItemResponse (S→C, nom attesté)

Réponse : montures ajoutées.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<int, htw>` | htw { 1: hqu, 2: string } | uid d'objet → (Ride + id texte) |
| 2 | `dict<int, htv>` | énuméré htv | uid d'objet → erreur |

- **Fonctions du client** : `eqc.baxw (0x185d9d0)`, `eqc.bgt (0x185e770)`, `eqc.ipr (0x1865d40)`
- **Écran** : `ced` → Breeding.BreedingUi.OnRidesAddedWrapper

### `hsn` — GetRidesAsItemRequest (C→S, nom déduit)

Renvoie des montures dans l'inventaire (en certificats).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hqh` | énuméré hqh | origine (énuméré hqh) |
| 2 | `liste<string>` |  | id des montures |

- **Fonctions du client** : `eqa.baxa (0x1854ed0)`, `eqa.hpp (0x1856390)`
- **Écran** : Breeding.BreedingUi.<>c__DisplayClass152_0.<InitContextMenuStable>b__1 → `dge` ; Breeding.BreedingUi.<>c__DisplayClass152_0.<InitContextMenuStable>b__3 → `dge` ; Breeding.BreedingUi.<>c__DisplayClass152_0.<InitContextMenuStable>b__5 → `dge` ; Breeding.PaddockUi.<>c__DisplayClass44_0.<InitContextMenuPaddock>b__1 → `dge` ; Breeding.PaddockUi.<>c__DisplayClass44_0.<InitContextMenuPaddock>b__3 → `dge` ; Breeding.PaddockUi.<>c__DisplayClass44_0.<InitContextMenuPaddock>b__5 → `dge`

### `hti` — GetRidesAsItemResponse (S→C, nom attesté)

Réponse : montures retirées (passées en objets).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<string, htg>` | énuméré htg | id de monture → résultat |

- **Fonctions du client** : `eqc.baxu (0x185c890)`, `eqc.evv (0x18613a0)`, `eqc.fcs (0x1862600)`
- **Écran** : `cee` → Breeding.BreedingUi.OnRideRemoved

### `huh` — MoveRidesRequest (C→S, nom attesté)

Déplace des montures entre étable, enclos et monture portée (glisser, double clic, menus).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<string>` |  | id des montures |
| 2 | `hqh` | énuméré hqh | origine (hqh) |
| 3 | `huf` | énuméré huf | destination (huf) |
| 4 | `string` |  | texte |

- **Fonctions du client** : `eqa.baxc (0x1855450)`
- **Écran** : Breeding.BreedingUi.<>c__DisplayClass152_0.<InitContextMenuStable>b__0 → `dga` ; Breeding.BreedingUi.<>c__DisplayClass152_0.<InitContextMenuStable>b__2 → `dga` ; Breeding.BreedingUi.<>c__DisplayClass152_0.<InitContextMenuStable>b__4 → `dga` ; Breeding.PaddockUi.<>c__DisplayClass44_0.<InitContextMenuPaddock>b__0 → `dga` ; Breeding.PaddockUi.<>c__DisplayClass44_0.<InitContextMenuPaddock>b__2 → `dga` ; Breeding.PaddockUi.<>c__DisplayClass44_0.<InitContextMenuPaddock>b__4 → `dga`

### `hur` — MoveRidesResponse (S→C, nom attesté)

Réponse : montures déplacées (ajout/retrait dans les listes).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hup` | hup { 1: bool, 2: bool, 3: liste<int>, 4: long, 5: long } | résumé (hup : 2 booléens, liste d'entiers, 2 longs) |
| 2 | `dict<string, huo>` | énuméré huo | id de monture → résultat |

- **Fonctions du client** : `eqc.baxv (0x185d0e0)`, `eqc.dnn (0x185fa60)`, `eqc.ktv (0x1868210)`
- **Écran** : `cec` → Breeding.BreedingUi.OnRideAdded ; `cee` → Breeding.BreedingUi.OnRideRemoved

### `hut` — RideRenameRequest (C→S, nom déduit)

Renomme une monture.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `string` |  | id de la monture |
| 2 | `hqh` | énuméré hqh | emplacement (hqh) |
| 3 | `string` |  | nouveau nom |

- **Fonctions du client** : `eqa.bawr (0x18545d0)`
- **Écran** : Breeding.RideRenameUi.Validate → `dfy`

### `hqp` — RideRenameResponse (S→C, nom attesté)

Réponse au renommage.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hqn` | énuméré hqn | résultat (hqn) |

- **Fonctions du client** : `eqc.baxh (0x1858cb0)`
- **Écran** : `ceo` → Breeding.BreedingUi.OnRideRenamed ; `ceo` → Breeding.RideRenameUi.OnRideRenamed ; `ceo` → Components.Tooltips.Builder.RideTooltipBuilder.OnMountRenamed

### `hqv` — CloneRidesRequest (C→S, nom déduit)

Clonage : deux montures choisies dans la fenêtre de clonage.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `string` |  | id de la 1re monture |
| 2 | `string` |  | id de la 2e monture |

- **Fonctions du client** : `eqa.baws (0x1854790)`, `eqa.blo (0x1855800)`, `eqa.dpc (0x1855db0)`
- **Écran** : Breeding.CloningUi.OnValidate → `dgb`

### `hsm` — CloneRidesResponse (S→C, nom attesté)

Résultat du clonage (nouvelle monture).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hsk (oneof)` | hsk { 1: hqu, 2: string } | nouvelle monture (hsk : Ride + id) [oneof] |
| 2 | `hsj` | énuméré hsj | résultat |
| 3 | `hsj (oneof)` | énuméré hsj | code d'erreur [oneof] |

- **Fonctions du client** : `eqc.baxi (0x1858f80)`, `eqc.kcc (0x1867b60)`, `eqc.mfw (0x1868df0)`
- **Écran** : `cea` → Breeding.BreedingUi.OnCloningRideResult ; `cea` → Breeding.CloningUi.OnCloningRideResult ; `cea` → Breeding.CloningUi.UpdateResultData

### `hsv` — ExtractRidesRequest (C→S, nom déduit)

Extraction (bouton « tout extraire ») des montures choisies.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<string>` |  | id des montures |

- **Fonctions du client** : `eqa.bawq (0x1854400)`, `eqa.bno (0x18559b0)`, `eqa.lff (0x1856bb0)`
- **Écran** : Breeding.ExtractionUi.OnExtractAll → `dgh`

### `hrh` — ExtractRidesResponse (S→C, nom attesté)

Résultat de l'extraction.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hrf (oneof)` | hrf { 1: dict<int, int>, 2: liste<string> } | objets obtenus (hrf : objet → quantité, id traités) [oneof] |
| 2 | `hre (oneof)` | énuméré hre | code d'erreur [oneof] |

- **Fonctions du client** : `eqc.baxg (0x18588a0)`, `eqc.clu (0x185f2b0)`, `eqc.ehn (0x1860c60)`
- **Écran** : `ceq` → Breeding.BreedingUi.OnExtractedRideResult ; `ceq` → Breeding.ExtractionUi.OnExtractedRideResult

### `htu` — BreedRideRequest (C→S, nom attesté)

Accouplement validé (fenêtre d'accouplement).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `string` |  | id de la 1re monture |
| 2 | `int` |  | entier |
| 3 | `string` |  | id de la 2e monture |
| 4 | `hts` | énuméré hts | option (hts) |
| 5 | `string` |  | texte |

- **Fonctions du client** : `eqa.bawt (0x1854940)`, `eqa.cqz (0x1855ce0)`, `eqa.ewz (0x1856080)`
- **Écran** : Breeding.MatingUi.ValidateBreeding → `dgd`
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 1: string, 2: int, 3: bool, 4: string, 5: hts

### `hsu` — BreedRideResponse (S→C, nom attesté)

Résultat de l'accouplement (petits, parents).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hsp (oneof)` | énuméré hsp | code d'erreur [oneof] |
| 2 | `hss (oneof)` | hss { 1: int, 2: dict<string, hqu>, 3: long, 4: bool, 5: dict<string, hqu>, 6: hsq } | résultat (hss) [oneof] |
| 3 | `hss` | hss { 1: int, 2: dict<string, hqu>, 3: long, 4: bool, 5: dict<string, hqu>, 6: hsq } | résultat (hss : nombre, petits, longs, parents) |

- **Fonctions du client** : `eqc.baxj (0x1859630)`, `eqc.faq (0x1861bf0)`, `eqc.gmp (0x1863270)`
- **Écran** : `cdz` → Breeding.BreedingUi.OnBreedRideResult ; `cdz` → Breeding.MatingUi.AnimateOpening ; `cdz` → Breeding.MatingUi.OnBreedRideResult ; `cdz` → Breeding.MatingUi.UpdateResultData
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 3: hss, 1: hsp, 2: bool

### `hsa` — BreedRideSimulationRequest (C→S, nom déduit)

Accouplement en préparation : demande les probabilités.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `string` |  | id de la 1re monture |
| 2 | `string` |  | id de la 2e monture |
| 3 | `int` |  | entier |
| 4 | `string` |  | texte |

- **Fonctions du client** : `eqa.bawu (0x1854a10)`, `eqa.htj (0x1856690)`
- **Écran** : Breeding.MatingUi.UpdateMatingState → `dgc`
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 1: string, 2: string, 3: int, 4: bool

### `hrz` — BreedRideSimulationResponse (S→C, nom attesté)

Probabilités de l'accouplement (aperçu, potions de capacité).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `hrq (oneof)` | hrq { 1: hrx, 2: liste<hrt>, 3: liste<hrt>, 4: int, 5: liste<hru>, 6: hro, 7: bool, 8: int } | aperçu (hrq) [oneof] |
| 2 | `hrn` | énuméré hrn | énuméré |
| 3 | `hrn (oneof)` | énuméré hrn | code d'erreur [oneof] |

- **Fonctions du client** : `eqc.baxk (0x1859ff0)`, `eqc.ov (0x186bac0)`
- **Écran** : `cdy` → Breeding.MatingUi.OnBreedRideProbability ; `cdy` → Breeding.MatingUi.UpdateAbilityPotionPreviewData ; `cdy` → Breeding.MatingUi.UpdateBasePreviewData ; `cdy` → Breeding.MatingUi.UpdatePreviewData

### `hsb` — (non nommé) (S→C, nom déduit)

Deux entiers gardés par le service des montures, sans fenêtre au bout (sens non lu).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | entier |
| 2 | `int` |  | entier |

- **Fonctions du client** : `eqc.baxy (0x185e3c0)`, `eqc.bpr (0x185ee00)`, `eqc.goa (0x1863c80)`

### `hqu` — Ride (donnée, nom attesté)

Une monture (lue par mk.md, REA).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | entier gardé en entier long (niveau ou n°, supposé) |
| 2 | `liste<lng>` | lng { 1: string (oneof), 2: lmv (oneof), 3: long (oneof), 4: int (oneof), 5: lmw (oneof), 6: lmx (oneof), 7: lnb (oneof), 8: lne (oneof), 9: int (oneof), 10: lmy (oneof), 11: int } | effets (lng) |
| 3 | `int` |  | entier |
| 4 | `bool` |  | booléen, inversé en énuméré par le client (sexe, supposé) |
| 5 | `string` |  | nom |
| 6 | `liste<hqr>` | hqr { 1: int, 2: liste<int>, 3: hqg } | jauges : liste de (valeur, liste d'entiers, type de jauge hqg) |
| 7 | `bool` |  | booléen |
| 8 | `liste<hqe>` | énuméré hqe | capacités (énuméré hqe) |
| 9 | `hqs` | hqs { 1: int, 2: int } | deux entiers (hqs) |
| 10 | `bool` |  | booléen (inversé par le client) |
| 11 | `int` |  | entier |
| 12 | `int` |  | id du modèle de monture (table rides du client : nom affiché) |

- **Fonctions du client** : `mk.md (0x294d2d0)`, `mk.ojy (0x2950170)`, `mk.osn (0x2951080)`, `hsm.hsl.hsk.bsax (0xcc40e0)`, `hsu.hst.hss..cctor (0xcc6140)`, `hty.htx.htw.bskd (0xcd3140)`
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 1: int, 2: repeated<lng>, 3: int, 4: bool, 5: string, 6: bool, 7: repeated<hqr>, 8: bool, 9: repeated<hqe>, 10: hqs, 11: bool, 12: int

### `hta` — (contenu d'un enclos) (donnée, nom déduit)

Jauges, jauges actives et montures d'un enclos.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<htz>` | htz { 1: hqf, 2: int } | jauges (htz : jauge, valeur) |
| 2 | `liste<hqf>` | énuméré hqf | jauges actives |
| 3 | `dict<string, hqu>` | hqu { 1: int, 2: liste<lng>, 3: int, 4: bool, 5: string, 6: liste<hqr>, 7: bool, 8: liste<hqe>, 9: hqs, 10: bool, 11: int, 12: int } | montures (id texte → Ride) |

- **Fonctions du client** : `hrc.hrb.hra.brsg (0xbf8e10)`

## Changement de classe et relooking (effets 850-852, 854)

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `kkz` | S→C | ClientUIOpenedEvent *(probable)* | Ouvre une fenêtre du client selon un type. Type 4 : changement de classe (fenêtre de création en mode modification, champ obligatoire 1, facultatif 6) ; type 3 : relooking (obligatoire 2, facultatifs 4, 5, 3) ; 0 à 2 et 5 : autres fenêtres (lu par REA : eqq.bbez puis fqb.bhsc). |
| `lwe` | C→S | CharacterRequestChangeBreed (CharacterBreedChangeRequest) *(déduit)* | Validation de la fenêtre de changement de classe (liste des champs à changer contenant 1). Lu par REA : fqb.bhqx. |
| `lvq` | C→S | CharacterRemodelingRequest *(déduit)* | Validation du relooking (liste contenant 2, sans 1) : apparence sans changer de classe. |
| `lwd` | S→C | CharacterRemodelingResultEvent *(déduit)* | Résultat de la modification (même écran que la création : CharacterCreation.OnCharacterCreationResult). |
| `lvv` | S→C | (personnage modifié) *(déduit)* | Mise à jour du personnage après modification (sexe, apparence…) ; met à jour la fiche des membres de groupe. |
| `lwb` | S→C | (personnage modifié, apparence) *(déduit)* | Mise à jour du nom, sexe, classe et apparence (rafraîchit l'apparence et la fiche). |

### `kkz` — ClientUIOpenedEvent (S→C, nom probable)

Ouvre une fenêtre du client selon un type. Type 4 : changement de classe (fenêtre de création en mode modification, champ obligatoire 1, facultatif 6) ; type 3 : relooking (obligatoire 2, facultatifs 4, 5, 3) ; 0 à 2 et 5 : autres fenêtres (lu par REA : eqq.bbez puis fqb.bhsc).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `kkx` | énuméré kkx | type de fenêtre (énuméré kkx : 0-5) |

- **Fonctions du client** : `eqq.bbez (0x186f500)`
- **Écran** : `bzb` → Inventory.Uis.ItemListUi.OnClosePlayerInventory ; `bzb` → Inventory.Uis.PlayerInventory.AppearanceUI.OnClosePlayerInventory ; `bzb` → Inventory.Uis.StorableItemGrid.OnClosePlayerInventory ; `bzb` → Inventory.Uis.StorableItemList.OnClosePlayerInventory

### `lwe` — CharacterRequestChangeBreed (CharacterBreedChangeRequest) (C→S, nom déduit)

Validation de la fenêtre de changement de classe (liste des champs à changer contenant 1). Lu par REA : fqb.bhqx.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | nouvelle classe |
| 2 | `int` |  | tête calculée par le client pour (classe, sexe) (ejt.ytm) |
| 3 | `lba` | énuméré lba | sexe (lba) |
| 4 | `int` |  | id de tête/cosmétique choisi |
| 5 | `string` |  | nom |
| 6 | `liste<int>` |  | couleurs |

- **Fonctions du client** : `fqb.bhqx (0x1c8aa80)`, `fqb.juv (0x1c922e0)`
- **Écran** : Auth.CharacterCreation.CreateCharacter → `des`

### `lvq` — CharacterRemodelingRequest (C→S, nom déduit)

Validation du relooking (liste contenant 2, sans 1) : apparence sans changer de classe.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | id de tête/cosmétique choisi |
| 2 | `liste<int>` |  | couleurs |
| 3 | `string` |  | nom |
| 4 | `lba` | énuméré lba | sexe (lba) |
| 5 | `int` |  | tête calculée pour (classe, sexe) |

- **Fonctions du client** : `fqb.bhqx (0x1c8aa80)`, `fqb.juv (0x1c922e0)`
- **Écran** : Auth.CharacterCreation.CreateCharacter → `des`

### `lwd` — CharacterRemodelingResultEvent (S→C, nom déduit)

Résultat de la modification (même écran que la création : CharacterCreation.OnCharacterCreationResult).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `kuu` | énuméré kuu | résultat (énuméré kuu, 0 = réussi supposé) |
| 2 | `string` |  | texte |

- **Fonctions du client** : `fqb.bhqu (0x1c8a2a0)`, `fqb.bhsi (0x1c8da00)`, `fqb.ccz (0x1c8f490)`
- **Écran** : `bb` → GroupSearch.Lobbies.LobbyPlayerInfo..ctor ; `bb` → GroupSearch.Lobbies.LobbyWrapper..ctor ; `bir` → CharacterSheet.UICharacterSheet.OnAppearanceUpdated ; `bir` → Spell.SpellBaseUi.RefreshTabName ; `cgo` → Auth.CharacterCreation.OnCharacterCreationResult ; `cuf` → Party.PartyMemberHookHandler.OnEntityInfoModified

### `lvv` — (personnage modifié) (S→C, nom déduit)

Mise à jour du personnage après modification (sexe, apparence…) ; met à jour la fiche des membres de groupe.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `lba` | énuméré lba |  |
| 2 | `lhg` | lhg { 1: liste<int>, 2: int, 3: int, 4: lhe, 5: liste<int>, 6: liste<int>, 7: liste<lcm> } |  |
| 3 | `lvt` | lvt { 1: bool, 2: dict<int, string> } |  |
| 4 | `bool` |  |  |
| 5 | `lba` | énuméré lba |  |
| 6 | `string` |  |  |

- **Fonctions du client** : `fqb.bhqw (0x1c8a8b0)`
- **Écran** : `bb` → GroupSearch.Lobbies.LobbyPlayerInfo..ctor ; `bb` → GroupSearch.Lobbies.LobbyWrapper..ctor ; `cuf` → Party.PartyMemberHookHandler.OnEntityInfoModified

### `lwb` — (personnage modifié, apparence) (S→C, nom déduit)

Mise à jour du nom, sexe, classe et apparence (rafraîchit l'apparence et la fiche).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `string` |  |  |
| 2 | `lba` | énuméré lba |  |
| 3 | `int` |  |  |
| 4 | `int` |  |  |
| 5 | `lhg` | lhg { 1: liste<int>, 2: int, 3: int, 4: lhe, 5: liste<int>, 6: liste<int>, 7: liste<lcm> } |  |

- **Fonctions du client** : `fqb.bhqv (0x1c8a640)`
- **Écran** : `bb` → GroupSearch.Lobbies.LobbyPlayerInfo..ctor ; `bb` → GroupSearch.Lobbies.LobbyWrapper..ctor ; `bzq` → Inventory.Uis.PlayerInventory.AppearanceUI.RefreshTabs ; `bzq` → Inventory.Uis.PlayerInventory.EquipmentUi.OnCosmeticAdded ; `cuf` → Party.PartyMemberHookHandler.OnEntityInfoModified

## Altérations (lzn, lzq et voisins)

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `lzn` | S→C | (liste complète des altérations) *(déduit)* | Remplace la liste des altérations du personnage (eex.egj, REA) : chaque altération est rangée par id, marquée « vue » si son id est dans les options du joueur, puis la fenêtre est prévenue. |
| `lzs` | S→C | AlterationAddedEvent *(attesté)* | Une altération ajoutée (eex.cuh, REA : seul le champ 1 est lu). |
| `lzq` | donnée | (complément d'ajout, sous-message de lzs) *(déduit)* | Sous-message de lzs (lzs.f2), pas un message à part. Aucune fonction du client ne le lit (seul son code protobuf le touche) : le serveur peut le laisser vide. |
| `lzo` | S→C | (altération retirée) *(déduit)* | Retrait d'une altération (déjà employé par le serveur : IconeMalus). |
| `lzp` | S→C | (liste des altérations) *(déduit)* | Liste des altérations (déjà employé par le serveur). |
| `lzv` | donnée | Alteration *(attesté)* | Une altération. |

### `lzn` — (liste complète des altérations) (S→C, nom déduit)

Remplace la liste des altérations du personnage (eex.egj, REA) : chaque altération est rangée par id, marquée « vue » si son id est dans les options du joueur, puis la fenêtre est prévenue.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<string, long>` |  | dictionnaire texte → entier long : JAMAIS lu par le client 3.6.10.11 |
| 2 | `liste<lzv>` | lzv { 1: long, 2: long, 3: liste<lng>, 4: lzt, 5: long } | les altérations (Alteration) |

- **Fonctions du client** : `eex.egj (0x164ace0)`, `eex.mkd (0x164d120)`, `eex.mur (0x164d590)`

### `lzs` — AlterationAddedEvent (S→C, nom attesté)

Une altération ajoutée (eex.cuh, REA : seul le champ 1 est lu).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `lzv` | lzv { 1: long, 2: long, 3: liste<lng>, 4: lzt, 5: long } | l'altération (Alteration) |
| 2 | `lzq` | lzq { 1: int, 2: liste<long> } | lzq : jamais lu par le client |
| 3 | `dict<bool, int>` |  | dictionnaire booléen → entier : jamais lu |

- **Fonctions du client** : `eex.cuh (0x164ab20)`, `eex.hvq (0x164c040)`, `eex.ma (0x164cf60)`

### `lzq` — (complément d'ajout, sous-message de lzs) (donnée, nom déduit)

Sous-message de lzs (lzs.f2), pas un message à part. Aucune fonction du client ne le lit (seul son code protobuf le touche) : le serveur peut le laisser vide.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | entier |
| 2 | `liste<long>` |  | liste d'entiers longs |

### `lzo` — (altération retirée) (S→C, nom déduit)

Retrait d'une altération (déjà employé par le serveur : IconeMalus).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `lzv` | lzv { 1: long, 2: long, 3: liste<lng>, 4: lzt, 5: long } | l'altération |

- **Fonctions du client** : `eex.xcy (0x164edf0)`
- **Écran** : `bce` → Components.Tooltips.Builder.AlterationTooltipBuilder.OnAlterationRemoved ; `bce` → Social.Guild.GuildShopUi.OnAlterationRemoved

### `lzp` — (liste des altérations) (S→C, nom déduit)

Liste des altérations (déjà employé par le serveur).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<lzv>` | lzv { 1: long, 2: long, 3: liste<lng>, 4: lzt, 5: long } | les altérations |

- **Fonctions du client** : `eex.jua (0x164c760)`, `eex.luv (0x164cb20)`, `eex.xda (0x164f2c0)`

### `lzv` — Alteration (donnée, nom attesté)

Une altération.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `long` |  | entier long (id, supposé) |
| 2 | `long` |  | entier long |
| 3 | `liste<lng>` | lng { 1: string (oneof), 2: lmv (oneof), 3: long (oneof), 4: int (oneof), 5: lmw (oneof), 6: lmx (oneof), 7: lnb (oneof), 8: lne (oneof), 9: int (oneof), 10: lmy (oneof), 11: int } | effets (lng) |
| 4 | `lzt` | énuméré lzt | type de durée (énuméré lzt, 6 valeurs) |
| 5 | `long` |  | entier long (échéance, supposé) |

## Anomalies temporelles

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `lzi` | S→C | AnomalySubareaInformationEvent *(attesté)* | État d'une anomalie dans une sous-zone : le client crée l'événement cmm et MapInfoUI.OnAnomalyState l'affiche (ehl.xww, REA). |

### `lzi` — AnomalySubareaInformationEvent (S→C, nom attesté)

État d'une anomalie dans une sous-zone : le client crée l'événement cmm et MapInfoUI.OnAnomalyState l'affiche (ehl.xww, REA).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | sous-zone (tronquée en 16 bits) |
| 2 | `bool` |  | anomalie ouverte oui/non |
| 3 | `long` |  | entier long (date, supposée : fin ou ouverture) |

- **Fonctions du client** : `ehl.xww (0x16caad0)`, `fka.bfxr (0x1b8d700)`
- **Écran** : `cmm` → GameUICore.MapInfoUI.OnAnomalyState

## Agression JcJ d'alignement

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `hph` | C→S | PlayerFightRequest *(déduit)* | Attaquer un joueur ou le défier (menu du joueur : OnAttack et OnFightChallenge). Pour une agression, le client vérifie d'abord la cible (clé d'entité 0x42) et peut demander une confirmation (eoy.bang, REA). |

### `hph` — PlayerFightRequest (C→S, nom déduit)

Attaquer un joueur ou le défier (menu du joueur : OnAttack et OnFightChallenge). Pour une agression, le client vérifie d'abord la cible (clé d'entité 0x42) et peut demander une confirmation (eoy.bang, REA).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `long` |  | id du joueur visé |
| 2 | `bool` |  | vrai = défi amical, faux = agression |
| 3 | `int` |  | entier de l'action : 146 et 106 dans deux captures pour le même couple (ChallengeDuelHandler) ; case de la cible, supposé |

- **Fonctions du client** : `eoy.bang (0x1818eb0)`
- **Écran** : Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker.OnAttack → `dkp` ; Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker.OnFightChallenge → `dkp`
- **Note** : Le serveur gère déjà hph comme un défi (ChallengeDuelHandler, f2=1 dans les captures) et ignore f2 : une agression (f2=0) deviendrait aujourd'hui une proposition de duel. À traiter par le lot AL1.

## Arène (Kolizéum), ligues, classements, abandon

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `lux` | C→S | ArenaStateRequest *(déduit)* | Ouverture des onglets Kolizéum, classement ou spectateur (vide). |
| `ltd` | S→C | ArenaStateResponse *(attesté)* | Modes d'arène et leur état (OnArenaStateModeUpdate). |
| `lsm` | C→S | (inscription en arène) *(déduit)* | Bouton « Chercher un combat » : inscription au mode choisi. |
| `lsi` | C→S | (réponse à une proposition) *(déduit)* | Autre envoi de PvpArenaFightsUi.OnSearchFight (un entier long) ; le serveur ne le gère pas (sens à départager : désinscription ou recherche ciblée). |
| `lsx` | S→C | ArenaRegistrationStatusEvent *(attesté)* | État d'inscription (fenêtre d'arène, groupe, recherche de donjon). |
| `lsh` | S→C | (proposition de combat) *(déduit)* | Un combat est trouvé : proposition à accepter (OnArenaFightProposition). |
| `luy` | C→S | (réponse à un combat trouvé) *(déduit)* | Réponse du joueur à la proposition de combat (déjà gérée par le serveur : « répondre à un combat trouvé »). |
| `ltk` | S→C | ArenaFighterStatusEvent *(attesté)* | État d'un combattant inscrit (accepté, refusé…). |
| `lty` | S→C | ArenaUpdatePlayerInformationEvent *(attesté)* | Classement, ligue et victoires du joueur (OnArenaUpdateRank, UpdateUILeague, UpdateUIVictories). Déjà repéré par l'essai REA du 25/10. |
| `luw` | S→C | SurrenderInfoResponse *(attesté)* | Informations de la fenêtre d'abandon (vote refusé, abandon refusé). |
| `lsp` | C→S | SurrenderVoteCastRequest *(probable)* | Vote d'abandon (service du combat d'arène, booléen du vote). |
| `ltf` | C→S | (demande d'abandon) *(déduit)* | Bouton « quitter » du combat (EndTurnWidgetUI.OnLeaveClicked). |
| `ltm` | S→C | (abandon possible) *(déduit)* | Débloque le bouton d'abandon (OnUnlockSurrender). |
| `iqu` | C→S | (demande de classement Kolizéum) *(déduit)* | Recherche dans le classement Kolizéum (KoliLadderTabUI.SendAskLadderSearch). |
| `iqt` | S→C | (lignes de classement) *(déduit)* | Lignes de classement (iqx : id, rang, …) pour les onglets de classement, dont le Kolizéum. |
| `irc` | S→C | (lignes de classement, deux listes) *(déduit)* | Deux listes de lignes ird (deux ids longs + ipx) pour les onglets de classement ; pas propre au Kolizéum (à confirmer). |

### `lux` — ArenaStateRequest (C→S, nom déduit)

Ouverture des onglets Kolizéum, classement ou spectateur (vide).

Aucun champ.

- **Fonctions du client** : `fff.bdyw (0x1a202d0)`, `fff.ccu (0x1a22700)`, `fff.csk (0x1a23160)`
- **Écran** : Ladder.KoliLadderTabUI.OnEnable → `ddn` ; Party.PvpArenaFightsUi.OnEnable → `ddn` ; Roleplay.SpectatorUi.OnEnable → `ddn`

### `ltd` — ArenaStateResponse (S→C, nom attesté)

Modes d'arène et leur état (OnArenaStateModeUpdate).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<ltb>` | ltb { 1: lsg, 2: lsz, 3: bool } | liste (ltb) |

- **Fonctions du client** : `fff.bdzb (0x1a21170)`, `fff.clk (0x1a227c0)`, `fff.hja (0x1a250d0)`
- **Écran** : `ciz` → Ladder.KoliLadderTabUI.OnArenaStateModeUpdate ; `ciz` → Party.PvpArenaWindowHookHandler.OnArenaStateModeUpdated ; `ciz` → Roleplay.SpectatorUi.OnArenaStateModeUpdate
- **Note** : Déjà envoyé par le serveur en réponse à lux (KoliseoHandler.SendModesAsync, Answer = racine 3) : confirme ArenaStateRequest → ArenaStateResponse.

### `lsm` — (inscription en arène) (C→S, nom déduit)

Bouton « Chercher un combat » : inscription au mode choisi.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `lsg` | énuméré lsg | mode d'arène (énuméré lsg : 1c1, 2c2, 3c3 supposé) |

- **Fonctions du client** : `fff.bdyt (0x1a20010)`, `fff.dvs (0x1a23220)`, `fff.gzq (0x1a24ea0)`
- **Écran** : Party.PvpArenaFightsUi.OnSearchFight → `ddl`
- **Note** : Déjà géré par le serveur (KoliseoHandler, « s'inscrire en groupe »).

### `lsi` — (réponse à une proposition) (C→S, nom déduit)

Autre envoi de PvpArenaFightsUi.OnSearchFight (un entier long) ; le serveur ne le gère pas (sens à départager : désinscription ou recherche ciblée).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `long` |  | entier long |

- **Fonctions du client** : `fff.bdyu (0x1a20110)`, `fff.bqq (0x1a22450)`, `gie.bkii (0x1dfe2a0)`
- **Écran** : Party.PvpArenaFightsUi.OnSearchFight → `ddm`

### `lsx` — ArenaRegistrationStatusEvent (S→C, nom attesté)

État d'inscription (fenêtre d'arène, groupe, recherche de donjon).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `bool` |  |  |
| 2 | `lsv` | énuméré lsv |  |
| 3 | `lsu` | énuméré lsu |  |
| 4 | `lsg` | énuméré lsg |  |

- **Fonctions du client** : `fff.bdyy (0x1a209b0)`
- **Écran** : `ciw` → Core.Services.UI.MainMenu.BannerMenu.bguj ; `ciw` → GroupSearch.DungeonMatchmaking.DungeonMatchmaking.OnDungeonMatchmakingBannedUpdate ; `ciw` → Party.PartyMemberHookHandler.OnArenaRegistrationStatusUpdate ; `ciw` → Party.PvpArenaWindowHookHandler.OnArenaRegistrationStatusUpdate

### `lsh` — (proposition de combat) (S→C, nom déduit)

Un combat est trouvé : proposition à accepter (OnArenaFightProposition).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | entier |
| 2 | `int` |  | entier (délai, supposé) |
| 3 | `liste<long>` |  | id des combattants |

- **Fonctions du client** : `fff.bdyz (0x1a20b10)`, `fff.crt (0x1a22c30)`, `fff.fbb (0x1a23ac0)`
- **Écran** : `ciy` → Party.PvpArenaWindowHookHandler.OnArenaFightProposition

### `luy` — (réponse à un combat trouvé) (C→S, nom déduit)

Réponse du joueur à la proposition de combat (déjà gérée par le serveur : « répondre à un combat trouvé »).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `dict<string, string>` |  |  |
| 2 | `bool` |  | accepte oui/non (supposé) |

- **Fonctions du client** : `fff.bdyv (0x1a201f0)`, `gie.bkii (0x1dfe2a0)`

### `ltk` — ArenaFighterStatusEvent (S→C, nom attesté)

État d'un combattant inscrit (accepté, refusé…).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `long` |  |  |
| 2 | `int` |  |  |
| 3 | `lti` | énuméré lti |  |
| 4 | `bool` |  |  |
| 5 | `long` |  |  |

- **Fonctions du client** : `fff.bdzc (0x1a215e0)`, `fff.fjp (0x1a24300)`, `fff.jkf (0x1a26200)`
- **Écran** : `ciw` → Core.Services.UI.MainMenu.BannerMenu.bguj ; `ciw` → GroupSearch.DungeonMatchmaking.DungeonMatchmaking.OnDungeonMatchmakingBannedUpdate ; `ciw` → Party.PartyMemberHookHandler.OnArenaRegistrationStatusUpdate ; `ciw` → Party.PvpArenaWindowHookHandler.OnArenaRegistrationStatusUpdate ; `cjb` → Party.PartyMemberHookHandler.OnArenaFighterStatusUpdate ; `cjb` → Party.PvpArenaWindowHookHandler.OnArenaFighterStatusUpdate
- **Note** : Déjà poussé par le serveur (KoliseoHandler). L'étiquette « TitleListMessage » de Protocol/NetworkMessage.cs pour Ltk est fausse.

### `lty` — ArenaUpdatePlayerInformationEvent (S→C, nom attesté)

Classement, ligue et victoires du joueur (OnArenaUpdateRank, UpdateUILeague, UpdateUIVictories). Déjà repéré par l'essai REA du 25/10.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<ltw>` | ltw { 1: lsg, 2: int, 3: int, 4: int, 5: int, 6: int, 7: int, 8: ltu, 9: ltr, 10: int } |  |
| 2 | `string` |  |  |
| 3 | `liste<ltw>` | ltw { 1: lsg, 2: int, 3: int, 4: int, 5: int, 6: int, 7: int, 8: ltu, 9: ltr, 10: int } |  |
| 4 | `ltq` | ltq { 1: liste<long>, 2: string, 3: bool, 4: string, 5: bool, 6: bool, 7: dict<string, string>, 8: long } |  |
| 5 | `ltp` | énuméré ltp |  |

- **Fonctions du client** : `fff.bdzd (0x1a21960)`, `fff.fbg (0x1a23ff0)`, `fff.jxi (0x1a269f0)`
- **Écran** : `cja` → Core.Services.UI.MainMenu.BannerMenu.bgul ; `cja` → Party.PvpArenaWindowHookHandler.OnArenaUpdateRank ; `oa` → Party.PvpArenaFightsUi.UpdateUILeague ; `oa` → Party.PvpArenaFightsUi.UpdateUIVictories

### `luw` — SurrenderInfoResponse (S→C, nom attesté)

Informations de la fenêtre d'abandon (vote refusé, abandon refusé).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `bool` |  |  |
| 2 | `bool` |  |  |
| 3 | `lui` | lui { 1: lue (oneof), 2: lud (oneof), 3: luf (oneof), 4: lua, 5: lug (oneof) } |  |
| 4 | `luu` | luu { 1: lun (oneof), 2: lus (oneof), 3: luq (oneof), 4: lur (oneof), 5: luk (oneof) } |  |

- **Fonctions du client** : `flv.bgjw (0x1c23ac0)`, `flv.ert (0x1c240a0)`, `flv.lhf (0x1c24440)`
- **Écran** : `gu` → Party.SurrenderPopupUi.InitSurrenderRefusedTooltip ; `gu` → Party.SurrenderPopupUi.InitSurrenderVoteRefusedTooltip ; `gu` → Party.SurrenderPopupUi.SetupUi

### `lsp` — SurrenderVoteCastRequest (C→S, nom probable)

Vote d'abandon (service du combat d'arène, booléen du vote).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `lsn` | énuméré lsn |  |
| 2 | `bool` |  |  |

- **Fonctions du client** : `flu.bgju (0x1c23390)`, `flu.lqe (0x1c234f0)`, `flu.ndx (0x1c235c0)`

### `ltf` — (demande d'abandon) (C→S, nom déduit)

Bouton « quitter » du combat (EndTurnWidgetUI.OnLeaveClicked).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `bool` |  | booléen |

- **Fonctions du client** : `flu.bgjt (0x1c23300)`, `flu.dij (0x1c23460)`
- **Écran** : Fight.EndTurnWidgetUI.OnLeaveClicked → `dak`

### `ltm` — (abandon possible) (S→C, nom déduit)

Débloque le bouton d'abandon (OnUnlockSurrender).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `bool` |  |  |
| 2 | `bool` |  |  |
| 3 | `bool` |  |  |
| 4 | `bool` |  |  |

- **Fonctions du client** : `flv.bgjv (0x1c23a00)`, `flv.cvn (0x1c23fe0)`, `flv.lad (0x1c24380)`
- **Écran** : `bpc` → Fight.EndTurnWidgetUI.OnUnlockSurrender

### `iqu` — (demande de classement Kolizéum) (C→S, nom déduit)

Recherche dans le classement Kolizéum (KoliLadderTabUI.SendAskLadderSearch).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  |  |
| 2 | `int` |  |  |
| 3 | `lsg` | énuméré lsg | mode d'arène (énuméré lsg, le même que lsm) : prouve le lien avec le Kolizéum |
| 4 | `int` |  |  |

- **Fonctions du client** : `egd.xkp (0x166ddc0)`
- **Écran** : Ladder.KoliLadderTabUI.SendAskLadderSearch → `cbp`
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 1: int, 2: bool, 3: int, 4: bool

### `iqt` — (lignes de classement) (S→C, nom déduit)

Lignes de classement (iqx : id, rang, …) pour les onglets de classement, dont le Kolizéum.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<iqx>` | iqx { 1: long, 2: int, 3: ipx, 4: int, 5: int, 6: int } |  |

- **Fonctions du client** : `egf.eai (0x1670810)`, `egf.xlh (0x16793f0)`
- **Écran** : `cbv` → Ladder.BaseLadderTabUI`1.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.BasePointsLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.ExperienceLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.InfiniteDreamLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.KoliLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.RaidLadderTabUI.OnViewedLadderListDetailsUpdated

### `irc` — (lignes de classement, deux listes) (S→C, nom déduit)

Deux listes de lignes ird (deux ids longs + ipx) pour les onglets de classement ; pas propre au Kolizéum (à confirmer).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<ird>` | ird { 1: long, 2: long, 3: ipx } |  |
| 2 | `liste<ird>` | ird { 1: long, 2: long, 3: ipx } |  |

- **Fonctions du client** : `egf.box (0x1670510)`, `egf.hux (0x1672e70)`, `egf.kff (0x1673830)`
- **Écran** : `cbv` → Ladder.BaseLadderTabUI`1.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.BasePointsLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.ExperienceLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.InfiniteDreamLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.KoliLadderTabUI.OnViewedLadderListDetailsUpdated ; `cbv` → Ladder.RaidLadderTabUI.OnViewedLadderListDetailsUpdated

## Missions de guilde et activité de la semaine

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `jfv` | C→S | GuildMissionViewStartListeningRequest *(attesté)* | Ouverture de l'onglet Missions : s'abonner aux mises à jour (1er des 4 envois de GuildMissions.OnEnable, REA). |
| `jfw` | C→S | GuildMissionViewStopListeningRequest *(déduit)* | Fermeture de l'onglet Missions : se désabonner. |
| `jfp` | C→S | GuildWeeklyRequest *(déduit)* | Ouverture de la guilde ou des Missions : demande l'activité de la semaine (vide). |
| `jeu` | C→S | GuildMissionPoolRequest *(déduit)* | Ouverture des Missions : 3e envoi, vide (réserve de missions, supposé). |
| `jga` | C→S | (demande à l'ouverture des Missions) *(déduit)* | Ouverture des Missions : 4e envoi, vide (sens non établi). |
| `jeq` | C→S | GuildMissionRerollRequest *(attesté)* | Relancer (remplacer) une mission. |
| `jej` | C→S | GuildMissionSubscribeUpdateRequest *(déduit)* | S'inscrire à une mission ou s'en retirer. |
| `jdx` | S→C | GuildMission *(probable)* | Une mission mise à jour (carte de mission : objectif, inscrits). |
| `jdb` | S→C | (réserve et semaine) *(déduit)* | Met à jour l'activité de la semaine et la réserve de missions. |
| `jei` | S→C | GuildMissionPoolResponse *(probable)* | Réserve de missions (OnGuildMissionPoolUpdated). |
| `jem` | S→C | GuildMissionUpdatePoolEvent *(probable)* | Réserve de missions mise à jour (OnGuildMissionPoolUpdated). |
| `jex` | S→C | (semaine de guilde) *(déduit)* | Activité de la semaine (OnGuildWeeklyUpdated). |
| `jff` | S→C | GuildWeeklyResponse *(probable)* | Activité de la semaine (OnGuildWeeklyUpdated) ; jfk et jex vont au même écran. |
| `jfk` | S→C | (semaine de guilde) *(déduit)* | Activité de la semaine (OnGuildWeeklyUpdated). |
| `jey` | C→S | (palier de la semaine suivante) *(déduit)* | Enregistre le palier (GuildMissionTierOption.OnSaveTier). |
| `jez` | S→C | GuildUpdateNextWeeklyResponse *(probable)* | Date de remise à zéro de la semaine (OnGuildWeeklyResetDateUpdated). |
| `jew` | C→S | (demande de configuration) *(déduit)* | Ouverture des options de missions (rangs, catégories, palier). |
| `jgr` | C→S | (demande à l'ouverture des options) *(déduit)* | Ouverture des options rangs/catégories (vide). |
| `jgl` | S→C | GuildMissionConfigurationResponse *(probable)* | Configuration des missions (OnGuildMissionConfigurationUpdated). |
| `jgq` | S→C | GuildMissionConfigurationUpdateResponse *(probable)* | Configuration après enregistrement (même écran). |
| `jgg` | C→S | GuildMissionConfigurationUpdateRequest *(probable)* | Enregistrement des rangs et catégories (OnSave). |
| `jet` | C→S | (enregistrement des options) *(déduit)* | Second envoi du même OnSave (entiers + la même liste jgs). |
| `jfy` | C→S | (réclamer les récompenses de la semaine) *(déduit)* | Bouton de la fenêtre des récompenses de la semaine (vide). |
| `jfz` | S→C | GuildWeeklyRewardsAvailableEvent *(probable)* | Récompenses de la semaine disponibles (OnWeeklyRewardsUpdated). |
| `jgc` | S→C | (récompenses de la semaine) *(déduit)* | Récompenses de la semaine (même écran que jfz, avec une liste d'ids). |

### `jfv` — GuildMissionViewStartListeningRequest (C→S, nom attesté)

Ouverture de l'onglet Missions : s'abonner aux mises à jour (1er des 4 envois de GuildMissions.OnEnable, REA).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jft` | jft { 1: int, 2: long, 3: liste<long>, 4: bool } | filtre de vue (jft : entier, long, liste de longs, booléen) |

- **Fonctions du client** : `ffr.befi (0x1a673d0)`, `ffr.btx (0x1a68b30)`, `ffr.jof (0x1a6c370)`
- **Écran** : Social.Guild.GuildMissions.OnEnable → `dmh`

### `jfw` — GuildMissionViewStopListeningRequest (C→S, nom déduit)

Fermeture de l'onglet Missions : se désabonner.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `bool` |  | booléen |

- **Fonctions du client** : `ffr.befj (0x1a674a0)`, `ffr.hbj (0x1a6b3b0)`, `ffr.vx (0x1a6eb20)`
- **Écran** : Social.Guild.GuildMissions.OnDisable → `dmi`

### `jfp` — GuildWeeklyRequest (C→S, nom déduit)

Ouverture de la guilde ou des Missions : demande l'activité de la semaine (vide).

Aucun champ.

- **Fonctions du client** : `ffr.bbu (0x1a65160)`, `ffr.befk (0x1a67570)`, `ffr.den (0x1a691c0)`
- **Écran** : Social.Guild.GuildMissions.OnEnable → `dnw` ; Social.Guild.GuildUI.OnEnable → `dnw` ; UnityEngine.TextCore.Text.TextSettings.InitializeFontReferenceLookup → `dnw`

### `jeu` — GuildMissionPoolRequest (C→S, nom déduit)

Ouverture des Missions : 3e envoi, vide (réserve de missions, supposé).

Aucun champ.

- **Fonctions du client** : `ffr.befn (0x1a67810)`, `ffr.cap (0x1a68c00)`, `ffr.eul (0x1a6a470)`
- **Écran** : Social.Guild.GuildMissions.OnEnable → `dme`

### `jga` — (demande à l'ouverture des Missions) (C→S, nom déduit)

Ouverture des Missions : 4e envoi, vide (sens non établi).

Aucun champ.

- **Fonctions du client** : `ffr.beft (0x1a67ee0)`, `ffr.bk (0x1a68850)`
- **Écran** : Social.Guild.GuildMissions.OnEnable → `dma`

### `jeq` — GuildMissionRerollRequest (C→S, nom attesté)

Relancer (remplacer) une mission.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jeo` | jeo { 1: liste<string>, 2: dict<bool, string>, 3: bool, 4: long, 5: int, 6: liste<int>, 7: long, 8: int, 9: string } |  |
| 2 | `string` |  | id de la mission |

- **Fonctions du client** : `ffr.befo (0x1a678e0)`, `ffr.lga (0x1a6d200)`
- **Écran** : Social.Guild.GuildMissionCard.<UpdateRerollButtonState>b__41_1 → `dmf` ; Social.Guild.GuildMissionCard.OnRerollMission → `dmf`

### `jej` — GuildMissionSubscribeUpdateRequest (C→S, nom déduit)

S'inscrire à une mission ou s'en retirer.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `bool` |  | inscrire oui/non |
| 2 | `string` |  | id de la mission |

- **Fonctions du client** : `ffr.befp (0x1a679e0)`
- **Écran** : Social.Guild.GuildMissionCard.OnSubscribeMission → `dmg`

### `jdx` — GuildMission (S→C, nom probable)

Une mission mise à jour (carte de mission : objectif, inscrits).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `string` |  |  |
| 2 | `liste<jdv>` | jdv { 1: bool, 2: string, 3: int, 4: string, 5: int, 6: bool, 7: lba, 8: long } |  |
| 3 | `int` |  |  |
| 4 | `jdu` | jdu { 1: jds (oneof), 2: jdp (oneof), 3: jdm (oneof), 4: int } |  |
| 5 | `string` |  |  |

- **Fonctions du client** : `fft.beii (0x1a3a270)`, `jk.ecs (0x259e1f0)`, `jk.jdo (0x259eb80)`, `jdk.jdj.jdh.cceo (0x9095f0)`, `jed.jec.jea.ccjr (0x913c70)`
- **Écran** : `buw` → Social.Guild.GuildMissions.OnGuildMissionUpdated ; `jh` → Social.Guild.GuildMissionCard.<Init>b__28_0 ; `jh` → Social.Guild.GuildMissionSubscribersUi.CompareSubscribers ; `jq` → Social.Guild.GuildMissionCard.Init ; `jq` → Social.Guild.GuildMissionCard.UpdateObjective ; `jq` → Social.Guild.GuildMissionCard.UpdateSubscribersCount

### `jdb` — (réserve et semaine) (S→C, nom déduit)

Met à jour l'activité de la semaine et la réserve de missions.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jcz (oneof)` | jcz vide |  |
| 2 | `jcy (oneof)` | jcy { 1: jgs, 2: jfl, 3: jdf, 4: string } |  |
| 3 | `liste<int>` |  |  |

- **Fonctions du client** : `fft.beid (0x1a39330)`
- **Écran** : `buu` → Social.Guild.GuildMissions.OnGuildWeeklyUpdated ; `buu` → Social.Guild.GuildUI.OnGuildWeeklyUpdated ; `buv` → Social.Guild.GuildMissions.OnGuildMissionPoolUpdated ; `jn` → Components.Tooltips.Builder.GuildActivityTokenTooltipBuilder..ctor

### `jei` — GuildMissionPoolResponse (S→C, nom probable)

Réserve de missions (OnGuildMissionPoolUpdated).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jef (oneof)` | jef { 1: jdf } |  |
| 2 | `liste<bool>` |  |  |
| 3 | `jeg (oneof)` | jeg vide |  |

- **Fonctions du client** : `fft.behy (0x1a383d0)`, `fft.ijy (0x1a44750)`, `fft.nsp (0x1a49ad0)`
- **Écran** : `buv` → Social.Guild.GuildMissions.OnGuildMissionPoolUpdated
- **Note** : jem fait la même chose : l'un est la réponse, l'autre GuildMissionUpdatePoolEvent, GuildMissionRerollResponse ou GuildMissionGeneratePoolResponse.

### `jem` — GuildMissionUpdatePoolEvent (S→C, nom probable)

Réserve de missions mise à jour (OnGuildMissionPoolUpdated).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<long>` |  |  |
| 2 | `jdf` | jdf { 1: jdd, 2: liste<jdx>, 3: int, 4: liste<jdx> } |  |
| 3 | `jek` | jek { 1: liste<int>, 2: dict<bool, string>, 3: int, 4: string, 5: string, 6: long, 7: int, 8: dict<string, bool> } |  |

- **Fonctions du client** : `fft.bco (0x1a30d30)`, `fft.behz (0x1a389a0)`, `fft.cbv (0x1a3dc80)`
- **Écran** : `buv` → Social.Guild.GuildMissions.OnGuildMissionPoolUpdated

### `jex` — (semaine de guilde) (S→C, nom déduit)

Activité de la semaine (OnGuildWeeklyUpdated).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jfl` | jfl { 1: int, 2: int, 3: int, 4: int, 5: int } |  |
| 2 | `jfl` | jfl { 1: int, 2: int, 3: int, 4: int, 5: int } |  |

- **Fonctions du client** : `fft.behv (0x1a380f0)`, `fft.mvh (0x1a493e0)`, `fft.ts (0x1a4b960)`
- **Écran** : `buu` → Social.Guild.GuildMissions.OnGuildWeeklyUpdated ; `buu` → Social.Guild.GuildUI.OnGuildWeeklyUpdated ; `jn` → Components.Tooltips.Builder.GuildActivityTokenTooltipBuilder..ctor

### `jff` — GuildWeeklyResponse (S→C, nom probable)

Activité de la semaine (OnGuildWeeklyUpdated) ; jfk et jex vont au même écran.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jfd (oneof)` | jfd vide |  |
| 2 | `jfb (oneof)` | jfb { 1: jfl } |  |
| 3 | `jfc (oneof)` | jfc vide |  |

- **Fonctions du client** : `fft.behu (0x1a37fd0)`, `fft.bpo (0x1a3d420)`, `fft.fwg (0x1a42c10)`
- **Écran** : `buu` → Social.Guild.GuildMissions.OnGuildWeeklyUpdated ; `buu` → Social.Guild.GuildUI.OnGuildWeeklyUpdated ; `jn` → Components.Tooltips.Builder.GuildActivityTokenTooltipBuilder..ctor
- **Note** : Le serveur répond déjà jff à jfp (GuildHandler.BenefitsAsync), d'après les captures : appariement jfp → jff confirmé. Il l'envoie en racine 1 (Push) ; si c'est bien une Response, la racine 3 avec l'id de la demande serait plus juste (à vérifier sur capture).

### `jfk` — (semaine de guilde) (S→C, nom déduit)

Activité de la semaine (OnGuildWeeklyUpdated).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jfh (oneof)` | jfh { 1: jfl } |  |
| 2 | `jfi (oneof)` | jfi vide |  |

- **Fonctions du client** : `fft.behx (0x1a382d0)`, `fft.itw (0x1a450f0)`, `fft.tz (0x1a4ba50)`
- **Écran** : `buu` → Social.Guild.GuildMissions.OnGuildWeeklyUpdated ; `buu` → Social.Guild.GuildUI.OnGuildWeeklyUpdated ; `jn` → Components.Tooltips.Builder.GuildActivityTokenTooltipBuilder..ctor

### `jey` — (palier de la semaine suivante) (C→S, nom déduit)

Enregistre le palier (GuildMissionTierOption.OnSaveTier).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  | palier |

- **Fonctions du client** : `ffr.befl (0x1a67640)`
- **Écran** : Social.Guild.GuildMissionTierOption.OnSaveTier → `dnu`

### `jez` — GuildUpdateNextWeeklyResponse (S→C, nom probable)

Date de remise à zéro de la semaine (OnGuildWeeklyResetDateUpdated).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `string` |  | date (texte) |

- **Fonctions du client** : `fft.behw (0x1a381e0)`, `fft.dfi (0x1a3ea80)`, `fft.iot (0x1a44df0)`
- **Écran** : `buy` → Social.Guild.GuildMissionRanksAndCategoriesOption.OnGuildWeeklyResetDateUpdated ; `buy` → Social.Guild.GuildMissionTierOption.OnGuildWeeklyResetDateUpdated

### `jew` — (demande de configuration) (C→S, nom déduit)

Ouverture des options de missions (rangs, catégories, palier).

Aucun champ.

- **Fonctions du client** : `ffr.befm (0x1a67740)`, `ffr.mcn (0x1a6da40)`, `fgb.ruq (0x1a76490)`
- **Écran** : Social.Guild.GuildMissionRanksAndCategoriesOption.OnEnable → `dnv` ; Social.Guild.GuildMissionTierOption.OnEnable → `dnv`

### `jgr` — (demande à l'ouverture des options) (C→S, nom déduit)

Ouverture des options rangs/catégories (vide).

Aucun champ.

- **Fonctions du client** : `ffr.befr (0x1a67cd0)`, `ffr.kfp (0x1a6c780)`
- **Écran** : Social.Guild.GuildMissionRanksAndCategoriesOption.OnEnable → `dmb`

### `jgl` — GuildMissionConfigurationResponse (S→C, nom probable)

Configuration des missions (OnGuildMissionConfigurationUpdated).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jgj (oneof)` | jgj vide |  |
| 2 | `jgi (oneof)` | jgi { 1: jgs } |  |

- **Fonctions du client** : `fft.beif (0x1a39ab0)`, `fft.bhg (0x1a3c2f0)`, `fft.gwa (0x1a43a20)`
- **Écran** : `bux` → Social.Guild.GuildMissionRanksAndCategoriesOption.OnGuildMissionConfigurationUpdated

### `jgq` — GuildMissionConfigurationUpdateResponse (S→C, nom probable)

Configuration après enregistrement (même écran).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jgo (oneof)` | jgo vide |  |
| 2 | `jgo` | jgo vide |  |
| 3 | `jgn (oneof)` | jgn { 1: jgs } |  |

- **Fonctions du client** : `fft.beie (0x1a399e0)`, `fft.hnd (0x1a44180)`, `fft.ixn (0x1a451f0)`
- **Écran** : `bux` → Social.Guild.GuildMissionRanksAndCategoriesOption.OnGuildMissionConfigurationUpdated

### `jgg` — GuildMissionConfigurationUpdateRequest (C→S, nom probable)

Enregistrement des rangs et catégories (OnSave).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jgs` | jgs { 1: liste<int>, 2: liste<int> } |  |
| 2 | `jge` | énuméré jge |  |

- **Fonctions du client** : `ffr.befs (0x1a67d60)`, `ffr.hkh (0x1a6b530)`, `ffr.hyt (0x1a6b8e0)`
- **Écran** : Social.Guild.GuildMissionRanksAndCategoriesOption.OnSave → `dmc`

### `jet` — (enregistrement des options) (C→S, nom déduit)

Second envoi du même OnSave (entiers + la même liste jgs).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  |  |
| 2 | `jer` | énuméré jer |  |
| 3 | `int` |  |  |
| 4 | `jgs` | jgs { 1: liste<int>, 2: liste<int> } |  |

- **Fonctions du client** : `ffr.befq (0x1a67af0)`, `ffr.ese (0x1a6a1e0)`, `ffr.ftd (0x1a6aa90)`
- **Écran** : Social.Guild.GuildMissionRanksAndCategoriesOption.OnSave → `dmd`

### `jfy` — (réclamer les récompenses de la semaine) (C→S, nom déduit)

Bouton de la fenêtre des récompenses de la semaine (vide).

Aucun champ.

- **Fonctions du client** : `ffr.befu (0x1a67fb0)`
- **Écran** : Social.Guild.GuildWeeklyActivityRewardsUi.<BindUiElements>b__13_0 → `dlz`

### `jfz` — GuildWeeklyRewardsAvailableEvent (S→C, nom probable)

Récompenses de la semaine disponibles (OnWeeklyRewardsUpdated).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `jgb` | jgb { 1: int, 2: liste<lfo> } |  |

- **Fonctions du client** : `fft.beij (0x1a3a500)`, `fft.gvx (0x1a43960)`, `fft.obv (0x1a4a1e0)`
- **Écran** : `bvh` → Social.Guild.GuildMissions.OnWeeklyRewardsUpdated ; `bvh` → Social.Guild.GuildWeeklyActivityRewardsUi.OnWeeklyRewardsUpdated

### `jgc` — (récompenses de la semaine) (S→C, nom déduit)

Récompenses de la semaine (même écran que jfz, avec une liste d'ids).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `liste<long>` |  |  |
| 2 | `jgb` | jgb { 1: int, 2: liste<lfo> } |  |

- **Fonctions du client** : `fft.beik (0x1a3a5c0)`
- **Écran** : `bvh` → Social.Guild.GuildMissions.OnWeeklyRewardsUpdated ; `bvh` → Social.Guild.GuildWeeklyActivityRewardsUi.OnWeeklyRewardsUpdated

## Compagnons

| Code | Sens | Nom | Rôle |
|---|---|---|---|
| `ino` | S→C | (compagnon d'un membre du groupe) *(déduit)* | Mise à jour d'un compagnon dans le groupe (PartyMemberHookHandler.OnPartyCompanionMemberUpdate). |
| `ili` | C→S | (exclure du groupe) *(déduit)* | Menu d'un compagnon : exclure (CompanionMenuMaker.KickPlayer) ; message du groupe, commun aux joueurs. |
| `inq` | C→S | (annuler une invitation) *(déduit)* | Menu d'un compagnon : annuler l'invitation (message du groupe). |
| `jzy` | C→S | (échanger les places) *(déduit)* | Menu d'un compagnon en préparation de combat : échanger les places (déjà connu du serveur : placement). |
| `kmw` | C→S | (exclure du combat) *(déduit)* | Menu d'un compagnon : OnKick. |

### `ino` — (compagnon d'un membre du groupe) (S→C, nom déduit)

Mise à jour d'un compagnon dans le groupe (PartyMemberHookHandler.OnPartyCompanionMemberUpdate).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `long` |  |  |
| 2 | `lnk` | lnk { 1: int, 2: int, 3: int, 4: int, 5: string, 6: int } |  |
| 3 | `int` |  |  |
| 4 | `int` |  |  |

- **Fonctions du client** : `ffl.bebs (0x19fca60)`, `ffl.lyw (0x1a0f3d0)`
- **Écran** : `cfh` → GroupSearch.DungeonMatchmaking.DungeonMatchmaking.OnPartyJoin ; `cfh` → InfiniteDream.InfiniteDreamBestiary.<OnEnable>b__33_0 ; `cfh` → Party.PartyDisplayWindowHookHandler.OnPartyMemberUpdate ; `cfh` → Party.PvpArenaWindowHookHandler.OnPartyMemberUpdate ; `cfh` → Social.Guild.Raids.RaidTrackingUI.OnPartyJoin ; `cfi` → Party.PartyMemberHookHandler.OnPartyCompanionMemberUpdate
- **Écart avec protocolo_3.6.10.10.proto** (qui se trompe) : 1: long, 2: lnk, 3: int, 4: bool

### `ili` — (exclure du groupe) (C→S, nom déduit)

Menu d'un compagnon : exclure (CompanionMenuMaker.KickPlayer) ; message du groupe, commun aux joueurs.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  |  |
| 2 | `long` |  |  |

- **Fonctions du client** : `ffd.bdyc (0x1a19ed0)`, `ffd.lpk (0x1a1e370)`, `fgr.fgp.bepj (0x1af08b0)`
- **Écran** : Components.ContextMenu.ContextMenuFactory.CompanionMenuMaker.KickPlayer → `ddw` ; Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker.OnKickPlayer → `ddw` ; Social.Guild.Raids.PartyRaidParticipant.InviteOrKick → `ddw`

### `inq` — (annuler une invitation) (C→S, nom déduit)

Menu d'un compagnon : annuler l'invitation (message du groupe).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `int` |  |  |
| 2 | `long` |  |  |
| 3 | `bool` |  |  |

- **Fonctions du client** : `ffd.bdyb (0x1a19e20)`, `ffd.dfe (0x1a1bda0)`, `ffd.hmr (0x1a1ce00)`
- **Écran** : Components.ContextMenu.ContextMenuFactory.CompanionMenuMaker.CancelPartyInvitation → `dds` ; Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker.OnCancelPartyInvitation → `dds`

### `jzy` — (échanger les places) (C→S, nom déduit)

Menu d'un compagnon en préparation de combat : échanger les places (déjà connu du serveur : placement).

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `long` |  |  |
| 2 | `int` |  |  |

- **Fonctions du client** : `fju.bfuw (0x1b796d0)`, `fju.dhj (0x1b79ce0)`, `fju.gmh (0x1b7a050)`
- **Écran** : Com.Ankama.HaapiAnkama.Api.LegalsApi.LegalMentionAsync → `czz` ; Components.ContextMenu.ContextMenuFactory.CompanionMenuMaker.OnSwitchPlaces → `czz` ; Components.ContextMenu.ContextMenuFactory.FighterAllyMenuMaker.OnSwitchPlaces → `czz` ; Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker.OnSwitchPlaces → `czz`

### `kmw` — (exclure du combat) (C→S, nom déduit)

Menu d'un compagnon : OnKick.

| n° | type (client) | détail | sens |
|---|---|---|---|
| 1 | `long` |  |  |

- **Fonctions du client** : `eae.urp (0x1591df0)`, `fju.bfva (0x1b79990)`, `fju.cqq (0x1b79c30)`
- **Écran** : Components.ContextMenu.ContextMenuFactory.CompanionMenuMaker.OnKick → `czv` ; Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker.OnKick → `czv` ; Components.Hyperlink.HyperlinkShowAlliance.OnHyperlinkLeftClick → `ewz` ; Components.Hyperlink.HyperlinkShowGuild.OnHyperlinkLeftClick → `ewz` ; Core.Features.Fight.FightStates.State.FightState.bmhl → `fdz` ; Core.Features.Fight.Spells.Buffs.Accumulated.BuffAggregate.blyr → `fdz`

## Ce qui n'est pas un message, et ce qui reste ouvert

- **`kyj`** n'est **pas** un message en 3.6.10.10/11 : c'est un énuméré à 3 valeurs, champ 1 du message `kyl { kyj, int64 }`.
  L'étiquette « ArenaRankInfosMessage » de `Protocol/NetworkMessage.cs` vient d'une ancienne version.
- **`lzq`** n'est pas un message à part : c'est le sous-message `lzs.f2`, que le client ne lit jamais.
- **Effets 850-852 et 854** : ce sont des effets d'objets, pas des messages. Côté réseau, le serveur ouvre la fenêtre par `kkz`
  (type 4 = changement de classe, type 3 = relooking) ; le client répond `lwe` (classe) ou `lvq` (relooking) ; le serveur
  répond `lwd` puis met le personnage à jour (`lvv`, `lwb`). Les valeurs 1 à 6 de la liste des champs à modifier (énuméré `dsj`)
  sont lues telles quelles ; leur sens exact (classe, sexe, nom, couleurs, tête…) est **supposé** : 1 = classe (seul cas qui envoie `lwe`).
- **Compagnons, bloc combattant** : pas trouvé. Le client lit l'id du compagnon dans la clé d'entité −70 (`0xFFFFFFBA`) et le drapeau
  « compagnon » dans la clé −79 (`fkv.cyw`, REA), mais la fonction qui remplit ces clés depuis le réseau n'est pas trouvée
  (appels indirects). La variante `ljh { int32, int32 }` du combattant `ljj` remplit d'autres clés (8 et 11) : ce n'est pas elle.
  Piste suivante : chercher les écrivains de la clé −70 dans les convertisseurs `gi*` (`gik`, `gin`) par REA.
- **RideRefreshEvent** et **ArenaLeagueRewardsEvent** (noms attestés) ne sont pas placés : candidats `hua`/`hsb` et `lsl`/`lsy`.
- Les noms « probables » des missions de guilde (`jei`/`jem`, `jff`/`jfk`/`jex`, `jgl`/`jgq`) se départagent en jeu réel ou par une
  décompilation de chaque gestionnaire de `fft` ; leurs **codes et écrans** sont sûrs, seul le nom hésite.

## Essai d'envoi par le bot sans jeu

Fiche prête : `datos/v1-systemes/cas-bot-messages-v1.json` (mode `sans-jeu`, une demande par système). Attendu côté serveur :
la ligne « PAQUET CLIENT NON GÉRÉ DÉTECTÉ » avec le code (le serveur ne les gère pas encore). Contrôle hors ligne des trames
(encodées par `proto.py` du bot, relues champ par champ) : `datos/v1-systemes/essai-trames.json` (6/6 conformes au client).
**Pas encore jouée contre le serveur** : l'étape tournait sur le compte B, sans le MCP `bureau-cache` (seul moyen permis de lancer
le serveur) ; à jouer depuis l'atelier (décalage de ports 5100) : `lancer-bot.cmd <atelier> --sans-client`, puis `campagne <fiche>`.

## Le .proto du dépôt se trompe sur 9 % des messages

Comparaison de `datos/protocolo_3.6.10.10.proto` avec les constantes de champ du client 3.6.10.11 : **202 messages sur 2 169**
ont des numéros ou des types différents (liste : `datos/v1-systemes/ecarts-proto-3.6.10.10.json`). Cause vue sur les cas lus :
les propriétés `Has…` (champs facultatifs) et le cas courant d'un `oneof` y sont comptés comme des champs. Avant de coder un de
ces messages, lire ses numéros dans le client (outil `champs_carte.py` de l'étape D1b-271).

