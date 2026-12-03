# Les avis de recherche (étape D1b-38)

## Comme l'officiel

Lu dans les guides de la base Dofus 3.7 (« Avis de recherche », « On recherche Culbutoeuf », « On recherche Ganos ») :
un avis est une **quête** « On recherche X » (catégorie 6 du catalogue, 82 quêtes). On la prend sur une affiche de
milice ; le recherché se montre **dans une zone qui lui est propre** ; on le bat ; on le **livre à la milice** ; la
quête donne la prime (ses objets : avis-jetons 13052, kamas de glace 11196 à Frigost). Battu, il **disparaît plusieurs
heures** ; battu sans que personne dans le combat n'ait l'avis, il **revient tout de suite**.

## Sur Astresang

- **Les avis** : `datos/avis_recherche.json`, fabriqué par
  `developpement/D1b-38-avis-de-recherche/essais/faire_avis.py` (catalogue des quêtes, monstres `isBounty`, guides) :
  79 avis sur 82 (Comte Harebourg 630, les Guman 1434 et Atcham 1714 écartés : monstre introuvable ou objectifs
  d'une autre forme). Pour chacun : la quête, le monstre, l'objectif « neutraliser », l'objectif « livrer » et la carte
  de la milice, les cartes de sa zone.
- **Prendre un avis** (étape D1b-104) : cliquer son **affiche** dans la salle des recherchés de la milice (la quête
  officielle démarre, avec ses conditions ; journal `[Quêtes] La quête N commence au clic sur un élément`). Les 98
  affiches des 79 avis sont dans `affiches` du même fichier (`{carte, element, quete, document, x, y}`), liaison
  « Starts » du moteur des quêtes : l'affiche n'est cliquable que tant que l'avis n'est pas pris. Relevé : les affiches
  « Wanted » des cartes (graphismes du client) appariées à l'œil au portrait du document de chaque avis
  (`developpement/D1b-104-avis-de-recherche-les-affiches-des-milices/essais/faire_affiches.py`) ; à Frigost, les tableaux d'avis n'ont pas de portrait : avis
  donnés dans l'ordre, marqués `provisoire`. `.avis liste [page]` reste à tous ; `.avis prendre <n°>` est gardé au staff
  (droit `avis.droit_prendre`) pour un avis qui a une affiche.
- **Le document d'abord** (étape D1b-135b, `DocumentAvis.cs`) : comme l'officiel, le clic sur l'affiche (`iwo`) ouvre le
  document « On recherche X ! » (`kkt { f2: document }`) ; son bouton « Se mettre en quête » envoie `ido { f1: quête }`
  (relevé avec le vrai jeu le 23/11/2026) et donne l'avis, seulement si ce joueur vient d'ouvrir ce document sur cette
  carte (un `ido` forgé est refusé et noté). Condition non remplie (niveau, alignement) : le joueur lit « Impossible de
  prendre cet avis… » (avant : rien). Réglage `avis.document_d_abord`.
- **Le recherché** : au démarrage, chaque recherché est posé (`MobSpawnManager.SpawnNamed`) sur une carte au hasard de
  sa zone (pas une salle de donjon, pas une carte vetée, avec de la place). `.avis` dit s'il est dans sa zone ou dans
  combien de minutes il revient (réglage `avis.montrer_position` : la position exacte).
- **Le battre** : liaison « Beat » du moteur des quêtes sur l'objectif « neutraliser » (fermé par `QuestWatcher`,
  pour chaque joueur du combat qui a l'avis). Un message dit où le livrer.
- **Le livrer** : arriver sur la carte de la milice (accroche « carte affichée ») ferme l'objectif « livrer » ; la
  quête finie paie sa récompense. Les avis dont le catalogue ne donne pas de carte (« devant la milice ») sont livrés
  au même combat.
- **Son retour** : `avis.reapparition_minutes` (180) si un chasseur de l'avis était dans le combat, sinon
  `avis.reapparition_sans_chasseur_minutes` (0), sur une nouvelle carte de sa zone.

## Réglages (module « Monstres » du panel)

| Clé | Défaut | Sens |
|---|---|---|
| `avis.actif` | oui | les recherchés se montrent ; `.avis` répond |
| `avis.reapparition_minutes` | 180 | retour après une capture |
| `avis.reapparition_sans_chasseur_minutes` | 0 | retour après un combat sans chasseur de l'avis |
| `avis.montrer_position` | non | `.avis` donne les coordonnées du recherché |
| `avis.lignes_liste` | 15 | avis par page de `.avis liste` |
| `avis.affiches` | oui | cliquer une affiche de milice donne son avis (au démarrage) |
| `avis.document_d_abord` | oui | cliquer l'affiche montre d'abord le document de l'avis ; son bouton « Se mettre en quête » donne l'avis (non : le clic donne l'avis tout de suite) |
| `avis.droit_prendre` | `quetes.modifier` | droit pour `.avis prendre` quand l'avis a une affiche (vide : tous) |

Textes : `datos/textes_avis_recherche.json` (fr, es, en).

## Pas encore comme l'officiel

- Pas de **personnage suiveur** : le recherché capturé n'accompagne pas le joueur ; la livraison se fait en arrivant
  sur la carte de la milice, sans parler au geôlier (les PNJ des prisons ne sont pas posés sur ces cartes).
- Pas d'état **« Alliés de circonstance »** (malus de vitalité et de puissance par monstre qui accompagne le recherché) :
  le recherché se montre seul.
- Pas de **prison** où voir les recherchés livrés, pas de **gardien soudoyé** (500 kamas) : `.avis` dit à la place si
  le recherché est dans sa zone.
- À Frigost, l'avis donné par chaque **tableau** (sans portrait) est provisoire.
