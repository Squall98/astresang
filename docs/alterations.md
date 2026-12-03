# Les altérations (étapes D1b-286 et D1b-287)

Effets temporaires posés sur un personnage (bonbons, oracles de guilde, potions, malus des sanctions…), comme dans
l'onglet « Altérations » du jeu. Code : `Astresang.Server/Astresang/Alterations/`. Tests :
`Astresang.Tests/Alterations/`.

## Catalogue

- `CatalogueAlterations.Table.cs` est fabriqué depuis le client 3.6.10.11 (`AlterationsDataRoot`,
  `AlterationCategoriesDataRoot`) par `developpement\D1b-286-…\essais\faire_catalogue.py` : 520 altérations,
  49 catégories. Ne pas le retoucher à la main.
- La durée par défaut se lit dans les effets de l'altération : 2833 (minutes), 811 (combats), 817 (victoires),
  818 (défaites) ; sans aucun d'eux, celle d'un bonus limité dans le temps (2867, 3797, 2869 : « #1 minutes »,
  D1b-287), sinon permanente.

## Magasin et expiration

- Table `CharacterAlterations` de `world.db` (créée par le module « Alterations ») : personnage, altération, début
  (ms), sorte de durée (`lzt` : 1 permanente, 2 heure de fin, 3 combats, 4 victoires, 5 défaites), valeur (heure de
  fin en ms, ou ce qui reste), source (`staff`, `malus`…). Une ligne par personnage et par altération.
- Heure passée : retirée à la tournée (`alterations.secondes`, 10 s) pour les personnages en jeu, sinon à l'entrée.
- Combats : seulement contre des monstres. Chaque combat compte pour la sorte 3, une victoire pour la sorte 4, une
  défaite pour la sorte 5.
- Plafond par catégorie (`alterations.plafonds`, « catégorie:nombre ; … ») : la plus ancienne de la catégorie part.
  Défaut supposé (rien dans le client) : `39:1;40:1;62:1;64:1` (bonbons, perlequins, shigekax, brandades).

## Messages

- `lzp` à l'entrée dans le monde : toute la liste (f1 répété de `lzv`).
- `lzs` à la pose ou à la mise à jour (f1 `lzv`), `lzo` au retrait (f1 `lzv`).
- `lzv` : f1 début (ms), f2 altération, f3 effets (`lng`, comme un objet ; sans les effets de durée), f4 sorte,
  f5 heure de fin ou ce qui reste. Le client affiche les effets reçus en f3, pas ceux de sa table.

## Effets

- Caractéristiques (D1b-287) : sur la fiche du personnage hors combat, avec l'équipement (`StatsHandler.GetEquipBonus`,
  champ 7 du kub, renvoyé à la pose et au retrait), donc aussi sur le combattant fabriqué depuis la fiche ; reprises au
  début d'un combat contre des joueurs (défi, Kolizéum, joueurs dans les deux camps). Sagesse et prospection comptent.
- Gains : source `alterations` du registre des taux, couche « Personnel » (plafonnée) : 2867 XP, 3797 butin,
  2869 XP de métier. La valeur (#3) est un multiplicateur (D1b-287) : x150 % = +50 % (l'oracle de savoir donne +50 %
  d'XP sur l'officiel) ; sous 100, +valeur % (supposé). Pendant #1 minutes après la pose.
- Le malus des sanctions (`Identite/IconeMalus.cs`) passe par le magasin (source `malus`) : enregistré, envoyé et
  relisté à l'entrée, mais décompté par les sanctions ; ni plafond ni effet ici.

## Sources (D1b-287)

- **Objets** : effet 2892 (DiceNum = l'altération, durée du client, source `objet`) ; 2893 la retire (élixirs
  uchroniques 20962, 26871, 26872 : chacun pose la sienne et retire les deux autres). 275 modèles du client. Critères
  d'objet « HA!n » (n'a pas l'altération n) et « ha!n » (aucune de la catégorie n) : `Criteres.Alteration` et
  `Criteres.CategorieAlteration`, posés par le module.
- **Oracles de guilde** : achetés par la guilde (`jkw`, 24 h pour les activer) ; chaque membre active le sien une fois
  par achat (`jky` : `jkx`, puis `lzs` par le magasin, source `oracle`, 120 minutes) ; table `GuildOracleActivations`
  (guilde, oracle, achat = échéance, personnage). 859 savoir : XP +50 % ; 860 fortune : butin +50 % ; 861 récolteur,
  862 divin, 863 gladiateur (Kolichas 3798) : l'icône seulement.
- **Butin** : lignes `globalDrops` à objet -1 et `alterationId` (9 lignes, monstres des Abysses : Exécrabe 8332 → 889,
  Mureine 8333 → 888…) ; `TirageButin.Tirer` la donne au joueur (source `butin`), une fois par combat ; le percepteur et
  le banc ne la tirent pas. Critères du butin : `HA` (altération du joueur) et `HS` (état de son combattant à la fin).

## Commande

`.alteration [liste | voir <id> | donner <id> [<n> minutes|combats|victoires|defaites | permanente] | retirer <id>]`
(droit `progression.modifier`), sur son propre personnage.

## Réglages

`alterations.actif` (oui), `alterations.plafonds`, `alterations.secondes`.

## Reste (autres lots)

Kolichas (3798, avec le Kolizéum) ; boîtes de Rékloot du récolteur (861) et événement de l'oracle divin (862).
