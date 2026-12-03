# Les commandes d'Astresang

Les commandes du jeu (`.niveau 200`, `.objet 10784 1`…) et la console du panel qui lance les mêmes
depuis le web. Écrit par l'étape DP-13, complété par DP-13b (agir sur place). Cette page est la documentation technique « ajouter une
commande » du cahier (5.4) : le panel n'a pas d'écran pour ça.

## En bref

- **Une seule liste** : `Astresang.Server/Handlers/CommandHandler.Catalogue.cs` (`CommandHandler.Catalogue`).
  Elle dit, pour chaque commande, son nom affiché (français), son nom interne, ses autres noms, sa
  catégorie, sa syntaxe, ce qu'elle fait et si la console du panel peut la lancer.
- **Le droit** de chaque commande est dans `Admin/Droits/RegistreCommandes.cs` (DP-10), qui fait foi.
  Une commande oubliée là demande `console.diagnostic` : l'oubli ferme, il n'ouvre pas.
- **Tous les noms marchent**, en jeu comme dans la console : le nom français, le nom d'origine
  (espagnol ou anglais) et les autres alias. Le serveur les ramène au nom interne avant tout le
  reste (`CommandHandler.Canonique`). Les mots après `.guilde` et `.raid` se traduisent aussi
  (`.guilde quitter` = `.gremio salir`).
- Un test (`Astresang.Tests/Admin/ConsoleTests.cs`) vérifie que cette page cite chaque commande
  et chaque autre nom, que chaque commande a son droit au registre, qu'aucun nom ne mène à deux
  commandes, et que les noms de `datos/identite/textes.json` › `alias_de_commandes` sont acceptés.

## Le catalogue

Colonne « Console » : oui = la console du panel peut la lancer sur un joueur connecté.

### Progression

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.niveau` | `.level` | `.niveau <niveau>` | progression.modifier | oui | Met le personnage à ce niveau ; expérience, points et sorts suivent (les caractéristiques repartent de zéro). Au-delà du niveau maximum (réglage `niveau.maximum`, borné par la table du client), refus expliqué (D1b-211). Le réglage part à 1889 : les niveaux Oméga (au-delà de 200) sont ouverts, sans capital ni vie en plus, avec +5 pods et +1 place à l'HDV par niveau Oméga (D1b-216). |
| `.carac` | `.caracteristique`, `.stat` | `.carac <caractéristique> <valeur>` | progression.modifier | oui | Met une caractéristique répartie à cette valeur (ex. `.carac vitalité 500`), sans toucher au capital ; sans rien, la liste. Noms français et d'origine dans `datos/textes_commandes_staff.json` (D1b-211). |
| `.capital` | `.points` | `.capital [nombre]` | progression.modifier | oui | Sans nombre : capital restant remis au juste compte du niveau ; avec un nombre : donne (ou retire) autant de points de capital (D1b-211). |
| `.classe` | `.changerclasse`, `.breed`, `.clase` | `.classe <n° ou nom de la classe>` | progression.modifier | oui | Change la classe de son personnage en une transaction : sorts et barre de la nouvelle classe, capital rendu (caractéristiques réparties à zéro, parchemins gardés), tête et couleurs par défaut, objets réservés à une autre classe remis au sac. Hors combat. Textes dans `datos/textes_changement_classe.json` (D1b-295). |
| `.metier` | `.oficio`, `.métier` | `.metier <n° du métier> <niveau>`, `.metier tous <niveau>` | progression.modifier | oui | Un métier, ou tous, à ce niveau. |
| `.metiers` | `.oficios`, `.métiers` | `.metiers [niveau]` | progression.modifier | oui | Tous les métiers à ce niveau (200 sans rien). |
| `.recette` | `.receta` | `.recette <n° de l'objet> [fois]` | progression.modifier | oui | Les ingrédients de la recette dans l'inventaire. |
| `.reve` | `.sueno`, `.sueño`, `.dream`, `.rêve` | `.reve [rangée]` | progression.modifier | non | Mène le Songe en cours jusqu'à une salle. |
| `.soigner` | `.heal` | `.soigner` | soins.hors_combat | oui | Rend toute sa vie au personnage, hors combat (DP-13b). |

