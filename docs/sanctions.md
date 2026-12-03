# Sanctions (étape DP-21)

Cahier 5.6 ; décisions 2.6 (tous les types, personnalisables), S5.68 (échelle de malus, rien d'automatique),
S2.13 (barème de récidive proposé, jamais automatique). Le bannissement lui-même est l'étape DP-21b.

## Ce qui existe

- **Types de sanction** (table `TypesSanction` de `auth.db`) : l'échelle de départ, du plus léger au plus lourd :

  | Niveau | Code | Effet |
  |---|---|---|
  | 1 | `muet_public` | muet dans les canaux publics 1 h (privés, guilde, groupe ouverts) |
  | 2 | `muet_partout` | muet partout 24 h |
  | 3 | `malus_gains` | XP, butin et kamas à 50 % pendant 50 combats gagnés contre des monstres |
  | 4 | `malus_emissaire` | le même, et interdit du prochain Émissaire |
  | 5 | `ban_temporaire` | 7 jours (posable avec DP-21b) |
  | 6 | `ban_definitif` | définitif (posable avec DP-21b) |

  Le staff crée ses types (droit `serveur.regler`) : nom, explication, niveau, muets, part des gains gardée,
  nombre de combats, gains touchés (`xp, butin, kamas, metiers`), Émissaire, bannissement. Une sanction garde
  une copie de son type au moment où on la pose.
- **Sanctions** (table `Sanctions`) : une ligne par sanction, jamais effacée ; levée (`LeveeLe`) ou annulée
  (`Annulee` : c'était une erreur, le barème l'oublie).
- **Muet** : par `Admin\Restrictions.cs` (`Muet`, et `MuetPublic` ajouté ici), que le chat lit déjà
  (`ServiceChat` demande `ParlerPublic` pour un canal public). Source de la restriction : `sanction:<n°>`.
- **Malus de gains** : une source du registre des taux (`Managers\Taux.cs`), couche `Malus` (un facteur, après
  les défis, hors plafond). `.taux` la montre au joueur (« malus de sanction x0,5 »). Deux malus ne se
  multiplient pas : le plus fort s'applique, tous se décomptent.
- **Décompte** : `FightEvents.AlRepartir` ; un combat **gagné contre des monstres** use d'un combat chaque malus
  du compte (pas un défi, pas le Kolizéum, pas une défaite : on ne l'use pas en perdant exprès). Le joueur lit
  après chaque combat ce qui reste, puis « Votre malus de sanction est terminé ».
- **Rappel à l'entrée en jeu** (DP-42) : abonné de `Accroches.EntreeDansLeMonde` ; une ligne par sanction en cours
  (`ServiceSanctions.LignesDuRappel`) avec chaque effet qui pèse encore et ce qui en reste : muet partout ou des
  canaux publics (temps restant, lu dans la restriction `sanction:<n°>` encore active), malus de gains (facteur,
  gains touchés, combats restants sur le total), Émissaire. Les bannissements ne sont pas rappelés.
- **Textes du joueur** : par clé dans `datos/textes_sanctions.json` (fr, es, en ; `TextesSanctions`, repli dans le
  code). Une phrase changée se lit sans recompiler.
- **Barème** : `ServiceSanctions.Proposer(compte)` : le type actif au niveau juste au-dessus du plus haut reçu
  ces `sanctions.bareme_jours` derniers jours (365) ; rien reçu : le premier ; en haut : le dernier.
- **Émissaire** (phase 3) : `ServiceSanctions.EmissaireInterdit(compte)` à l'inscription,
  `ServiceSanctions.EmissairePasse(compte)` à la fin d'une venue.
- **Combat en cause** : un numéro de combat donné à la sanction est retenu par `JournalCombats.LierSanction`.

## Routes (`/admin/v1/sanctions/…`)

| Méthode | Route | Droit | Quoi |
|---|---|---|---|
| GET | `types` | `sanctions.appliquer` | l'échelle |
| PUT | `types` | `serveur.regler` | créer ou changer un type (`code`, `nom`, `explication`, `niveau`, `muetPublicMinutes`, `muetMinutes`, `gainsGardes`, `malusCombats`, `malusGains`, `interditEmissaire`, `banJours`, `eteint`) |
| GET | `compte/{n}` | `comptes.consulter` | en cours, historique, proposition du barème, types posables |
| GET | `recentes[?enCours=1]` | `sanctions.appliquer` | les 200 dernières |
| POST | `appliquer` | `sanctions.appliquer` | `compte`, `type`, `motif` (3 à 500, lu par le joueur), `combat`, `personnage` |
| POST | `{id}/lever` | `sanctions.appliquer` | `motif`, `annuler` |

Les gestes passent par `ApiAdmin.GesteAsync` : rang de la cible, 2FA, deuxième membre du staff si les droits le
demandent, ligne au journal du staff (`sanction.poser`, `sanction.lever`, `sanction.annuler`, `sanction.type_*`).

## Réglages

- `sanctions.bareme_jours` (365) ; `sanctions.avertir_joueur` (oui) ; `sanctions.rappel_connexion` (oui, se tait
  aussi si `avertir_joueur` est coupé).

## Panel

Rubrique « Sanctions et signalements » (`/r/moderation`, `Astresang-Web/Panel/Modules/Sanctions`) ; lien depuis la
fiche du compte.

## Bannissements (étape DP-21b)

- **Une seule table** `Bannissements` (`auth.db`, `MagasinBannissements`) : `Genre` = `compte`, `ip` ou `pc`, `Cible`
  (n° du compte, IP normalisée, empreinte de PC de 64 caractères), `Compte` et `Sanction` d'origine, `Debut`, `Fin`
  (vide = définitif), `Site` (une IP refusée aussi par le site), `LeveeLe`. Rien ne s'efface : on lève.
- **Poser** : `ServiceBannissements.Bannir` (route `POST bannir`). Le bannissement du compte est aussi une sanction de
  l'échelle (types 5 et 6 ou un type créé avec `banJours`) : il compte dans le barème et la fiche. Le staff coche en
  plus les IP, les PC et les comptes liés (multicompte prouvé) proposés par le panel. IP : 30 jours au plus, jamais
  une IP locale, d'opérateur mobile (`bannissements.ip_mobiles`) ou partagée par au moins
  `bannissements.ip_partagee_pcs` PC (on bannit alors les PC). Le compte banni est sorti du jeu tout de suite.
- **Refuser** : `ControleEntree.Verifier` (point de contrôle unique : connexion du site et du launcher, ticket de jeu,
  ancien chemin) lit la table à chaque entrée, sans cache. Un compte banni du jeu **garde le site** (lire sa sanction,
  la contester) ; une IP « jeu et site » est refusée par **toutes** les routes `/site/v1` (motif `banni-ip`, 403).
  Exception (D4-17, S7.31) : réglage `bannissements.contestation_ip_bannie` allumé (départ), cette IP garde seulement
  `POST connexion`, `POST connexion/code`, `GET sanctions`, `POST sanctions/contester` et `POST deconnexion` : se connecter
  pour contester, rien d'autre (`RoutesSite.RoutesContestation`). Un PC banni reste refusé à la connexion.
- **Lever** : `POST bannissements/{id}/lever` lève une ligne ; lever ou annuler la sanction lève tous ses bannissements.
- **Contester** : le joueur, depuis le site (`GET sanctions`, `POST sanctions/contester`), une fois par sanction ; le
  staff répond (`POST contestations/{id}/repondre`) ; acceptée = sanction annulée (sortie du barème, ban levé).

| Méthode | Route | Droit | Quoi |
|---|---|---|---|
| POST | `bannir` | `comptes.bannir` (+ `reseau.bannir` avec IP ou PC, `comptes.bannir_masse` avec comptes liés) | `compte`, `motif`, `type`, `minutes` (0 = du type, -1 = définitif), `ips`, `ipJours`, `pcs`, `pcMinutes`, `site`, `comptesLies` |
| GET | `bannissements[?enCours=1]` | `comptes.bannir` | les derniers |
| GET | `bannissements/compte/{n}` | `comptes.consulter` | ceux du compte, ses traces (IP, PC) et comptes liés |
| POST | `bannissements/{id}/lever` | `comptes.bannir` | `motif` |
| GET | `contestations[?attente=1]` | `contestations.analyser` | les contestations |
| POST | `contestations/{id}/repondre` | `contestations.analyser` | `accepter`, `reponse` |
