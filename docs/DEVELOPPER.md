# Développer Astresang

Ce document sert à une personne qui reprend le projet **seule**. Il dit comment **compiler, tester,
lancer**, se servir du **bot testeur** et **travailler proprement** (une étape à la fois, avec des
preuves). Pour savoir **où est quoi dans le code**, lisez `docs/ARCHITECTURE.md` : ce document ne le
répète pas.

Tous les chemins sont donnés **depuis la racine du dépôt** (le dossier qui contient `Astresang.sln` et
le fichier `.astresang-root`). Les commandes se tapent dans une invite Windows (`cmd` ou PowerShell)
ouverte à la racine du dépôt, sauf mention contraire.

Sommaire :

1. Prérequis
2. Compiler
3. Les tests
4. Lancer en local
5. Le bot testeur
6. La méthode de travail par étapes
7. Les autres outils de `outils\`
8. Ce qui n'est pas fourni, et comment s'en passer

---

## 1. Prérequis

### 1.1 Sur le poste

| Quoi | Pourquoi | Où le trouver |
|---|---|---|
| **Windows 10 ou 11, 64 bits** | Le serveur, le launcher et les tests visent `net10.0-windows`. Sous Linux on peut seulement *restaurer* les paquets (voir `Directory.Build.props`), pas compiler pour de vrai. | — |
| **SDK .NET 10** | Toute la solution. | https://dotnet.microsoft.com/download/dotnet/10.0 |
| **Python 3.14** | Les outils de `outils\` et `tools\` (le bot testeur n'utilise que la bibliothèque standard ; `outils\versions` utilise `compression.zstd`, nouveau en 3.14). | https://www.python.org/downloads/ |
| **git** | Le dépôt, les ateliers (`git worktree`). | https://git-scm.com/ |

Les scripts `.cmd` appellent Python à cet endroit : `"C:\Program Files\Python314\python.exe"`. Installez
Python 3.14 « pour tous les utilisateurs » (il va alors dans ce dossier), ou corrigez la ligne dans
`outils\bot-testeur\lancer-bot.cmd` et `outils\versions\versions.cmd`.

### 1.2 Le client du jeu (non fourni)

- Il faut le client **Dofus 3, version 3.6.10.11**, exactement celle-là. Il appartient à Ankama : il
  n'est pas dans le dépôt et vous devez **vous le procurer vous-même** (une installation officielle
  gardée à cette version). Le projet `Astresang.Cytrus` sait lire le CDN officiel, mais rien ne
  garantit que cette version y soit encore disponible.
- **Ne mettez jamais ce client à jour** : le serveur parle le protocole de cette version-là.
- Posez-le **à côté du dépôt**, dans un dossier nommé `Cliente 3.6.10.11` :

```
<dossier parent>\
  Astresang\                  ← ce dépôt
  Cliente 3.6.10.11\          ← le client (Dofus.exe, Dofus_Data\, …)
