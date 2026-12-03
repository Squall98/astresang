# Fights (3.6.10.10)

What the wire actually carries during a fight, measured from the 15 captures in
`Wireshark captures from real game/Combate`. Nothing here is guessed from the
older protocol: every shape below was read out of the bytes.

Read this together with [protocol.md](protocol.md) for the framing and the `Any`
envelope, and [opcodes.md](opcodes.md) for the wider opcode census.

## The state of the emulator's fight code

`Handlers/FightHandler.cs` was written against 3.6.4.3. Of the 48 opcodes it
mentions, **7 still exist in 3.6.10.10** (`hoy`, `jwe`, `jxw`, `jya`, `jyg`,
`jyj`, `krp`) and 41 never appear once in any combat capture:

```
bvr igs irm joh joi joo joq jox jpf jtx jub juc jud jut juu jvm jvn jwb jwf
jwk jwl jwm jwo jwu jxe jxx jyf jyi jyk jyn jys jyz jza kkm kkp kkq kkr kkz
krh lor lsy
```

Meanwhile 271 opcodes that do appear in those captures are not mentioned by the
code at all. So the fight is not a matter of patching a few messages: the whole
message layer has to be rebuilt.

The good news is that only the message layer is wrong. The state machine in
`FightHandler` — fight instances, teams, placement, the turn timer, spell
casting, the monster turn, loot and the end of the fight — is a reasonable
skeleton to keep. The work is to replace what it puts on the wire.

Regenerate the census at any time with:

```bash
py tools/censo_combate.py
```

## Reading a capture in order

Both directions are separate TCP streams, and `pcap.streams()` returns one
timestamp per stream, so it cannot tell you what answered what. In a fight the
order *is* the information, so use `tools/hilo.py` instead: it reassembles each
direction while remembering when each piece of the stream arrived, stamps every
frame with the segment where it *ends*, and merges both directions by clock.

```python
import hilo
hilo.resumen(capture)          # the whole thread, in order
hilo.ver(capture, "kba", 2)    # the first two kba, as a field tree
```

## Volume, and what that tells you

Across the 15 captures, by direction:

| Server | count | Client | count |
|---|---|---|---|
| `jtn` | 6,945 | `jti` | 315 |
| `jwe` | 3,644 | `kqo` | 238 |
| `jxm` | 2,483 | `jwz` | 114 |
| `jto` | 2,229 | `jrw` | 95 |
| `jwi` | 2,229 | `jwh` | 89 |
| `jxw` | 1,555 | `ieo` | 35 |
| `jya` | 1,377 | `jxy` | 31 |

`jto` and `jwi` appear exactly the same number of times, in every capture. They
are a matched pair that brackets everything else — a sequence opening and
closing — and `jtn`, `jwe` and `jxm` are what happens inside.

## Preparation

The sequence below is frames 10–72 of *combate contra poutch nivel 50…*, and the
same shape appears in *hablar con poutch ingball…* and the rest.

The client asks for the fight by sending `hqa { f1: contextual id of the monster
group }` — the same negative id the group carries in `jss`. The server answers
`jsq`, empty, and then runs an ordinary map change (`kub`, `jru`, `lva`) onto the
fight map. Then:

```
S→C  jxg   one per fighter: where it stands, its sheet and its look
S→C  kba   the placement cells, blue and red
S→C  jzu   who is on each team
S→C  jwq   empty
S→C  jrk   { f2: 10, f3: empty, f4: map id }
C→S  jzy   { f1: fighter, f2: cell }        the player picks a starting cell
S→C  kmk   { f2 (repeated) { f1: cell, f2: orientation, f3: fighter } }
C→S  kaq   { f1: 1 }                        the ready button
S→C  kah   { f1: fighter, f3: 1 }           ready, acknowledged
S→C  jyy   the spell bar to fight with
```

Between the placement cells and the ready button the server sends **no timer at
all** — only `kqo`/`kqy` heartbeats. The placement countdown is the client's own.
The server's only job is to start the fight when it runs out.

### `kba` — the blue and red cells

```
f1 { f1: packed cells of team 0
     f2: packed cells of team 1 }
```

Measured: 16 cells per team.

