# Account roles

Astresang now uses the complete Giny-compatible role scale from **1 to 5**. The numeric role is stored
in `Accounts.Role`, and higher roles inherit the permissions of every lower role.

| Value | Constant | Meaning |
|---:|---|---|
| 1 | `Roles.Jugador` | Normal player; also the default for a newly created account. |
| 2 | `Roles.Moderador` | Moderator; chat moderation and world movement for player support. |
| 3 | `Roles.GameMasterPadawan` | Game Master Padawan; first support and event tools. |
| 4 | `Roles.GameMaster` | Game Master; character-affecting tools such as level, kamas or appearance. |
| 5 | `Roles.Administrador` | Administrator; server administration and commands reserved to the highest role. |

Authorization is cumulative and is checked as `accountRole >= requiredRole`. The authoritative
check always runs on the server, against the database, on every command.

Hiding or showing an administration control in the launcher or client is only a convenience and is
**not** a security boundary. Concretely: the launcher passes the account role to the client through
the `ASTRESANG_ACCOUNT_ROLE` environment variable, and AstresangFix reads it to decide whether to show item
ids and the unfiltered catalogue. Anyone starting `Dofus.exe` by hand can set that variable to 5.
That is acceptable precisely because it governs nothing but display — no client-side value is ever
trusted for a decision the server makes.

## Why the former 1-to-4 scale was wrong

The former Astresang definition omitted `GameMasterPadawan`. It therefore used:

```text
1 Player, 2 Moderator, 3 Game Master, 4 Administrator
```

Giny and the Dofus account-right criteria use five distinct levels:

```text
1 Player, 2 Moderator, 3 Game Master Padawan, 4 Game Master, 5 Administrator
```

Stopping at 4 did more than rename a value. It made Astresang's role 4 mean administrator while the
same numeric value in Giny-aware data or conditions means Game Master. Conditions that correctly
required role 5 could consequently reject a Astresang administrator, while code treating role 4 as an
administrator could grant administrative access to a real Game Master. The missing intermediate
role also made direct comparisons with Giny configuration unreliable.

## Correction and database migration

`Roles.cs` now defines all five values. Game Master moved from 3 to 4, Administrator moved from 4
to 5, and role 3 is reserved for Game Master Padawan. Both moved values are migrated; see below.

Existing databases require special handling because the renumbering changes what **two** values
mean, not one. Their old role 4 rows represented administrators, and their old role 3 rows
represented Game Masters. At server startup, migration `roles-giny-1-to-5` moves both, exactly
once, and records completion in `AstresangMigrations`:

```sql
UPDATE Accounts SET Role = 5 WHERE Role = 4;   -- administrators stay administrators
UPDATE Accounts SET Role = 4 WHERE Role = 3;   -- game masters stay game masters
```

**The order matters.** Running `3 -> 4` first would feed those rows straight into `4 -> 5` and
promote every existing Game Master to Administrator. The 4s move up before the 3s do.

Migrating only `4 -> 5` would be worse than doing nothing: every existing Game Master would keep
the value 3, which now means Game Master Padawan, and would silently lose `.kamas`, `.level`,
`.size` and `.shop` with no error and no log line.

The one-time marker is equally essential. Repeating `UPDATE Accounts SET Role = 5 WHERE Role = 4`
at every startup would incorrectly promote every Game Master created after the correction. Once
the migration has run, role 4 remains available for its correct meaning.

Configured server-owner accounts are also promoted through the `Roles.Administrador` constant,
not a literal number. This keeps that rule synchronized with the central role definition.

## Current command thresholds

The chat-command permission table currently assigns:

- role 2: `.teleport`;
- role 4: `.kamas`, `.level`, `.size`, `.shop`;
- role 4: `.oficio` and `.oficios` too (one job, or every job, at a level);
- role 5: `.relative`, `.item`, `.itemset`, `.receta`, forgegod mode under its three names, `.forjadios`,
  `.forgegod` and `.forgedieu`, and the dream skip under its four, `.sueno`, `.sueño`, `.dream` and
  `.reve`, these two written into the table explicitly rather than left to the default.

`.relative` explicitly requires Administrator. `.item`, `.itemset` and `.receta` use the handler's secure
default: every registered command absent from the permission table requires Administrator.

The control API also uses these shared constants, and database role updates are clamped to the
valid range 1 through 5.

## Implementation references

- Role values, names and cumulative comparison: `Astresang.Contract/Roles.cs`
- One-time migration and account-role persistence: `Astresang.Server/DatabaseManager.cs`
- Chat-command requirements: `Astresang.Server/Handlers/CommandHandler.cs`
- Server control API requirements: `Astresang.Server/Network/ControlApi.cs`
- Launcher-side administrator display check: `Astresang.Launcher/LauncherService.cs`

## Fondateur, rôles du staff et ancien rôle de jeu (étape D1b-224)

Le rôle de jeu 1 à 5 (`Accounts.Role`) n'ouvre plus rien au panel par lui-même. Trois questions, trois fonctions de
`Astresang.Server/Admin/Droits/Autorisations.cs`, et aucune autre règle « `Role >= 5` » dans le serveur :

- **Qui est le fondateur ?** `Autorisations.EstFondateur(compte)` : le seul compte désigné par le réglage
  `journal_staff.compte_fondateur`. Lui seul a les droits « Fondateur seul » de la matrice (réglages du serveur, base,
  sauvegardes, invasions rares, Émissaire) ; ni un rôle staff, ni une exception, ni le bot de test ne les donnent
  (`Autorisations.ReserveAuFondateur`). Le panel refuse aussi de les cocher pour un rôle ou de les accorder en exception.
- **Qu'a le droit de faire ce compte ?** `Autorisations.A(compte, droit)` : le rôle staff (`RoleStaff`, cases de
  `RoleDroits`) et ses exceptions ; un compte sans rôle staff prend le rôle de départ de son ancien niveau
  (`MatriceDepart.DuNiveau` : 5 → Administrateur). Panel (API admin), launcher (`ConDerecho`) et commandes du jeu
  (`CommandHandler.PuedeAsync`) passent tous par elle.
- **Quel niveau 1 à 5 ?** `Autorisations.Niveau(compte)` : celui du rôle staff s'il en a un, sinon l'ancien rôle de
  jeu ; le fondateur est au plus haut. C'est ce que lisent le launcher et le mod (affichage seulement) et la création
  libre de personnages (`personnages.creation_libre_niveau`).

Le bot de test (compte de test de niveau 5, en développement, `droits.test_tout_permis`) passe toujours sans deuxième
validation, mais n'a plus que les droits de son rôle : c'était lui qui ouvrait tout au panel (relevé D1b-220, P2).
Le fondateur, lui, valide seul une action à double validation (DV.177) ; les autres gardent la double validation.

Ce qui reste au rôle de jeu, voulu : les seuils `AlMenos(Role, Moderador)` de `Comptes/ServiceComptes*.cs` (2FA
obligatoire et session courte pour tout compte du staff, monocompte) : ils protègent, ils n'ouvrent rien. Le
`ASTRESANG_ACCOUNT_ROLE` du mod reste un affichage.

Un compte supprimé perd son rôle staff, son ancien rôle de jeu et ses exceptions (`MagasinFiches.Effacer`) ; au
démarrage, `RetirerRolesDesSupprimes` les retire aussi aux comptes supprimés avant (relevé D1b-220, P3).