```

  C'est l'endroit où le projet du mod (`AstresangFix.csproj`), `outils\integration\integrer.cmd`,
  `outils\versions` et le bot le cherchent tout seuls. Ailleurs, il faut le dire à chaque fois
  (voir § 2.3).

### 1.3 MelonLoader et .NET 6 (pour le mod du client)

Le mod `AstresangFix` (fichier produit : `Astresang.dll`) est un mod **MelonLoader 0.7.3**. Il faut
installer MelonLoader dans le client, **avant** de pouvoir compiler le mod (le projet référence ses dlls).

1. **MelonLoader 0.7.3, x64** : https://github.com/LavaGang/MelonLoader/releases (prenez l'archive
   `MelonLoader.x64.zip` de la version 0.7.3 et décompressez-la dans `Cliente 3.6.10.11\` ; on doit y
   voir `version.dll` et un dossier `MelonLoader\`).
2. **.NET 6 portable pour MelonLoader** : MelonLoader 0.7.3 tourne sur .NET 6. Prenez le
   « .NET Runtime 6.0.36 », Windows x64, **en archive zip** (pas l'installeur) sur
   https://dotnet.microsoft.com/download/dotnet/6.0 et décompressez-le dans `Cliente 3.6.10.11\dotnet\`.
   On doit obtenir `Cliente 3.6.10.11\dotnet\host\fxr\6.0.36\hostfxr.dll`.
3. **Le réglage `hostfxr_path_override`** : dans `Cliente 3.6.10.11\UserData\Loader.cfg` (créé au
   premier lancement de MelonLoader), section `[loader]`, mettez le chemin **absolu** de ce fichier,
   avec des barres `/` :

```
[loader]
hostfxr_path_override = "<chemin complet du client>/dotnet/host/fxr/6.0.36/hostfxr.dll"
```

   Sans lui, le jeu essaie de télécharger .NET au lancement et **les mods ne se chargent pas**. Le
   launcher réécrit ce réglage tout seul avant chaque lancement (`Astresang.Launcher/Installation/
   ChargeurMods.cs` et `installation.json`, clé `chargeur`) ; il faut le poser à la main seulement si
   vous lancez le jeu sans le launcher.
4. **Lancez le jeu une première fois** avec MelonLoader : il fabrique `MelonLoader\Il2CppAssemblies\`
   (les dlls du jeu que le mod référence). Ce premier lancement est long (plusieurs minutes). Sans ce
   dossier, le mod ne compile pas.

Pour couper tout ce que le client envoie vers l'extérieur (rapports d'erreurs, téléchargements de
MelonLoader), voir `outils\zero-ankama\` (§ 7).

---

## 2. Compiler

### 2.1 La solution

```
dotnet build Astresang.sln -c Release
```

`Astresang.sln` contient le serveur, le launcher, le Studio, les outils et les tests. Le mod
`AstresangFix` et `AstresangJournal` sont **hors de la solution** (ils ont besoin du client).

### 2.2 Le serveur et le launcher

```
dotnet publish Astresang.Server -c Release
dotnet publish Astresang.Launcher -c Release
```

- `dotnet publish Astresang.Server` **lance tous les tests d'abord** et s'arrête s'il y en a un rouge.
  En cas d'urgence seulement : `-p:SkipTests=true` (ça se voit dans la ligne de commande, c'est voulu).
- La publication copie `Astresang Server.exe`, `Astresang Launcher.exe` (et `Astresang Studio.exe`
  pour le Studio, qui fait son propre contrôle `--selftest` après publication) **à la racine du dépôt**,
  à côté de `.astresang-root`. C'est de là qu'on les lance.
- `dotnet publish` ne recompile pas les tests en Release : faites un `dotnet build` de la solution
  avant un `dotnet test --no-build`.

### 2.3 Le mod du client

```
dotnet build AstresangFix -c Release
```

- Le projet trouve le client tout seul s'il est posé à côté du dépôt (`Cliente 3.6.10.11`). Sinon :
  `-p:DofusClientDir="<dossier du client>"`, ou la variable d'environnement `DOFUS_CLIENT_DIR`.
- Après compilation, `Astresang.dll` est **copié dans `Mods\` du client** (un ancien `AstresangFix.dll`
  est rangé dans `Mods-anciens\`).
- Pour compiler **sans toucher au client** (simple contrôle, ou atelier) : `-p:SkipModDeploy=true`.
  Les références sont prises dans le client, mais rien n'y est déposé.
- Pour essayer le mod sur une **copie** du client : `-p:DofusClientDir="<copie du client>"`. Le vrai
  client ne reçoit un mod qu'à l'intégration (§ 6.4).
- `AstresangJournal` se compile de la même façon (mêmes propriétés). Sans client, il ne compile que son
  noyau et prévient.

Compiler la solution **et** vérifier que le mod compile, sans rien déposer :

```
dotnet build Astresang.sln -c Release -p:DofusClientDir="<dossier du client>" -p:SkipModDeploy=true
```

### 2.4 Ménager le poste : `outils\doucement.cmd`

```
outils\doucement.cmd dotnet build Astresang.sln -c Release -m:6
outils\doucement.cmd dotnet test Astresang.Tests -c Release --no-build
```

Il lance la commande en **priorité basse**, sur une partie des cœurs, coupe la télémétrie de .NET et
d'Avalonia, et met les fichiers temporaires dans `%TEMP%\astresang-tests`. Le masque des cœurs
(`/affinity FFFFFC`) est fait pour un PC à 24 cœurs : **adaptez-le** au vôtre (par exemple `FF` pour
8 cœurs). Utilisez-le pour toute compilation, suite de tests ou gros calcul ; ajoutez `-m:6` aux
`build` et `publish`.

---

## 3. Les tests

### 3.1 Préparer la base du monde

Une soixantaine de tests lisent la vraie base du monde. Si elle manque, ils **se sautent en silence et
comptent comme réussis**. Avant la première suite, dézippez-la :

```
powershell -Command "New-Item -ItemType Directory -Force bases | Out-Null; Expand-Archive datos\world.zip -DestinationPath bases -Force"
```

(C'est ce que fait la CI, `.github/workflows/ci.yml`.) Si le serveur a déjà démarré une fois,
`bases\world.db` existe déjà.

### 3.2 Lancer les tests

```
dotnet test Astresang.Tests -c Release
```

- Filtrer (pendant le travail, ne lancez que les tests touchés) :

```
dotnet test Astresang.Tests -c Release --no-build --filter "FullyQualifiedName~Combat.Effets"
dotnet test Astresang.Tests -c Release --no-build --filter "FullyQualifiedName~LoginThrottleTests"
dotnet test Astresang.Tests -c Release --no-build --filter "DisplayName~Nothing_is_booked"
```

- **La suite complète** (plusieurs milliers de tests, plusieurs minutes) : **une fois avant
  d'intégrer**, pas à chaque changement. Une suite complète à la fois sur le poste. Pour qu'un test
  bloqué ne gèle pas tout et pour garder un résultat lisible :

```
outils\doucement.cmd dotnet test Astresang.Tests -c Release --no-build --blame-hang-timeout 3m --blame-hang-dump-type none --logger trx
```

- La CI (GitHub Actions, Windows) fait : dézipper `world.db`, `restore`, `build` Release, `test`. Elle
  tourne à chaque envoi sur `main` et à chaque demande de fusion.

### 3.3 Bancs d'essai et rejeu des combats

- Les **bancs d'essai** (`Banc*Tests.cs`) font jouer de vrais sorts et de vrais combats sans client ;
  certains touchent un état partagé et tournent seuls. La liste est dans `docs/ARCHITECTURE.md` § 11.
- `Astresang.Rejeu` rejoue un combat noté dans `bases\combats.db`, ou des séries automatiques :

```
dotnet run --project Astresang.Rejeu -c Release -- <numéro du combat>
dotnet run --project Astresang.Rejeu -c Release -- --autotest
dotnet run --project Astresang.Rejeu -c Release -- --autotest-boss
dotnet run --project Astresang.Rejeu -c Release -- --autotest-quetes
dotnet run --project Astresang.Rejeu -c Release -- --autotest-donjons
dotnet run --project Astresang.Rejeu -c Release -- --autotest-salles
```

  Mode d'emploi : `docs/fight.md`. Le hasard d'un combat passe toujours par son dé (`fight.Dado` ou
  `FightHandler.ElDado()`, jamais `new Random()`) : c'est ce qui permet de rejouer un combat à
  l'identique avec sa graine.
- Le serveur lance aussi des contrôles de non-régression **à chaque démarrage**
  (`Astresang.Server/Guards/`).

### 3.4 Tests instables connus

Un test « instable » passe seul mais échoue parfois dans la suite complète (ordre, état partagé, temps).

Déjà corrigés (gardez ces réglages, ne les défaites pas) :

| Test | Correction |
|---|---|
| `RachatParJetonsTests`, `VentePnjTests` | dans la même collection xUnit `"PrixRachat"` (ne tournent plus en parallèle) |
| `CatalogueCommandesTests` (dans `Admin/ConsoleTests.cs`), `CommandesEnLotTests` | dans la collection `"Réglages du serveur"` |
| `ArriveesDesSoleilsJumeauxTests` | plus de `Parcours.Relire()` dans `ParcoursTests` et `HamrackVersBenTests` |
| `MagasinCombatsTests` | sans pool de connexions (d'autres tests vident les pools) |
| `AlterationsTests` | travaille sur un personnage à lui |
| `LoginThrottleTests.Nothing_is_booked_when_there_is_no_name` | ne regarde que ses propres clés |
| `BancRejeuTests`, `StockCoffreGuildeTests` (dans `CoffreGuilde/CoffreGuildeTests.cs`) | tournent seuls |

Encore vu une fois :

- `RoutesRangeesTests.Le_launcher_se_connecte_obtient_un_ticket_que_le_Zaap_accepte_une_fois_et_rend_le_compte`
  (`Launcher/RoutesRangeesTests.cs`) : `TimeoutException` en suite complète sur un poste chargé, vert
  seul (5 fois sur 5).

**Quoi faire** quand un test échoue dans la suite complète :

1. le relancer **seul** (`--filter`), pas toute la suite ;
2. vert seul → c'est un test instable : notez-le (nom, message, date) et corrigez **le test** (le mettre
   dans une `[Collection(...)]` avec les tests qui touchent le même état, lui donner ses propres
   données, enlever une attente trop courte) ; ne touchez pas au code du serveur pour ça ;
3. rouge seul → c'est un vrai échec : on n'intègre pas.

Ne lancez pas la suite complète en boucle pour « voir si ça passe » : quelques passages par étape au plus.

### 3.5 Tests Python des outils

```
cd outils\bot-testeur
python -m unittest discover -p "test_*.py"

