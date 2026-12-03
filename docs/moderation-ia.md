# La MJ-IA (modération par IA) côté serveur

Étapes D4-23 (moteur, dépôt `Astresang-IA`) et D4-24 (branchements). Décisions RF.21, S7.26, S7.33, S7.35, S7.36.

## En bref

- **Éteinte au départ** : réglage `moderation_ia.actif` (panel › Sanctions et signalements › Décisions de l'IA › Réglages).
  Éteinte, rien n'est donné au moteur et rien de ce qu'il renvoie n'est appliqué ; les filtres classiques du chat restent actifs.
- Code : `Astresang.Server/Admin/Moderation/` ; base `bases\moderation_ia.db` (file, décisions, gestes Discord, curseurs).
- **Jamais de bannissement** : les seules actions sont `masquer, muet, mise_en_attente, gel_compte, alerte_staff, alerte_urgente`.

## Ce que lit l'IA (S7.26)

- Lignes **publiques** du chat (`chat.db`) que le filtre classique a trouvées douteuses (`moderation_ia.etats_douteux` :
  masque, lien, mot, flood) ou qui contiennent un mot douteux (`moderation_ia.mots_douteux`) ou un numéro de téléphone.
  La lecture part du moment où la MJ-IA est allumée (rien de l'historique n'est jugé après coup).
- Messages joints à un **signalement** (privés compris, ceux du compte signalé) : `moderation_ia.prives_signales`.
- Messages douteux des salons publics de **Discord**, envoyés par le bot (Sentinelle, `Modules/Moderation/ia.py`).
- Un message privé non signalé n'est **jamais** lu.

## La porte de l'IA

`http://127.0.0.1:<port admin + moderation_ia.decalage_port (11)>/ia/v1/` (127.0.0.1 seulement).

| Route | Qui | Clé (en-tête) | Ce qu'elle fait |
|---|---|---|---|
| `GET etat` | moteur | `ia-serveur` (`X-Astresang-IA`) | la porte répond, MJ-IA allumée ou non |
| `POST tour` | moteur | `ia-serveur` | messages douteux à juger + niveaux et actions du panel (rien si éteinte) |
| `POST decision` | moteur | `ia-serveur` | `{message, statut, categorie, confiance, minutes, motif, modele, raison}` : le serveur applique |
| `POST discord/message` | bot | `bot-serveur` (`X-Astresang-Bot`) | un message douteux de Discord entre dans la file |
| `POST discord/tour` | bot | `bot-serveur` | gestes à faire : supprimer, exclure, lever |
| `POST discord/taches/{n}` | bot | `bot-serveur` | `{ok, message}` : ce que le bot a fait (3 essais, puis « echec ») |

La clé `ia-serveur` est créée par le serveur lui-même en développement (coffre `astresang/ia-serveur`, personne ne la voit).

## Ce que fait le serveur d'une décision

Le serveur **recalcule le niveau** depuis la catégorie avec ses réglages (`moderation_ia.niveau1..3`) et prend les actions du
niveau (`moderation_ia.actions1..3`, liste fermée ; 2 et 3 mettent toujours en attente, 3 gèle toujours).

| Niveau | En jeu | Sur Discord |
|---|---|---|
| 1 | muet de `muet_min` à `muet_max` minutes (10 à 60) | message supprimé, exclusion courte |
| 2 | mise en attente = `Muet` sans fin, alerte au staff | message supprimé, exclusion `discord_attente_minutes` (28 jours au plus) |
| 3 | mise en attente + `CompteGele`, alerte urgente | idem ; **les deux côtés** si le compte est lié (`deux_cotes_niveau3`) |

Chacun chez soi (S7.35) : une faute en jeu ne touche pas Discord, et l'inverse, sauf au niveau 3.
Restrictions posées avec la source `mjia:<n° de décision>`. **Pas de levée automatique** (S7.36) : le staff lève.

## Le panel

`/admin/v1/moderation-ia/` : `resume`, `decisions?quoi=a_valider|actions|a_juger|incertaines&compte=&avant=`, `decisions/{n}`
(texte d'un privé : droit `messages.lire_prives`, lecture notée), `decisions/{n}/lever` et `decisions/{n}/verdict`
(`raison` ou `erreur` ; une erreur lève tout). Droit : `ia.trancher`. Page : `Astresang-Web/Panel/Modules/DecisionsIA`.

## Tests

`Astresang.Tests/Admin/ModerationIATests.cs`.
