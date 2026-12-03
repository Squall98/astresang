# Logros

Ganarlos y cobrarlos. Todo medido: los datos salen del volcado del cliente y el protocolo de las
capturas.

---

## 1. Qué es un logro

```
logro       nombre, categoría, nivel, puntos, objetivos, recompensas
objetivo    un criterio. TODOS tienen que cumplirse.
recompensa  objetos con su cantidad, experiencia y kamas como RATIOS, ornamentos,
            títulos, emotes, hechizos, puntos de gremio — y su propio criterio,
            porque un logro puede pagar distinto a distinta gente.
```

Los criterios están escritos en **el mismo lenguaje** que la condición de arranque de una misión,
paréntesis y `!` incluidos, así que los lee el mismo evaluador.

| | |
|---|---|
| Logros | **2.780** |
| Objetivos | **8.946** |
| Recompensas | **6.394** |
| Categorías | 134 |
| Logros que se ganan **acabando misiones** | **257** |
| Recompensas que dan un objeto | 2.137 |

Estaban los cuatro ficheros en `dofus3_data/` desde siempre y **nadie los había leído nunca**. Mismo
caso que las misiones antes de esta semana: el dato existía y no había extractor.

---

## 2. Cómo se sabe que el protocolo es éste

Tres opcodes, sacados de las capturas:

```
S->C  mfu  {1:{1: nivel del PERSONAJE, 2: personaje, 3: logro}}   conseguido
S->C  mfs  {2: 1, 4: logro}                                        cobrado (§ 7)
C->S  mga  {1: logro}   o {1: -1}                                  «págame»
```

Los 8 ids que lleva `mfs` y los 20 de `mfu` son logros reales. Pero eso solo no bastaría, porque los
rangos de ids se solapan; **lo que lo zanja es que el significado cuadra**:

- En la captura del tutorial sale el **8518 «Primer tiempo»**, cuyo objetivo es literalmente
  `(Qf=2511)` — y 2511 es «Primeras armas», la misión que esa misma captura arranca.
- En la de la ruta larga salen «Landas de Cania» y «Bosque de Litneg» mientras se cruzan.
- En la del gremio, «Recibidor de gremio amakneano» al entrar.

**El primer campo de `mfu` es el nivel del personaje, no el del logro.** Vale 1 y luego 2 en el
tutorial, donde el jugador estaba subiendo, y 200 quince veces en la ruta larga, para logros cuyos
niveles propios son 30, 50, 110 y 140.

---

## 3. Conseguir y cobrar son dos cosas

La captura `Logros\aceptar recompensas de un logro` es un jugador pulsando el botón de cobrar: sube
un `mga {1: 8990}` y **sólo entonces** llega la recompensa.

Así que la tabla guarda las dos cosas por separado:

```sql
CREATE TABLE CharacterAchievements (
    CharacterId   INTEGER NOT NULL,
    AchievementId INTEGER NOT NULL,
    Claimed       INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (CharacterId, AchievementId)
);
```

Un motor que pagase al conseguir sería otro juego, y uno que perdiera la distinción pagaría dos
veces en cada login.

---

## 4. La regla al revés que la de las misiones

En la condición de arranque de una misión, **lo que no se sabe juzgar se deja pasar**: rechazarlo
dejaría el 53% de las misiones fuera del alcance de cualquiera.

En un logro es **al revés: lo que no se sabe juzgar NO se concede.** Dejar pasar un término
ilegible allí cuesta una misión que el jugador iba a tener igual; dejarlo pasar aquí regala una
insignia y sus objetos por nada.

---

## 5. Les critères (étape D1b-135)

Le sens vient du client 3.6.10.11, jamais des lettres seules : la classe que sa fabrique `mw.ood`
construit pour les deux lettres, et, quand la classe n'est que l'affaire du serveur, la phrase que le
client affiche pour les objectifs qui les portent. Table : `AchievementCriterion.cs`. Trois réponses :
vrai, faux, inconnu ; seul vrai donne.

