# Décisions de jeu d'Astresang

Ce fichier rassemble les **choix de jeu** pris pour Astresang : règles, contenu, réglages de départ, ce qu'on garde
ou non du jeu officiel. Il sert à celui qui code ou qui règle le serveur. L'organisation du travail n'y est pas.

## À lire d'abord

- **Le cap actuel (décidé le 26/11/2026)** : Astresang est d'abord un **serveur Dofus standard, fini à 100 %** :
  c'est la **V1**. Elle reprend le contenu de base du jeu officiel (client **3.6.10.11**), sans Altérés et sans
  contenu inventé, sauf quelques ajouts maison gardés exprès (liste plus bas). Cette base propre servira ensuite de
  point de départ (un « fork ») pour des **serveurs saisonniers**.
- **Osatopia et « les Altérés »** (le jeu de dresseur imaginé au départ) sont **en pause**. Ils reviendront plus tard,
  sous forme de saison. Les décisions qui ne concernent qu'eux sont marquées **« en pause »** et regroupées à la fin.
- **Règle d'or depuis la fin octobre 2026** : **l'officiel d'abord**. Quand on ne sait pas, on fait comme le jeu
  officiel ; on n'invente rien. Si une donnée manque, on la cherche (client, journaux, essais) ; si elle reste
  introuvable, on la note « supposée » et on la rend **réglable**.
- **Presque tout est réglable dans le panel** (interface web du staff). Les chiffres ci-dessous sont des **valeurs
  de départ**. Un réglage qui coupe un ajout maison permet de revenir en arrière sans toucher au code.
- Quand deux décisions se contredisent, **la plus récente gagne**. Les décisions remplacées sont signalées.

---

## 1. Socle et comptes

### Le jeu et ses données
- **Version figée** : client Dofus 3 **3.6.10.11**, pour ne rien casser avec les mises à jour (26/09/2026).
- **Zéro Ankama** : ni le jeu, ni le launcher, ni le serveur ne contactent les serveurs d'Ankama, même pendant un
  essai. Les envois du client (rapports de plantage, statistiques) sont coupés dans le mod (24/10/2026). Client,
  packs HD et 4K et mises à jour viennent du serveur d'Astresang.
- **Données officielles** : butins officiels monstre par monstre ; recettes du client 3.6 (pas celles de 3.7) ;
  les 7 erreurs d'Ankama sur des monstres sont corrigées comme Ankama l'a fait dans sa version suivante (28-30/10).
- **Aucune base de données tierce** n'est utilisée comme source : ce qui vient du jeu est tiré du client, des
  journaux ou de nos propres essais (22/11/2026).
- **Langue** : français par défaut (jeu, launcher, serveur, console) ; anglais et espagnol au choix ; tous les
  textes maison sont dans des fichiers à part, traduisibles. **Le jeu dit « vous » au joueur**, comme les textes
  d'Ankama. Ton : clair d'abord, une touche d'univers dans les astuces (25/10).
- **Nom affiché du serveur** : « **Astropia** », le serveur de test « **Astropia · Bêta** » (25/10). À vérifier
  avant toute diffusion publique que le nom n'est pas déjà pris.
- **Images et musiques d'Ankama** gardées pour l'instant ; à remplacer avant toute diffusion publique.

### Comptes
- **Un compte unique** pour le site, le launcher et le panel (29/09). Création **sur le site seulement** ; le
  launcher sert à se connecter. Connexion par **email ou nom de compte** ; le nom de compte est privé, le pseudo
  affiché est séparé.
- **Une adresse email = un seul compte** ; les variantes d'une même adresse (points, « + ») comptent comme la même
  (17/10).
- **Mot de passe** : 6 caractères au moins, sans règle de complexité, avec un indicateur de force. Stocké en
  **Argon2id + poivre** (clé hors de la base).
- **Mot de passe oublié** par lien email ; changer de mot de passe déconnecte partout ; un changement d'email
  prévient l'ancienne adresse avec un lien « annuler ».
