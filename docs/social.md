# Amis, contacts, ennemis, ignorés et suivi dans le groupe (étapes D1b-31, D1b-72 et D1b-133)

Code : `Astresang.Server/Astresang/Social/` (routes déclarées par l'aiguillage du socle 1b, aucune ligne
dans `GameNodeProxy`). Tests : `Astresang.Tests/Astresang/SocialTests.cs`.

## Ce que voit le joueur (comme Dofus 3)

- Fenêtre « Amis » (raccourci à choisir dans Options › Raccourcis › Menus, « Afficher la liste d'amis ») :
  - **Contacts en jeu réciproques** : les comptes qui se sont ajoutés l'un l'autre. En ligne : le personnage,
    son niveau, sa classe, « disponible », sa guilde et ses points de succès. Hors ligne : le pseudo du compte seul.
  Le bouton « rejoindre en spectateur » ne paraît que si l'ami est en combat ; il répond « impossible » (pas de mode
  spectateur pour les joueurs).
  - **Contacts en jeu** : ajoutés d'un seul côté ; on ne voit rien de l'autre (ni en ligne ni son personnage).
  - **Contacts en jeu bloqués** : les ennemis (gardés en base) et les ignorés (pour la session seulement :
    le client n'a aucun message pour recharger cette liste).
- On ajoute, bloque ou ignore par le **nom d'un personnage** ou par **pseudo#tag** du compte. Le tag est les
  quatre derniers chiffres du numéro du compte (le client refuse un tag qui n'a pas quatre caractères).
- À la connexion d'un ami réciproque : « Pseudo (Personnage) est en ligne. » chez chacun de ses amis connectés,
  et « Tu as N contact(s) réciproque(s) connecté(s) » chez celui qui arrive (l'avis rejoué de la capture,
  « 5 contacts », est retiré de `content/world/entry.json`).
- Un joueur bloqué ou ignoré ne peut plus écrire en privé (« X t'ignore et ne reçoit plus tes messages ») ni
  inviter en groupe (« impossible de l'inviter »).
- Groupe : celui qui rejoint suit le chef (« Tu suis le déplacement de X », le chef lit « X suit ton
  déplacement ») ; « Suivre ce membre » dans le menu d'un membre ; l'icône de suivi sur la ligne du membre
  et sa position sur la carte (boussole), tenue à jour toutes les 2 s ; « Ne plus suivre » l'enlève. Le suivi
  s'arrête seul quand l'un des deux quitte le groupe ou le jeu.

## Les messages (client 3.6.10.11, lus dans le client : carte + REA)

| Sens | Code | Sens du message |
|---|---|---|
| C→S | `knm`, `kno`, `kny` | les trois listes (FriendsUI.RefreshData, à l'ouverture puis régulièrement ; aussi après le chargement du personnage). Ce sont les « demandes de fiche » vues ~500 fois jusqu'au 16/10. |
| S→C | `kqg { f1 kqm* }` | amis (contacts réciproques) |
| S→C | `koj { f2 kpr* }` | contacts à sens unique |
| S→C | `koi { f2 kph* }` | ennemis (f1 n'est pas lu par le client) |
| C→S | `koq { f2 lgf }` → `koh { kpr }` ou `knn { f2 kqm }` | ajouter un contact ; réciproque : ami des deux côtés |
| C→S | `kog { f2 compte }` → `kpi { f1 vrai, f2 lfi }` | retirer un contact ou un ami |
| C→S | `kok { f1 lgf }` → `knt { f1 kph, f2 kph }` | bloquer (ennemi) |
| C→S | `kqd { f1 compte }` → `knk { f3 kni { f1 lfi } }` | débloquer |
| C→S | `kpa { f1 lgf, f2 motif }` → `kpy { f1 kpw { f1 kph } }` | ignorer (session) |
| C→S | `kpl { f1 compte }` → `kox { f1 kov { f1 lfi } }` | ne plus ignorer |
| C→S | `imr { f1 membre, f2 groupe, f3 tous }` | suivre un membre (tous : le chef fait suivre tout le groupe) |
| C→S | `ikx { f2 membre, f3 groupe }` | ne plus suivre |
| S→C | `ikf { f1 groupe, f2 membre, f3 vrai, f4 suit }` | icône de suivi (f3 faux : le client ignore le message) |
| S→C | `lsd { f2 2, f3 lsa { f1 membre, f3 actif }, f4 lfe { x, y } }` | position du membre suivi sur la carte (type 2 = groupe) |

| C→S | `kal { f2 personnage }` → `lqn` 1/57 | rejoindre un ami en spectateur : refusé (D1b-133) |

`lgf` = `{ f1 genre, f2 lgd, oneof f3 lgd { f1 pseudo, f3 tag } | f4 lgc { f1 nom du personnage } }` ; le client
met le nom en minuscules. `lfi` = `{ f1 pseudo, f2 tag }`. `kqm` = `{ f1 compte, f5 kqk (absent : hors ligne),
f6 état, f7 lfi }`, `kqk` = `{ f1 lcf { f1 statut 1 = disponible }, f5 niveau, f6 guilde (bloc de guilde), f8 points de
succès, f9 classe, f11 id, f12 havre-sac ouvert aux amis (jamais mis), f13 sexe, f14 nom }`. État (`f6`) : 0 hors ligne,
1 en jeu, 2 en combat (`FriendsUI.BindMutual` montre le bouton spectateur si et seulement s'il vaut 2).
`kph` = `{ f1 lfi, f4 compte }`. Messages d'information : 0/143, 0/197, 1/211, 1/381, 1/208, 0/1661 à 0/1664.

## Données

`world.db` › `ContactsSociaux (Compte, Cible, Genre 1 contact | 2 ennemi | 3 statut masqué | 4 pas d'avis de connexion | 5 avis de niveau | 6 avis de succès | 7 avis de mort (3 à 7 : cible 0), AjouteLe)`, créée seule
(migration « social-1 »). 200 au plus par liste (limite du client). Ignorés et suivis : en mémoire.

## Les réglages sociaux du client (étape D1b-72)

Les cinq messages de réglage sont des cases à un booléen (REA : `essais\rea\social.c`, `amis.c`) :

| Message | Sens | Ce que fait le serveur |
|---|---|---|
| `kon` | « Masquer mon statut » (`FriendsUI`, case `chk_hideStatus`) | **Pris en compte** : gardé dans `ContactsSociaux` (genre 3, cible 0). Ses amis le voient hors ligne et ne reçoivent plus « … est en ligne ». |
| `koe { f1 }` → `knl` | « me prévenir quand un ami se connecte » (`warnOnFriendConnect`) : **pris en compte** (allumé d'origine ici) |
| `knc { f1 }` → `kod` | niveau d'un ami ou d'un membre de guilde : gardé, rendu au jeu ; le serveur n'a pas cet avis |
| `kpb { f1 }` → `kof` | succès d'un ami ou d'un membre de guilde : gardé, rendu au jeu ; le serveur n'a pas cet avis |
| `koc { f2 }` → `kpe` | mort en mode hardcore : gardé, rendu au jeu ; pas de mode hardcore ici |

Le jeu renvoie les quatre à chaque connexion depuis des options fausses d'origine : comme pour le statut, cet envoi
ne change rien, le serveur répond l'état gardé (réglage `social.statut_ignorer_envoi_connexion`).

## Pas encore fait

- Avis de niveau et de succès d'un ami : messages du serveur pas identifiés.
- Alliance et ligue des amis : vides (ces systèmes n'existent pas sur le serveur).
- Rejoindre le havre-sac d'un ami : `jbn { f2 personnage }` ; le serveur n'a pas de permission de visite, la case
  `kqk` f12 reste fausse et le jeu cache le bouton.