cd tools
python -m unittest test_derive_npc_spawns test_faire_teleports_client

cd outils\carte-du-monde
python -m unittest test_catalogue
```

Aucun n'a besoin du jeu ni du serveur. `tools\faire_teleports_client.py` et
`outils\carte-du-monde\extraire.py` ont besoin de **UnityPy 1.25.4** pour tourner (pas pour leurs tests) :
`python -m pip install UnityPy==1.25.4`, de préférence dans un environnement virtuel.

---

## 4. Lancer en local

### 4.1 Premier démarrage du serveur

1. Publiez le serveur (§ 2.2) : `Astresang Server.exe` est à la racine du dépôt.
2. Lancez-le (double-clic, ou `"Astresang Server.exe"` depuis la racine). Il trouve ses données en
   remontant jusqu'au fichier `.astresang-root` (ne le déplacez pas).
3. Au premier démarrage il **crée les bases** dans `bases\` : `world.db` est extraite de
   `datos\world.zip`, `auth.db` (les comptes) est créée **vide**, puis il fait une copie de sauvegarde
   et ses migrations. Les autres bases (`reglages.db`, `combats.db`, `journaux.db`…) se créent au
   besoin. Détail : `docs/ARCHITECTURE.md` § 8.4. Les bases ne sont **jamais** dans git.
4. Il n'écoute que sur cette machine (`127.0.0.1`). Sans fichier `profil.json` à la racine, il est donc
   en profil **développement** (`Astresang.Server/Reglages/Profil.cs`).

Les ports par défaut :

| Service | Port |
|---|---|
| HAAPI (comptes, configuration du client) | 8888 |
| Zaap (jeton de jeu) | 15881 |
| Jeu (connexion puis jeu) | 5555 |
| Nœud de jeu | 5556 |
| Chat | 6337 |
| Terminal TLS | 7443 |
| API d'administration | 8889 |

Ils sont dans `Astresang.Core/Instancia.cs`. Un fichier `instancia.json` à la racine les décale tous
(`"desfase"`) : c'est ce qui permet plusieurs copies du serveur sur un même poste (§ 6.2).

### 4.2 Les comptes : à créer vous-même

Aucun compte n'est fourni, aucun mot de passe n'est écrit dans le code.

- Créez votre compte **depuis le launcher** (écran de création de compte ; il passe par le serveur).
- Pour lui donner le rôle d'administrateur (commandes `.teleport`, `.item`, `.level`…), **serveur
  arrêté** :

```
python -c "import sqlite3; c=sqlite3.connect('bases/auth.db'); c.execute(\"UPDATE Accounts SET Role=5 WHERE Login='<votre login>'\"); c.commit()"
```

  (5 = administrateur, voir `Astresang.Contract/Roles.cs`.) Ensuite, d'autres rôles se donnent depuis
  ce compte (`POST /api/rol`, `docs/live-character-admin.md` ; l'échelle des rôles : `docs/role.md`).
- ⚠️ `Astresang.Server/Managers/DatabaseManager.cs` promeut **deux logins fixes** en administrateur à
  chaque démarrage (lisez le long commentaire au-dessus de la requête). Sans danger tant que le serveur
  n'écoute que votre machine ; **à retirer avant d'ouvrir le serveur** à d'autres
  (`ASTRESANG_PUBLIC_BIND=1`, `docs/remote-server.md`).
- Les commandes du jeu (`.xxx` dans le chat) : `docs/commandes-astresang.md`.

### 4.3 Le launcher

1. Publiez le launcher (§ 2.2) : `Astresang Launcher.exe` à la racine du dépôt.
2. Lancez-le : il démarre `Astresang Server.exe` posé à côté s'il ne tourne pas, cherche le client,
   règle MelonLoader (`Loader.cfg`) et installe le mod, puis lance `Dofus.exe` (un par compte, 8 au plus).
3. Connectez-vous avec le compte créé, choisissez le serveur, jouez.

Passez **toujours par le launcher** pour jouer : lancer `Dofus.exe` seul ne donne ni jeton ni ticket.
Documents : `docs/launcher.md` (ancienne interface, fonctionnement toujours valable),
`docs/api-launcher.md`, `docs/client-graphics.md`.

### 4.4 Le client avec le mod

- Le mod (`Mods\Astresang.dll`) redirige le client vers `http://127.0.0.1:8888` (le serveur local) au
  lieu des services d'Ankama. Compilez-le une fois (§ 2.3) ; le launcher le dépose aussi.
