# XP des familiers (étape D1b-10)

Le joueur choisit la part de son XP de combat qu'il donne au familier qu'il porte : `.xpfamilier 30`
(0 à 90 %). Sans nombre, `.xpfamilier` dit la part choisie, le niveau et l'XP du familier.
Staff : `.familiermj <niveau>` met le familier porté au niveau donné (droit `familiers.modifier`).

## La règle

- À la fin d'un combat gagné, au partage (`FightEvents.AlRepartir`) : la part est prise sur le gain que
  le registre des taux a calculé (taux, bonus, défis, groupe, malus), **une seule fois**, et retirée du
  gain du personnage ; l'écran de fin de combat montre ce qui reste. Aucune part n'est repassée dans le
  registre.
- **Avec la guilde (D1b-33)** : les deux parts se calculent sur le même gain (`Astresang/Commun/PartsXp.cs`),
  jamais l'une sur ce que l'autre a laissé : 10 % à la guilde et 30 % au familier retirent 40 %, dans
  n'importe quel ordre. On ne prend jamais plus que ce qui reste (90 % + 90 % : la seconde part reçoit
  le reste).
- Le familier reçoit `familiers_xp.ratio_pourcent` % de ce qui est donné (départ : 100 %).
- Un familier complet (niveau 100) ne prend rien ; près du niveau 100, on ne prend que ce qui manque.

## Niveaux et bonus (données du client 3.6.10.11)

- Familiers (type 18) et montiliers (type 121) sont des objets évolutifs de type 1
  (`EvolutiveItemTypesDataRoot`) : niveaux 0 à 100, 179 592 XP pour le niveau 100.
- Chaque bonus suit sa progression (`EvolutiveEffectsDataRoot`) : tranches (nombre de niveaux, gain par
  niveau), une tranche de 0 niveau = bonus de départ. Bouftou (1728) : 7 puissance puis 0,63 par niveau
  → 70 au niveau 100. **Niveau 0 : le bonus de départ** (étape D1b-80, voir plus bas ; avant : aucun bonus).
