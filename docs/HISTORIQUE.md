# Historique d'Astresang

Les grandes étapes du projet, résumées. Le détail de chaque version est dans la liste des versions du projet ;
les choix de jeu sont dans `DECISIONS.md`.

## Comment marchent les numéros de version

- Une **version Vn** est un **point de retour** posé à chaque réussite prouvée (le code compile, toute la suite de
  tests passe, l'essai est fait). Les numéros montent toujours (V1, V2… V452) et ne servent qu'une fois.
- Une version garde **tout ce qu'il faut pour revenir en arrière** : le code (étiquette `Vn` du dépôt), une copie
  des bases (comptes, personnages, monde), le mod du client et les programmes compilés. Un retour se fait en une
  commande.
- Le texte de chaque version cite souvent l'**étape** qui l'a produite : D0 = étape zéro, D1a = « réparer » le jeu
  de base, D1b = « compléter » ce qui manque, DP = panel et site, DL = launcher, D4 = communauté et ouverture.

---

## Septembre 2026 : le cadrage

- **26/09** : questionnaire de départ. Décisions de fond : client Dofus 3 figé en **3.6.10.11**, zéro lien avec
  Ankama, launcher qui télécharge tout depuis le serveur du projet, français par défaut. Le serveur part d'un
  **émulateur existant en C#**, repris avec l'accord de ses auteurs.
- Tri de plus de 1 000 fonctions d'un ancien serveur privé pris comme modèle (panel, outils du staff).
- **29/09** : le nom **Astresang** est choisi. Séances sur les comptes et la sécurité, puis le panel du staff.

## Octobre 2026 (1re moitié) : le cahier des charges

- **30/09 - 16/10** : dix séances de cadrage : jeu de base et réglages, identité (thème de l'Éclipse rouge),
  système d'Altérés, fin de jeu et économie, site et communauté, distribution et juridique, infrastructure, classes
  (avec la forgemagie « lisible »). À ce moment, le projet visait un jeu de dresseur inspiré d'**Osatopia**.
- **16-17/10** : étude des idées en vrac, **relecture complète** (contradictions tranchées), vérifications faites
  directement dans le client, puis cahier des charges final.
- **22-23/10** : derniers choix avant de coder. Règle retenue pour la suite : **réparer le jeu de base d'abord**,
  ajouter le reste ensuite.

## Fin octobre 2026 : le socle et la réparation du jeu (V1 à V60)

- **23-25/10, étape zéro** : code signé au nom d'Astresang ; **V1** (25/10) = premier point de départ, jeu jouable
  en local. **V2-V3** : plus aucun envoi vers Ankama, fermeture du jeu en une seconde. **V5** : squelette du site et
  du panel. **V6** : journal du client.
- **28-31/10, phase « réparer »** :
  - **V11** : le serveur ne croit plus le client (sorts, marche, zaaps, objectifs, équipement).
  - **V13** : socle des réglages (historique, retour arrière, profils développement et production).
  - **V14 et V28** : journaux de combat, puis combats rejouables à l'identique.
  - **V19 à V46** : effets des boss codés par lots (136 boss complets).
  - **V20** : identité du serveur (nom **Astropia**, icône, mod renommé).
  - **V21-V22, V45** : moteur des donjons à vagues ; 9 donjons à vagues sur 18 gagnés en jeu.
  - **V23** : français par défaut. **V27** : une seule formule de taux. **V29** : départ et défaites.
  - **V31** : clefs de donjon et reprise à la salle atteinte. **V32** : lien launcher-serveur chiffré.
  - **V37** : butins officiels. **V40** : tacle et fuite. **V41 et V44** : IA des monstres. **V43** : défis.
  - **V51 à V60** : bots Discord, comptes côté serveur, panel du staff, site des joueurs, premiers donjons à
    mécanique.

## Début novembre 2026 : compléter le jeu (V61 à V118)

- **V66** : rôles et droits du staff. **V69** : le launcher se connecte avec les comptes du site.
- **V73** : combats à plusieurs contre des monstres. **V74** : code PIN côté compte.
- **V77** : zones fermées par une quête, réglables. **V79 et V86** : sanctions et bannissements.
- **V82-V89** : hôtel de vente complet. **V83** : banque et échange. **V88** : **deux mondes** (test et officiel).
- **V92-V98** : percepteurs et coffre de guilde. **V93-V95** : amis, signalements, vente aux PNJ.
- **V96** : micro-sauvegardes toutes les 5 minutes. **V99** : bot testeur à deux clients.
- **V100 et V105** : **forge lisible** branchée au serveur puis dans la vraie fenêtre de forgemagie.
- **V101, V111** : tenues et préréglages d'équipement. **V104** : monstres agressifs.
- **V110** : recherche de donjon. **V114** : le staff en jeu (marque [MJ], invisibilité).
- **V116-V118** : succès payés, entrée en jeu et file d'attente, attitudes.

## Mi-novembre 2026 : reprises, launcher et preuves (V119 à V250)

- **V119-V152** : reprises des systèmes déjà faits ; plus de 760 défis sur 842 surveillés par le serveur.
- **V186-V202** : **nouveau launcher** (listes de fichiers signées, mises à jour signées, réparation, connexion,
  « Signaler un bug »).
- **V197-V199** : Almanax, avis de recherche, maisons.
- **V213** : données d'Osatopia 2 extraites (travail mis de côté depuis).
- **V220** : recette « phase 1 finie ». **V222-V223** : frise des actions et « Annuler cette action ».
- **V225-V237** : le bot testeur lit l'écran du jeu et y joue des gestes.
- **V235 et V245** : modération automatique (éteinte par défaut). **V238-V243** : classements, profil public,
  suggestions, tickets.

## Fin novembre 2026 : urgences, intégration de nuit et nouveau cap (V251 à V324)

- **22/11** : lots d'urgence (failles de copie d'objets et de kamas, PNJ et quêtes bloquantes). Le soir, pause du
  développement pour remettre le projet au propre.
- **23/11, nuit d'intégration (V272 à V306)** : zéro sortie réseau du serveur, gardiens de donjon, quêtes sans
  donneur, parcours d'un nouveau joueur, arène des âmes, création de guilde réparée.
- **24-26/11** : **V316** niveaux Oméga ouverts ; **V319** percepteurs dans la fenêtre de guilde (sans alliances) ;
  **V321** tutoriel au choix.
- **26/11 : nouveau cap.** Osatopia et les Altérés sont **mis en pause**. Objectif : un **Dofus standard fini à
  100 %** (la V1), base propre pour de futurs serveurs saisonniers. **V324** : les ajouts maison sont remis comme
  l'officiel par leurs réglages de départ (combats à 8, trousseau le mardi, etc.).

## Fin novembre - début décembre 2026 : finir la V1 (V325 à V452)

- **28-29/11** : **V327** rejoindre un combat par l'épée ; **V326** monstres qui errent ; **V328** bourses de kamas
  et kit de départ en objet ; **V332** sorts communs gagnés comme l'officiel ; **V344** quêtes jouables de bout en
  bout ; nombreux correctifs de sorts, d'objets et de cartes.
- **29-30/11** : décision de mettre **dans la V1** les événements officiels et **les 12 systèmes absents** du
  serveur. **V379 à V413** : Songes infinis, changement de classe, montures (étable, enclos, reproduction),
  alignement et JcJ, ligues du Kolizéum, missions de guilde, altérations, potions de transformation, compagnons,
  Vulkania et anomalies ; **V413** : preuve finale des 12 systèmes.
- **1-2/12** : lots de quêtes (V415 à V449), monstres posés, objets utilisables, raid de guilde (V434), fin des succès.
- **2-3/12** : **V450-V452** : gardiens d'anomalie, défis, le launcher suit la file d'attente.
- **Le 03/12/2026, la version en place est V452.** Environ 8 170 tests passent sur le serveur.

---

## Repères en chiffres

| Date | Version | Repère |
|---|---|---|
| 25/10/2026 | V1 | premier point de départ, jeu jouable en local |
| 31/10/2026 | V60 | fin de la phase « réparer » (socle, combats, boss, site et panel) |
| 08/11/2026 | V100 | forge lisible branchée au serveur |
| 19/11/2026 | V186-V202 | nouveau launcher |
| 23/11/2026 | V272-V306 | nuit d'intégration |
| 26/11/2026 | V324 | nouveau cap : la V1 « Dofus standard » |
| 30/11/2026 | V413 | les 12 systèmes de la V1 prouvés |
| 03/12/2026 | V452 | version en place |

Petites anomalies de la liste : **V392 n'existe pas** (son contenu est entré avec V393) ; **V303** a le même code
que V302 (seul le launcher local a été rafraîchi) ; **V362** porte un libellé sans le code, corrigé par V363.
