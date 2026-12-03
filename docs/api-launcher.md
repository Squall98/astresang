# Le lien du launcher sur les comptes du site (étape DP-15, reprise DP-38)

Le contrat entre le serveur et le **nouveau launcher** (étape DL) : se connecter avec le compte du site, garder une connexion de 30 jours liée au PC, ouvrir le jeu avec un ticket de 60 s. Code : `Astresang.Server/Network/LauncherApi/LauncherApi.cs` (les routes), `Astresang.Server/Comptes/ServiceComptes.Launcher.cs` (les règles), `Comptes/ControleEntree.cs` (le point de contrôle de l'entrée), `Network/ClientLaunchRegistry.cs` (le ticket). Décisions : RF.17, S8.9, B2, S8.18, S1.10, S7.35. Client d'essai qui suit ce contrat de bout en bout : `developpement\DP-15-connexion-du-launcher-et-se-connecter-avec\essais\client-essai\client_essai.py` (Python, sans rien à installer).

## La porte

- Le même écouteur que l'ancien lien : le HAAPI, `http://127.0.0.1:8888` (port décalé par `instancia.json`), préfixe **`/api/lanceur/`**. `ControlApi` y renvoie tout ce qui commence par ce préfixe.
- L'IP qui compte est celle de la connexion, jamais un champ du corps.
- Tout en `POST` avec un corps JSON, sauf `GET etat`.
- Réussite : `200` et le corps. Échec : le code HTTP du motif et `{ "code": "<motif>", "message": "<phrase française>" }`. Le **motif** est stable : le launcher met sa propre phrase, dans sa langue. Les phrases du serveur sont dans `datos	extes_connexion.json` (clés `lanceur.*` et `attente.*`, fr/es/en, DP-38) : elles peuvent changer, le motif non.
- `attente` porte aussi **`attenteSecondes`** (DP-38) quand le serveur connaît la durée (trop d'essais de mot de passe) : le launcher peut afficher un compte à rebours.

| Motif | HTTP | Quand |
|---|---|---|
| `identifiants` | 401 | compte inconnu ou mauvais mot de passe (même réponse, même durée) |
| `session` | 401 | jeton absent, périmé, révoqué, ou présenté depuis un autre PC : se reconnecter |
| `attente` | 429 | trop d'essais (attentes de 1, 5, 30 min) ou trop de demandes « par le site » |
| `email-a-verifier`, `verrouille`, `vpn`, `2fa-staff`, `autre-pc` | 403 | voir « États du compte » |
| `machine-virtuelle` | 403 | launcher lancé depuis une machine virtuelle, **seulement** si le réglage `appareils.vm_refusee` est allumé (DL-09) ; sur toute route en POST |
| `defi`, `demande`, `code-site` | 410 | code, demande ou retour du site périmé ou déjà servi : recommencer |
| `cuenta-ya-abierta`, `tope-de-clientes` | 409 | ticket : un jeu déjà ouvert sur ce compte, ou 8 jeux sur cette adresse |
| `monocompte-pc`, `monocompte-ip` | 409 | ticket : un autre compte est déjà en jeu sur ce PC, ou depuis cette IP (RF.11, DL-13) ; le corps a en plus `codeAppareil` (le code de ce PC) ; voir « Le monocompte » |
| `appareil`, `port`, `etat`, `defi-pkce`, `code` | 400 | valeur manquante ou mauvaise ; `code` : code faux |
| `service` | 503 | les comptes n'ont pas démarré sur ce serveur |

## L'empreinte du PC (`appareil`)

Une chaîne que le launcher envoie à chaque appel. Depuis **DL-09**, le nouveau launcher la tire du matériel (`Astresang.Launcher/Appareil/`) :

`m1.<code>.<système>.<vm>.<carte mère>.<processeur>.<disque>.<installation>`

- `code` : le **code d'appareil** (`K7Q2-9XMB-3HTD`, alphabet de Crockford) que le joueur copie (« Copier mon code d'appareil », onglet Options) et donne au staff pour déclarer un foyer ; le launcher le garde même quand une pièce change (3 éléments sur 4, `Donnees/appareil.json`, `seuilLocal`).
- `système` : `win`, `lin` ou `mac` (empreinte pensée par système, S8.14 ; Mac pas encore lu) ; `vm` : `0`, ou `1-<indice>` (`vmware`, `virtualbox`, `hyper-v`…, règles dans `appareil.json` ; jamais « hyperviseur présent », que Windows dit aussi d'un vrai PC avec Hyper-V ou VBS).
- les 4 éléments : chacun un SHA-256 tronqué (base64url, 22 caractères) ou vide s'il n'y a rien de propre au PC (valeurs d'usine ignorées). **Aucun numéro de série ne part en clair.**

Le serveur (`Comptes/Appareils/`) re-chiffre chaque élément (HMAC, clé des comptes) et **reconnaît le PC** dès que `appareils.seuil_elements` éléments sur 4 (3 au départ, réglable au panel) sont ceux d'un appareil de confiance déjà vu : même empreinte, donc pas de code « nouveau PC », le jeton et le ticket restent valables après un disque changé. Il pose le matériel et le code dans les colonnes ajoutées à `AppareilsConfiance` (`CarteMere`, `Processeur`, `Disque`, `Installation`, `CodeAppareil`, `Systeme`, `MachineVirtuelle`, `IndiceVm`, `MaterielVuLe`), met une note sur la fiche (nouveau PC, pièce changée, machine virtuelle) et prévient le staff (compte qui change de PC très souvent, comptes qui se succèdent sur un PC, machine virtuelle). **Jamais de blocage**, sauf la machine virtuelle si `appareils.vm_refusee`. Toute autre chaîne (l'ancienne valeur tirée au hasard, un client d'essai) reste opaque, comme avant. Le serveur n'en garde qu'une empreinte (HMAC). Elle sert à trois choses : reconnaître un PC de confiance (pas de code « nouveau PC »), lier le jeton de 30 jours au PC, lier le ticket au PC. `nomAppareil` : ce que le joueur verra dans « Appareils » et dans les emails (« Windows · Launcher »).

## 1. Se connecter dans le launcher

`POST connexion` `{ identifiant, motDePasse, appareil, nomAppareil, captcha }` : identifiant = nom de compte ou adresse email, sous toutes ses formes. Les mêmes règles que le site (cahier 3.3) : attentes, captcha après 3 échecs (rien de branché aujourd'hui), VPN refusés, code « nouveau PC », 2FA.

### `GET etat`

`{ version, comptes, ancienChemin, ticketSecondes, production, administration }`. **`production`** : le serveur tourne avec le profil de production. **`administration`** (DP-38) : les routes d'administration de l'ancien lien (`registro`, `apagar`, `rol`, `personaje`) sont ouvertes ; **faux = le launcher cache ses boutons d'administration** (le serveur les refuserait avec 403 `production`). Champs ajoutés en DP-38 : rien n'a été enlevé ni renommé.

### La réponse de `connexion`

Rend un `etat` :

- `ok` : connecté, voir « La réponse d'une connexion » ;
- `code-email` (`defi`, `raison` = `nouveau-pc`, `nouvelle-ip` ou `inactif`) : un code de 6 chiffres est parti par email, valable 15 min, 3 essais ;
- `2fa` (`defi`) : le code de l'application (ou le code de secours long) ;
- `captcha` : à montrer au joueur, puis renvoyer `connexion` avec `captcha`.

`POST connexion/code` `{ defi, code }` : la suite, pour `code-email` comme pour `2fa`. Un défi posé par le site ou le panel ne se valide pas ici (`defi`).

**Le staff** (Moderador et au-dessus, réglage `comptes.2fa_staff_obligatoire`) : la 2FA à **chaque** connexion au jeu (S1.10), même sur un PC connu ; sans 2FA posée, `2fa-staff` (il la pose sur le site). Sa connexion n'est **jamais mémorisée** (`memoriser: false`) et dure 12 h au plus (`comptes.launcher_staff_heures`).

### La réponse d'une connexion

```json
{ "etat": "ok", "jeton": "…", "memoriser": true,
  "compte": { "id": 3, "pseudo": "…", "role": 1, "deuxFa": false },
  "gele": false, "messageGel": "", "emailManquant": false }
```

- `jeton` : la connexion du launcher. **30 jours, repoussés à chaque usage** (`comptes.session_site_jours`, la même durée que « Rester connecté » du site depuis D1b-224) ; ne vaut **que depuis ce PC** (avec la même `appareil`) ; jamais le mot de passe (S8.18). « Déconnecter partout » (site), « Ce n'est pas moi », un compte verrouillé l'effacent.
- `memoriser` : le launcher peut le garder pour la liste des comptes mémorisés (double-clic, 2.10) ; `false` pour le staff.
- `gele` / `messageGel` : compte gelé (S7.35) : il entre, pour lire son motif ; le jeu l'empêche de parler, échanger, vendre. Le launcher montre le message.
- `emailManquant` : un compte d'avant sans adresse ; le launcher peut inviter à en ajouter une sur le site.

## 2. « Se connecter avec le site » (RF.17, S8.9)

Le modèle des applications de bureau (RFC 8252) avec PKCE (RFC 7636). Ni fenêtre de confirmation, ni protocole inscrit dans Windows : le launcher **attend la réponse du site sur le PC**.

1. Le launcher ouvre un petit serveur HTTP sur **`127.0.0.1`** (jamais `localhost`), port libre au choix (1024 à 65535). Il tire un **vérificateur** (43 à 128 caractères sûrs, gardé en mémoire, jamais envoyé avant l'étape 5) et un **`etat`** (16 à 128 caractères `[A-Za-z0-9_-]`).
2. `POST site/demande` `{ appareil, nomAppareil, port, etat, defi }` où `defi` = base64url sans `=` du SHA-256 du vérificateur (43 caractères). Rend `{ demande, adresse, expireDans: 600 }`.
3. Le launcher ouvre `adresse` dans le navigateur par défaut (`https://<site>/compte/launcher?demande=…`). Le joueur s'y connecte s'il ne l'est pas : mot de passe, code « nouveau PC », 2FA **tapés sur le site seulement**. Le staff y tape en plus le code de son application.
4. Le site renvoie le navigateur vers `http://127.0.0.1:<port>/astresang?code=<code>&etat=<etat>` (rafraîchissement immédiat de la page, et un lien de secours). Le launcher **vérifie `etat`**, répond une petite page « Le launcher est connecté, vous pouvez fermer cet onglet », et ferme son serveur.
5. `POST site/echanger` `{ code, verificateur, appareil }` : même réponse qu'une connexion (`ok`). Le code vaut **60 s, une seule fois** (même faux, il est brûlé) ; il faut le bon vérificateur, la même `appareil` et la même adresse que la demande.

Garde-fous : la demande vit 10 min, s'autorise une seule fois, depuis **la même adresse IP** que le launcher (sinon `autre-pc` : un lien envoyé à quelqu'un d'autre ne sert à rien) ; 20 demandes vivantes au plus par adresse. Le PC du launcher devient de confiance (le joueur vient d'entrer sur le site depuis ce PC et cette adresse) et l'email « nouveau PC » part s'il était nouveau. Chrome ne bloque pas ce renvoi : une navigation de l'onglet vers `127.0.0.1` n'est pas concernée par « Local Network Access » (seuls les `fetch` et les cadres d'une page publique le sont ; vérifié le 03/11/2026, developer.chrome.com/blog/local-network-access).

Côté serveur pour le site : `POST /site/v1/launcher/autoriser` `{ demande, code2fa }` avec la session du joueur (`docs/api-comptes.md`) ; rend `{ etat: "ok", retour }` ou `{ etat: "2fa" }` pour le staff. Page du site : `Astresang-Web/Site/Modules/ConnexionLauncher`.

## 3. Avec le jeton : `{ jeton, appareil, … }`

| Route | Corps en plus | Rend |
|---|---|---|
| `reprendre` | | Au lancement du launcher avec un compte mémorisé : `{ etat: "ok", memoriser, compte, gele, messageGel }`, et les 30 jours repartent. `session` : se reconnecter. |
| `ticket` | `idioma` (`fr` par défaut) | `{ instancia, hash, expireDans: 60, compte, role, idioma, gele, messageGel }` |
| `personnages` | | `{ personajes: [{ id, nombre, nivel, raza, sexo, aspecto }] }` (les portraits du launcher) |
| `fin` | | Le jeu de ce compte s'est fermé : le compte est libéré tout de suite |
| `deconnexion` | | Oublie ce jeton (le launcher retire aussi le compte de sa liste) |

### Le ticket de jeu (B2)

`hash` (64 caractères hexadécimaux) et `instancia` se donnent au jeu exactement comme aujourd'hui : arguments `--instanceId <instancia> --hash <hash>` et variables `ZAAP_INSTANCE_ID`, `ZAAP_HASH` (plus `ZAAP_PORT`, `ASTRESANG_HAAPI_PORT`, `ASTRESANG_GAME_PORT`, `ASTRESANG_TLS_PIN`, `ASTRESANG_ACCOUNT_ROLE = role` : voir `Astresang.Launcher/LauncherService.cs`). Le Zaap l'accepte **une seule fois** (le premier `connect` du jeu), **dans les 60 s** (`comptes.ticket_jeu_secondes`) ; périmé, il est refusé et le compte libéré (un nouveau ticket marche aussitôt). Demandé avec le jeton **de ce PC**. Le mot de passe ne passe jamais par le jeu.

Un deuxième ticket pendant que le premier attend ou que le jeu tourne : `cuenta-ya-abierta` (409). `fin` libère.

### Le monocompte au ticket (DL-13, RF.11)

Après le point de contrôle (bannis compte, IP et PC, gel, ouverture), le ticket juge, dans le verrou du registre des lancements (deux tickets en même temps ne passent pas tous les deux) :
- **VPN ou hébergeur** (listes de DP-05) : `vpn` (403), sauf la case « VPN autorisé » du compte ; réglage `monocompte.vpn_refuse` (allumé). La connexion le refusait déjà ; un jeton de 30 jours, lui, rentrait sans elle.
- **1 compte en jeu par PC** (`monocompte.par_pc`, éteint au départ) : `monocompte-pc` (409). Le PC = l'empreinte de la session du launcher (tolérante, DL-09).
- **1 compte en jeu par IP** (`monocompte.par_ip`, éteint jusqu'à M-AUTH-5 / D4-09) : `monocompte-ip` (409).
- Exceptions : case « multicompte autorisé », compte de test, staff (l'un des deux comptes suffit) ; pour l'IP, foyer déclaré (même `Accounts.Foyer`) et IP d'opérateur mobile (liste des bannissements, DP-43) ; pour le PC, le foyer seulement si `monocompte.foyer_meme_pc` (éteint : le cahier veut des PC différents).
- Le deuxième est refusé, le premier reste. Corps : `{ code, message, codeAppareil }` ; le launcher met sa phrase sur le motif, avec le code de ce PC (`UI/Compte/RefusMonocompte.cs`, `Donnees/textes-monocompte.fr.json`) ; phrases du serveur : `datos/textes_monocompte.json`.
- Journal : `monocompte.refus` (et l'historique des connexions du compte : motif `monocompte-pc`, `monocompte-ip` ou `vpn`), alerte du staff (`monocompte.alertes`, une fois par heure et par compte).
- **Profil développement** : rien ne bloque, le journal dit `monocompte.aurait_refuse` [S9.16] ; pour essayer les refus sur un serveur local : `monocompte-local.json` à la racine du serveur, `{ "developpement": "appliquer" }` (jamais dans le panel).
- Foyer déclaré par les codes d'appareil : `ServiceComptes.DeclarerFoyer(codes, qui)` (au moins deux codes, un par PC) ; la route du panel reste à brancher (la route `comptes/{id}/foyer` pose un numéro à la main).

## États du compte : le point de contrôle unique (`ControleEntree`)

Chaque entrée passe par `Comptes/ControleEntree.cs` : connexion (site, panel, launcher), `reprendre`, `ticket`, échange du site, et l'ancien lien (`entrar`, `lanzamiento`). Une sanction qui ferme la porte (bannissement, DP-21) s'ajoute là et nulle part ailleurs.

| État | Connexion | Ticket |
|---|---|---|
| actif | oui | oui |
| à vérifier (email pas confirmé) | `email-a-verifier` | — |
| verrouillé (« Ce n'est pas moi ») | `verrouille` | le jeton ne vaut plus (`session`) |
| gelé (S7.35) | oui, `gele: true` + motif | oui, `gele: true` + motif |
| fondateur hors de ses adresses | `identifiants` | refusé |
| staff sans 2FA | `2fa-staff` | — |
| inconnu | `identifiants` | — |

## L'ancien lien (`/api/entrar`, `crear-cuenta`, `recordar-token`, `lanzamiento`…)

Code : `Network/LauncherApi/AncienLien.cs` (rangé là par DL-02, sans changement de comportement ; `ControlApi` ne fait plus que renvoyer). Il reste pour l'ancienne fenêtre du launcher, **tant que le réglage `comptes.launcher_ancien_chemin` est allumé** (allumé au départ). Il est **dangereux en production** : le serveur refuse de démarrer en production tant qu'il ne l'est pas (comme `comptes.creation_launcher`), parce qu'il ouvre le jeu sans code « nouveau PC » ni 2FA. Coupé, ces routes répondent `{ bien: false, motivo: "ancien-chemin" }`. Le jeton du nouveau lien n'ouvre pas l'ancien, et l'inverse.

**Les routes d'administration de l'ancien lien** (`registro`, `apagar`, `rol`, `personaje`) répondent **403 `production`** sur un serveur en production : le staff passe par le panel.

## 4. Le contrôle du jeu : `v1/controle/…` (DP-30, pour DL-12)

Route **versionnée** : `/api/lanceur/v1/controle/…`, toujours en POST avec `{ jeton, appareil }` (sinon 401). `GET etat` dit les versions servies : `controle: ["v1"]` ; une `v2` se posera à côté sans casser un launcher distribué. Code : `Network/LauncherApi/Controle.cs` (classe `ControleLauncher`). **Rien d'automatique** côté serveur : ni gel, ni sanction, ni déconnexion [B6, S8.22].

| Route | Corps | Réponse |
|---|---|---|
| `v1/controle/listes` | — | `{ version, revision, modsAutorises: [{nom, empreinte}], fichiersInterdits: [{motif, empreinte}] }`. Garder les listes tant que `revision` (16 caractères) ne change pas. |
| `v1/controle/mods` | `{ mods: [{nom, empreinte}] ou ["Nom.dll"], idioma }` : les DLL de `Mods\` et `Plugins\` | `{ permis, inconnus: ["Triche.dll"], message, revision }`. `permis` faux : **ne pas lancer le jeu**, montrer `message` (ou sa propre phrase) ; le serveur a déjà noté le signal « mod inconnu » et une note sur la fiche du compte. |
| `v1/controle/signal` | `{ type, fichiers: [{nom, empreinte}] }`, `type` = `outil_detecte`, `fichier_interdit` ou `fichier_modifie` | `{ bien: true }` et rien d'autre : **rien n'est dit au joueur** [B6]. Le serveur note, pose le badge « suspect » et prévient le staff. |

Comment juger (le serveur juge `mods` lui-même ; le launcher juge les fichiers interdits avec la liste) :
- **mod** : nom du fichier sans dossier ni `.dll`, sans casse ; une ligne avec `empreinte` (SHA-256 hexadécimal) n'accepte que ce fichier-là ;
- **fichier interdit** : `motif` sur le nom du fichier (sans dossier), `*` = n'importe quelle suite, `?` = un caractère, sans casse ; `motif` `*` avec une empreinte = ce fichier sous n'importe quel nom ;
- n'envoyer que le **nom** du fichier (jamais le dossier du PC) ; 20 fichiers par signal au plus, 100 mods par vérification ; un même signal n'est noté qu'une fois par 10 min, 50 par compte et par jour (réglages `controle.*`).

Erreurs : 401 `session`, 400 `type`, 404 `route`, 503 `controle` (module coupé).

**Côté launcher (DL-12)** : `Astresang.Launcher/Controle/` (réglages `Controle/controle.json`, phrases `UI/Controle/textes-controle.fr.json`). Étape **`controle`** juste après `client` et avant `ticket` (un refus ne prend pas de ticket) : listes (gardées sur le PC, `%LOCALAPPDATA%\Astresang\controle`), fichiers interdits (noms du dossier du jeu), fichiers modifiés (contrôle rapide par la liste signée de DL-08 : seul un fichier vérifié bon pour la même version et changé depuis est signalé, puis réparé), mods jugés par `mods` (refus : `mod-inconnu`, phrase avec le nom du fichier). Étape **`modules`** après `demarrage`, en fond : modules du jeu dont le nom est dans les interdits → `outil_detecte`. Contrôle coupé (503) ou serveur ancien (404) : le jeu se lance ; serveur muet : les dernières listes reçues jugent. Rien d'autre du PC n'est lu ni envoyé.

## 5. La file d'attente : `v1/file` (DP-46, pour DL)

Quand le panel pose un plafond de joueurs (`ouverture.plafond`) et que la file est allumée (`ouverture.file_attente`, DP-32 et DP-39), le serveur complet range les joueurs dans l'ordre d'arrivée. Code : `Admin/Entree/FileAttente.cs` (la file), `Admin/Entree/SuiviFile.cs` (ce que lit le launcher).

- **Se connecter ne prend pas de place** : `connexion`, `connexion/code`, `site/echanger` et `reprendre` passent même serveur complet (les autres refus, fermé, bêta fermée, maintenance, bannissements, restent). Le plafond et la file ne s'appliquent qu'à **`ticket`** (« Jouer ») et à l'ancien lien.
- `ticket` refusé par la file : **429** `{ code: "file-attente", message, place, total, reessayerDans, attenteSecondes, garde, suivi: "v1/file" }` : `place`/`total` (« 2/5 »), `reessayerDans` = `attenteSecondes` (secondes avant de redemander, réglage `ouverture.file_relance_secondes`, 20 au départ, jamais plus de la moitié de la garde), `garde` (secondes pendant lesquelles la place tient sans nouvelle demande, `ouverture.file_garde_minutes`).
- **`POST v1/file`** `{ jeton, appareil, idioma }` : le launcher l'appelle tout seul toutes les `reessayerDans` secondes, **sans que le joueur reclique**. Chaque appel garde la place. Rend `200` :
  - `{ etat: "attente", place, total, reessayerDans, garde, message }` : toujours dans la file ;
  - `{ etat: "a-vous", garde, message }` : une place est **réservée** pendant `garde` secondes : demander `ticket` tout de suite et lancer le jeu (aucun plafond posé : `a-vous` aussi) ;
  - sinon le refus habituel (`ferme`, `maintenance`, `banni`… avec leur code HTTP), ou `401 session`.
- **`POST v1/file/quitter`** `{ jeton, appareil }` : le joueur renonce ; `{ bien: true, etait, message }`.
- `GET etat` porte `file: "v1/file"` (la route servie).
- Côté panel : `GET /admin/v1/ouverture` → `fileAttente` (`active`, `attente`, `comptes`, `reservees`, `garde`) (DP-39).
- Phrases : `datos/textes_entree.json` (fr/es/en) ; le launcher met de préférence sa propre phrase sur le motif et les nombres.
- La file est en mémoire : un redémarrage du serveur la vide. La fenêtre de file du jeu (`QueuePopup`) n'est pas branchée (message serveur inconnu, `docs/entree-en-jeu.md`).

## 6. La version minimale : `v1/version` (DL-08, B5)

- **`GET` (ou `POST`) `/api/lanceur/v1/version`**, **sans jeton** (lue avant la connexion) : `{ launcherMin, serieMin, paquetsMin: { mod: "3", … } }`. Code : `Network/LauncherApi/Version.cs`. `GET etat` porte `versionMin: "v1/version"`.
- Réglages du panel (module « Launcher ») : `lanceur.version_min` (vide = aucune), `lanceur.serie_min` (série la plus ancienne de la liste signée acceptée, 0 = aucune), `lanceur.paquets_min` (`mod=3;client=1`).
- `ticket` accepte un champ **`versionLanceur`** : plus vieux que `launcherMin` (ou absent alors qu'une version minimale est posée) → **426 `version`** `{ code, message, launcherMin }`. Sans version minimale posée, rien ne change.
- Comparaison : morceau par morceau, en nombres (`1.10` > `1.9`, `1.2` = `1.2.0`, ce qui suit `+` ignoré), la même des deux côtés.
- Côté launcher : `Astresang.Launcher/Distribution/` (DL-08) : la liste signée (`Astresang.Manifeste`), le plan, 4 téléchargements avec reprise, « Réparer », packs HD/4K, l'auto-mise à jour ; mise à jour exigée et impossible = « mise à jour en panne, l'équipe est prévenue ».

## 7. La vitrine : `GET vitrine` (DL-07, l'accueil du launcher)

Publique, **sans jeton** (GET, un POST répond pareil), rien sur un compte ni sur le staff. Code : `Network/LauncherApi/Vitrine.cs`. Le launcher la lit toutes les `accueil.intervalle_vitrine_secondes` (15) ; si on répond, le serveur est en ligne.

```json
{ "enLigne": true, "version": "3.6.10.10", "ouverture": "beta_ouverte", "maintenance": false, "message": "",
  "joueurs": 42, "plafond": 0, "redemarrage": { "dansSecondes": 725, "motif": "mise à jour V190" } }
```

- `ouverture` : `ferme`, `beta_fermee`, `beta_ouverte`, `ouvert` (réglage `ouverture.etat`, DP-17) ; `maintenance` : le monde officiel est en maintenance (D1b-04).
- `message` : le message du panel (`ouverture.message`), seulement quand le serveur est fermé ou en maintenance, sinon vide.
- `joueurs` : les comptes en jeu, ou **null** si le panel le cache (réglage `vitrine.joueurs_visibles`, oui au départ) ; `plafond` : `ouverture.plafond` (0 = aucun).
- `redemarrage` : null, ou le redémarrage planifié (`PlanificateurRedemarrage`, 3.6) : secondes restantes au moment de la réponse et motif ; le launcher fait défiler le compte à rebours lui-même.
- Un ancien serveur sans cette route répond 405 : le launcher se contente de `etat`.

Les actualités viennent du **site**, pas du serveur : `GET <site>/api/launcher/actualites` (DP-18, `Astresang-Web/ARCHITECTURE.md`) ; adresse dans `reglages-lanceur.json` (`accueil.actualites_adresse`, ou `liens.site` + `accueil.actualites_chemin`).
## 8. « Signaler un bug » : `v1/bugs/brouillon` (DL-04)

Code : `Network/LauncherApi/Bugs.cs` (classe `BugsLanceur`, réglages `bugs_jeu.*`, phrases `datos/textes_bugs_jeu.json`). Côté jeu : `AstresangFix/Astresang/SignalerBug.cs` (touche, capture, envoi, navigateur) et `SignalerBug.Paquet.cs` (journal nettoyé, paquet). Décisions S8.16, S2.4 ; cahier 11.8.

- **`POST v1/bugs/brouillon`**, avec **sa propre identité** (avant la vérification du jeton) : `cleJeu` = le jeton de jeu que le launcher donne au jeu par le Zaap (source `jeu`), ou `jeton` + `appareil` du launcher sur ce PC (source `launcher`, pour DL-15). Sans l'un ni l'autre : 401 `session`.
- Corps (tous facultatifs) : `carte`, `versionClient`, `versionMod`, `versionLauncher`, `heureJeu`, `langue`, `resolution`, `scene`, `capture` (PNG/JPEG en base64 sans préfixe), `journal` (les dernières lignes, déjà nettoyées par le mod), `resume` (le résumé du journal du client, format 2 : seuls les compteurs `reseau`, `gels`, `erreurs`, `lancement` sont gardés).
- Le serveur **ajoute** compte, personnage, nom du personnage, carte (celle du serveur passe devant celle du client), pseudo et version du serveur, garde au plus `bugs_jeu.lignes_journal` lignes, refuse une capture qui n'est pas une image, puis relaie au panel (`POST /api/bugs/brouillon`, `Astresang-Web/docs/api-bugs.md`) avec la clé de service, qui ne quitte jamais le serveur.
- Réponse `200` : `{ bien, id, adresse, expireLe, message }`. **`adresse` ne porte que la clé du brouillon** (vérifié : sinon 502 `adresse`) ; le jeu l'ouvre dans le navigateur, le joueur remplit les 4 champs. Jamais écrite dans le journal du serveur.
- Refus : 400 `json`, 401 `session`, 403 `coupe` (`bugs_jeu.actif`), 405 `methode`, 429 `limite` (`bugs_jeu.par_heure`, 5 au départ), 502 `panel` (le panel a refusé), 503 `panel` (panel muet) ; un envoi raté ne compte pas dans la limite.
- **Taille** : cette route seule lit un corps jusqu'à `bugs_jeu.corps_max_ko` (12 Mo au départ) ; toutes les autres routes du HAAPI gardent 64 Ko. Capture au plus `bugs_jeu.capture_max_ko` (8 Mo, comme le panel).
- Le mod lit ses réglages sur le canal (`/astresang/mod/signaler-bug.json`) : `actif`, `touche` (`bugs_jeu.touche`, `Ctrl+F12` au départ), `route`, `lignesJournal`, `captureMaxOctets`, `capturesGardees`, `secondesCapture`.
- `GET etat` porte `bugs: "v1/bugs/brouillon"`.
- **Depuis le launcher** (DL-15) : « Le jeu ne se lance pas ? » (`Astresang.Launcher/Rapports/SignalerLancement.cs`, panneau `PanneauSignaler`) appelle la même route avec `jeton` + `appareil` (source `launcher`) : versions du launcher, du client et du mod, petit journal du launcher et fin du dernier journal du jeu, nettoyés (nom d'utilisateur Windows et du PC retirés), résumé de la dernière session ; l'adresse rendue s'ouvre dans le navigateur seulement si elle ne porte que la clé.

## 9. Plantages et retour arrière : `v1/rapports/…` (DL-15)

Code : `Network/LauncherApi/Rapports.cs` (classe `RapportsLanceur`, réglages `rapports.*`, chemin de la carte et phrases dans `datos/rapports_lanceur.json`). Côté launcher : `Astresang.Launcher/Rapports/` (lecture du journal du client, fiche, envoi, étape « rapports ») et `Distribution/VersionsGardees.cs`, `Distribution/RetourArriere.cs`. Décisions S8.16, S8.17, RF.10 ; cahier 5.9, 11.3, 11.5.

- **`POST v1/rapports/plantage`** `{ jeton, appareil, type, fonctions[], message, fin, journal, resume, session, dureeS, lancementRate, versionClient, versionMod, versionLauncher, langue }` : le launcher l'envoie seul quand le jeu finit mal. Il lit le journal du client de la copie (`UserData\Journal\`, D1a-37 : la session du processus, son résumé, ses lignes, les piles « à … », les blocs « ┌ … │ », la fin de `unity-….log`) : fin **normale** = rien ; **anormale** (processus mort, résumé « en cours » ou « anormale ») = `type` de l'exception des `journal.fenetre_exception_secondes` dernières secondes (15) et sa pile, sinon `Gel` (un « GEL » sans « fin du gel »), sinon `FinAnormale` ; pas de journal et fermé avant `lancement.secondes_sans_journal` (120 s) = `SansJournal`.
- Le serveur reconnaît le compte par le jeton (401 `session` sinon), **nomme les fonctions** par la carte du client (`carte.db`, réglage `rapports.carte_client` ou `datos/rapports_lanceur.json`) : un nom brouillé (« ecg.vpl ») devient « ecg.vpl [Il2Cpp.ecg, « texte chargé »] », un nom lisible reste tel quel ; type, RVA et texte de chaque fonction partent dans `contexte.fonctionsNommees`. Il ajoute pseudo et version du serveur, garde `rapports.lignes_journal` lignes et `rapports.fonctions` fonctions, ne garde du résumé que les compteurs, puis relaie à `POST /api/bugs/plantage` du panel (regroupé par signature : type + 3 premières fonctions).
- **`POST v1/rapports/retour-arriere`** `{ jeton, appareil, versionDe, versionVers, motif, journal, … }` : relayé à `POST /api/bugs/retour-arriere` (fiche « Mise à jour en panne », alerte du staff par le panel).
- Réponse `200` : `{ bien, id, occurrences, nouveau, rouvert, message }`. Refus : 400 `json`, `type`, `version` ; 401 `session` ; 403 `coupe` (`rapports.actif`) ; 404 `route` ; 405 `methode` ; 429 `limite` (`rapports.par_heure`, 20) ; 502/503 `panel` (un envoi raté ne compte pas). Un rapport qui ne part pas attend chez le joueur **sans le jeton** (`envoi.dossier_attente`) et repart au lancement suivant.
- **Retour arrière** (S8.17) : avant de remplacer un paquet gardé (`retour_arriere.paquets_gardes`, le mod), `ServiceDistribution` copie sa version actuelle à part (`<état>\precedent\…`). Un lancement est **raté** s'il finit mal avant `lancement.jalon_reussite` (`ecran_selection`). Après `retour_arriere.lancements_rates` (2) ratés **de suite**, le launcher remet la version gardée (retire seulement ce que la nouvelle avait ajouté), refuse la version cassée sur ce PC (elle ne se réinstalle plus seule ; une plus récente, oui), envoie `retour-arriere` et dit au joueur « La dernière mise à jour … : le launcher est revenu à la version … L'équipe est prévenue. » Si le serveur exige la version cassée [B5], le lancement suivant finit en « mise à jour en panne, l'équipe est prévenue » (DL-08).
- `GET etat` porte `rapports: ["v1/rapports/plantage", "v1/rapports/retour-arriere"]`.

## Pour le nouveau launcher (DL)

- Écran de connexion : identifiant + mot de passe, ou le bouton « Se connecter avec le site ». Les codes (`code-email`, `2fa`) dans le launcher pour la première façon seulement.
- Comptes mémorisés : garder `jeton` (si `memoriser`) dans le stockage protégé de Windows (DPAPI), jamais le mot de passe ; `reprendre` au démarrage.
- « Jouer » : `ticket`, puis lancer le jeu dans la minute ; à la fermeture du jeu, `fin`.
- Boutons d'administration : les montrer seulement si `etat` dit `administration: true` (faux en production : le serveur refuse de toute façon) ; voir aussi DP-10 (un arrêt demandé depuis le launcher renvoie au panel).
- Trop d'essais : `attente` (429) avec `attenteSecondes`.
- Serveur complet : `file-attente` (429) sur `ticket` : afficher « Vous êtes 2/5 dans la file d'attente », appeler `v1/file` toutes les `reessayerDans` s, et sur `a-vous` enchaîner `ticket` et le lancement sans clic ; un bouton « Quitter la file » appelle `v1/file/quitter` (§ 5).
- Les messages : mettre sa phrase sur le **motif**, jamais afficher le corps brut.
- Pas encore : le captcha dans le launcher (11.13). L'empreinte matérielle et le code d'appareil sont là depuis DL-09 ; la règle « 1 compte en jeu par PC et par IP » (RF.11) depuis DL-13, éteinte au départ.

## Le nouveau launcher qui suit ce contrat (DL-02)

- Routes et motifs partagés : `Astresang.Contract/Launcher/ContratLanceur.cs` (le serveur et le launcher lisent les mêmes noms).
- Launcher : `Astresang.Launcher/Reseau/ClientLanceur.cs` (tout asynchrone, hors du fil de l'interface, par le relais TLS de D1a-28 en distant), `Reseau/SessionLanceur.cs` (empreinte du PC, jeton en DPAPI), `Lancement/` (étapes `serveur`, `client`, `ticket`, `arguments`, `demarrage`, `surveillance` ; une étape se branche par son nom), `Installation/ChercheurClient.cs`, `Ecrans/` (fenêtre du look A), `Donnees/textes.fr.json` (textes par écran et par clé, une phrase par motif) et `Donnees/reglages-lanceur.json`.
- Accueil et options (DL-07) : `UI/Accueil/` (`SourceAccueil` : vitrine + actualités, hors du fil de l'interface ; `ServicesAccueil`), `UI/Options/` (`OptionsJoueur` : son, fond, launcher pendant le jeu, HD/4K, entrée directe ; `ComportementFenetre` : fenêtre réduite pendant la partie ; `FondAnime` ; `EtapeEntreeDirecte` : étape « entree-directe » après « arguments », variable `ASTRESANG_ENTREE_DIRECTE` donnée au jeu). Écrans : `Ecrans/EcranAccueil.cs`, `Ecrans/EcranOptions.cs`.
- Fenêtre ouverte : `fenetre.par_defaut` (« ancienne » tant que la nouvelle n'est pas validée) ; `--nouvelle-fenetre` / `--ancienne-fenetre` passent devant.

## Ce qui prouve ce contrat (DP-38)

- `Astresang.Tests/Comptes/SeConnecterAvecLeSiteTests.cs` : « Se connecter avec le site » de bout en bout par les vraies portes HTTP (HAAPI `/api/lanceur/`, API du serveur `/site/v1/launcher/autoriser` avec la clé de service, renvoi du navigateur vers un vrai écouteur du launcher sur 127.0.0.1), jeton de 30 jours (lié au PC, repoussé à chaque usage, mort après 30 jours sans usage), ticket de 60 s refusé une fois périmé (horloge du registre propre au test), lien ouvert depuis une autre adresse refusé, attente en français avec sa durée, `etat` et les boutons d'administration.
- `Astresang.Tests/Comptes/LauncherTests.cs` (DP-15) : un test par état du compte, le parcours par le site route par route, les tickets.

## 9. Les boutons « Signaler » du jeu : `v1/signalements` (DL-05)

Code : `Network/LauncherApi/Signalements.cs` (classe `SignalementsLanceur`, réglages `signalements_jeu.*`, phrases de la route `datos/textes_signalements_jeu.json`). Côté jeu : `AstresangFix/Astresang/Signaler.cs` (patchs du clic droit « Signaler » du jeu) et `Signaler.Paquet.cs` (lieu, corps, réponse). Décisions C9, S4.26, S5.68 ; cahier 11.9.

- **`POST v1/signalements`**, avec **sa propre identité** (avant la vérification du jeton) : `cleJeu` = le jeton de jeu que le launcher donne au jeu. Sans elle ou inconnue : 401 `session` ; personne en jeu sur ce compte : 409 `personnage`.
- Corps : `cible` (numéro du personnage visé, en texte ou en nombre), `lieu` (`chat`, `monde`, `combat` : l'endroit du clic), `raison` (la description tapée), `langue` (facultative : celle de la session sinon).
- Le serveur prend **le compte de la clé et le personnage de la session** (jamais un auteur envoyé par le jeu), puis appelle `ServiceSignalements.DepuisLeMod` : mêmes règles que `.signaler` et le site (3 par 24 h tous moyens, même joueur une fois tant que non jugé, messages du chat joints, alerte du staff). Pour `combat`, il cherche le combat : celui en cours avec la cible, sinon le dernier fini avec elle depuis au plus `signalements_jeu.minutes_combat` (30) parmi les `signalements_jeu.combats_regardes` (10) derniers, et le **marque signalé** dans `combats.db` (`MagasinCombats.Signaler`) ; pas de combat commun : rangé `monde`.
- Réponse : `{ bien, code, message, id, restants, messagesJoints, lieu, combat }` ; `message` est la phrase pour le joueur (aussi dite dans le chat du jeu si `signalements_jeu.dire_en_jeu`). Codes : 200 ; 400 `json`, `lieu`, `raison` ; 403 `coupe` (`signalements_jeu.actif`) ; 404 `joueur`, `soi`, route inconnue ; 405 `methode` ; 409 `deja`, `personnage` ; 429 `limite` (3 par 24 h), `essais` (`signalements_jeu.essais_par_heure`, 20 envois par heure, refus compris) ; 503 `signalements`, `session` (module fermé).
- Le mod lit ses réglages sur le canal (`/astresang/mod/signaler-joueur.json`) : `actif`, `route`, `cacherCategories` (`signalements_jeu.cacher_categories` : catégories de la grande fenêtre du jeu cachées).
- `GET etat` porte `signalements: "v1/signalements"`.

## Historique du contrat

| Étape | Changement |
|---|---|
| DP-15 | Le contrat de départ. |
| DP-38 | **Ajouts seulement** : `etat.production`, `etat.administration`, `attenteSecondes` sur `attente` ; phrases du serveur dans `datos	extes_connexion.json`. Aucune route, aucun champ ni motif enlevé ou renommé. |
| DL-02 | Rangement seulement : l'ancien lien dans `AncienLien.cs` ; contrat partagé `ContratLanceur`. Aucune route, aucun champ ni motif changé. |
| DP-30 | **Ajouts seulement** : `etat.controle` (versions servies) et les routes `v1/controle/listes`, `v1/controle/mods`, `v1/controle/signal` ; phrases dans `datos/textes_controle.json`. |
| DP-46 | `etat.file`, routes `v1/file` et `v1/file/quitter`, refus `file-attente` du `ticket` en 429 avec `place`, `total`, `reessayerDans`, `attenteSecondes`, `garde`, `suivi` (il sortait en 400 avec la phrase seule). **Changé** : la connexion et `reprendre` ne sont plus refusées pour « serveur complet » (seul `ticket` l'est). Phrases dans `datos/textes_entree.json`. |
| DL-08 | **Ajouts seulement** : route `v1/version` (sans jeton), `etat.versionMin`, champ facultatif `versionLanceur` de `ticket` et refus `426 version` (seulement si `lanceur.version_min` est posé). |
| DL-07 | **Ajout seulement** : `GET vitrine` (publique : ouverture, maintenance, message, joueurs, plafond, redémarrage prévu), réglage `vitrine.joueurs_visibles`. Rien d'enlevé ni de renommé. |
| DL-04 | **Ajouts seulement** : `etat.bugs`, route `v1/bugs/brouillon` (identité propre : clé du jeu ou jeton du launcher) ; tope du corps propre à cette route (`bugs_jeu.corps_max_ko`) ; phrases dans `datos/textes_bugs_jeu.json`. |
| DL-15 | **Ajouts seulement** : `etat.rapports`, routes `v1/rapports/plantage` et `v1/rapports/retour-arriere` (jeton du launcher) ; phrases et chemin de la carte du client dans `datos/rapports_lanceur.json`. Le launcher appelle aussi `v1/bugs/brouillon` (source `launcher`). |
| DL-09 | **Ajouts seulement** : forme matérielle de `appareil` (`m1.…`, tolérante, 3 éléments sur 4) ; motif `machine-virtuelle` (403, seulement si `appareils.vm_refusee`) ; phrases dans `datos/textes_appareils.json`. Une ancienne valeur opaque marche comme avant. |
| DL-10 | **Aucun changement du contrat** : le nouveau launcher le suit (« Se connecter avec le site » : `Security/ConnexionParLeSite.cs` ; comptes mémorisés : `UI/Compte/ComptesMemorises.cs` ; renvoi au site après `connexion.echecs_avant_site` refus ; jeton refusé = compte oublié, vérifié aussi à la fermeture du jeu). Pour le plan, côté serveur : service ALPN `jeu-test/1` du terminal TLS (second monde par le relais), `autoConnectType` = 2 sur demande du ticket (entrée automatique). |
| DL-05 | **Ajouts seulement** : `etat.signalements`, route `v1/signalements` (identité : clé du jeu) ; phrases dans `datos/textes_signalements_jeu.json`. |
| DL-13 | **Ajouts seulement** : motifs `monocompte-pc` et `monocompte-ip` (409) et `vpn` (403) sur `ticket`, champ `codeAppareil` dans ces refus ; réglages `monocompte.*` (éteints au départ, sauf le VPN) ; rien ne change tant qu'ils sont éteints. |
