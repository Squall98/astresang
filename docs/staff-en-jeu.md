# Le staff en jeu : marque [MJ], invisibilité, messages privés bloqués, noms interdits

Étape DP-20 (décisions V.10, S7.14, F2, cahier 2.9 et 5.4). Code : `Astresang.Server/Admin/StaffEnJeu/`.

## La marque [MJ]

- Posée **par le serveur** devant le nom de tout membre du staff qui parle (rôle de staff ou fondateur ; le
  Bêta-testeur n'en est pas) : canal de la carte et autres canaux (`kti` f4, `ChatHandler`), ancien chat `kqp` (f10),
  messages privés reçus (`kth` f6, `PrivateMessageHandler`). Invisible ou non : elle reste quand il parle (V.10).
- Réglages `staff.marque_active` (oui) et `staff.marque` (« [MJ] »).
- **Essayé en jeu le 08/11/2026** : « [MJ] Essaizero » s'affiche tel quel dans le chat, comme un nom cliquable. Une
  couleur (`<color=#E8A33D>[MJ]</color>`) **casse** le lien que le jeu fabrique autour du nom
  (`<link="player,NOM,id,…">`) et s'affiche en clair : le réglage refuse `<`, `>`, `,` et `"`. Une vraie couleur
  demanderait un patch du mod (AstresangFix).
- Impossible à imiter : la création de personnage revérifie la forme d'un nom du jeu (règle 1 des NamingRules du
  client : `^[A-Z][a-z]+(-[A-Za-z][a-z]*){0,2}$`, réglage `noms.forme_du_jeu`) ; un jeu modifié ne crée pas
  « [MJ]Bob ».
- Qui répond à un message privé du staff écrit au nom affiché : `SessionRegistry.FindByName` retire la marque.

## L'invisibilité (`.invisible [oui | non]`, droit `staff.invisible`)

- Règle « qui voit qui » du socle (`Accroches.AjouterFiltreVisibilite("staff-invisible", StaffEnJeu.Voit)`) : un
  joueur ne voit pas un membre du staff invisible ; **le staff le voit** ; lui voit tout le monde.
- Les listes d'acteurs de la carte (`jss`) passent déjà par ce filtre (D1b-02). Les **annonces** à la carte
  (`SessionRegistry.BroadcastToMapAsync`) aussi : un paquet qui porte le numéro de personnage de l'acteur (la session en
  cours, ou celle qu'on exclut) ne part pas à qui ne le voit pas (`SansLesAveugles`, `ParleDe`) — arrivée `jsn`, départ
  `jsd`, marche `jsj`, `joo`. Ce qu'il fait apparaître d'autre (monstres posés par commande, percepteur) part à tous.
  Le chat passe `pourTous: true`.
- **En passant invisible**, le joueur qui ne le voit plus reçoit son départ (`jsd`) **et sa carte est rechargée** à
  sa case : essayé en jeu le 08/11/2026, le `jsd` seul laisse le personnage à l'écran (comme pour un PNJ, D1b-18). En
  redevenant visible : `jsn` (il réapparaît).
- L'état est gardé par compte dans `auth.db` (table `StaffEnJeu`) : un MJ invisible qui se reconnecte arrive invisible
  (prouvé : le joueur déjà sur la carte n'a rien reçu), et lit un rappel à l'entrée en jeu.
- Un rôle retiré le rend visible aussitôt (au plus 30 s : cache du statut de staff).

## Les messages privés bloqués (`.bloquermp [oui | non]`, droit `staff.bloquer_mp`)

- Refusés, **sauf de qui il vient d'écrire** (30 min) : il peut régler un problème par message privé.
- Un joueur qui ne le voit pas (invisible) reçoit la même réponse que pour un personnage absent (`ktl 1`) ; un joueur
  qui le voit lit « Ce membre du staff ne reçoit pas de messages privés pour l'instant ».
- `ktl` : **1** = destinataire introuvable, **2** = « vous vous parlez à vous-même » (lu dans le jeu le 08/11/2026 ;
  c'est le `ChatErrorEnum` de Dofus 2). Le serveur envoyait 2 pour un absent : corrigé.

## Les noms interdits

À la création d'un personnage (`CharacterCreationHandler`, après les pseudos réservés de DP-17) ; le jeu dit « nom
déjà pris », le journal d'activité note `personnage.creation_refusee` avec `motif = nom-<motif>` et le mot.

| Motif | Quoi |
|---|---|
| `interdit` | un mot de `noms.interdits` (liste du panel). Forme simple : celle du filtre du chat (minuscules, sans accent, `0→o 1→i 3→e 4→a 5→s 7→t @→a $→s`, lettres répétées réduites, sans tiret). 4 lettres ou plus : refusé n'importe où dans le nom ; plus court (« mj », « gm ») : seulement un morceau entier. |
| `ressemble-au-staff` | même forme simple qu'un pseudo ou un personnage d'un membre du staff, ou une lettre d'écart quand ce nom a 5 lettres ou plus (`noms.ressemblance_staff`). Le membre lui-même peut. |
| `insulte` | un mot du filtre du chat (`chat.filtre_mots`, réglage `noms.filtre_chat`). |
| `forme` | pas la forme d'un nom du jeu (2 à 20 caractères). |

Passe-droits : `noms.passe_droits`, « Nom:login » par ligne : ce compte peut prendre ce nom malgré la liste et la
ressemblance (pas les insultes ni la forme).

Panel : rubrique Serveur › **Noms interdits** (`/r/serveur/noms`, droit `serveur.regler`) : essayer un nom, mots,
passe-droits, noms du staff protégés. Routes : `GET /admin/v1/noms`, `POST /admin/v1/noms/essayer {nom, login}`.

## Ce qui n'est pas fait

- Un MJ invisible qui lance un combat : le combat se voit sur la carte.
- Les noms déjà en base ne sont pas revus ; le renommage d'un personnage n'existe pas encore.

## Reprise DP-41 (19/11/2026)

- **Hors de la carte** : un MJ invisible paraît hors ligne dans la liste d'amis (comme un statut masqué ; ses amis
  connectés reçoivent leur liste à jour quand il change), dans les membres de guilde en ligne, dans l'annuaire des
  artisans, et une invitation par le nom (groupe, guilde) répond « pas connecté ». `SessionRegistry.FindByCharacterVisible`,
  `FindByNameVisible`, `VueHorsCarte`. Le serveur le trouve toujours (MP, commandes du staff).
- **Couleur de la marque** : réglage `staff.marque_couleur` (« #E8A33D », vide par défaut = sans couleur). Le serveur
  la publie au canal du mod (sujet `marque-staff`, `{marque, couleur}`) ; le patch `AstresangFix\Astresang\MarqueStaff`
  colore la première marque d'une ligne de chat, hors lien et hors message du joueur. Journal du jeu :
  `[Astresang] MarqueStaff : …`. Pas encore vu en jeu (ESSAIS-BETA).
- **Textes** : `datos\textes_staff_en_jeu.json` (repli dans `TextesStaffEnJeu`), panel `textes-noms.json`.
