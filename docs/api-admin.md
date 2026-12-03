# L'API d'administration et le journal du staff (étape DP-06)

Ce que le panel et le site demandent au serveur de jeu. Code : `Astresang.Server/Admin/Socle` (API) et `Admin/JournalStaff` (journal).

## La porte

- `http://127.0.0.1:8889/admin/v1/…` : port `PuertoAdmin` de l'instance (+ `desfase`, ou `"puertos": { "admin": n }` dans `instancia.json`). Le terminal TLS n'y mène pas ; un appelant qui n'est pas la machine elle-même reçoit 403, même avec la bonne clé.
- En-tête `X-Astresang-Cle` : la clé de service, secret `Secrets.ApiAdmin` (coffre Windows `astresang/api-admin`, fichier `api-admin` sur le VPS). Le serveur de développement la crée seul ; en production elle doit être rangée, sinon l'API reste fermée. Sans elle, tout répond 401.
- En-tête `X-Astresang-Staff` : la session du panel (`POST /admin/v1/session`, 2FA comprise, voir `docs/api-comptes.md`). Le jeton du launcher ne l'ouvre plus (DP-07). Les droits se relisent dans la base à chaque requête : chaque route demande un **droit** (les 68 noms de la liste validée, voir plus bas « Les rôles et les droits »). Seule `GET /etat` s'en passe.
- Réponses en JSON ; erreurs `{ "code": "…", "message": "…" }`.

## Les routes