### Objets et monnaie

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.kamas` | — | `.kamas <quantité>` | monnaies.donner (petite somme) ou monnaies.grosse_somme | oui | Ajoute des kamas ; un nombre négatif en retire (toujours une grosse somme). |
| `.objet` | `.item` | `.objet <n°> [quantité]` | objets.donner_courant (objet de la liste des courants, petite quantité) ou objets.donner_rare | oui | Donne un objet. |
| `.panoplie` | `.itemset` | `.panoplie <n° de panoplie>` | objets.donner_rare | oui | Donne toute une panoplie. |
| `.forgedieu` | `.forjadios`, `.forgegod` | `.forgedieu on`, `.forgedieu off` | objets.modifier | non | Forge sans échec ni limite, pour la session. |
| `.boutique` | `.shop` | `.boutique` | objets.donner_courant (libre sur une carte de boutique) | non | La boutique d'essai. |

### Déplacements, apparence

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.teleport` | `.tp` | `.teleport [x,y]`, `.teleport <n° de carte>` | deplacements.soi ; sur un autre joueur depuis la console : deplacements.joueur | oui | Téléporte. |
| `.relative` | — | `.relative` | comme `.teleport` | oui | La carte suivante aux mêmes coordonnées. |
| `.rejoindre` | `.goto` | `.rejoindre <joueur>` | deplacements.soi | non | Va sur la carte et la case d'un joueur connecté (DP-13b). |
| `.amener` | `.bring` | `.amener <joueur>` | deplacements.joueur | non | Amène un joueur connecté à côté de soi (pas en combat). |
| `.case` | `.cellule`, `.gocell` | `.case <n° de case>` | deplacements.soi | non | Une autre case de la carte (la plus proche où l'on marche). |
| `.incarnam` | `.depart` | `.incarnam` | deplacements.soi ; sur un autre joueur depuis la console : deplacements.joueur | oui | Incarnam, le point de départ. |
| `.retour` | `.back` | `.retour` | deplacements.soi | non | Revient d'où l'on est parti au dernier déplacement de staff (`.teleport`, `.rejoindre`, `.case`, `.lieu`, `.incarnam`) ; oublié au redémarrage. |
| `.lieu` | `.lieux`, `.favori` | `.lieu [nom]`, `.lieu noter <nom>`, `.lieu oublier <nom>` | deplacements.soi | non | Les lieux favoris de chaque membre du staff (par compte, table `LieuxFavorisStaff` de world.db). |
| `.taille` | `.size` | `.taille <n>` | apparence.modifier | oui | La taille du personnage (100 = normale). |
| `.ailes` | `.wings` | `.ailes [montrer\|cacher]`, `.wings [show\|hide]` | libre | non | Consulte le niveau, le rang, le grade et l’honneur, ou change l’état des ailes hors combat. Replier les ailes peut coûter de l’honneur. L’interrupteur « JcJ » de la fiche d’alignement du jeu fait la même chose (D1b-245, message `hnu`) ; la commande reste en secours. |
| `.ligue` | `.league`, `.cote` | `.ligue` | libre | non | La fiche de classement du Kolizéum pour la saison en cours : cote, ligue, rang, victoires, défaites et meilleure cote de chaque mode joué (D1b-278, table `ArenaRatings` de world.db). |
| `.finsaison` | `.endseason` | `.finsaison` | progression.modifier | oui | Clôt la saison du Kolizéum en cours (fin de saison forcée) : chaque personnage qui l'a jouée reçoit au sac des Kolizetons selon la ligue de sa meilleure cote, et l'ornement de cette ligue ; une nouvelle saison commence (D1b-279, tables `ArenaSeasons` et `ArenaSeasonRewards`). |

### Sur place : monstres et PNJ (DP-13b)

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.monstre` | `.mob` | `.monstre <n° du monstre> [nombre 1-8] [grade 1-6]` | monstres.poser | non | Pose un groupe sur sa case. Il ne revient pas une fois battu et disparaît au redémarrage. |
| `.vider` | `.vidercarte` | `.vider` | monstres.repeupler | non | Retire les groupes de la carte ; elle reste vide jusqu'à `.repeupler` ou au redémarrage. |
| `.repeupler` | `.repop` | `.repeupler` | monstres.repeupler | non | Les groupes d'avant le `.vider`, sinon des groupes neufs de la zone (ou la salle du donjon). |
| `.pnj` | `.npc` | `.pnj [liste]`, `poser <n°> [orientation]`, `retirer <rang>`, `deplacer <rang>`, `tourner <rang> <0-7>` | pnj.modifier | non | Les PNJ de la carte, **pour de bon** (voir plus bas). |
| `.carte` | `.mapinfo` | `.carte` | cartes.consulter | oui | N° de carte, coordonnées, sous-zone, case, groupes, PNJ, joueurs présents. |
| `.chercher` | `.cherche` | `.chercher objet \| monstre \| pnj <mots>` | cartes.consulter | oui | Le numéro d'un objet, d'un monstre ou d'un PNJ par son nom (sans accents ni majuscules, 20 au plus). |

**Les PNJ posés par le staff durent.** `.pnj poser`, `retirer`, `deplacer` et `tourner` écrivent
`content/npcs/poses-mj.json` (par le serveur en marche, ignoré par git : ce sont les gestes de *ce*
serveur). Une ligne par geste : `carte`, `pnj`, `case` (ce qui désigne un PNJ), `orientation`, ou
`retire: true` pour enlever un PNJ du jeu de base, avec `par` (qui) et `le` (quand). Le fichier est
relu à chaque démarrage, **après** toutes les autres couches (`datos/npc_spawns_derived.json`,
`datos/npcs_reales.json`, `content/npcs/spawns.json`) : le dernier mot est au staff. Déplacer = un
retrait et une pose. Se corrige à la main serveur éteint. Un PNJ du jeu de base tourné, déplacé puis
remis, ou reposé à sa case reste celui du jeu (sa place d'origine le dit) : le retirer ensuite écrit
`retire`, sinon il reviendrait au démarrage (corrigé le 08/11/2026 après un essai en jeu).

**Les monstres, eux, ne durent pas** : un groupe posé, une carte vidée ou repeuplée reviennent à la
normale au redémarrage (un événement n'a rien à faire là le lendemain). Ce qui doit durer s'écrit dans
`content/monsters` (groupes écrits à la main).

### Quêtes (DP-13b)

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.quete` | `.quête`, `.quest` | `.quete [n°]`, `.quete donner <n°>`, `.quete finir <n°>`, `.quete zero <n°>` | quetes.modifier | oui | Sans rien : les quêtes en cours ; un n° : où elle en est ; `donner` la commence ; `finir` valide l'étape en cours (gains compris) ; `zero` l'efface du journal (elle peut être reprise). |
| `.almanax-essai` | — | `.almanax-essai <jour du calendrier>`, `.almanax-essai vrai` | quetes.modifier | oui | Essais (D1b-235) : l'offrande d'un autre jour du calendrier se prend chez Théodoran Ax, pour tout le serveur, jusqu'à `vrai` ou au redémarrage (en mémoire seulement). Sert au bot à jouer chaque offrande. |

### Combats

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.gagner` | — | `.gagner [joueur \| n°] [bleu \| rouge]` | combats.gagner | oui | Le combat se gagne, gains normaux. Depuis la console : le combat du joueur choisi. |
| `.annuler` | — | `.annuler [joueur \| n°]` | combats.annuler | oui | Le combat s'annule, ni gagnant ni gain. |
| `.observer` | — | `.observer <joueur \| n°>`, `.observer fin` | combats.observer | non | Regarder un combat (il faut être en jeu). |
| `.garder` | — | `.garder` | combats.observer | non | Garde le journal du combat en cours sans limite. |
| `.combats` | `.combat` | `.combats [n° \| purge]` | combats.observer (purge : serveur.regler) | non | Les derniers combats notés. |

### Serveur

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.reglage` | `.reglages`, `.réglage`, `.réglages` | `.reglage [clé] [valeur]` | serveur.regler | non (page des réglages du panel) | Lire ou changer un réglage. |
| `.redemarrage` | `.redémarrage`, `.reboot` | `.redemarrage <minutes>`, `.redemarrage annuler` | serveur.piloter | **jamais** (bouton du tableau de bord) | Annonce ou annule un redémarrage. |
| `.evenement` | `.event` | `.evenement`, `.evenement ouvrir <clé>`, `.evenement fermer <clé>`, `.evenement auto <clé>` | evenements.gerer | non | Les événements du jeu (D1b-272, `datos/evenements_du_jeu.json` : vulkania, osavora_naissance, osavora_chasse, osavora_repos) : sans rien, l'état de chacun ; ouvrir ou fermer force l'état (réglage `evenements.jeu.forces`), annonce en jeu et ramène au port les joueurs d'une zone fermée tout de suite ; auto le rend à son calendrier. Journal : `[Événements] Vulkania commence (forcé par le staff).` Les critères `WE` et `Sc` des quêtes suivent cet état. |
| `.anomalie` | `.anomalies` | `.anomalie`, `.anomalie avancer <minutes>`, `.anomalie auto`, `.anomalie toutes`, `.anomalie elixir <0-3>` | evenements.gerer | non | Les anomalies temporelles (D1b-274) : sans rien, celles ouvertes par la rotation et leur reste ; avancer décale l'heure des anomalies (réglage `anomalies.decalage_minutes`, essais) et fait tout de suite un tour de rotation (journal `[Anomalies] Ouverte : …`, message `lzi` à tous) ; auto la remet à l'heure et remet la rotation ; toutes ouvre les 16 (réglage `anomalies.rotation` à false) ; elixir pose le palier d'élixir uchronique du personnage (conditions `HA`/`HS` du butin), en attendant les altérations. |
| `.invisible` | `.invi` | `.invisible [oui \| non]` | staff.invisible | non | Staff : se rendre invisible des joueurs (le staff le voit encore) ; la marque [MJ] reste quand il parle ; sans mot : bascule (DP-20, `docs/staff-en-jeu.md`). |
| `.bloquermp` | `.mpbloques` | `.bloquermp [oui \| non]` | staff.bloquer_mp | non | Staff : refuser les messages privés, sauf de qui il vient d'écrire (30 min) ; sans mot : bascule (DP-20). |
| `.essai` | `.modeessai`, `.prueba`, `.testmode` | `.essai [oui \| non]` | combats.gagner | non | Staff, copies d'essai seulement (réglage `essai.ouvert`, coupé par défaut, refusé en production) : son personnage entre en combat avec `essai.pv` PV (100 000) et `essai.degats_pourcent` % de ses dégâts (1 %), jusqu'à `.essai non` ou la sortie du monde ; sans mot : bascule. Pour que le bot testeur voie les mécaniques des boss (D1a-83). Réglage `essai.critique_force` (coupé par défaut, refusé en production, D1a-87) : tous les sorts du personnage en mode essai sortent en coup critique (journal `[Staff] Mode essai : coup critique forcé pour le sort …`). |
| `.fairelancer` | `.imposersort`, `.hacerlanzar`, `.forcecast` | `.fairelancer <monstre> <sort> [cible \| moi]` | combats.gagner | non | Staff, copies d'essai seulement (même réglage `essai.ouvert` que `.essai`) : le monstre de son combat (numéro de combattant, ex. -1, ou de monstre, ex. 670) lance **au début de son prochain tour** ce sort de **sa propre liste**, à son grade, par le même lancer que l'IA, sur la cible dite (numéro de combattant, `moi`) ou celle que choisirait l'IA ; puis il joue son tour normal. Refusé hors staff, réglage coupé ou sort hors de sa liste. Journal : `[Staff] Sort imposé : <monstre> lance <sort> …`. Pour que le bot prouve l'effet d'une mécanique que l'IA ne lance pas (D1a-84). |
| `.placer` | `.placercombattant`, `.colocar`, `.putfighter` | `.placer <combattant \| moi> <case>` | combats.gagner | non | Staff, copies d'essai seulement (même réglage `essai.ouvert` que `.essai`), **pendant son propre tour** : pose un combattant de son combat (numéro de combattant, ex. -1, de monstre, ex. 2477, ou `moi`) sur une case de la carte de combat, comme une téléportation (jwe 4), sans rien déclencher (ni piège, ni glyphe, ni réaction). Refusé hors staff, réglage coupé, hors de son tour, case hors carte (0 à 559), non marchable en combat ou déjà prise, combattant porté ou qui porte. Journal : `[Staff] Placement : <combattant> … passe de la case X à la case Y`. Pour que le bot prépare une situation précise (D1a-86). |

### Pour tous les joueurs, essais

| Commande | Autres noms | Syntaxe | Droit | Console | Ce qu'elle fait |
|---|---|---|---|---|---|
| `.guilde` | `.gremio` | `.guilde créer <nom>`, `inviter`, `exclure`, `rang`, `quitter`, `postuler` | aucun | non | Sa guilde. |
| `.raid` | — | `.raid`, `acheter`, `lancer`, `entrer`, `sortir`, `fin`, `classement` | aucun | non | Les raids de guilde. |
| `.tutoriel` | `.tuto` | `.tutoriel [passer \| faire]` | aucun | non | Le tutoriel du départ (D1b-217) : `passer` le quitte pour Incarnam (panoplie de l'intrépide et trousseau, une seule fois) ; `faire` le continue. Refusé en combat. |
| `.taux` | `.tasas`, `.rates` | `.taux [niveau]` | aucun | non | Le vrai total de chaque gain. |
| `.motif` | `.restrictions` | `.motif` | aucun | non | Ce qui bloque son compte (échange, HDV, chat), pour combien de temps encore, avec le motif du staff (D1b-02, au registre des commandes). |
| `.signaler` | `.report` | `.signaler <personnage> <raison>` | aucun | non | Signale un joueur à l'équipe ; les derniers messages du chat des deux comptes sont joints ; 3 par 24 h (DP-22, `docs/signalements.md`). |
| `.bug` | `.bogue`, `.signalerbug`, `.reportbug`, `.bugreport` | `.bug <ce qui ne va pas>` | aucun | non | Signale un bug à l'équipe en une ligne : le serveur joint compte, personnage, niveau, carte et coordonnées, case, combat en cours et heure, et l'envoie au panel comme un bug complet « À traiter » (D1b-243). Sans texte : dit comment faire (et la touche du mod, `bugs_jeu.touche`, qui joint une capture). Même interrupteur et même limite par heure que la touche (`bugs_jeu.actif`, `bugs_jeu.par_heure`). |
| `.paquets` | `.packets` | `.paquets [nombre]` | console.diagnostic | non | Ce que le client envoie et que le serveur ne traite pas. |
| `.coffre` | `.cofre`, `.chest` | `.coffre [1-4 \| journal \| ressources]` | aucun | non | Le coffre de sa guilde : l'ouvrir sur un onglet (selon les droits de son rang), les derniers dépôts et retraits, les ressources de la guilde (D1b-17, `docs/coffre-guilde.md`). |
| `.maison` | `.casa`, `.house` | `.maison [guilde \| seul]` | aucun | non | Ses maisons (prix de vente, code, partage) ; dans sa maison : la partager avec sa guilde (entrer sans code et coffre) ou arrêter (D1b-37, `docs/maisons.md`). |
| `.percepteur` | `.perco` | `.percepteur [poser \| recolter \| attaquer \| defendre \| liste]` | aucun | non | Les percepteurs : poser (potion de percepteur du sac), récolter celui de sa carte, la liste avec ce qu'ils portent (D1b-18) ; attaquer celui de la carte (comme « Attaquer » dans son menu), défendre celui de sa guilde qui est attaqué (D1b-19, `docs/percepteurs.md`). |
| `.xpguilde` | `.guildxp` | `.xpguilde [pourcentage]` | aucun | non | La part de son XP de combat donnée à sa guilde (0 à 90 %, retirée de ce qu'on gagne) ; sans nombre : la part choisie, le niveau et l'XP de la guilde (D1b-33, `docs/xp-guilde.md`). |
| `.missions` | `.guildmissions` | `.missions [relancer <place> \| palier <1-5> \| rangs 1,2,3 \| categories 1,2,5]` | aucun | non | Missions de guilde : sans mot, la réserve de la semaine (palier, jauge, coût de relance, remise du mardi) ; relancer une mission (droit de rang « Gérer les missions », kamas de guilde), palier de la semaine suivante (« Gérer le palier d'activité »), rangs et catégories cochés (D1b-280, `docs/missions-guilde.md`). |
| `.missionsessai` | `.guildmissionstest` | `.missionsessai [avancer <jours> \| remettre \| points <n> \| mission <place> <n°>]` | evenements.gerer | non | Staff : avancer l'horloge des missions de guilde pour essayer la remise à zéro du mardi ; `remettre` = heure réelle (D1b-280) ; `points` = points d'activité pour sa guilde (jalons et XP compris), `mission` = poser une mission à une place de la réserve (D1b-281). |
| `.forge` | `.fm` | `.forge [reliquat oui\|non \| arret oui\|non \| stabilisant \| stabiliser \| orbe]` | aucun | non | La forge lisible, à une table de forgemagie (D1b-25, en attendant l'affichage dans la fenêtre, D1b-26) : sans mot, les chances de chaque rune, la ligne qui baissera si elle rate, le reliquat et la chaleur de l'objet posé ; `reliquat non` garde le reliquat pour une exo ; `stabilisant` en fabrique un (niveau 100 du métier, recette réglable `forge.stabilisant_recette`) ; `stabiliser` et `orbe` posent un stabilisant ou un orbe régénératif du sac sur l'objet. |
| `.percepteurmj` | `.percomj` | `.percepteurmj [poser \| retirer \| fenetre <genre> \| tout]` | pnj.modifier | non | Staff : poser sans potion ni rang, retirer celui de la carte, essayer un type de fenêtre de récolte, la liste de tous (D1b-18). |
| `.xpfamilier` | `.petxp` | `.xpfamilier [pourcentage]` | aucun | non | La part de son XP de combat donnée au familier porté (0 à 90 %, retirée de ce qu'on gagne) ; sans nombre : la part choisie, le niveau et l'XP du familier (D1b-10, `docs/xp-familiers.md`). |
| `.familiermj` | — | `.familiermj <niveau>` | familiers.modifier | non | Staff : met le familier porté au niveau donné (0 à 100), bonus recalculés (D1b-10). |
| `.monture` | `.mount` | `.monture [monter \| descendre]` | aucun | non | Sa monture : niveau, XP, monté ou à pied, part d'XP ; monter ou descendre, comme le Sifflet (effet 949) (D1b-291, `docs/montures.md`). |
| `.xpmonture` | `.mountxp` | `.xpmonture [pourcentage]` | aucun | non | La part de son XP de combat donnée à la monture portée (0 à 90 %, retirée de ce qu'on gagne) (D1b-291). |
| `.etable` | `.stable` | `.etable [deposer <uid> \| retirer <n°>]` | aucun | non | L'étable (table `Rides`) : la liste ; déposer un certificat de l'ancien élevage ou une monture du sac ; retirer une monture en objet à son niveau (D1b-291). |
| `.enclos` | `.paddock` | `.enclos [n°]` | aucun | non | Un enclos (1 à 6) : ses six jauges, les actives (*), ses montures avec sérénité, endurance, maturité, amour (D1b-293). |
| `.accoupler` | `.reproduire` | `.accoupler [simuler] <n°> <n°> [g<génération> \| m<modèle>]` | aucun | non | Accoupler deux montures de l'élevage (mâle et femelle féconds, non séniles, même famille) : les petits naissent à l'étable avec leurs parents ; « simuler » montre seulement les chances ; sans argument, les compteurs de naissances (D1b-294). |
| `.monturemj` | — | `.monturemj <niveau>` | familiers.modifier | non | Staff : met la monture portée au niveau donné (1 à 200), bonus recalculés (D1b-291). |
| `.alteration` | `.alter` | `.alteration [liste \| voir <id> \| donner <id> [<n> minutes\|combats\|victoires\|defaites \| permanente] \| retirer <id>]` | progression.modifier | non | Staff : les altérations de son personnage (D1b-286, `docs/alterations.md`) : la liste et ce qui reste, une fiche du catalogue du client, en donner une (durée du client ou celle donnée ; le plafond de la catégorie fait partir la plus ancienne), en retirer une. |
| `.recherche` | `.rdd` | `.recherche [<donjons> [duo\|equipe] \| oui \| non \| quitter \| liste]` | aucun | non | La recherche de donjon (D1b-21, `docs/recherche-donjon.md`) : s'inscrire pour 1 à 10 donjons (le chef inscrit son groupe), accepter ou refuser le groupe trouvé (60 s, un refus bloque 10 min), quitter la file ; sans mot : où on en est. |
| `.venir` | — | `.venir [oui \| non]` | aucun | non | Répondre au membre du groupe qui propose de te faire venir devant l'entrée d'un donjon (60 s pour accepter). |
| `.etoiles` | `.stars`, `.estrellas` | `.etoiles` | aucun | non | Les groupes de monstres de la carte et leurs étoiles (D1b-35, `docs/etoiles-groupes.md`) : +2 % d'XP et de butin par heure sans combat, une étoile tous les 20 %, 10 étoiles (+200 %) au plus. |
| `.almanax` | `.almanach` | `.almanax` | aucun | non | L'Almanax du jour (D1b-36, `docs/almanax.md`) : son bonus (texte du client), ce que le serveur en applique (XP, butin, XP des métiers), l'offrande à apporter à Théodoran Ax et si elle est faite aujourd'hui. |
| `.emballer` | `.envolver`, `.wrap` | `.emballer <n° de l'objet> <n° du papier> [quantité] [etiquette]` | aucun | non | Emballe un objet du sac dans un papier cadeau (D1b-306) : le cadeau du papier arrive (« Emballé par »), `etiquette` colle l'étiquette écrite (« Pour : … ») ; le cadeau s'ouvre d'un double clic et rend l'objet. Remplace l'atelier d'emballage (compétence 209), absent du monde 3.6. |
| `.avis` | `.wanted`, `.aviso` | `.avis [liste [page] \| prendre <n°>]` | aucun | non | Les avis de recherche (D1b-38, `docs/avis-recherche.md`) : sans mot, ses avis en cours et si le recherché est dans sa zone ; `liste` : les avis qu'on peut prendre (niveau, conditions de la quête) ; `prendre <n°>` : prendre un avis (la quête « On recherche X »). |
| `.emoteessai` | — | `.emoteessai <code> <champ:valeur,…>` | serveur.piloter | non | Essai : envoie à toute la carte un message forgé (`p` son personnage, `c` son compte, `t` l'heure, `s6:texte` un texte, `r2:1|2` une liste) ; a servi à trouver le message qui fait jouer une attitude (D1b-32, `docs/attitudes.md`). |

## La console du panel

Rubrique « Monde et événements » › Console (`/r/monde` du panel). Route du serveur :
`GET` et `POST /admin/v1/console` (détail dans `api-admin.md`).

1. **Choisir le joueur** (connecté : la console agit sur sa session, comme s'il tapait la commande).
   Hors ligne, c'est la fiche du personnage qui agit (DP-12).
2. **Taper la commande**, avec n'importe lequel de ses noms. Gros chiffres en raccourci :
   `10k` = 10 000, `1m` = 1 000 000, `2,5m` = 2 500 000. Flèches ↑ ↓ : les dernières commandes.
3. **Deux portes** : le droit `console.executer`, puis le droit du geste (celui de la commande). Le
   droit de la console ne remplace jamais celui du geste. Puis, comme tout geste du panel : rang de
   la cible (on n'agit que sur un rang plus bas), 2FA redemandée pour un geste très grave, deuxième
   membre du staff pour un geste à double validation (la demande part dans « À valider » ; validée,
   elle repart seule).
4. **Journal** : chaque commande est notée au journal du staff **avant** d'être faite, origine
   `console` ; l'onglet « Gestes des MJ » des Journaux montre ensemble les commandes tapées en jeu
   (origine `jeu`) et celles de la console. Un don (kamas, objet, panoplie) à un autre joueur passe
   par les alertes de don (seuil, compte lié).
5. **La réponse** du serveur s'affiche dans la console, pas dans le chat du joueur. L'historique de
   la console (50 dernières lignes de chaque membre du staff) vit en mémoire ; le journal du staff
   garde tout.

Refusé par la console : une commande inconnue, une commande « en jeu seulement », le redémarrage
(et l'arrêt) du serveur, un joueur absent, un joueur en combat (sauf `.gagner` et `.annuler`).

## Ajouter une commande

1. **Le code** : une méthode `…Async(stream, rest, channel, accountId)` dans `CommandHandler.cs`
   (ou un module à part, comme `FightStaff` ou `Reglages/CommandesReglages.cs`), son texte d'usage
   dans `Handlers/CommandTexts.cs` (clé `usage.…`, en espagnol, anglais et français), et sa ligne
   dans le dictionnaire `Uso` et le `switch` de `TryHandleAsync`.
2. **Le droit** : une ligne dans `Admin/Droits/RegistreCommandes.cs` (null = ouverte à tous). Un
   droit qui n'existe pas encore s'ajoute d'abord à la matrice (`Admin/Droits/MatriceDepart.cs`).
3. **Le catalogue** : une entrée dans `CommandHandler.Catalogue` (nom français d'abord, autres noms,
   catégorie, syntaxe, description, `Console` oui ou non).
4. **La console** : si `Console` est oui, ajouter le cas au `switch` d'`EjecutarAsync`
   (`CommandHandler.Console.cs`), sans la porte des droits (l'API l'a déjà passée).
5. **Cette page** : une ligne dans le bon tableau. `dotnet test` dit ce qui manque.

**Plus simple depuis D1b-02 : le registre des commandes.** Une classe `IDeclareCommandes` dans le
fichier de son module (exemple : `Astresang/Commun/ReglagesCommun.cs`, `.motif`) rend des
`CommandeDeclaree(fiche du catalogue, droit, traitement)`. Le serveur la trouve tout seul :
`CommandHandler` l'aiguille en un appel, `RegistreCommandes.Droit` lit son droit (null = ouverte à
tous), et le catalogue (panel, console, cette page) la montre. Restent à faire à la main : son
texte d'usage si besoin, et sa ligne dans cette page. Depuis DP-13b, la console du panel lance aussi
une commande du registre dont la fiche dit `Console` oui : elle tourne sur la session du joueur choisi
et ses réponses (`ContexteCommande.Repondre`) vont au panel. Exemples : `Handlers/CommandesSurPlace.cs`,
`Handlers/CommandesLieux.cs`, `Handlers/CommandesQuetes.cs`.
