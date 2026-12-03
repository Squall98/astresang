# Où en est Astresang (état au 3/12/2026)

Serveur privé pour le client Dofus 3 version **3.6.10.11**, écrit en C# (.NET 10). Ce document dit, bloc par bloc,
ce qui marche, ce qui est prouvé et ce qui reste avant la « V1 » (le jeu standard complet, sans le contenu maison).

Les chiffres viennent de la page d'avancement du projet, recalculée le **3/12/2026 au matin**. Rien n'a été arrondi
à la main. Quand un chiffre est plus ancien, sa date est donnée.

---

## 1. Les deux grands chiffres

| Chiffre | Valeur au 3/12/2026 | Au 2/12/2026 | Au 1/12/2026 |
|---|---|---|---|
| **Jeu standard** (avancement du plan de la V1) | **96,1 %** (438 / 456 unités) | 94,5 % | 88,2 % |
| **Contenu prouvé** (moyenne des 15 blocs) | **94,1 %** | 93,8 % | 91,6 % |

### Comment ils sont calculés

- **Jeu standard** = unités finies ÷ toutes les unités de la V1. Une unité, c'est :
  - une étape du plan de la V1 (327 finies sur 337) ;
  - un lot de travail intégré dans le code (111 faits sur 111) ;
  - une tâche de fin (0 faite sur 8).
  Une étape compte « finie » seulement si elle a été **jouée** (par le bot testeur avec ou sans le jeu, ou à la
  main). Une étape « validée serveur » (code et tests faits, mais aucun cas joué avec le jeu) ne compte **pas**.
- **Contenu prouvé** = moyenne des 15 blocs du tableau ci-dessous. Chaque bloc = moyenne de ses parts, et chaque
  part = éléments **prouvés OK** ÷ tous les éléments (sorts, monstres, objets, quêtes…). Un élément sans mesure
  compte « pas mesuré », jamais OK. Les 5 blocs sans liste d'éléments (socle, combat, jeu de base, client,
  launcher) comptent leurs étapes finies sans réserve.