- **Double authentification** (application TOTP) : **obligatoire pour le staff**, facultative pour les joueurs. Un
  seul long **code de récupération**, changé après usage.
- **Code « nouveau PC »** par email : 6 chiffres, 15 min, 3 essais. Demandé pour un nouveau PC toujours, pour une
  nouvelle IP seulement si le pays ou l'opérateur change. Pour un joueur avec double authentification, l'appli
  remplace le code, et un email d'alerte sans code part quand même.
- **« Ce n'est pas moi »** : sessions coupées, compte verrouillé, staff prévenu ; le joueur se débloque en changeant
  son mot de passe par email.
- **Code PIN** (protège échange, HDV, jeter, supprimer un personnage…) : le système existe (3 essais, gel 1 h,
  mémorisé 30 jours par PC), mais il est **coupé au départ**, réglable au panel (26 et 29/11/2026).
- **Rester connecté** au site et au launcher : 30 jours, lié au PC, jamais le mot de passe.
- **Personnages par compte : 5, comme l'officiel** (29/11/2026 ; remplace 8). Le fondateur et le haut du staff
  peuvent en créer plus.
- **Captcha** : fait par le site lui-même, sans service extérieur, après 3 échecs de connexion (26/11/2026).
- **Staff** : deux comptes par membre (un joueur sans droit, un staff), avec des adresses différentes.