| Critère | Classe du client, ou phrase affichée | Ce que le serveur lit |
|---|---|---|
| `PL` | LevelCriterion | niveau du personnage |
| `Qf` `Qc` `Qa` | QuestCriterion | quête finie, en cours |
| `Qo` | QuestObjectiveCriterion | objectif coché |
| `Pm` | MapCriterion | carte |
| `OA` | AchievementCriterion | succès obtenu |
| `Oa` | AchievementPointsCriterion | points de succès |
| `Ob` | AchievementAccountCriterion | `=` un autre personnage du compte l'a eu, `!` aucun (toujours vrai en serveur épique) |
| `Ps` `Pa` | Alignment, AlignmentLevelCriterion | alignement (`Quests.SourceAlignement`) |
| `SC` | ServerTypeCriterion | type de serveur, réglage `succes.type_serveur` (0 classique) |
| `PO` | ObjectCriterion | quantité possédée, portée comprise |
| `PJ` | SkillCriterion | niveau de métier (`a` : n'importe lequel) |
| `EM id,n[,d]` | « Vaincre X [dans son donjon]. » | monstres battus (`d` : en donjon) |
| `Ef id,n` | « Vaincre … en réussissant un challenge », « Réussir 5 challenges contre … » | défis réussis contre ce monstre |
| `EH défi,n` | « Vaincre … en validant le challenge » | ce défi réussi |
| `EA` / `Ea` | MonsterGroupChallengeCriterion ; « …contre des groupes de niveau supérieur au sien » / « …en donjon… » | défis réussis contre plus fort |
| `ES id,n` | « Explorer… », « Découvrir la zone… », nom de la sous-zone | sous-zone vue |
| `QQ` | « Terminer N quêtes. » | quêtes différentes finies |
| `QF id,n` | « Terminer N fois la quête » | fois où elle a été finie |
| `EC id,n` | « Confectionner N objets. » (0 : n'importe lequel) | objets fabriqués |
| `Eu 0,n` | RuneByBreakingCriterion | runes du concasseur |
| `Et` / `Ez` i,n | « Vaincre N monstres / gardiens dans les songes en intensité … ou + » | par intensité, à partir de i |
| `HD id,0` | « obtenir le bouclier correspondant » | obtenu, pour ces boucliers seulement |
| `EI id,n` | « Ouvrir 500 jolis cadeaux », « Consommer les objets suivants » | objet utilisé depuis le sac (`ItemUseHandler`, étape D1b-255) |
| `METIERS>n,k`, `BRISE id,n` | noms du serveur, pour des objectifs que le client ne porte pas | |

Restent refusés : `BI` (UnusableCriterion, « serveur seulement »), `Sc` (événements), `ST` (saisons),
`EB`, `HD` des montures, `NC`, `NT`, `Pr`, `lB`, `EJ`, `Eg`, `Kv`, `HP`, `ET` `EY` `EW` `EZ`.

`datos/succes_supplements.json` ajoute ce que les tables du client n'ont pas :

- 298 des 322 objectifs cités mais absents (niveaux, zones, dopeuls), par la phrase affichée et un nom
  exact et unique ; les autres restent refusés ;
- la condition de visibilité des catégories : 754 succès sont des catégories Temporis (`SC=5`), 25 des
  saisons (`Sc=711`). Le jeu ne les montre pas, ils ne se gagnent pas. Un serveur classique en montre 2 001 ;
- le seul `BI` prouvé par une capture (8518).

---

## 6. Le réveil et les compteurs

`Astresang/Succes/ServiceSucces.cs` : carte affichée, combat gagné (`FightEvents.AlRepartir`), niveau,
métier, atelier, objet reçu, fin de quête. Le catalogue entier n'est regardé qu'une fois par connexion,
à la première carte ; ensuite seuls les succès qu'un événement nomme. Les compteurs (`SuccesCompteurs`)
sont lus une fois à l'entrée en jeu et écrits quand ils bougent.

`OA` enchaîne : obtenir un succès en rejuge ceux qui le demandent, et ceux qui demandent des points.

---

## 7. Le jeu et le paiement

| Message | Ce que le client en fait |
|---|---|
| `mfu` | gagné : le niveau mis dans l'entrée allume « Accepter » |
| `mga` | « paie-moi » (-1 : tout) |
| `mfs {2:1, 4:id}` | récompense versée : « Accepter » s'éteint (`epj.bapr`). Ne part qu'après paiement. |
| `mft` | la liste du compte à l'entrée en jeu : le niveau seulement sur ce qui reste à accepter |

Les lignes de récompense sont choisies à la première demande, sur le personnage du moment (comme la
fenêtre), puis gardées. Chaque part (objet, XP et kamas) a sa marque dans `SuccesPaiements` ; « payé »
n'est écrit qu'une fois tout remis. Le niveau d'obtention est en base (`SuccesObtenus`). Le registre
`SuccesRegistre`, en ajout seul, porte « une fois par compte » et survit au personnage.

Points de guilde et sorts : rien à verser, les 6 394 lignes de récompense du client 3.6.10.11 disent 0
point de guilde et aucun sort.
