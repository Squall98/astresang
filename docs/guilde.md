# Guilde : boutons, droits et messages (étape D1b-122)

Code : `Handlers/GuildHandler.cs` + `Astresang/Guilde/` (droits, boutons, entrée en jeu, réglages, textes),
`Network/GuildProtocol.cs`, `Managers/GuildStore.cs`. Tests : `Astresang.Tests/Guilde/`.
Le coffre : `docs/coffre-guilde.md`. L'XP : `docs/xp-guilde.md`.

Tout ce qui suit a été lu dans le client 3.6.10.11 (carte du client + REA,
`developpement/D1b-122-guilde-et-coffre-lot-j16/essais/rea*/`), puis joué avec le jeu quand c'est dit au bilan.

## Ce que le client envoie

| Code | Bouton | Champs |
|---|---|---|
| `jjn` | « Inviter dans ma guilde » (clic droit sur un joueur) | f2 personnage |
| `jiz` | répondre à une invitation, ou l'annuler quand on a invité | f1 oui (absent : non) |
| `jho` | exclure un membre ; partir si c'est soi | f1 personnage |
| `jgv` | donner un rang | f2 personnage, f4 rang |
| `jct` / `jck` | modifier un rang / ses droits | le rang / f1 droits, f2 rang |
| `jcv` / `jcn` / `jcu` | créer / supprimer / ranger les rangs | … / f1 rang, f2 remplaçant / f1 (rep) rangs |
| `jlw` | postuler | f11 texte, f13 guilde (les autres chaînes décrivent le poste du joueur : jamais lues) |
| `jmo` / `jlv` / `jlu` | changer / retirer / voir sa candidature | f2 guilde, f3 texte / rien / rien |
| `jlt` | répondre à une candidature | f1 oui, f2 personnage |

## Ce que le client fait de ce qu'il reçoit (les pièges)

- **`jgw` annonce « vous venez d'intégrer la guilde »** et fait redemander la fenêtre : seulement à l'entrée
  dans la guilde. Renvoyé à chaque ouverture de fenêtre, il bouclait sans fin (fenêtre vide, chat inondé).
  À la connexion : `jhe`.
- **`jco` avant `jgw` ou `jhe`** : le rang du joueur est cherché dans la liste des rangs déjà reçue ; sinon
  aucun droit.
- **`jgu` remplace toute la liste des membres** : un seul message, un f1 par membre.
- **`jgz`** met à jour un membre ; si c'est le joueur, ses droits changent tout de suite.
- **`jhh`** : f3 niveau, f5 palier du niveau, f6 XP, f7 kamas de guilde, f9 palier suivant, f10 membres.
  Le 50 (niveau 1) et le 410 (niveau 7) des captures sont le f9 (XP officielle), pas un maximum de membres.
- **`jin` / `jij`** : 1 envoyée, 2 refusée ou annulée, 3 entré (des deux côtés, sinon l'attente reste).
- **`jly`** : 0 ajoutée, 1 retirée, 2 changée ; **`jmp`** la réponse au candidat ; **`jls`** la pastille.
- **`jhq` f1** refus de fondation : 1 nom invalide, 2 déjà une guilde, 3 nom pris, 6 condition, 10 échec.
- **`jil`** : f1 général, f2 missions, f3 raids, f5 coffre.
- Le client écrit 350 en dur comme maximum de membres (`GuildCardUI.UpdateInformation`).
- Qui regarde le coffre (`jlo` liste, `jlq` arrive, `jlg` part) : le client 3.6 range la liste mais ne
  l'affiche nulle part (seules ces trois fonctions touchent son champ).

## Les droits (données du client, `GuildRights`)

1 rangs et droits généraux inférieurs au mien · 2 gérer le coffre · 5 recrutement · 6 candidatures et
invitations · 13 exclure · 14 notes des autres · 26 attribuer des rangs inférieurs au mien · 38 achats ·
droits du coffre : `docs/coffre-guilde.md`.

Règles (devblog officiel « coffre de guilde, journal, notes, droits et rangs ») : le maître a tout ; les
autres n'agissent que plus bas qu'eux ; chacun change sa note (60 caractères) ; seul le maître donne sa place.
Deux choix d'Astresang : on ne donne pas un droit qu'on n'a pas, et l'ancien maître prend le rang juste sous
le sien (le devblog ne le dit pas).

Rien n'est fermé de ce qui marchait (décision du 23/11/2026) : avant les droits des rangs, tout membre
invitait, traitait les candidatures et achetait un oracle. Tant que `guilde.entrees_et_achats_pour_tous` est à
oui (départ), les droits 6 et 38 valent pour tout membre ; à non, seulement pour les rangs qui les ont.

## Réglages (panel, module « Guilde »)

`guilde.membres_max` 350 · `guilde.invitation_secondes` 300 · `guilde.note_max` 60 · `guilde.nom_de_rang_max` 30 ·
`guilde.rangs_max` 50 · `guilde.candidature_max` 2000 · `guilde.entrees_et_achats_pour_tous` oui. Textes : `datos/textes_guilde.json` (fr, es, en).