- **Un pourcentage compte du contenu réel prouvé**, pas des étapes de plan cochées. Les preuves possibles :
  - **le banc de rejeu** (projet `Astresang.Rejeu`) : rejoue un combat ou un sort sans jeu ni bot, par exemple un
    combat contre chaque monstre ;
  - **le bot testeur** (dossier `outils/bot-testeur/` du dépôt) : un faux joueur qui se connecte au vrai serveur, sans le
    jeu ou avec le vrai jeu, et joue des fiches de cas (entrer dans un donjon, finir une quête…) ;
  - **les essais avec le vrai jeu** (captures d'écran) ;
  - **les tests** du projet `Astresang.Tests` (dernière suite complète, 3/12/2026 : 8 170 réussis sur 8 171,
    1 ignoré, 0 échec). Les tests seuls ne suffisent pas à dire « prouvé » pour du contenu.
- **Donjons** : seule une **vraie victoire** compte (le bot gagne le combat lui-même). Un combat fini par la
  commande de secours du staff (`.gagner`) ne compte pas.

---

## 2. Tableau récapitulatif

| Bloc | Fait | Total | % | Comment c'est prouvé |
|---|---:|---:|---:|---|
| Classes et sorts | 836 | 836 | 100 % | banc (chaque sort des 19 classes) + bot |
| Monstres et boss (banc) | 1 601 | 1 669 | 95,9 % | banc : un combat par monstre, sans défaut connu |
| Monstres : une victoire par sous-zone | 436 | 440 | 99,1 % | bot, vraie victoire |
| **Donjons** (vraie victoire, entrée + salle 1 + boss) | **80** | **127** | **63 %** | bot, journaux de combat relus (2/12/2026) |
| Donjons, liste élargie de la page | 139 | 187 | 74,3 % | bot (même compte, lignes d'entrée comprises) |
| Défis de boss (succès) | 513 | 567 | 90,5 % | bot |
| **Quêtes** | **1 933** | **1 964** | **98,4 %** | bot (quête jouée de bout en bout) |
| Équipements | 4 080 | 4 150 | 98,3 % | bot |
| Objets utilisables | 3 190 | 3 240 | 98,5 % | bot (objet utilisé, effet vu) |
| Recettes fabriquées | 4 811 | 4 858 | 99,0 % | bot |
| Récolte (chaque ressource de chaque métier) | 89 | 89 | 100 % | bot |
| Boutiques | 34 | 34 | 100 % | bot |
| Marchands (« Acheter » répond) | 107 | 121 | 88,4 % | bot |
| Banque et coffres | 4 | 4 | 100 % | bot |
| Percepteurs | 7 | 9 | 77,8 % | bot |
| Chat | 12 | 14 | 85,7 % | bot |
| Guilde | 6 | 10 | 60 % | bot |
| Zaaps | 391 | 391 | 100 % | bot |
| Cartes | 11 423 | 11 815 | 96,7 % | bot |
| Bords de carte (passages) | 24 050 | 24 745 | 97,2 % | bot |
| PNJ | 4 405 | 4 415 | 99,8 % | bot |
| **Succès** | **1 898** | **1 921** | **98,8 %** | bot |
| Attitudes, tenues, préréglages | 343 | 344 | 99,7 % | bot |
| Panel, site, comptes, staff | 29 | 29 | 100 % | bot + navigateur sans fenêtre |
| Discord | 24 | 25 | 96 % | essai réel sur le Discord fermé |
| **12 systèmes ajoutés à la V1** | **108** | **113** | **95,6 %** | bot sans jeu (1/12/2026) ; avec le jeu 18 / 18 |
| Défis des boss d'événement (52 défis, 132 cas joués) | 114 | 132 | 86,4 % | bot (3/12/2026) |
| Socle et outils (étapes) | 60 | 67 | 89,6 % | étapes finies sans réserve |
| Combat (étapes) | 23 | 25 | 92 % | étapes finies sans réserve |
| Jeu de base (étapes) | 27 | 28 | 96,4 % | étapes finies sans réserve |
| Client (étapes) | 10 | 10 | 100 % | étapes finies sans réserve |
| Launcher (étapes) | 16 | 17 | 94,1 % | étapes finies sans réserve |

Notes sur ce tableau :
- **Quêtes** : la page d'avancement affiche 1 933 / 1 976 (97,8 %) ; le dernier compte du chantier des quêtes
  (2/12/2026) donne 1 933 / 1 964, après avoir sorti de la V1 deux quêtes impossibles (494, 2096). Les deux comptes
  n'ont pas tout à fait la même liste ; le plus récent (1 964) est retenu ici.
- **Donjons** : 127 = donjons suivis en « vraie victoire » (donjons classiques et expéditions). La page compte aussi
  139 / 187 sur une liste plus large (187 lignes de donjons). Le chiffre à suivre est **80 / 127**.
- Les pourcentages des 15 blocs de la page (base du « contenu prouvé ») : socle 89,6 · combat 92 · monstres 97,5 ·
  classes 100 · donjons 82,4 · objets 98,4 · métiers 99,5 · économie 91,5 · social 72,8 · monde 98,4 ·
  personnage 99,9 · jeu de base 96,4 · client 100 · panel/site/Discord 99,2 · launcher 94,1.

---

## 3. Bloc par bloc

### Classes et sorts — 100 %
- **Marche** : les 836 sorts des 19 classes passent au banc et au bot.
- **Reste** : rien de mesuré. Quelques rendus à l'écran sont à regarder par des humains (voir `BUGS-ET-LIMITES.md`).

### Combat — étapes 24 / 25
- **Marche** : moteur de combat, tacle (y compris tacle total, vu avec le jeu le 3/12/2026), défis (y compris défis
  de boss imposés), poisons, invocations, combats de groupe jusqu'à 8 joueurs (réglage `combats_groupe.max_joueurs`),
  reprise après un plantage du serveur.
- **Reste** : les **combats à plusieurs vrais joueurs** (2 à 4 comptes humains) ne sont pas joués : prouvés par
  les tests et le banc (4 joueurs simulés), et à 3 bots. Le cas qui bloque : Silf le Rasboul Majeur, qui ne prend
  qu'1 dégât par coup tant qu'on ne joue pas sa mécanique.

### Monstres et boss — 97,5 % (étapes 11 / 15)
- **Marche** : 1 601 monstres sur 1 669 gagnés au banc ; une vraie victoire dans 436 sous-zones sur 440. Les
  déclencheurs de vie (perd / gagne de la vie), plusieurs règles qui lèvent l'Invulnérable et les gestes de boss
  (pousser, se mettre hors ligne, tuer collé…) ont été corrigés ou ajoutés fin novembre et le 1/12/2026.
- **Reste** :
  - ≈ 68 monstres encore « combat sans fin » ou « ne frappe pas » au banc : surtout des boss dont il faut jouer la
    mécanique (Hyperscampe, Crocabulia, Moon, Blop Multicolore, Takomako…).
  - 4 sous-zones sans monstres (choix de ne pas en poser à l'intérieur).
  - 4 étapes « validée serveur » sur les **effets des boss**, à voir avec le jeu par des humains : partage du Père
    Ver, tentacules du Kralamoure, Kanigroula qui dévoile un Sram, Déchireuse qui foudroie le joueur marqué,
    double du Supervizœuf.
  - Sortis du compte : Leng (3 grades), Patogermen, Rōnin (rien dans le client ne leur ôte l'Invulnérable hors de
    leur scénario).

### Donjons — 80 / 127 en vraie victoire (2/12/2026)
- **Marche** : les 187 entrées et premières salles passent ; 80 donjons gagnés de bout en bout par le bot. Un défaut
  du Kimbo (sorts vers un allié jamais lancés) a été corrigé le 1/12/2026 ; le damier de glyphes part maintenant.
- **Reste** : 47 donjons. Le bot (joué en paire puis en groupe de 3 et 4 bots niveau 200 : tank, soin, dégâts) a
  atteint sa limite : 177 cas rejoués en paire le 2/12/2026 sans aucun gain. Liste et causes dans
  `BUGS-ET-LIMITES.md` (section 2). Le serveur a été comparé au client pour les 10 plus durs : conforme, sauf un
  écart possible sur Crocabulia.
- **Recherche de donjon** : marche par le chat et à 2 bots ; la fenêtre officielle « Prêt à entrer » est coupée
  (réglage `recherche_donjon.fenetre`, éteint) tant qu'elle n'est pas vue à l'écran ; l'inscription à 4 vrais
  joueurs n'est pas jouée.

### Quêtes — 1 933 / 1 964
- **Marche** : 1 933 quêtes jouées de bout en bout par le bot, aucune en échec actif.
- **Reste** : 31 quêtes « retirées », qui attendent un humain ou une donnée :
  - 9 à plusieurs joueurs ou tutoriel (252, 286, 314, 610, 611, 676, 842, 2502, 2545) ;
  - 10 au contenu variable ou tiré au hasard (749, 1849, 2050, 2122, 2525, 1570, 1600, 2065, 2070, 2157…) ;
  - 3 sur cartes générées (Songes, donjons : 2037, 2074, 2080) ;
  - 8 lieux introuvables dans les données (324, 606, 634, 1426, 1583, 1906, 2083, 2422…) ;
  - 1 mécanique à coder : **312** (branche « en retard » de 311, il faudrait garder l'heure de fin de la 310).
- Plusieurs PNJ et phrases ont été **posés au jugé** (voir `BUGS-ET-LIMITES.md`, section 3).

### Succès — 1 898 / 1 921
- **Marche** : capture de montures sauvages, recrues des Justiciers, « parler à un dieu », halls de guilde, cadeaux
  de Nowel, Dopeuls des temples, gardiens des anomalies… ont été branchés ou prouvés du 1 au 2/12/2026.
- **Reste** : 23 succès, dont 5 hors V1 (artisanat coopératif 113 et 770 ; défi 2086 : 8837, 6268, 6283) et des
  succès d'événement que le bot ne tient pas.

### Objets — 98,4 %
- **Marche** : 4 080 équipements sur 4 150 ; 3 190 objets utilisables sur 3 240 (il y en avait 575 en échec le
  1/12/2026 au matin : altérations, boîtes, porte-signes, gemmes, smileys, cadeaux emballés, potions de guilde…).
- **Reste** :
  - ≈ 70 équipements « KO » : ils s'équipent, mais leur condition n'est pas lue (conditions d'événement, de date,
    d'attitude connue ; le serveur laisse passer), ou ce sont des compagnons équipés qui ne combattent pas.
  - Objets utilisables : prismes et gardes d'alliance (hors V1), dons d'alignement à prouver, quelques objets à
    effet non codé (montre, visiondage, clé, hall de guilde…).
  - Beaucoup de contenus d'objets sont **supposés** (boîtes, objets sans données) : voir `BUGS-ET-LIMITES.md`.

### Métiers et récoltes — 99,5 %
- **Marche** : 4 811 recettes sur 4 858 ; chaque ressource posée se récolte (89 / 89) ; forgemagie, ateliers.
- **Reste** : 30 recettes du métier « Base » dont l'établi n'est connu nulle part (recettes de quête) ; forgemagie
  et sculptemage « pas mesurés » au bot (jouées à la main et par les tests).

### Économie — 91,5 %
- **Marche** : boutiques (34 / 34), banque et coffres (4 / 4), HDV, échange, maisons.
- **Reste** : 14 marchands dont la boutique s'ouvre vide (catalogue inconnu) ; percepteurs : un défenseur qui entre
  pendant le placement et qui pilote le percepteur, à voir à l'écran.

### Social — 72,8 % (le bloc le plus bas)
- **Marche** : chat et ses canaux, amis, groupes, guildes, coffre de guilde, XP de guilde, emballage, potions de
  guilde.
- **Reste** : ce sont des points **à voir à l'écran**, pas des échecs du serveur : bulle d'émoticône et aura vues
  par l'autre joueur ; pods envoyés à l'entrée / sortie de guilde et avec une cape ; un percepteur qui ramasse
  à chacun des 3 combats de sa sous-zone.

### Monde — 98,4 %
- **Marche** : zaaps 100 %, cartes 96,7 %, bords 97,2 %, PNJ 99,8 %, succès 98,8 %, quêtes 97,8 % (compte de la page).
- **Reste** : ≈ 390 cartes et ≈ 700 bords non prouvés ; 10 PNJ « à voir » (réponses qui demandent un état de
  quête que le staff ne sait pas poser).

### Personnage — 99,9 %
- Attitudes 325 / 326, tenues 9 / 9, préréglages 9 / 9.

### Les 12 systèmes ajoutés à la V1 — 108 / 113 (1/12/2026)
Vulkania, anomalies temporelles, montures, alignement, missions de guilde, ligues, Songes, altérations,
compagnons, transformations, changement de classe, succès de ces systèmes.
- **Marche** : chaque système a au moins un cas OK ; avec le vrai jeu 18 / 18.
- **Reste** : 5 combats de boss que le bot ne gagne pas (Noximilien ×2, Champion de l'Aurore Pourpre ×2, gardien du
  Marché de Kelba). Deux points « à voir » : fenêtre des potions de nom et de couleurs (texte du sexe), ailes
  enregistrées mais invisibles à l'écran.

### Événements de l'officiel (Vulkania, anomalies…) — 114 cas OK sur 132 (3/12/2026)
- **Marche** : événements ouverts et fermés par le staff, gardiens posés, 76 / 77 succès d'événements.
- **Reste** : 18 cas de défis de boss que le bot ne tient pas (Tour minérale, Champion, Corbeau Noir, Brâkmar / Julith 5663,
  Qilby, Noximilien, Percimol, Grincheux de Nowel, Minoboule). Julith (5663) et deux Chronomorphes **ne jouent
  aucune action** : piste de défaut non corrigée (voir `BUGS-ET-LIMITES.md`).

### Socle et outils — étapes 65 / 67
- **Marche** : réglages, sauvegardes, journal, sécurité (aucun envoi vers Ankama), outils.
- **Reste** : le dépôt GitHub et ses droits ; l'ouverture d'une bêta fermée.

### Panel, site et Discord — 99,2 % (étapes 57 / 58)
- **Marche** : comptes, sanctions, signalements, staff, site joueur, Discord fermé construit (salons, rôles, bots).
- **Reste** : le webhook du salon public du Discord (un geste de l'équipe) ; la file d'attente vue dans le vrai
  launcher (code fait le 3/12/2026, pas vu à l'écran ; pas de bouton « Quitter la file »).

### Launcher — étapes 16 / 17
- **Marche** : connexion, mises à jour, contrôle des mods, monocompte, plantages.
- **Reste** : créer et garder les **clés de signature** des mises à jour (geste de l'équipe).

### Client — 10 / 10
- Mod client (AstresangFix) : tout ce qui était prévu pour la V1 est fait.

---

## 4. Ce qui reste pour la V1 (18 unités au 3/12/2026)

### 10 étapes
| Quoi | Qui | Ce qu'il faut |
|---|---|---|
| Effets des boss (4 étapes) | humains | Père Ver (partage), Kralamoure (chaîne des tentacules), Kanigroula qui dévoile le Sram, Déchireuse qui foudroie le joueur marqué, défaut du double du Supervizœuf |
| Combats à plusieurs | humains | Silf : le défi « Temps qui court » est bien imposé, mais il faut de vrais joueurs pour sa mécanique |
| Recherche de donjon | humains | voir la fenêtre officielle à l'écran ; inscription à 4 vrais joueurs |
| Entrée en jeu (file d'attente) | humains | voir la phrase de file dans le vrai launcher, serveur plein |
| Dépôt GitHub | l'équipe | dépôt et droits |
| Bêta fermée | l'équipe | ouvrir la bêta |
| Clés de signature du launcher | l'équipe | créer et garder les clés |

### 8 tâches de fin
| Tâche | Ce qu'il faut |
|---|---|
| Rejouer en jeu des corrections récentes | HDV par lots, gemme, barre, fiche joueur, Klasmor ; code PIN d'un compte neuf |
| Connexion au launcher | essai de l'équipe |
| Comptes d'essai | ranger les comptes d'essai de la vraie base (script prêt, accord de l'équipe) |
| Adresse publique du site | à choisir et acheter |
| Wiki | texte écrit, page à monter quand l'adresse existe |
| Ménage des fichiers de travail | valider le plan de rangement |
| Donjons en vraie victoire | 80 / 127 ; les 47 restants demandent des humains ou un bot bien plus fort |
| Défis des événements | 114 ok / 18 au bot ; Julith inactive à comprendre |

Estimation de la page d'avancement (3/12/2026) : ≈ 47 h de travail ; fin probable vers le 5/12/2026 (entre le
4/12 et le 8/12), **sans compter** les essais humains de la bêta, qui ne retiennent aucune étape.