- Table recopiée du client dans `Astresang.Server/Astresang/Familiers/DonneesFamiliers.Table.cs`
  (le C# ne lit pas ces fichiers du client) ; à refaire après un patch :
  `developpement\D1b-10-xp-des-familiers\essais\faire_donnees.py` (UnityPy).
- Le niveau et l'XP voyagent dans l'objet : effet **2821** (« #1 niveau #3 ») et **2819**
  (« Expérience : #3 ») ; les bonus de l'objet sont réécrits à chaque gain (base, cache des objets
  portés), et l'objet changé part au client par `iua` champ 2 (même forme que le champ 3, « arrive dans le
  sac », avec sa vraie place).
- **Ancien familier sans niveau** (tous ceux possédés avant l'étape D1b-68) : compté complet (niveau 100), il
  ne prend rien et garde ses bonus. Les familiers obtenus depuis démarrent au niveau de départ (plus bas).

## Nourriture (étape D1b-63)

- L'effet **2820** « + point d'expérience » d'un objet utilisé donne son XP au familier ou montilier évolutif
  porté : Croquette enrichie (20125) +500 XP, Potion d'expérience pour monture (28294) +4 000 XP (officiel :
  base de référence 3.7). Pas de part ni de ratio : l'XP écrite sur l'objet.
- Sans familier évolutif porté, familier complet (niveau 100 ou ancien sans niveau), ou réglage coupé : refusé
  (« Vous ne remplissez pas les conditions »), l'objet reste dans le sac. Près du niveau 100 : seulement ce qui
  manque. En combat : refusé comme tout objet. La fiche (`kub`), l'objet (`iua` champ 2) et le chat suivent.
- Code : `Astresang/Familiers/NourritureFamiliers.cs` (`IDeclareEffetsUsage`) et `ServiceFamiliers.Nourrir`.
- Pas encore : manger une ressource quelconque (formule officielle inconnue), et le message « nourrir » du client
  si la croquette (une ressource) ne passe pas par `iuu` (à voir en jeu).

## Niveau écrit sans XP (étape D1b-63)

Un objet qui porte l'effet 2821 (niveau) sans 2819 (XP) part de l'XP du début de ce niveau (avant : 0, il
retombait au niveau 0 et perdait ses bonus au premier gain).

## Familiers neufs au niveau de départ (étape D1b-68)

- Un familier ou montilier évolutif **qui vient d'être créé** pour un joueur (butin, achat au PNJ, fabrication,
  récompense, `.item`, loterie : tout ce qui annonce `Accroches.ObjetAjoute`) est réécrit au niveau
  `familiers.niveau_depart` (0 au départ : bonus de départ (D1b-80), niveau et XP écrits ; il monte ensuite avec l'XP, S5.34).
  Journal : `[Familiers] Familier neuf <modèle> (objet <uid>) du personnage <id> : niveau 0.`
- **Les familiers déjà possédés ne changent pas** : rien ne relit la base ; seule une ligne qui vient de naître
  est touchée ; un objet qui porte déjà 2821/2819 n'est jamais réécrit ; banque, échange, HDV, coffre de guilde
  et havre-sac déplacent un objet existant sans l'annoncer. Réglage à 100 : arrivent complets, comme avant.
- Plus d'empilage (étape D1b-75) : voir la section suivante. Une pile d'avant D1b-75 qui grossirait encore
  (réglage `familiers.empiler` à oui) garde ses effets (journal `… ajouté à une pile`).
- Code : `Astresang/Familiers/NaissanceFamiliers.cs` (base, puis mémoire et client par `EffetsEnMemoire` /
  `EffetsAJour`, appelés par `Equipment.Add`, `GrantAsync`, `Create` et l'achat au PNJ), règle
  `ReglesFamiliers.EffetsNeuf`.

## Un familier ne s'empile jamais (étape D1b-75)

- Chaque familier ou montilier évolutif a **sa propre ligne** du sac (son niveau, son XP) : butin et récolte
  (`DatabaseManager.AddItemToInventory` / `AddItemsToInventory`) ne cherchent plus de pile du même modèle et
  rangent N familiers sur N lignes, chacune annoncée (donc mise au niveau de départ) ; l'atelier et `.receta`
  (`Forgemagic.Stacks`) les créent un par un ; `GrantAsync` en nombre (`.item 1728 2`, récompenses) fait une
  ligne chacun ; l'achat au PNJ d'un familier se fait à l'unité.
- Rien n'est relu ni migré : une pile de familiers déjà en base reste telle quelle.
- Règle : `Astresang/Familiers/EmpilageFamiliers.cs` ; réglage `familiers.empiler` (non ; oui = comme avant).

## Bonus dès le niveau 0 (étape D1b-80)

- Comme Dofus 3 (depuis la 3.0, un familier de niveau 0 donne déjà des caractéristiques) : la tranche « 0 niveau »
  de chaque progression du client est donnée **dès le niveau 0**, puis chaque niveau ajoute son gain jusqu'au 100.
  Chacha (1728) : 7 puissance / 4 fuite au niveau 0, 38 / 22 au niveau 50, 70 / 40 au niveau 100 (arrondi inférieur).
- Les paliers (PA, PM, PO, invocation : « 80 niveaux × 0,025 ») n'ont pas de départ : rien au niveau 0, comme le client.
- Mesure (`developpement\D1b-80-…\essais\mesure-niveau0.md`) : 195 progressions de familiers et 30 de montiliers
  ont un départ (≈ 5 à 10 % du maximum) ; 29 paliers n'en ont pas.
- Les familiers déjà en sac ne sont pas relus : leurs bonus écrits restent jusqu'à leur prochain gain d'XP, qui
  les recalcule avec la règle du moment.
- Staff : le panel (en jeu « aléatoire » et hors ligne) qui donne N familiers crée N lignes au niveau de départ
  (`EnJeu.ObjetAsync`, `MagasinPersonnages.DonnerObjet`, `NaissanceFamiliers.EffetsNeufs`).
- Réglage `familiers.bonus_niveau_0` (oui ; non = l'ancienne règle, aucun bonus au niveau 0).

## Textes

Phrases du chat et des commandes : `datos/textes_familiers.json` (fr, es, en), relu quand il change ; repli dans
`Astresang/Familiers/TextesFamiliers.cs`.

## Réglages (module « Familiers : XP »)

| Clé | Départ | Rôle |
|---|---|---|
| `familiers_xp.actif` | oui | Non : plus rien n'est pris ni donné. |
| `familiers_xp.pourcent_max` | 90 | Part la plus haute. |
| `familiers_xp.ratio_pourcent` | 100 | Ce que le familier reçoit de l'XP donnée. |
| `familiers_xp.nourriture` | oui | Croquettes et potions d'XP (effet 2820) : non = elles restent dans le sac. |
| `familiers.niveau_depart` | 0 | Niveau d'un familier obtenu en jeu (0 à 100 ; 100 = complet comme avant D1b-68). |
| `familiers.empiler` | non | Oui : les familiers identiques s'empilent de nouveau dans le sac (comme avant D1b-75). |
| `familiers.bonus_niveau_0` | oui | Non : aucun bonus au niveau 0 (règle d'avant D1b-80). |

Table `FamilierXpPart (Personnage, Pourcent)` de world.db. Journal : lignes `[Familiers]`.