| Méthode | Route | Droit | Journal |
|---|---|---|---|
| GET | `/etat` | clé seule | non |
| GET | `/moi` : compte, nom, rôle, fondateur, droits, minutes d'inactivité | `panel.acceder` | non |
| GET | `/chiffres` : comptes et personnages | `panel.acceder` | non |
| POST | `/demarrage` `{avantConnexion}` : note un démarrage fait depuis le panel | `panel.acceder` | oui |
| GET | `/joueurs` | `joueurs.consulter` | non |
| POST | `/joueurs/{personnage}/expulser` `{motif}` | `comptes.expulser` | oui |
| POST | `/annonce` `{texte}` (500 caractères au plus) | `annonces.diffuser` | oui |
| POST | `/sauvegarde` | `sauvegardes.gerer` | oui |
| GET / PUT | `/reglages` ; PUT `{cle, valeur, motif}` | `serveur.regler` | PUT |
| POST | `/redemarrer` `{minutes, motif}` ou `{annuler: true}` | `serveur.piloter` | oui |
| GET | `/reglages/historique?combien=&cle=` : les dernières lignes (DP-17) | `serveur.regler` | non |
| POST | `/reglages/annuler` `{ligne}` : remet la valeur d'avant cette ligne ; `/reglages/defaut` `{cle, motif}` ; `/reglages/retour` `{date}` (heure de Paris « 08/11/2026 14:30 », ou ISO) : tous les réglages comme à cet instant. Rien ne s'efface : des lignes de plus (DP-17) | `serveur.regler` | oui |
| GET | `/ouverture` : état, plafond, message, joueurs en jeu, état des mondes, liste blanche (rôle Bêta-testeur), pseudos réservés (DP-17), file d'attente (active, attente, réservées, garde) et fonctions coupables (DP-39) | `beta.gerer` | non |
| POST | `/ouverture/liste-blanche` `{login, ajouter}` : donne ou retire le rôle Bêta-testeur ; 409 sur un membre du staff (DP-17) | `beta.gerer` | oui |
| GET | `/base` : bases, interrupteur d'écriture, profil ; `/base/tables?base=` (DP-17) | `base.lire` | non |
| POST | `/base/requete` `{base, sql, ecrire}` : lecture (base ouverte en lecture seule), ou écriture si `base.ecriture` est allumé (jamais en production, jamais `journal-staff.db`, copie vérifiée avant dans `bases\backups\panel-sql`) ; pas d'`ATTACH`, `VACUUM` ni extension ; 500 lignes, 15 s au plus (DP-17) | `base.lire`, `base.ecrire` pour écrire | oui, avec le texte |
| POST | `/registre` `{desde}` | `console.diagnostic` | non |
| POST | `/arreter` | `serveur.piloter` | oui |
| POST | `/role` `{cuenta, rol}` | `roles.attribuer` | oui |
| POST | `/personnage` (les champs de `LiveCharacterUpdate`) | `progression.modifier` | oui |
| GET | `/journal/staff?n=&avant=` | `journaux.lire` | non |
| GET | `/journal/staff/controle` | `journaux.lire` | non |
| GET | `/journaux/resume` : lignes par onglet, actions pas vues, interrupteurs, durées | `journaux.lire` | non |
| GET | `/journaux/lignes?famille=&evenement=&compte=&personnage=&texte=&depuis=&jusqua=&sansCompte=1&avant=&n=&archive=` | `journaux.lire` | non |
| GET | `/journaux/staff?origine=&texte=&avant=&n=&archive=` | `journaux.lire` | non |
| GET | `/journaux/staff/controle` : toute la chaîne, archives comprises | `journaux.lire` | non |
| GET | `/journaux/actions?tipo=&estado=&texte=&n=` | `journaux.lire` | non |
| POST | `/journaux/actions/marquer` `{id, nouvelEtat}` ou le filtre ; `/journaux/actions/note` `{id, notes}` | `journaux.lire` | non |
| POST | `/journaux/actions/effacer` `{tipo, estado, texte}` | `console.diagnostic` | oui |
| GET | `/journaux/combats?personnage=&n=&archive=`, `/journaux/combats/{n°}` | `journaux.lire` | non |
| GET | `/journaux/archives` | `journaux.lire` | non |
| POST | `/journaux/archives/exporter` | `sauvegardes.gerer` | oui, et son bilan |
| POST | `/journaux/archives/ouvrir` `{fichier}` | `journaux.lire` | oui |
| POST | `/journaux/archives/fermer` `{fichier}` | `journaux.lire` | non |
| GET | `/validations` : demandes en attente et récentes, seulement celles qu'on peut prendre ou qu'on a faites | `panel.acceder` | non |
| POST | `/validations/{id}/valider`, `/refuser` `{motif}`, `/annuler` | `panel.acceder`, plus le droit du geste pour valider ou refuser | oui |
| GET / PUT | `/validations/regles` ; PUT `{regles: [{droit, doubleValidation, tresGrave}]}` | `roles.gerer` | PUT |
| GET | `/roles` : les rôles, leurs cases et le catalogue des droits | `roles.attribuer` | non |
| POST | `/roles` `{nom, copieDe, horsStaff}` | `roles.gerer` | oui |
| PUT / DELETE | `/roles/{id}` ; PUT `{nom, droits: […]}` | `roles.gerer` | oui |
| GET | `/equipe` : les membres, leur rôle, leurs exceptions | `roles.attribuer` | non |
| POST | `/comptes/{id}/role` `{role}` (0 : simple joueur) | `roles.attribuer` | oui |
| POST | `/comptes/{id}/droit` `{droit, accorde, retirer, motif}` : une exception pour une personne | `roles.gerer` | oui |
| POST | `/comptes/{id}/depart` `{motif}` : voir `docs/depart-staff.md` | `roles.attribuer` | oui |
| POST | `/session/confirmer` `{code}` : la 2FA redemandée | `panel.acceder` | oui |
| GET | `/session/appareils` ; POST `/session/appareils/{id}/retirer` : les appareils de confiance de ce compte | `panel.acceder` | POST |
| GET | `/console` : le catalogue des commandes (avec `permis` pour ce compte), les joueurs en jeu, son historique (DP-13) | `console.executer` | non |
| POST | `/console` `{cible, ligne}` : lance une commande du catalogue sur un joueur connecté ; voir `docs/commandes-astresang.md` | `console.executer`, plus le droit de la commande (téléporter un autre : `deplacements.joueur`) | oui, origine `console` |

Les routes des comptes (`/admin/v1/session`, `/emails`, `/comptes/…`) et celles du site (`/site/v1/…`) : `docs/api-comptes.md`.

Une nouvelle route : un `case` dans `ApiAdmin.AiguillerAsync`, et son geste passe par `GesteAsync`, qui vérifie le droit, le rang de la cible (`compteCible`), la 2FA redemandée et le deuxième membre du staff, note la ligne **avant** d'agir (journal en panne = 503, rien n'est fait) et note l'échec s'il y en a un. Les détails notés sont choisis un par un : jamais le corps de la requête.

## Les rôles et les droits (étape DP-10)

Code : `Astresang.Server/Admin/Droits`. Tout le serveur pose la même question : `Autorisations.A(compte, droit)`, relue dans la base à chaque fois.

