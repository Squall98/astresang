# Bugs connus et limites d'Astresang (état au 3/12/2026)

Ce document liste ce qui n'est **pas** prouvé, ce qui est **deviné**, ce qui est **cassé** et ce qui est **hors V1**.
Il complète `AVANCEMENT.md` (les chiffres). Une ligne par point ; les numéros sont ceux des données du jeu
(quête, donjon, monstre, carte, objet, succès).

Rappel des mots :
- **le bot** = le bot testeur, un faux joueur qui se connecte au vrai serveur (dossier `outils/bot-testeur/` du dépôt). Il
  joue sans le jeu (il envoie les messages lui-même) ou, plus rarement, avec un vrai jeu dont il ne lit pas l'écran.
- **le banc** = le banc de rejeu (`Astresang.Rejeu`) : rejoue un combat sans jeu ni bot.
- **vraie victoire** = combat gagné par le bot lui-même, sans la commande de secours du staff `.gagner`.
- **réglage** = réglage du serveur, changé au panel (page des réglages) ou en jeu par `.reglage <clé> <valeur>`.

---

## 1. Ce que seuls des humains peuvent tester (et pourquoi)

Pourquoi le bot ne suffit pas : il ne **voit** pas l'écran (il ne sait pas dire si une icône, une infobulle ou une
fenêtre s'affiche bien) ; il ne fait pas certains **gestes à la souris** (glisser, survoler un menu, clic droit) ;
une séance d'essai ne lance qu'**un seul jeu** à la fois, donc rien n'est vu « chez l'autre joueur » ; il ne tape
pas de vrai mot de passe et n'ouvre pas de vrai navigateur ; son joueur de combat reste simple (voir section 2).
Tout ceci est prévu pour la **bêta fermée** ; aucun de ces essais ne bloque une étape. Le détail des gestes à faire
était tenu dans une liste interne d'environ 200 essais ; voici l'essentiel, regroupé.

