# Almanax (étape D1b-36)

Code : `Astresang.Server/Astresang/Almanax/`. Tests : `Astresang.Tests/Astresang/AlmanaxTests.cs`.

## Le calendrier

- Lu dans le client 3.6.10.11 (`AlmanaxCalendarsDataRoot`, `BonusesDataRoot`, `BonusesCriterionsDataRoot`) et
  recopié dans `DonneesAlmanax.Table.cs` ; à refaire après un patch du client :
  `developpement\D1b-36-almanax\essais\faire_donnees.py` (Python avec UnityPy).
- 376 entrées : 366 jours précis (`jj/mm/*`, 29 février compris), 4 saisons (quête 1065 partagée), 6 fêtes
  datées année par année (catégorie 3 : Pâques, Ganks Fivingue… jusqu'en 2031-2035).
- Le jour d'une date : l'entrée la plus précise (date avec l'année > jour et mois > mois entier). Une fête
  datée remplace donc le jour ; une saison ne gagne jamais sur un jour précis. Le jour change à minuit,
  heure française (`Horaires.EnFrance`).

## L'offrande du jour

- Chaque entrée nomme un objectif ; sa quête (catégorie 31, `repeatType 3`) a pour condition
  `PL>19&Ad=<id du jour>` (376 sur 376). Le critère `Ad` est maintenant compris par `QuestCriterion` :
  il vaut l'id du jour donné par `QuestCriterion.AlmanaxToday` (branché par le module ; sans module, il est
  laissé passer et signalé comme avant).
- La quête se prend en parlant à Théodoran Ax (PNJ 1625, carte 101450251, `ServiceAlmanax.AuDialogueAsync`,
  une ligne dans `NpcHandler.OpenDialogAsync`) ; dans la même conversation, l'offrande déjà dans le sac est
  prise (objectif « ramener à », `Quests.OnTalkingToAsync`). Puis : prier devant l'autel (objectif libre,
  validé par le client), parler à la Méryde du jour (carte 101453317), revenir voir Théodoran Ax. La
  récompense est celle de l'étape (XP et kamas par la formule du client, objets du catalogue).
- Une offrande par jour et par personnage : table `AlmanaxOffrandes (Personnage, Quete, Jour)` de world.db,
  écrite quand une quête d'offrande se termine (`QuestLog.QuestCompleted`) et lue par `QuestLog.RepeatAllowed`.

## Le bonus du jour

- Source « almanax » du registre des taux, couche des bonus personnels (comme `bonus_du_jour`, MA.14), donc
  sous le plafond personnel.
- Types de bonus du client lus sur ses textes : 1 XP, 16 butin, 2 XP des métiers (réglages
  `almanax.types_xp`, `almanax.types_butin`, `almanax.types_xp_metier`), 17 « challenges augmentés »
  (`almanax.types_defis`, étape D1b-135b) : la source `almanax_defis` de la couche des défis ajoute
  « bonus des défis réussis × montant du jour » (ex. défis +5 %, jour à +125 % : +6,25 % de plus), hors
  plafond comme les défis, sur l'XP et le butin, avec les mêmes conditions (zone, sous-zone, monstre, race).
  Le bonus de la difficulté du songe, compté avec les défis, est augmenté avec. Une ligne `[Almanax]
  Challenges augmentés` par monstre au journal. Les autres (récolte, gibier, défi en plus, forge,
  percepteurs, montures…) ne sont pas appliqués : `.almanax` le dit ; ils demandent des fichiers d'autres
  chaînes (récolte, butin des combats, défis).
- Conditions : 1 zone, 2 sous-zone, 3 monstre, 4 race de monstre, 5 métier ; une seule suffit. Pour les
  juger, `ContexteTaux` porte maintenant `Monstre`, `Carte` et `Metier`, remplis par `FightRewards` (XP et
  butin, monstre par monstre) et `JobExperience`.

## Réglages et commande

- `almanax.offrande` (oui) : l'offrande se prend ; `almanax.bonus` (oui) : le bonus compte.
- `.almanax` : le jour, la description du bonus (texte du client), ce que le serveur en applique, l'offrande
  et si elle est faite. Textes : `datos/textes_almanax.json`.

## Ce qui manque

- Les Dofus de l'Almanax (Dolmanax : 365 pages de calendrier) : plus tard.
- La salle des Mérydes (101453317) montre toutes les Mérydes placées par `npc_spawns_derived.json`, pas
  seulement celle du jour.
- Le client affiche son calendrier d'après sa date ; aucun message de l'Almanax n'est identifié dans le
  protocole (`izh` est la tempête astrale des songes, pas une date d'Almanax).
