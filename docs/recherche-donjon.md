# La recherche de donjon (étape D1b-21)

Décisions : IV.19, RF.42 (+10 % à deux, +20 % à quatre), V.7 et MA.22 (règles de Stasis). Code :
`Astresang.Server/Astresang/RechercheDonjon/`, entrée par `DungeonHandler.EntrerParLaFileAsync`,
groupe formé par `PartyHandler.FormerAsync`.

## Les règles

- Files **Duo** (2) et **Équipe** (4), cumulables : le premier groupe complet part. Jusqu'à 10 donjons cochés.
- Un groupe s'inscrit en entier, par son chef (4 au plus) ; un groupe de 3 ne part qu'en Équipe, complété par la file.
  Deux groupes déjà formés ne sont pas fondus en un.
- Pour s'inscrire : niveau de la zone, et **au plus 20 niveaux sous le niveau conseillé** du donjon (aucune limite vers
  le haut) ; **la clef ou le trousseau** (hors recharge) quand le donjon en demande un. Revérifié au départ.
- Groupe trouvé : **60 s** pour accepter. Un refus, un silence ou « quitter » pendant ce temps **bloque 10 min** ; les
  autres retournent en file à leur place (un groupe dont un membre refuse sort en entier). Une déconnexion n'est pas
  bloquée. Un joueur en combat reste en file sans être choisi.
- Tous ont accepté : groupés d'office, chacun paie son entrée (trousseau d'abord, puis la clef) et arrive en salle 1.
- **Bonus de groupe** en donjon (source « recherche de donjon (groupe) » du registre des taux, couche des bonus
  personnels, donc dans le plafond de +50 %) : 2 joueurs du groupe dans les salles du même donjon +10 %, 3 : rien,
  4 : +20 %, XP et butin ; aussi pour un groupe d'amis (réglage `recherche_donjon.bonus_amis`). Se voit dans `.taux`.

Réglages (module « Recherche de donjon ») : `recherche_donjon.active`, `.secondes_reponse` (60), `.minutes_blocage`
(10), `.ecart_niveau` (20), `.bonus_duo` (10), `.bonus_trois` (0), `.bonus_equipe` (20), `.bonus_amis` (oui),
`.fenetre` (non).

## Commande

`.recherche <donjons> [duo|equipe]`, `.recherche oui | non | quitter | liste`, `.recherche` (où on en est).

## La fenêtre officielle (Dofus 3.6, « Recherche de groupe › Donjons »)

Décodée dans le client 3.6.10.11 (carte du client + REA, aucune capture). Classes : `Core.UILogic.GroupSearch.
DungeonMatchmaking.DungeonMatchmaking` (fenêtre), `DungeonMatchmakingModal` ; frames `fgk` (envois) et `fgr` (réceptions).

| Code | Sens | Forme | Rôle | Statut |
|---|---|---|---|---|
| `kke` | C→S | f1 { f1: [ids] } ou f2 { f1 texte, f2 [enum] } ou f3 { f1: tranche } | lancer la recherche (liste classique / ? / aléatoire) | branché (classique) |
| `kkl` | C→S | vide | « Prêt à entrer » du popup | branché, vu à l'écran |
| `kij` | C→S | f1 { … } envoyé vide | « Quitter la file » du popup, « Quitter » de la fenêtre | branché, vu à l'écran |
| `kkm` | C→S | vide | action sans paramètre (annuler ?) | branché comme « quitter » |
| `kjx` | C→S | f1 long (envoyé vide), refusé en combat | abandonner le donjon ? | non branché |
| `kjs` | C→S | f1 bool | vote (abandon du groupe ?) | non branché |
| `kif` | S→C | f1 [{ f1: 1 accepté / 0 attend, f2 sexe, f3 classe }], f2 secondes, f3 déjà répondu, f4 donjon (absent : aléatoire) | groupe trouvé : ouvre le popup | envoyé si `.fenetre`, **vu à l'écran le 08/11** |
| `kis` | S→C | f1 [kip], f2 long, f3 [kiq], f4 long ; `kiq` = f5 donjon, f1 [long], f6 [long], f4 long (D1b-56, `dp.mrw`) | liste des donjons de la fenêtre (f3 → crochet `brx`, OnDungeonMatchmakingList) | non envoyé : sens de f1 / f6 pas sûr |
| `kkk` | S→C | f4 long, f1 bool, f2 { [int], map<long,bool>, [int] }, f3 {} | état / liste | non envoyé |
| `kig` | S→C | f1 [bool], f2 long | état d'un vote (abandon) | non envoyé |
| `kje` | S→C | f1 enum (9 valeurs) | sortie de la file : vide la file, crochet `bsa` (OnDungeonMatchmakingExitHook), raison 0 = sans phrase (D1b-56, `fgr.bepw`) | envoyé (raison 0) si `.fenetre`, à la sortie de file |
| `kjl` | S→C | oneof f1 kji { f1 donjon, f2 kjg } / f2 kjj { 3 bool } ; f3 kji | issue de la recherche : **ferme le popup** (`fgr.beqa`), f1 = entrée dans le donjon (état 3, nom du donjon dans le chat) (D1b-56, `fgr.beqf`) | envoyé (f1 { f1 donjon }) si `.fenetre`, à l'entrée |
| `kjv` | S→C | f1 enum (0 à 7) | groupe trouvé annulé : **ferme le popup** ; 0 = notification + crochet `brq`, 1-7 = phrase de raison (D1b-56, `fgr.eoo`) | envoyé (réglage `recherche_donjon.raison_annulation`, 0) si `.fenetre` |
| `kjo`, `kjr`, `kjb` | S→C | voir `developpement\D1b-21-…\essais\rea\recus.c` | états de la recherche | non décodés en sens |

Fermeture du popup (D1b-56) : `kjl` à l'entrée, `kjv` à l'annulation, `kje` à la sortie de file ; lu dans le code
du client, **pas encore revu à l'écran** (`recherche_donjon.fenetre` reste à non jusque-là ; essai dans `ESSAIS-BETA.md`).
Reste : la liste des donjons de la fenêtre (`kis`, sens de `kiq` f1 / f6), le mode aléatoire.

## L'appel du groupe chez le gardien (D1b-08, D1b-56)

« Téléporter les membres du groupe » : chaque membre libre reçoit une proposition dans le chat et répond `.venir oui`
ou `.venir non` (60 s, `donjon.appel_groupe_secondes` ; `donjon.appel_groupe_accord` à non : appel direct sans accord).
La fenêtre officielle « accepter la téléportation » du client 3.6 n'est pas trouvée. Pistes : `inq` (f1 int, f2 long,
f3 bool) fabriqué par `ffd.myc` (cadre des actions) ; messages reçus par le cadre de groupe `ffl` de forme proche
(`ikf` f1 int, f2 long, f3 bool, f4 bool ; `ind` f1 int, f2 long, f3 long ; `ilo` f1 int, f2 long). Notes :
`developpement\D1b-56-…\essais\rea\`.
