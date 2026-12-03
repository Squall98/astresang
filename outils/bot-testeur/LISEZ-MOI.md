Bot testeur d'Astresang : joue à la place d'un testeur (se connecte seul, passe des portes, récolte, se bat, fait un donjon, suit un trajet écrit) entre le jeu et une copie du serveur, et laisse un rapport par scénario.

> **Ce fichier est long (84 Ko) : c'est le journal complet du bot.** Pour démarrer, lis d'abord la section « Démarrer » ci-dessous, puis seulement la section utile (`grep -n "^## " LISEZ-MOI.md`).

# Bot testeur (étapes D1a-42, D1a-42b ; fiches de cas et campagne : D1a-55)

- **Créé le :** 28/10/2026, conversation « developpement/D1a-42-bot-testeur-1-2-se-connecter-se-deplacer-r » ; **combats, donjons, trajets** le 29/10/2026, conversation « developpement/D1a-42b-bot-testeur-2-2-combattre-et-faire-un-donj ».
- **Méthode :** reprise d'un bot testeur d'un ancien serveur privé, refaite pour le protocole de Dofus 3 tel que le parle Astresang.
- **Python 3.14, bibliothèque standard seulement** (rien à installer).


## Démarrer (pour reprendre le projet)

- Python 3.14, bibliothèque standard seulement. Tests du bot : `python -m unittest discover -p "test_*.py"` dans ce dossier.
- Le bot joue contre **une copie du serveur** (un « atelier » : une copie du dépôt compilée, avec sa propre copie des bases dans `bases\`), jamais contre les vraies bases (celles de la racine du dépôt : le bot refuse d'y écrire). Les dossiers d'atelier doivent contenir `teliers\` dans leur chemin (réglage `ateliers` des gestes).
- Démarrer le serveur de l'atelier (`Astresang Server.exe`), puis le bot : `lancer-bot.cmd <atelier> --sans-client` (sans le jeu) ou sans `--sans-client` (avec le jeu, lancé à côté). Puis les ordres : `python ordre.py --bot <atelier> "campagne <catégorie>"`, `python ordre.py --bot <atelier> attendre`, `quitter`.
- Comptes d'essai : le bot crée lui-même son compte « Testeur » dans la copie des bases (mot de passe tiré au hasard, jamais écrit). Les routes du site et du panel demandent la clé de service du serveur en variable d'environnement (`ASTRESANG_CLE_SERVICE`).
- Sur le poste d'origine, le serveur, le jeu et le bot tournaient dans un **bureau séparé** (session Windows à part, pour ne pas gêner l'écran) : cet outil n'est pas fourni ; une machine virtuelle ou une seconde session font l'affaire.
- Les chemins « `<notes>\…` » cités plus bas renvoient aux notes de travail de chaque étape : elles ne sont pas dans le dépôt (le résumé est dans `docs\`).

## Fiches de cas et campagne (D1a-55, 17/11/2026) : la façon de faire une recette

Une recette ne passe plus par un scénario écrit en Python : elle joue une **fiche de cas** et ne lit que son **résumé**.

- **Fiches** : `cas\<catégorie>.json`, une par catégorie, schéma dans **`cas\SCHEMA.md`** (exemple : `cas\exemple.json`). Chaque cas : `etant_donne` (personnage, carte, objets, métiers) → `quand` (gestes : `teleport`, `marche`, `porte`, `recolter`, `chat`, `attendre`) → `alors` (attendus : `carte`, `case`, `objet`, `message`, `journal`, `base`, `xp`, `quete`, `kamas`).
  - `cas\portes.json` : **3 719 cas** (toutes les portes chargées, `InteractiveTeleports` `Enabled=1`) ; `cas\recolte.json` : **26 799 cas** (toutes les ressources d'`interactive_elements.json` connues de `recursos`). Fabriquées par `python cas\fabriquer.py portes|recolte --atelier <atelier>` puis figées (`--figer` ; une fiche figée ne se refabrique qu'avec `--forcer`, l'ancienne gardée à côté).
  - Vérifier une fiche sans jouer : `python cas\verifier.py cas\<fiche>.json`.
  - Une étape qui livre une fiche l'écrit dans **son** dossier (`developpement\<étape>\cas\`) ; la conversation principale la copie ici.
- **Campagne** : `python ordre.py --bot <atelier> "campagne <catégorie> [zone=95] [carte=…] [ids=a,b] [etiquette=…] [debut=0] [n=20] [echantillon=10 graine=…] [reprendre=1]"`, puis `python ordre.py --bot <atelier> attendre` : il rend **le résumé, 20 lignes au plus** (`--json` pour tout). `echantillon=10` = ~10 % des cas tirés avec une graine notée (passe finale avec le vrai jeu) ; `reprendre=1` saute les cas déjà joués (`journaux\campagne-<atelier>-<catégorie>.json`).
- **Verdicts en 4** : ✅ `ok` · ❌ `ko` (KO serveur) · 🤖 `bot` (limite du bot : erreur Python du bot, geste inconnu, personnage pas encore géré, combat perdu par le joueur simple) · 👀 `a-voir`. Les attendus se vérifient sur les messages du serveur, **en base** (requête en lecture seule sur la copie des bases de l'atelier, relancée 3 s au plus) et **dans le journal du serveur** (seulement les lignes écrites pendant le cas ; une erreur au journal donne 👀).
- **Marche confirmée** (`bot.marcher`) : une marche n'est faite que si le serveur la confirme (son `jsj` pour le personnage, sur la case visée, 3 s au plus) ; sinon `[]` et la case reste celle que dit le serveur.
- Rapport : `rapports\<date>-campagne-<catégorie>\` (`rapport.html` à 4 filtres, `resultats.json`, `resume.txt`, `bot.log`, `trafic.log`, `serveur.log`).
- **Réglages et textes hors du code** : `reglages.json` (chemins, compte, ports, délais, seuils, commandes du jeu, identifiants) et `textes.json` (phrases des rapports et résumés), lus par `config.py` (`R("delais.teleport_s", 20)`, `T("campagne.…", "texte de repli")` : le code garde toujours une valeur de repli). `ordre.py recharger` les relit. Après avoir ajouté un texte dans le code : `python cas\textes_extraire.py` (garde les textes changés à la main).
- **Preuves du 17/11/2026** (atelier D1a-55, bureau séparé) : voir `developpement\D1a-55-…\BILAN.md`.

## Mode sans jeu (D1a-56, 17/11/2026) : la masse des cas sans Dofus.exe

Le bot parle **lui-même** au serveur de la copie : ni jeu, ni bureau séparé, ni son. Les gestes et la campagne sont les mêmes (le moteur fournit à `bot` la même session que le proxy).

- **Lancer** (règle dure du 17/11/2026 : rien de visible hors du bureau séparé) : le serveur de la copie **par le bureau séparé** (`reserver`, `demarrer`, `lancer` `<atelier>\Astresang Server.exe`, dossier `<atelier>`), puis le bot aussi par le bureau séparé : `lancer` `lancer-bot.cmd` avec `<atelier> --sans-client [--liaison tls|clair]`. **Le bot ne lance plus jamais le serveur** (`serveur.lancer_par_le_bot` = `false` dans `reglages.json`) : s'il ne répond pas, le bot attend `delais.demarrage_serveur_s` puis s'arrête. Libérer le bureau séparé pendant la campagne. En jeu en ~1 s (ligne `EN JEU` du `bot.log`). Puis les ordres habituels : `ordre.py --bot <atelier> "campagne portes …"`, `attendre`, `quitter`.
- **Code** : `sans_client.py` (connexion comme le jeu : jeton du compte d'essai, choix du serveur, ticket, personnage ; puis ce que le jeu envoie seul). `bot.py` : option `--sans-client`, `bot.moteur` (`avec-jeu` / `sans-jeu`), `bot.delai()` (délais du moteur).
- **Ce que le jeu envoie seul** (le moteur le refait) : règles `sans_client.envoie_seul` de `reglages.json`, sans rien en dur : choix du personnage (`kvw`) puis `lqc 1` ; à chaque carte annoncée (`jru`) : `kmv` et `jrh` (sinon pas de `jss`) ; après la marche confirmée (`jsj` du personnage) : `jqi` (fin de marche : c'est lui qui déclenche les **passages au sol**) ; battement `kqo` toutes les 5 s. **Combat (D1a-57)** : « prêt » `jwz` après chaque `jxh`, accusé d'action `jti` (f2 = n° de l'action du `jwi`) ; retour en combat après une coupure : liste demandée (`kvc` après `krs`), reprise acceptée (`kwb` + `lqc 1` sur le `kvd` vide) ; création d'un personnage (`kvz`, `personae.py`). Dans `trafic.log`, ces messages sont marqués **`SEUL`** (ceux du bot : `BOT`). Étude complète : `developpement\D1a-56-…\essais\ce-que-le-client-envoie-seul.md`.
- **Liaison** (`sans_client.liaison`) : `clair` (127.0.0.1, port de jeu de la copie, comme le jeu derrière le proxy ; par défaut) ou `tls` (terminal TLS de la copie, port `ports.tls_defaut` + `desfase`, ALPN `jeu/1`, **clé du serveur vérifiée par son empreinte** `%APPDATA%\Astresang\tls-<copie>.empreinte`, refus sinon). Le serveur ne demande **aucun certificat ni empreinte au client** : rien à imiter, rien d'affaibli.
- **Délais** : `sans_client.delais` remplace, en mode sans jeu, les délais de même nom (`delais.*`, `campagne.journal_attente_s`, `campagne.pause_entre_cas_s`) ; profil rapide : marche 0,1 s par case (plancher du serveur : 60 ms). Vider la clé = les délais du jeu.
- **Quel moteur joue quel cas** (`campagne.moteurs`) : le champ `mode` du cas. Avec le jeu : `avec-jeu` et `sans-jeu`. Sans jeu : `sans-jeu`, plus les cas `avec-jeu` des catégories de `categories_validees` (une catégorie y entre après une comparaison cas par cas à **100 %** d'accord avec le jeu : `portes` depuis le 17/11/2026). Les autres sont comptés à part, « ↪ autre moteur », jamais KO. `tous_modes=1` dans l'ordre de campagne joue tout (pour comparer).
- **Comparaison avec le jeu** (17/11/2026, atelier D1a-55) : `campagne portes zone=95` = **100 cas sur 100 d'accord** (même verdict, même carte, même case) aux délais du jeu (470 s contre 475 s) **et** au profil rapide (**207 s contre 475 s**, ÷ 2,3, sans compter le démarrage du jeu). Tableaux : `developpement\D1a-56-…\essais\comparaison-portes-95*.md`. Ensuite : voir « Preuves du mode sans jeu » ci-dessous.
- **Preuves du mode sans jeu** (17/11/2026, atelier D1a-55, liaison `tls`) :
  - `campagne portes n=500` sans jeu : **491 ✅, 9 ❌** en **18 min** (2,2 s par cas ; rapport `rapports\2026-11-17_14-17-22-campagne-portes`).
  - Échantillon rejoué **avec le jeu** : 50 cas tirés au hasard (10 %, graine 56) + les 9 ❌ = 59 cas : **59 sur 59 d'accord** (même verdict, carte, case ; rapport `…14-36-03-campagne-portes`). Avec jeu 4,9 s par cas, sans jeu 2,5 s sur les mêmes cas (÷ 1,9) ; sur la campagne entière : 2,2 s contre 4,9 s (÷ 2,3), sans le démarrage du jeu.
  - Les 9 ❌ sont les mêmes avec le jeu : 7 « aucun chemin jusqu'à côté de la porte » (0007, 0082, 0083, 0269, 0383, 0409, 0471) et 2 « téléportation impossible » (0482, 0483, cartes 78905344 et 78909440) : à examiner côté serveur ou données.
  - Tableaux : `developpement\D1a-56-…\essais\comparaison-portes-echantillon.md`.
- **Combat au début d'un cas** : un cas précédent peut lancer un combat (agression d'un groupe) ; sans rien faire, toutes les téléportations suivantes échouent. `campagne.sortir_combat` (défaut `true`) envoie `commandes.gagner` (`.gagner`) avant le cas et attend `delais.sortie_combat_s` ; toujours en combat : 🤖.
- **Fiches de combat rangées** (copies ; l'original reste dans le dossier de l'étape) : `cas\combat-effets.json` (D1a-58, 17 cas), `cas\combat-defis.json` (D1a-60, 36 cas), `cas\combat-ia.json` (D1a-59, 10 cas) , `cas\combat-moteur.json` (D1b-51, 13 cas : copiée à 14 h 43, après les campagnes ; ses 13 cas ont des gestes en phrase libre, donc 🤖 attendu). Toutes passent `cas\verifier.py`. Jouées le 17/11 : tout en 🤖 « geste inconnu » (gestes de combat : étape 3), jamais KO ; sans jeu, les cas `avec-jeu` sont « autre moteur ».
- **Limites** : `Player.log` n'existe pas sans jeu : une catégorie n'est « finie » qu'avec son échantillon rejoué avec le jeu (règle 50). Les scénarios `double` et `duo` lancent un jeu : pas en mode sans jeu.

## Campagnes complètes et tri des KO (D1a-64, 17/11/2026)

Atelier `<atelier>\D1a-64\` (`astresang` ec63a04d, `desfase` 200). Détail, tableaux et tri : `developpement\D1a-64-…\BILAN.md` et `essais\ko-tries.md`.

- **Portes, toutes (3 719 cas) sans jeu** : **3 584 ✅, 57 ❌, 78 👀** en 2 h 15 de jeu (2,2 s par cas ; coupure du PC à 17 h 24, reprise par `reprendre=1` : rapport final `rapports\2026-11-17_18-45-02-campagne-portes`, qui reprend les 3 719).
  - Échantillon **avec le jeu** : 372 cas tirés (10 %, graine 64) + les 135 non OK = 494 cas en 40 min (4,9 s par cas) : **491/494 d'accord**. Les 3 écarts ne viennent pas du moteur : `.teleport` pose toujours sur la même case (souvent 282) ; une porte « aucun chemin » depuis cette case devient joignable si le cas précédent a laissé le personnage ailleurs sur la carte (prouvé : `portes-0120` puis `portes-0121` = 2 ✅ avec le jeu). **Une porte « aucun chemin » dépend donc de la case de départ** (zone de la carte séparée du point d'arrivée de la téléportation).
- **Récolte** : zone 445 avec / sans jeu **41/41 d'accord** (35 ✅, 6 👀 identiques ; 281 s contre 184 s) → `recolte` ajoutée à `campagne.moteurs.sans-jeu.categories_validees`. Campagne complète **non jouée ici** (≈ 5,5 s par cas sans jeu, soit ≈ 38 h pour les 26 799) : jouée **1 597 cas couvrant les 210 zones, les 6 métiers et les 482 couples zone × métier** (zone 445 + 673 cas dans l'ordre de la fiche + une **tranche répartie** de 889 cas = 2 par couple, graine 18, script `developpement\D1a-64-…\essais\scripts\tranche_repartie.py`, en 82 min) : 1 074 ✅, 344 ❌, 179 👀. Échantillon avec le jeu : 11 cas (un par métier et par verdict), **11/11 d'accord**. Les ❌ sont surtout la pêche (310 : le serveur tire un poisson parmi ceux du lieu, la fiche attend celui de `recursos`). **Suite (campagne de nuit)** : `ordre.py --bot <atelier> "campagne recolte reprendre=1"` joue les 25 202 restants (≈ 38 h ; le journal `journaux\campagne-<atelier>-recolte.json` garde les 1 597 joués).
- **Journal de reprise** (D1a-64, 18/11) : il garde maintenant toujours les cas déjà notés ; avant, une campagne **sans** `reprendre=1` le réécrivait avec ses seuls cas (perdu une fois, refait depuis les rapports par `essais\scripts\refaire_journal_reprise.py`). `reprendre=1` décide seulement si un cas déjà noté est sauté.
- **Geste `variante sort=<n°>`** (D1a-64, 18/11) : choisit hors combat la variante d'une paire de sorts (message `hmt { f1: sort }`, réponse `hng` ; réglages `campagne.variante` et `campagne.ops_evenements`). À mettre avant tout sort de la 2e moitié d'une paire (`datos\spell_variants.json`) : depuis V129 (D1b-54) le serveur refuse un sort non porté. Ajouté à effets-004, -006, -011 ; `variante sort=12907` (Arsenic remis) en tête d'effets-001 et ia-009 (même Sram). Joués sans jeu (`tous_modes=1`) : **5/5 ✅**, dont effets-006 (Toxines : marque 28738 puis poison 28739).
- **`groupes`** rejoué (réglage `defauts.groupes_zone`, zone 445) : 2/2 ✅ sans jeu et 2/2 ✅ avec le jeu.
- **Fiches de combat** ajoutées : `cas\combat-moteur-suites.json` (D1a-62, 6 cas), `cas\combat-defis-boss.json` (D1a-63, 12 cas) ; 8 cas traduits en gestes (`quand_origine` gardé ; défis « rate » : attendu `si_echec: bot`). Le réglage serveur `defis.imposes` se pose dans `bases\reglages.db` de l'atelier, serveur arrêté (la commande `.reglage` demande un droit très grave). Résultats : bilan D1a-64.
- **Combat sans fin** : un combat d'un cas pas fini au délai est maintenant **annulé** (`campagne.apres_delai_combat` = `annuler`, `commandes.annuler`) et le bot remis hors combat (avant : 600 s rejoués une 2e fois, combat resté ouvert, cas suivants faussés : vu contre Silf le Rasboul Majeur, 140 tours).
- **Textes et pauses sortis du code** : les phrases des anciens scénarios (`groupes`, `donjon`, `quete`, `sorts`, `trajet`, `duo`, `percepteur`, `double`, combat simple, niveau) sont dans `textes.json` (groupes `combat_simple`, `niveau`, `sorts`, `quete`, `groupes`, `percepteur`, `donjon`, `trajet`, `double`, `duo`) ; les pauses (`asyncio.sleep`) de `scenarios.py` et `combat.py` et les délais d'attente écrits en dur des anciens scénarios dans `reglages.json` → `pauses.scenarios.<fonction>_<n>` / `pauses.combat.<fonction>_<n>` (même valeur de repli dans le code). Script : `developpement\D1a-64-…\essais\scripts\sortir_du_code.py`. Restent dans le code : les mots seuls d'une expression (« gagné »/« PERDU »…), le protocole, les requêtes SQL.

## Ateliers : geste `utiliser` (D1b-76, 18/11/2026)

- `utiliser element=<n°> competence=<n°> [recette=<objet>] [case=<n°>] [forcer=1]` : ouvre un atelier (établi) comme un clic du joueur, y fabrique la recette (ingrédients donnés par `etant_donne.objets`) et le referme. Réglages : `campagne.utiliser` de `reglages.json` (messages `kgq`, `kew`, `kep`, `kdr`, `kla`, délais) ; `kgq` et `kdr` ajoutés à `campagne.ops_evenements`. Détail : `cas\SCHEMA.md`.
- Prouvé le 18/11/2026 sans jeu (atelier D1b-76) : fiche `developpement\D1b-76-…\cas\etablis-candidats.json` (témoins : les établis posés par D1b-69 s'ouvrent et fabriquent ; candidats : clic forcé). Résultats : `developpement\D1b-76-…\BILAN.md`.
- Le résultat d'une fabrication n'arrive pas par `itn` : vérifier par le journal (`[Workshop] Crafted 1 x <objet>`).

## Entrer comme un joueur : geste `bord`, récolte de loin (D1b-52, 18/11/2026)

- `bord cote=droite|gauche|haut|bas [case=<n>]` : change de carte par un bord (réglages `campagne.bord`). Sert quand `.teleport` pose le personnage dans une autre partie de la carte que la porte (une carte peut être en plusieurs parties séparées) : la fiche part d'une voisine et entre par le bon bord. Fiche d'exemple : `developpement\D1b-52-…\cas\portes.json` (9 cas, 9 ✅ sans jeu le 18/11).
- `recolter element=… de_loin=ok` : ressource sans case marchable autour (un quart des ressources du monde) ; la récolte au plus près n'est plus 👀. Fiche : `developpement\D1b-52-…\cas
ecolte.json` (6 ✅).
- **Fiche récolte refaite (D1b-87, 19/11/2026)** : `cas\recolte.json` = 26 799 cas, mêmes numéros. L'objet attendu est celui que le serveur donne (`cas\fabriquer.py` `espece_du_serveur`, comme `Resources.Initialize` : `elementos` gagne sur le dessin, donc le poisson de chaque élément de pêche ; 4 522 cas changés). **210 cas `actif: false`** sur 86 cartes que le serveur ne charge pas (pas de `MapPositions` : « Aucune carte ne porte le numéro », et rien n'y mène ; ex. 191497234) et 1 passage `no_recurso`. 6 617 ressources sans case marchable autour : `recolter … de_loin=ok` (étiquette `de-loin`). Étiquette `espece-de-l-element` : 5 473 cas. Réglages `fabrique.recolte`. Fiche d'origine : `cas\recolte.avant-20261119-142227.json`. Nouveau geste `deux-recoltes element=A puis=B` (2e clic pendant le geste ; réglage serveur `recolte.une_a_la_fois`), fiche `developpement\D1b-87-…\cas\recolte-une-a-la-fois.json`.
- **Fiche portes refaite (D1b-82, 19/11/2026)** : `cas\portes.json` = **3 726 cas** (3 723 actifs : les passages chargés par le serveur, `InteractiveTeleports` `Enabled=1` après son démarrage, + les passages posés à la main de `content\interactives\teleports.json`, qui remplacent la ligne de leur élément ; 3 retirés en `actif: false` : 0482, 0483, 1708). Numéros stables (clé `porte` = carte, élément ; fabriquer depuis une base copiée d'une copie **démarrée** : la base principale garde 63 vieilles portes de maisons). **56 cas partent d'une autre carte** et entrent par le chemin d'un vrai joueur (gestes `bord` / `porte`, étiquette `entree`) quand `.teleport` pose dans une autre partie de la carte que la porte ; recherche dans `cas\entrees.py` (règles du serveur : arrivée de porte V160 `RouteLanding`, de bord V151, voisine `WorldMoveHandler.Neighbour`). 1 porte sans case collée : `porte … de_loin=ok` (étiquette `de-loin`). Réglages : `fabrique.portes`. Fiche d'origine gardée : `cas\portes.avant-20261119-104142.json`. Un cas qui part de la carte où le bot est déjà refait `.teleport` (réglage `campagne.reteleporter_meme_carte`).
- `bord` : la carte demandée est la voisine du **client** (`datos\map_neighbours.json`), puis MapScrolls (réglage `campagne.bord.voisines`) ; toute nouvelle carte est acceptée (le serveur corrige une voisine qui n'existe pas).

## Récolte : entrer par le bon bord, éviter les cases de passage (D1a-73, 20/11/2026)

- **Fiche récolte** (`cas\recolte.json`, mêmes 26 799 numéros) : une ressource posée dans une autre partie de la carte que celle où `.teleport` pose part maintenant d'une voisine et y entre comme un joueur (gestes `bord` / `porte`, `cas\entrees.py`, étiquette `entree` : 173 cas ; `sans-entree` : 8). La partie visée est celle d'où le serveur accepte la récolte (`ControleInteractifs.APortee` : case voisine, ou case marchable la plus proche + marge ; réglages `fabrique.recolte.entree/portee/marge`). Clé stable `ressource` (carte, élément) dans chaque cas. Partie atteinte sans case collée : `de_loin=ok` + étiquette `de-loin-partie`. Fiche d'avant : `cas\recolte.avant-20261120-d1a73.json`.
- **Bot** : il ne finit plus une marche d'approche (à côté, au plus près) sur une case de passage de la carte (`Monde.cases_de_passage` : `InteractiveTeleports` `Enabled=1` + passages à la main) : le serveur l'enverrait ailleurs (recolte-03149). Réglage `campagne.eviter_cases_de_passage`.
- **Données (hors bot)** : 4 862 éléments interactifs de `datos\interactive_elements.json` sont sur la case 559 (dernière case) : valeur par défaut, pas leur vraie case ; 3 868 cas de récolte en dépendent (suite côté données du serveur).
- Bot avec le jeu sur le même serveur que deux bots sans jeu : `lancer-bot.cmd <atelier> --compte Testeur3 --creer --perso-nom Essaideux --decalage 100 --suffixe=-jeu` (écrire `--suffixe=-jeu` avec `=` : sinon argparse prend « -jeu » pour une option). `etiquette=` d'une campagne **filtre** les cas (ce n'est pas un libellé).

## Les gestes qui manquaient (D1a-76, 21/11/2026)

Code : `gestes_plus.py` (branché sur `campagne.GESTES` à la fin de `campagne.py`), réglages `campagne.gestes_plus` et `personae.avec_jeu` de `reglages.json`. Fiches traduites (phrases libres de la recette D1b-28 → gestes) : `developpement\D1a-76-…\cas\` (script `essais\scripts\traduire.py`, `quand_origine` gardé) ; tableau reporté dans `cas\SCHEMA.md` par D1a-79.

| Geste | Ce que fait le bot |
|---|---|
| `parler pnj=<n° du PNJ> [reponse=<id>] [reponses=a,b] [absente=ko\|a-voir\|ok]` | marche à côté du PNJ de la carte, lui parle (`iov`), attend sa question (`ios`), donne les réponses (`ioy`) seulement si le serveur les propose (sinon ❌) ; une réponse qui lance un combat est suivie |
| `repondre reponse=<id>` · `fermer` | répond au dialogue ouvert · ferme la fenêtre ouverte (`kla`) |
| `banque [carte=]` | va chez un banquier (`campagne.gestes_plus.banque.carte` s'il n'y en a pas sur la carte), « Je voudrais consulter mon coffre » (réponses de `Banque.cs`), attend `kci` |
| `deposer objet=<n°> [quantite=<n>\|tout]` · `kamas montant=<±n>` | `kcr { f1: quantité, f2: uid }` dans la fenêtre ouverte (banque, coffre de guilde, échange) ; l'uid vient de la copie des bases (`CharacterItems`, sac 63) · `kee` |
| `utiliser-objet objet=<n°> [fois=1]` | double clic dans le sac : `iuu { f3: uid }` (`ItemUseHandler`) |
| `envoyer op=<code> [fN=<valeur>]… [attendre=<code>]` | un message du jeu tel quel (boutons « Transférer » `kez`/`kcg`/`kgx`, s'asseoir `khl`, émoticône `hov`, succès `mga`, chat `ktm f2="…" f3=4`) ; valeurs : entier, `uid:<objet>`, `moi`, `second`, `carte`, texte entre guillemets |
| `second geste="<geste>" [verdict=ignorer]` · `second-etat` | le second bot (`--second`) joue seul un geste ; son verdict compte · lit son personnage et son nom |
| `echange [accepter=0]` · `echange-accepter` · `echange-valider` | le second vient, `kbl { f1: second, f3: 1 }`, il accepte (`kgi`, fenêtre `kha` chez les deux) ; « Valider » `kep { f1: 1 }` (`kgt`) |
| `groupe [ici=0]` · `quitter-groupe` | le second vient, invitation `ime` par son nom, il accepte (`ijx`) · il quitte (`inh`) ; fait d'office à la fin du cas (`groupe.quitter_a_la_fin`) |
| `second-combat [passif=1] [abandon=placement\|tour] [pret_apres=] [auto=1]` | avant le `combat` du premier : le second (même groupe, même carte) coche d'abord « rejoindre automatiquement les combats du groupe » (`ilf`, D1b-246 ; `auto=0` : non), entre avec lui (`CombatsGroupe`) et y joue (ordre `jouer-combat` du bot) ; son résultat est noté |
| `pret` | D1b-235 : un combat lancé par une réponse de PNJ (épreuve, quête) : se place, se déclare prêt, puis la main revient aux gestes suivants au premier tour du joueur |
| `invocation-sort sort=<n°> [marche=1] [cible=<modèle>]` | à chaque tour de son invocation contrôlable : lance ce sort puis passe ; `marche=1` (D1b-235) : elle s'approche d'abord (ses PM, repli `combat.invocation_pm_repli` = 3 si le serveur ne les dit pas) d'une case d'où le sort porte sur la cible (le modèle donné, sinon une invocation ennemie, sinon l'ennemi le plus proche), et le lance autant que le sort le permet. Exemple : épreuve des Invocations, `essais\cas\quete-invocations.json` de D1b-235 |
| `salle boss=<modèle> [jouer=non\|fin]` | dans la salle (carte du cas), attaque le groupe qui contient le boss (geste `combat` sur ce groupe) |
| `combat … defis=choisir:<n°> [essais=20]` | le défi voulu : la paire est tirée au hasard par le serveur ; s'il n'est pas proposé, le combat est annulé (`.annuler`) et relancé, `essais` fois au plus (🤖 « jamais proposé » sinon, avec la liste vue) |
| option de combat `immobile=1` | le joueur de combat ne marche jamais (défi Statue, Zombie raté…) |

- **Personnage avec le jeu** (`personae.py`, `relance_avec_le_jeu`) : un cas d'un autre personnage n'est plus 🤖 : le bot ferme le jeu (`/api/fin-de-lanzamiento`, comme le launcher), date le personnage voulu de maintenant (`LastConnection`, copie), relance le jeu qui le reprend seul ; un personnage à créer l'est d'abord par une courte session sans jeu (`kvz`). Réglage `personae.avec_jeu.relancer` (false = l'ancien 🤖) ; délais `delais.relance_jeu_s`…
- **Combat périmé** : si le bot se croit encore en combat après `.gagner`, il essaie `.annuler` ; si le serveur répond qu'il n'est pas en combat, l'état du bot est remis à zéro (vu après un combat de quête à vagues).
- Copie de l'atelier : `pin.actif` mis à `false` (`.reglage`) pour les échanges (le code PIN, DL-14, est plus récent que les fiches de D1b-14).

## Ce qui se voit à l'écran (D1a-78, 21/11/2026)

- **Attendu `ecran`** et gestes `ecran`, `ecran-verifier` (`ecran.py`, branché sur `campagne.GESTES` et `campagne.verifier`) : avec le jeu seulement. Schéma : `cas\SCHEMA.md` (« Attendu ecran ») ; format et exemples : `developpement\D1a-78-…\essais\FORMAT-ECRAN.md`.
- **Le mod du jeu** (`AstresangFix\Astresang\EtatFenetres.cs`) répond aux demandes du bot : `<copie du jeu>\UserData\Astresang\ecran\demande.json` → `releve-<id>.json` (fenêtres ouvertes, éléments : nom, texte, place, visible, cliquable) et `capture-<id>.png` si demandé ; ligne `[Astresang] EtatFenetres : demande …` dans `MelonLoader\Latest.log`. Il ne fait que lire. Réglages du mod : `UserData\MelonPreferences.cfg`, `[EtatFenetres]`.
- **OCR de secours** (`source: ocr`) : `ocr.ps1` (OCR de Windows par Windows PowerShell 5.1, sans fenêtre) sur la capture du mod, découpée à la fenêtre.
- Réglages `ecran` de `reglages.json` (délais, **alias des fenêtres** → classes du jeu, OCR) ; textes `ecran.*` de `textes.json`. Preuves gardées : `journaux\<jour>\ecran\ecran-<cas>-<n>.json|png`, listées dans `resultats.json` (`ecrans`).
- Vérifier une fiche avec des attendus `ecran` : `python cas\verifier.py <fiche>` (connaît le type depuis D1a-79) ; `python verifier_ecran.py <fiche>` contrôle en plus ses clés.

## Gestes de combat précis (D1a-78, 21/11/2026)

Code : `gestes_combat.py`, réglages et textes dans `gestes_combat.json` à côté (repli sur `reglages.json` / `textes.json`) ; branché par la fonction `autres_gestes` de `gestes_plus.py` (tout fichier `gestes_*.py` du dossier). Fiche : `cas\combat.json` (54 cas).

| Geste | Ce que fait le bot |
|---|---|
| `deplacer [pas=<n>, tout] [vers=<cible> distance=<n>] [loin=<cible>] [case=<n>] [sort=<n°>]` | à son tour, marche sans finir le tour : n pas exacts, au contact (ou à n cases) d'une cible, au contact d'aucune, une case ; `sort=` : par un sort de téléportation (Bond de l'Iop 13107 : pas de tacle). Refus, tacle : 🤖 |
| `frapper [cible=…] [sort=<n°>] [fois=1] [jusqua=mort] [tours=15] [attendre=<n>] [finir_tour=0]` | frappe une cible précise (sort imposé, sinon celui du joueur de combat ; s'approche s'il faut), n coups ou jusqu'à sa mort, sur plusieurs tours |
| `conduite [pas=<n>, tout, 0] [fin=contact:<cible> ou loin:<cible>] [frapper=1] [tours=40] [exiger=1]` | joue chaque tour en tenant la règle (Zombie, Nomade, Collant, Anachorète, Pusillanime…) ; `exiger=1` : règle jamais tenue = 🤖 |
| `invoquer sort=<n°> [distance=<n>] [de=<cible>] [case=<n>]` | pose une invocation sur une case libre à n cases d'une cible |
| `desenvouter [cible=moi\|ennemi[:<m>]\|apres:<m>] [sort=<n°>] [par=<m>] [tours=6] [rayon=1 ligne=1] [absent="<motif>"]` | (D1a-82, 3e tour du lot 1) pose l'envoûtement (`sort=`), laisse jouer les monstres et lit au journal un sort à effet 132 qui touche la cible (aucun sort de classe n'a cet effet : il vient d'un monstre) ; `apres:<m>` : l'ennemi qui joue juste après un désenvoûteur ; `absent=` : ❌ si l'envoûtement reste. Prouvé : ia-008 ✅ |
| cibles | `ennemi`, `ennemi:<modèle>`, `sauf:<modèle>`, `designe[:<défi>]` et `non-designe` (cible du défi lue dans le `kwm`), `pas-frappe`, `deja-frappe`, `invocation-ennemie`, `allie`, `joueur-allie`, `invocation`, `moi` |

## Fiches « écran » reportées, plusieurs jeux, défauts du bot (D1a-79, 21/11/2026)

- **Fiches reportées** (script `developpement\D1a-79-…\essais\scripts\reporter.py`, copies d'avant dans `_a-supprimer\D1a-79-fiches\`) : `cas\inventaire-tenues-prereglages.json` (30 cas), `cas\hdv-forge-banque-familiers.json` (28), `cas\carte-monde-autres.json` (19), `cas\combat.json` (54) de D1a-78 et `cas\defauts-ecran-lot1.json` (3) de D1b-98 ; corrections de D1b-98 (forge-0003, banque-coffre-0005, prereglages-0005), « équiper » joué par `iuk`. Fiches d'origine corrigées : `combat-defis-boss-d1b53/-d1b59` (0016, 0017 : « retire … caractéristique »), `forge.json` (« arrêt : »), `banque-coffre.json` (0005). Ces fiches regroupent des cas d'autres fiches (`fiche_origine`, `id_origine`) : jouer les deux joue deux fois le même cas.
- **Titre de la fenêtre** : le bot donne au jeu qu'il lance son nom (variable `ASTRESANG_TITRE_COPIE`, réglage `jeu.titre`) ; le mod (patch `EtatFenetresTitre.cs`) titre la fenêtre « Astresang · <nom du bot> » (`D1a-79`, `D1a-79-b`, `D1a-79-jeu`…). Sans la variable (jeu d'un joueur), rien ne change. Le jeu se reconnaît dans `fenetres` du bureau séparé.
- **Un dossier d'écran par jeu** : `UserData\Astresang\ecran\<nom du bot>\` (réglage `ecran.dossier_par_bot` ; mod : `DossierParCopie`) : trois jeux d'une même copie ne se répondent plus les uns aux autres. Les rapports finissent par le nom du bot (`rapports\<date>-campagne-<catégorie>-<bot>`, réglage `rapports_avec_nom_du_bot`).
- **Fermer avant de lire** : avant une lecture OCR, le mod cache la montée de niveau (`ecran.fermer_avant_ocr` = `LevelUp`) ; geste `ecran fermer=<noms|alias>`.
- **Socle** : alias `fin-de-combat` = `FightResult` et les noms relevés en jeu (`cas\SCHEMA.md`) ; `lyu`, `kby`, `kdw`, `kes`, `kcq`, `kgl`, `iry` dans `campagne.ops_evenements` (`envoyer … attendre=` les voit) ; `compte: {"egal": 0}` juge bien l'absence.
- **Défauts du bot corrigés** : le groupe du cas est quitté même après un geste raté (avant : faux ❌ « déjà dans un groupe » au cas suivant) ; `personae` remet un personnage plus haut au niveau voulu (`personae.admin.redescendre`, avant : un cas `admin:iop:150` après `admin:iop` restait au niveau 200).
- **Limites** : un jeu de 960 × 540 (second bot) a un chat trop petit pour l'OCR ; la HDV, la forge et l'inventaire ne s'ouvrent toujours pas par un geste (fenêtres que seul un clic ouvre : cas 🤖).

## Les derniers gestes (D1a-80, 21/11/2026 ; reporté par le rejeu final de D1a-78)

Code : `gestes_objets.py` (nouveau), `gestes_plus.py` (valeurs de `envoyer`, champs imbriqués, écoute de tout code, `fermer`), `gestes_combat.py` (pause après le dernier coup de `frapper`) ; branchés par `autres_gestes` de `gestes_plus.py`. Réglages et textes : section `gestes_objets` de `gestes_combat.json` (repli : `reglages.json` `campagne.gestes_objets.*`, `textes.json` `gestes_objets.*`, puis le code). Fiche : `developpement\D1a-80-…\cas\derniers-gestes.json` (40 cas). Détail et preuves : `developpement\D1a-80-…\BILAN.md`.

| Geste | Ce que fait le bot |
|---|---|
| `equiper objet=<n°> [position=<n>\|familier\|auto] [recent=1] [refus=ko\|ok\|a-voir]` | glisser dans une case : `iuk { f1 1, f2 uid, f3 position }` (et plus `isi`), attend `ivq` (position d'arrivée) ; `auto` : place du type d'objet, une libre d'abord |
| `equiper panoplie=<n°>[,<n°>]` · `equiper tenue=boss200\|boss150` | `.panoplie` puis chaque pièce équipée ; les panoplies suivantes ne prennent que les places libres. Tenues (base de référence 3.7, classées par Vitalité) : boss200 = Cire Momore 507 + Aurore Pourpre 499 ; boss150 = Chêne Mou 66 + Meulou 55 |
| `desequiper objet=<n°> [absent=ok]` | remet au sac (`iuk` vers 63) |
| `hdv-categorie objet=\|type=` · `hdv-objet objet=` | `kdk { f4 type }` → `kda` ; `keh { f1 objet }` → `kbt` (offres) |
| `hdv-acheter objet=<n°> [lot=1] [prix_max=]` | catégorie, objet, puis `kbm { f1 uid de la ligne kbr.f1, f2 prix vu, f3 lot }` (lot le moins cher), attend `ivf`/`iua` |
| `hdv-prix objet=<n°> prix=<n>` · `hdv-retirer objet=<n°>` | `kch { f1 uid de l'offre, f2 prix, f3 quantité }` → `kes` ; `kcr { f1 -quantité, f2 uid de l'offre }` → `ken` (uid de l'offre lu dans `hdv_offres`) |
| `hdv-onglet onglet=acheter\|vendre` · `hdv-historique` | `iov { f1 6\|5, f2 carte, f3 élément kfw.f1 }` ; `lar` → `las` (ventes / invendus notés) |
| `coffre-deplacer objet=<n°> onglet=<n> [de=] [quantite=]` | « Déplacer l'objet vers › Coffre n » : `kgy { f1 uid de la pile du coffre, f2 onglet, f3 quantité }` |
| `contact [genre=ami\|ennemi] [par=deux\|moi\|second]` | `koq { f2 lgf }` (deux fois = amis) / `kok { f1 lgf }`, `lgf = { f4 { f1 nom du personnage } }` |
| `redemarrer-serveur [minutes=0] [second=1]` · `reconnecter` | `.redemarrage 0` : le serveur de la copie s'arrête et se relance lui-même (le bot ne lance rien), le bot attend son port puis rentre en jeu (sans jeu) ; `second=1` : le second aussi |
| `inventaire` · `clic bouton=… [methode=souris\|message]` · `touche` | voir « Choix » : seul un vrai clic de souris ouvre une fenêtre du jeu dans le bureau séparé |
| `fermer-fenetres [noms=…]` | le mod (V227) ferme les fenêtres restées ouvertes (fin de combat, coffre…) |
| `fermer` (modifié) | `kla` puis, avec le jeu, le mod ferme la fenêtre à l'écran (demande de D1b-99) : prouvé `ouverte: false` pour la banque et l'HDV (`essais\cas-essai

- **Souris** : dans le bureau séparé, le jeu ne voit ni touche ni clic posté ; `inventaire` (et `clic … methode=souris`) prend la vraie souris du bureau séparé : à jouer seulement quand la séance tient le bureau séparé (`reserver`), un jeu à la fois pour ce geste.
- `redemarrer-serveur` et `reconnecter` : mode sans jeu seulement (avec le jeu : 🤖).

## Gestes d'écran joués par le mod (D1a-81, 21/11/2026)

Le mod du jeu joue lui-même les gestes de la souris, sur demande du bot : **sans la souris ni le clavier du bureau séparé**, donc plusieurs jeux en même temps. Il fabrique les événements de pointeur de l'interface (déplacement, appui, relâche ; plus les événements « souris » pour le clic droit et le double clic) sur l'élément visé : ce sont les vrais gestionnaires du jeu qui réagissent, comme à un clic du joueur, et le jeu envoie lui-même ses messages au serveur. Code : `gestes_ecran.py` (réglages et textes : `gestes_ecran.json` ; chemins d'ouverture des fenêtres : clé `ouvrir`) ; mod : patch `AstresangFix\Astresang\EtatFenetresActions.cs` (demande `actions` dans le `demande.json` des relevés d'écran ; réponse = le relevé habituel + `actions`, le compte rendu de chaque geste). Fiche prouvée : `developpement\D1a-81-…\cas\inventaire-tenues-prereglages-souris.json`.

| Geste | Ce que fait le bot (par le mod) |
|---|---|
| `ecran-ouvrir fenetre=<alias ou nom>` | ouvre la fenêtre par les boutons du jeu (inventaire = sac de la barre de droite ; Ensembles = « MES ENSEMBLES » de l'inventaire ; Mes ensembles, Cosmétique, Mes tenues, Apparence…), en ouvrant d'abord celle d'où elle s'ouvre ; déjà ouverte : rien |
| `ecran-cliquer element=… [double=1] [droit=1] [puis=<fenêtre>] [apres_ms=]` | clic (double, droit) sur l'élément ; `puis=` : attend que cette fenêtre s'ouvre (menu du clic droit = `contextMenuRoot`) |
| `ecran-survoler element=… [ms=900]` | le pointeur reste sur l'élément (infobulle : fenêtre `Text`, boutons d'une tuile qui n'apparaissent qu'au survol) |
| `ecran-cocher element=… etat=1\|0` | clique seulement si l'état diffère |
| `ecran-taper element=… saisie="…" [valider=1]` | clic dans le champ, texte saisi (le jeu reçoit le changement comme une frappe), Entrée si `valider=1` |
| `ecran-glisser element=… vers_element=… [vers_fenetre=] [vers_dans=] [vers_avec=]` | appui sur le départ, mouvements jusqu'à l'arrivée, relâche (glisser-déposer du jeu) |
| `ecran-fermer fenetre=<A>[\|<B>…]` | clic sur la croix de chaque fenêtre ouverte (`header_buttonRight`, sinon `btn_close`) ; déjà fermée : rien |

- **Viser un élément** (toutes les clés de `fenetres-connues.md`) : `fenetre` (alias ou nom, `*` = toutes), `element` (nom, `*` en fin = commence par), `dans` (un parent nommé), `texte` (son texte exact, sans balises), `contient`, `avec` (le texte d'un voisin proche : la tuile dont le nom est « Essai A », la case dont le compteur est « 5 »), `sans` (aucun descendant affiché de ce nom : la tuile sans `lbl_equiped`, la case sans `itemTile_circleTick`), `index` (le n-ième, à partir de 0), `cache=1` (accepter un élément caché).
- **Verdicts** : un geste raté (élément introuvable, fenêtre pas ouverte, mod muet, sans jeu) = 🤖, jamais ❌ (réglage `verdict_rate`) ; ce sont les attendus du cas qui jugent le jeu. Relevés **avant et après** chaque geste gardés dans `journaux\<jour>\ecran\geste-<cas>-<n>-avant|apres.json` (liste `ecrans` du cas).
- **Relevé** : le menu du clic droit (`contextMenuRoot`, hors des couches) et les fenêtres de message sans nom de conteneur (`popup`) sont maintenant relevés (réglage du mod `FenetresSeules`).
- Réglages du mod (`UserData\MelonPreferences.cfg`, `[EtatFenetres]`) : `ActionsActives`, `ActionsPasMs` (60), `ActionsMaxMs`, `ActionsGlisserPas`, `ActionsSurvolMs`, `ActionsOuvrirMs`, `ActionsAvecProfondeur`, `ActionsSourisCompat` (`droit|double`), `ActionsBoutonsFermer`.
- Le menu du clic droit s'affiche à la place de la vraie souris (pas à celle du clic) : sans effet sur le geste, qui le vise par son nom.

## Défauts du bot corrigés et gestes neufs (D1a-82, 2e tour, mission « bot », 22/11/2026)

Copies du code d'avant : `<notes>\D1a-82-tour2-bot-avant\`. Détail et preuves : `developpement\D1a-82-…\BILAN.md` (section « Tour 2 · bot et lot 3 »).

- **Corrigés** : l'attendu `message` lit aussi les lignes de chat reçues (`<qui> : <texte>`, marque « [MJ] » du staff ; réglage `campagne.message_lit_le_chat`) ; les messages du serveur avec des espaces insécables (« 1 234 XP ») ne sont plus ignorés ; `.annuler` tapé par une fiche en combat remet le combat du bot à zéro ; `etant_donne.objets` en phrase = 🤖 propre (plus de `TypeError`) ; un motif `#\d+` prend aussi les n° négatifs (`campagne.motif_ids_negatifs`) ; `admin:<classe>` prend le compte du bot (`--compte`), plus « Testeur » en dur ; le contrôle automatique « Exception » ne lit que les lignes du cas.
- **Écran** : `ecran-ouvrir` reclique si la fenêtre n'est pas ouverte après le clic (`ouvrir_essais`) ; `ecran-fermer` essaie les autres croix d'une fenêtre quand la première est couverte (HDV), et en rangement (plusieurs fenêtres) ferme par le mod seulement les fenêtres sûres (`cachables_par_le_mod` : cachées par le mod, l'inventaire, l'HDV ou les ensembles ne se rouvrent plus jusqu'à la relance du jeu) ; **rangement de l'écran au début de chaque cas** avec le jeu (`campagne.ranger_au_debut`) : menus et fenêtres laissés par un cas d'avant ne couvrent plus les boutons.
- **Combat** : `second-combat passif=1 fin=<règle>` (le second passif tient la règle d'un défi, ex. `fin=contact:joueur-allie`).
- **Gestes neufs** (`gestes_preparer.py`, réglages et textes `gestes_preparer.json`) : `base-ecrire [base=] sql="…" [minutes=] [lignes=] [si_vide=]` (écrit dans la COPIE des bases : préparations ; valeurs `:perso :compte :carte :compte_second :perso_second :maintenant :fin`) ; `journal-attendre motif="…" [s=] [si_absent=ko|bot|a-voir|ok]` ; `lancement compte=moi|second|neuf|<nom> [attendu=ok|refus]` (POST `/api/lanzamiento` : contrôle d'entrée, bêta fermée, file d'attente ; puis fin de lancement) ; `renforcer vitalite=<n>` (sans jeu : vitalité écrite pendant que le personnage est dehors, puis `.soigner`) ; `desequiper tout=1` (gestes_objets.py).
- **Clés de cas** : `"journal_depuis": "demarrage"` (attendus `journal` depuis le dernier démarrage du serveur) ; `"garder_groupe": true` (le groupe du cas n'est pas quitté à la fin).
- **Restent** (bilan D1a-82) : relancer le jeu sur l'écran de choix du serveur ; requêtes HTTP du site et du nouveau launcher ; créer un personnage au milieu d'un cas ; boîte de quantité « Utilisation multiple » (le mod ne la relève pas) ; personnage d'un compte `--creer` pas gonflé. (3e tour : faits, sauf les routes du site et du panel et la boîte « Utilisation multiple » ; voir la section suivante.)

## Launcher, comptes à mot de passe, jeu relancé (D1a-82, 3e tour du lot 3, mission « bot », 22/11/2026)

Code : `gestes_lanceur.py` (nouveau ; réglages et textes `gestes_lanceur.json`) ; `campagne.py` : `AUTRES_ATTENDUS` (types d'attendus ajoutés par un fichier de gestes : `http`) et `AVANT_CAS` (fait avant chaque cas : remettre en jeu un jeu laissé sur le choix du serveur, faire rentrer un bot sorti) ; `personae.py` : personnage d'un compte `--creer`. Copies d'avant : `<notes>\D1a-82-t3-lot3-bot-avant\`. Détail des gestes : `cas\SCHEMA.md` (« Gestes ajoutés par D1a-82 »). Preuves : `developpement\D1a-82-…\BILAN.md` (« Tour 3 · lot 3 »).

- **Comptes à mot de passe** (`compte-mdp`) : créés par la route du serveur `POST /api/crear-cuenta` (ancien lien du launcher, permis hors production ; réglage `comptes.launcher_ancien_chemin` allumé par `.reglage`). Le mot de passe est tiré au hasard et ne vit que dans la mémoire du bot (jamais écrit, « *** » dans les messages ; le serveur le masque aussi). Une route `/api/crear-cuenta` ne remplit pas `CreeLe` (seule l'inscription du site le fait).
- **Requêtes du launcher** (`lanceur route=…`) : `/api/lanceur/connexion`, `connexion/code` (code lu dans la boîte de test de la copie, `auth.db` `EmailsEnvoyes`), `reprendre`, `ticket`, `v1/file`, `v1/file/quitter`, `site/demande`… ; attendu `http`. Les 6 essais faux d'un cas bloquent **l'IP** 60 s (tout vient de 127.0.0.1) : mettre ce cas en dernier. Les routes du site (`/site/v1/…`) et du panel (`/admin/v1/…`) demandent la clé de service du serveur, un secret : le bot ne les joue pas (🤖).
- **Jeu relancé** (`relancer-jeu connexion_auto=0`) : le relais Zaap répond 0 au jeu, qui reste sur `ServerSelection` (nom du serveur dans `lbl_name`) ; `entrer-en-jeu` clique « JOUER » (`btn_play`) par le mod. Les lignes `[Zaap] Erreur de traitement Thrift : TTransportException` que fait la fermeture du jeu par le bot sont ignorées par le contrôle automatique (`campagne.journal_absent_sauf`).
- **Sans jeu** : `creer-personnage` (création au milieu d'un cas, retour sur le personnage d'avant), `sortir` / `rentrer` (libérer sa place : plafond, file d'attente).
- **Compte `--creer`** : son personnage « admin » est mis au niveau `personae.creer.niveau` (1889, niveau Oméga : la vie suit le niveau) et porte la tenue `personae.creer.tenue` (boss200), une fois par session, puis `.soigner` (avant : 2 097 PV, mort au 1er tour contre les boss).
- **Mode essai du staff** (serveur V249) : dans une fiche, `chat texte=".reglage essai.ouvert true"` puis `chat texte=".essai oui"` avant le combat (100 000 PV, 1 % des dégâts), `.essai non` à la fin.

## Combat, mode essai et sort imposé (D1a-82, 4e tour, mission « bot », 22/11/2026)

Copies du code d'avant : `<notes>\D1a-82-t4-bot-avant\`. Preuves : `developpement\D1a-82-…\BILAN.md` (« Tour 4 · bot »).

- **Sortie d'un combat laissé par un cas d'avant** (`campagne.sortir_du_combat`) : `.annuler` d'abord (ni gagnant ni gain), puis `.gagner` si le combat tient (réglage `campagne.sortir_combat_commandes`). Avant, le `.gagner` inscrivait les défis encore en cours comme faits (`CharacterChallenges`) et la salle ne les imposait plus au cas suivant du même boss.
- **Tour du joueur dans les grands combats** (Quarante rugissants, ia-007) : le jeu envoie lui-même « fin de tour » 15 ms après « à toi » ; le bot ne le retenait que pendant le joueur de combat, pas pendant les gestes d'un combat lancé en parlant (quête) : son tour était fini avant qu'il le voie. Il le retient maintenant pendant tous les gestes d'un cas (`combat.retenir_jxy_du_jeu_pendant_un_cas`, `combat.jxy_du_jeu_s` = 0,5 s après « à toi »).
- **« Fin de tour » hors de son tour** : le bot n'envoie plus `jxy` quand ce n'est plus son tour (sort refusé à la fin du minuteur…) : le serveur finissait alors le tour du combattant en cours, un monstre (`combat.jxy_hors_tour` = `retenir` ; défaut du jeu noté dans `developpement\D1a-82-…\essais	our2-defauts.md`).
- **Marche arrêtée en chemin** (monstre invisible, piège : Obsidiantre, Chêne Mou) : la case d'après celle où le joueur s'est arrêté est évitée `combat.case_bloquee_tours` tours (2) par le joueur de combat et les gestes qui marchent (`atteignables`).
- **Geste `capital`** (`gestes_preparer.py`, réglages `capital.*` de `gestes_preparer.json`) : `capital [force=<n>] [intelligence=<n>] [chance=<n>] [agilite=<n>] [vitalite=<n>|reste] [sagesse=<n>]` répartit le capital comme la fiche du jeu (message `krc`, valeurs voulues ; coûts et paliers comme `StatsHandler`), puis `.soigner`. Le personnage gonflé met tout en vitalité : avec le mode essai (100 000 PV), mieux vaut tout mettre dans les éléments pour achever un ennemi (ex. Crâ : `capital agilite=300 force=100 chance=100 intelligence=147 vitalite=reste`). Un changement de niveau (`.level`) remet tout en vitalité.
- **Gestes de combat du lot 1, 4e tour** (`gestes_combat.py`, réglages et textes dans `gestes_combat.json`) : `frapper … [fuir=<cible> [fuir_distance=<a>-<b>]] [glyphes=0] [pousser=<n>]` (attendre au plus loin, ou dans une bande de distance, d'une cible ; glyphes ennemis traversés pendant le geste ; case de lancer d'où les n cases derrière la cible sont libres) ; un `frapper` hors de portée s'approche jusqu'à la portée du sort et essaie d'autres cases après une marche refusée (`frapper.approche_essais` = 3) ; notes au journal du combat quand rien ne bouge (`note_bloque`, `note_sans_pm`, `note_pas_de_coup`).
- **Mode essai du staff** (serveur V249, réglage de la copie seulement, refusé en production) : `chat texte=".reglage essai.ouvert true"`, puis `chat texte=".essai oui"` avant le combat : 100 000 PV et `essai.degats_pourcent` % des dégâts (1 par défaut ; `chat texte=".reglage essai.degats_pourcent 100"` = dégâts entiers, pour achever un ennemi ; le réglage va de 0 à 100) ; `.essai non` à la fin. Avec le mode essai, `combat … jouer=fin` ne finit pas : `jouer=non` + `frapper fois=N tours=M` ou `fin-de-tour`, puis `.annuler`.
- **Sort imposé du staff** (serveur V253, même réglage `essai.ouvert`) : `chat texte=".fairelancer <monstre> <sort> [cible|moi]"` pendant le combat : le monstre (n° de combattant, ex. -1, ou de modèle, ex. 670) lance ce sort de **sa propre liste** au début de son prochain tour, puis joue normalement. Journal : `[Staff] Sort imposé : …`, puis une ligne après le lancer (PV de la cible avant et après, défis invalidés). Pour prouver une mécanique que l'IA ne lance pas (ex. Koulosse 607 → 25972, défi 1014). Refusé hors staff, réglage coupé ou sort hors de sa liste. Fiche d'exemple : `developpement\D1a-84-…\BILAN.md`.
- **Mod (V254, D1a-85)** : la boîte de quantité « Utilisation multiple » est relevée comme fenêtre `popup` (`btnMin`, `inputQty`, `btnMax`, `btnOk` : `ecran-cliquer fenetre=popup element=btnMax` puis `btnOk`) ; un clic sur un emplacement de la fiche d'ensemble ouvre la fenêtre « Équiper » (`ItemList`, grille `gd_items`) : c'est le geste du joueur pour équiper depuis un préréglage (la fiche « Ensembles » couvre le sac, un glisser depuis le sac ne part pas) ; la catégorie et la recherche du sac restent d'un cas à l'autre : cliquer « Tout » (`btnAll`) d'abord ; `couvert=refuser` ne refuse plus un élément non couvert. Fiche : `developpement\D1a-85-…\cas\ecran-d1a85.json` (ses cas sont reportés dans `prereglages.json`, `inventaire-tenues-prereglages.json`, `base-eco.eco.json`, `base-objets.equip.json`).

## Placer un combattant, critique forcé, clé de service (D1a-82, fin, 22/11/2026)

- **`.placer`** (serveur V258, D1a-86 ; même réglage `essai.ouvert` que le mode essai) : `chat texte=".placer <qui> <case>"` pose un combattant sur une case (n° de combattant, ex. -3). Le geste `desenvouter … coller=1` s'en sert pour poser l'ennemi qui joue juste après un désenvoûteur au contact de celui-ci (réglages `commande_placer`, `placer_*` de `gestes_combat.json`). Cas : `effets-005` (`combat-effets.json`, `combat.json`), `combat-defis-boss-0022`.
- **`essai.critique_force`** (V260, D1a-87) : `chat texte=".reglage essai.critique_force true"` (avec `essai.ouvert`, puis `.essai oui`) : tous les sorts lancés par le joueur sont des coups critiques ; `false` à la fin. Cas : `d87-effets-005-critique` (fiche `cas\combat-poisons-critiques.json`, avec les 12 passages `d115-effets-005-NN` du coup normal).
- **Clé de service** (DV.136) : les routes du site (`/site/v1/…`) et du panel (`/admin/v1/…`) demandent la clé de l'API d'administration. Le bot la reçoit **seulement** par `"C:\Program Files\Python314\python.exe" outils\secrets\la variable d\'environnement ASTRESANG_CLE_SERVICE -- <commande du bot>` (variable d'environnement, jamais écrite : ni fiche, ni rapport, ni journal ; masquée dans les messages). Sans la variable, ces cas restent 🤖. Fiche : `cas\cle-de-service.json` (`t8-preparer` d'abord : coupe la 2FA du staff et le captcha **dans la copie** ; puis `launcher-site-0001`) ; `panel.comptes-82-0002` et `panel.staff-82-0008` sont dans `cas\panel.comptes.json` et `cas\panel.staff.json`. Détail : tête de `gestes_lanceur.py`.
- **Fiches reportées** (script `developpement\D1a-82-…\essaisiches-fin
eporter.py`, journal `reportes.json` à côté, copies d'avant dans `_a-supprimer\D1a-82-fiches-fin-avant\`) : 29 cas remplacés (même id) dans 13 fiches (boss, défis de boss, effets, IA, suites, quêtes à vagues, donjons-meca, forge `StatSheet`, panel) et 3 fiches neuves : `combat-tour.json`, `combat-poisons-critiques.json`, `cle-de-service.json`. L'alias d'écran `personnage` vise maintenant `StatSheet` (la fiche du personnage) ; la jauge du bas est `jauge-personnage` (`CharacterInformations`).

## Personnages, joueur de combat et graine (D1a-57, 17/11/2026)

Fiche d'exemple prouvée : **`cas\personae.json`** (10 cas). Schéma : `cas\SCHEMA.md`. Réglages : `personae`, `combat`, `graine` de `reglages.json`.

- **Personnages** (`etant_donne.personnage`, `personae.py`) : `admin` (le compte d'essai gonflé : niveau `personae.admin.niveau` = 200 au premier cas, capital en vitalité, soigné par `.soigner` avant un cas de combat) ; `admin:<classe>[:niveau]` (un personnage de cette classe sur le compte d'essai, **créé par le bot comme le jeu** — message `kvz` — s'il manque : `Essai-sram`, `Essai-eniripsa`…, mis au niveau 200 : pour jouer les sorts d'une classe) ; `neuf[:<classe>]` (**sans triche** : compte `Novice` de rôle 1 créé dans la copie, personnage créé au départ du jeu, niveau 1, sans commande du staff ; `"recreer": true` en forme objet = un nouveau à chaque cas ; au-delà de 6, les plus vieux sont rangés sur le compte 0 de la copie, rien n'est effacé). **Changer de personnage = se reconnecter : mode sans jeu seulement** ; avec le jeu, un cas d'un autre personnage est 🤖. Un compte resté dans un combat ouvert (personnage parti en plein combat) est remis dans ce combat à la connexion : le bot le termine (`.gagner`, ou abandon pour un neuf) avant de changer de personnage.
- **Joueur pressé** (`etant_donne.joueur = "presse"`) : délais `personae.presse.delais` à zéro, marche sans attendre la confirmation du serveur ; attendus jugés après 3 s.
- **Déconnexion et retour** (geste `deconnexion s=2`, sans jeu) : la session se coupe, le même personnage revient ; en combat, le serveur le remet dans le combat (« vuelve al combate ») et `finir` le termine.
- **Deux joueurs sur le même objet** (geste `a-deux geste="recolter element=…"`) : lancer d'abord le second bot (`lancer-bot.cmd <atelier> --sans-client --second`, nom `<atelier>-b`) ; il rejoint la carte (`va`) puis joue le même geste en même temps (ordre `geste <geste>`, que tout bot comprend). Attendu utile : `journal` avec `nombre_max: 1`.
- **Joueur de combat** (`combat.py`) : il **se soigne** sous `combat.soin_sous` (50 % de sa vie ; option `soin_sous=`) avec un sort aux effets `combat.effets_soin` (108, 1109, 81, 143, 2998-3002) ; il **invoque** (effets `combat.effets_invocation` : 181, 180, 1008, 1011 ; une invocation vivante au plus ; un sort d'invocation refusé deux fois n'est plus essayé) et passe le tour de son invocation contrôlable ; il **se place** (`combat.placement` = `auto` : loin des ennemis s'il frappe à distance — portée de ses sorts de dommages ≥ 4 — sur une case d'où il en touche un, sinon au plus près ; `pres`, `loin`) et **recule** s'il finit au contact en joueur à distance. Options de l'ordre ou du geste : `placement=`, `soins=0`, `invoquer=0`, `pret_apres=<s>`.
- **Gestes de combat des fiches** : `combat` (pose un groupe `.monstre` ou prend un groupe de la carte ; `jouer=fin|non` ; `defis=ouvrir|marquer:…|valider:…`), `sort`, `fin-de-tour`, `finir`, `abandon`. Un combat lancé par un cas et pas fini par ses gestes est fini par le joueur avant de juger les attendus. **Un combat perdu ou pas fini avec un attendu raté = 🤖, jamais ❌.**
- **Graine** : après chaque cas qui a combattu (et chaque combat des scénarios `groupes`, `donjon`, `quete`…), le bot lit dans `bases\combats.db` de l'atelier le n° du combat et sa graine (`FightInstance.Dado`, ligne « debut ») : dans le détail du cas (« combat n° 30, graine 2045036516 ») et dans `resultats.json` (`combats[]` : `numero`, `graine`, `gagnant`, `rondes`, `rejeu`). Rejouer (console, sans fenêtre, depuis le dossier Astresang de l'atelier) : la commande `rejeu` notée, `dotnet run --project Astresang.Rejeu -c Release -- <n°> --combats "<atelier>\bases\combats.db" --bases "<atelier>\bases"`. Prouvé : combat n° 30 → « IDENTIQUE, 121 lignes, 41 gestes rejoués ».
- **Fiches de combat traduites** : 14 cas des fiches rangées ont maintenant des gestes jouables (script et liste : `developpement\D1a-57-…\essais\scripts	raduire_fiches_combat.py` ; phrase d'origine gardée dans `quand_origine`, attendu corrigé dans `alors_origine`). Résultats : `developpement\D1a-57-…\BILAN.md`.

## Ce qu'il fait

Le bot est un **proxy** : le jeu lui parle, il parle au serveur, et il peut glisser ses propres messages comme si le joueur avait cliqué. Il ne prend **jamais la souris** (ni celle du responsable du projet ni celle du bureau séparé).

1. **Connexion seule** (prouvée le 28/10/2026 : en jeu 3 à 5 s après la connexion, sans un clic) : dans la **copie** des bases de l'atelier, il donne au compte d'essai (« Testeur ») le rôle 4 (GameMaster, pour `.teleport` et `.oficios`) et une session de lancement neuve ; il attend le serveur de la copie (lancé par le bureau séparé ; depuis D1a-56 il ne le démarre plus lui-même, `serveur.lancer_par_le_bot`) ; il demande un lancement au serveur (`/api/lanzamiento`, comme le launcher) et lance `Dofus.exe` de la copie du jeu en le faisant passer par ses trois relais :
   - **HAAPI** (HTTP) : la configuration du jeu (`config/dofus3.json`) donne l'adresse du serveur de connexion ; le relais y met le port du bot ;
   - **Zaap** (Thrift) : le jeu demande au « launcher » s'il doit se connecter seul (`autoConnectType`) ; le serveur répond 0, le relais répond **2** : c'est **le jeu lui-même** qui choisit le serveur et son dernier personnage, une fois chargé ;
   - **jeu** (le proxy) : le serveur renvoie le jeu vers son port de jeu après le choix du serveur ; le bot réécrit ce port pour garder la main.
   Il refuse de tourner sur les vraies bases (`bases`). Le compte d'essai reçoit dans la copie le **rôle 5** (Administrador) : `.teleport`, `.level`, `.oficios` et `.item` (la clé d'un donjon).
   ⚠️ Ne pas choisir serveur ou personnage **à la place** du jeu pendant qu'il charge (option `--choix-force`, gardée pour essai) : il reste figé sur son écran de chargement (21 %).
2. **Ordres** par la porte de contrôle (TCP local, une ligne par connexion) : `python ordre.py "<ordre>"`.
3. **Scénarios** :
   - `portes` : pour chaque passage connu du serveur (table `InteractiveTeleports`, ceux qu'il a chargés au démarrage), il se téléporte sur la carte de départ (`.teleport <carte>`), marche jusqu'à la porte (à côté pour une porte à cliquer, dessus pour un passage au sol), l'utilise comme un joueur, puis note la carte et la case d'arrivée ;
     - ✅ OK : bonne carte, case marchable, à 3 cases au plus de la case prévue ;
     - ❌ KO : rien ne se passe, mauvaise carte, case non marchable, aucun chemin jusqu'à la porte ;
     - 👀 À voir : bonne carte mais loin de la case prévue.
     Le passage au sol (case sans élément déclaré) : le bot marche dessus, et le jeu demande lui-même à passer en arrivant (`jqi`) ; le bot ne l'envoie qu'en secours, 6 s plus tard (pas encore rencontré en essai : les 30 portes essayées étaient toutes à cliquer).
   - `recolte` : il passe sur chaque carte d'une sous-zone, récolte chaque ressource déclarée sur la carte (marche à côté, clic, attend l'objet), et compare avec les ressources que les données du serveur y placent ; il met d'abord tous les métiers au niveau 200 (`.oficios 200`, dans la copie) pour que rien ne soit hors de portée. Une ressource sans case marchable à côté (d'après les cartes du serveur) est cliquée depuis la case la plus proche et notée 👀 À voir. Les ressources repoussent en 5 min : relancer tout de suite trouve des ressources épuisées (notées À voir).

   - `groupes` : tue N groupes de monstres d'une sous-zone (`zone=445 n=5`, ou `cartes=…`) : il va sur chaque carte, marche à côté du plus petit groupe, l'attaque (`hqa`), se place, déclare « prêt », joue chaque tour comme un joueur simple (voir « Combat »), lit les résultats (gagné, XP, kamas, butin) puis **se repose** le temps que sa vie remonte (1 point par demi-seconde). `niveau=30` met le personnage au niveau 30 (`.level`, copie) et tout son capital en vitalité (comme un joueur dans sa fiche, message `krc`) ; `triche=ligne` essaie une fois un sort « en ligne » lancé hors ligne (le serveur doit le refuser).
     Options de `groupes` pour essayer le choix de la cible (D1a-29) : `ouverture=<sort>:<quoi>,…` lance un sort par tour au début de ses tours (`quoi` : `pres`, `loin`, `egal` pour placer une invocation par rapport à l'ennemi le plus proche ; `moi`, `invoc` pour viser ; `0:rien` pour attendre un tour) ; `passif=1` : il ne fait rien d'autre et passe son tour (finir avec `chat .annuler`, puis `stop`).
   - `donjon id=90` : la clé (`.item`, copie), le gardien (clic « parler », chaque réponse essayée jusqu'à entrer), puis chaque salle (combat gagné = salle suivante) jusqu'à la sortie ; données : `datos\dungeons.json` de l'atelier.
   - `trajet fichier=<nom>` : un trajet écrit à la main, `trajets\<nom>.txt`, une étape par ligne « carte -> action -> sortie » (format des bots à scripts) ; actions `porte <élément>`, `sol <case>`, `bord haut|bas|gauche|droite` (marche au bord tourné vers la sortie, `jqi`, puis `jqk { f2: carte }`), `zaapi <carte>` (`hjc { f2: 1, f3: carte }` : onglet 1 du zaapi, corrigé par D1a-41 le 04/11/2026, avant 10 et refusé par le serveur), `combat` (sortie `=`), `teleport` ; `continuer=1` pour ne pas s'arrêter au premier KO.
   - `quete combats=2414/SOS-C1,2414/SOS-C2 [parler=<pnj>@<carte>]` (D1a-35, D1a-35b) : les combats à vagues d'une quête, le personnage y étant déjà dans la copie des bases (`developpement\D1a-35b-…\essais\serie_quetes.py` l'y met) : va sur la carte, lance le combat comme sa fiche le dit (PNJ, clic, agression), le joue, note. Les alliés d'un combat ne sont pas visés (camp lu dans le bloc du combattant).
   - `portes … retour=1` : après chaque porte réussie, reprend la porte d'en face et vérifie le retour (« À voir » si les données n'en ont pas : porte à sens unique).
   - `sorts [seul=<sort>] [sortie=1]` (D1a-53) : les sorts de `datos\sorts_apprenables.json` : va au PNJ, suit la conversation, vérifie la réponse cachée sans les objets, les donne (`.item`), apprend, lit la base. Option `--sorties <dossier>` de `bot.py` : journaux et rapports ailleurs (lecteur E: plein) ; donner alors `ordre.py --port`.
   - `double` : ouvre un second jeu sur le même personnage avec la même session de lancement ; attendu : le serveur ferme l'ancienne connexion (D1a-43) ou refuse le second lancement.

**Preuves du 29/10/2026** (étape D1a-42b, bureau séparé) : `groupes zone=445 n=5` **5 combats gagnés sur 5** en 2 min 15 (11 h 34 ; refait à 11 h 53 : 5 sur 5) ; `donjon id=90` (Crypte de Kardorim, 5 salles) **fini seul, 7 OK sur 7** (10 h 05 et 11 h 44, vidéo `developpement\D1a-42b-…\essais\preuve-donjon.mp4`) ; `portes zone=445 n=6 retour=1` 9 OK, 1 À voir (sens unique) ; `portes type=-1 n=30` 30 OK ; triche « sort en ligne » refusée par le serveur ; bord de carte OK.

**Preuves du 28/10/2026** (étape D1a-42) : `portes zone=95 n=20` (Cité d'Astrub) 20 OK en 60 s ; `portes zone=95,100 type=-1 n=10` 10 OK ; `recolte zone=445` (Pré d'Incarnam, 13 cartes) 41 ressources sur 41 récoltées (693 objets) en 3 min 31, dont 7 À voir (aucune case marchable à côté).

## Deux bots sur le même serveur (D1b-45)

- **Second bot** : `lancer-bot.cmd <atelier> --second` (après le premier, une fois son serveur prêt : sinon il démarrerait lui aussi le serveur). Compte `Testeur2` et personnage `Essaiun` **créés dans la copie** s'ils manquent (recopiés de `Testeur` et de son personnage, barre de sorts comprise), ports décalés de 50 (`--decalage`), nom `<atelier>-b` (`--suffixe`) : `ordre.py --bot <atelier>-b …`. Fenêtre 960 × 540. Les deux jeux partent de la même copie du client. Deux copies du jeu au plus sur le PC.
- **Gestes envers l'autre joueur** (ordres, chacun à son bot) : `inviter <nom>`, `accepter-groupe [s]`, `groupe <texte>` (canal du groupe), `defier <id du perso>`, `accepter-defi [s]` (accepte puis joue le duel), `combat-resultat [s]`, `chats [depuis]`.
- **Scénario `duo`** (à donner au premier bot) : `ordre.py --bot <atelier> "duo"` (`autre=<nom du 2e>`, `quoi=groupe,chat,duel`, `niveau=N`) : il amène B sur sa carte, l'invite en groupe (B accepte), écrit dans le canal du groupe (B doit la recevoir, puis l'inverse), le défie en duel (B accepte), et les deux jouent le duel jusqu'au bout (l'un gagne, l'autre perd). **Prouvé le 08/11/2026** : 6 OK sur 6 en 51 s (`developpement\D1b-45-…\essais\rapports\`).
- En duel, les deux camps sont lus sur les cases de placement (`kba`) : le signe des identifiants ne dit plus rien (deux joueurs).

## Bot en groupe de 3 ou 4 (1/12 après-midi, D1b-236)

- **Alliés** : `lancer-bot.cmd <atelier> --sans-jeu --allie c` (et `--allie d`) : comptes `Testeur3` / `Testeur4` créés dans la copie, ports décalés de 100 / 150, noms `<atelier>-c` / `-d`. Gestes de fiche (`gestes_groupe.py`) : `personnage valeur=admin:<classe>`, `allie qui=c,d geste="…"`, `groupe-allies qui=c,d`, `allie-combat qui=c role=… [options]` (avant le combat du premier). Fin du cas : résultats des alliés puis ils quittent le groupe (`campagne._groupe_fin`).
- **Options du joueur tactique, éteintes par défaut** : `role=tank|soin|degats`, `allonge=1` (sort de portée ou de PM quand rien n'est à portée), `rapprocher=<m>|1` (bond vers ce monstre), `gestes_groupe=1` (champ « groupe » de `gestes-boss.json`). `combat.py` : `tours_stricts=1` (un tour seulement sur le « à toi » de CE tour ; ni marche, ni sort, ni fin de tour pendant le tour d'un autre : défaut de Kelba).
- Tests : `test_groupe.py` (16). Copies d'avant : `<notes>\bot-testeur-avant-groupe-01-12\`.

## Cas de combat difficiles (D1b-45)

Options valables pour tout scénario qui se bat (`groupes`, `donjon`, `quete`…) :
- **Glyphes** : le bot suit les glyphes posés (`jwe 401`, retirés `310`, déclenchés `306`/`307`) ; ceux de l'autre camp ne se traversent pas, et il ne finit pas son tour dessus (il en sort s'il lui reste des PM). `glyphes=0` : les ignorer ; `bon_glyphe=<sorts>` : les glyphes posés par ces sorts sont à **rejoindre** en fin de tour (glyphe bleu de Torkélonia). Le rapport compte les glyphes ennemis pris.
- **Cibles** : une invocation ennemie est visée d'abord (`invocs=0` pour ne pas le faire) ; `priorite=<modèles de monstres>` ajoute des monstres à abattre d'abord.
- **Distance** : `distance=<modèle>:cac,<modèle>:loin` : ce monstre n'est frappé qu'au contact, ou que de loin.
- **Portée** : un sort à portée non modifiable (bit 64 de `SpellLevels.Flags` absent) ignore les bonus et retraits de portée, comme sur l'officiel (le serveur fait pareil depuis D1b-45).
- **Donjon repris** : si le gardien ramène dans une salle plus loin que la première (salle atteinte après une défaite), le scénario `donjon` reprend de là (`reprise=0` pour exiger la salle 1).

## Lancer (dans le bureau séparé, sans son)

Prérequis : un atelier prêt selon la règle 19 d'`AGENTS.md` (copie de `Astresang` avec `instancia.json`, bases copiées, `Astresang Server.exe` publié, copie du jeu à côté avec son `dotnet\` et `AstresangFix` compilé dedans).

1. Bureau séparé : `reserver`, `demarrer`, puis `lancer` **`outils\bot-testeur\lancer-bot.cmd`** avec l'argument `<atelier>` (puis d'autres options de `bot.py` si besoin). Passer par ce `.cmd` (sur E:) : lancer `python.exe` directement demande l'accord du responsable du projet (profil `astresang` du bureau séparé).
   Lancer d'abord le serveur de l'atelier par le bureau séparé (`lancer` `<atelier>\Astresang Server.exe`) : depuis D1a-56 le bot ne le démarre plus. Le jeu qu'il démarre reste dans le bureau séparé (il hérite de son bureau).
2. Attendre la ligne `EN JEU` dans `journaux\<date>\bot.log` (≈ 15 s après le lancement ; premier démarrage d'une copie du jeu : jusqu'à ~6 min).
3. Donner les ordres depuis n'importe où :
   - `python ordre.py "portes zone=445 n=20"` (ou `cartes=<id>,<id>`, `debut=<rang>`) ;
   - `python ordre.py "recolte zone=445"` (ou `cartes=…`, `oficios=0` pour ne pas toucher aux métiers) ;
   - `python ordre.py attendre` : bloque jusqu'à la fin du scénario et donne le chemin du rapport ;
   - `python ordre.py "groupes zone=445 n=5 niveau=30"`, `"donjon id=90"`, `"trajet fichier=incarnam"`, `double` ;
   - `python ordre.py parler [pnj]` (D1b-08 : parle au PNJ, au premier de la carte sans argument, et rend la question et les réponses offertes sans choisir) puis `repondre <réponse>` (rend la carte chargée ou la question suivante) ;
   - `python ordre.py etat`, `chat <texte>` (une commande du jeu), `va <carte>`, `marche <case>`, `stop`, `recharger` (reprend `combat.py` et `scenarios.py` sans relancer le jeu), `quitter` (ferme le jeu, et le serveur s'il l'a démarré).
   - `python ordre.py "brut jrw <hexa> 25"` : un message forgé (`brut <op> <hexa ou -> [fois] [ms entre deux]`), pour essayer les contrôles du serveur. Le compte d'essai reçoit l'étiquette « compte de test » dans la copie (épargné par la coupure pour paquets impossibles, D1a-30) ; `--vrai-joueur` la retire.
   - ⚠️ **Plusieurs bots en même temps** (une étape par atelier) : toujours `python ordre.py --bot <nom de l'atelier> …` (ou `--port`) ; sans, `ordre.py` refuse dès que deux bots tournent. **Un seul bot par atelier** : ses ports (proxy, relais, porte de contrôle) découlent de `instancia.json`, deux bots sur la même copie se gênent.
   - Le serveur refuse une marche plus rapide que 60 ms par case (V15, réglage `triche.marche_ms_par_case`) : le bot attend 300 ms par case, il passe ce contrôle.
4. Fin : `python ordre.py quitter`, puis `fermer_mes_applis` et `arreter` du bureau séparé.

Options de `bot.py` : `--client` (copie du jeu, défaut : `Cliente 3.6.10.11` à côté de l'atelier), `--compte`, `--second`, `--decalage`, `--suffixe`, `--creer`, `--perso-nom` (D1b-45), `--serveur`, `--langue`, `--largeur`/`--hauteur` (fenêtre du jeu), `--port-proxy`, `--port-controle`, `--connexion-auto` (valeur donnée au jeu, 2), `--sans-jeu`, `--manuel` (le jeu attend un clic sur « Jouer »), `--choix-force`, `--pause-perso`, `--debug-zaap`.

Ports (tous en plus de ceux de la copie, `instancia.json`) : proxy = port de jeu + 5, porte de contrôle = port de jeu + 35, relais HAAPI = HAAPI + 5, relais Zaap = Zaap + 5. Avec `desfase` 100 : 5660, 5690, 8993, 15986.

## Où sont les résultats

- `rapports\<date>-<scénario>\rapport.html` : le tableau, avec filtres ✅ OK / ❌ KO serveur / 🤖 limite du bot / 👀 À voir (D1a-55 : une erreur du bot n'est plus un KO ; un combat perdu par le joueur simple est 🤖) ;
- dans le même dossier : `resultats.json`, `bot.log` (ce que le bot a fait), `trafic.log` (chaque message échangé : sens, code, taille, `BOT` quand c'est lui), `serveur.log` (journal du serveur de la copie pendant le scénario) ;
- `journaux\<date>\` : les mêmes journaux pour toute la séance ; `journaux\ports-<nom>.json` : les ports du dernier bot.

## Fichiers

- `bot.py` : préparation de la copie, lancement, proxy, gestes du joueur (téléporter, marcher, cliquer, passage au sol), porte de contrôle.
- `scenarios.py` : les scénarios et la page du rapport.
- `combat.py` : le combat (ce que le serveur en dit), le joueur de combat (soin, invocation, placement) et la graine (`combats.db`).
- `personae.py` (D1a-57) : les personnages des cas (admin, admin d'une classe, neuf) et le joueur pressé ; D1a-76 : changement de personnage avec le jeu (relance).
- `gestes_plus.py` (D1a-76) : parler, banque, déposer, utiliser un objet, envoyer, échange, groupe et combat à deux, salle, défi précis.
- `gestes_combat.py`, `gestes_combat.json` (D1a-78) : déplacer, frapper, conduite, invoquer, cibles d'un défi.
- `gestes_objets.py` (D1a-80) : équiper, HDV, coffre de guilde, contacts, redémarrer le serveur, inventaire (souris), clic, touche, fermer les fenêtres (réglages : section `gestes_objets` de `gestes_combat.json`).
- `ecran.py`, `ocr.ps1`, `verifier_ecran.py` (D1a-78, D1a-79) : ce qui se voit à l'écran (mod `EtatFenetres`), OCR de secours.
- `gestes_ecran.py`, `gestes_ecran.json` (D1a-81) : gestes d'écran joués par le mod (ouvrir, cliquer, survoler, cocher, taper, glisser, fermer), sans souris.
- `trajets\*.txt` : les trajets écrits à la main (`incarnam.txt`, `bonta-zaapi.txt`).
- `carte.py` : géométrie des cases (MapPoint), chemins (A*), données du monde lues dans l'atelier.
- `proto.py` : lecture et écriture des messages (enveloppes, varints).
- `ordre.py` : envoie un ordre au bot.
- `lancer-bot.cmd` : lance `bot.py` (à donner à `lancer` du bureau séparé).
- `campagne.py` (D1a-55) : la campagne de fiches de cas (gestes, attendus, verdicts, résumé).
- `config.py`, `reglages.json`, `textes.json` (D1a-55) : réglages et textes sortis du code.
- `cas\` (D1a-55) : `SCHEMA.md`, `exemple.json`, les fiches (`portes.json`, `recolte.json`), `fabriquer.py`, `verifier.py`, `textes_extraire.py`.

## Combat : comment le bot joue

- Le joueur simple : sur chaque « à toi » (`jyj`) dont le tour annoncé (`jzc`) est bien le sien, il lance le sort de classe le plus cher qui touche l'ennemi le plus proche (portée, « en ligne », ligne de vue recopiée du serveur, lancers par tour et par cible ; le coup de poing en dernier), sinon il marche (4 directions, cases de l'arène, sans traverser personne) vers une case d'où il touche, puis passe son tour (`jxy`). Le jeu, derrière le proxy, accuse lui-même ce que le serveur attend (`jwz`, `jti`).
- **Le jeu passe parfois seul le tour quand c'est le bot qui joue** : au début d'un tour qui suit un tour où le bot a dépensé ses PA, il envoie lui-même « fin de tour » (`jxy`) 15 ms après le « à toi » (vu le 29/10, plusieurs fois par combat). Le bot retient ce message (il pilote le combat) et le compte dans le rapport (« le jeu a voulu passer seul N tours ») ; `--laisser-passer` le laisse partir. **Ce n'est pas un bug du jeu pour un joueur** (vérifié à la souris le 30/10/2026, étape D1a-16, combat n°8 de `developpement\D1a-16-…\essais\combats-preuve.db`) : tout dépensé puis « Fin de tour », PA seuls dépensés, tout dépensé et tour laissé à l'horloge : 3 tours sur 3 gardés. Ça vient de ce que le bot joue dans le dos du jeu, qui ne sait pas que le tour a été fini sans lui.
- **Ses vrais points (D1a-51)** : la fiche que le serveur envoie au personnage (`jxw`) fait foi pour ses PA, ses PM (caractéristiques 1 et 23, valeur absolue) et sa portée (19, base + équipement + embrujo) ; le journal écrit « tour N : x PA, y PM, portée z ». La portée peut passer sous la portée minimale d'un sort : il n'est alors plus lançable.
- Garde-fou : six tours de suite sans pouvoir ni frapper ni avancer → abandon du combat (`kme`), noté « BLOQUÉ ». Un tour vide parce que les monstres ont retiré PA, PM ou portée ne compte pas : il est compté à part dans le rapport (« tour(s) sans rien pouvoir faire »), et le combat va jusqu'au délai (600 s).
- Une défaite ou un combat annulé laisse le personnage blessé pour le combat suivant : pour comparer, une séance par donjon, personnage remis à neuf jeu fermé (`developpement\D1a-51-…\essais\serie.py`).
- Messages lus : `kmp`/`kmu` (un combat commence), `kba` placement, `jzu` équipes, `jxg`/`jxb` combattants (case, PA, PM), `kmk` placés, `jrk` carte du combat, `jyy` barre de sorts, `jzc`/`jyj`/`jyt` tours, `jsj` marches, `jwe` actions (103 mort, 300/303 lancer, 4 téléportation `f35`, 8 échange `f2`, poussée `f38`, dommages `f40`, invocations), `kuq`/`jxw` vie, `kuf` fin, `jyg` résultats.

## Cases et poissons (D1a-34)

Quand l'atelier a `datos\map_marche_cells.json`, le bot suit cette liste complète ; il connaît aussi les poissons par leur type (`habilidades` de `recursos`). Une ressource récoltée à distance reste notée « À voir », pêche normale comprise (on pêche depuis la rive).

## Donjons à vagues (D1a-33)

`groupes cartes=<salle> n=1` joue la salle d'un donjon à vagues. Le bot évite ce que le serveur annonce Invulnérable (état 56, lu dans `jxm` / `jya`), change de sort quand le serveur en refuse un, oublie à chaque tour les cases où la marche est refusée et ne va pas au contact sans PA pour frapper. Un donjon sans gardien à l'entrée (`donjon id=164`) est noté « À voir » et on entre directement. Un personnage de plus de 100 000 PV ne se repose que sous 20 % de sa vie.

Pour un personnage renforcé : le changer dans la copie des bases, jeu fermé (`developpement\D1a-33-…\essais\preparer_perso.py`), et ne pas passer `niveau=` : `.level` remet les caractéristiques à zéro.

## Limites connues

- Une séance de plus de 30 min n'a pas pu être menée au bout le 29/10 (bureau séparé partagé par six étapes, éteint par « tests automatiques » à 12 h 07) : séances de 10 à 15 min sans souci de connexion.
- Aucun passage au sol sans élément déclaré rencontré (60 passages « type -1 » essayés : tous à cliquer).
- Le joueur de combat se soigne, invoque et se place (D1a-57) mais ne se protège pas (boucliers, états) et ne suit pas de défi précis (finir sur sa case, achever un monstre désigné…).
- Il ne joue aucune mécanique de boss.
- La pub de Process Lasso s'ouvre dans le bureau séparé et cache le centre de l'écran sur les captures (sans gêner le bot).
- `Player.log` d'Unity (`%USERPROFILE%\AppData\LocalLow\Ankama\Dofus\`) est commun à toutes les copies du jeu.

## Ce qu'il faut savoir (protocole)

- Messages du client : `f2 { f1 { type_url, contenu }, f2: -1 }` ; du serveur : `f1 {…}` (poussé) ou `f3 {…, id}` (réponse). Marcher : `jrw { f1 carte, f2 [orientation << 12 | case] }` ; demander à passer : `jqi` (réponse `jsq`, que le bot avale quand c'est lui qui a demandé) ; cliquer un élément : `iwo { f1 instance, f2 élément }` ; chat et commandes : `ktm { f2 texte, f3 canal }` ; choisir un personnage : `kvw { f1 id }`.
- Le serveur décrit la carte dans `jss` : acteurs (`f5`, le joueur d'abord), éléments (`f11` : élément, type, habilités actives `f4` ou éteintes `f3`) et leur place (`f15` : case, état).
- À la connexion, le serveur renvoie le jeu vers son port de jeu (message `SelectedServerData`) : le bot réécrit ce port pour que la suite passe aussi par lui.

## Donjons à mécanique (D1a-38)

`donjon id=<n>` lit `datos\meca-donjon\parcours.json` de l'atelier : il suit les salles de combat du parcours, va à la carte du gardien (`entree`), clique la grille à clef (`porte`) et traverse les couloirs par le plus court chemin (passages et leviers à dalles), sans tomber dans les trous. Trous, échelles et suites de leviers se prouvent par un trajet écrit (`developpement\D1a-38-…\essais\trajets\`). Le joueur simple peut courir sans fin après un monstre qui recule : `ordre.py --bot <atelier> "chat .gagner"` finit le combat.

## Ajouté par D1a-89 (lot J20, 22/11/2026)

**Mémoire.** Les cases des cartes sont gardées en bits et décodées carte par carte (carte.py) : un bot sans jeu en jeu
pèse environ 60 à 100 Mo au lieu de 920. Lu au lancement du bot : `recharger` ne suffit pas pour en profiter.

**Joueur de combat « tactique »** (`tactique.py`, `debloquer.py`). À demander : option `joueur=tactique` d'un ordre ou
d'un geste (`combat`, `salle`, `donjon`, `finir`) ; sans elle, le joueur simple joue comme avant (`combat.joueur`).
- Il choisit case, sort et cible par les dommages estimés, compte le tacle, se renforce, se soigne, invoque, finit à l'abri.
- Un monstre fermé (invulnérable, 100 % partout) est ouvert d'après ses propres sorts : le pousser, lui pousser quelqu'un
  dessus, le faire frapper par une invocation, au contact, à distance, dans un élément, lui retirer des PA ou des PM.
  Un geste qui n'est pas dans les données (glyphe, placement, énigme) n'est pas su : voir le bilan de D1a-89.
- Tenue `equiper tenue=donjon200` : objets de niveau 200 qu'un joueur peut avoir, donnés par le staff.
- Entre deux salles : `manger=24002` (il mange au lieu de se reposer 5 minutes).
- Un donjon gagné ainsi garde ses aides à côté du verdict : personnage et objets donnés par le staff, jamais `.gagner`.
- Un combattant annoncé mort que le serveur fait rejouer arrête le combat : ❌ (défaut du serveur), plus 🤖.

**Protections passées comme un joueur** (`protections.py`). Ne plus couper `pin.actif` ni `agression.actif` dans une fiche.
- Code PIN : le bot tape le PIN d'essai du compte (calculé, jamais écrit) et refait le geste une fois.
- Agression : visé au début d'un cas, il s'en va avant l'attaque ; pendant les gestes, il laisse le serveur attaquer.

**Compte normal, personnage neuf** (`gestes_neuf.py`) : aucune commande du staff.
- `voyager carte=<n> [cartes_max=]` : à pied, bord après bord (un cas « neuf » d'une autre carte le fait seul).
- `chasser [combats=1] [cartes_max=10] [marge=1.5]` : trouve un groupe à sa portée, l'attaque, le bat.

**Gestes demandés par D1a-90.**
- `parler pnj=<n> rang=<n>` ou `case=<n>` : le n-ième PNJ identique de la carte (ordre du serveur), ou celui de cette case.
- `poser-etat etat=<n> [sort=] [cible=] [tours=6] [si_absent=bot|a-voir|ok]` : met l'état sur soi par un sort de la barre
  (pas d'écriture en base, pas de staff). Non sus : 707 (Téléfrag) et 5554.

## Ce que V312-V321 change pour le bot (D1b-228, 26/11/2026)

- **Copie à régler avant une campagne** (`developpement\D1b-228-campagne-bot\essais\regler-copie.py`, copie seulement) :
  `journal_staff.compte_fondateur` = 2 (depuis V318, un compte de test au rôle 5 n'a plus les droits « Fondateur seul » :
  `.reglage` refusé) et `tutoriel.mode` = `jamais` (depuis V321, un personnage créé naît dans le tutoriel ; le jeu garde
  l'interface du tutoriel après une téléportation du staff : gestes d'écran ratés).
- **Vie des personnages gonflés** : depuis V316 (Oméga), un niveau 1889 a la vie d'un 200 (~5 000 PV). Pour un combat
  dur : geste `renforcer vitalite=40000` en tête (sans jeu). Exemple : fiche `cas\d228-rejeu.json`.
- **Gardien d'un donjon** : `passer_le_gardien` (scenarios.py) prend le PNJ déclaré dans `datos\entrees_donjons.json` de
  l'atelier, plus le premier PNJ de la carte (Cave du Toxoliath : 2555 avant le gardien 2445).
- **Fiches remises à jour** (26/11, relu ; anciennes à côté en `<fiche>.avant-20261126-d1b228.json`, clé
  `maj_d1b228` dans chaque cas changé) : `donjons-acces` (nom français « Crypte de Kardorim »), `banque-coffre` (0001, 0002 :
  différence au lieu d'un total ; 0003 : guildalogemme), `panel.comptes-82-0003` (retiré : le fondateur crée librement),
  `prereglages` (0001, 0003 : création puis renommage), `tenues-d1b60` (0004 : nettoie sa tenue d'essai ; 0009 : garde une
  seule tenue), `client.textes-82-0002` (valeur par défaut = pas de ligne). Rejoués : 8 ✅.
- **À savoir** : deux bots sur la même copie se gênent quand une fiche crée un nom fixe (guilde « EssaisBanquier »,
  « EssaisPercoXp ») ; `.coffre` chez le banquier ne s'ouvre qu'avec le jeu (le serveur attend que le jeu confirme la
  fermeture de la banque).

## Boutique d'un marchand PNJ (D1b-250, 29/11/2026)

- Geste `boutique pnj=<n°> [action=1|11] [rang=|case=] [acheter=1] [objet=<n°>|moins-cher|premier] [vide=ko|ok] [zero=ko|ok]`
  (`gestes_boutique.py`, réglages et textes `gestes_boutique.json`) : clic « Acheter » (`iov`), lit le catalogue (`kbd` :
  objets, prix, monnaie), ❌ sur un texte à la place (boutique vide ou masquée) ou un prix à 0 (sauf `zero=ok`) ; achète
  1 exemplaire (`kea`), donne la monnaie manquante par le staff (`.item`, `.kamas`, notés en aide) et vérifie dans la copie
  des bases : kamas ou pile de monnaie baissés du prix exact, objet +1 au sac ; ferme (`kla`). Marche sans jeu et avec le jeu.
- Fiche : `developpement\D1b-250-marchands\cas\marchands.json` (les 121 placements de D1a-90). Sans jeu 107 ✅ / 14 ❌ ;
  échantillon de 13 cas avec le jeu : 13/13 d'accord.

## Second bot resté dehors (D1b-253, 29/11/2026)

- `ordre_au_second` (campagne.py) : si le second répond « pas de session de jeu » (serveur redémarré par un cas d'avant sans `second=1`), il reçoit `geste reconnecter` puis l'ordre est refait une fois (réglage `personae.second.reconnecter_si_dehors`, délai `personae.second.retour_s`). Avant : 🤖 sur tous les cas à deux qui suivaient (panel.staff-82-0003, -0004). Copie d'avant : `<notes>\D1b-253-bot-avant\`.
- Fiches `cas\panel.staff.json` : préparations de 0005 et 0007 en gestes `base-ecrire` (malus d'avant levé, malus posé), 0001 (muet 1 min) mis en dernier ; copie d'avant `cas\panel.staff.avant-20261129-d1b253.json`. `cas\panel.panel.json` inchangé.

## Sort imposé pas relancé au 2e combat (D1b-233, 29/11/2026)

- `remettre_plus` (gestes_combat.py) remet aussi `_lances_gc` (les lancers du tour, rangés par n° de tour) : avant, au tour 1 du combat suivant, le bot croyait avoir déjà lancé le sort (1 par tour) et ne l'envoyait pas (« pas lancé (portée, PA ou refus du serveur) », ex. 12907 de d115-effets-005-02 à -12). Copie d'avant : `developpement\D1b-233-etapes-bloquees\essais\avant-bot2\`.


## Catalogue des portes refait (D1b-233q, 29/11/2026)

- `cas\portes.json` venait du 19/11 (atelier D1b-82), avec des destinations Giny retirées par D1b-137 (pas de licence). Campagne D1a-55 : 157 KO et 180 à voir, aucun défaut serveur.
- 337 attendus corrigés, chacun avec une note D1b-233q : destination du client 3.6 (58), habileté des ascenseurs (3), jumeaux en `actif: false` (34), portes à condition attendues refusées (21), sens unique (3), entrées refaites (4), sans source en verdict humain (39), case d'arrivée du serveur (175).
- Copie d'avant : `<notes>\D1b-233-etapes-bloquees\essais\portes.json.avant-d233q` (SHA256 2c3b5d92…). Détail : `essais\agents\portes-ko.md`.

## Puits des Songes (D1b-284, 30/11/2026)

- `utiliser … ouvert=<code>` écoute maintenant tout code d'ouverture (`gestes_plus.ecouter`), pas seulement ceux de `campagne.ops_evenements` : `utiliser element=539616 competence=184 case=370 ouvert=iyj garder=1` ouvre la fenêtre du puits des Songes.
- Intensité et graine d'un songe : `envoyer op=ixf f1.3=<1 à 10> [f1.1="<graine>"] attendre=izg`. Fiche `cas\songes.json` (7 cas, sans jeu 7/7 le 30/11 ; copie d'avant `cas\songes.avant-20261130-d1b284.json`).

## Gestes à deux du Kolizéum (D1b-298b, 01/12/2026)
- `gestes_ligues.py` : geste **`jouer-ici [attente_s=15]`** = le premier bot attend un combat sans monstre (Kolizéum, agression), s'y place, se déclare prêt et le joue jusqu'au bout (le second : `second-combat auto=0 passif=1`). Les inscriptions se font avec `envoyer op=lsm [f1=1]`, `envoyer op=luy f2=1` (+ `second geste="envoyer …"`), la sortie de file avec `envoyer op=lte` (sans elle, un cas laisse les bots dans la file du suivant).
- Fiche `cas\systemes-v1.json` corrigée (copie d'avant : `systemes-v1.avant-D1b-298b.json`) : Kolizéum, compagnons-0003, alignement-0001, changement de classe 0004/5/7/10 (classes neuves pour ne pas dépendre du Crâ déjà changé), montures-0005 (réglage posé dans `reglages.db` serveur arrêté).
- **`traverser_glyphes=1`** (D1b-298c, option de `combat`/`second-combat`, éteinte par défaut) : sur un glyphe ennemi sans case libre à portée, le bot traverse les autres glyphes ennemis pour en sortir (glyphes de fin de tour 402 : seul y finir son tour frappe, ex. gardien 5682 du Marché de Kelba). Gardiens des anomalies 5781, 5662, 5687, 5682 ajoutés à `gestes-boss.json`.

## Réglages posés en base : geste `reglage-base` (01/12/2026)

Depuis D1b-224, le compte d'essai du bot n'a plus `.reglage` (droit `serveur.regler`). Le bot écrit donc le réglage
dans `bases\reglages.db` **de la copie** (refus sous `bases` ou hors d'un atelier `\ateliers\`),
puis la copie redémarre (`.redemarrage 0`, droit `serveur.piloter` gardé) : le serveur ne lit cette base qu'au démarrage.
Code `gestes_reglages.py`, réglages `gestes_reglages.json`, tests `test_reglages_base.py`.

- Dans une fiche : `reglage-base cle=essai.ouvert valeur=true` (ou objet `{"geste": "reglage-base", "cle": …, "valeur": …}`).
  `valeur=defaut` retire la ligne ; oui/non deviennent true/false. Même valeur déjà en base : pas de redémarrage.
  Plusieurs réglages à la suite : tous en `redemarrer=non` sauf le dernier (un seul redémarrage).
- `redemarrer=non` : écrit seulement ; la copie redémarre au début du cas suivant (pour les remises en fin de cas).
- Après le redémarrage, le bot revient en jeu (le second aussi s'il est là, `second=auto|1|0`) et lit le journal :
  « Valeur ignorée … : <clé> = … » donne 🤖 (écrire la valeur comme le serveur la range).
- Mode sans jeu seulement pour un réglage qui change. Avec le jeu : poser avant le démarrage du serveur de la copie,
  `python gestes_reglages.py <atelier> cle=valeur [cle=valeur …]` (ou `--liste`) ; sinon 🤖 « posé en base, redémarre
  la copie puis rejoue ».
- Fiches : les 168 `.reglage` des listes `quand` de 42 fiches remplacés (copies d'avant dans
  `<notes>\bot-testeur-avant-reglage-base-01-12\cas`) ; `panel.comptes` 0004 : les deux attendus « journal
  contient .reglage … » deviennent une lecture de la base `reglages`. Laissés : `quand_origine`, notes, et
  `ia.boss_visent_dresseur <numéro du boss>` (modèle sans valeur). Les fiches qui testaient la commande `.reglage`
  elle-même (panel) prouvent maintenant le réglage par la base, plus le droit.
