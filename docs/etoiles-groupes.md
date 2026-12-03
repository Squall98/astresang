# Étoiles des groupes de monstres (étape D1b-35)

Code : `Astresang.Server/Astresang/Etoiles/EtoilesGroupes.cs` ; âge du groupe : `MobSpawnManager.MobGroup.NeLe`.
Tests : `Astresang.Tests/Astresang/EtoilesGroupesTests.cs`.

## La règle (ancien jeu officiel)

- Un groupe que personne ne bat gagne **+2 % d'XP et de butin par heure entière** depuis qu'il est apparu.
- **Une étoile tous les 20 %**, **10 étoiles = +200 %** au plus, atteintes en 100 h.
- Ankama a retiré cette règle en 2.51 (avril 2019) ; Astresang la garde. Sources : forum officiel
  « Étoiles groupes » (dofus.com, 1068216), notes de 2.51 « Eliocalypse : Résonance » (via Perplexity, 08/11/2026).
- Un groupe battu disparaît ; celui qui réapparaît est neuf (zéro étoile). Un combat **perdu** ne retire rien au groupe.
- Pas d'étoiles dans les salles de donjon (réglable), ni au kanojedo, ni contre un percepteur, ni en défi.
- Au démarrage du serveur, chaque groupe reçoit un âge au hasard entre 0 et 100 h (réglable), sinon tout le
  monde repartirait de zéro à chaque redémarrage (l'âge n'est pas enregistré dans la base).

## Dans les gains

Source `etoiles` du registre des taux, couche **Monstre** (comme Éclipsé et Ardent, S4.5) : XP et butin, pas les
kamas ni l'XP des métiers. Le bonus est figé au début du combat (`FightEvents.Empieza`) pour chaque combattant du
camp des joueurs, puis oublié au partage (`FightEvents.AlRepartir`) ou à l'annulation. `.taux` pendant le combat
montre « monstre +X % ».

## Ce que voit le joueur

Le client 3.6.10.11 **n'a plus de champ** pour l'âge d'un groupe (message du groupe `lit` : f1 alignement, f2
monstres `lgx`, f3 variantes `lir`, f4 texte, f5 partage du butin ; infobulle `GroupMonsterTooltipInformation` :
lootShare, malus, vagues ; « ageBonus » n'existe plus que pour l'infobulle des ressources). Donc :
- au début d'un combat contre un groupe étoilé, une ligne dans le chat : « ★★★☆☆☆☆☆☆☆ Ce groupe a 3 étoile(s) : +60 % d'XP et de butin dans ce combat » ;
- `.etoiles` (`.stars`, `.estrellas`) : les groupes de la carte, du plus étoilé au moins étoilé.
Afficher les étoiles dans l'infobulle demanderait le mod du client (AstresangFix) : à faire plus tard.

## Réglages (panel, module « Monstres »)

| Clé | Départ | Rôle |
|---|---|---|
| `etoiles.actif` | oui | tout le système |
| `etoiles.pourcent_par_heure` | 2 | bonus gagné par heure |
| `etoiles.plafond` | 200 | bonus le plus haut (10 étoiles) |
| `etoiles.donjons` | non | aussi dans les salles de donjon |
| `etoiles.age_au_demarrage` | oui | âge au hasard au démarrage |