- **La matrice** : `MatriceDepart.cs` (68 droits, 7 rôles, validée le 25/10/2026) remplit `auth.db` au premier démarrage (`RolesStaff`, `RoleDroits`) ; ensuite, c'est la page du panel qui décide. `Accounts.RoleStaff` dit le rôle choisi ; sans lui, le rôle se déduit du niveau.
- **Le niveau de 1 à 5** (`Accounts.Role`) reste ce que lisent le launcher et le mod. Donner un rôle pose aussi son niveau : Fondateur et Administrateur 5, Chef modo 4, Animateur 3, Modo et Support 2, Bêta-testeur 1.
- **Le fondateur** (`journal_staff.compte_fondateur`) a tout, ne passe jamais par un deuxième membre du staff, et personne n'agit sur lui.
- **Le rang** : on n'agit que sur un rang plus bas (`Autorisations.PeutAgirSur`), et un rôle ne donne pas un droit qu'il n'a pas.
- **Une exception** pour une personne (`DroitsParCompte`) l'emporte sur son rôle : rare, avec un motif.
- **Les commandes du jeu** : `RegistreCommandes.Droit(commande, arguments)` dit le droit de chacune ; une commande oubliée demande `console.diagnostic`. `.kamas` : petite somme ou grosse selon `droits.don_kamas_max` et `droits.don_kamas_cumul_jour` ; `.item` : objet courant selon `droits.objets_courants`, sinon rare.
- **Un compte de test de niveau 5** fait tout, en profil développement seulement (`droits.test_tout_permis`) : c'est le bot testeur.

### La double validation

Les droits cochés (`ReglesDroits`, page « Double validation », 20 au départ) demandent toujours un deuxième membre du staff, qui a ce droit et n'est pas un compte lié au premier. Le geste répond **202** `{ code: "double-validation", demande }` et n'est pas fait.

- Depuis le panel : quand il est validé, le geste repart tout seul au nom de celui qui l'a demandé, et la ligne au journal porte les deux noms. S'il a perdu son droit entre-temps, il ne part pas. La requête attend **en mémoire seulement** (elle peut porter un mot de passe) : un redémarrage perd ces demandes, à refaire.
- Depuis le jeu : la commande attend, puis son auteur la retape dans les 10 minutes (`droits.validation_commande_minutes`).
- Depuis le launcher : refusé (403 `double-validation`) ; ça se demande dans le panel.

### Les garde-fous

- **Très grave** (`ReglesDroits.TresGrave`) : la 2FA est redemandée (**428** `2fa-requise`, puis `POST /session/confirmer`), au plus une fois par 30 min (`droits.2fa_redemandee_minutes`).
- **Le fondateur** ne se connecte que depuis ses adresses (`droits.ips_fondateur`) ou un appareil de confiance ; depuis la machine du serveur, toujours (le secours). Une action très grave depuis un appareil inhabituel lui envoie un email.
- **Comptes liés** (alertes de don, double validation) : même PC, même foyer, compte joueur et compte staff d'une même personne, ou même IP sur une connexion réussie depuis 30 jours (`droits.ips_liees_jours`).

## Le journal du staff (`bases/journal-staff.db`)

