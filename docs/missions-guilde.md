# Missions de guilde : réserve et semaine (étape D1b-280)

Code : `Astresang.Server/Astresang/MissionsGuilde/`. Tests : `Astresang.Tests/MissionsGuilde/`.
Données : `datos/missions_guilde.json` (tables `GuildMission*` du client 3.6.10.11 : 464 missions, 496 objectifs,
5 paliers, 20 jalons, 5 rangs, 11 grades, 6 supercatégories), fabriqué par
`developpement/D1b-280-…/essais/scripts/faire_datos.py`. Textes : `datos/textes_missions_guilde.json`.

## La règle (officiel Dofus 3, guide des guildes)

- Chaque semaine, chaque guilde a une **réserve de 12 missions**, tirées parmi les **rangs** (1 à 5 : niveaux 30-80,
  81-130, 131-180, 181-200, 200+) et les **catégories** cochés (1 Donjon, 2 Régulation, 3 Anomalie, 4 Songes infinis,
  5 Contrats de guilde) : au moins 2 rangs et 3 catégories. Le tirage tourne sur les rangs cochés (équilibre), puis
  prend une catégorie au hasard parmi celles qui ont encore une mission libre. Même guilde + même semaine = même tirage.
- Avant tout choix, une guilde a tous les rangs et toutes les catégories (choix fait seul). Le **premier choix**
  retire la réserve tout de suite (si rien n'est fait ni relancé) ; les suivants valent la semaine d'après.
- **Palier d'activité** (1 à 5) : choisi pour la semaine suivante (droit « Gérer le palier d'activité », 40).
  Il fixe la jauge (25 000 à 500 000 points), les jalons et le coût de relance.
- **Relance** d'une place (droit « Gérer les missions », 39 ; le meneur a tout) : même rang, même catégorie, payée en
  kamas de guilde selon le palier (50, 150, 250, 500, 750). Une mission relancée ne revient ni cette semaine ni la
  suivante. Une mission faite se relance aussi.
- **Remise à zéro le mardi à 7 h** (heure du serveur) : nouvelle réserve, palier choisi appliqué, jauge et relances à 0.
  Le module vérifie chaque minute ; une guilde qui n'a pas été vue s'ouvre aussi à la première demande.
- Les missions « Événements » (supercatégorie 6) ne sont pas tirées : elles s'ajouteront aux 12 quand un événement
  tourne (lot M4, après E1).

## Base (world.db, tables créées par le module)

`GuildeMissionsChoix (Guilde, Rangs, Categories, Palier, PalierSuivant, Choisi)` ·
`GuildeMissionsSemaine (Guilde, Semaine, Palier, Points, Relances)` (Semaine = date du mardi) ·
`GuildeMissionsReserve (Guilde, Semaine, Place, Mission, Faite)` · `GuildeMissionsRelancees (Guilde, Semaine, Mission)`.

## Réglages (module « Guilde : missions »)

`missions_guilde.actif` (oui), `.taille_reserve` (12), `.mardi_heure` (7), `.rangs_min` (2), `.categories_min` (3),
`.palier_depart` (1), `.relance_payante` (oui), `.categories_tirees` (1,2,3,4,5).

## Commandes

`.missions` (réserve), `.missions relancer <place>`, `.missions palier <1-5>`, `.missions rangs 1,2,3`,
`.missions categories 1,2,5` ; staff : `.missionsessai avancer <jours> | remettre` (horloge des missions décalée,
pour essayer la remise du mardi). Journal : lignes `[Missions] …`.

## Objectifs, jalons et XP de guilde (étape D1b-281)

