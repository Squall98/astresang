# Les comptes côté serveur (étape DP-07)

Ce que le site et le panel demandent au serveur pour les comptes. Code : `Astresang.Server/Comptes` (règles, base, emails, routes) et `Astresang.Server/Admin/Restrictions.cs`. Le web n'ouvre jamais `auth.db` : tout passe par ces routes.

## La porte

Le même écouteur et la même clé que l'API d'administration (`docs/api-admin.md`) : `http://127.0.0.1:8889`, en-tête `X-Astresang-Cle`.

| En-tête | Rôle |
|---|---|
| `X-Astresang-Ip` | L'IP du joueur, donnée par le site. Illisible : c'est l'adresse de l'appelant qui compte. |
| `X-Astresang-Session` | La session du joueur (`/site/v1`). |
| `X-Astresang-Staff` | La session du panel (`/admin/v1`), 2FA passée. Le jeton du launcher n'ouvre plus l'API. |

Erreurs : `{ "code": "…", "message": "…" }`, code stable, texte que le web peut remplacer. Les codes HTTP : `identifiants`, `session` 401 ; `attente`, `trop-d-emails` 429 ; `inscriptions`, `vpn`, `verrouille`, `email-a-verifier`, `2fa-staff` 403 ; `login-pris`, `pseudo-pris`, `email-pris`, `2fa-active` 409 ; `lien`, `defi` 410 ; le reste 400. Sans service (clé absente en production) : 503.

## Les routes du site : `/site/v1/…`

Sans session, en GET : `public` rend `{inscriptions, modulesCoupes}`, les interrupteurs du site (réglages `comptes.inscriptions`, `site.modules_coupes`). Toutes les autres en POST :

| Route | Corps | Rend |
|---|---|---|
| `inscription` | `login, motDePasse, email, pseudo, captcha` | `{bien}` même si l'adresse existe déjà |
| `email/verifier`, `email/confirmer`, `email/annuler` | `jeton` | `{bien}` |
| `email/renvoyer` | `email` | `{bien}` toujours |
| `connexion` | `identifiant, motDePasse, appareil, nomAppareil, resterConnecte, captcha` | voir plus bas |
| `connexion/code` | `defi, code` (email, application ou code de récupération) | voir plus bas |
| `connexion/pas-moi` | `jeton` | `{bien}` |
| `mot-de-passe/oublie` | `identifiant` | `{bien}` toujours |
| `mot-de-passe/reinitialiser` | `jeton, motDePasse, code2fa` | `{bien}` |
| `mot-de-passe/force` | `motDePasse, pseudo` | `{acceptable, niveau, score, conseils}` |

