# Percepteurs : pose, collecte, récolte (étape D1b-18)

Code : `Astresang.Server/Astresang/Percepteurs/`. Tests : `Astresang.Tests/Percepteurs/PercepteursTests.cs`.
Attaques et défense : étape D1b-19, plus bas (`AttaquesPercepteurs.cs`, horaires : `Astresang/Horaires/`).

## Les règles (réglables dans le panel, module « Percepteurs »)

| Réglage | Départ | Source |
|---|---|---|
| `percepteurs.actif` | oui | — |
| `percepteurs.max_par_guilde` | 10 | fiche de l'étape |
| `percepteurs.un_par_sous_zone` | oui (toutes guildes ; non = un par carte) | fiche de l'étape |
| `percepteurs.part_kamas_pourcent` | 1 | émulateur d'origine (S4.21) |
| `percepteurs.part_xp_pourcent` | 0 | émulateur d'origine (S4.21) |
| `percepteurs.pods` | 3 000 | émulateur d'origine (S4.21) |
| `percepteurs.prospection` | 300 | émulateur d'origine (S4.21) |
| `percepteurs.rangs_pose` | `1,2` (meneur, bras droit) | choix de l'étape |
| `percepteurs.rangs_recolte` | `1,2` ; celui qui l'a posé récolte toujours le sien | choix de l'étape |
| `percepteurs.potion_obligatoire` | oui | officiel |
| `percepteurs.fenetre_genre` | 16 (fenêtre de la banque) | essai, voir plus bas |

- **Pose** : une potion de percepteur (10 potions, 27635 … 27912, une par tranche de 20 niveaux de
  sous-zone) ; une potion sert pour une sous-zone de son niveau **ou plus basse**. Jamais en donjon,
  au havre-sac, dans un rêve, en combat. La potion est consommée. Le percepteur apparaît sur la case
  du joueur avec un prénom et un nom tirés des données du client.
- **Collecte** (combat gagné contre des monstres sur la carte ou dans la sous-zone du percepteur,
  hors donjon et koliseo) :
  - kamas : la part du réglage est prise sur les kamas de chaque gagnant (`FightEvents.AlRepartir`) ;
  - objets : un tirage à lui par combat (`FightEvents.Acaba`), table de chaque monstre, prospection
    300, taux de butin du serveur ; **jamais** une ligne à condition (quête, raid), une clef, un Dofus
    (type 23 : le Dofus d'un boss, même hors donjon) ; la limite par combat d'une ligne (DropLimit)
    compte pour lui ; plein (pods), il ne ramasse plus d'objets. Les joueurs ne perdent aucun objet.
  - journal du serveur : `[Percepteurs] Combat #… : le percepteur … ramasse …` et `… ne prend pas … (Dofus de boss)`.
- **Récolte** : « Parler » (clic droit sur le percepteur) par un membre qui a le droit → fenêtre de
  stockage : prendre une pile (`kcr`), des kamas (`kee`) ; **fermer** la fenêtre (`kla`) met le reste
  dans le sac et le percepteur quitte la carte. `.percepteur recolter` fait tout d'un coup. Les autres
  lisent à qui il est et ce qu'il porte. Garde des transactions : genre `Coffre`.

## Le protocole (lu dans le client 3.6.10.11, sans capture)

Outils : `missions/carte-du-client` (carte), REA (`missions/essai-rea-client/outils/lire.py`), notes
dans `developpement/D1b-18-…/essais/rea/`.

- Dans Dofus 3, le percepteur est à **l'alliance** (droits d'alliance 10 « poser », 18/19
  « collecter »). L'alliance est coupée sur Astresang (IV.21) : la guilde prend sa place dans le bloc
  « alliance » de l'acteur.
- **L'acteur** : le genre d'acteur `lja` est un `oneof` (f4 groupe de monstres, f5 joueur, **f6
  percepteur** `liq`, f7 PNJ). Lu dans `gjc.bkiy` (le client refait un acteur depuis son entité) :

