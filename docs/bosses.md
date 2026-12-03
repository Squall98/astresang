# Monster and boss mechanics

How the fight engine runs what the monsters' spells say — a boss's invulnerability and what lifts
it, the glyph that kills whoever stands in line, the confusion that turns a player's aim. None of it
is written per boss: it is the monsters' own spell data, the same rows the class spells are made of,
run by the one effect engine (`EffectEngine`, `FightHandler`).

Sources: the client's data in `bases/world.db` (`SpellLevels.EffectsJson`, `StatesCriterion`,
`MonsterTemplates`), the client's own texts in `Translations`, the captures, and the
dofuspourlesnoobs guide for what each boss is meant to do. Where a reading is inferred and not
measured, it says so below.

## The behaviour spell

Every monster grade names a `startingSpellId` — a `SpellLevels.Id`, its **behaviour spell**. 157 of
the 209 bosses have one; it is where a boss keeps what makes him one. Conde Kontatrás's Carrillón
(3642) makes him invulnerable for the whole fight, lays the time glyph at each of his turn starts,
confuses every player at theirs and alternates his odd and even turns.

It is cast when the fight begins (and when a monster joins one: a dream wave, a monster's summon),
announced like any cast. It is not an attitude: its triggered rows are **armed** (below), for good.

## Armed rows

A monster spell's row that waits on a trigger (`triggers` other than `I`) is armed at the cast on
**every fighter its mask and zone name**, and goes off on that fighter alone when the trigger happens
to him — the model of the game's own triggered buffs. The guide on Klim puts it plainly:
Carcassetagne "is applied to Klime and every monster: at the start of each of THEIR turns". Its
conditions (states, life, the attacker `O`, the telefragged `T`…) are read when it goes off; its
side, kind and zone when it is armed. A row's `delay` holds the trigger back ("not before turn 3"),
it does not delay what the row does. Rows armed by the behaviour spell with no duration last the
whole fight; others their duration, or to the next round.

The class spells keep the hooks their captures measured. The line is drawn at the spell:
`PlayerSpells` is every class spell and everything it chains, lays or summons; the rest are the
monsters'. So no class capture changes.

## Triggers

Fired now: `I`, `TB`, `TE`, `X` (death, with the killer as `O`), `DBE`, `DM`, `DR`, `D`, `DN DE DF DW
DA` (damage by element), `DBA` (by an ally), `DCAC` (a **weapon's** blow, at any range: D1a-69, below), `DI` (by a summon), `CDN CDE CDF CDW CDA`
and `CDM` (the bearer deals damage), `CDCAC` (the bearer deals a weapon's blow, D1a-69), `H` / `CH` (healed / heals), `EON<n>` / `EOFF<n>` (a state goes on
/ comes off, including by expiry and by its caster's death), `P` (pushed), `TP` (teleported), `M`
(moved), `PD` (collision, pushed), `PPD` (somebody pushed into him), `PMD` (pushed into a fighter), `APA` / `MPA` (AP / MP
lost), `TR<spell>` (a life threshold reached), `EK:<mask>` (someone the mask names died),
`EC:<op><n>:<mask>` (the count of what the mask names came true), `CCMPARR`, `Y`, `CI`, `MS`, `R`,
`CMPARR`, `DCCBE`, `DCCBA` (D1a-18), `CC` (the bearer's cast comes out critical, spell or weapon, once a cast, after it: D1b-233s), `DTB`, `DTE` (a poison's blow at a turn's start or end: a row that
also lists `D` goes off once for it), `DIS` (a 132 took something from the bearer), `EACT<n>` (state
`n` becomes effective: put, or a 952 holding it off ending), and `CT` / `T` (the bearer tackles / is
tackled, only with the setting `combat.tacle` on), `DS` (a spell's blow, not the weapon's, a poison's, a
glyph's nor a push's: the client's text of a 220 under `DS`, "dommages de sorts subis"), `DV` (a life
steal's blow, 82 and 91 to 95, fired beside `D`; **inferred** from the rows that list it beside `D`, `DG`,
`DT`, `DTB`, `DTE`) (D1a-68). `DS`, `DV` and `DI` are also conditions for the rows read on a blow (265,
105, 1163, 220 under them: Glotonería's cut on spells, Protección Remendada's on summons).

**A row goes off once a blow** (D1a-68): a blow fires several kinds -- `D`, its element, `DBA`, `DCAC`,
`DI`, `DS`, `DV` -- and an armed row that lists two of them went off once per kind (8 rows before, 97 once
`DS`/`DV` fire). The blow keeps the set of (bearer, spell, row) gone off; a nested blow has its own. The
attitudes (Dofus, trophies) are not under it.

A row does not set itself off: while a row armed on a fighter is going off, that row is ignored on him (spell
3617, a blow under `DM`, armed on its target, was its own trigger). And a safety screw, `TopeDeCadena` (50): chains of
triggers and of glyphs stop there, because a stack overflow cannot be caught and stops the whole server (D1a-29b).

The rows that follow a push, a pull or a swap still go to the fighter aimed at, wherever he went: a spell's targets
are the ones it found at the cast (the game's rule, per its forum). What is laid on the ground stays on the aimed cell.
**Not done**: the same for the other fighters of a zone (spell 21565: a leap, then a push and a blow in a cross).

Tackle (`combat.tacle`, **on by default**, D1a-26): leaving a cell next to enemies keeps `(dodge + 2) /
(2 × (tackle + 2))` per enemy of the AP and MP in hand; nothing kept in MP and the fighter stays.
D1a-68, from Ankama's devblog "tacle déterministe": the points **lost** are rounded to the nearest, half
up (a total tackle from `MP × (dodge + 2) − 2`: 70 against 6 MP and 10 dodge); each enemy's share is
capped at 1 before the product (`combat.tacle_plafond_par_tacleur`, on: a weak enemy does not help to
get away from a strong one); the invisible neither tackle nor are tackled. A walk pays again at every cell it leaves next to an enemy and goes on (D1b-131, the client's preview
`fiw.bfoa`; `combat.tacle_chemin_continue`, off: it stops at the first cell that would tackle him); the cap is the
client's own (`fjc.bfpz`). The monsters' AI still plans no step past a cell that tackles. Monsters tackle and dodge
with a tenth of their agility; the templates without the value-128 bit of `m_flags` do not tackle
(bombs, totems, trees); the states `cantTackle` / `cantBeTackled` count. The wire is **not measured**:
`jwe` f14 = 104 with f11 { repeated tacklers }, then 101 / 127 and the sheets.

**`D`, `DG`, `DT` (D1a-59).** The data lists the kinds of damage one by one (`D|DTB|DTE`, `D|PD|DTB|DTE`,
`D|DG|DT|DTB|DTE|DV`…; 15 rows wait on `DT` alone, 8 on `DG` alone), so `D` is the blow of a spell or a
weapon (reactions and splashes included). A poison's blow fires its `DTB`/`DTE` and no longer `D`; a
glyph's fires `DG`, a trap's (a glyph spent when stepped on) `DT`; a collision stays `PD`
(`Managers\DisparadoresDelGolpe.cs`). `combat.d_tous_les_degats` (off) gives back the old reading, `D` on
every blow. Census of the rows: `developpement\D1a-59-…\essais\declencheurs-D.txt`.

**Flat vitality rows (125 / 153 on characteristic 11, D1a-59).** Going on, the maximum and the life of
the moment move by the points; coming off, both move back, never below 1 — as on the official server. And
they come off whichever way: end of the duration, death of whoever put them, dispel, 406, leaving an
aura, end of a wait (`Managers\VidaDeLosEmbrujos.cs`; journal `pierde la vitalidad`).

A hit on an **invulnerable** fighter still fires `D`, its element, `DM`/`DR` — Kontatrás is
invulnerable all fight and it is being hit that lifts it. Not `DBE`, which the Influencia capture
shows untouched.

Not fired yet: `VE`, `MA`, `SREF`, `CDS`, `CC`, `CDBE`, `XDM`, `LPU`.

The reading of `PMD` follows Obsidiantre's Obligation (673). It arms the reaction on the fighters
around him. A pushed fighter triggers it on impact with a fighter and casts 676 from his own cell.
Klim keeps `PPD` on himself and reacts as the fighter struck by the collision.

**`DCAC` is the weapon** (D1a-69), no longer "a blow from next door": the client's text of Torpeza de
Arma (24030), whose 1017 waits on `DCAC`, says "si el lanzador sufre daños de arma", while Ladrido and
Picota, "si sufre daños en cuerpo a cuerpo", wait on `DM`. Merkator's 4009 and Thor Pestruz's 4367 each
hold one row under `DM` and another under `DCAC`: read as melee, a spell in contact fired both. A blow is
the weapon's when it carries no spell and is struck directly. Setting `combat.dcac_arme` (off: the old
melee reading). **`DV`** is confirmed by the rows of "every kind of damage taken" (Ataraxia, Tasación,
Prismantelación: `D|DTE|DTB|DV|PD`): the life steal is the one kind those lists name beside the blow,
the poisons and the push.

**A 1061 share is split before the blow lands** (D1a-69), mortal or not, whenever `D` goes off on that
blow: the bearer takes his share and nothing comes back to him (before, a blow that did not kill landed
whole and the `D` gave him back all but his share as a heal, setting off `H`).

**Summons** (D1a-69, `Managers\Summons.cs`): a summon gets its grade's characteristics (strength,
intelligence, chance, agility, wisdom, dodge; nothing gave them before) and its `bonusCharacteristics`
(the characteristics, the damage of each element, the resistances, tackle and dodge). Since D1b-131 a bonus of a
**character's** summon is a percent of that same characteristic of his, buffs of the moment included, and stands in
for the grade's value: read in the client 3.6.10.11 (`hak.bncg`, the preview of a summon), it replaces D1a-69's scale
for everything but the life. The life keeps its measured scale, (level + 10) / 20, which is that same percent of his
characteristic 0 (5 x level + 50). A monster, or a summon, that summons keeps D1a-69's scale, resistances left out:
**not proven** either way. Setting `combat.invocations_bonus_niveau`.

## Effects

Besides everything the classes use:

| Effect | What it does |
|---|---|
| 952 | Switches a state off while its row lives — how 15 bosses lose their invulnerability |
| 793, 1018, 1019 | Sub-casts: the candidate casts (793); the trigger's source casts at the candidate (1018) or at itself (1019) |
| delayed sub-casts, 950, 951 | wait their delay and happen when their round comes |
| 1099, 784, 1100, 1104-1106, 1101 | Teleports; onto an occupied cell they **swap** (telefrag), unless one is Indesplazable |
| 2872 | Life threshold: the blow stops at #1 % of the maximum and fires `TR<spell>` |
| 780, 1034, 147 | The last ally to fall comes back as the caster's summon, Zombi (state 74) |
| 402, 1165 | End-of-turn glyph; glyph |
| 2018 | Dispels the caster's glyphs (of the named spell) |
| 2023, 1026 | Sets the caster's runes / glyphs off now |
| 132 | Dispels every dispellable row |
| 140 | The bearer's next turn is lost |
| 1021, 1022, 1023 | Forced push, pull, swap: the Indesplazable too |
| 1036, 1045 | A spell's cooldown cut / set |
| 275-279, 85-89 | Damage: % of the caster's missing / current life |
| 1063-1066 | Fixed damage |
| 1067-1071 | Damage: % of the target's life |
| 1123-1128 | Damage: % of the blow that set it off |
| 284-291 | A named spell's heals, AP cost, cooldown, critical, line, line of sight, casts per turn, per target (`Buff.SpellAspect`), read when it is cast. No cap stays no cap; a paid spell never costs under 1 |
| 1024 | Illusions: the caster jumps to the aimed cell, N copies at random within 3 cells of it (Bunshin). A copy goes at its first blow, all of them when he is hit, and at his turn start. A monster's go out as summons (`BuildSummon`), the 1097 block being measured on a person only |
| 1189 | The caster's double: his template and grade, his maximum life, none of his behaviour spell. The rest is the spell's: "U" rows on it (31091: half its life, a blast after 2 turns) |
| 2184 | Follows the caster, no MP, up to the row's number of cells, around what stands in the way. Announced as a jump: the wire of a walk outside one's turn is not measured |
| 2188 | Behaviour changed: the number is kept on the fighter (`Comportamiento`) and **read by nothing**. Values 1 to 6, no text anywhere saying what they mean |
| 2192 | Nothing: no text, last effect priority, first number 0 to 91350, second always 100. **Inferred** as a visual mark |
| 2844, 2845 | ±% vitality on a monster's spell moves the maximum, as 1033 and 1078 do |
| 1048 | -N% of the life left. With a duration, the row gives back what really went when it falls (Pinsecte, "pour 1 tour") |
| 1131-1140 | Damage: #2 per #1 AP / MP the target spent |

Glyphs laid by spells are shown to the client with the format measured on the classes' glyphs, in
the colour their row carries (Kontatrás's is 0, black); they last their caster's turns and go when he
dies. A monster's aura (1091) gives while one stands in it: leaving it takes its spell's rows away.

## Masks

`T` — telefragged by this spell ("se generan cuando dos entidades intercambian posiciones debido a
los efectos de teletransportación de un hechizo", the Xelor's sheet). `W` — a teleport of this spell
found no cell to land on: **inferred**, the reading that makes the guide true on Kontatrás ("if a
required symmetric cell does not exist, the fight ends with all characters dead"). `U` — the fighter
this cast summoned or revived, applied once it is on the board. `H` — enemy characters, as `L`.
The kind letters `m`/`M` do not include the caster.

## Other rules

- A spell level's `StatesCriterion` (`HS=56`, `HS!56`, `&`, `|`, brackets) is honoured by the monsters.
- A monster's spell runs its rows in the order they are written, blows included: "952, then the
  blow, then 406" lands its blow on a boss made vulnerable by the 952.
- Monsters respect their spells' initial cooldowns and "needs a free cell", and cast their mechanics
  spells (states, glyphs, teleports) once a turn.
- A monster's summons play their own turns.
- When a monster dies, the rows it put on others and the rows it armed go.
- A Pacifista deals no damage.

## Zones

Every letter is drawn the way the client's zone factory builds it (`Zone`, read from the shape
classes of the 3.6.10 GameAssembly): the cross family `P X Q + # *` (Q and # without their centre,
param2 counted in steps along each ray), the circles `C O I`, the lines `L /`, `T -` and `l` (its
param1 the first step and param2 the length), `U` (a V bent back towards the caster), the cone `V`,
the fork `F`, the squares `G W`, the boomerang `B`, the checkerboard `D` (D60 and D61 its two
colours), the rectangle `R`, the outside circle `Z`, and `;`, the cells named outright.

## Whom the monsters go for

`MonsterTactics` picks the target first, the spell after (D1a-29, decisions S10.13, S10.17, MA.18). Among
the enemies it can do something to from a cell it can reach, the lowest `Rank` wins:

1. whoever carries a state of the setting `ia.etats_provocation` (4146, Rogne of the Ouginak, spell 13803);
2. for a monster listed in the setting `ia.boss_visent_dresseur` (empty at the start: one switch per boss
   for the panel), the characters;
3. everybody else;
4. last of all, somebody invisible (row 150).

Inside a group, the nearest (`MapGeometry.Distance`, from where the monster stands), and at equal distance
a summon before a character. The worth of the blow, kill included, only decides inside one rank and
between spells on the chosen target. A blow the target is shielded from (`SpellStates.ShieldsFromBlow`) is
worth nothing, so an invulnerable neighbour does not hold it. Out of reach this turn, the provoker does not
stop it hitting somebody else; it then places itself toward him (`Reposition`). The server log says why:
`[IA] -2 en 258 elige a 13825562; enemigos: 13825562 a 2 (personaje, grupo 0), -3 a 1 (invocado, grupo 2).`

Heals, buffs and summons are weighed against the best action on an enemy, as before.

**Mechanics before blows** (D1a-29b): a spell of pure mechanics (`Utility`) goes ahead of the blows when the AP
cover it and the cheapest blow; weighed by the point it always came last. A leap (effect 4, "needs a free cell") is
aimed next to its target and is worth nothing from next door. A removal or a summons at its own feet counts what its
zone reaches. A blow is never aimed at an ally for its buff. Zones are read by their shape (`Hit`, the row's own
`Forma`), not as a circle. `Reposition` places it by a spell it can cast next turn (paid, allowed by its states, its
cooldown over).

**Armed spells**: a spell whose rows all wait on a trigger scored nothing and was never cast. It now goes
first, at its own feet or on the target its masks name, then waits `max(interval, 2, its rows' duration)`
turns so that its points are not all it plays. **Tackle ahead**: `Reachable` subtracts what leaving costs
in MP, ends a path at the first cell that would tackle (where the fight would stop it anyway), and a spell
after a walk has to be paid with the AP left after the tackle.

Official Dofus has no taunt on Rogne (it is a buff with a state); making it one is this project's decision
S10.17. An empty `ia.etats_provocation` turns it off.

## What is not there yet

Waves and altars of the newest dungeons; effects 1183 (D2-30), 2027, 2194.

A monster rolls its critical like a player (D1a-67): the spell grade's `CriticalHitProbability` (5 923 monster spell
levels have one, with their critical rows), plus a 287 row and characteristic 18 from its buffs (the Supervizœuf's
"+20% critical" of his phase 2, a 115), on the fight's die (`fight.Dado`). Setting `combat.critiques_monstres`
(on = official); off, only a 287 row makes a monster roll, as before D1a-67. A class spell cast by a monster now
passes the critical on to its damage and its rows too.

## The Osavora seasons

Spell 30992 hands all four season states (6245 Naissance, 6246 Chasse, 6247 Repos, 6422) to whoever casts it; on the
official server something outside the data picks one (the looks say `WE=228`). Here a fight draws one with its die
(`EffectEngine.SaisonDelCombate`), 6422 never, and a summon inherits its summoner's: the Zœufs' spells ask `*E6245`,
so without it killing a Zœuf exploded nothing, and with all three the Supervizœuf lifted after two.

A Kabombz's blow wants a free cell, and its 2960 summons the Zœuf there: a monster's 2960 at an empty cell now runs with
no candidate. A hatchling (405) gets what its spell writes for it ("U"): half its life, the Bébé state, the walk to its
summoner. Not played by anybody yet: killing four Zœufs on him in the real game with a real group.

`Astresang Rejeu --essai-zoeufs` plays it: four Zœufs against him, killed, then rounds of his phase 2.

D1a-67: the hook that lifts his invulnerability (31079, "EON6279", duration 0) is armed by a 1160 of his behaviour
spell; a sub-spell's row of the behaviour lasted one round only, so after round 2 he kept his four Zœuf'd states and
stayed invulnerable. The hook stays for the fight when the behaviour arms it on the monster itself. A sub-spell
armed on another fighter keeps its normal lifetime. D1b-178b keeps healing reactions from the initial behaviour
for the whole fight when their `H` trigger is marked with trigger duration 63, as in Mansot Royal's 2608. The
dungeon bench player (`--autotest-donjons --donjon 163`) stands by him while he is invulnerable and only finishes the
Zœufs within 2 cells of him: won at round 16 (one run in three; the others stop at 1 or 2 states, where the Zœufs land).

## D1b-186: three engine fixes found by the boss bench

- **A summon's spell grades** (`Summons.HechizosDe`): `spellGrades` holds one `spell grade,level` pair per
  monster grade, in order -- the second number is a level (14,442 of the 14,488 pairs), not the grade. It was read
  as the grade, so any summon above level 5 cast every spell at grade 1: Darkli Moon (225, level 100) cast 298-301
  at grade 1 (which only resets a cooldown) and never summoned Moon's totems.
- **Step back / step forward on one's own cell** (1041/1042): a reaction cast at the bearer's own cell had no
  direction and nobody moved. It now steps away from (or towards) the one its row names -- Tanukui San's 16707/2-3,
  `A,O,*E3505`: hit in melee under his Zen garden he steps back two cells, out of the aura that makes him
  invulnerable. A spell aimed elsewhere keeps the old rule.
- **Kimbo's Even/Odd** (`parcours.json` `etats_tenus`, 1045: 29, 30): set when he is hit (1071, one round, during
  the player's turn), they fell at his own turn start, so 1075/1076 never passed them to his disciples and no glyph
  was ever laid. Same family as the Kralamoure; a scan of the 209 bosses found no other.

Bench helpers (`banc-monstres.json`, test aids only): `epargner` (Moon's totems), `contact` (Tanukui, Nagate:
375 is invulnerable at range), `poussee` + `frapperAvant` (Crunchidor moves after an element hit), Hell Mina's
group, and a neutral spell (11219) for the bench player (Gourlo's barrels only lower his neutral resistance).
