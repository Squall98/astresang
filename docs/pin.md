# Le code PIN côté compte (étape DP-29)

Le seul endroit où le PIN se garde et se vérifie : `Astresang.Server/Comptes/Pin/`. Le jeu (étape DL-14) et le site
(`/compte/pin`, `Astresang-Web/Site/Modules/Pin`) passent par lui. Décisions : RF.14, RF.15, S1.5 ; cahier 3.4 et 10.2.

## Les règles

- **Actions protégées** (`ServiceComptes.ActionsProtegees`) : échanger, HDV, mode marchand, jeter / détruire / recycler,
  supprimer un personnage, dépenser des ogrines. Parler, se balader et combattre : jamais de PIN.
- **Demandé à la première action protégée**, puis **mémorisé 30 jours** (`pin.memorisation_jours`) sur **ce PC et cette
  connexion** : même empreinte de PC, même pays, même opérateur (listes d'IP de DP-05).
- **Redemandé** : autre PC ; autre pays ou autre opérateur ; après un changement de mot de passe (`MotDePasseChangeLe`),
  d'email (`EmailChangeLe`), de PIN ; après « déconnecter partout » (`ToutDeconnecteLe`) ; après « Ce n'est pas moi »
  (le PIN est alors **retiré** : le joueur en choisit un nouveau, cahier 3.3).
- **Supprimer un personnage demande toujours le PIN**, même mémorisé.
- **« Toujours me demander le PIN »** (case de l'espace joueur) : le PIN ne vaut que pour la connexion au jeu en cours
  (`SessionJeu`), 24 h au plus (`pin.memorisation_connexion_heures`). Cocher la case oublie aussi tous les PC mémorisés.
  Même chose quand le jeu ne connaît pas l'empreinte du PC.
- **Le réglage du moment compte** (DP-45) : baisser `pin.memorisation_jours` vaut tout de suite pour les PC déjà mémorisés.
- **« PIN oublié »** seulement pour un compte qui a déjà un PIN (le premier se choisit avec le mot de passe et la 2FA).
- **Textes** : `datos/comptes/textes_pin.json` (fr, en, es pour le jeu ; emails et alerte du staff en français), repli
  dans `TextesPin.cs`.
- **3 PIN faux** à la suite (`pin.essais`) : gel des actions à risque (`Restrictions`, genre `GelRisque`, durée
  `restrictions.gel_minutes` = 60), email « Plusieurs codes PIN faux » avec **« C'est moi : débloquer »** (lien 24 h,
  `pin.lien_deblocage_heures`) et **« Ce n'est pas moi »**, ligne `pin_gele` à l'historique, alerte du staff
  (`AlertesDuStaff`, catégorie « compte » : compte, date, heure, IP, pays). Pendant le gel, aucun PIN n'est essayé ni
  compté. Les essais repartent de zéro au gel, au bon PIN, et après 24 h sans erreur (`pin.oubli_essais_heures`).
- **Forme** : 4 à 6 chiffres (`pin.longueur_min`, `pin.longueur_max`), ni tous pareils (0000), ni une suite (1234, 4321).
- **Stockage** : table `PinsComptes` d'`auth.db` (une ligne par compte), **jamais le PIN** : HMAC-SHA-256 avec une clé
  tirée de `astresang/comptes-cle` (coffre), le numéro du compte et un sel. Mémorisations : `PinsMemorises`. Tables
  créées au premier usage (migration notée `pin-1` dans `AstresangMigrations`).
- **Interrupteur** : `pin.actif` (allumé ; l'éteindre est « dangereux », refusé en production).

## Pour le jeu (DL-14)

```csharp
using Astresang.Server.Comptes.Pin;

var ctx = new ContextePin(compte, appareil: empreinteDuPc, ip: ipDuJoueur, sessionJeu: idDeLaConnexion);
var d = CodePin.Requis(ctx, ActionControlee.Echanger);
switch (d.Etat)
{
    case EtatPin.Libre:        /* on fait l'action */ break;
    case EtatPin.ADemander:    /* fenêtre du PIN, puis CodePin.Verifier(ctx, pin) */ break;
    case EtatPin.ACreer:       /* fenêtre « choisir un PIN » deux fois, puis CodePin.Creer(ctx, pin, confirmation) */ break;
    case EtatPin.Gele:         /* d.Message : bloqué encore x min, le jeu reste jouable */ break;
    case EtatPin.Indisponible: /* base en panne : refuser l'action */ break;
}
```

- `ContextePin.Appareil` : l'**empreinte** du PC telle que la session du launcher la garde (`SessionLue.Appareil`, déjà
  passée au HMAC). Depuis DL-14, le ticket de jeu (`LauncherApi.Ticket`) la pose dans `ClientLaunchRegistry.Launch.Appareil`
  et `PinEnJeu.Contexte` la relit. Vide (ancien launcher) : le PIN ne vaut que pour la connexion.
- `ContextePin.SessionJeu` : n'importe quel texte propre à cette connexion au jeu (numéro de session du nœud de jeu).
  Sans elle (vide) et sans empreinte du PC, le PIN est demandé à chaque action protégée : la passer toujours.
- `ContextePin.Langue` (DP-45) : la langue du client, `fr` (défaut), `en` ou `es` ; les messages rendus (`Message` de
  `DemandePin` et `ResultatPin`, texte du gel) la suivent. Les phrases sont dans `datos/comptes/textes_pin.json`.
- Le contrat complet pour DL-14 (ce que le jeu doit appeler, quand, et ce qui reste à brancher) :
  `developpement\DP-45-reprise-dp-29-code-pin-cote-compte\essais\contrat-dl14.md`.
- `CodePin.Verifier` rend `ResultatPin` : `Ok`, ou `Motif` = `pin-faux` (+ `EssaisRestants`), `gele` (+ `GeleJusque`),
  `pas-de-pin`, `pin-vide`. `CodePin.Creer` : `pin-forme`, `pin-confirmation`, `pin-existe`. Le `Message` est en français
  et sert de clé de traduction.
- Sans service des comptes (outils, tests qui n'en parlent pas), `CodePin` ne demande rien, comme `Restrictions.Verifier`.
- Le gel est une restriction ordinaire : `Restrictions.Verifier(compte, action)` le voit déjà ; `GardeTransactions`
  (D1b-02) n'a rien de plus à lire.

## Dans le jeu (étape DL-14) : `Comptes/Pin/PinEnJeu.cs`

- **La fenêtre** est celle du client pour les codes de maison et de coffre (`PasswordPopup` : chiffres masqués, 8 cases au
  plus, `docs\maisons.md`) : le serveur l'ouvre par `kia { f1: 1 entrer / 0 choisir, f3: cases }`, le client rend le code
  par `khv` ou `izq { f1: code }`, le serveur répond `khu { f2: 0 bon / 1 faux }`. Une ligne d'information dit ce qui est
  demandé (`d.Message` : « Entrez votre code PIN », « Choisissez… », « Supprimer un personnage demande toujours… »). Aucun mod.
  `RoutesPinEnJeu` prend `khv` et `izq` seulement quand une fenêtre du PIN attend sur cette connexion (sinon : maisons),
  aussi à l'écran des personnages. Cases : `pin.longueur_max`, 8 au plus (un PIN de 9 à 12 chiffres ne se tape pas en jeu).
- **Choisir le premier PIN** : deux fois dans la fenêtre (forme vérifiée à la première), puis `CodePin.Creer`.
- **Qui le demande** : `PinEnJeu.ExigerAsync(session, action, reprendre)` dans les gestes (détruire : `DestroyItemHandler` ;
  poubelle, à l'ouverture : `BinHandler` ; supprimer un personnage : `CharacterDeletionHandler`) ; `PinEnJeu.PourLaGarde`,
  branché par défaut sur `GardeTransactions.DemandePin` (échange, HDV, mode marchand, coffres, maisons, percepteurs) :
  à qui donne, seulement si un objet ou des kamas quittent son compte ; banque et vente aux PNJ : jamais ; sans connexion
  au jeu pour ce compte : rien.
- **Après le bon PIN** : le geste reprend tout seul (destruction, poubelle, fenêtre de suppression) ; pour la garde, le
  joueur refait son geste (« vous pouvez refaire votre action »), le PIN est mémorisé.
- **Suppression** : le bon PIN tapé pour CE personnage permet une seule confirmation (`kvu`), pendant
  `pin.jeu.suppression_secondes` (120) ; sans lui, le `kvu` est refusé (« … cliquez de nouveau sur la corbeille »).
- **Fenêtre périmée** après `pin.jeu.fenetre_secondes` (120) : le code n'est pas vérifié, aucun essai compté.
- **Contexte** : compte de la session, empreinte et IP du ticket du launcher, session = `GameSession.Id`, langue du client.
- Textes propres au jeu : `datos/comptes/textes_pin_jeu.json` (fr, en, es), repli dans `TextesPinJeu.cs`.
- Tests : `Astresang.Tests/Comptes/Pin/PinEnJeuTests.cs`.

## Pour le site : `/site/v1/pin…`

Même écouteur, même clé de service, mêmes en-têtes (`X-Astresang-Session`, `X-Astresang-Ip`) que les autres routes du
site (`docs\api-comptes.md`). Erreurs : `{ "code": "<motif>", "message": "…" }`.

| Méthode et route | Session | Corps | Réponse |
|---|---|---|---|
| `GET pin` | oui | | `actif, defini, definiLe, toujoursDemander, gele, geleJusque, messageGel, pcMemorises, memorisationJours, longueurMin, longueurMax, essais, gelMinutes, lienOubliMinutes, longueurMaxPossible` |
| `POST pin/creer` | oui | `pin, confirmation, motDePasse, code2fa` | `{bien}` ; 400 `pin-forme`, `pin-confirmation`, `mot-de-passe-faux`, `code` ; 409 `pin-existe` |
| `POST pin/changer` | oui | `actuel, pin, confirmation` | `{bien}` + email d'alerte ; 400 `pin-faux` (compte comme un essai raté) ; 403 `gele` |
| `POST pin/toujours` | oui | `valeur` (booléen) | `{bien}` |
| `POST pin/oublie` | oui | | `{bien}` + email avec le lien `compte/nouveau-pin?jeton=…` (30 min) ; 400 `pas-de-pin` ; 429 `trop-d-emails` |
| `POST pin/reinitialiser` | non | `jeton, pin, confirmation` | `{bien, debloque, deblocage}` ; 410 `lien`. Jeton d'un « PIN oublié » ou d'un « C'est moi : débloquer » (lève aussi le gel) |

Emails (genres de la boîte de test) : `pin-oublie`, `pin-gele`, `pin-change`. Historique du compte : `pin_cree`,
`pin_change`, `pin_oublie`, `pin_reinitialise`, `pin_debloque`, `pin_gele`, `pin_retire`, `pin_toujours`, `pin_memorise`.

## PIN obligatoire à l'entrée en jeu (étape D1b-215, DV.169) : `Comptes/Pin/PinObligatoire.cs`

- **Première entrée** d'un personnage d'un compte sans PIN : la fenêtre du PIN s'ouvre en mode « choisir » (deux fois),
  sans « plus tard ». **Ensuite**, à chaque entrée en jeu : mode « saisir », sauf depuis une **IP de confiance** (le bon
  PIN y a été tapé ou choisi en jeu il y a moins de `pin.ip_duree_jours`). Le staff suit la même règle.
- **On ne joue pas sans** : tant que le PIN n'est pas tapé, les gestes de `pin.jeu.gestes_retenus` (marcher, changer de
  carte, attaquer, PNJ, éléments, zaap, havre-sac, plan astral) sont retenus par des routes à condition de l'aiguillage ;
  la fenêtre se rouvre (au plus une fois toutes les `pin.jeu.relance_secondes`, et tout de suite après un PIN faux ou
  une fenêtre expirée). Une marche retenue remet le personnage sur sa case. Le chat et le retour à l'écran des
  personnages restent libres : le client n'est jamais bloqué.
- PIN faux : même limite (`pin.essais`) et même gel. Gelé : le jeu reste retenu, la fenêtre ne s'ouvre plus, le motif du
  gel est dit. Base des comptes en panne : le jeu reste ouvert (les actions protégées restent refusées). En combat : rien
  n'est retenu, la fenêtre attend la carte d'après.
- **IP de confiance** : table `PinsIpConfiance` de `auth.db` (migration « pin-2 »), empreinte HMAC de l'IP (jamais en
  clair). Ne vaut plus après un changement de PIN, de mot de passe, d'email, « déconnecter partout », ni avec la case
  « toujours me demander le PIN » ; oubliée avec les PC mémorisés (`MagasinPin.Oublier`). L'IP est celle du ticket du
  launcher, sinon celle de la connexion au jeu.
- Réglages : `pin.obligatoire` (oui), `pin.memoriser_ip` (oui), `pin.ip_duree_jours` (30), `pin.jeu.relance_secondes`
  (5), `pin.jeu.gestes_retenus`. Avec `pin.obligatoire` coupé, l'ancienne proposition repoussable (D1b-208,
  `pin.jeu.proposer_a_la_connexion`) revient. Textes : `jeu.obligatoire_*` dans `datos/comptes/textes_pin_jeu.json`.