- **Suivi** (`ObjectifsMissionsGuilde`, abonné à `FightEvents.AlRepartir`) : à la fin d'un combat gagné contre des
  monstres, chaque monstre battu (ni invoqué ni illusion) fait avancer les objectifs de la réserve de la guilde du
  vainqueur ; un combat compte une fois par guilde. Suivis : monstre précis (`EnDonjon` : carte d'un donjon ou salle
  de l'objectif), famille de monstres (avec quantité). Pas encore suivis : objets, quêtes, anomalies, Songes infinis,
  critères `PB=…`, niveau minimum.
- **Mission faite** quand tous ses objectifs sont au bout : `Faite = 1`, ses points d'activité vont à la jauge.
- **Jalons** : chaque jalon du palier que la jauge passe paie une fois par semaine l'XP de guilde du client
  (40 puis 4, 4, 4 au palier 1) × `missions_guilde.multiplicateur_xp` (1), par `MagasinXpGuilde` (niveau recalculé),
  et ses reconnaissances (notées dans `GuildeMissionsJalons`).
- Tables : `GuildeMissionsProgres (Guilde, Semaine, Objectif, Compte)`,
  `GuildeMissionsJalons (Guilde, Semaine, Jalon, Points, Xp, Reconnaissance, Personnage, Quand)`.
- Réglages : `missions_guilde.suivi_objectifs` (oui), `missions_guilde.multiplicateur_xp` (1).
- Staff : `.missionsessai points <n>` (points pour sa guilde, jalons compris), `.missionsessai mission <place> <n°>`.
- Journal : `[Missions] Guilde g : objectif +1 (1/1) de la mission 2 « Cour du Bouftou Royal »…`, `… mission … faite`,
  `… jauge x/y`, `… jalon 1 atteint (palier 1, 5000 points) : +40 XP de guilde …`.

## L'onglet Missions du jeu (étape D1b-281, champs lus par REA)

Fonctions du client lues (Ghidra, une à la fois) : `jk..ctor`, `jk.npd`, `jk.npe`, `iz..ctor`, `ja..ctor`,
`fft.behy` (jei), `fft.behu` (jff), `jn..ctor`, `GuildMissions.UpdateWeeklyInfo`, `SetGaugeStep`, `UpdateMissions`,
`GuildMissionCard.UpdateObjective`.

| Message | Champs |
|---|---|
| `jdx` (une mission) | 1 id (texte : le n° de la mission, renvoyé par `jeq`) · 2 inscrits `jdv` · 3 n° `GuildMissionData` · 4 `jdu` · 5 texte |
| `jdu` (objectif) | 4 n° `GuildMissionObjectiveData` · oneof 1 `jds{1: énum}` / 2 `jdp{1: énum, 2: texte}` / 3 `jdm{1: compte}` (état « en cours ») |
| `jdv` (inscrit) | 8 id du personnage · 2 nom · 3, 5 entiers · 7 énum `lba` · 1, 6 booléens |
| `jei` (réserve, réponse à `jeu`) | 1 `jef{1: jdf}` · `jdf` : 2 missions classiques, 4 missions spéciales (1 énum, 3 entier : non lus) |
| `jff` (semaine) | 2 `jfb{1: jfl}` · 3 vide = pas d'activité · `jfl` : 1 palier, 2 points de la guilde, 3 plafond personnel, 4 activité personnelle, 5 non établi |
| `jgl` (options) | 2 `jgi{1: jgs{1 rangs, 2 catégories}}` ; `jgq` (après `jgg`) : 3 `jgn{1: jgs}` |

Envoi : `jfv` (ouvrir) → `jff` + `jei` poussés, et le joueur est abonné ; `jeu` → `jff` + `jei` en réponse (racine 3) ;
`jgr` → `jgl` ; `jgg` → `jgq` ; après une avancée, une relance ou un jalon : `jff` + `jei` poussés aux membres qui
regardent l'onglet (jusqu'à `jfw`). Prouvé dans le vrai jeu le 30/11/2026 (onglet rempli : palier, jauge, 12 cartes).
Pas encore : `jez` (date de remise, format du texte inconnu), état « faite » d'une carte (oneof `jdp` ?), inscrits.

## Récompenses et missions liées (étape D1b-282)

- **Critères** (`FaitsMissionsGuilde`) : `PB` (sous-zone du donjon ou carte de l'objectif), `Mt`, `HS` (état, ex. élixir uchronique 3385),
  `Sc` (événement ouvert), `Wv` (fin du rêve). Faits suivis : combat (`FightEvents.AlRepartir`), objet obtenu (`ObjetAjoute`,
  quantité, « dans une anomalie »), quête finie (`QuestCompleted`), combat gagné en salle de songe (intensité, palier fini,
  épreuve, fin du rêve), gardien d'anomalie battu.
- **Accroches** (`AccrochesMissionsGuilde`) : `AnomalieDe`, `EtatsDe`, `GardienDAnomalieBattu`, `OuvrirEvenement` / `FermerEvenement`
  (table `GuildeMissionsEvenements`) ; missions d'événement ajoutées à la réserve tant que l'événement est ouvert
  (`GuildeMissionsSpeciales`). D1b-274 (anomalies) et D1b-272 (événements) n'ont qu'à appeler ces accroches.
- **Récompenses** (`RecompensesMissionsGuilde`) : une mission faite donne ses guildatons (objet 32441) aux participants et inscrits
  (plafond 250 par semaine, 24 h dans la guilde avant de gagner), réclamés la semaine suivante (`jfy` ou `.missions recompenses`) ;
  à la remise du mardi, les reconnaissances (32442) des jalons de la semaine vont **une fois** au coffre de guilde (onglet 1).
- **Onglet** : carte faite (état 2), inscrits (`jej`, `jdv`), guildatons du joueur et plafond (`jff`).
- **Compteurs pour les succès** (`CompteursMissionsGuilde`, branchés par D1b-297) : `MissionsFaitesPar(perso)`,
  `MissionsFaitesParSupercategorie(perso)`, `MissionsFaitesGuilde(guilde)`, `JalonsAtteints(guilde)`.
- **Tables** : `GuildeMissionsEvenements`, `GuildeMissionsSpeciales`, `GuildeMissionsParticipants`, `GuildeMissionsInscrits`,
  `GuildeMissionsMembres` (guildatons de la semaine, remis ou non).
- **Réglages** : `.suivi_objectifs`, `.multiplicateur_xp`, `.plafond_guildatons` (250), `.heures_avant_gains` (24),
  `.recompenses_au_coffre` (oui), `.onglet_coffre` (1), `.objet_guildaton` (32441), `.objet_reconnaissance` (32442),
  `.missions_evenements` (oui).
- **Essais du staff** : `.missionsessai anomalie zone <niveau> | etat <n> | gardien | fin`, `.missionsessai songe <intensité> [palier] [final] [épreuve]`,
  `.missionsessai evenement <n°> ouvrir|fermer`. Bot : `outils/bot-testeur/cas/missions-guilde.json` cas 0008 (anomalie),
  0009 (songe), 0010 (reconnaissances au coffre).
- **XP de guilde** : le client 3.6 n'a pas de table d'XP de guilde (207 tables lues) ; l'XP des jalons reste celle du client × réglage.

## Pour la suite

- `jez` (date de remise, format inconnu). Vrai rêve joué en jeu pour une mission de songe (le fait vient de `FaitDeSonge`).