- Le journal de MelonLoader (`Cliente 3.6.10.11\MelonLoader\Latest.log`) liste les patchs posés ou
  ratés (lignes `[Astresang] …`). Le journal d'Unity, `Player.log`, montre les erreurs du jeu que le
  serveur ne voit pas : regardez-le après chaque essai en jeu.
- Prévoyez environ 2 Go de mémoire par copie du jeu ouverte.

### 4.5 Le monde de test (`outils\mondes`)

Un **second monde**, lancé à côté du monde normal, depuis le même dossier : ports + 50, ses propres
bases dans `bases\monde-test\`, mais les **mêmes comptes** (`auth.db` partagée).

```
python outils\mondes\monde-test.py preparer
python outils\mondes\monde-test.py preparer --personnages-de <pseudo>
outils\mondes\lancer-monde-test.cmd
python outils\mondes\monde-test.py etat
```

- `preparer` écrit `instancia-monde-test.json` et copie `world.db` dans `bases\monde-test\` (jamais
  par-dessus une base qui existe). `--personnages-de` passe les personnages d'un compte sur le monde de
  test (dans la copie seulement). `--allumer` (serveur normal arrêté) le montre au staff dans les
  réglages du monde normal.
- `lancer-monde-test.cmd` lance `Astresang Server.exe` avec `ASTRESANG_INSTANCIA=instancia-monde-test.json`.
- Détail : `docs/deux-mondes.md`.

---

## 5. Le bot testeur (`outils\bot-testeur`)

Le bot **joue à la place d'un testeur** : il se connecte, passe des portes, récolte, se bat, fait un
donjon, parle aux PNJ, suit un trajet… et laisse un rapport. Il est en Python 3.14, bibliothèque
standard seulement (rien à installer). Son mode d'emploi complet est dans
`outils\bot-testeur\LISEZ-MOI.md` (long : lisez la section « Démarrer », puis seulement la section utile,
`findstr /b "## " outils\bot-testeur\LISEZ-MOI.md` en donne la liste).

### 5.1 Le principe : un atelier, jamais les vraies bases

- Le bot joue contre **une copie du serveur** : un **atelier** (une copie de travail du dépôt, compilée,
  avec **sa propre copie des bases** dans `bases\` et son `instancia.json`). Comment en faire un : § 6.2.
- Il **refuse** les vraies bases (celles de la racine du dépôt) : il y écrit (compte d'essai, rôle,
  métiers, objets…), donc jamais sur elles.
- Le chemin d'un atelier doit contenir `\ateliers\` (réglage `ateliers` de `gestes_lanceur.json` et
  `gestes_preparer.json`) : rangez vos ateliers dans un dossier `ateliers\`.
- Il crée lui-même son compte d'essai « Testeur » **dans la copie** (mot de passe tiré au hasard, jamais
  écrit) et lui donne le rôle d'administrateur dans la copie.
- **Il ne démarre jamais le serveur** : lancez d'abord `Astresang Server.exe` de l'atelier.
- Deux moteurs :
  - **avec le jeu** : le bot est un proxy entre le vrai client et le serveur ; il lance `Dofus.exe` de
    la copie du client posée à côté de l'atelier (`Cliente 3.6.10.11`, ou `--client <dossier>`) et
    glisse ses gestes comme si le joueur avait cliqué. Il ne prend jamais la souris ;
  - **sans le jeu** (`--sans-client`) : le bot parle lui-même au serveur, comme le ferait le client.
    Deux fois plus rapide ou plus, pas de fenêtre : c'est le mode pour la **masse** des cas.
- Le jeu ouvre des fenêtres et du son. Sur le poste d'origine, tout tournait dans **un bureau séparé,
  non fourni** (une session Windows à part). Une machine virtuelle, une seconde session Windows ou un
  second PC font l'affaire.

### 5.2 Les fiches de cas

- Une **fiche** par catégorie du jeu : `outils\bot-testeur\cas\<catégorie>.json` (environ 150 fiches :
  portes, récolte, combats, donjons, banque, guilde, HDV…). Schéma : `outils\bot-testeur\cas\SCHEMA.md`.
- Chaque cas : `etant_donne` (personnage, carte, objets, métiers, quête) → `quand` (les gestes :
  `teleport`, `marche`, `porte`, `recolter`, `chat`…) → `alors` (les attendus : carte, case, objet,
  message, XP, quête, kamas, **ligne en base**, **ligne du journal du serveur**). Au moins un attendu est
  vérifié côté serveur. Un `id` de cas ne change jamais.
- Fabriquer une fiche depuis les données (puis la figer) et la contrôler sans jouer :

```
cd outils\bot-testeur
python cas\fabriquer.py portes --atelier <atelier>
python cas\verifier.py cas\portes.json
```

### 5.3 Lancer une campagne

```
cd outils\bot-testeur
lancer-bot.cmd <atelier> --sans-client
python ordre.py --bot <atelier> "campagne portes zone=95 n=20"
python ordre.py --bot <atelier> attendre
python ordre.py --bot <atelier> quitter
```

- `<atelier>` = le dossier de l'atelier (celui qui contient `instancia.json`). Sans `--sans-client`, le
  bot lance aussi le jeu.
- **Toujours `--bot <atelier>`** dans `ordre.py` : avec plusieurs bots, sans lui l'ordre peut partir
  au mauvais. **Un seul bot par atelier.**
- Options utiles de `campagne` : `zone=`, `carte=`, `ids=a,b`, `etiquette=`, `debut=`, `n=`,
  `echantillon=10 graine=<n>` (environ 10 % des cas, tirés avec une graine notée), `reprendre=1`
  (saute les cas déjà joués), `tous_modes=1`.
- `attendre` rend un **résumé de 20 lignes au plus** (`--json` pour tout).
- Autres ordres : `etat`, `chat <commande du jeu>`, `va <carte>`, `marche <case>`, `parler`,
  `repondre`, `stop`, `recharger` (relit réglages et scénarios sans relancer), et les anciens
  scénarios (`portes`, `recolte`, `groupes`, `donjon id=90`, `trajet fichier=<nom>`, `quete`, `sorts`,
  `duo`…). Deux bots ou un groupe de 4 : `--second`, `--allie c|d` (voir le LISEZ-MOI).
- Les réglages (chemins, délais, ports, commandes du jeu) sont dans `reglages.json`, les phrases dans
  `textes.json` : rien de cela n'est à changer dans le code.

### 5.4 Les verdicts et les rapports

| Verdict | Sens |
|---|---|
| ✅ `ok` | le cas passe |
| ❌ `ko` | **le serveur** a tort |
| 🤖 `bot` | limite du bot (geste inconnu, erreur Python du bot, combat perdu par son joueur simple) : ce n'est pas un bug du serveur |
| 👀 `a-voir` | à regarder par un humain (par exemple une erreur dans le journal du serveur) |

Les rapports sont dans `outils\bot-testeur\rapports\<date>-campagne-<catégorie>\` : `rapport.html`
(tableau filtrable par verdict), `resultats.json`, `resume.txt`, `bot.log` (ce que le bot a fait),
`trafic.log` (chaque message échangé), `serveur.log` (journal du serveur pendant la campagne). Les
journaux de séance sont dans `outils\bot-testeur\journaux\`. Ces deux dossiers ne vont pas dans git.

Lisez un ❌ de combat avec prudence : le joueur de combat du bot reste simple. Pour un combat, le
rapport donne la graine et la commande `Astresang Rejeu` qui le rejoue.

### 5.5 Quand une catégorie est-elle « finie » ?

1. ses tests serveur passent (`dotnet test`) ;
2. sa fiche de cas est entièrement ✅ en mode sans jeu ;
3. un échantillon (environ 10 % des cas, plus tous les ❌ corrigés) est ✅ **avec le vrai jeu**, sans
   erreur dans `Player.log`.

Jamais « finie » sur le seul mode sans jeu. Ce que seul un humain peut juger (ressenti, équilibre,
essai à plusieurs) se note à part (mode `humain` dans la fiche) et ne bloque pas l'étape.

---

## 6. La méthode de travail par étapes

Le principe : **on ne code jamais directement dans le dépôt principal**. Chaque étape a son atelier ; on
n'intègre dans `main` que ce qui compile, passe tous les tests et a sa preuve. Chaque intégration crée
une version numérotée (V1, V2…) à laquelle on peut revenir.

### 6.1 Une étape = une zone de code

- Chaque étape a un nom court (`<id>`, par exemple `D2-04-banque`) et annonce sa **zone** : les dossiers
  qu'elle va toucher (par exemple `Astresang.Server/Astresang/Banque`).
- Deux étapes en même temps **ne travaillent jamais sur la même zone** (deux zones se recoupent si un
  dossier contient l'autre). Dans le doute, l'une après l'autre.
- Préférez les **points de branchement** au cœur du code : un réglage = une classe `IDeclareReglages` ;
  un module de démarrage = une classe `IFournitModules` (ne touchez pas `Program.cs`) ; le combat
  s'écoute par `Handlers/FightEvents.cs` ; un contrôle anti-triche va dans `Securite/Controles/`.
  Détail : `docs/ARCHITECTURE.md` § 3 et § 9.

### 6.2 L'atelier d'une étape

1. **Une copie de travail git** sur une branche à elle, dans un dossier `ateliers\` (le bot l'exige) :

```
git worktree add -b etape/<id> ..\ateliers\<id>\Astresang main
```

2. **Copier les bases** du dépôt principal dans l'atelier (les bases ne sont pas dans git), par l'API de
   sauvegarde de SQLite (sûre même si le serveur tourne ; jamais un simple copier-coller d'une base
   ouverte, jamais le dossier `bases\backups\`) :

```
mkdir ..\ateliers\<id>\Astresang\bases
python -c "import sqlite3,sys; [sqlite3.connect(f'file:bases/{n}?mode=ro',uri=True).backup(sqlite3.connect(f'{sys.argv[1]}/bases/{n}')) for n in ('auth.db','world.db','paquetes.db')]" ..\ateliers\<id>\Astresang
```

3. **`instancia.json`** à la racine de l'atelier (jamais enregistré dans git), pour décaler tous ses
   ports et ne pas gêner le serveur principal ni les autres ateliers :

```json
{ "nombre": "<id>", "desfase": 1200 }
```

   `nombre` : lettres sans accent, chiffres, `-` et `_` (40 au plus). `desfase` : un multiple de 100
   libre, entre 1000 et 10000, **différent pour chaque atelier**. Le bot ajoute ses propres ports
   (+5, +35) et ceux d'un second bot ou d'alliés (+50, +100, +150) : laissez 200 d'écart entre deux
   ateliers si vous jouez à plusieurs bots.

4. **Compiler et publier dans l'atelier** (le mod sans toucher au vrai client) :

```
cd ..\ateliers\<id>\Astresang
outils\doucement.cmd dotnet build Astresang.sln -c Release -m:6 -p:DofusClientDir="<client>" -p:SkipModDeploy=true
outils\doucement.cmd dotnet publish Astresang.Server -c Release -m:6 -p:SkipTests=true
outils\doucement.cmd dotnet publish Astresang.Launcher -c Release -m:6
```

5. **Pour un essai en jeu** : une **copie du client** à côté de l'atelier
   (`..\ateliers\<id>\Cliente 3.6.10.11`, avec son `dotnet\` et le réglage `hostfxr_path_override` qui
   pointe sur **sa** copie), puis le mod compilé dedans :

```
dotnet build AstresangFix -c Release -p:DofusClientDir="..\Cliente 3.6.10.11"
```

   Lancez ensuite **le launcher de l'atelier**. Le premier démarrage d'une copie du client peut prendre
   plusieurs minutes.

Une étape qui ne touche pas au code (documents, `outils\`) n'a pas besoin d'atelier.

### 6.3 La preuve

Avant d'intégrer, l'étape doit montrer :

- **les tests** : un test xUnit par règle changée (dans le dossier de `Astresang.Tests` qui correspond),
  puis **la suite complète** verte une fois (§ 3.2) ;
- **le bot** : une campagne de la ou des catégories touchées dans l'atelier (§ 5), sans ❌ nouveau ;
  et l'échantillon avec le vrai jeu si la catégorie doit être déclarée finie (§ 5.5) ;
- pour ce qui se voit à l'écran : une capture ou une vidéo de l'essai en jeu, et un `Player.log` propre.

Vérifiez d'abord par les journaux du serveur et la base (`outils\lecture\`, § 7), l'écran seulement pour
ce qui se voit.

### 6.4 Intégrer dans `main`

1. Dans l'atelier : tout enregistrer (`git commit`), se remettre à jour sur `main`
   (`git rebase main` ; un conflit se règle **dans l'atelier**), recompiler, **toute** la suite de tests,
   essai.
2. Dans le dépôt principal, **serveur arrêté et jeu fermé** :

```
git merge --ff-only etape/<id>
outils\integration\integrer.cmd <id>
outils\integration\integrer.cmd <id> mod
```

   `--ff-only` refuse si `main` a bougé entre-temps : revenez alors à l'étape 1. `integrer.cmd` compile
   la solution, publie le serveur et le launcher à la racine, et avec `mod` recompile le mod et le dépose
   dans le vrai client (cherché à côté du dépôt, ou dans la variable `ASTRESANG_CLIENT`). Ses journaux :
   `outils\integration\integ-*-<id>.log`. Il saute les tests à la publication : ils ont été passés à
   l'étape 1.
3. **Nouvelle version** :

```
outils\versions\versions nouvelle -m "ce qui a changé"
```

   Elle garde le code (étiquette `Vn`), les bases, `datos\world.zip`, les programmes compilés et le mod
   (mode d'emploi : `outils\versions\LISEZ-MOI.md`). Une étape qui **crée une nouvelle base** l'ajoute
   d'abord à `outils\versions\bases.json`. Revenir en arrière : `outils\versions\versions retour V12`
   (et `versions annuler` défait le retour).
4. L'atelier : ne le supprimez pas tout de suite. Rangez-le à part (`git worktree move` vers un dossier
   de choses à supprimer plus tard) ; la branche `etape/<id>` reste.

Si quelque chose casse pendant l'étape, `main` n'a pas été touché.

### 6.5 Les patchs du client

- **Un patch = un fichier** `AstresangFix\Astresang\<Sujet>.cs`, avec en tête ce qu'il change et la
  ligne `[Astresang] <Sujet> : …` qu'il écrit dans le journal du jeu.
- `AstresangFix\Class1.cs` reste le code d'origine : un appel d'une ligne au plus.
- Un patch sur une méthode qui peut manquer se pose dans un `try` : un `[HarmonyPatch]` sur une cible
  absente fait planter **tout** le mod. `Astresang\Commun\RegistrePatchs.cs` liste les patchs posés ou
  ratés au démarrage.
- Les textes du client se prennent **par leur clé** (`LocalizedStringUtilities.GetLocalized`), jamais
  par leur valeur.

### 6.6 Bonnes habitudes

- Les réglages, textes et identifiants vont dans des fichiers JSON (`datos\`, `content\`, réglages du
  serveur), pas dans le code.
- Un secret ne s'écrit jamais dans un fichier du projet ni dans une base : le serveur les lit par
  `Astresang.Server/Securite/Secrets.cs` (coffre de Windows sur un poste de développement, fichier
  protégé sur un serveur).
- Long essai (campagne de plusieurs heures) : lancez-le par `outils\lecture\surveille.py` (§ 7) pour
  savoir tout de suite s'il plante ou se tait.
- Ce qui reste à faire et les limites connues : `docs/AVANCEMENT.md`, `docs/BUGS-ET-LIMITES.md` ; les
  décisions de jeu : `docs/DECISIONS.md`.

---

## 7. Les autres outils de `outils\`

| Outil | En une ligne |
|---|---|
| `doucement.cmd` | lance une commande en priorité basse, sur une partie des cœurs (§ 2.4). |
| `integration\integrer.cmd` | compile et publie à la racine après un `git merge --ff-only` (§ 6.4). |
| `versions\` | versions V1, V2… : `liste`, `nouvelle`, `retour`, `annuler`, `verifier`, `place` (§ 6.4). |
| `mondes\` | prépare et lance le monde de test à côté du monde normal (§ 4.5). |
| `lecture\lire_actions.py` | résume ce que le serveur ne sait pas faire (table `ActionsNonGerees` de `paquetes.db`). |
| `lecture\lire_combat.py` | relit un combat coup par coup depuis `combats.db` (`<n°>`, `--personnage`, `--json`). |
| `lecture\lire_journal.py` | résume le journal du client écrit par le mod `AstresangJournal` (sessions, erreurs, gels). |
| `lecture\surveille.py` | lance un long essai et s'arrête dès qu'il plante ou se tait (`--sortie`, `--silence`). |
| `bot-testeur\` | le bot testeur (§ 5). |
| `zero-ankama\` | relève tout ce que le jeu envoie hors du poste (`surveiller.ps1`, administrateur) et le coupe dans les fichiers d'un client (`couper_client.py --verifier`, `--sauvegarde`). Le vrai garde est dans le mod (`AstresangFix\Astresang\ZeroAnkama.cs`). |
| `carte-du-monde\` | extrait du client les images de la carte du monde et leur calage (UnityPy). |
| `rea\` | passage vers l'outil de rétro-ingénierie REA (non fourni) quand le disque n'est pas en NTFS. |

Et dans `tools\` : `derive_npc_spawns.py` (ajoute à `datos\npc_spawns_derived.json` les donneurs de
quête qui manquent, sans toucher aux lignes existantes) et `faire_teleports_client.py` (extrait du client
les passages entre cartes, avec UnityPy), chacun avec ses tests.

Les scripts de lecture acceptent `--base <atelier>\bases\<base>.db` pour lire les bases d'un atelier.
Certains nomment sorts et objets avec une base de référence externe « quand elle est là » : elle n'est
pas fournie, ils marchent sans (identifiants seuls).

---

## 8. Ce qui n'est pas fourni, et comment s'en passer

| Absent | Comment s'en passer |
|---|---|
| **Le client du jeu** (propriété d'Ankama) | Se procurer soi-même la 3.6.10.11 et la poser à côté du dépôt (§ 1.2). Sans client : serveur, tests, bot **sans jeu** marchent quand même ; seul le mod ne compile pas (`AstresangJournal` compile son noyau). |
| **MelonLoader** et **.NET 6** | Les télécharger (§ 1.3). |
| **REA** (rétro-ingénierie) | Optionnel. Pour lire le client : `Astresang.Reversing`, `Astresang.ProtocolBuilder` (régénère `Op.cs` et le `.proto`), ou un désassembleur libre (Ghidra, Cpp2IL). Voir `docs/desofuscacion.md`. |
| **Comptes, bases de joueurs** | Créés au premier démarrage ; comptes à créer depuis le launcher (§ 4.2). Le bot crée les siens dans sa copie. |
| **Secrets** (clés de service, clés de signature des mises à jour, mots de passe d'envoi d'e-mails…) | À créer vous-même ; le serveur dit au démarrage ce qui manque. Sans eux, en développement local, les fonctions qui en dépendent (e-mails, site, Discord, publication signée) restent coupées. Les routes du site et du panel demandent la clé de service (pour le bot : variable `ASTRESANG_CLE_SERVICE`). Voir `Astresang.Server/Securite/Secrets.cs` et `docs/api-admin.md`. |
| **Le site et le panel**, **les bots Discord** | Dépôts à part, non fournis. Le serveur expose leurs API (`docs/api-comptes.md`, `docs/api-admin.md`, `docs/api-personnages.md`) : on peut écrire son propre site, ou s'en passer (le jeu marche sans). |
| **Les notes de travail des étapes** (bilans, essais, preuves, captures) | Non fournies. Leur résumé est dans `docs\` (`HISTORIQUE.md`, `AVANCEMENT.md`, `DECISIONS.md`, documents par sujet) et dans les commentaires du code (les numéros `D1b-123`… y renvoient). Les chemins « `developpement\…` » ou « `<notes>\…` » cités dans les LISEZ-MOI ne sont pas dans le dépôt. |
| **Le bureau séparé** (session Windows à part où tournaient serveur, jeu et bot) | Non fourni : machine virtuelle, seconde session Windows ou second PC. Le mode sans jeu du bot n'en a pas besoin. |
| **Les crochets git** qui contrôlaient les messages et les fichiers enregistrés (`outils\anonymat`) | Non fournis ; `outils\versions` s'en passe (le contrôle est simplement sauté). Relisez vous-même ce que vous enregistrez : aucun secret, aucun binaire, aucune base. |
| **Le dump des données du client** (`dofus3_data\`), les captures réseau | Non fournis ; `datos\` contient ce qui en a été tiré (origine : `docs/data.md`). |