- Une ligne par geste : numéro, heure, origine (`panel`, `lanceur`, `jeu`, `console` : une commande lancée depuis la console du panel, DP-13), compte, nom, action, cible, détails, empreinte de la ligne d'avant, empreinte de la ligne.
- Trois protections : des déclencheurs SQLite refusent UPDATE et DELETE ; la chaîne d'empreintes (SHA-256) trahit une ligne changée, retirée ou insérée ; l'ancre quotidienne dans le salon `#alertes` trahit une chaîne refaite ou une fin coupée. `MagasinJournalStaff.Controler` vérifie tout, au démarrage, avant chaque ancre et par `/journal/staff/controle`.
- Lire par origine : `/journaux/staff?origine=jeu,console` (plusieurs origines séparées par des virgules : l'onglet « Gestes des MJ »).
- Écrire : `JournalStaff.Noter(origine, compte, nom, action, cible, détails)`. Faux = rien n'a été écrit : le geste ne doit pas se faire. Depuis le jeu, `JournalStaff.Commande` note toute commande qui demande un droit, et `JournalStaff.RefusCommande` celle refusée à un membre du staff, sans jamais bloquer le jeu.
- Un don : `JournalStaff.Don(new DonStaff(…))` alerte le Discord du staff s'il est à soi-même, à un compte lié, ou au-dessus d'un seuil (`journal_staff.seuil_don_kamas`, `journal_staff.seuil_don_objets`) ; pas d'alerte pour le fondateur (`journal_staff.compte_fondateur`) ni pour un compte de test.
- L'ancre part au premier tour du jour où il y a du nouveau (un tour toutes les 5 min). Un envoi raté se retente au tour suivant.
- Une copie d'essai (`instancia.json` avec un `nombre`) n'envoie rien sur Discord, sauf si on règle `journal_staff.discord_depuis_une_copie` à vrai.
- Rien n'efface ce journal : l'export mensuel (`journaux.*`, ci-dessous) sort les vieilles lignes vers une archive, relue avant de quitter la base. La base garde la table `Reprise` : numéro et empreinte de la dernière ligne sortie, à laquelle la suivante s'accroche. Les gardes ne sont jamais retirées : une base neuve prend la place de l'ancienne. `Controler` vérifie la base et sa reprise ; `/journaux/staff/controle` relit tout depuis la ligne 1, archives comprises, et compare chaque ancre.
- Ses archives ne s'expirent pas : leur durée se décide à l'ouverture (cahier 5.15).

## Les journaux (`bases/journaux.db`, étape DP-09)

Code : `Astresang.Server/Admin/Journaux`.

- **Le journal d'activité en base.** Chaque ligne de `ActivityJournal` part aussi dans la table `Lignes` (une file, un seul fil écrit, par paquets : le jeu n'attend jamais le disque). `activity.jsonl` reste écrit et sert de secours ; la base ne le reprend pas : les tests y écrivent aussi. Chaque événement a sa famille, donc son onglet (`MagasinJournaux.FamilleDe`).
- **La garde.** Réglages `journaux.base_mois` (3), `journaux.archives_mois` (24), `journaux.export_auto`, `journaux.tour_heures` (6), `journaux.archives_dossier`. Un mois entier part dès qu'il a fait son temps : la base garde donc 3 à 4 mois.
- **Une archive** : `bases/archives/journaux/<journaux|staff>-AAAA-MM[-k].astj`, une base SQLite du même modèle, compressée puis chiffrée (`CoffreArchive` : AES-256-GCM par morceaux de 4 Mo ; échanger, retirer ou couper un morceau se voit). Clé : le secret `journaux-archives` (`Secrets.ArchivesJournaux`), créé seul en développement, à ranger en production ; sans elle rien ne part, rien n'est perdu. **La perdre rend les archives illisibles.**
- **Exporter** : copie du mois, chiffrement, déchiffrement, comparaison octet à octet, inscription au registre (table `Archives`), et seulement alors retrait de la base. Une chaîne du staff cassée n'est pas sortie : c'est une preuve.
- **Ouvrir en lecture** remet l'archive en clair dans `archives/journaux/ouvertes/`, le temps de la lire : `Fermer`, une heure sans servir, ou le démarrage suivant l'effacent. Le geste est noté au journal du staff.
- **Expirer** : au bout de `journaux.archives_mois`, une archive d'activité s'efface, sauf si elle cite un compte dont une sanction est en cours (la liste des comptes est au registre).
- **Les alertes** [MA.25] : `AlertesDuStaff.Alerter(sujet, texte, compte, personnage)`. Interrupteurs `alertes.panel` et `alertes.discord` ; pas d'alerte pour un compte de test ; une copie d'essai n'envoie rien sur Discord. L'envoi passe par l'adresse du salon `#alertes` ; le bot les reprendra dans un second temps (cahier 5.15).
- **Les actions non gérées** : `ActionsNonGerees` (`paquetes.db`, D1a-12). État `nuevo`, `vu`, `corrige` ; une ligne corrigée qui se reproduit redevient `nuevo`.
- **Pas fait ici** : la sortie des archives vers le PC de sauvegarde (VPS d'essai) ; les archives de combat restent les bases de D1a-14, non chiffrées, relues telles quelles par `outils/lire_combat.py`.

## Pour essayer

Le script d'essai de l'étape appelle l'API sans jamais afficher la clé ; ses gestes sont listés dans le bilan de l'étape.


## Couper une fonction à chaud (DP-39)

- Le catalogue est `content/admin/fonctions.json` : `id`, `nom`, `aide`, `roles` (débuts du `Role` des routes de l'aiguillage couvertes, ex. « HDV : »), `message` (ce que lit le joueur). Chaque fonction a un réglage `fonction.<id>.active` (oui au départ, effet immédiat, historique et retour arrière comme les autres) ; on le change par `PUT /admin/v1/reglages` ou par la page « Ouverture » du panel.
- `Aiguillage.TraiterAsync` regarde le réglage à chaque message : fonction coupée, la route ne traite rien, le joueur reçoit le message, résultat `Issue.FonctionCoupee`. Un message qui n'est pas dans l'aiguillage (ancienne chaîne de `GameNodeProxy`) n'est pas couvert tant qu'il n'a pas de route.
- Contrat pour DP-46 (file d'attente côté jeu) : la file reste au contrôle d'entrée (`Entree.FileAttente.Actuelle.Passer`). Pour afficher la fenêtre de file du jeu, DP-46 lit `GET /ouverture` -> `fileAttente` (`active`, `attente`, `reservees`, `garde`) ou appelle `FileAttente.Actuelle.Etat(...)` ; la place d'un compte est `comptes.IndexOf(compte)+1` sur `attente`. Réglages à respecter : `ouverture.file_attente` (oui/non), `ouverture.file_garde_minutes`. Pour couper une autre fonction : l'ajouter au JSON, ou appeler `Fonctions.MessageSiCoupee(role)`.

## Les actualités et notes de mise à jour (DP-18)

- Table `Actualites` dans `auth.db` (`Admin/Actualites/MagasinActualites.cs`) : genre `actualite` ou `notes` (avec une version), état `brouillon`, `publiee` ou `retiree` (jamais effacée).
- Panel, droit `actualites.publier`, chaque geste au journal du staff : `GET actualites`, `POST actualites` (`{id, genre, titre, resume, corps, version}`, id 0 = nouveau), `GET actualites/{n}`, `POST actualites/{n}/publier` (`{discord}`), `POST actualites/{n}/retirer`.
- Site, sans session : `GET /site/v1/actualites` (`?genre=notes&max=5`, plus `derniereNote`) et `GET /site/v1/actualites/{n}`, publiées seulement, rien sur le staff. Le site les sert au launcher par `GET /api/launcher/actualites`.
- Discord : à la première publication, titre, résumé et lien (`comptes.adresse_site` + `/actualites/{n}`) dans le salon des annonces (secret `discord-annonces`). `POST annonce` y recopie aussi l'annonce à tous (réponse : `discord`). Rien ne part si `EnvoiDiscord.Permis()` dit non (copie d'essai) : le texte prêt est gardé avec l'actu (`discord = non_envoye`). Réglages `actualites.*` ; phrases `datos/textes_actualites.json`.

## Les événements et le planificateur d'annonces (DP-33)

- Tables `Evenements` et `AnnoncesProgrammees` dans `auth.db` (`Admin/Evenements/MagasinEvenements.cs`) ; rien n'est effacé. États d'un événement : `programme`, `en_cours`, `fini`, `arrete` (stoppé par le staff), `annule` (avant d'avoir commencé), `manque` (serveur éteint pendant toute sa durée).
- **Modèles inscrits** (`ModelesEvenements`, interface `IModeleEvenement`) : chacun décrit son formulaire (champs, valeurs de départ), vérifie ses paramètres et dit ce qu'il fait au début et à la fin. Premier modèle, `bonus_taux` : il écrit les réglages `taux.evenement.*` de D1a-19 (multiplicateurs, nom, début, fin) au début et les remet à 1 à la fin ; un seul à la fois. Ombre, Invasion, capture, Kroma (D2) s'inscriront de la même façon.
- Panel : `GET evenements` (droit `evenements.gerer` ou `annonces.diffuser`) : modèles, en cours, programmés, terminés, annonces libres, heure du serveur, `discordPermis`. `POST evenements` `{modele, titre, parametres:{…}, debut, dureeMinutes, annonce}` (droit du modèle) : `debut` vide = lancer maintenant ; sinon `2026-11-21T21:00` à l'heure du réglage `evenements.fuseau` (Europe/Paris). `POST evenements/{n}/arreter` : arrête (en cours) ou annule (programmé). `POST evenements/annonces` `{texte, quand, jeu, discord}` et `POST evenements/annonces/{n}/annuler` (droit `annonces.diffuser`). Chaque geste au journal du staff (`evenement.lancer|programmer|arreter|annuler`, `annonce.programmer|annuler`).
- **Annoncé** (S2.20) : l'annonce de la date tout de suite (jeu + Discord ; sur Discord, `<t:…:R>` est un compte à rebours que Discord fait défiler), le compte à rebours en jeu aux paliers `evenements.rebours_minutes` (1440,60,30,10,5,1), un rappel Discord (`evenements.rappel_discord_minutes`, 60), le début (jeu + Discord), la fin (jeu ; Discord si `evenements.fin_discord`). **Surprise** (case décochée) : aucune annonce, et rien sur le site.
- Le planificateur (`ServiceEvenements.TicAsync`, toutes les `evenements.tic_secondes`) commence et finit les événements à l'heure et fait partir les annonces dues ; après un redémarrage, d'un compte à rebours en retard ne part que le palier le plus récent, rien de plus vieux que `evenements.retard_max_minutes`.
- Site, sans session : `GET /site/v1/evenements` : `enCours`, `aVenir`, `finis` (les `evenements.site_jours_finis` derniers jours), événements annoncés seulement, rien sur le staff.
- Discord ne part que si `EnvoiDiscord.Permis()` (et `evenements.discord`) : sinon le texte prêt est gardé avec l'annonce (`discordEtat = non_envoye`). Phrases : `datos/textes_evenements.json` (fr, es, en).

## Discord : sanctions, lien vu du staff, panel du bot (DP-24b)

- Décisions : S7.23 (sanctions du jeu et de Discord **séparées, sur la même fiche** ; bannir des deux côtés en une action), 2.7 (lien Discord facultatif), S7.20 et S7.21 (bot en modules, panel du bot à part, même connexion). Code : `Admin/Discord/` (`MagasinSanctionsDiscord`, `ServiceSanctionsDiscord`, `EtatBots`, `RoutesDiscordAdmin`, `PorteBot`).
- Tables dans `auth.db`, rien n'est effacé : `SanctionsDiscord` (genre `ban` | `exclusion` | `expulsion`, minutes, -1 = définitif pour un ban, fin, bannissement du jeu lié, état `attente` → `faite` | `echec`, levée : `lever` → `levee`, ou `annulee` avant d'être appliquée) et `DemandesModulesBot` (demandes du PanelBot).
- Panel : `GET discord/compte/{n}` (`comptes.consulter`) : lien Discord (identifiant complet, date, anciens liens), sanctions Discord en cours et historique. `POST discord/compte/{n}/delier` `{motif}` (`comptes.modifier`). `POST discord/sanctions` `{compte, genre, minutes, motif}` : un ban demande `comptes.bannir`, une exclusion (1 à `discord_bot.exclusion_minutes_max` minutes, 28 jours au plus) ou une expulsion `sanctions.appliquer` ; refus avant le geste si le compte n'a pas lié Discord. `POST discord/sanctions/{id}/lever` `{motif}`. Au journal du staff : `discord.sanction`, `discord.sanction.lever`, `discord.delier`.
- **Bannir des deux côtés** : `POST sanctions/bannir` avec `discord: true` : le même geste (une ligne `sanction.bannir`, `discord: true`) pose aussi un ban Discord de même durée pour chaque compte banni (le compte et ses comptes liés cochés) qui a lié Discord ; la réponse dit `discord.posees`, `discord.sansLien`, `discord.message`. Sans la case : le jeu seulement. Lever un côté ne lève pas l'autre.
- PanelBot : `GET discord/bot` (`discord.gerer`) : chaque bot (dernier tour, présent si moins de `discord_bot.secondes_absent`, ses modules), dernières demandes, dernières sanctions Discord, nombre en attente. `POST discord/bot/modules` `{identite, nom, allume}` (`discord.gerer`, note `discord.module.allumer|eteindre`) : seulement un module que le bot a dit avoir ; jamais `Serveur` ni `SanctionsServeur` (ils portent le lien).
- Porte du bot (`/bot/v1`, clé `bot-serveur`) : `POST tour` `{identite, modules:[{nom, description, allume}], sanctions}` → `{taches, modules}` : les sanctions à appliquer ou lever (seulement si `sanctions`, au plus `discord_bot.taches_par_tour`, jamais le nom du staff ni le compte de jeu) et les demandes de modules de ce bot. `POST sanctions/{id}` `{action: appliquer|lever, ok, message, absent}` : raté → retenté au tour suivant jusqu'à `discord_bot.essais_sanction` fois, puis `echec` ; `absent` (la personne n'est plus sur le Discord) termine tout de suite. `POST modules/{id}` `{identite, ok, message}`. Un ban à durée appliqué devient `lever` à sa fin (un ban Discord n'a pas de durée à lui).
