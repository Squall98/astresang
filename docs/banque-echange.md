# Banque et échange entre joueurs (étape D1b-14)

Code : `Astresang.Server/Astresang/Banque/` et `Astresang.Server/Astresang/Echange/`, un appel dans
`Handlers/NpcHandler.cs` (le banquier). Tests : `Astresang.Tests/Astresang/BanqueEchangeTests.cs`.
Messages par l'aiguillage du socle 1b (`docs/socle-1b.md`), avec ses **routes partagées** :
`RouteMessage.Prend` (le même `kcr` sert au coffre, à l'atelier, à la commission, à la banque et à
l'échange ; chaque route ne le prend que si sa fenêtre est ouverte, sinon il suit son chemin d'avant).

## D'où vient le sens des messages

Les captures du jeu officiel (242 fichiers) ne sont plus sur ce PC. Le sens vient de la **lecture du
client** avec REA (outils de `missions/essai-rea-client/outils`, résultats dans
`developpement/D1b-14-…/essais/rea/echange.c`) : on suit chaque message jusqu'à la fenêtre qui l'écoute.

| Code | Gestionnaire du client → fenêtre | Champs |
|---|---|---|
| `kfz` | service des échanges → `bjj` (j'ai demandé) / `bjk` (on me demande) | f1 demandeur, f2 cible, f4 type (1 seulement : sinon ignoré) |
| `kha` | type 1 → ouvre `ExchangeUI` avec les deux personnages de `kfz` ; type 4 → stockage | f1 type |
| `kfb` | `ExchangeUI.OnExchangeObjectListAdded` | f1 objets, f2 « c'est l'autre » |
| `kex` | `OnExchangeObjectListModified` | f1 « c'est l'autre », f2 objets |
| `kfs` | `OnExchangeObjectRemoved` | f1 uid, f2 « c'est l'autre » |
| `kcm` | `OnExchangeObjectListRemoved` (pas utilisé) | f2 uids |
| `ket` | `OnExchangeKamaModified` | f1 kamas, f3 « c'est l'autre » |
| `keq` | `OnExchangePodsModified(f3, f1, f2)` | f1, f3 : pods (l'ordre portés / maximum est une déduction), f2 « c'est l'autre » |
| `kgt` | `OnExchangeIsReady` | f3 prêt, f4 qui |
| `khd` | f3 = 11 → `OnExchangeLeave(f1)` | f1 réussi, f3 11 |
| `kbl` | envoyé par le client (`emq`) | f1 cible, f2 métier (commission), f3 type (10/11 : commission) |
| `ivo` | `BankStorageUI.OnKamasUpdate` | f1 kamas de la banque |
| `iwb` | inventaire du stockage (`ems.zua(f2, f1)`) | f1 objets, f2 kamas |

Les messages d'objets, de kamas (`kee`), de prêt (`kep`, `kgt`) et de fermeture (`kla`, `khd`) sont
ceux de la commission de forgemagie, mesurés sur capture (`docs/interactives.md` § 10.4).

## Banque

- Par **compte** : tables `BanqueObjets (Uid, Compte, Gid, Quantite, Effets)` et `BanqueKamas (Compte,
  Kamas)` de la base du monde (créées au premier usage). Un objet est dans la banque OU dans un sac.
- Ouverture chez un banquier (`Banque.Banquiers` : les 8 modèles de PNJ qui ont la réponse « Je
  voudrais consulter mon coffre ») : cette réponse est mise en tête de la conversation, et la choisir
  ferme la conversation (`kld`) puis ouvre `kci { f1: 2147483647, f3: 16 }` (mesuré) et `iwb`.
- `kcr` : le sens se lit à l'endroit où est l'objet (comme le coffre). Seuls les objets du sac.
  Une pile partagée : la part qui bouge prend un uid neuf.
  Dépôt d'un objet dont une pile identique (même modèle, mêmes effets, lignes cachées comprises) est
  déjà en banque : il s'y ajoute (officiel, étape D1b-48 ; réglage `banque.regrouper_piles`, oui par
  défaut). La banque reçoit `itd` avec la quantité totale de la pile, le sac `ivj` avec ce qui lui
  reste (`iua` additionnerait : 37 − 10 affichait 64, D1b-17) ou `ium` s'il ne reste rien.
- `kee` : positif = déposer, négatif = retirer ; `ivf` (sac) et `ivo` (banque) en retour. Les deux
  montants changent dans une seule transaction SQLite.
- Garde : `GenreTransaction.Banque` (objet lié au personnage refusé, lié au compte permis).
- Prix d'ouverture de l'officiel : 1 kama par objet différent du coffre, pris dans le sac puis dans la banque (réglage `banque.prix_par_objet`, 0 = gratuit) ; pas assez : le coffre ne s'ouvre pas et le joueur lit pourquoi. Pas de niveau minimum (l'officiel n'en a plus).

## Échange

```text
demander   C kbl { f1: l'autre, f3: 1 }     S kfz { f1, f2, f4: 1 } aux deux, hlm au demandeur
           C keu { f2: l'autre }            (menu du joueur du vrai client 3.6 : « Proposer un échange », D1b-206) même suite
refuser    C kla (l'un ou l'autre)          S khd { f3: 11 } + hlm aux deux
accepter   C kgi (la cible)                 S kha { f1: 1 } aux deux, puis keq (pods) de chacun aux deux
objet      C kcr { f1: ±n, f2: uid }        S kfb / kex / kfs, f2 « c'est l'autre » chez l'autre
kamas      C kee { f1: total }              S ket { f1, f3 }
prêt       C kep { f1, f2: étape }          S kgt { f3, f4: qui } aux deux
fin        les deux prêts                   S khd { f1: 1, f3: 11 } + ivx + ivf + hlm à chacun
```

- Refusé d'emblée : l'autre absent, pas sur la carte, déjà occupé (échange, commission, banque,
  combat), ou la garde dit non (restrictions de l'un des deux comptes).
- Un objet lié est refusé dès qu'on le pose. Toute offre qui bouge remet les deux « prêts » à non.
- À la fin : l'offre est relue en base (un objet parti entre-temps annule tout), la garde vérifie
  les deux sens, puis **une transaction SQLite** : une pile donnée entière change de propriétaire
  (même ligne, même uid, mêmes effets : lignes cachées intactes), une pile partagée arrive sous un
  uid neuf avec la même chaîne d'effets ; kamas réécrits pour les deux. Puis `GardeTransactions.Conclure`.
- Quitter le monde ferme l'échange (accroche `SortieDuMonde`).

## Boutons « Transférer » (étape D1b-67)

Lus dans le client avec REA (`AbstractStorageUI.OnTransfer*` → comportements `BankBehavior`,
`BankPlayerInventoryBehavior`, `ExchangeBehavior` → actions du bus → frame `emq` ; pseudo-code dans
`developpement/D1b-67-…/essais/rea/`). Code : `Astresang/Echange/ProtocoleTransfert.cs`.

| Bouton | Message | Champs |
|---|---|---|
| sac → banque / offre : tout | `kez` | vide |
| sac → banque / offre : existants (même modèle déjà de l'autre côté) | `kgx` | vide |
| sac → banque / offre : visibles, sélection | `kdd` | f1 (rep, rangé) : uids |
| banque → sac : tout ; échange : tout reprendre | `kcg` | vide |
| banque → sac : existants | `kck` | vide |
| banque → sac : visibles, sélection | `kcz` | f2 (rep) : uids |
| banque → sac : ingrédients d'une recette | `kfv` | f1 (rep) { f2 : uid, f3 : quantité } |

Chaque objet passe par le chemin d'un double-clic (garde, uid, pile partagée) et reçoit les mêmes
réponses ; un objet refusé reste en place (un seul message au joueur). Plafond : réglage
`banque.transfert_max` (800, comme le client).

## Changement de carte

Accroche `CarteAffichee` : un joueur qui arrive sur une autre carte que celle de son échange (ou de sa
demande) l'annule chez les deux ; rien n'a été écrit, rien ne bouge. Même chose pour la banque ouverte
(fermée). Filet : à la conclusion, les deux doivent être sur la carte de l'échange et hors combat.

## Pas encore fait

- Les boutons « Transférer » ne sont pas vus à l'écran (ESSAIS-BETA).
- Les textes de la banque (« pas assez de kamas ») sont encore dans le code (`Banque.TextePasAssez`).