```
f1 = [298, 368, 411, 413, 373, 317, 273, 271, 285, 288, 302, 312, 382, 386, 397, 400]
f2 = [284, 381, 425, 428, 387, 303, 260, 257, 270, 274, 289, 297, 396, 401, 410, 414]
```

### `jzu` — the teams

```
f2 (repeated, one per team) { f3 { f2: fighter id } }
```

During preparation the enemy side carries `-1` rather than a real id: the
monster group has not been split into individual fighters yet. The player's own
side already carries the character's contextual id.

### `jxg` — a fighter

The envelope is the same one the map uses for an actor in `jss`, which is why
the client can draw a fighter with the code it already has:

```
f1 { f1: cell, f2: orientation, f4: 0 }
f2 { f2: the sheet, f3: the look }
f3: fighter id
```

The sheet (`f2.f2`) is a long list of `f5 { f1: characteristic, f2: value }`
entries — 1, 23, 27, 28, 33, 34, 35, 36, 37, 54, 55, 56, 57, 58, 85, 87, 101 and
on, most of them empty during preparation and a run of them at 100.

### `kmk` — who stands where

```
f2 (repeated) { f1: cell, f2: orientation, f3: fighter id }
```

A cell being vacated is sent with fighter `-1`. Moving during placement
therefore travels as two entries in one message: the old cell freed and the new
one taken.

### `jzy` and `kaq` — the two things the client asks for

`jzy { f1: fighter, f2: cell }` is the player dragging themselves onto another
blue cell. `kaq { f1: 1 }` is the ready button; the server answers `kah`.

### `jyy` — the spell bar

```
f3: fighter id
f4: fighter id  (the same one; they have never been seen differing)
f6 (repeated) { f1: grade, f3: spell id, f4: 1 }
```

### `jxc` — not the turn order

`jxc { f1 (repeated) { f1: id, f2: 1 }, f4: fighter id }` carries a mix of spell
ids (12736, which also appears in `jyy`) and small numbers (370, 373), so it is
*not* the initiative list, whatever it is. The turn order has not been located
yet.

## What the builders reproduce

`Network/FightProtocol.cs` builds `kba`, `jzu`, `jrk`, `kmk` and `kah`, and reads
`hqa`, `jzy` and `kaq`. `ConnectionProtocolSelfTest` compares each of those
against the exact bytes the real server sent in *combate contra poutch nivel
50…* — same cells, same fighter, same map — and it runs at startup, so a builder
that drifts fails there instead of in the client.

Still unwired: `FightHandler` has not been changed over to these yet, so the
preparation does not run end to end in game.

## Still to measure

Everything past the start of the fight proper. In particular:

- `jto` / `jwi`, the sequence brackets, and what the codes in their fields mean
  (8, 1 and 3 have been seen).
- `jtn`, by far the most frequent message, and why so many of them are empty.
- `jwe`, `jxm`, `jxw` and `jya`: the effects, the damage and the point
  variations.
- `jti` and `jwh`, which is what the client sends to cast a spell and to move.
- `jxy`, empty, which is almost certainly "pass turn".
- The turn timers, the end of the fight and the reward panel.

## What a row of `EffectsJson` means

Measured on the class captures (Yopuka, Ocra, Tymador) and the client's own
metadata (`Core.DataCenter.Metadata.Effect.EffectInstanceFlags`).

