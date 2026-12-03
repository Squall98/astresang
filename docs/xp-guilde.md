# XP donnée à la guilde (étape D1b-33)

Chaque membre choisit la part de son XP de combat qu'il donne à sa guilde : `.xpguilde 10` (0 à 90 %).
Sans nombre, `.xpguilde` dit la part choisie, le niveau et l'XP de la guilde.

## La règle

- À la fin d'un combat gagné, au partage (`FightEvents.AlRepartir`), après le registre des taux (bonus,
  défis, groupe) : la part choisie est **retirée** du gain du personnage ; l'écran de fin de combat montre
  ce qui reste. Une seule fois, rien n'est compté deux fois.
- La guilde reçoit **10 %** de ce qui est donné, moins quand le personnage dépasse de loin le niveau de la
  guilde (table de Dofus 2, `GuildsManager.XpPerGap`) : écart > 10 : 8 %, > 20 : 6 %, > 30 : 4 %,
  > 40 : 3 %, > 50 : 2 %, > 60 : 1,5 %, > 70 : 1 %. Le niveau de guilde compte pour 10 niveaux de
  personnage (guilde niveau 1 = 10).
- Niveaux 1 à 20 (la fenêtre du client et ses récompenses de niveau vont jusqu'à 20). Paliers de départ :
  la table d'XP des personnages aux niveaux 10, 20 … 190 (niveau 2 = 19 200, niveau 20 = 2 054 975 000).
  Un niveau gagné n'est jamais retiré, l'XP s'arrête au dernier palier.
- Montée de niveau : un message « Votre guilde X passe au niveau N ! » et la tête de la fenêtre mise à jour
  pour les membres en ligne.

Dofus 3 (refonte des guildes de la 3.4, client 3.6) n'a plus ce don : la guilde y monte par les missions
de guilde (phase 3, D3-22). Le client garde un bouton `btn_changeGuildXP` que plus rien n'appelle : le choix
passe donc par la commande.

## Réglages (module « Guilde : XP donnée »)

| Clé | Départ | Sens |
|---|---|---|
| `guilde_xp.actif` | oui | le don existe |
| `guilde_xp.pourcent_max` | 90 | part la plus haute |
| `guilde_xp.ecart_niveau` | oui | réduction selon l'écart (non : la guilde reçoit tout le don) |
| `guilde_xp.niveau_max` | 20 | niveau maximal |
| `guilde_xp.paliers` | table ci-dessus | XP de chaque niveau à partir du 2, séparés par des virgules |

## Message et base

- `jhh` (tête de la fenêtre de guilde) : f5 palier du niveau, f6 XP de la guilde, f9 palier suivant (f7 : kamas de guilde)
  (`GuildUI.m_expLevelFloor`, `m_experience`, `m_expNextLevelFloor` ; longs dans `jhh`), omis pour une
  guilde neuve comme dans la capture. Construit par `ServiceXpGuilde.Entete`.
- world.db : `GuildeXpDonnee (Personnage, Pourcent)` ; l'XP et le niveau dans `Guilds.Experience`,
  `Guilds.Level` ; ce que chaque membre a apporté dans `GuildMembers.Experience`.

Code : `Astresang.Server/Astresang/XpGuilde/`. Tests : `Astresang.Tests/XpGuilde/`.

## Avec la part du familier (D1b-10)

Depuis D1b-10, la part de la guilde se calcule sur le gain du registre des taux (`Reparto.ExperienciaDelMotor`, `Astresang/Commun/PartsXp.cs`), comme celle du familier : jamais sur ce que l'autre part a laissé, et jamais plus que ce qui reste au personnage. Voir `docs/xp-familiers.md`.

## Ce que le niveau donne (D1b-73)

Récompenses de niveau du client (`GuildLevelRewards`) : hall au 1, salle des marchands au 2, onglets de coffre aux 3, 7
et 11 (branchés : `docs/coffre-guilde.md`), pods pour tous les membres aux 5 (1 000), 12 (2 000) et 19 (3 000),
nouvelles marchandises au 9 et 13, entraînement au 17, évolutions du hall. Les pods sont calculés par
`EffetsNiveauGuilde.BonusPodsDe` (réglage `guilde_xp.pods`) et ajoutés au poids maximal par
`Managers/PodsPersonnage.cs`, le seul calcul des pods du serveur (étape D1b-86 : `pods.base` 1000 + `pods.par_force`
5 × force + bonus de guilde ; envoyé à la connexion, à chaque geste d'inventaire et aux membres en ligne quand la
guilde monte de niveau ; étape D1b-91 : aussi tout de suite en entrant dans une guilde, en la quittant, en étant
exclu ou en la dissolvant, et les pods de l'équipement porté — effets `pods.effets_ajout` 158 et `pods.effets_retrait`
159, panoplies comprises — s'ajoutent au maximum ; la fiche les montre à part, champ 7 de la caractéristique 40). Textes :
`datos/textes_xp_guilde.json`.

## En-tête de la fenêtre (corrigé par D1b-122)

`jhh` : f5 palier du niveau, f6 XP, f7 kamas de guilde, **f9 palier suivant** (lu dans
`GuildUI.OnGuildInformationGeneral`). Avant, le palier suivant partait en f7 et 50 à 410 en f9 : barre fausse.