`connexion` rend un `etat` : `ok` (`jeton, emailManquant, reconfigurer2fa, derniereConnexion`), `code-email` ou `2fa` (`defi`), `captcha`, ou `2fa-a-configurer` au panel (`jetonCompte`, session de 10 min qui ne sert qu'à poser la 2FA). `appareil` : un identifiant opaque que le site garde dans un cookie longue durée ; vide, l'appareil est toujours nouveau.

Avec une session :

| Méthode | Route | Corps |
|---|---|---|
| GET | `compte` | fiche du joueur, restrictions et motifs compris |
| POST | `deconnexion` | |
| GET | `sessions` ; DELETE `sessions/{id}` ; POST `sessions/deconnecter-partout` | |
| GET | `appareils` ; DELETE `appareils/{id}` ; DELETE `appareils` | |
| GET | `historique` | connexions (IP masquée), événements, crédit de la liste d'IP à afficher |
| POST | `compte/mot-de-passe` | `actuel, nouveau, code2fa` |
| POST | `compte/email` | `motDePasse, email, code2fa` |
| POST | `compte/2fa/commencer` | `motDePasse` ; rend `secret, adresse` (otpauth, pour le QR code) |
| POST | `compte/2fa/activer` | `code` ; rend `codeRecuperation`, montré une seule fois |
| POST | `compte/2fa/desactiver`, `compte/2fa/regenerer` | `motDePasse, code` |
| POST | `compte/ip-mobile` | `valeur` (la case « je joue en 4G » : un indice, elle n'accorde rien) |
| POST | `launcher/autoriser` | `demande, code2fa` : « Se connecter avec le site » (DP-15), le joueur connecté sur le site autorise la demande du launcher ; rend `{etat: "ok", retour}`, ou `{etat: "2fa"}` pour le staff. Détail : `docs/api-launcher.md` |
| GET | `discord` | le lien Discord du compte (DP-48, décision 2.7) : `{ouvert, lie, discordFin, minutes}` (`discordFin` = 4 derniers chiffres de l'identifiant Discord ; `ouvert` faux si le module `DiscordBot` est coupé) |
| POST | `discord/code` | un code de liaison neuf (8 lettres, à usage unique, `discord_bot.minutes_code` minutes ; les précédents de ce compte tombent), à taper avec `/lier` sur Discord : `{code, minutes, lie}` ; 503 `liens` si le module est coupé |
| POST | `discord/retirer` | retire le lien du compte ; 404 `lien` s'il n'y en a pas |

Les liens des emails pointent vers ces pages du site (DP-14) : `compte/verifier`, `compte/pas-moi`, `compte/nouveau-mot-de-passe`, `compte/confirmer-email`, `compte/annuler-email`, `compte/mot-de-passe-oublie`, avec `?jeton=…`. Base : réglage `comptes.adresse_site`.

### Classements et profil public (D4-13)

Module `Profil` (`Astresang.Server\Admin\Profil`), réglages `profil.*`, phrases `datos\textes_profil.json`. Comptes de test et staff jamais dans les classements (S2.11) ; leur profil répond 404 (staff : réglage `profil.staff_visible`). La fortune (kamas) n'est dans aucune réponse.

| Méthode | Route | Session | Ce qu'elle rend |
|---|---|---|---|
| GET | `classements/niveau` (`?max=`) | non | `{genre, lignes: [{rang, nom, classe, sexe, niveau, guilde}]}` ; `guilde` seulement si le joueur la montre à tout le monde |
| GET | `classements/guildes` (`?max=`) | non | `{genre, lignes: [{rang, nom, niveau, membres}]}` (membres hors test et staff ; une guilde sans eux n'y est pas) |
| GET | `profil/public/{nom}` (`?comme=inconnu`) | facultative | `{nom, relation, proprietaire, commeInconnu, personnage, guilde, equipement, succes, caches, audiences}` : un bloc caché vaut `null` et son nom est dans `caches` ; `audiences` seulement pour le propriétaire ; 404 `joueur` sinon |
| GET | `profil/miens` | oui | `{blocs, audiences, cache, personnages: [{id, nom, classe, niveau, guilde, audiences}]}` |
| POST | `profil/confidentialite` | oui | `{personnage, bloc, audience}` (blocs `personnage`, `guilde`, `equipement`, `succes` ; audiences `tous`, `guilde`, `amis`, `personne`) ; 404 `joueur` si le personnage n'est pas au compte |

Relation du visiteur : propriétaire (son compte), ami (le joueur du profil l'a dans ses amis du jeu, `ContactsSociaux`, et pas dans ses ennemis), guilde (un de ses personnages est dans la même guilde), sinon inconnu. « guilde » laisse voir la guilde et les amis ; « amis » les amis seulement. Au mod du jeu : sujet `voir-profil` du canal (`{actif, adresse}`), lu par `AstresangFix\Astresang\VoirProfil.cs`.

## Les routes du staff : `/admin/v1/…`

| Méthode | Route | Droit (rôle d'aujourd'hui) | Journal |
|---|---|---|---|
| POST | `session` `{identifiant, motDePasse, appareil, nomAppareil}` ; `session/code` `{defi, code}` | clé seule | la connexion réussie |
| DELETE | `session` | session | non |
| GET | `emails?n=&avant=&compte=` (boîte de test) | `comptes.securite` (Administrador) | non |
| GET | `comptes?q=&filtre=&n=&avant=` : la liste et la recherche (numéro, nom de compte, pseudo, adresse, nom d'un personnage) ; `filtre` = `test`, `staff`, `multicompte`, `verrouilles`, `suppression` ; rend `{comptes, suivant, limitePersonnages}` (DP-11) | `comptes.consulter` | non |
| GET | `comptes/{id}` (fiche, IP complètes), avec `notes`, `personnages`, `limitePersonnages`, `suppression`, `emailEnAttente` (DP-11) | `comptes.consulter` (Moderador) | non |
| POST | `comptes/staff` `{joueur, login, motDePasse, email, pseudo, role}` | `roles.attribuer` (Administrador) | oui, sans le mot de passe |
| POST | `comptes/{id}/cases` `{case, valeur, motif}` : `multicompte`, `vpn`, `code_chaque_ip`, `compte_test`, `exception_email` ; motif obligatoire pour cocher `multicompte` et `vpn` | le droit de la case (DP-11) : `exceptions.multicompte`, `exceptions.vpn`, `exceptions.code_ip`, `exceptions.email`, sinon `comptes.modifier` | oui |
| POST | `comptes/cases` `{comptes: [id…], case, valeur, motif}` : une case sur 200 comptes au plus, un seul geste au journal ; rend `{faits, refuses: [{compte, motif: rang\|inconnu}]}` (DP-11) | le droit de la case | oui, avec la liste |
| POST | `comptes/{id}/notes` `{texte}` (2 000 caractères au plus) : une note du staff, lue sur la fiche (DP-11) | `comptes.modifier` | oui, sa longueur seulement |
| POST | `comptes/{id}/email` `{email, motif}` : l'adresse changée par le staff, comptée vérifiée ; l'ancienne et la nouvelle reçoivent un email (`adresse-changee-staff`, `adresse-mise-staff`), connexions coupées, 24 h sans échange ni HDV ; rend `{prevenues}` (DP-11) | `comptes.securite` | oui |
| POST | `comptes/{id}/suppression` `{motif}` : effacement prévu dans `comptes.suppression_jours` (30) ; `comptes/{id}/suppression/annuler` `{motif}` d'ici là, sans deuxième membre du staff (DP-11) | `comptes.supprimer` | oui |
| POST | `comptes/{id}/foyer` `{foyer, motif}` | `foyers.declarer` (Administrador) | oui |
| POST | `comptes/{id}/geler` `{motif, minutes}` (0 = jusqu'à ce qu'on lève) ; `comptes/{id}/degeler` `{motif}` | `sanctions.appliquer` (Moderador) | oui |
| POST | `comptes/{id}/retirer-2fa` `{motif}` | `comptes.retirer_2fa` (Administrador) | oui + Discord du staff |

## La suppression d'un compte (DP-11)

Une demande attend `comptes.suppression_jours` jours (30), annulable. Ensuite le serveur (une fois par heure) supprime ses personnages comme le jeu, puis vide la ligne du compte, qui reste pour son numéro : nom `supprime-<id>`, plus de mot de passe, d'adresse affichée, de 2FA ni de jeton, état verrouillé. Un compte **banni** (aujourd'hui : gelé, restriction `CompteGele` en cours ; DP-21 ajoutera le vrai bannissement) garde ce qui maintient le bannissement [S7.16] : l'adresse canonique (la même adresse ne refait pas de compte, RF.12), ses appareils, ses connexions et IP, ses restrictions, son historique et les notes du staff. Les autres perdent tout cela. Code : `Astresang.Server/Admin/Comptes/`.

## Restrictions : pour le jeu

```csharp
var v = Restrictions.Verifier(compte, ActionControlee.Echanger);
if (!v.Permis) { /* refuser, et dire v.Message(langue, DateTime.UtcNow) */ }
```

Actions : `Parler`, `ParlerPublic`, `Echanger`, `Hdv`, `ModeMarchand`, `JeterDetruire`, `SupprimerPersonnage`, `DepenserOgrines`. Base en panne : on laisse parler, rien d'autre ne passe.

Où le jeu les applique (DP-34) :
- **connexion** : jamais bloquée, même gelé (on entre pour lire le motif) ;
- **entrée dans le monde** : une ligne d'information par restriction active, puis « tapez .motif » (`Comptes\RestrictionsEnJeu`, réglage `restrictions.avis_entree`) ;
- **chat** : `ServiceChat` (`Parler`, puis `ParlerPublic` dans les canaux publics) ;
- **échange, HDV, coffres, percepteurs** : `GardeTransactions` (`Echanger`, `Hdv`) ;
- **détruire un objet** : `DestroyItemHandler` (`JeterDetruire`) ; **supprimer un personnage** : `CharacterDeletionHandler`, au clic et à la confirmation (`SupprimerPersonnage`) ; la suppression par le staff n'est pas contrôlée ;
- **mode marchand, ogrines** : rien à brancher tant qu'ils n'existent pas dans le serveur.

Textes vus par le joueur : `datos\comptes\textes_restrictions.json` (fr, en, es), le code garde le repli.

| Restriction | Interdit | Durée |
|---|---|---|
| `DelaiSensible` | échange, HDV, mode marchand | 24 h (`restrictions.delai_sensible_heures`) |
| `GelRisque` | échange, HDV, mode marchand, jeter/détruire, supprimer un personnage, ogrines | 1 h (`restrictions.gel_minutes`) |
| `CompteGele` | parler, échange, HDV, mode marchand | au choix du staff |
| `Muet` | parler | au choix (DP-19, DP-21) |
| `MuetPublic` | parler dans les canaux publics | au choix (DP-21) |

Poser : `Restrictions.Actuel.Poser(compte, genre, duree, motif, source)`. Reposer ne raccourcit jamais. Lever garde la ligne.

## Ce que les étapes suivantes reprennent

- **DP-15** : le launcher (il entre déjà par email ou nom de compte, et un compte à vérifier ou verrouillé est refusé).
- **DP-29** : le PIN lit `ToutDeconnecteLe`, `MotDePasseChangeLe`, `EmailChangeLe` d'`Accounts` pour savoir quand le redemander, et pose `GelRisque`.
- **DL-09** : ajoute ses colonnes à `AppareilsConfiance` (l'empreinte vient du launcher). **DP-26** : `EmailRessemblance` pour les adresses proches, les réglages `suspects.*`. **DP-27** : `securite.gros_transfert_*`.
- **Foyer** : `Accounts.Foyer` (un numéro) ; `MagasinComptes.ComptesLies` dit même PC ou même foyer.
- **Service d'envoi** : une implémentation d'`IEnvoiEmails`, branchée dans `ModuleComptes`. **Captcha** : une implémentation d'`IVerificateurCaptcha`, même endroit.