### 1.1 Combats à plusieurs vrais joueurs
- Combat à 2-4 comptes contre des monstres : placement, prêt, défis vus par tous, XP partagée, quitter sans sortir les autres.
- Duel entre deux joueurs ; défaite en groupe puis retour à mi-vie ; donjon à 3 avec appel du groupe (`.venir oui/non`) et reprise sans clef.
- Combats à 5, 6… 8 joueurs (réglage `combats_groupe.max_joueurs` = 8 ; le 9e doit être refusé).
- Gros combat 8 contre 8 (Kolizéum) : le serveur ne doit couper personne (limite de messages par seconde).
- Percepteurs : récolte à deux comptes, attaque à 3 comptes avec un défenseur, défendre pendant le placement et piloter le percepteur.
- Recherche de donjon à 4 vrais joueurs (refus = blocage 10 min, silence 60 s, bonus +20 % dans `.taux`).
- Monstres agressifs à plusieurs (le délai de 10 s paraît-il juste ?).
- Rêve des Songes à deux avec le vrai jeu (popup d'invitation et compte à rebours jamais vus).
- Raid de guilde des Jardins éternels à plusieurs (gardiens à 4 joueurs au plus, couloir vidé, PV partagés).

### 1.2 Ce qui se voit « chez l'autre joueur » (deux jeux)
- Chat : canaux général, commerce, groupe, guilde, équipe ; mot interdit en étoiles ; joueur muet ou gelé.
- Bulle d'émoticône, attitudes tenues (assis, jongler) et 28 auras vues par qui arrive sur la carte.
- Échange à la souris des deux côtés ; boutons « Transférer » ; changer de carte pendant un échange.
- Amis, bloqués, ignorés, « masquer mon statut », suivre le chef du groupe (flèche, position).
- Coffre de guilde mis à jour en direct ; onglet renommé chez les deux comptes.
- Tenues et tête choisie vues sur la carte par l'autre ; feu d'artifice vu par les autres.
- Staff : `.rejoindre`, `.amener`, `.vider`, `.pnj`, `.invisible`, marque [MJ] en couleur.
- Étiquette de cadeau collée au joueur voisin ; HDV vendu pendant que le vendeur est en jeu.
- Maison : second compte devant la porte à code (faux puis bon), revente à un autre joueur.

### 1.3 Ce qui ne se juge qu'à l'écran
- Icônes et effets : Invulnérable, poisons au panneau des effets, alerte des monstres agressifs, protection d'arrivée d'une vague.
- Textes des défis imposés (pas de « {0} » ni « {1} »), « Solo » à deux, « Bien plantados » raté aussitôt.
- Fenêtres : Ensembles (préréglages), forgemagie (glisser les runes, « Fusionner tout », vue avancée, lisibilité plein écran), artisanat (filtre de niveau), titres et ornements, zaaps non découverts, Succès (XP et kamas affichés).
- Infobulle du familier (niveau 0, bonus de départ, nourriture par croquette), jauge de pods avec bonus de guilde.
- Barre d'XP de guilde, initiative de la fiche hors combat, 6e personnage sur l'écran de choix.
- Ailes d'alignement : enregistrées en base, mais **rien de visible** sur le personnage (à chercher dans le client).
- Raccourcis clavier (I, C…) sur un vrai clavier ; touche Ctrl+F12 « Signaler un bug ».
- Malter invisible (Tertre du long sommeil) ; copies du Chafer Rōnin qui disparaissent ; monstre 8046 du Breuil (vague 2) dont le dessin peut manquer.
- Récolte : ressources sans case marchable autour (Pré d'Incarnam), arbres du premier plan récoltés depuis leur pied, 8 ressources qu'aucun chemin connu ne rejoint (cartes 90703874, 125043205, 125045249, 131336194).
- Portes posées à la main (Coraza, carte 216663298 ; dédale du Coraza) et case d'arrivée en entrant par un bord.
- Quêtes à prendre à la souris chez leur donneur (quêtes à vagues, avis de recherche par l'affiche).
- Tutoriel joué à l'écran : quêtes 2502 « Bien débuter » et 2545 « Premiers pas » ; bouton « Quitter le tutoriel ».

### 1.4 Launcher, site, panel et Discord « pour de vrai »
- Les 5 façons d'entrer par le launcher, le code d'appareil, la file d'attente (sans bouton « Quitter la file » : fermer le launcher rend la place).
- Mises à jour signées, réparation des fichiers, retour à la version d'avant (attend les **vraies clés de signature**).
- Mod inconnu refusé par le launcher ; plantage du jeu remonté au panel ; première installation dans un bac à sable sans réseau.
- Parcours complet d'un ami sur un autre PC : inscription, vrai email, avertissement de Windows, installation, Incarnam.
- Site dans un vrai navigateur (clair, sombre, téléphone) : compte, double authentification, profil public, suggestions, signalements, sanctions, bannissements et contestation.
- Panel sur le vrai serveur : dispositions et onglets, chat, sanctions, comptes suspects, frise des actions, rôle de test 5.
- Discord fermé : webhook du salon public, tickets et suggestions synchronisés, `/bug`, `/lier`, sanctions Discord, actualités et événements annoncés.

### 1.5 Contenu de jeu que le bot ne sait pas juger
- 6 quêtes à regarder avec le jeu : 1426 (meubles de Kerubim), 1583 et 1588 (Hordémons), 1906, 2422, 2475.
- Quêtes à plusieurs joueurs : 252, 286, 314, 610, 611, 676, 842.
- Quêtes à contenu variable ou introuvable (voir `AVANCEMENT.md`) : noter en jeu la carte, le PNJ, l'élément cliqué.
- Carte 195559424 : le serveur l'accepte, mais le jeu reste sur un écran noir à la reconnexion.
- Établis de quête : 24 compétences « Base » (≈ 30 recettes) sans établi connu ; 8 ateliers de PNJ de Frigost (quêtes 1270-1285) à repérer en jeu, puis à poser dans `datos/etablis_quete.json`.
- Dopeuls des temples : niveau juste ? défis réussis pour de vrai ?
- Les mécaniques de boss listées en section 2 (le serveur est conforme au client, il faut des joueurs).

---

## 2. Ce que le bot testeur ne bat pas

Le bot a été joué seul, en paire (tank + soin), puis en groupe de 3 et 4 bots niveau 200 (tank, Eniripsa soin, Crâ et
Iop dégâts) avec des gestes de boss. Au 2/12/2026 il a atteint sa limite : 177 cas rejoués en paire **sans aucun gain**.

### 2.1 Les 47 donjons sans vraie victoire (80 / 127 gagnés)
Noms traduits depuis les données du client (en espagnol) ; l'entrée passe partout.

**Boss perdu, salle 1 gagnée** : 31 Antre du Kralamoure Géant · 41 Goulet du Rasboul (Silf) · 46 Repaire de Skeunk ·
55 Excavation du Mansot Royal · 59 · 60 · 61 Antichambre des Gloursons · 68 (Klime) ·
71 Donjon du Comte Harebourg · 92 Arbre de Moon · 96 Temple maudit d'Araknas · 103 Chambre de Tal Kasha ·
108 Tour de Bethel · 110 Brasserie du roi Dazak · 112 · 114 Sanctuaire de Torkélonia · 124 Fabrique de foux
d'artifice · 132 Tombe du Shogun Tofugawa · 136 Bataille de l'Aurore Pourpre · 140 Chambre des Maléfices.

**Salle 1 et boss perdus** : 83 Trône de la Cour Sombre · 84 Ventre de la Baleine · 165 Autel de la Déchireuse.

**Expéditions** (boss perdu sauf mention) : 143 Tofulailler Royal · 144 Cour du Bouftou Royal · 145 Clairière du
Chêne Mou · 147 Crocabulia · 150 Grange du Tournesol affamé · 151 Blop Multicolore (boss gagné, salle 1 perdue) ·
154 Pics des Craqueleurs · 156 (salle 1 et boss) · 157 Donjon des Squelettes · 158 Trankitronko (salle 1 et boss) ·
159 Arbre de Moon · 160 Château ensablé · 162 Dragon Cochon (boss gagné, salle 1 perdue) · 169, 171, 177, 183, 184
(expéditions d'audace : Klime, Harebourg, Baleine, Solar, Dazak) · 188, 189, 195, 199, 201, 203 (expéditions de
bravoure : Dazak, Solar, Baleine, Pyramide d'ombre, Harebourg, Klime).

### 2.2 Les 10 donjons « durs » comparés au client (1-2/12/2026)
Le serveur fait ce que dit le client ; il manque des gestes de groupe :
- 28 Kimbo : depuis le correctif du 1/12/2026, le damier de glyphes part ; finir son tour hors du glyphe (les bots y meurent).
- 31 Kralamoure : faire invoquer les 4 tentacules par élément et leur donner des cibles collées.
- 109 Solar : frapper la nuit seulement ; lancer Nécronyx (sort de quête 9348) avant sa mort.
- 139 Tertre du long sommeil : chaque joueur doit être frappé dans l'élément reçu (gagné une fois par chance).
- 141 Nindécence : échanges de place au contact (gagné une fois).
- 147 Crocabulia : 3 coquilles alignées et espacées (voir bug possible, section 4).
- 151 Blop Multicolore : tuer les 4 Blops Royaux ; ne pas finir sur le glyphe blanc.
- 158 Trankitronko (Kewlitude) : se mettre en ligne à 2 cases ; sinon 1 dégât par coup.
- 159 Moon : amener les 4 totems sur leur glyphe.
- 162 Dragon Cochon : tuer les Gorgouilles avant la ronde 10.

### 2.3 Autres boss et combats
- **Silf le Rasboul Majeur (1071)** : 1 dégât par coup sans sa mécanique (retirer des PA jusqu'à 14, attendre Hololol, frapper dans un seul élément).
- **Boss des 12 systèmes** : Noximilien (5781 ; reste à 16-20 cases et ramène les joueurs à leur case de départ) ; Champion de l'Aurore Pourpre (5662 ; avec ses 4 Chronomorphes, trop fort pour 2 bots, pas rejoué en groupe) ; gardien du Marché de Kelba (glyphe mortel de fin de tour).
- **Défis d'événement** : Tour minérale (5684), Champion (5662), Corbeau Noir (5682, invulnérable), Julith / Brâkmar (5663), Qilby (8131), Noximilien, Percimol (5687), Grincheux de Nowel (3215-3218), Minoboule (2819, 5476).
- **Effets de boss** : Père Ver (partage 1061), Kralamoure, Déchireuse (8037, foudroie le joueur marqué), Supervizœuf (donjon 163 : 4e Zœuf, double qui explose), Kanigroula.
- **Donjons à vagues** : Breuil du Vénérable, Galerie du Phossile, Cave du Toxoliath gagnés seulement par 4 bots **très renforcés** (200 000 PV) : l'équilibre reste à juger avec des personnages normaux. Nidas (76), Autel (165), Vortex (87), Orukam (133), Imagiro (134), Temple de Kao (111), Cour Sombre (83) : à plusieurs.
- **Quêtes à combat** : 1614 (combat prévu pour 4), 263 (élément cliqué à 3 cases), 2158 « L'épopée du moine pèlerin » (garder Zangzang en vie jusqu'à la ronde 11), 1943 « Au-delà de la Côte » (Submergés). Plusieurs combats de quête sont finis par `.gagner` dans les fiches.
- **Raid des Jardins éternels** : gagné avec des personnages renforcés et `.gagner` ; jamais en vraie victoire.
- **Monstres au banc** (≈ 68 sans fin) : Hyperscampe (3533), Crocabulia (7906), Blop (7785), Moon (7802), Takomako (4507), groupe de Mob l'Éponge (7872), et 676, 4974, 6023, 6314 (pas d'Invulnérable, mais le joueur du banc n'en vient pas à bout).

---

## 3. Les valeurs « supposées »

Faute de source dans le client 3.6.10.11, certaines valeurs ont été **devinées** (d'après des guides de joueurs, ou
par analogie avec la même famille d'objets). Elles sont marquées « supposé » dans les fichiers (champ `_source`,
`preuve`, `_comment` ou `case_supposee`). Toutes se changent sans toucher au code.

### 3.1 Objets
| Quoi | Où le régler |
|---|---|
| Contenu de 176 boîtes dont le tirage manque au client (coffres de chasse au trésor, cadeaux de Nowel, Bouataklône, Songes, fragments…) : 107 d'après des guides, 69 par analogie | `datos/boites_supposees.json` (`actif` global et par famille ; ne remplace jamais un tirage du client) |
| 113 objets sans données : porte-signes de compagnon (43), gemmes et vieilles pierres d'âme (22), potions de transformation (17), surprises (4), bourses (10), téléportations… | `datos/objets_supposes.json` (`actif` global, par famille, par objet) ; choix dans `datos/objets_choix.json` |
| 13 apparences ajoutées (bougie et ballon peu sûrs) | `datos/cosmetics.json` |
| Capture des montures sauvages : à la victoire, avec un filet du sac, chance 100 %, un filet par combat | `datos/montures_sauvages.json` |
| Emballage : pas d'atelier d'emballage dans le monde 3.6, donc commande `.emballer` ; messages de renommage de guilde déduits | code (`ServiceEmballage`) ; aucun réglage |
| Prix des maisons selon leur taille (1 000 000 à 5 000 000) | `datos/prix_maisons.json` |

### 3.2 Monstres, boss, événements
| Quoi | Où le régler |
|---|---|
| Champion de l'Aurore Pourpre (5662) et Julith (5663) avec 4 Chronomorphes chacun (groupes d'après des guides ; allumés). `actif = false` les fait revenir seuls, mais alors ils sont imbattables (seuls leurs alliés frappés lèvent l'Invulnérable) | `content/anomalies/gardiens.json` (`champion_groupe`, `groupes_gardiens`) |
| Anomalies : lien des 15 autres anomalies vers un lieu, grade des gardiens (0), place des Chronomorphes, délai de retour | `content/anomalies/gardiens.json` |
| Raid des Jardins éternels : ordre, barème (50 000 au plus, 42 000 atteignables sans les énigmes), 20 PV partagés, quel gardien par zone, grade 0, 29 victoires pour vider le couloir, retour 60 s | `content/raids/jardins-eternels.json` |
| Dopeuls des temples : grade le plus proche du niveau (borné à 6 grades, niveau 120) ; un combat par jour et par Dopeul | réglage `dopeul.un_combat_par_jour` ; réponses dans `content/npcs/dialogues.json` |
| Lieu de boss hors donjon compté « en donjon » (Cratère Minus) | `content/evenements/salles-de-boss.json` |
| Gestes de boss du banc (outil d'essai, pas le jeu) | `datos/banc-monstres.json` |

### 3.3 Quêtes, PNJ, succès, monde
| Quoi | Où le régler |
|---|---|
| PNJ posés au jugé : Septange (1769), Jeanne Morose (238), Droupik (2091, au Campement des Gobelins), Trépassé douillet (2421), Annapelle (335, chez Grepin), Skeunk et 2 hérauts, Déesse Féca (case 316), capitaine de Vulkania (case 313) | `content/npcs/spawns.json`, `datos/pnj_d_objectif.json` |
| Phrases d'étape dites par le donneur (ex. 335 chez Amayiro) | `datos/quetes_phrase_au_donneur.json` |
| Quêtes lancées par un objet ou une affiche (1863 Poêlée fongique, 862 panneau de l'étable) | `datos/objets_lancent_quete.json`, `datos/avis_recherche.json` |
| Variantes homonymes prises au hasard (2523, 1590), 1669 Patréfin = PNJ 3024, PNJ de 2475 sur les cartes des livres | données des quêtes (voir `content/quests/`) |
| Avis de recherche de Frigost : quel tableau donne quel avis (provisoire) | `datos/avis_recherche.json` |
| Établis de quête posés d'après des guides (16, dont la Bourgade de Frigost) ; conditions de l'officiel non reproduites (quête en cours, AvA, tirage) | `datos/etablis_quete.json` |
| Gardien du Tofulailler Royal (Kazy Ingalsse) en case 345 | `datos/entrees_donjons.json` (`case_supposee`) |
| Recrues des Justiciers : une formation finie entraîne la recrue suivante, dans l'ordre | `datos/recrues_justiciers.json` |
| Succès : « parler au dieu » compte en parlant à son héraut ; tout hall vu par un membre = « le sien » ; page du raid vue = ramassée | `datos/succes_supplements.json` |

### 3.4 Réglages de jeu à faire juger en bêta
Valeurs choisies par l'équipe, à confirmer en jouant : `combat.tacle`, `combat.tacle_plafond_par_tacleur`,
`combat.poison_au_panneau`, `combat.cumul_poisons_monstres`, `combat.dcac_arme`, `combat.invocations_bonus_niveau`,
`agression.alerte`, `agression.veille_ms`, `defis.imposes`, `tenues.tete_sur_carte`, `percepteurs.combat_pilote`,
`quetes.alignement_verifie` (éteint : avis de Bonta et Brâkmar donnés à tous), `recherche_donjon.fenetre` (éteint),
`ouverture.file_relance_secondes`. Textes en premier jet : `datos/textes_sanctions.json`, `datos/textes_evenements.json`,
`datos/textes_entree.json`.

---

## 4. Bugs connus ouverts

### Serveur (combat et contenu)
- **Julith (5663) et les Chronomorphes 5887 / 5889 ne jouent aucune action** : pas de ligne de comportement trouvée, aucune trace au journal (`MonsterAi`) ; hypothèse : arène en îles, cibles hors d'atteinte. Non corrigé.
- **Corbeau Noir (5682)** : toujours invulnérable dans sa salle.
- **Julith / Brâkmar (5663)** : seule, 100 % de résistance partout et aucun sort lancé ; avec son groupe supposé (voir 3.2), le combat reste injouable tant que le bug ci-dessus n'est pas réglé.
- **Crocabulia (147)** : les compteurs des coquilles (durée 1) tombent au début de son tour, avant le déclencheur qui les relit. Selon les guides, 3 explosions sur des tours différents devraient compter. Changer cet ordre toucherait tout le moteur : laissé, à confirmer en jeu.
- **Hyperscampe (3533)** : ne lance jamais Riveteuse (ses glyphes), car ses autres sorts prennent ses PA : sans glyphe, le combat ne peut pas finir. Piste : priorité aux sorts qui posent la mécanique.
- **Solar (5100)** au banc : sous l'état 571, aucun coup ne lui enlève de PV ; peut-être un défaut.
- **Takomako (4507)** : les sorts du joueur ne font rien au banc ; à sonder.
- **Supervizœuf (163)** : le double qui explose donne-t-il bien le malus au boss ? (défaut soupçonné).
- **Nimpatience (Marteaux-Aigris)** : les bonus par palier ne partent pas au banc.
- **Carte 195559424** : écran noir à la reconnexion.
- **Fenêtre des potions de nom et de couleurs** : elle affiche le texte du changement de sexe (le client n'a qu'un écran de relooking).
- **Ailes d'alignement** invisibles à l'écran.
- **Guilde** : après un changement d'emblème, le jeu affiche « Félicitations ! Vous avez créé la guilde » (réponse de la fondation réutilisée).
- **Fenêtre « Ensembles »** (constaté le 21/11/2026) : « Sauvegarder » et le choix d'un autre ensemble restent sans réponse ; le nouveau nom n'apparaît qu'après reconnexion.
- **Fée d'artifice « Utiliser sur une case »** : le message envoyé par le jeu n'est pas lu par le serveur.
- **Avis de recherche** : l'officiel ouvre d'abord le document de l'avis ; ici l'avis est pris tout de suite.
- **Quête 312** : branche « en retard » de la 311 non codée (il manque l'heure de fin de la 310).
- **Équipements** (≈ 70) : conditions d'événement (`Sc`), de date (`SG`, `Sd`), de déclencheur inconnu (`BI`), d'attitude (`PE`) non lues : le serveur laisse équiper.
- **Compagnons** : s'équipent mais ne combattent pas ; le porte-signe ne fait pas apparaître le compagnon à l'auberge (pas de système d'auberge).
- **Ankres** : les conditions « donjon déjà fait » et `PZ` ne sont pas lues à l'usage ; « ne pas se téléporter » rend l'Ankre non liée (donnée du client).
- **14 marchands** ouvrent une boutique vide (catalogue inconnu).
- **Objets utilisables non codés** : montre (1178), visiondage (233), clé (1155, destination illisible), mimibiote (830), hiri-kara (4023), hall de guilde (4054), effet 237.
- **Raid des Jardins éternels** : énigmes, porte du couloir, limite de 4 joueurs par gardien, monstres qui accompagnent un gardien et points d'activité de guilde non codés (aucune donnée) ; raid partagé entre guildes (pas d'instance).
- **Percepteur** : le jeu pourrait griser la potion de pose (condition « droit d'alliance ») ; repli : `.percepteur poser`.

### Discord et lancement (gestes de l'équipe)
- Webhook du salon public absent (aucun bot n'a le droit de gérer les webhooks).
- Rôles des bots tout en bas : les rôles du staff ne peuvent pas être rangés.
- Règlement et présentation postés en **brouillon** ; invitation permanente à créer à l'ouverture.

### Outils d'essai (pas le jeu)
- Bot : synchronisation des tours avec son compagnon parfois fausse (option `tours_stricts` pour la corriger).
- Un réglage changé pendant un essai redémarre la copie du serveur et efface l'état en mémoire (ex. la file d'attente) ; un cas qui échoue au milieu ne remet pas son réglage.
- Un défaut « effet 130 (vol de kamas) non géré » périmé est encore compté contre 10 monstres sur la page d'avancement.

---

## 5. Hors V1 (et pourquoi)

| Quoi | Pourquoi |
|---|---|
| Les Altérés (mode Astresang, 53 étapes), le contenu maison (48 étapes), l'ouverture publique (28 étapes) | en pause : prévus après la V1 |
| Étoiles des groupes de monstres | coupées pour la V1 (décision de l'équipe) |
| XP de combat donnée au familier | coupée pour la V1 |
| Code PIN (site et en jeu) | coupé pour la V1, choix de l'équipe (le code existe) |
| Prismes et gardes d'alliance (12 objets, effets 1145, 1146, 2993, 2904) | pas de jeu d'alliance (AvA) dans la V1 |
| 31 objets « Bonus/Malus » (Goûts de Perlequin, Rétrécissement…) | pas un usage : caractéristique avec expiration, rien à faire |
| Artisanat coopératif (succès 113 et 770) | aucun mode coopératif de fabrication ; gros chantier de protocole |
| Défi 2086 « Autelière » (succès 8837, 6268, 6283) | l'état demandé n'a aucun lanceur dans le client |
| Quête 494 « Le Grand Manitou » | réservée aux acheteurs d'un ancien coffret ; remplacée par la 2484 (à confirmer) |
| Quête 2096 | ses 5 recettes n'existent pas dans le client (à confirmer) |
| 96 PNJ sans action « parler » | le jeu ne propose pas de leur parler : rien à prouver |
| Leng (4398-4400), Patogermen (3827), Rōnin (7879) au banc | injouables hors de leur scénario : sortis du compte |
| 17 recettes de cautions | non fabricables sur l'officiel |
| 4 sous-zones intérieures sans monstres | choix de ne pas en poser |
| 80 défis de boss | classés « hors » du compte des défis par le chantier des succès (raison non détaillée dans les sources) |