### Un joueur, un compte en jeu
- **Règle prévue** : 1 compte en jeu par PC et 1 par IP, avec des exceptions (foyer déclaré par « code d'appareil »,
  IP d'opérateur mobile, compte de test, compte staff). Empreinte du PC tolérante (3 éléments sur 4) ; jouer sur
  plusieurs PC ou changer une pièce n'est jamais bloquant. Machine virtuelle repérée et notée.
- **Pendant la phase entre amis**, la règle « un compte par PC » est **éteinte** ; le staff voit les comptes d'un
  même PC. À rallumer avant l'ouverture publique (23/11/2026).
- **VPN refusés par défaut**, sauf case cochée par le staff sur un compte (gardé dans la V1).
- **Multicompte prouvé** : le panel propose les comptes liés, le staff coche ; rien d'automatique.

### Le serveur
- **Deux mondes seulement** : test (bêta, réservé au staff et aux bêta-testeurs) et officiel, avec aller-retour sans
  relancer le jeu.
- **Ouverture pilotée au panel** : fermé, bêta fermée (liste blanche), bêta ouverte, ouvert ; plafond de joueurs,
  file d'attente, maintenance avec message.
- **Deux profils** : développement (tout se coupe) et production (le serveur **refuse de démarrer** si un réglage
  dangereux est allumé, en disant lequel).
- **Réglages** : historique et retour arrière ; appliqués tout de suite si possible, sinon redémarrage programmé
  avec annonces en jeu et compte à rebours.
- **Micro-sauvegardes** du jeu en ligne toutes les 5 minutes (réglable).
- **Journaux de combat** détaillés (de quoi rejouer un combat à l'identique), gardés **2 ans** au départ ; sans
  limite pour un combat marqué « garder » ou lié à une sanction.
- **Le serveur vérifie tout** : il ne croit pas le client (sorts, marche, zaaps, objectifs, équipement, distance de
  récolte…). Les **ordres impossibles** sont refusés et notés ; la connexion est coupée si ça insiste (20 en 1 min ou
  100 par seconde) ; ce n'est pas une sanction.
- **Lien chiffré** (TLS standard) entre launcher, jeu et serveur ; la clé du serveur est vérifiée.
- **À la mise en ligne** : seul le port du jeu est ouvert, derrière un **relais** (la vraie adresse du serveur n'est
  jamais publiée), administration par VPN ; le serveur récupère seulement le programme compilé et signé.

---

## 2. Taux, progression et règles générales

- **Taux réglables au panel** : XP du personnage, XP des métiers, butin, kamas, événements temporaires. **Taux global**,
  jamais par type d'objet. Le multiplicateur de kamas ne touche **que les kamas des monstres**, jamais les ventes aux
  PNJ. Une seule formule de cumul ; la commande `.taux` affiche le vrai total couche par couche.
- **Valeurs de taux de la V1 : choix incertain.** Le cadrage prévoyait XP ×3 jusqu'au niveau 49 puis ×2, butin ×1,5,
  métiers ×2, kamas ×1 ; mais la consigne « l'officiel d'abord » a remis les réglages de test aux valeurs
  officielles (28/10). À trancher au panel avant l'ouverture.
- **Plafond des bonus personnels** : +50 % pour l'XP et pour le butin. Le **bonus du jour de l'Almanax est hors de ce
  plafond**, comme un événement (21/11).
- **Niveaux Oméga ouverts**, comme l'officiel (niveau 1889 au plus ; +5 pods et +1 place d'HDV par niveau Oméga,
  ni capital ni vie) (25/11/2026).
- **Pas d'énergie dans la V1** : elle reste pleine. Une défaite coûte la moitié des PV : hors donjon, retour au point
  de sauvegarde à 50 % de vie ; en donjon, retour à l'entrée à 50 %. À rediscuter avant l'ouverture (21/11).
- **Départ** : **tutoriel au choix**, comme l'officiel (le suivre ou le passer) (25/11). À la sortie du tutoriel :
  **trousseau de clefs + Panoplie de l'intrépide** (29/11). Un objet consommable « **kit de départ** », dont le
  contenu se règle au panel, existe aussi (28/11).
- **Bourses de kamas** : allumées, comme l'officiel (28/11).
- **Zones bloquées par une quête** : réglable zone par zone, **tout ouvert au départ**.
- **Zaaps** découverts en entrant sur leur carte ; titres et ornements gagnés par les succès (comme l'officiel).
- **Succès** : ils donnent leur XP et leurs kamas comme la fenêtre du jeu ; les succès cachés par le jeu le restent.
- **Groupes de monstres plafonnés en zone de départ** : au plus 3 monstres à Incarnam et 4 dans la Cité d'Astrub
  (réglable) (23/11).
- **XP des petits monstres** : quand le client met 0, une formule la calcule jusqu'au niveau 20 (29/11).
- **Monstres qui errent** comme l'officiel ; aucun groupe posé sur un PNJ, un objet ou un passage. Une sous-zone sans
  carte extérieure reçoit ses monstres sur ses cartes intérieures (maisons, banques, boutiques, zaaps exclus).
- **Butin de début de jeu** : taux de la version récente gardés pour les pièces de l'Aventurier (20 % au lieu de
  2 %), à surveiller (30/10).

---

## 3. Combat

- **Combats de groupe : jusqu'à 8 joueurs**, comme l'officiel (26/11/2026 ; remplace la limite de 4).
- **Rejoindre un combat par l'épée** posée sur la carte pendant le placement (28/11).
- **Tacle et fuite** allumés par défaut (règle officielle, 30/10).
- **Résistances en %** : leurs baisses et hausses comptent dans tous les combats, comme l'officiel (03/11).
- **IA des monstres** : ils visent en priorité le plus proche, l'invocation avant le personnage ; ils font des coups
  critiques au taux de leurs sorts.
- **Rogne (Ouginak)** : la provocation est gardée (le monstre est attiré), avec un réglage pour revenir à l'officiel
  (30/10).
- **Monstres agressifs** : comme l'officiel (délai de 10 s, vision des données). Pas d'agression dans une salle de
  donjon. Un joueur en dialogue, boutique, échange, banque ou HDV est épargné ; devant un atelier, il peut être
  agressé (l'atelier se ferme avant). Un groupe agressif qui apparaît peut attaquer un joueur immobile (22/11).
- **Étoiles des groupes de monstres** : **éteintes** (retirées par Ankama) (26/11).
- **Défis** : un bonus d'XP et de butin par défi réussi ; deux défis réussis en donjon s'additionnent. Intouchable et
  Barbare reviennent, revus. Les dégâts automatiques (poisons, renvois) ne font pas rater un défi de cible.
- **Défis imposés dans les salles de boss** : allumés comme l'officiel ; les réussir donne le succès du donjon, sans
  bonus (21/11). Les 89 défis officiels qui ne demandent pas de donjon s'activent aussi hors donjon (23/11).
- **Staff en combat** : `.gagner` donne des gains normaux, comme une vraie victoire ; `.annuler` : ni gagnant ni gain.
  Mais **un donjon n'est « prouvé » que par une vraie victoire**, jamais par `.gagner` (29/11). Le bot d'essai peut
  être renforcé pour finir un donjon, le combat restant joué jusqu'au bout (30/11).
- **Compagnons** : combattants de son camp pilotés par le maître ; seulement contre des monstres (pas en JcJ, défi,
  agression, Kolizéum, percepteur) ; ils tombent avec le maître ; ni XP, ni kamas, ni butin.
- **Changement de classe** : par les potions officielles, avec la fenêtre du jeu ; le capital est rendu à répartir,
  les parchemins de caractéristique sont gardés.
- **Alignement et JcJ** : agression seulement sur les cartes que le client autorise, ailes sorties des deux côtés,
  écart de 30 niveaux au plus, neutres jamais agressés. Honneur gagné/perdu borné entre 0 et 20 000 (valeurs
  supposées, réglables).
- **Kolizéum et ligues** : cote de type Elo (départ 1000, K = 32), saisons du client puis saisons de 90 jours ;
  récompenses en Kolizetons et ornement selon la meilleure ligue (supposé, réglable).

---

## 4. Sorts

- **Sorts de classe officiels** dans la V1 (les kits de dresseur d'Osatopia sont en pause).
- **Sorts communs gagnés comme à l'officiel** (donjon, PNJ, quête…) au lieu d'être donnés à tous ; les personnages
  existants gardent ceux qu'ils ont (29/11/2026). Remplace une liste « gardés / retirés » d'octobre.
- **Maîtrise des Invocations** : son combat d'épreuve officiel est codé (30/11).
- **Capture d'âme** : la pierre se porte dans l'emplacement 31, comme le client 3.6. **Les âmes de boss ne tombent pas
  comme un butin** : seulement par le sort de capture (30/10).
- **Pelle Animée** : reçoit le sort officiel le plus proche.
- **Eliotrope** : la classe reste ouverte ; ses effets de passage (1181 à 1183) sont codés pour la V1 (23/11).
- **Zones à direction forcée** : une zone forcée suit toujours la même direction, comme le client 3.6 (29/11).
- **Coup de poing** sans arme : géré comme l'officiel.

---

## 5. Quêtes

- **Priorité** : les quêtes ne sont pas le plus grave pour un serveur privé ; on corrige d'abord ce qui bloque le
  début du jeu ou l'accès à un donjon (22/11).
- **Conditions d'alignement** des quêtes vérifiées comme l'officiel : il faut rejoindre un camp pour faire les
  quêtes d'un camp (23/11).
- **Quête sans phrase d'ouverture** : le donneur ajoute « Accepter la quête » à sa première phrase (allumé, 29/11).
- **Phrase introuvable** : quand la phrase demandée par la première étape n'est dite par aucun PNJ, le donneur la dit
  lui-même (réglage réservé à ces quêtes, 30/11).
- **Quêtes à vagues** : le combat est lancé par le PNJ quand le personnage est à la bonne étape.
- **Quêtes réservées à un serveur saisonnier** (critère de type de serveur Osatopia) : **hors V1**, refusées sur le
  serveur standard pour que leurs suites ne s'ouvrent pas par erreur (30/11).
- **Avis de recherche** : affiches des milices cliquables, retour du recherché 180 min après sa capture, `.avis` dit
  seulement s'il est « dans les parages ».
- **Almanax** : une offrande par jour et par personnage ; bonus du jour hors plafond.
- **Objet « Carte Rongée »** : son double-clic lance sa quête, comme le serveur officiel (30/11).

---

## 6. Donjons

- **Clef** prise à l'entrée. Après une défaite, chacun garde **sa salle atteinte pendant 1 h** sans nouvelle clef ;
  un nouveau groupe repart de la salle la moins avancée de ses membres.
- **Trousseau de clefs** : rechargé **le mardi** (7 h, heure supposée), comme l'officiel ; remplace le « 48 h » de
  départ (26/11). La clef est acceptée pendant la recharge.
- **Clefs qui tombent des monstres** : **gardées** (ajout maison assumé) : un tirage **par joueur** et par combat,
  2 % + 0,5 % par monstre, 5 % au plus, hors taux de butin ; seulement sur les monstres de la sous-zone de l'entrée.
- **Recherche de donjon** (fenêtre officielle, serveur maison) : gardée. 60 s pour accepter, un refus bloque 10 min,
  au plus 20 niveaux sous le niveau conseillé. **Bonus de groupe : 0 au départ** (réglable).
- **Appel du groupe** chez le gardien (`.venir`), avec l'accord de chacun (60 s).
- **Donjons à vagues** : une vague est finie quand tous ses monstres sont morts, boss compris ; annonce « Vague n sur
  total ».
- **Cas particuliers** : le joueur contrôle le Pantin de Dramak ; entrée libre au Kralamoure (sans les 49 dalles) ;
  Eliocalypse : saut direct au combat final ; labyrinthes du Minotoror et du Dragon Cochon : à faire plus tard (le
  boss se joue déjà) ; Givrefoux, Plateau des Craqueleurs, Talok et l'Andésite : **fermés jusqu'à preuve** (29/11).
- **Combats très durs** (Torkélonia, Kabahal, Eliocalypse…) : à essayer par de vrais joueurs à la bêta.

---

## 7. Objets et économie

- **Forgemagie : « forge lisible »** (ajout maison **gardé dans la V1**, 26/11) : les vraies règles de Dofus (poids,
  reliquat de 101), tout est affiché, aucune attente.
  - Chaque rune montre sa chance (90 % loin du max, 50 % au dernier cran). Un échec fait baisser **une** autre ligne,
    annoncée avant la fusion et enregistrée sur l'objet côté serveur (pas de triche par reconnexion).
  - **Exos** : +1 PA, PM ou PO, une seule par objet ; plafonds 12 PA, 6 PM, 6 PO ; 10 % de chance ; réussite
    garantie au 30e essai. **Overs** permis (101 de poids au plus par ligne et pour exo + overs ensemble).
  - **Chaleur** seulement sur les essais d'exo et d'over, jamais bloquante. **Stabilisant** fabriqué par les
    forgemages, jamais en boutique. **Orbe** de remise à zéro obtenue en jeu.
  - Métier : Ra au niveau 60 ; exo, over et stabilisant au niveau 100. Tout ce qui aide à forger s'obtient en jeu,
    jamais en boutique.
- **HDV** : vendre, acheter, retirer, historique et prix moyens comme l'officiel. Confort du mod : le sac s'ouvre à
  côté de l'HDV et le double-clic met en vente.
- **Vente aux PNJ** : 10 % du prix de l'objet (1 kama au moins), jamais plus que son prix d'achat chez un marchand.
- **Banque** par compte ; piles identiques regroupées.
- **Onglets d'inventaire** : les 8 « boîtes de rangement » du client, créées et nommées par le joueur, gardées par
  personnage.
- **Tenues** : plusieurs tenues par personnage ; **préréglages d'équipement** : oui.
- **Objets ou kamas en double** : gelés automatiquement (ni vente ni échange) + alerte du staff ; rien supprimé.
- **Gros transfert** : alerte au-dessus de 5 millions de kamas ou 25 % de la fortune.
- **Monnaie maison de l'ancien code** (et ses marchands) : coupée par un interrupteur, code gardé pour plus tard.
  « Ogrines » est un nom provisoire, à changer avant toute diffusion publique.
- **Marchands du tournoi** (hérités du code de départ) : seulement pendant la bêta, dans une salle ouverte par `.shop`
  ; **supprimés à la sortie du serveur**.
- **Boutiques « de cosmétiques »** : deux sont remplies en kamas, les dix autres masquées (monnaie absente, abonnement
  ou liste inconnue) ; le mod retire « Acheter » de leur menu (25/11).
- **Maisons** : achat, vente, code, coffre ; une maison sans prix connu prend le prix officiel d'une maison de sa
  ville et de sa taille (21/11).
- **Familiers** : neufs au niveau 0 (comme Dofus 3) ; ils montent avec les croquettes et potions d'XP. L'XP de combat
  donnée au familier est **éteinte** (26/11). Familiers qui mangent des ressources : plus tard.
- **Montures** : élevage officiel (étable, enclos, jauges, reproduction) dans la V1 ; valeurs absentes du client
  supposées et réglables.
- **Mode marchand** : plus tard, quand la population le demandera (risque de failles).
- **Vote, ogrines, boutique, VIP** : **après la V1**, juste avant l'ouverture.

---

## 8. Métiers

- **Recettes du client 3.6** ; dans Dofus 3, un personnage peut avoir tous les métiers.
- **Métier « Base »** : rien d'inventé ; une recette non fabricable à l'officiel ne l'est pas ici (21/11).
- **Établis de quête** posés comme à l'officiel.
- **Une récolte à la fois** ; distance de récolte contrôlée par le serveur.
- **Ressources jamais posées** : Bloc de pierre, Cawotte et Papier d'emballage posés et récoltables (29/11).

---

## 9. Social et guilde

- **Pas d'alliances** (trop peu de joueurs) : alliances, prismes et AvA plus tard (25/11). La guilde garde ses
  avantages d'autrefois.
- **Percepteurs** : dans un onglet de la **fenêtre de guilde** (par le mod), avec attaque et défense ; une **fenêtre
  de récolte propre**, comme l'officiel ; améliorations selon la guilde ; XP du percepteur pour la guilde.
  Chiffres de récolte : **à mesurer sur l'officiel** avant de les poser.
- **Coffre de guilde** : à la banque, comme l'officiel ; 4 onglets de 100 cases, débloqués avec le niveau de guilde ;
  droits par rang.
- **Droits dans la guilde** : par les rangs, comme l'officiel.
- **XP donnée à la guilde par les membres** (ancien Dofus) : **gardée** (choix du membre, `.xpguilde`).
- **Missions de guilde** : 12 missions par semaine, remise à zéro le mardi à 7 h, comme l'officiel.
- **Ressources de guilde** (kamas et monnaies) : cachées dans la V1, gardées pour une saison.
- **Chat** : anti-flood automatique par paliers ; liens bloqués sauf liste blanche ; filtre de mots ; tout est
  journalisé. Les messages privés ne sortent jamais du panel.
- **Amis** : pseudo + tag à 4 chiffres ; bloqués et ignorés ne peuvent plus envoyer de message ni d'invitation ;
  statut de connexion comme l'officiel.
- **Attitudes** : au départ, seulement « S'asseoir » (officiel) ; les autres se gagnent.
- **Classements** : Niveau et Guildes (sans comptes de test ni staff). **Profil public** par blocs, chacun choisit
  qui voit quoi ; la fortune n'est jamais visible.

---

## 10. Événements du jeu

- **Les événements officiels font partie de la V1** (29/11) : Vulkania, Anomalies Temporelles, Songes infinis, et
  les 52 défis de boss qui en dépendent.
- **Vulkania** : ouvert du 1er juillet au 31 août (supposé, réglable).
- **Anomalies** : 6 ouvertes à la fois, une nouvelle toutes les 20 minutes ; +120 % d'XP et de butin dans la
  sous-zone (chiffres d'un guide public, supposés).
- **Les 12 systèmes du jeu officiel absents au départ** sont **dans la V1** (29-30/11) : élevage et montures,
  alignement, missions de guilde, ligues, bribes de rêve, altérations, compagnons, potions de transformation,
  changement de classe, etc.

---

## 11. Launcher et client

- **Un seul exe** (`Astresang.exe`), installation sans droits administrateur, désinstalleur ; **.NET embarqué** ;
  le client livré contient son dossier .NET portable : le joueur n'installe rien d'autre.
- **Mises à jour signées** : notre propre liste de fichiers, signée (deux clés, principale et secours) ; bouton
  « Réparer » ; packs HD et 4K en option ; adresse de téléchargement modifiable par la liste signée.
- **Aucun certificat de signature** du launcher (il afficherait un nom civil) ; l'avertissement de Windows est
  expliqué sur la page de téléchargement.
- **Connexion** : identifiant dans le launcher, ou « Se connecter avec le site » (le launcher est connecté tout
  seul) ; ticket de jeu de 60 s à usage unique.
- **Écran** : look « L'Affiche » (grande illustration, gros bouton Jouer à droite), fond animé, musique douce
  coupable ; actualités, état du serveur, joueurs en ligne, compte à rebours de maintenance, rappel anti-arnaque.
  « Compte » et « Jouer » fusionnés ; boutique cachée tant qu'elle n'existe pas.
- **Options** : entrer directement avec le dernier personnage ; launcher réduit, fermé ou ouvert pendant le jeu.
- **Après deux lancements ratés** d'une mise à jour, retour automatique à la version précédente et alerte.
- **Mods** : seuls ceux d'une liste autorisée se chargent (au départ : le mod du serveur et son journal).
- **Signaler un bug** depuis le jeu : **Ctrl+F12** (capture, carte, version, journal nettoyé).
- **Journal du client** : un petit mod à part remplace les rapports de plantage d'Ankama ; rien ne part ailleurs que
  chez Astresang.
- **Cinématiques officielles** : récupérées une fois, lues en local.
- **Systèmes** : Windows d'abord, puis Linux et Steam Deck, Mac en dernier.
- **Confort du mod gardé** : sac à côté de l'HDV, zone du monstre au survol de la loupe du bestiaire, textes et
  identité du serveur.
- **Fenêtres plutôt que commandes** : souhaité ; après la V1, sauf si une fenêtre est simple à faire.

---

## 12. Modération et staff

- **Panel web** pour tout gérer, utilisable sans avoir le jeu lancé ; commandes en jeu en plus.
- **Rôles de départ** : Fondateur, Admin, Chef modo, Modo, Animateur, Support, Bêta-testeur (hors staff).
  **68 droits** donnés aux rôles. Un membre du staff n'agit que sur un rôle en dessous du sien.
- **Double validation** pour 20 gestes graves ; **le fondateur peut valider seul** (26/11).
- **Journal du staff** impossible à modifier ou effacer ; alertes pour les gros dons, les dons à soi-même ou à un
  compte lié.
- **Marque [MJ]** posée par le serveur, impossible à imiter ; un MJ peut être invisible et bloquer ses messages
  privés.
- **Sanctions** : muet des canaux publics (1 h) ; muet partout (24 h) ; XP et butin divisés par 2 pendant 50 combats ;
  bannissement temporaire puis définitif. Liste extensible au panel. Le panel **propose** la suite selon la récidive,
  le staff décide : **rien d'automatique**, sauf l'anti-flood.
- **Bannissements** : PC (durée au choix), IP (30 jours au plus, jamais une IP d'opérateur mobile).
- **Signalements** : `.signaler` en jeu (derniers messages joints, 3 par jour) et page du site ; tout arrive au même
  endroit. **Tickets** : une seule liste (site, Discord, panel). **Contestation** d'une sanction depuis le site, même
  banni.
- **Comptes suspects** : score réglable, badge vert / orange (30 points) / rouge (60), alerte au rouge.
- **Frise des actions** de chaque compte, avec « Annuler cette action » et un mode piratage (tout restaurer sur une
  période).
- **MJ-IA** (modération automatique) : **éteinte par défaut** ; trois niveaux (léger, grave, très grave), **jamais de
  bannissement**, contestable. Le vrai modèle se choisit à l'ouverture.
- **Copie du chat sur Discord** : un salon par canal, interrupteur par canal, jamais les messages privés.
- **Règlement** : écrit une seule fois, à la fin du projet.

---

## 13. Ajouts maison

Tout ce qui n'existe pas à l'officiel est du **contenu maison**. Bilan du 26/11/2026 : sur 38 ajouts déjà codés,
**24 gardés, 12 coupés par leur valeur de départ (réglables), 1 pour une saison, 1 en attente**.

- **Gardés dans la V1** : recherche de donjon ; appel du groupe ; forge lisible ; XP de guilde par les membres ;
  clefs qui tombent ; taux et plafond des bonus réglables ; défaite sans énergie ; zones de quêtes ouvertes ;
  horaires des percepteurs ; commandes d'information et commandes qui remplacent une fenêtre (`.maison`…) ; malus de
  sanction ; identité, confort et textes du mod ; signaler, bug, profil, marque [MJ] ; launcher ; modules du site ;
  VPN refusés ; kit de départ en objet consommable.
- **Coupés (remis comme l'officiel, rallumables)** : bonus de groupe en donjon ; étoiles des groupes ; combats limités
  à 4 ; XP de combat du familier ; trousseau en 48 h ; kit de départ étendu ; coffre de guilde ouvrable partout ;
  achats de guilde pour tous ; statut de connexion maison ; pages vides du site ; code PIN.
- **Pour une saison** : ressources de guilde.
- **En attente** : chiffres de récolte des percepteurs (à mesurer sur l'officiel).
- **Hors V1** : titres pour les bugs signalés, et tout nouveau contenu inventé.

---

## 14. Hors V1, plus tard ou en pause

### Phase d'ouverture (avant d'ouvrir au public)
- Vote, ogrines, boutique, VIP ; règlement et pages d'information ; page d'accueil animée du site ; bouton
  « Streams » ; bots Discord définitifs ; modération automatique avec un vrai modèle.
- Énergie des personnages ; règle « un compte par PC » ; hébergement (essai entre amis sur un petit serveur loué,
  sans port ouvert, après une revue de sécurité).

### Plus tard
- Mode marchand ; familiers qui mangent des ressources ; alliances, prismes, AvA ; fenêtres à la place des
  commandes ; Mac ; un client entièrement refait (écarté du plan).

### En pause : Osatopia et les Altérés (pour des serveurs saisonniers)
Ces décisions datent du cadrage (septembre-octobre 2026). Elles ne s'appliquent **pas** à la V1 et seront revues le
jour où une saison Osatopia sera lancée.

- **Univers** : thème de « l'Éclipse rouge » (le nom Astresang en vient) ; monstres « Éclipsés » et « Ardents » plus
  forts et plus riches ; chapitres où l'Éclipse frappe une région connue ; boss mondial « l'Émissaire » (en pause).
- **Altérés** : créatures capturées à la fin d'un combat gagné, qui copient les caractéristiques de leur dresseur ;
  rareté (commun, rare, épique, légendaire), version rare « Kroma », IV, niveaux 1 à 10, talents, croquettes ;
  2 Altérés par joueur en combat ; registre façon « Pokédex » (en pause).
- **Classes en mode dresseur** : kits de dresseur des 19 classes, « grand sort de classe » une fois par combat,
  retouches d'équilibrage par classe (en pause ; la V1 garde les sorts officiels).
- **Arènes, badges et Ligue**, PvP classé mensuel avec jetons, tournois « sans limites » (en pause).
- **Économie propre** : Osatons, braises, Tempotons et frise de récompenses refaite (en pause).
- **Fin de jeu** : donjons à paliers façon « clés mythiques », Panthéon (Songes améliorés) (en pause).
- **Règle de la puissance** prévue pour les saisons : trois cases (rend plus fort / fait avancer plus vite / style
  seulement) ; une idée qui rend plus fort doit être une décision prise exprès (en pause).
- **Idées maison liées** : cartes de monstres à collectionner, Pension d'élevage, autopilote, suivi des
  archimonstres, jauge de zone, pile de pierres d'âme, niveaux d'équipement (en pause).
- **Quêtes et arènes d'événement Osatopia** présentes dans le client : sorties de la V1, gardées pour la saison.
