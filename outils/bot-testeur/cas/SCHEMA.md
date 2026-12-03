# Fiches de cas du bot testeur : le schéma (version 1)

Écrit par l'étape D1a-55 le 17/11/2026. Exemple complet : `exemple.json` (même dossier).
Une **fiche** = un fichier JSON par catégorie du jeu (`portes.json`, `recolte.json`, `combat-effets.json`…).
Elle dit **tous les cas** de la catégorie : c'est la liste qu'une catégorie doit passer pour être « finie »
(voir `docs/DEVELOPPER.md`). Le bot la joue avec `campagne <catégorie>` (mode d'emploi : `..\LISEZ-MOI.md`).

Il reprend la forme provisoire de `developpement\conversation-principale\MISSION-COMMUN.md` : **mêmes noms de champs**,
une fiche écrite avec cette forme reste valable. Ce qui est en plus est facultatif.

## Le fichier

```json
{
  "schema": 1,
  "categorie": "portes",
  "section": "monde.portes",
  "titre": "Portes et passages entre cartes",
  "fabrique": {"par": "cas/fabriquer.py portes", "le": "2026-11-17", "source": "world.db InteractiveTeleports (Enabled=1)", "fige": true},
  "cas": [ { "...": "un cas, voir plus bas" } ]
}
```

| Champ | Obligatoire | Sens |
|---|---|---|
| `categorie` | oui | nom court, celui de `campagne <categorie>` et du fichier |
| `section` | oui | la partie du plan (`base-combat.effets`, `monde.portes`…) |
| `cas` | oui | la liste des cas |
| `schema` | non | version du schéma (1) |
| `titre` | non | titre lisible du rapport |
| `fabrique` | non | d'où vient la fiche : script, date, source des données, `fige` (true = on ne la refabrique plus, on la corrige à la main) |

## Un cas

```json
{
  "id": "portes-0001",
  "titre": "La porte 509759 de la carte 83886090 mène à la carte 188745223",
  "etant_donne": {"personnage": "admin", "carte": 83886090, "monstres": [], "objets": [], "quete": null},
  "quand": ["porte element=509759 habilite=114 case=465"],
  "alors": [
    {"type": "carte", "egal": 188745223},
    {"type": "case", "pres_de": 517, "ecart_max": 3, "marchable": true, "si_echec": "a-voir"},
    {"type": "base", "requete": "SELECT MapId FROM Characters WHERE Id = :perso", "attendu": 188745223},
    {"type": "journal", "contient": "[Teleport] Elemento 509759: 83886090 -> 188745223"}
  ],
  "mode": "avec-jeu",
  "preuve_serveur": "journal [Teleport] + Characters.MapId",
  "source": "InteractiveTeleports (carte 83886090, élément 509759)",
  "graine": null,
  "zone": 95
}
```

| Champ | Obligatoire | Sens |
|---|---|---|
| `id` | oui | unique dans la fiche, `<categorie>-NNNN` de préférence ; **ne change jamais** (les rapports s'y réfèrent) |
| `titre` | oui | une phrase : ce qui doit arriver |
| `etant_donne` | oui | l'état de départ (voir ci-dessous) |
| `quand` | oui | la suite des gestes (voir « Gestes ») |
| `alors` | oui | les attendus (voir « Attendus ») ; **au moins un vérifié côté serveur** (`base` ou `journal`) |
| `mode` | oui | `avec-jeu` (le vrai jeu dans le bureau séparé), `sans-jeu` (le bot parle seul au serveur, étape 2 du bot), `humain` (seul un humain peut juger : jamais joué, compté à part, une ligne dans `developpement\ESSAIS-BETA.md`) |
| `preuve_serveur` | oui | ce qui prouve le cas côté serveur : test xUnit (`Nom.Du.Test`), banc `Astresang Rejeu --autotest-…`, ligne de journal, table |
| `source` | oui | d'où vient le cas (bilan d'étape, table, fichier de données) |
| `graine` | non | graine du hasard (combat) pour rejouer pareil ; `null` sinon. Depuis D1a-57, le bot note de lui-même dans le rapport la graine de **chaque combat joué** (lue dans `bases\combats.db` de l'atelier) et la commande qui le rejoue (`Astresang Rejeu`) |
| `journal_depuis` | non | `"preparation"` : l'attendu `journal` lit aussi ce que le serveur a écrit pendant la préparation (création d'un personnage neuf) |
| `zone` | non | sous-zone (`SubAreaId`) : filtre `zone=` de la campagne |
| `etiquettes` | non | mots libres : filtre `etiquette=` |
| `actif` | non | `false` = cas retiré (gardé dans la fiche, jamais joué, compté à part) |
| `note` | non | remarque libre |

### `etant_donne`

| Clé | Sens | Fait par le bot (campagne) |
|---|---|---|
| `personnage` | `admin` (compte d'essai gonflé : rôle 5 dans la copie, niveau `personae.admin.niveau`) ; `admin:<classe>[:niveau]` (un personnage de cette classe sur le compte d'essai, créé s'il manque, niveau 200 par défaut) ; `neuf[:<classe>]` (sans triche : compte sans droit, créé au départ du jeu, niveau 1) ; objet `{"type", "classe", "sexe", "niveau", "recreer"}` | D1a-57 (`personae.py`). Changer de personnage = se reconnecter : **mode sans jeu seulement** ; avec le jeu, un autre personnage que celui du bot = 🤖. Un neuf n'a ni téléportation, ni objets, ni métiers, ni quête posés (🤖 si le cas en demande) |
| `joueur` | `normal` (défaut) ou `presse` : le joueur pressé enchaîne ses gestes sans attendre la confirmation du serveur | D1a-57 ; attendus jugés après `personae.presse.attente_finale_s` |
| `carte` | carte de départ | `.teleport <carte>` |
| `case` | case de départ (facultatif) | marche jusqu'à elle (confirmée par le serveur) |
| `objets` | `[{"objet": 289, "quantite": 1}]` donnés avant | `.item <objet> <quantite>` |
| `metiers` | niveau de tous les métiers (`200`) | `.oficios <niveau>`, une fois par séance |
| `monstres` | modèles de monstres attendus sur la carte (combat) | noté (le geste `combat monstre=` pose le groupe) |
| `quete` | `{"quete": id, "etape": id, "etapes_a_finir": n}`, un n° de quête, ou `null` | D1a-57 : `.quete zero`, `.quete donner`, puis `.quete finir` jusqu'à l'étape voulue (compte admin) ; 🤖 si l'étape n'est pas atteinte |

## Gestes (`quand`)

Chaque geste est **soit une chaîne** `"<geste> clé=valeur clé=valeur"` (comme un ordre de `ordre.py`), **soit un objet**
`{"geste": "<geste>", "clé": valeur}`. Une phrase libre (forme provisoire, « lancer le sort 1234 sur le monstre ») est
gardée telle quelle : le bot la note 🤖 « geste inconnu du bot » tant qu'il ne sait pas la jouer (le cas reste valable
pour le mode `sans-jeu` ou un humain).

| Geste | Clés | Ce que fait le bot |
|---|---|---|
| `teleport` | `carte` | `.teleport`, attend la carte chargée |
| `marche` | `case` | marche ; **faite seulement si le serveur la confirme** (message `jsj` sur la case visée) |
| `porte` | `element`, `habilite`, `case` | élément déclaré sur la carte : marche à côté puis clic ; sinon passage au sol (marche dessus, `jqi` en secours) ; attend le changement de carte. `de_loin=ok` (D1b-82) : la porte n'a aucune case marchable collée, le bot s'approche au plus près (comme le jeu ; le serveur ne mesure pas la distance d'une porte) |
| `recolter` | `element` | marche à côté de la ressource (au plus près sinon : 👀), clic, attend le geste (`iwn`) et l'objet (`itn`) ; `de_loin=ok` (D1b-52) : la fiche sait que la ressource n'a aucune case marchable autour, la récolte au plus près est notée dans le mode, pas en 👀 |
| `deux-recoltes` | `element`, `puis` | D1b-87 : marche à côté de `element`, clique, et pendant son geste clique `puis` (joueur pressé, jeu modifié) ; KO si le serveur lance un 2e geste (`iwn` de `puis`) ; puis attend l'objet de la 1re. Délai `delais.deux_recoltes_second_s` (1,5 s) |
| `bord` | `cote` (`droite`, `gauche`, `haut`, `bas`), `case` | D1b-52 : quitte la carte par ce bord comme le jeu (marche jusqu'à la case du bord, tournée vers la sortie, `jqi`, `jqk`), attend la carte voisine (D1b-82 : la voisine demandée est celle du client, `map_neighbours.json`, puis MapScrolls ; toute nouvelle carte est acceptée, le serveur pouvant la corriger). `case=` choisit la case du bord (celle qui fait arriver dans la bonne partie de la voisine). Pour entrer sur une carte comme un joueur quand `.teleport` pose ailleurs. Réglages `campagne.bord` |
| `chat` | `texte` | une ligne de chat ou une commande du jeu |
| `attendre` | `s` | une pause |

| `combat` | `monstre`, `nombre`, `grade` (groupe posé par `.monstre`, compte admin) ou `groupe=petit\|grand` (un groupe de la carte) ; `jouer=fin\|non` ; options du joueur : `placement=auto\|pres\|loin`, `soins=0`, `soin_sous=0.5`, `invoquer=0`, `pret_apres=<s>` ; `defis=ouvrir\|marquer:<premier\|second\|n°>\|valider:<…>` | attaque le groupe (`hqa`), se place, se déclare prêt ; `jouer=fin` (défaut) : le joueur de combat le joue jusqu'au bout ; `jouer=non` : la main revient aux gestes suivants à son premier tour. Un combat perdu ou pas fini avec un attendu raté = 🤖 |
| `sort` | `sort`, `cible=ennemi\|ennemi:<modèle>\|moi\|invocation\|allie\|case:<n>`, `fois` | à son tour : marche jusqu'à une case d'où le sort porte, le lance (`jwh`) ; refusé = 👀 (🤖 si le sort n'est pas dans sa barre) |
| `fin-de-tour` | `tours` (1) | passe son tour (`jxy`) et attend qu'il revienne (ou la fin du combat) |
| `finir` | options du joueur | le joueur de combat joue le combat en cours jusqu'au bout (fait aussi d'office à la fin d'un cas qui a lancé un combat, `campagne.combat_a_la_fin`) |
| `abandon` | — | abandonne le combat (`kme`) |
| `deconnexion` | `s` (2) | la session se coupe puis le même personnage revient (sans jeu) ; en combat, la reprise est acceptée (`kvc`, `kvd`, `kwb`) |
| `a-deux` | `geste="<geste>"`, `decalage` | le second bot (`--second`) rejoint la carte, puis les deux jouent le même geste en même temps |
| `variante` | `sort` | hors combat, choisit la variante d'une paire de sorts (message `hmt { f1: sort }`, réponse `hng` attendue ; réglages `campagne.variante`) ; à faire avant tout sort de variante (depuis V129, le serveur refuse un sort non porté) |
| `utiliser` | `element`, `competence`, `case` (si l'élément n'est pas déclaré), `recette` (objet à fabriquer), `forcer=1` | D1b-76 : marche à côté de l'élément, le clique avec la compétence (instance déclarée par le serveur), attend l'atelier ouvert (`kgq`) ; avec `recette=` : choisit la recette (`kew`), fabrique (`kep`), attend le résultat (`kdr`, vide = refusée), ferme (`kla`). Compétence non déclarée sur l'élément = ❌ (un joueur ne pourrait pas cliquer) ; `forcer=1` (sans jeu) clique quand même avec l'instance que le serveur calculerait, et un refus devient 👀. Ingrédients : `etant_donne.objets`. Attendus utiles : `journal` « [Workshop] Element … opened with skill … » et « [Workshop] Crafted 1 x … » (le résultat n'arrive pas par `itn` : pas d'attendu `objet`) |

### Gestes ajoutés par D1a-76 (`gestes_plus.py`, réglages `campagne.gestes_plus`) — reportés ici par D1a-79

| Geste | Clés | Ce que fait le bot |
|---|---|---|
| `parler` | `pnj` (n° du PNJ), `reponse`, `reponses=a,b`, `absente=ko\|a-voir\|ok` | marche à côté du PNJ de la carte, lui parle (`iov`), attend sa question (`ios`), donne les réponses (`ioy`) seulement si le serveur les propose (sinon ❌) ; une réponse qui lance un combat est suivie |
| `repondre` · `fermer` | `reponse` · — | répond au dialogue ouvert · ferme la fenêtre ouverte (`kla` ; ne ferme pas la forge ni l'HDV côté jeu) |
| `banque` | `carte` | va chez un banquier (`campagne.gestes_plus.banque.carte` s'il n'y en a pas sur la carte), « Je voudrais consulter mon coffre », attend `kci` |
| `deposer` · `kamas` | `objet`, `quantite=<n>\|tout` · `montant=<±n>` | `kcr { f1: quantité, f2: uid }` dans la fenêtre ouverte (banque, coffre de guilde, échange) ; l'uid vient de la copie des bases (`CharacterItems`, sac 63) · `kee` |
| `utiliser-objet` | `objet`, `fois` (1) | double clic dans le sac : `iuu { f3: uid }` (`ItemUseHandler`) |
| `envoyer` | `op`, `fN=<valeur>`…, `attendre=<code>`, `s`, `apres_s` | un message du jeu tel quel ; valeurs : entier, `uid:<objet>` (la pile la plus ancienne), `moi`, `second`, `carte`, texte entre guillemets ; `attendre=` ne voit que les codes de `campagne.ops_evenements` (D1a-79 : `lyu`, `kby`, `kdw`, `kes`, `kcq`, `kgl`, `iry` ajoutés). Équiper un objet : `envoyer op=iuk f1=1 f2=uid:<objet> f3=<position>` (D1b-98 : `isi` n'existe plus) |
| `second` · `second-etat` | `geste="<geste>"`, `verdict=ignorer` | le second bot (`--second`) joue seul un geste ; son verdict compte · lit son personnage et son nom |
| `echange` · `echange-accepter` · `echange-valider` | `accepter=0` | le second vient, `kbl { f1: second, f3: 1 }`, il accepte (`kgi`) ; « Valider » `kep { f1: 1 }` (`kgt`) |
| `groupe` · `quitter-groupe` | `ici=0` | le second vient, invitation `ime` par son nom, il accepte (`ijx`) · il quitte (`inh`) ; fait d'office à la fin du cas (`groupe.quitter_a_la_fin`), **même quand un geste a raté** (D1a-79) |
| `second-combat` | `passif=1`, `abandon=placement\|tour`, `pret_apres=` | avant le `combat` du premier : le second entre avec lui (`CombatsGroupe`) et y joue ; son résultat est noté |
| `salle` | `boss=<modèle>`, `jouer=non\|fin` | dans la salle (carte du cas), attaque le groupe qui contient le boss |
| `combat … defis=choisir:<n°>` | `essais` (20) | le défi voulu : s'il n'est pas proposé, le combat est annulé (`.annuler`) et relancé (🤖 « jamais proposé » sinon) ; option `immobile=1` : le joueur de combat ne marche jamais |

### Gestes de combat ajoutés par D1a-78 (`gestes_combat.py`, réglages et textes dans `gestes_combat.json`) — reportés ici par D1a-79

| Geste | Clés | Ce que fait le bot |
|---|---|---|
| `deplacer` | `pas=<n>\|tout`, `vers=<cible> distance=<n>`, `loin=<cible>`, `case=<n>`, `sort=<n°>` | à son tour, marche sans finir le tour : n pas exacts, au contact (ou à n cases) d'une cible, au contact d'aucune, une case ; `sort=` : par un sort de téléportation (Bond 13107). Refus, tacle : 🤖 |
| `frapper` | `cible=…`, `sort=<n°>`, `fois=1`, `jusqua=mort`, `tours=15`, `attendre=<n>`, `finir_tour=0` | frappe une cible précise (sort imposé, sinon celui du joueur de combat ; s'approche s'il faut), n coups ou jusqu'à sa mort |
| `conduite` | `pas=<n>\|tout\|0`, `fin=contact:<cible>\|loin:<cible>`, `frapper=1`, `tours=40`, `exiger=1` | joue chaque tour en tenant la règle d'un défi (Zombie, Nomade, Collant, Anachorète…) ; `exiger=1` : règle jamais tenue = 🤖 |
| `invoquer` | `sort=<n°>`, `distance=<n>`, `de=<cible>`, `case=<n>` | pose une invocation sur une case libre à n cases d'une cible |
| cibles | — | `ennemi`, `ennemi:<modèle>`, `sauf:<modèle>`, `designe[:<défi>]`, `non-designe` (cible du défi lue dans le `kwm` du serveur ; sans lui : 🤖), `pas-frappe`, `deja-frappe`, `invocation-ennemie`, `allie`, `joueur-allie`, `invocation`, `moi` |

### Derniers gestes ajoutés par D1a-80 (`gestes_objets.py`, réglages et textes dans la section `gestes_objets` de `gestes_combat.json`) — reportés ici par le rejeu final de D1a-78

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

`inventaire` et `clic … methode=souris` : vraie souris du bureau séparé (séance qui le tient) ; `redemarrer-serveur`, `reconnecter` : sans jeu seulement.

### Gestes d'écran (D1a-78, D1a-79) : voir « Attendu `ecran` » plus bas (`ecran`, `ecran-verifier`, `ecran fermer=…`).

### Gestes d'écran joués par le mod (D1a-81, `gestes_ecran.py`, réglages et textes dans `gestes_ecran.json`) — reportés ici par D1a-81 (souris-tout)

Le mod du jeu (patch `EtatFenetresActions.cs`) joue lui-même le geste de souris : **avec le jeu seulement, sans la souris ni le clavier du bureau séparé** (plusieurs jeux en même temps). Ce sont les vrais gestionnaires de l'interface qui réagissent ; le jeu envoie lui-même ses messages au serveur. Un geste raté (élément introuvable, fenêtre fermée, mod muet, sans jeu) = 🤖, jamais ❌ ; ce sont les attendus qui jugent le jeu. Relevés avant/après de chaque geste : `journaux\<jour>\ecran\geste-<cas>-<n>-avant|apres.json`. Fiche prouvée : `cas\inventaire-tenues-prereglages-souris.json` (12 cas, D1a-81).

| Geste | Ce que fait le bot (par le mod) |
|---|---|
| `ecran-ouvrir fenetre=<alias ou nom>` | ouvre la fenêtre par les boutons du jeu (chemins : `gestes_ecran.json` › `ouvrir` ; inventaire, prereglages, mes-ensembles, tenues, mes-tenues, apparence…), en ouvrant d'abord celle d'où elle s'ouvre ; déjà ouverte : rien |
| `ecran-cliquer element=… [double=1] [droit=1] [puis=<fenêtre>] [apres_ms=]` | clic (double, droit) ; `puis=` attend que cette fenêtre s'ouvre (menu du clic droit = `contextMenuRoot`) |
| `ecran-survoler element=… [ms=900]` | le pointeur reste sur l'élément (infobulle = fenêtre `Text` ; boutons d'une tuile visibles au survol seulement) |
| `ecran-cocher element=… etat=1\|0` | clique seulement si l'état diffère |
| `ecran-taper element=… saisie="…" [valider=1]` | clic dans le champ, texte saisi (reçu par le jeu comme une frappe), Entrée si `valider=1` |
| `ecran-glisser element=… vers_element=… [vers_fenetre=] [vers_dans=] [vers_avec=]` | appui sur le départ, mouvements, relâche sur l'arrivée (glisser-déposer du jeu) |
| `ecran-fermer fenetre=<A>[\|<B>…]` | clic sur la croix de chaque fenêtre ouverte (`header_buttonRight`, sinon `btn_close`) ; déjà fermée : rien |

### Gestes ajoutés par D1a-82 (2e et 3e tours, `gestes_preparer.py`, `gestes_lanceur.py`, `gestes_combat.py` ; réglages et textes dans `gestes_preparer.json`, `gestes_lanceur.json`, `gestes_combat.json`)

| Geste | Clés | Ce que fait le bot |
|---|---|---|
| `base-ecrire` | `base=`, `sql="…"`, `minutes=`, `lignes=`, `si_vide=` | écrit dans la COPIE des bases (préparations) ; valeurs `:perso :compte :carte :compte_second :perso_second :maintenant :fin` |
| `journal-attendre` | `motif="…"`, `s=`, `si_absent=ko\|bot\|a-voir\|ok` | attend une ligne du journal du serveur écrite depuis le début du cas |
| `lancement` | `compte=moi\|second\|neuf\|<nom>`, `attendu=ok\|refus` | POST `/api/lanzamiento` (contrôle d'entrée) sans lancer de jeu |
| `renforcer` | `vitalite=`, `sagesse=` | sans jeu : vitalité écrite pendant que le personnage est dehors, puis `.soigner` |
| `desenvouter` | `cible=moi\|ennemi[:<m>]\|apres:<m>`, `sort=`, `par=`, `tours=6`, `rayon=1 ligne=1`, `absent="<motif>"` | (lot 1, 3e tour) pose un envoûtement et attend qu'un monstre le retire (sort à effet 132, ligne `[IA] x lance S sur y` du journal) ; `absent=` : ❌ si l'envoûtement reste |
| `compte-mdp` | `nom=`, `verifie=1`, `perso=moi\|non`, `ancien_chemin=auto` | un compte de test à mot de passe dans la copie, par la route de création du serveur (POST `/api/crear-cuenta`, ancien lien du launcher, réglage `comptes.launcher_ancien_chemin` allumé par `.reglage`) ; mot de passe tiré au hasard, en mémoire seulement (jamais écrit, masqué) ; `verifie=1` : email vérifié et compte actif dans la copie ; `perso=moi` : copie du personnage du bot |
| `lanceur` | `route=<chemin>`, `compte=`, `methode=POST`, `fois=`, `garder=jeton,defi,hash`, `code_auto=1`, autres clés = corps JSON (`{login}`, `{mdp}`, `{faux}`, `{jeton}`, `{appareil}`, `{defi}`, `{hash}`) | requête au serveur de la copie sur le port du launcher (`/api/lanceur/<route>`) ; réponse dans les messages (« http POST /api/lanceur/… 429 {…} ») et pour l'attendu `http` ; un code de connexion (`defi`) est lu dans la boîte de test de la copie (`EmailsEnvoyes`). Les routes du site et du panel (`/site/`, `/admin/`) sont derrière la clé de service du serveur (secret) : 🤖 |
| `relancer-jeu` | `connexion_auto=0\|1\|2`, `rester_s=`, `compte=`, `hash=` | avec le jeu : ferme et relance le jeu ; 0 = il reste sur l'écran de choix du serveur (fenêtre `ServerSelection`) ; `hash=` : le jeu s'ouvre avec ce ticket du launcher. Les attendus se jugent avant la remise en jeu ; le cas suivant remet le jeu en jeu de lui-même |
| `entrer-en-jeu` | `par=clic\|relance` | depuis le choix du serveur : « JOUER » cliqué par le mod (`entrer.serveur_clic`), sinon relance (dit dans les messages) |
| `creer-personnage` | `classe=`, `nom=`, `sexe=0`, `attendu=ok\|refus`, `revenir=1` | sans jeu : la création du jeu (`kvz`) sur le compte du bot, au milieu du cas ; puis retour sur le personnage d'avant |
| `sortir` · `rentrer` | `s=` | sans jeu : le bot quitte le jeu (sa place sur le serveur se libère : plafond, file d'attente) · il revient (sinon au cas suivant) |

| `capital` (4e tour) | `force=`, `intelligence=`, `chance=`, `agilite=`, `vitalite=<n>\|reste`, `sagesse=` | répartit le capital du personnage comme sa fiche (`krc`, valeurs voulues), puis `.soigner` ; refusé (🤖) si trop cher |
| `frapper` (lot 1, 4e tour) | en plus : `fuir=<cible>`, `fuir_distance=<a>-<b>`, `glyphes=0`, `pousser=<n>` | attendre au plus loin (ou dans une bande de distance) d'une cible ; glyphes ennemis traversés pendant le geste ; case de lancer d'où les n cases derrière la cible sont libres ; hors de portée : approche jusqu'à la portée du sort, autres cases après une marche refusée (`frapper.approche_essais`) |

Mode essai et sort imposé (serveur V249 et V253, réglage `essai.ouvert` de la copie) : par `chat` (`.reglage essai.ouvert true`, `.essai oui`, `.reglage essai.degats_pourcent 100`, `.fairelancer <monstre> <sort> [cible|moi]`, `.essai non`), détail dans `LISEZ-MOI.md` (« Combat, mode essai et sort imposé »). 4e tour : un combat laissé par un cas d'avant est fini par `.annuler` puis `.gagner` (`campagne.sortir_combat_commandes`).

Clés de cas (2e tour) : `"journal_depuis": "demarrage"`, `"garder_groupe": true`. Personnage d'un compte `--creer` : niveau `personae.creer.niveau` (1889) et tenue `personae.creer.tenue` (boss200), une fois par session (3e tour).

**Viser un élément** (clés communes) : `fenetre` (alias de `reglages.json` › `ecran.alias` ou nom, `*` = toutes), `element` (nom, `*` final = commence par), `dans` (parent nommé), `texte` (texte exact, sans balises), `contient`, `avec` (texte d'un voisin proche : la tuile dont le nom est « Essai A »), `sans` (sans descendant affiché de ce nom : la tuile sans `lbl_equiped`), `index` (le n-ième, dès 0), `cache=1`. Noms des fenêtres et éléments relevés en jeu : `developpement\D1a-78-…\essais\fenetres-connues.md` (et le complément de `developpement\D1a-81-…\essais\souris-tout\`). Une phrase « souris » d'une fiche se traduit avec ces gestes en gardant `quand_origine`.

## Attendus (`alors`)

Chaque attendu a un `type` et peut avoir `si_echec` : le verdict s'il rate (`ko` par défaut, ou `a-voir`, `bot`).

| `type` | Clés | Vérifié |
|---|---|---|
| `carte` | `egal` | la carte où le bot se trouve après les gestes (message du serveur) |
| `case` | `pres_de`, `ecart_max` (3), `marchable` (true) | la case d'arrivée : marchable d'après les cartes du serveur (sinon KO), à `ecart_max` cases au plus (sinon `si_echec`, 👀 conseillé) |
| `objet` | `objet`, `min` (1) | un objet reçu pendant les gestes (`itn`) |
| `message` | `contient` | un texte du serveur reçu pendant les gestes |
| `journal` | `contient`, ou `motif` (regex), ou `absent` (liste) ; avec `contient`/`motif` : `nombre` (exactement N fois) ou `nombre_max` (au plus N fois), D1a-57 | le journal du serveur de la copie (`logs\emulator_console.log`), **seulement les lignes écrites pendant le cas** |
| `base` | `requete`, puis `attendu` (valeur), ou `hausse` (true : plus qu'avant les gestes), ou `difference` (nombre exact) ; `base` : `world` (défaut) ou `auth` | une requête SQL en **lecture seule** sur la copie des bases de l'atelier, relancée jusqu'à `campagne.base_attente_s` ; paramètres `:perso`, `:compte`, `:carte` |
| `xp` | `metier` (ou rien pour le personnage), `hausse` | raccourci de `base` (tables `CharacterJobs`, `Characters`) |
| `quete` | `quete`, `etape` ou `finie` | raccourci de `base` (`CharacterQuests`) |
| `kamas` | `hausse` ou `difference` | raccourci de `base` (`Characters.Kamas`) |
| `http` | `route` (fin du chemin, sinon morceau), `code`, `contient` | D1a-82 tour 3 : la dernière réponse d'une requête `lanceur` du cas (code HTTP, corps JSON relu en clair) ; aucune réponse = 🤖 |

| `ecran` | `fenetre` (alias de `reglages.json` › `ecran.alias`, nom de classe du jeu, ou `*`) ; `ouverte`, `element` (`*` en fin = commence par), `dans`, `texte`, `contient`, `motif`, `absent`, `nombre` / `compte` (`{"egal"\|"min"\|"max": n}`), `visible`, `actif`, `source` (`mod` \| `ocr`), `attente_s`, `capture` | D1a-78 : **avec le jeu seulement** (`mode: avec-jeu`). Le mod du jeu (`AstresangFix\Astresang\EtatFenetres.cs`) relève les fenêtres ouvertes et leurs éléments (nom, texte, place, visible, cliquable) ; `source: ocr` lit le texte de l'image du jeu (OCR de Windows) ; `capture: true` garde une capture (seule : 👀). Mod muet = 🤖. Détail et exemples : section « Attendu ecran » plus bas |

À chaque cas, la campagne ajoute d'elle-même un attendu `journal` `absent` (liste `campagne.journal_absent` de
`reglages.json`, verdict 👀) : une erreur du serveur pendant le cas se voit. `"journal_libre": true` dans le cas l'enlève.

## Verdicts (4)

| | Verdict | Quand |
|---|---|---|
| ✅ | `ok` | tous les attendus sont bons |
| ❌ | `ko` (KO serveur) | le serveur a mal répondu : mauvaise carte, objet absent, ligne absente en base, aucun chemin d'après ses propres cartes |
| 🤖 | `bot` (limite du bot) | le bot n'a pas su : erreur Python du bot, geste inconnu, personnage ou état de départ pas encore géré, combat perdu ou pas fini par le joueur de combat (même si un attendu a raté : il n'a pas joué ce que le cas voulait) |
| 👀 | `a-voir` | à regarder : marche refusée, arrivée loin de la case prévue, ressource déjà épuisée, erreur au journal sans effet visible |

Ordre : un geste raté donne son verdict sans juger les attendus ; sinon le pire des attendus (`ko` > `bot` > `a-voir` > `ok`).
Un cas `humain` ou `actif: false` n'est pas joué : compté à part dans le résumé.

## Pour les étapes qui écrivent une fiche (combat…)

- Ta fiche va dans **ton** dossier (`developpement\<étape>\cas\<catégorie>.json`) ; la conversation principale la copie ici.
- Seulement des cas qui peuvent vraiment arriver en jeu (vérifiés dans le code), chacun avec sa `preuve_serveur`.
- Pour les gestes que le bot ne sait pas encore jouer, écris une phrase claire dans `quand` : elle reste lisible et
  le cas sera repris quand le geste existera. Mets au moins un attendu `journal` ou `base` précis.
- Vérifier une fiche sans jouer : `python cas\verifier.py <fiche.json>` (champs, ids uniques, types connus).

## Champ `porte` des cas de la fiche portes (D1b-82)
`"porte": {"carte": …, "element": …}` : le passage testé. Il sert de clé stable à `fabriquer.py portes` (les numéros des
cas ne bougent plus) et dit la porte quand le cas part d'une autre carte (`etant_donne.carte` = carte où `.teleport`
pose dans la bonne partie, puis gestes `bord` / `porte` d'un vrai joueur, étiquette `entree`). Un passage qui n'est
plus actif reste dans la fiche en `"actif": false` avec `"retire"` (motif).

## Attendu `ecran` et gestes `ecran`, `ecran-verifier` (D1a-78, 21/11/2026)

Ce qui se voit à l'écran, jugé **avec le jeu** : le bot (`ecran.py`) écrit une demande dans
`<copie du jeu>\UserData\Astresang\ecran\demande.json` ; le mod (`EtatFenetres`) répond `releve-<id>.json` (fenêtres
ouvertes : nom de classe, place, échelle ; éléments nommés ou avec texte : nom, genre, texte, place, visible, actif,
classes, chemin des parents) et une ligne « [Astresang] EtatFenetres : demande <id> : … » au journal du jeu.
Format complet, règles de verdict et exemples de cas : `developpement\D1a-78-…\essais\FORMAT-ECRAN.md` ; noms réels des
fenêtres et éléments : `developpement\D1a-78-…\essais\fenetres-connues.md`.

| Clé | Sens |
|---|---|
| `fenetre` | alias (`inventaire`, `banque`, `hdv`, `forge`, `tenues`, `prereglages`…, table `ecran.alias`) ou nom de classe du jeu ; `*` = toute fenêtre |
| `ouverte` | `true` (défaut) / `false` (doit être fermée) |
| `element`, `dans` | nom de l'élément (`*` en fin = commence par) ; nom d'un parent |
| `texte`, `contient`, `motif`, `absent` | texte exact, morceau, expression régulière, morceaux interdits (éléments visibles) |
| `nombre`, `compte` | nombre lu dans le texte ; nombre d'éléments visibles de ce nom : `{"egal": n, "min": a, "max": b}` |
| `visible`, `actif` | l'élément est affiché / cliquable |
| `source` | `mod` (défaut) ou `ocr` (texte de l'image ; `contient`, `motif`, `absent`) |
| `attente_s` | relevé redemandé jusqu'à ce délai (défaut `ecran.attente_s`, 3 s) |
| `capture` | `true` : capture gardée dans `journaux\<jour>\ecran\` (seule, sans autre contrôle : 👀) |

Verdicts : fenêtre ou élément absent, valeur fausse = `si_echec` (❌ par défaut) ; mod muet, pas de jeu = 🤖.
Gestes : `ecran [fenetre=…] [attendre=<s>] [fermer=<noms|alias>]` (relevé, attend la fenêtre ouverte ; `fermer=` :
le mod cache d'abord ces fenêtres, D1a-79) ; `ecran-verifier <clés>` (un attendu `ecran` joué au milieu des gestes ;
`nombre_egal=`, `compte_min=`…, `absent=a|b`). Garder au moins un attendu `journal` ou `base`.
Vérifier une fiche : `python cas\verifier.py <fiche.json>` connaît le type `ecran` depuis D1a-79 ; `python
verifier_ecran.py <fiche.json>` (dossier du bot) contrôle en plus ses clés.

Ajouts de D1a-79 (21/11/2026) :
- **Alias** (`ecran.alias`) d'après les noms relevés en jeu : `fin-de-combat` = `FightResult` (client 3.6.10.11), `forge`
  = `SmithMagic`, `hdv` = `AuctionHouse`, `coffre-guilde` = `GuildChest`, `atelier` = `Craft`, `inventaire` =
  `PlayerInventory`, `tenues` = `CosmeticUi`, `mes-tenues` = `OutfitList`, `apparence` = `Appearance`, `prereglages` =
  `CharacterPresets`, `mes-ensembles` = `CharacterPresetList`, `frise` = `timeline`, `fin-de-tour` = `EndTurnWidget`,
  `defis` = `UIChallengeSelectionDisplay`, `a-toi` = `playerTurnStart`, `infobulle` = `Text`, `boite` = `TagEditor`.
- `compte: {"egal": 0}` avec `element` juge bien « aucun élément » (avant : toujours « élément absent »).
- Avant une lecture `source: ocr`, le mod cache les fenêtres de `ecran.fermer_avant_ocr` qui sont ouvertes (`LevelUp` :
  la montée de niveau « NIVEAU 200 » couvre le chat).
- Plusieurs jeux d'une même copie : chacun lit `UserData\Astresang\ecran\<nom du bot>\` (réglages `ecran.dossier_par_bot`,
  `jeu.titre` ; mod V227 et suivants) ; le titre de sa fenêtre est « Astresang · <nom du bot> ».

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
- `parler pnj=<n> reponses=premiere|derniere|<id>[,…]` (D1b-172) : `premiere` / `derniere` = la 1re / la dernière réponse proposée à la question en cours, un mot par question (mots réglés par `campagne.gestes_plus.reponse_premiere` et `reponse_derniere`), comme un joueur ; utile quand la fiche ne connaît pas encore les réponses (donneur posé après sa fabrication).
- `poser-etat etat=<n> [sort=] [cible=] [tours=6] [si_absent=bot|a-voir|ok]` : met l'état sur soi par un sort de la barre
  (pas d'écriture en base, pas de staff). Non sus : 707 (Téléfrag) et 5554.
- Clé de cas `humain_reste` (texte) : le bot joue les gestes et juge les attendus, mais ce qui est écrit là se juge à l'œil : le cas est au mieux « à voir », jamais OK tout seul.

### Ajouts D1b-251 (29/11/2026)

- Valeur `banque:<objet>` (pour `envoyer`) : l'uid de la pile la plus récente de cet objet dans la banque du compte (`BanqueObjets`) ; retrait : `envoyer op=kcr f1=<quantité> f2=banque:<objet>`.
- `utiliser … ouvert=<code> garder=1` : attend ce code au lieu de `kgq` (ex. `kci`, coffre de maison : `utiliser element=<coffre> competence=104 ouvert=kci garder=1`) et ne referme pas la fenêtre.
- Coffre de guilde à l'écran : le sous-menu « Déplacer l'objet vers » est la fenêtre `contextMenu_1` (« Coffre : Coffre 2 ») ; le jeu demande ensuite la quantité (fenêtre `popup`, bouton `btnOk`).