```text
ljx  f1 { f1 case, f2 orientation }
     f2 { f1 { f6 { f1 { f1 alliance (len), f2 nom (TaxCollectorNames), f3 id texte,
                         f4 posé par, f5 prénom (TaxCollectorFirstnames), f6 posé le }
                    f2 état (0 au calme) } }
          f3 look { f2 3, f3 714, f5 [110] } }
     f3 id sur la carte (négatif : -(900 000 000 + id))
len  f2 emblème { 1 symbole, 2 couleur, 3 fond, 5 couleur du symbole }, f3 nom, f4 id texte, f5 sigle
```

  Il part **seul** dans un `jsn` (ajout d'acteur) après le `lva` de la carte (accroche
  `Accroches.CarteAffichee`, appelée par `Quests.OnMapEnteredAsync`) et à la pose ; `jsd` à la récolte.
  Le `jss` de la carte n'est pas touché : si le client refusait l'acteur, la carte resterait entière.
- **Le menu** (`TaxCollectorMenuMaker.CreateMenu`) : titre = prénom + nom ; « Parler » toujours
  (`OnTalkTaxCollectorClick` → message interne `dgo`, le même que pour un PNJ → `iov`) ; « Collecter »
  et « Attaquer » dépendent de l'alliance du joueur (absente ici). D'où la récolte par « Parler ».
- **La fenêtre** : `kci { f1 cases, f3 genre }` + `iwb` (objets, kamas), comme la banque (16). Le genre
  propre au percepteur (comportement `TaxCollectorBehavior`) n'est pas encore trouvé : réglage
  `percepteurs.fenetre_genre`, et `.percepteurmj fenetre <genre>` pour en essayer un en jeu. Les objets
  de la fenêtre ont un uid à eux : 980 000 000 000 + modèle.

## Pas encore fait

- La liste des percepteurs dans la fenêtre de guilde (le client la met dans l'onglet de l'alliance).
- L'XP pour la guilde (réglage à 0, comme l'émulateur d'origine ; elle est notée sur le percepteur si on l'allume).
- Le genre de fenêtre propre au percepteur (voir plus haut).

## Attaques et défense (étape D1b-19)