- `m_flags`: 1 visible in the tooltip, 2 in the buff panel, 4 in the fight
  log, 8 on the terrain, **16 for the client only**. A row with the 16 is the
  sheet's copy of what the spell does through a sub-cast, and the real server
  never sends it: Furor's "+20" (the real one is 28604's), Vitalidad's "+N%"
  (25215's), Manticolmillo's "+15 huida" (24012's), Virtud's shield and "-50"
  (29723's), Remisión's push under DM (13430's), Ojo por Ojo's "+6" (no row at
  all in three casts), the water bomb's "-2 PA" (25589's, by combo). The
  engine drops them when it reads the spell (`SpellEffect.ForClientOnly`).
- `random` and `group`: one draw per spell level. The shares of the random
  rows of a level add up to 100 in 1,602 of the 1,603 levels that carry any;
  the draw picks one row and every row of its `group` comes with it; group 0
  is no group. Bumerán Pérfido: eight rows of 12.5 in four groups, a life
  steal and the characteristic of the same element each.
- `maxStack` of the level: how many equivalent rows (same entry, same spell,
  same caster) live together on a target. `-1` no limit (Fervor cast twice in
  a turn keeps both shields, Tumulto one "+20" per enemy), `0`/`1` the new row
  replaces the old — dropped as `jya` + `jwe 514` before the new `jxm`, never
  refreshed under its number —, `N` a cap the oldest gives way to. Presión and
  Espada Destructora are 2.
- Targets are picked before anything moves: Fricción pulls the enemy and its
  state still lands on him, cast at the cell he left.
- A hooked row with a `delay` fires that many rounds after the cast: Furor's
  "1160 under TE" goes out with the round after the cast in its `f12`.
- Rows read by the blow, registered at the cast with their kind as a
  condition: `-N de daños recibidos` (105, 265) and `daños sufridos x#1%`
  (1163) under `D`, `DR`, `DM`, `DCAC` (weapon, D1a-69), `DTB`/`DTE`.
- Mask letters, by side (lower case the caster's, upper case the other): `c`
  the caster when he stands in the zone (Acumulación's "en el lanzador",
  Flecha Asaltante's `950 mask c` on the Ocra one cell from the centre),
  `l`/`L` the players (Caja de Herramientas, Ghulificación), `m`/`M` the
  monsters that are nobody's summon, `i`/`I` and `j`/`J` the summons (Látigo's
  "si es una invocación aliada" is a bare `i`; what tells `j` from `i` is not
  written anywhere). `H`/`h` and `D`/`d` sit next to these in monster spells
  ("H,M,D", "h,m,d") and are not read.
- Zone letters measured on impacts with known positions: `Q` is a straight
  cross like `X` with `param2` as inner radius (Palabra Turbulenta Q1 pushes
  the four cells around, Llave de Contacto "en una cruz de 1 casilla"); `T` is
  the bar across the cast, the centre and `param1` cells to each side
  perpendicular to the nearest of the eight directions from the caster (seven
  impacts: Cencerro, Magmacha Calcinada, Flecha de Pelea ×2, Impacto
  Aplastante, Espora Dyka ×2, none behind or in front); `O` is the ring.
- Spell states: the client's `SpellStateData` flags 103 of 6,375 states —
  `invulnerable`, `invulnerableMelee`/`Range`, `cantBeMoved`, `cantBePushed`,
  `incurable`, `cantDealDamage`, `preventsSpellCast`... — in
  `datos/spell_states.json`. A blow on an invulnerable target goes out as
  `jwe <effect> f40{f2: victim, f4: element}`, no amount (Influencia's
  capture), and nothing of the blow happens.
- A `406` is announced after the rows it takes: `jwe 406 f33{f2: spell, f4:
  from whom}` behind their `jya`.
- A critical cast runs the whole chain on the critical lists. A chained spell
  with a critical list of its own uses it and its rows go out with `f9=1` and
  the critical entry's uid (Virtud's shield: `1040 dice 1100 uid 383796`,
  29723's critical row, next to the ordinary `1000 uid 383778`); one without
  runs its ordinary list and its rows go out unflagged (Tumulto's 13154). A
  waiting row keeps the flag and hands it to the live row it turns into. The
  chained cast's own `jwe 300` carries no `f5`.
- What a turn trigger fires goes inside one action sequence of the bearer's,
  after his `jyt`: `jyt -6, jto{-6,3}, jwe 300 13155, ..., jya 67, jwi`
  (Sentencia). Sent bare, the client applies none of it.
- `+N% vitalidad` (1078) and `-N%` (1033) are of the maximum life, base and
  gear included: the naked level-200 test characters of the captures stand at
  1,150 and get +230 and -575. Announced as the flat rows 125 and 153.

## Rejouer un combat à l'identique (étape D1a-16)

Chaque combat noté dans `bases\combats.db` (voir `Journaux\Combats`) se rejoue sans client, avec le
vrai moteur : mêmes cases, mêmes dégâts, même vainqueur. C'est le premier geste devant un monstre
qui joue mal ou un sort qui fait n'importe quoi.

### Mode d'emploi

```bash
# Trouver le combat (son numéro est aussi donné par .combats en jeu)
python outils/lire_combat.py --nombre 10

# Le rejouer (depuis le dossier Astresang)
dotnet run --project Astresang.Rejeu -c Release -- 12
```

Réponse : `Combat n°12 (monstres) : IDENTIQUE, 129 lignes, 23 gestes rejoués, gagnant : les bleus.`,
ou `ÉCART` avec la première ligne qui diffère, attendue et obtenue. Code de sortie : 0 tout identique,
1 un écart, 2 le banc n'a pas pu tourner.

| Option | Pour quoi |
|---|---|
| `12 13 14` | plusieurs combats à la suite |
| `--combats <fichier>` | un autre journal : une copie, une archive `combats-AAAA-MM.db` |
| `--bases <dossier>` | d'autres `world.db` et `auth.db` que celles de `bases\` |
| `--graine <n>` | d'autres dés : ce que le même combat aurait donné |
| `--json` | le résultat en JSON, pour un script |
| `--autotest` | le banc se contrôle lui-même, sans journal ni client (voir plus bas) |
| `--autotest-boss` | pareil, un combat par boss de donjon (137 combats, moins d'une minute) |
| `--autotest-quetes` | pareil, un combat par combat à vagues de quête (47 combats, joueur solide, jusqu'à la dernière vague ; le genre dit combien sont arrivées) |
| `--autotest-quetes --au-bout [--donjon <quête>]` | chacun joué jusqu'à la fin du combat par le joueur des donjons, avec ses alliés et ses règles de fin (D1a-35b) : pour trier ce qui se gagne et ce qui bloque. Un joueur à qui les monstres ont retiré sa portée ne lance plus rien : un « PAS GAGNÉ » se regarde au journal (`--garder`). |
| `--autotest-donjons` | pareil, chaque donjon à vagues joué jusqu'au bout (18 combats, joueur très renforcé, ronde 60 au plus) : gagné ou non, vagues arrivées, qui l'a tué. Il prouve qu'un combat peut finir, pas qu'il est équilibré. `--donjon <id>` : un seul ; `--garder <fichier>` : garde son journal, à relire avec `outils\lire_combat.py` |
| `--etat-joueur <n>` | aide d'essai (D1b-159) : les joueurs du banc portent l'état n tout le combat ; `--autotest-donjons --donjon 165 --etat-joueur 6158` joue l'Autel de la Déchireuse jusqu'au bout (sans lui, l'OS « Espèce menacée » tue à la ronde 2 le joueur du banc, qui ne se cache pas) |
| `--essai-zoeufs` | la mécanique du Supervizœuf (`docs\\bosses.md`) : quatre Zœufs contre lui, le joueur les achève, ce que le moteur en a fait ronde par ronde |
| `--bilan-ia boss --sortie x.json` | le relevé des monstres qui jouent mal (D1a-29b, plus bas) ; `tous` ou `58,85` à la place de `boss`, `--sauf 3409,…`, `--journaux <dossier>` garde le journal de chaque essai et le récit du moteur |

Le banc ne touche jamais aux vraies bases : il les copie (API de sauvegarde de SQLite, sûre même
serveur allumé) dans `bases\rejeu-<n°>\`, s'y installe, et ôte la copie à la fin (ce qui reste, le
journal encore ouvert, part au lancement suivant). Compter 5 s de démarrage, puis une fraction de
seconde par combat.

### Le relevé des monstres qui jouent mal

`--bilan-ia` fait jouer chaque monstre contre un joueur à 3 millions de vie, 12 rondes, en trois essais : `loin`
(le joueur ne bouge pas, ne frappe pas), `contact` (il vient au contact, monstres à mi-vie), `frappe` (il vient et
frappe, petits coups, monstres à 40 000 PV au moins : les phases et les sorts qui attendent un coup reçu ne partent
qu'avec lui). Le dé est fixé par le numéro du monstre : deux versions du moteur se comparent. Pour chaque monstre :
ses tours, ceux sans rien (PA en main), ses sorts lancés, ceux jamais lancés et leur sorte (coup, armé, mécanique,
condition, trop cher…), ses coups sans effet, la vie des siens perdue, le pire tour contre le joueur.
Un programme qui s'arrête sur « Stack overflow » : un sort qui se relance lui-même ; stderr dit le monstre.

### Comment ça marche

- **La graine.** Chaque combat a son dé (`FightInstance.Dado`, classe `DadoDeCombate`). Tout ce qui
  compte dans le combat y passe : critiques, dés des effets, tirage des effets au hasard, retraits de
  PA et PM, composition des vagues. Il est remplacé par un dé neuf juste avant le premier tour, et sa
  graine est notée. **Un nouveau tirage dans le combat doit passer par `fight.Dado` ou
  `FightHandler.ElDado()`, jamais par un `new Random()`** : sinon le rejeu s'écarte.
- **La photo.** La ligne `debut` du journal porte l'état complet du combat à cet instant
  (`PhotoCombat`, par réflexion, champs privés compris) : un champ ajouté à `Fighter`, `Buffs` ou
  `FightInstance` y entre tout seul. Les vagues d'un donjon, qui vivent hors du combat, y sont aussi.
- **Les gestes.** Le banc (`BancRejeu`) remet le combat, puis redonne au moteur ce que les joueurs ont
  fait, et seulement ça : `deplacement`, `sort`, `fin_tour`, `abandon`, `staff_gagne`, `annule`. Les
  monstres, les dés et les effets, c'est le moteur qui les refait.
- **La comparaison.** Le combat rejoué s'écrit dans un journal à part ; on compare les deux ligne par
  ligne (genre, qui, ronde, données), sauf l'heure. La ligne `debut` en fait partie : si la photo
  oublie quelque chose, ça se voit dès la première ligne.

### Ce que veut dire un écart

- **Dès les premières lignes, ou sur un combat ancien** : le moteur a changé depuis ce combat (ou ses
  données : `world.db`, `datos\`). Rejoué sur la version qui l'a vu naître (`outils\versions`), il doit
  redevenir identique. C'est aussi une façon de voir ce que change une correction.
- **Sur un combat tout neuf, moteur inchangé** : un bout du moteur tire son hasard ailleurs que dans
  le dé du combat, ou dépend de l'heure. C'est un bug : `--autotest-boss` sert à l'attraper.
- **Un réglage a changé depuis** (`reglages.db` est copié tel quel) : un réglage de l'IA ou du tacle
  changé après le combat, ou pendant, donne un écart. Remis comme il était, le combat redevient identique
  (vu en D1a-29 avec `ia.boss_visent_dresseur`).
- **« noté avant le banc de rejeu »** : le combat date d'avant cette étape (ni graine ni photo).

### Ce qui n'est pas rejoué

- Ce qui suit la fin : gains, butin, écrans de fin (le banc lève les joueurs juste avant).
- Le tirage des défis : ils ne décident de rien dans le combat, seulement d'un bonus à la fin.
- Un Songe : ses vagues vivent dans `DreamHandler`, pas dans la photo (écart signalé à l'arrivée de
  la deuxième vague).
- Les combats notés avant D1a-62 où un piège a fait venir une invocation pendant le tour du joueur. Jusqu'à D1a-62,
  `FightInstance.Invocar` (et `RebuildTurnOrderKeepingCurrent`, `RebuildTurnOrderOnFighterDeath`) déplaçait
  `CurrentTurnIndex` et `TurnAwaitingConfirmation` croyait qu'un NOUVEAU tour attendait : la confirmation suivante
  rouvrait le tour du joueur (PA rendus, pièges de début de tour relancés, nouvelle invocation ; 0 à 6 combats de quête
  sur 47 refusés au rejeu, D1a-29b, D1a-59). Corrigé en D1a-62 (`ConservarElTurnoAtendido` : un tour déjà confirmé le
  reste quand l'ordre est refait). Un tel combat noté avant s'écarte au rejeu à la ligne où l'ancien moteur rouvrait le
  tour (`D1a-59 essais\ecart-2414\g-4.db` : ligne 316, attendu un « tour » que le moteur corrigé ne refait plus).
- Un joueur parti en plein combat et son invocation, qui passe alors son tour seule : le banc ne sait
  pas que le joueur était parti (écart signalé).
