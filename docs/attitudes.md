# Les attitudes (étape D1b-32)

Jouer une attitude (s'asseoir, saluer, jongler…) devant toute la carte, la liste de chaque personnage,
et les attitudes à gagner. Code : `Astresang.Server/Astresang/Emotes/`. Tests :
`Astresang.Tests/Astresang/EmotesTests.cs`.

## Les messages (client 3.6.10.11)

| Code | Sens | Contenu | Rôle |
|---|---|---|---|
| `khl` | client | f1 attitude, f2 bool, f3 int | le joueur clique une attitude |
| `khn` | serveur | f1 [attitudes] (empaqueté) | la liste du personnage, à l'entrée en jeu |
| `khi` | serveur | f1 attitude | attitude apprise : le jeu l'ajoute et écrit « Vous connaissez une nouvelle attitude » |
| `khj` | serveur | f1 attitude | attitude retirée (« Vous avez désappris… ») ; pas utilisé |
| `khh` | serveur | f1 acteur, f3 attitude, **f6 nom de l'animation**, f7 début (ms) | un acteur joue l'attitude |
| `khk`, `khm` | serveur | — | sans doute l'erreur et la version « plusieurs acteurs » ; pas utilisés |
| `hov` / `hoc` | client / serveur | `hov { f2 }` ; `hoc { f2 acteur, f3 compte, f4 émoticône }` | les émoticônes (bulles), faites à l'étape D1b-72 (voir plus bas) |

Piège : sans **f6** (le nom de l'animation, `AnimEmoteSit`…), le jeu reçoit `khh` et ne fait rien. Le
nom vient de la table EmoticonData (`animName`), recopiée dans `CatalogueAttitudes.cs`. `leb` a la forme
d'EmotePlayEvent mais le jeu le refuse (« missing factory »). Comment c'est lu : `developpement\D1b-32-…\essais\rea\`.

**Le catalogue** est fabriqué depuis le client 3.6.10.11 (étape D1b-136) : bundle `data_assets_emoticonsdataroot`
(324 attitudes), noms et raccourcis dans `I18n\fr.bin`, par `developpement\D1b-136-nettoyage-des-sources\essais\faire_catalogue.py`
(il écrit aussi les écarts avec le catalogue d'avant dans `ecarts-attitudes.md`). Le client fait foi : une attitude qu'il
n'a pas n'est pas au catalogue.

## La règle

- Départ (officiel) : « S'asseoir » seule (réglage `attitudes.depart`, ids séparés par des virgules).
- Gagnées : succès (`Achievements.PayAsync` appelle `GainsAttitudes.DonnerAsync`, et rattrapage à l'entrée
  pour les succès déjà réclamés), objets à l'effet 10 « Attitude » (279 objets, parchemins), Jongler dans la
  salle secrète du Théâtre de Dramak (carte 118229250). Retenues dans `CharacterEmotes` (world.db).
- `attitudes.toutes_d_office` : toutes les 324 d'office (dangereux en production).
- `attitudes.actives` : non = rien ne se passe au clic, comme avant.
- Jouée seulement si connue, hors combat, et pas deux fois en moins de 0,5 s ; toute la carte la voit.
- L'entrée en jeu n'envoie plus la liste ni les « nouvelle attitude » du compte enregistré
  (`content/world/entry.json`).

## Ajouter une source

```csharp
await Astresang.Emotes.GainsAttitudes.DonnerAsync(session, new[] { 29 }, "frise des actions");
```

## Attitudes qui durent (étape D1b-72)

`Astresang/Emotes/AttitudesTenues.cs`. Le catalogue (`CatalogueAttitudes`) porte la pose fixe (`persistantAnimName`, 63 attitudes). À l'arrivée sur une carte, le joueur reçoit un `khh` pour chaque joueur qui tient encore son attitude (même case, pas en combat), avec la pose fixe, sinon la pose durable, sinon l'aura. Elle tombe dès que le joueur marche.

## Les émoticônes (étape D1b-72)

`Astresang/Emotes/Emoticones.cs`. Le client envoie `hov { f2 }` ; le serveur répond `hoc { f2 acteur, f3 compte, f4 émoticône }` à la carte (ou au combat, aux joueurs du même combat) : f3 = numéro du compte, c'est lui qui fait poser la bulle sur l'acteur. Réglages : `emoticones.actives` (oui) et `emoticones.delai_ms` (500, anti-spam). Tests : `AttitudesTenuesTests` (6).

## Pas encore fait

Les attitudes d'ancienneté, de boutique et des familiers ; l'attitude 339 (fée, lance le sort 9636) ; le rendu à l'écran des poses tenues, des auras et des bulles n'a été jugé que par les tests (essais humains : `developpement\ESSAIS-BETA.md`). Rejoindre un ami en spectateur : voir `social.md`.
