# Architecture d'Astresang

Ce document sert à une personne qui reprend le projet seule. Il dit **comment le code est rangé** et
**où aller pour modifier quoi**. Il ne remplace pas les documents détaillés du dossier `docs/` (en
anglais ou en espagnol) : il y renvoie.

Astresang est un serveur privé pour le client Dofus 3, version **3.6.10.11** (son protocole est
identique à celui de la 3.6.10.10, d'où les nombreux fichiers nommés `…_3.6.10.10`). Le code est en
C#, .NET 10. Le client du jeu n'est pas dans le dépôt.

Quelques conventions à connaître avant de lire le code :

- les commentaires et les noms sont en **espagnol, français ou anglais**, mélangés : c'est normal,
  le projet a changé de langue en cours de route ;
- les « étapes » citées dans les commentaires (`D1b-123`, `DL-19`, `S9.16`…) sont des numéros de
  lots de travail internes : ils expliquent pourquoi une ligne existe, rien de plus ;
- les messages du jeu sont désignés par un **code de trois lettres** (`kqz`, `jos`, `iwo`…), appelé
  « opcode ». La liste est dans `Astresang.Protocol/Op.cs`.

---

## 1. Vue d'ensemble

```
   Poste du joueur                                       Machine serveur
 ┌────────────────────────────────┐            ┌──────────────────────────────────────────────┐
 │ Astresang Launcher.exe         │            │ Astresang Server.exe  (un seul processus)    │
 │  - comptes, équipe (8 max)     │  canal de  │                                              │
 │  - installe client + mods      │  commande  │  HaapiServer     :8888  HTTP (comptes, config)│
 │  - lance Dofus.exe             │◄──────────►│  ZaapServer      :15881 Thrift (jeton de jeu) │
 │  - relais si serveur distant   │            │  GameServerProxy :5555  protobuf             │
 └──────────────┬─────────────────┘            │     ├─ serveur de connexion (liste, ticket)  │
                │ lance                        │     └─ serveur de jeu → GameNodeProxy        │
 ┌──────────────▼─────────────────┐            │  GameNodeProxy   :5556  (écoute inutilisée,  │
 │ Client Dofus 3.6.10.11 (Unity) │  TCP       │                  mais contient la boucle     │
 │  + MelonLoader                 │───────────►│                  des messages du jeu)        │
 │  + mod Astresang.dll           │            │  ChatServer      :6337  TLS                  │
 │    (projet AstresangFix)       │            │  API admin       :8889                       │
 │  redirige le client vers       │            │                                              │
 │  127.0.0.1                     │            │  Bases SQLite dans bases/ :                  │
 └────────────────────────────────┘            │   world.db, auth.db, reglages.db,            │
                                               │   combats.db, journaux.db…                   │
                                               │  Données en lecture : datos/, content/       │
                                               └──────────────────────────────────────────────┘
```

Le chemin d'une connexion, en bref :

1. le mod du client remplace l'adresse des services d'Ankama par `http://127.0.0.1:8888` ;
2. `HaapiServer` (port 8888) sert la configuration (`/config/dofus3.json`) qui dit au client où sont
   tous les autres services, et gère la connexion au compte ;
3. le client demande un jeton de jeu à `ZaapServer` (15881) ;
4. il se connecte au 5555 (`GameServerProxy`) : serveur de connexion (liste des serveurs, ticket) ;
5. il se reconnecte au 5555 et présente le ticket (`kqz`) : la session de jeu commence, et toute la
   suite est traitée par la boucle de `GameNodeProxy` (liste des personnages, entrée en jeu,
   déplacements, combats…).

Les ports par défaut sont dans `Astresang.Core/Instancia.cs` ; un fichier `instancia.json` peut les
décaler (plusieurs copies du serveur sur une même machine). Le serveur n'écoute qu'en local, sauf si
la variable d'environnement `ASTRESANG_PUBLIC_BIND=1` est posée (voir `docs/remote-server.md`).

Pour le détail du protocole (cadres, enveloppe protobuf, limite de 131 072 octets) : `docs/protocol.md`
et `docs/opcodes.md`. Pour les sessions : `docs/sessions.md`.

---

## 2. Les projets de la solution

`Astresang.sln` contient 20 projets, plus `AstresangFix` qui se compile à part (il a besoin du client).

| Projet | Rôle | Dépend de |
|---|---|---|
| **Astresang.Server** | **Le serveur. C'est lui qu'on lance** (`Astresang Server.exe`, net10.0-windows). Tout le jeu est dedans. | Contract, Contract.WinForms, Protocol, World |
| Astresang.World | Bibliothèque du modèle de jeu sans réseau : combat (`Fights/`), quêtes, succès, cartes, couches de contenu (`Content/`). | Core, Protocol |
| Astresang.Core | Le socle partagé : chemins (`Paths.cs`), ports et instance (`Instancia.cs`), TCP de base, masquage des journaux, version du client. | — |
| Astresang.Protocol | Les opcodes (`Op.cs`, généré), le schéma `Messages/Protocol.proto`, la lecture/écriture des cadres (`Wire/`). | Core, Google.Protobuf |
| Astresang.Contract | Ce que le launcher et le serveur partagent : canal de commande, rôles, verrou « une seule copie ». | Core |
| Astresang.Contract.WinForms | Petites pièces d'interface Windows Forms communes. | Contract |
| **Astresang.Launcher** | **Le launcher des joueurs** (`Astresang Launcher.exe`, Avalonia). Installe le client et les mods, gère les comptes, lance le jeu. | Contract, Manifeste, Sprites, Cytrus |
| AstresangFix | **Le mod du client** (MelonLoader + Harmony, net6.0). Produit `Astresang.dll`. Hors de la solution. | dlls du client (MelonLoader) |
| AstresangJournal | Second mod MelonLoader : journal du client (nettoyé), gels, réseau. Partage des fichiers avec AstresangFix. | dlls du client |
| Astresang.Studio | Éditeur du monde (`Astresang Studio.exe`, Avalonia) : cases, groupes de monstres, PNJ, dialogues, passages, quêtes, sorts, trafic. Écrit dans `content/`. | Core, World, Sprites |
| Astresang.Tests | Les tests xUnit. | Server, World, Rejeu, Studio, Launcher, Manifeste, Publication |
| Astresang.Rejeu | Rejoue un combat noté dans `combats.db`, sans client ; bancs d'essai automatiques. | Server |
| Astresang.Manifeste | Format de la liste signée des paquets à télécharger (`paquets.json` + signature). | — |
| Astresang.Publication | Outil en ligne de commande pour publier une version (clés, nettoyage, publier, revenir, vérifier). | Manifeste, Server |
| Astresang.Cytrus | Lecture du CDN officiel du client (manifestes, téléchargement des fichiers du jeu et des packs HD/4K). | — |
| Astresang.Sprites | Lecture des bundles Unity du client (apparences des classes et des PNJ). | Core |
| Astresang.Reversing | Analyse du client (métadonnées IL2CPP, correspondance des messages entre versions). | Cpp2IL, Protobuf |
| Astresang.ProtocolBuilder | Ligne de commande (`protocolbuilder`) qui régénère `Op.cs` et le `.proto` à partir du client. | Reversing |
| Astresang.Deobfuscator | Outil Windows de désobfuscation du client (voir `docs/desofuscacion.md`). | Contract, Reversing |
| Astresang.Parser | Ancien petit outil qui extrayait des messages d'un dump. Historique, chemins en dur. | — |
| Astresang.Auth | **Coquille vide** (un « bonjour »). L'authentification vit dans le serveur (`HaapiServer`, `Comptes/`). | Core, Protocol |

Compiler et publier :

```
dotnet build Astresang.sln -c Release
dotnet publish Astresang.Server -c Release            # lance d'abord les tests ; -p:SkipTests=true pour les sauter
```

La publication du serveur, du launcher et du Studio copie leur `.exe` à la racine du dépôt (à côté
du fichier `.astresang-root`). `Directory.Build.props` permet seulement de *restaurer* les projets
Windows sous Linux ; la vraie compilation demande Windows.

---

## 3. Le serveur (`Astresang.Server`)

### 3.1 Les dossiers

| Dossier | Contenu |
|---|---|
| `Program.cs` | Démarrage, arrêt, redémarrage planifié. |
| `Reglages/` | Les réglages (base `reglages.db`, profils dev/production), et le **registre de démarrage** (`Reglages/Demarrage/`). |
| `Network/` | Les serveurs TCP/HTTP, la boucle des messages, les constructeurs de messages par sujet (`FightProtocol`, `QuestProtocol`, `ConnectionProtocol`…), sessions. |
| `Sessions/` | `SessionState` (l'état d'un joueur connecté) et `GameState` (façade vers l'état de la session courante). |
| `Handlers/` | Les **anciens gestionnaires de messages**, un par sujet (`NpcHandler`, `FightHandler`, `QuestHandler`…). |
| `Managers/` | Les **catalogues et moteurs** chargés au démarrage (cartes, sorts, effets, monstres, PNJ, quêtes, donjons…). |
| `Astresang/` | Les **ajouts récents**, un dossier par fonction du jeu (Banque, Guilde, Hdv, Maisons, Succes, RechercheDonjon…). Espace de noms `Astresang.Server.Ajouts.*`. |
| `Comptes/` | Comptes, appareils, code PIN, migrations de `auth.db`. |
| `Admin/` | API d'administration (port 8889), droits du staff, sanctions, journaux, commandes de la console. |
| `Securite/` | Paquets impossibles (anti-triche), délai d'identification, listes d'IP, certificat, monocompte. |
| `Identite/` | Ce que le serveur sert au mod du client (nom du serveur, icônes…). |
| `Journaux/` | Journal des combats, actions non gérées. |
| `Diagnostics/` | Fichiers de log, tampon de la console, masquage du trafic. |
| `Guards/` | Contrôles de non-régression lancés **au démarrage** du serveur (`RegressionGuardTests`). |
| `UI/` | La petite fenêtre du serveur (journal, chiffres, bouton d'arrêt). |
| `Zaap/` | Le service Zaap (jeton de jeu). |

### 3.2 Le démarrage

`Program.Main` :

1. lit `Instancia.Actual` (ports, dossier des bases) ;
2. prend le verrou « un seul serveur par copie » ;
3. `Paths.LogResolvedPaths()` affiche où il a trouvé les données ;
4. charge les réglages (`Reglages.ChargementReglages`) — en production, un réglage dangereux arrête
   le démarrage ;
5. lance tous les **modules** via `RegistreDemarrage.Decouvrir(...)` puis `ToutDemarrer(...)` ;
6. ouvre les ports : `HaapiServer`, `ZaapServer`, `GameServerProxy`, `GameNodeProxy`, `ChatServer`,
   `TerminalTls` ;
7. ouvre la fenêtre et attend l'arrêt.

Les modules de toujours (bases, cartes, sorts, effets, PNJ, quêtes, succès…) et leur ordre sont dans
`Reglages/Demarrage/ModulesExistants.cs`. Chaque module dit **après quoi** il doit démarrer
(`"Quests"` après `"Npcs"`, etc.).

**Ajouter un module de démarrage** : ne touchez ni à `Program.cs` ni à `ModulesExistants.cs`. Écrivez
dans votre dossier une classe qui implémente `IFournitModules` (constructeur sans paramètre) : le
registre la trouve tout seul. Un module « non essentiel » peut être coupé par le réglage
`module.<nom>.actif`.

**Ajouter un réglage** : une classe qui implémente `Reglages.IDeclareReglages` (voir
`Reglages/Reglage.cs` et des exemples comme `ReglagesIaMonstres.cs`).

### 3.3 Réseau, protocole et sessions

- Un **cadre** = une longueur (varint) + un message protobuf qui contient un `Any`
  (`type.ankama.com/<opcode>`). Lecture/écriture : `Astresang.Protocol.NetworkMessage`
  (`ReadFrameAsync`, `WriteFrameAsync`).
- Le client envoie toujours l'identifiant de requête `-1` : les réponses se suivent **dans l'ordre**.
- `Network/GameServerProxy.cs` reçoit tout le port 5555 et décide, au premier cadre, s'il s'agit du
  serveur de connexion ou du serveur de jeu. Dans le second cas, il passe la main à
  `GameNodeProxy.HandleGameNodeSessionAsync`.
- Chaque connexion de jeu a sa **`GameSession`** (`Network/GameSession.cs`), enregistrée dans
  `SessionRegistry` (8 clients maximum). Pendant le traitement d'un message, la session est accrochée
  au fil d'exécution par `SessionContext.Push(session)` : le code lit alors
  `SessionContext.Current` / `SessionContext.State` (ou la façade `GameState`) sans passer la
  session en paramètre.
- Envoyer à tous les joueurs d'une carte : `SessionRegistry.BroadcastToMapAsync(...)`.
- Règle d'or : **pas d'état de joueur dans un champ `static`**. Tout ce qui appartient à un joueur va
  dans `SessionState`. Voir `docs/sessions.md` § 6.

### 3.4 Comment un message est aiguillé

Dans la boucle de `GameNodeProxy.HandleGameNodeSessionAsync`, chaque message reçu passe par :

1. `Securite.PaquetsImpossibles` (inondation, ordre sans personnage) ;
2. **l'aiguillage** `Astresang/Commun/Aiguillage.cs` : si une *route* déclare ce code, elle le traite ;
3. sinon, **l'ancienne chaîne** : une longue suite de `if (payloadStr.Contains(Op.Uri(Op.Xxx)))` dans
   `GameNodeProxy`, qui appelle les classes de `Handlers/` ;
4. un code que personne ne connaît est noté par `Network/UnknownPackets.cs` (voir
   `docs/unknown-packets.md`).

### 3.5 Où ajouter un gestionnaire de message

**Ne pas allonger la chaîne de `GameNodeProxy`.** La bonne façon :

1. trouver ou ajouter l'opcode dans `Astresang.Protocol/Op.cs` (fichier généré par
   `protocolbuilder` ; un code absent peut aussi s'écrire en texte, ex. `"kzz"`) ;
2. créer, dans `Astresang.Server/Astresang/<VotreSujet>/`, une classe qui implémente
   `IDeclareMessages` :

```csharp
internal sealed class RoutesMonSujet : IDeclareMessages
{
    public IEnumerable<RouteMessage> Messages()
    {
        yield return new RouteMessage(Op.Kcr, "mon sujet : ce que fait le message", MonService.TraiterAsync)
        {
            // AvantTicket = true  pour un message de l'écran de connexion
            // DansLeMonde = false si aucun personnage n'est nécessaire
            // Prend = c => ...    si le même code sert à plusieurs fonctions (ex. kcr)
        };
    }
}
```

3. le service reçoit un `ContexteMessage` (session, flux, octets, code) et répond avec
   `ctx.EnvoyerAsync(trame)`.

Un bon exemple court : `Astresang/Poubelles/ServicePoubelles.cs` (classe `RoutesPoubelles`). Une
quarantaine de classes suivent déjà ce modèle (`grep IDeclareMessages`).

Les **commandes de chat** (`.niveau`, `.item`…) ne sont pas des messages : elles sont listées dans
`Handlers/CommandHandler.Catalogue.cs`, et leurs droits dans `Admin/Droits/RegistreCommandes.cs`
(voir `docs/commandes-astresang.md`).

---

## 4. Le monde

| Sujet | Code | Données |
|---|---|---|
| Cartes, cases marchables, cases de combat | `Managers/MapManager.cs`, `Astresang.World/Maps/` | `world.db` (`MapTemplates`, `MapPositions`), `datos/map_walkable_cells.json`, `map_fight_cells.json`, `map_neighbours.json`, `content/maps/cells.json` (corrections à la main) |
| Chargement d'une carte | `Handlers/MapLoadHandler.cs` | — |
| Déplacement dans la carte, changement de carte | `Handlers/WorldMoveHandler.cs`, `Handlers/MapChangeHandler.cs`, `Managers/BordsDeCarte.cs` | `map_neighbours.json`, `map_scroll_exceptions_3.6.10.11.json` |
| Entrée en jeu (premiers blocs envoyés) | `Network/WorldEntry.cs`, `WorldEntryContent.cs` | `datos/world_etapa*.bin`, `content/world/entry.json` |
| PNJ : placement | `Managers/Npcs.cs` | `datos/npcs_reales.json`, `npc_spawns_derived.json`, **`content/npcs/spawns.json`** |
| PNJ : dialogues, réponses, actions | `Handlers/NpcHandler.cs`, `Managers/NpcDialogues.cs` | `datos/npc_dialogos_3.6.10.10.json`, **`content/npcs/dialogues.json`** |
| PNJ : boutiques | `Managers/NpcShops.cs`, `Managers/Vendors.cs`, `Astresang/VentePnj/` | `datos/npc_shops.json`, **`content/npcs/shops.json`** |
| Monstres sur les cartes | `Managers/MobSpawnManager.cs`, `Managers/Archimonsters.cs`, `Managers/PlafondGroupes.cs` | `world.db` (`MapMobs`, `MonsterTemplates`), **`content/monsters/groups.json`**, `content/monsters/plafond-groupes.json` |
| Éléments interactifs (clic sur un objet de la carte) | `Managers/Interactives.cs`, `Managers/InteractiveRegistry.cs`, `Handlers/InteractiveActionHandler.cs` | `datos/interactive_elements.json`, `tipos_interactivos_3.6.10.10.json` |
| Passages entre cartes (portes, escaliers) | `Managers/TeleportManager.cs`, `Handlers/TeleportHandler.cs` | `datos/interactive_teleports_*.json`, **`content/interactives/teleports.json`** |
| Zaaps, zaapis | `Handlers/ZaapTravelHandler.cs`, `ZaapiTravelHandler.cs`, `Managers/Zaapis.cs` | `datos/zaapis_3.6.10.10.json`, `zaap_overrides.json` |
| Récolte, ateliers, métiers | `Handlers/GatheringHandler.cs`, `WorkshopHandler.cs`, `CraftHandler.cs`, `Managers/Resources.cs`, `JobManager.cs`, `RecipeManager.cs` | `datos/recursos_*.json`, `talleres_*.json` |
| Maisons, havre-sac | `Managers/Houses.cs`, `Astresang/Maisons/`, `Managers/Merkasako.cs`, `HavenBagStore.cs` | `datos/casas_*.json`, `havenbag.json` |

**Les trois couches de contenu.** Beaucoup de catalogues sont fusionnés par
`Astresang.World/Content/ContentStore.cs` à partir de trois couches :

- **Base** : ce qui sort du client (dans `world.db` ou `datos/`), régénérable ;
- **Measured** : ce qui a été mesuré sur des captures réelles ;
- **Authored** : ce qu'une personne a écrit à la main, dans **`content/`**.

La couche `content/` **gagne toujours** et peut aussi **retirer** une ligne de la base (`"remove": true`).
C'est la règle : on corrige le monde dans `content/`, jamais dans le fichier généré, sinon la
correction disparaît à la prochaine régénération. Chaque fichier de `content/` commence par un
`_comment` qui explique son format.

Documents détaillés : `docs/world.md`, `docs/interactives.md`, `docs/maisons.md`.

---

## 5. Le combat

### 5.1 Où est quoi

| Morceau | Fichier |
|---|---|
| Un combat (combattants, tours, cases, glyphes, état) | `Astresang.World/Fights/FightInstance.cs`, `Fighter.cs`, `Buff.cs`, `Glyphs.cs`, `FightRules.cs`, `DamageCalculator.cs` |
| Le déroulé : lancer, préparation, tours, fin, messages | `Astresang.Server/Handlers/FightHandler.cs` (≈ 11 000 lignes, classe **partielle**) et ses parties `Fight*.cs` (`FightRewards`, `FightWaves`, `FightEvents`, `FightKamas`, `FightAmes`, `FightStaff`, `FightInvisibilite`…) |
| Construction des messages de combat | `Network/FightProtocol.cs` |
| **Le moteur d'effets** | `Managers/EffectEngine.cs` (entrée principale : `EffectEngine.Resolver(...)`, et `ResolveEffects(...)` utilisé par les tests) |
| Une ligne d'effet d'un sort | `Managers/SpellEffects.cs` (classe `SpellEffect` : `EffectId`, `DiceNum`, `DiceSide`, `Value`, `Duration`, `Delay`, cible, déclencheur…) |
| Les sorts et leurs grades | `Managers/SpellTable.cs` (table `SpellLevels` de `world.db`, colonne `EffectsJson`), `PlayerSpells.cs`, `SpellChoices.cs` (variantes) |
| Le catalogue des 872 effets | `Managers/EffectTable.cs` (table `Effects`) |
| Ce que le moteur sait faire de chaque effet | `Astresang.World/Combat/EffectSupport.cs` (Direct / Characteristic / PanelOnly) ; état mesuré dans `docs/effect-coverage.txt` |
| États, invocations, bombes, défis | `Managers/SpellStates.cs`, `Summons.cs`, `Bombs.cs`, `BombWalls.cs`, `Challenges.cs`, `Handlers/ChallengeWatcher*.cs` |
| **IA des monstres** | `Managers/MonsterAi.cs` (le tour d'un monstre, partie de `FightHandler`), `Managers/MonsterTactics.cs` (le choix : quel sort, quelle cible, quelle case), réglages dans `Managers/ReglagesIaMonstres.cs` |
| Boss et mécaniques de donjon | `datos/defis_boss.json`, `content/evenements/salles-de-boss.json` |
| Récompenses (XP, butin, kamas) | `Handlers/FightRewards.cs`, `Managers/TirageButin.cs`, `Astresang/Combat/XpDesMonstres.cs` |
| Journal des combats (pour rejouer) | `Journaux/Combats/`, base `combats.db` |

La signification de chaque champ d'une ligne `EffectsJson` est expliquée dans `docs/fight.md`
(« What a row of `EffectsJson` means »).

### 5.2 Corriger un effet de sort

1. Trouvez le numéro de l'effet (le sort dans `SpellLevels.EffectsJson`, ou dans
   `docs/effect-coverage.txt`).
2. Regardez dans `EffectSupport.cs` comment il est classé. *PanelOnly* = le moteur ne fait rien,
   même si le client l'affiche.
3. Cherchez son numéro (ou sa constante) dans `Managers/EffectEngine.cs`. Le moteur **décide** ce qui
   se passe (il renvoie des `Outcome`) ; `FightHandler` **l'envoie** au client. Corrigez la décision
   dans `EffectEngine`, l'envoi dans `FightHandler`/`FightProtocol`.
4. Un effet qui ne change qu'une caractéristique n'a souvent **aucun code** : il est appliqué depuis
   le catalogue `Effects`. Ne lui ajoutez du code que si ce chemin ne suffit pas, et passez-le alors
   en *Direct* dans `EffectSupport`.
5. Écrivez un test dans `Astresang.Tests/Combat/Effets/` (voir § 11) : un petit `FightInstance`, deux
   `Fighter`, un appel à `EffectEngine.ResolveEffects(...)`, une vérification.
6. Si possible, rejouez un vrai combat avec `Astresang Rejeu.exe <numéro>` (voir `docs/fight.md`).

---

## 6. Quêtes, succès, donjons

### Quêtes

- Code : `Managers/Quests.cs` (chargement, démarrage `StartAsync`, objectifs, récompenses),
  `Handlers/QuestHandler.cs` (messages), `Handlers/QuestWatcher.cs` (surveille ce qui fait avancer un
  objectif), `Network/QuestProtocol.cs`, `Astresang.World/Quests/` (catalogue, critères, progression,
  formule de récompense), `Managers/QuetesDeparts.cs`, `QuetesDeCamp.cs`, `PnjsDObjectif.cs`,
  `Handlers/CommandesQuetes.cs` (commandes staff), `Astresang/ZonesQuetes/` (zones verrouillées).
- Données :
  - `datos/quests_3.6.10.10.json` : le catalogue du client (étapes, objectifs) ;
  - `datos/quetes_departs.json` : quêtes qui démarrent seules (arrivée sur une carte, suite d'une autre) ;
  - `datos/quetes_donneurs_repli.json`, `quetes_phrase_au_donneur.json`, `quetes_repli_exclues.json` :
    quel PNJ propose quelle quête ;
  - `datos/quetes_suites.json`, `quetes_camps.json`, `quetes_par_objet.json`, `objets_lancent_quete.json`,
    `objets_objectif_quete.json`, `pnj_d_objectif.json`, `sorts_de_quetes.json` ;
  - `datos/combats-quetes/*.json` : les combats de quête (vagues), lus par `Managers/Vagues.cs` ;
  - **`content/quests/objectives.json`** : ce qui termine un objectif « texte libre » (cliquer tel
    élément sur telle carte) ;
  - **`content/quests/supplements.json`** : objets donnés au début, rendus au PNJ, cartes à découvrir,
    déplacements forcés.
- Document : `docs/quests.md`.

### Succès

- Code : `Managers/Achievements.cs`, `Handlers/AchievementHandler.cs`, `Network/AchievementProtocol.cs`,
  `Astresang.World/Achievements/`, `Astresang/Succes/` (suivi, paiement, comptage en combat).
- Données : `datos/achievements_3.6.10.10.json`, `succes_supplements.json`.
- Document : `docs/achievements.md`.

### Donjons

- Code : `Managers/DungeonManager.cs` (salles, groupes, boss), `DungeonDoor.cs` (gardiens),
  `DungeonEntrances.cs`, `DungeonKeyring.cs` (clés et trousseau), `SallesAnnexes.cs`,
  `Handlers/DungeonHandler.cs`, `Astresang/RechercheDonjon/` (recherche de groupe).
- Données : `datos/dungeons.json` (nom, niveaux, entrée, sortie, salles, boss, clé, succès),
  `entrees_donjons.json`, `salles_annexes.json`, `noms_donjons.json`, `defis_boss.json`,
  `content/evenements/salles-de-boss.json`.
- Documents : `docs/dungeons.md`, `docs/bosses.md`, `docs/recherche-donjon.md`.

---

## 7. Le mod du client et le launcher

### AstresangFix (mod du client)

- C'est un mod **MelonLoader** (pas BepInEx) qui modifie le jeu avec **Harmony** (`[HarmonyPatch]`).
  Cible : `net6.0`. Le fichier produit s'appelle `Astresang.dll`.
- Point d'entrée : `AstresangFix/Class1.cs`, classe `AstresangFixMod : MelonMod`
  (`OnInitializeMelon`). C'est là qu'est la redirection des adresses d'Ankama vers le serveur local.
- Un fichier par sujet dans `AstresangFix/Astresang/` (signaler un bug, onglet percepteurs, textes,
  identité du serveur, aide des donjons…). `Astresang/Commun/RegistrePatchs.cs` liste au démarrage
  les patchs posés ou ratés (visible dans le journal de MelonLoader).
- Compilation : il faut un client avec MelonLoader déjà installé, car le projet référence ses dlls
  (`MelonLoader/net6/*.dll` et `MelonLoader/Il2CppAssemblies/*.dll`). On indique le client avec
  `-p:DofusClientDir=<dossier du client>` ou la variable `DOFUS_CLIENT_DIR`. Après la compilation, la
  dll est copiée dans le dossier `Mods/` du client (à couper avec `-p:SkipModDeploy=true`).
- `AstresangJournal/` est un second mod MelonLoader (journal du client) ; certains de ses fichiers
  (`Noyau/Nettoyage.cs`, `ReglagesClient.cs`, `LienDuLanceur.cs`) sont compilés aussi dans AstresangFix.

### Astresang.Launcher

- Application **Avalonia** (`Astresang Launcher.exe`). Elle ne contient ni base ni logique de jeu :
  fermer le launcher n'arrête pas le serveur.
- Dossiers : `Installation/` (trouver ou installer le client, installer MelonLoader et les mods :
  `ChargeurMods.cs`), `Lancement/` (chaîne de lancement de `Dofus.exe`, un processus par compte),
  `Packs/` (packs HD/4K), `Distribution/` (mises à jour signées, retour arrière), `Reseau/` et
  `RemoteRelay.cs` (relais vers un serveur distant), `Controle/` et `ControlClient.cs` (canal de
  commande vers le serveur), `UI/` (écrans), `Donnees/` (textes et réglages en JSON).
- Le launcher démarre `Astresang Server.exe` posé à côté si besoin.
- Documents : `docs/launcher.md`, `docs/client-graphics.md`, `docs/remote-server.md`,
  `docs/api-launcher.md`. Attention : `docs/launcher.md` parle encore de l'ancienne interface
  Windows Forms ; le fonctionnement (équipe de 8 comptes, jetons, tickets) reste valable.

---

## 8. Les données

### 8.1 La racine des données : `.astresang-root`

`Astresang.Core/Paths.cs` cherche, en remontant jusqu'à 6 dossiers depuis le `.exe` (puis depuis le
dossier courant), un fichier nommé **`.astresang-root`**. Le dossier qui le contient est la racine.
C'est pour ça que le serveur trouve ses données aussi bien depuis `bin/Debug/net10.0/` que depuis la
version publiée. **Ne le supprimez pas, ne le déplacez pas seul.**

À partir de la racine :

- un fichier de données est cherché dans `datos/`, puis `bases/`, puis la racine (`Paths.Resolve`) ;
- les fichiers écrits à la main sont dans `content/` (`Paths.ContentFile("npcs/spawns.json")`) ;
- les bases sont dans `bases/` (`Paths.DatabaseDir`, modifiable par `instancia.json`) ;
- les journaux dans `logs/`.

### 8.2 `datos/` (≈ 160 fichiers, versionnés)

Données tirées du client ou mesurées : cartes, cases, voisins, PNJ, dialogues, boutiques, quêtes,
succès, donjons, sorts, apparences, maisons… et les **textes du serveur** (`textes_*.json`, une langue
par bloc `fr` / `es` / `en`, relus à chaud). On y trouve aussi les tables de correspondance du
protocole entre versions (`mapeo_*.tsv`), les `.proto` de référence et **`world.zip`** (la base du
monde compressée). Origine de chaque fichier : `docs/data.md`. Attention, une partie des scripts de
génération cités dans `docs/data.md` n'est pas dans `tools/` (qui n'en contient que quatre).

### 8.3 `content/` (écrit à la main, prioritaire)

`admin/`, `anomalies/`, `evenements/`, `fights/` (arènes, passifs de classe), `interactives/`
(passages), `monsters/` (groupes), `npcs/` (placements, dialogues, boutiques), `packets/`, `quests/`,
`raids/`, `songes/`, `world/` (entrée en jeu, lectures, expéditions). Le Studio écrit ici.

### 8.4 Les bases SQLite (`bases/`, **non versionnées**)

Le `.gitignore` exclut tous les `*.db`. Elles se créent toutes seules au premier démarrage, dans
`DatabaseManager.Initialize()` (`Managers/DatabaseManager.cs`) :

- **`world.db`** : si elle n'existe pas, ou n'a pas de table `ItemTemplates`, elle est **extraite de
  `datos/world.zip`**. Elle contient les catalogues du client (objets, sorts, monstres, PNJ, cartes,
  traductions…) **et** les tables des joueurs (`Characters`, `CharacterItems`, guildes…).
- **`auth.db`** : les comptes (`Accounts`…), créée vide.
- Ensuite : **une copie de sauvegarde** (`DatabaseBackups`), puis les **migrations**. Il n'y a pas
  d'outil de migration externe : ce sont des `CREATE TABLE IF NOT EXISTS` et des ajouts de colonnes
  écrits en C# dans `DatabaseManager` et `Comptes/MigrationsComptes.cs` ; les migrations à faire une
  seule fois sont notées dans la table `AstresangMigrations`.
- Autres bases créées au besoin : `reglages.db`, `combats.db`, `journaux.db`, `journal-staff.db`,
  `paquetes.db` (voir `Paths.cs`).

Pour les tests et la CI : dézipper `datos/world.zip` dans `bases/` avant `dotnet test` (c'est ce
que fait `.github/workflows/ci.yml`). Sans cela, une soixantaine de tests se sautent en silence.

### 8.5 Ce qui n'est pas dans le dépôt

Le client du jeu, les captures réseau (`*.pcapng`), le dump `dofus3_data/`, toute base de joueurs,
tout compte et tout secret. Les comptes et réglages se créent au premier lancement.

---

## 9. « Je veux modifier X → je vais dans Y »

| Je veux… | Je vais dans… |
|---|---|
| changer un port par défaut | `Astresang.Core/Instancia.cs` (ou `instancia.json`) |
| ouvrir le serveur au réseau | variable `ASTRESANG_PUBLIC_BIND=1`, `Network/ServerBinding.cs`, `docs/remote-server.md` |
| changer l'ordre de démarrage / ajouter un module | `Reglages/Demarrage/` (classe `IFournitModules`) |
| ajouter ou changer un réglage du serveur | `Reglages/` (classe `IDeclareReglages`) |
| traiter un nouveau message du client | une classe `IDeclareMessages` dans `Astresang.Server/Astresang/<Sujet>/` |
| trouver le nom d'un opcode | `Astresang.Protocol/Op.cs`, `docs/opcodes.md` |
| la connexion, la liste des personnages | `Network/GameServerProxy.cs`, `ConnectionProtocol.cs`, `Handlers/CharacterSelectionHandler.cs` |
| la création de personnage | `Handlers/CharacterCreationHandler.cs`, `datos/breed_looks.json`, `heads.json`, `breed_stats.json` |
| les comptes, le PIN, l'API du site | `Comptes/`, `Network/HaapiServer.cs`, `docs/api-comptes.md` |
| ce que voit le joueur à l'entrée en jeu | `Network/WorldEntry.cs`, `content/world/entry.json` |
| placer / retirer un PNJ | `content/npcs/spawns.json` (ou le Studio) |
| un dialogue de PNJ | `content/npcs/dialogues.json`, `Handlers/NpcHandler.cs` |
| ce que vend un PNJ | `content/npcs/shops.json`, `Managers/NpcShops.cs` |
| un groupe de monstres sur une carte | `content/monsters/groups.json`, `Managers/MobSpawnManager.cs` |
| une case bloquée ou marchable | `content/maps/cells.json`, `Managers/MapManager.cs` |
| une porte, un escalier, un passage | `content/interactives/teleports.json`, `Managers/TeleportManager.cs` |
| un élément cliquable | `Managers/InteractiveRegistry.cs`, `Handlers/InteractiveActionHandler.cs`, `docs/interactives.md` |
| un effet de sort | `Managers/EffectEngine.cs`, `Astresang.World/Combat/EffectSupport.cs` |
| les dégâts, résistances | `Astresang.World/Fights/DamageCalculator.cs`, `EffectEngine.cs` |
| le comportement des monstres en combat | `Managers/MonsterTactics.cs`, `Managers/MonsterAi.cs` |
| l'XP, le butin, les kamas de fin de combat | `Handlers/FightRewards.cs`, `Managers/TirageButin.cs`, `Managers/Taux.cs` |
| une quête qui ne démarre pas | `Managers/Quests.cs`, `datos/quetes_departs.json`, `quetes_donneurs_repli.json` |
| un objectif de quête qui ne se valide pas | `content/quests/objectives.json`, `Handlers/QuestWatcher.cs` |
| un combat de quête | `datos/combats-quetes/`, `Managers/Vagues.cs` |
| un succès | `Managers/Achievements.cs`, `Astresang/Succes/`, `datos/succes_supplements.json` |
| un donjon (salles, clé, boss) | `datos/dungeons.json`, `Managers/DungeonManager.cs`, `DungeonDoor.cs` |
| les effets d'un objet mal connus du client | `datos/objets_supposes.json` (lu par `Astresang/Objets/`) |
| une commande de chat (`.item`, `.niveau`…) | `Handlers/CommandHandler.Catalogue.cs`, `Admin/Droits/RegistreCommandes.cs` |
| un texte affiché par le serveur | `datos/textes_<sujet>.json` |
| la banque, l'HDV, la guilde, les maisons | `Astresang/Banque/`, `Astresang/Hdv/`, `Astresang/Guilde/`, `Astresang/Maisons/` |
| une correction dans le client lui-même | `AstresangFix/Astresang/<Sujet>.cs` |
| l'installation, le lancement du jeu | `Astresang.Launcher/Installation/`, `Lancement/` |
| l'anti-triche (paquets refusés) | `Securite/PaquetsImpossibles.cs` |
| la création des bases, une migration | `Managers/DatabaseManager.cs`, `Comptes/MigrationsComptes.cs` |

---

## 10. Ajouter du contenu, pas à pas

Règle générale : **le client doit déjà connaître la chose** (son texte, son image, son identifiant).
Le serveur ne peut pas inventer une quête, un objet ou un sort que le client ne possède pas ; il
peut l'activer, le placer, le relier et le corriger.

### Une quête (existante dans le client)

1. Trouver son identifiant et ses étapes/objectifs dans `datos/quests_3.6.10.10.json`.
2. Dire **qui la donne** : ajouter une entrée `{ "pnj": …, "carte": …, "quetes": [ … ] }` dans
   `datos/quetes_donneurs_repli.json` ; ou, si elle démarre seule, une entrée dans
   `datos/quetes_departs.json`.
3. Pour chaque objectif « texte libre » qui ne se valide pas seul : une ligne dans
   `content/quests/objectives.json` (objectif, carte, élément à cliquer).
4. Objets à donner au départ ou à rendre au PNJ, carte à découvrir : `content/quests/supplements.json`.
5. S'il y a un combat : un fichier dans `datos/combats-quetes/` (copier `entrainement-tarche-55.json`
   comme modèle : monstres, étape, objectifs, lancement par PNJ et réponse, vagues).
6. Redémarrer le serveur, tester en jeu (commandes de `Handlers/CommandesQuetes.cs`), puis ajouter
   un test dans `Astresang.Tests/Quests/`.

### Un PNJ

1. Trouver l'identifiant du PNJ (table `NpcTemplates` de `world.db`, ou le Studio, page « NPC »).
2. Ajouter dans `content/npcs/spawns.json` : `{ "map": …, "npc": …, "cell": …, "orientation": … }`.
   Pour en retirer un : la même ligne avec `"remove": true`.
3. Dialogue : `content/npcs/dialogues.json`. Boutique : `content/npcs/shops.json`.
4. Le plus simple est de passer par `Astresang Studio.exe` (pages placements et dialogues), qui
   écrit ces mêmes fichiers.

### Un objet

1. L'objet doit exister dans `ItemTemplates` (`world.db`, issu du client).
2. Le rendre obtenable : boutique (`content/npcs/shops.json`), récompense de quête
   (`content/quests/supplements.json`), butin (`Managers/TirageButin.cs`), ou à la main avec la
   commande `.item <id> [quantité]` (`docs/item-commands.md`).
3. Si ses effets manquent ou sont faux dans le client : `datos/objets_supposes.json`.
4. Effet à l'usage (potion, parchemin…) : `Handlers/ItemUseHandler.cs`, `datos/objets_usage.json`.

### Un effet de sort

Voir § 5.2. En résumé : classer l'effet dans `EffectSupport.cs`, écrire sa règle dans
`EffectEngine.cs`, l'envoyer au client dans `FightHandler`/`FightProtocol` si c'est un nouveau type
d'action, ajouter un test dans `Astresang.Tests/Combat/Effets/`, mettre à jour
`docs/effect-coverage.txt`.

### Un donjon

1. Ajouter ou compléter son entrée dans `datos/dungeons.json` : `name`, `minLevel`, `entrance`,
   `exit`, `rooms` (cartes dans l'ordre), `bosses`, `keyring`, `required` (clé et quantité),
   `achievements`.
2. Carte d'entrée et gardien : `datos/entrees_donjons.json` ; le gardien est un PNJ placé
   (`content/npcs/spawns.json`) et relié par `Managers/DungeonDoor.cs`.
3. Salles hors du parcours principal : `datos/salles_annexes.json`.
4. Mécaniques de boss : `datos/defis_boss.json`, `content/evenements/salles-de-boss.json`.
5. Au démarrage, `DungeonManager` compose les groupes des salles (boss dans la dernière). Vérifier
   avec les tests de `Astresang.Tests/Donjons/` et le banc `Astresang Rejeu.exe --autotest-boss`.

---

## 11. Les tests (`Astresang.Tests`)

- **xUnit**, net10.0-windows, environ 650 fichiers de tests. Lancement :
  `dotnet test Astresang.Tests` (après avoir dézippé `datos/world.zip` dans `bases/`).
- **Un dossier par sujet**, à l'image du serveur : `Combat/` (avec `Effets/`, `Regles/`, `Defis/`,
  `Suites/`, `Staff/`), `Quests/`, `Donjons/`, `Succes/`, `Npc/`, `World/`, `Movement/`, `Network/`,
  `Protocol/`, `Sessions/`, `Comptes/`, `Auth/`, `Launcher/`, `Studio/`, `Admin/`, `Securite/`,
  `Hdv/`, `Guilde/`, `Sqlite/`, `Reglages/`, etc.
- Les tests qui ont besoin d'une base créent leur propre `world.db` dans un dossier temporaire ; ceux
  qui lisent la vraie base se sautent si elle est absente.
- **Bancs d'essai** (fichiers `Banc*Tests.cs`) : ils font jouer de vrais sorts et de vrais combats
  sans client.
  - `Combat/Effets/` : `BancGestesDuJoueurTests`, `BancGroupesReelsTests`, `BancMonstresV354Tests`,
    `BancReglesDesBossTests` ;
  - `Combat/KoDuBancDesSortsTests.cs` ;
  - `Journaux/Combats/` : `BancRejeuTests`, `BancEffetsSortTests`, `BancPreparationTests`,
    `BancBalayageCaseToucheeTests`. Ces classes touchent un état statique partagé : elles tournent
    **seules**, pas en parallèle.
  - Le programme `Astresang Rejeu.exe` rejoue des combats notés (`<numéro>`, `--autotest`,
    `--autotest-boss`, `--autotest-quetes`) ; mode d'emploi dans `docs/fight.md`.
- Tests « d'architecture » : par exemple `Combat/FightArchitectureTests.cs` vérifie des règles sur
  toutes les parties de `FightHandler`, et `Admin/ConsoleTests.cs` vérifie que chaque commande a son
  droit et sa documentation.
- Garde-fous supplémentaires : `dotnet publish Astresang.Server` **lance tous les tests avant de
  publier** et s'arrête s'ils échouent ; le serveur lui-même lance des contrôles de non-régression au
  démarrage (`Astresang.Server/Guards/`).
- La CI (`.github/workflows/ci.yml`, Windows) : dézippe `world.db`, compile la solution en Release,
  lance les tests.
