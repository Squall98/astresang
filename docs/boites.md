# Boîtes de rangement (onglets d'inventaire du joueur)

Étape D1b-27 (décision IV.18, VD.6). Le « + » des onglets de l'inventaire ouvre la fenêtre « Boîte de
rangement » (nom + icône) ; chaque boîte devient un onglet (`ItemCategoryEnum.Box1` à `Box8`) où le joueur
range des objets de son sac. Gardées par personnage dans `world.db`, renvoyées à chaque entrée en jeu.
Code : `Astresang.Server/Astresang/Boites/`. Tests : `Astresang.Tests/Astresang/BoitesTests.cs`.

## Messages (client 3.6.10.11, lus par REA)

Envois : service de l'inventaire `eqs` (`bbna`, `bbnd`, `bbng`, `bbmu`, `bbmx`) ; réponses : gestionnaires
`eqq` (`bbgq`, `bbha`, `bbgr`, `bbgv`, `bbgx`, `RefreshTagsWhenContentReceived`). Le client garde une seule
demande en cours par geste et attend la réponse : le serveur répond toujours, même pour refuser.

| Sens | Code | Forme | Rôle |
|---|---|---|---|
| C→S | `hlx` | `f1` nom, `f2` icône | créer une boîte |
| S→C | `hlp` | `f3` uuid (vide = refusé) | la boîte créée (le client l'ajoute en dernier onglet) |
| C→S | `hme` | `f1 hls` | changer le nom ou l'icône |
| — | `hls` | `f1` uuid, `f2` nom, `f3` icône | une boîte |
| S→C | `hmd` | `f1` uuid | changement accepté (le client applique ce qu'il a demandé) |
| C→S | `hlq` | `f1` uuid (`f2` map<bool,int> jamais rempli) | supprimer |
| S→C | `hlr` | `f1` uuid (vide = refusé) | supprimée |
| C→S | `hmb` | `f1 [hmc]` | ranger des objets ; `hmc` = `f1` uid de l'objet, `f2` uuid de la boîte |
| S→C | `hly` | `f3 [uid]` (`f1`, `f2` non lus) | objets rangés |
| C→S | `hlz` | `f2 [hmc]` (`f1` non rempli) | sortir des objets d'une boîte |
| S→C | `hlv` | `f1 [uid]` (`f2`, `f3` non lus) | objets sortis |
| S→C | `hlm` | `f1 hlk`, `f2 [hma]` ; `hma` = `f1 hlw { f1 [uid] }`, `f2 hls` | toutes les boîtes, dans l'ordre des onglets ; le client vide puis remplit sa liste |

## Règles

- 8 boîtes par personnage (officiel ; le client n'a que 8 onglets), nom de 25 caractères au plus (limite du
  client), icône 1 par défaut. Réglages : `boites.actives`, `boites.maximum`, `boites.longueur_nom`.
- Seuls les objets du sac du personnage se rangent ; un objet parti du sac (vendu, jeté) est oublié de sa
  boîte à l'entrée en jeu suivante. Un objet peut être dans plusieurs boîtes.
- Une boîte qui n'est pas au personnage : rien ne change (et pas de réponse pour la modifier).
- Tables `boites` (uuid, personnage, nom, icône, rang) et `boites_objets` (uuid, uid), créées au premier
  besoin (`CREATE … IF NOT EXISTS`).

## Attention : le `hlm` vide d'ailleurs

L'entrée en jeu (`content/world/entry.json`), l'atelier (`WorkshopHandler`, 3 envois) et la commande d'un
artisan (`CommissionHandler`, 3 envois) envoient un `hlm` **vide** (copié des captures d'un joueur sans boîte).
Pour le client c'est « aucune boîte » : il vide ses onglets. À l'entrée en jeu, le module renvoie la vraie liste
juste après. Pour l'atelier et la commande, ces envois doivent prendre `ServiceBoites.ContenuPour(personnage)`
à la place du corps vide (à faire par l'étape qui a ces fichiers) ; d'ici là, les onglets reviennent à la
connexion suivante (rien n'est perdu côté serveur).
