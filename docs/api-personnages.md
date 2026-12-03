# API des personnages (panel, étape DP-12)

Sous `/admin/v1/personnages`, derrière la clé de service et la session du staff, comme le reste de l'API d'administration (`docs/api-comptes.md`).
Code : `Astresang.Server/Admin/Personnages/` (`RoutesPersonnages`, `MagasinPersonnages`, `EnJeu`).

| Route | Droit | Corps | Ce que ça fait |
|---|---|---|---|
| `GET personnages?q=&n=` | `joueurs.consulter` | | Nom (une partie) ou numéro ; sans `q`, les derniers connectés. Ceux en jeu d'abord (`enLigne`, `enCombat`). |
| `GET personnages/{id}` | `joueurs.consulter` | | La fiche lue dans `world.db` (`fiche`), plus `enLigne`, `enCombat`, `enDirect` (niveau, kamas, carte, case, expérience de la session) et `destinations`. |
| `POST personnages/{id}/objet` | celui de `.item` (`objets.donner_courant` ou `objets.donner_rare`) | `{ gid, quantite, jets }` | `jets` : `parfait` (le plus haut, comme `.item`, par défaut) ou `aleatoire` (comme un craft). |
| `POST personnages/{id}/niveau` | `progression.modifier` | `{ niveau }` | Comme `.niveau` : expérience au plancher, capital ajusté. |
| `POST personnages/{id}/experience` | `progression.modifier` | `{ montant }` | En plus ou en moins ; le niveau suit l'expérience. |
| `POST personnages/{id}/kamas` | celui de `.kamas` (`monnaies.donner` ou `monnaies.grosse_somme`) | `{ montant }` | En plus ou en moins, jamais sous zéro ; la petite somme compte dans le cumul du jour. |
| `POST personnages/{id}/caracteristiques` | `progression.modifier` | `{ vitalite, sagesse, force, intelligence, chance, agilite }` | Les caractéristiques de base données (0 à 10 millions). |
| `POST personnages/{id}/deplacer` | `deplacements.joueur` (`deplacements.soi` pour un de ses personnages) | `{ carte, cellule }`, `{ x, y }` ou `{ vers: incarnam \| sauvegarde }` | `{ x, y }` : la carte d'extérieur à ces coordonnées (le monde principal d'abord). |
| `POST personnages/{id}/objets/{uid}/forge` | `objets.modifier` | `{ effets: [{ effet, valeur }], parfait }` | Les valeurs des lignes ; un effet absent est ajouté ; `parfait` : chaque ligne au plus haut du modèle. Les dés d'une arme ne bougent pas. |
| `POST personnages/{id}/combat/gagner` | `combats.gagner` | `{ camp: bleu \| rouge }` | Par les outils du staff en jeu (D1a-15), gains normaux. |
| `POST personnages/{id}/combat/annuler` | `combats.annuler` | | Ni gagnant ni gain, chacun rentre sur sa carte. |

**En jeu ou non.** Si le personnage a une session, le geste se fait dans sa session, à son tour (`GameSession.UnoCadaVez`, 5 s au plus), puis il est
sauvegardé et envoyé à son écran ; jamais pendant un combat (409 `en-combat`). Sans session, il s'écrit dans `world.db` ; il le trouve à sa prochaine
connexion. Un personnage qui se connecte pendant le geste : 409 `occupe`, rien d'écrit (sa copie en mémoire écraserait l'écriture).
Un objet **porté** ne se forge pas en jeu (409 `objet-porte`) : ses bonus sont déjà dans la fiche du joueur ; déconnecté, si.

**Journal.** Chaque geste passe par `ApiAdmin.GesteAsync` : droit, rang du compte visé, 2FA et deuxième membre du staff s'il en faut, ligne au journal
du staff (`personnage.objet`, `personnage.niveau`, … ; `.echec` s'il rate) avant le geste, puis une ligne au journal d'activité
(`admin.character.*`). Un don (objet, kamas en plus) part aussi vers les alertes du staff (`JournalStaff.Don`).

**Codes.** 400 demande mal faite ou carte/objet inconnu, 403 droit ou rang, 404 personnage ou objet absent, 409 en combat, occupé, objet porté, pas en combat,
422 objet pas créé, 202 en attente d'un deuxième membre du staff, 428 2FA à redemander.