Code : `Astresang/Percepteurs/AttaquesPercepteurs.cs` ; le combat : `FightHandler.InitiateTaxCollectorFightAsync`,
règles `FightRules.Percepteur` ; les horaires : `Astresang/Horaires/Horaires.cs` (réutilisable par l'AvA).
Tests : `Astresang.Tests/Percepteurs/AttaquesPercepteursTests.cs` ; banc : `Astresang Rejeu --autotest`
(un combat gagné par les attaquants, un perdu, avec défenseurs simulés, tous deux rejoués à l'identique).

- **Attaquer** : « Attaquer » dans le menu du percepteur (clic gauche ; le jeu envoie `hkc`, **vide** : un seul
  percepteur par carte — `TaxCollectorMenuMaker.OnAttackTaxCollectorClick` → message interne `dhd` →
  `eoy.bane` → `hkc`), ou `.percepteur attaquer`. Refus (un texte au joueur) : attaques coupées, pas de
  percepteur, celui de sa guilde, en combat, niveau trop bas, déjà attaqué, vaincu contre lui il y a moins de
  `protection_min`, hors des horaires (avec la prochaine ouverture). Sans guilde, on peut attaquer.
  Les membres du groupe de l'attaquant qui sont sur la carte et libres attaquent avec lui.
- **Défendre** : les membres en ligne de la guilde du percepteur sont prévenus dans le chat (zone et
  position) ; pendant `defense_attente_s` ils tapent `.percepteur defendre`, d'où qu'ils soient. Le panneau
  de défense du jeu est dans l'onglet de l'alliance (coupée, IV.21) : d'où la commande. Pendant l'attente,
  le percepteur porte l'état 1 (« attend de l'aide ») dans son bloc d'acteur, 2 en combat ; il ne se
  récolte pas.
- **Le combat** : attaquants (bleu) contre le percepteur et ses défenseurs (rouge), chacun revient à SA
  carte. Le percepteur est le monstre **3859** du client (« Percepteur », os 714, ses 40 sorts), joué par
  l'IA, ramené au niveau de sa sous-zone (au moins `combat_niveau_min`) : PV = niveau × `combat_vie_par_niveau`,
  caractéristiques × niveau / 200 (le monstre est niveau 200), 6 PA et 5 PM, × `combat_puissance_pourcent`.
  45 s de placement, pas de défi, pas de tables de butin.
- **La fin** : attaquants vainqueurs, tout ce que porte le percepteur est partagé au hasard entre eux (objet
  par objet ; kamas en parts égales, le reste au hasard) et arrive dans leur sac et sur l'écran de fin
  (`Reparto.Objetos`, nouveau crochet de `FightEvents.AlRepartir`) ; le percepteur quitte la carte et la
  guilde est prévenue. Défendu, il reste avec tout ; ses attaquants ne peuvent plus l'attaquer pendant
  `protection_min` minutes (durée lue au moment de l'attaque). Combat annulé par le staff : il revient au calme.

| Réglage | Départ | Source |
|---|---|---|
| `percepteurs.attaques_actives` | oui | — |
| `percepteurs.attaques.mode` | `toujours` | S4.22 (officiel) ; `fixe`, `automatique`, `aleatoire` (S4.20) |
| `percepteurs.attaques.tranches` | vide | mode fixe : « ven 18-22 ; sam 9-10, 14-15, 20-24 », « tous 20h-23h », « lun-ven 18h30-22 » |
| `percepteurs.attaques.duree_min` | 120 | automatique (chaque jour à l'heure de la pose) et aléatoire |
| `percepteurs.attaques.aleatoire_nombre`, `_de_h`, `_a_h` | 7, 10, 24 | aléatoire : tranches tirées par semaine (mêmes toute la semaine), entre ces heures |
| `percepteurs.niveau_min_attaque` | 50 | officiel |
| `percepteurs.defense_attente_s` | 45 | officiel (préparation de la défense) |
| `percepteurs.max_attaquants`, `max_defenseurs` | 4, 4 | S10.9 |
| `percepteurs.protection_min` | 60 | officiel |
| `percepteurs.combat_niveau_min` | 10 | prudent |
| `percepteurs.combat_vie_par_niveau` | 50 | prudent (l'officiel ≈ 100) |
| `percepteurs.combat_puissance_pourcent`, `combat_pa`, `combat_pm` | 100, 6, 5 | officiel (6 PA, 5 PM) |

Toutes les heures sont **françaises** (Europe/Paris, heure d'été comprise).

### Pas encore fait (attaques)

- **Le pilotage** : à l'officiel, le premier défenseur dirige le percepteur (sinon l'IA). Ici, toujours l'IA :
  le message qui donne la main sur un autre combattant au jeu n'est pas connu.
- Rejoindre la défense **pendant** le placement (les défenseurs entrent tous au début), et le panneau de
  défense du jeu (onglet de l'alliance).
- La perte d'énergie des attaquants vaincus (pas d'énergie sur le serveur), l'XP du percepteur pour la guilde
  des attaquants (pas d'XP de guilde : D1b-33).

## Reprise (étape D1b-74)

- **Pilote** : au tour du percepteur, le premier défenseur (dans l'ordre d'arrivée) encore vivant, dans le
  combat et connecté reçoit sa barre de sorts (`jxc`, `jyy`, comme le Pantin de Dramak, D1a-38) puis le
  « à toi » (`jyj`) ; ses déplacements, sorts et fin de tour passent pour le percepteur. Sans défenseur
  jouable, l'IA le joue. Accroche `FightHandler.PiloteDeMonstre` (posée par `RoutesPercepteurs.Abonner`),
  réglage `percepteurs.combat_pilote` (oui ; non = toujours l'IA). Le banc de rejeu garde l'IA.
- **Défense pendant le placement** : `.percepteur defendre` marche aussi quand le combat est en placement :
  le défenseur entre tout de suite du côté du percepteur, sur une case rouge libre
  (`FightHandler.RejoindreLePlacementAsync` : liste `jzu`, places `kmk` et allure `jxg` aux autres, entrée
  du combat au nouveau). Au début du combat, les membres en ligne sont prévenus qu'ils peuvent encore entrer.
- **Protections gardées** : table `percepteurs_protections` de `world.db` (perso, percepteur, heure de la
  défaite) ; relue au premier besoin après un redémarrage, les lignes de plus d'un jour sont effacées.
  L'attaque en attente reste en mémoire (un redémarrage l'annule).
- **Niveau en combat** : réglage `percepteurs.combat_niveau_source` : `zone` (départ), `guilde`, `plus_haut`.
- **XP du percepteur** : à la récolte, l'XP qu'il a gardée (`percepteurs.part_xp_pourcent`, 0 au départ) va à
  sa guilde par le magasin de l'XP de guilde (D1b-33/D1b-73).
- **Textes** : `datos/textes_percepteurs.json` (fr, es, en ; `TextesPercepteurs`), relu quand il change.
- **Toujours pas fait** : la vraie fenêtre du percepteur (`TaxCollectorBehavior`) ; le panneau de défense du
  jeu (onglet de l'alliance, coupée) ; la perte d'énergie des attaquants vaincus (le serveur n'a pas
  d'énergie : toujours pleine) ; l'XP d'un percepteur vaincu (perdue).

## Étape D1b-221 : la guilde garde ses percepteurs (DV.168, DV.172, DV.173)

Ceci remplace, pour l'XP, le nombre, les pods et la prospection, les valeurs du tableau du haut.

- **Boosts selon le niveau de la guilde** (`Percepteurs\BoostsPercepteurs.cs`) : pods 1 000 → 5 000, prospection
  100 → 500, sagesse 0 → 400, nombre 1 → 50, du niveau 1 au niveau 20 (Dofus 2.x, ligne droite entre deux paliers).
  Réglages `percepteurs.boosts_actifs` (non = valeurs fixes), `percepteurs.boost_pods`, `…_prospection`,
  `…_sagesse`, `…_nombre` (« niveau:valeur, … »).
- **XP** : `percepteurs.part_xp_pourcent` = **5** (Dofus 2.x). Le percepteur de la sous-zone prend 5 % de l'XP que le
  joueur donne à sa guilde (sa guilde reçoit le reste) et la garde multipliée par sa sagesse (+1 %/point) ; elle va
  à la guilde du percepteur à la récolte (`CollectePercepteurs.PrendreXp`, appelé par `ServiceXpGuilde.Donner`).
- **Onglet Percepteurs** de la fenêtre de guilde, par le mod (`AstresangFix\Astresang\OngletPercepteurs.cs`) : le client
  3.6.10.11 n'a plus d'onglet Percepteurs (onglets : Membres, Missions, Raids, Journal, Maisons, Annuaire) ; le mod
  pose un bouton « Percepteurs » au bout de la rangée, qui ouvre un panneau par-dessus le contenu : résumé, une
  ligne par percepteur (zone [x,y], objets, pods, kamas, XP, état) et « Défendre » sur celui qui est attaqué. Données :
  `GET /astresang/percepteurs/vue.json`, `POST /astresang/percepteurs/defendre?id=N` (HAAPI, clé du compte ;
  `Percepteurs\VuePercepteurs.cs`). Textes `vue_…` de `datos\textes_percepteurs.json`. Vu en jeu le 26/11/2026.
- **Fenêtre de récolte** : le genre reste **16** (banque). Essais en jeu (`.percepteurmj fenetre N`, 26/11/2026) :
  18 ouvre le module du prisme d'alliance (`PrismModuleUi`, exception chez le client), 17 la poubelle, 19 un coffre
  sans nom, 13 une exception, 5 à 8, 15, 20, 21 rien. La fenêtre propre du percepteur (`TaxCollectorBehavior`,
  comportement 3 de `eqt.bbni`) passe par un autre message que `kci` : à trouver.

## Lot D1b-221b : essais au bot (nuit du 1/12/2026)

- **Fenêtre de récolte** : tous les genres réseau restants essayés avec le jeu (`.percepteurmj fenetre N`, relevé des
  fenêtres ouvertes par le mod) : **0, 1, 2, 3, 9, 10, 11, 12, 14 n'ouvrent rien**, **4 ouvre `Storage`** (stockage
  sans titre), **16 ouvre `Bank`** ; aucune exception. Avec les essais du 26/11, tous les genres de `kci` sont faits :
  la fenêtre propre du percepteur (`TaxCollectorBehavior`) n'est atteinte par **aucun** `kci`. Le défaut reste **16**.
  Table de conversion des genres : `gjp.bkme` (réseau 14→18 … 22→28 ; les genres du jeu 13-17, 24 et 25 jamais
  atteints). Suite possible : trouver le message qui crée la vue du percepteur (autre que `kci`), par REA.
- **XP dans la sous-zone** : prouvé. Percepteur posé en Pâturages (sous-zone 445), deux combats sur deux cartes de la
  sous-zone, joueur à 50 % de don (`.xpguilde 50`) : 27 + 30 XP pris (5 %), 57 XP versés à la guilde à la récolte.
  Sans don à la guilde (0 %, valeur de départ), le percepteur ne prend aucune XP : voulu (Dofus 2.x).
- **« Défendre »** : prouvé sur une vraie attaque. Une 2e guilde (2e bot, niveau 200) attaque ; le panneau montre
  « ATTAQUÉ : 40 s pour venir le défendre » et le bouton ; clic → `[Percepteurs] … défend le percepteur 16 (1/4)`,
  puis « Combat #… : 1 attaquant(s) contre le percepteur et 1 défenseur(s) ».
- Bouton de la guilde dans le jeu 3.6 : `BannerMenu/ctr_moreBtn/gd_additionalBtns/btn_guild` (après
  `btn_bannerBtnsPlus`).
- **Pourquoi aucun `kci` n'ouvre la fenêtre du percepteur** (REA, nuit du 1/12 ; notes de travail
  non fournies) : le `kci` est lu par `emr.ztb`/`emr.nnd`, qui ne regardent que
  le champ 3 (`gjp.bkme` → genre du jeu) ; l'abonné `fwy.bivq` n'ouvre une fenêtre que pour les genres du jeu 4, 20,
  21, 22, 23 et 28, et `fwy.bdnt` n'ouvre que des variantes de `BankUi` (fenêtres 0x19 à 0x1C ; la banque prend le
  comportement 15, le coffre de guilde 21). Le comportement « percepteur » (`TaxCollectorBehavior` = 3,
  `TaxCollectorModifyBehavior` = 4 de l'énumération `dxi`, fabrique `eqt.bbni`) n'est demandé par aucun de ces
  chemins. Dans le client 3.6, le menu du percepteur a « Récolter » (`TaxCollectorMenuMaker.OnCollectTaxCollectorClick`,
  action `cyq`), « Parler », « Consulter », « Modifier », « Attaquer », et une fenêtre de résumé
  `CollectedTaxCollectorUI`. Piste suivante : quel message du serveur ouvre `CollectedTaxCollectorUI` ou demande le
  comportement 3, et quel message part de « Récolter » (le jeu l'envoie-t-il au serveur ?).