- Les « codes nouveau PC » des comptes (`AppareilsConfiance`, DL-09) sont une autre notion : un PC validé par un code
  envoyé par email, gardé par empreinte du PC (avec sa dernière IP seulement). Ils ne servent pas d'IP de confiance.

## Pas encore fait

- Le staff ne voit ni ne retire le PIN depuis le panel (fiche du compte, DP-11) : à ajouter avec une route `/admin/v1/`.
- Le bannissement d'IP depuis l'alerte du staff : DP-21.
- Les emails sont en français seulement, comme les autres emails des comptes.

## Supprimer un personnage : le PIN dans la fenêtre de suppression (correctif après la recette DL-17)

- **Vu à l'écran** (recette DL-17, 20/11/2026) : à l'écran des personnages, le clic sur la corbeille envoyait `lqn` puis
  `kia` (journal du trafic), mais **aucune fenêtre** ne s'ouvrait. **Cause** : le client ne s'abonne à `kia` (et à `khu`)
  que dans son gestionnaire des maisons `eqx.Enable`, actif seulement dans le monde (REA de D1b-37, `eqx2.c`) ; à cet écran
  le message tombe dans le vide.
- **Correctif** : la fenêtre de confirmation de la suppression porte la question. `kvn { f1 nom, f2 question, f3 vrai }`
  (le client passe les trois champs à la fenêtre : `ecv.drx`) montre la question et un champ de réponse ; la confirmation
  `kvu { f1 id, f2 empreinte }` rend `hachage(string.Format(forme, id, réponse))` (`ecw.vtn`), pas la réponse. Le serveur
  retrouve le PIN en essayant tous les PIN possibles (`Comptes/Pin/EmpreinteSuppression.cs`, formes et hachage dans
  `datos/comptes/pin_suppression.json`, la forme exacte étant une chaîne chiffrée du client), puis `CodePin.Verifier`.
- Refusé (PIN faux, à confirmer, fenêtre périmée) : la liste repart telle quelle et la fenêtre se rouvre avec le motif
  dans la question. Sans PIN : choisi deux fois dans la même fenêtre, puis la suppression passe. Gel : la fenêtre le dit.
- Textes : `jeu.suppression_question`, `jeu.suppression_choisir`, `jeu.suppression_confirmer`, `jeu.suppression_illisible`.
