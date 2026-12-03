# Le chat (étape DP-19)

Une ligne de chat passe par un seul endroit : `Handlers/ChatHandler.cs` (canaux, `ktm`) et `Handlers/PrivateMessageHandler.cs` (messages privés, `ktb`) appellent `Admin/Chat/ServiceChat.Examiner`, dans cet ordre :

1. **Commandes du staff** (`CommandHandler.TryHandleAsync`) : jamais publiées, jamais contrôlées par le chat.
2. **Restrictions** (`Admin/Restrictions.cs`) : `Muet` ou `CompteGele` → rien ne part, le joueur lit le motif (message d'information `lqn`).
3. **Anti-flood** : `chat.antiflood_messages` (5) messages en `chat.antiflood_secondes` (10 s) → le dernier ne part pas, restriction `Muet` posée avec la source `chat.antiflood`, durée selon `chat.antiflood_paliers` (« 1, 5, 30 » minutes, une par récidive dans les `chat.antiflood_oubli_heures`, 24 h ; la dernière se répète). Le compteur est en mémoire, les muets dans `auth.db`.
4. **Liens** : tout lien (`http…`, `www.…`, ou `nom.extension` connue) est bloqué sauf `chat.liens_autorises` (un domaine et ses sous-domaines, ou un début d'adresse `discord.gg/abcd`). Le staff qui a `annonces.diffuser` passe si `chat.liens_staff`.
5. **Filtre de mots** (`chat.filtre_mots`, toujours actif, même IA éteinte) : mots entiers, accents, chiffres-lettres (« s4l0pe ») et lettres répétées ramenés ; `chat.filtre_action` = `masquer` (étoiles) ou `bloquer`.

Ensuite : la ligne va à `bases/chat.db` (table `Messages`, avec son état : `envoye`, `masque`, `lien`, `mot`, `flood`, `muet`, `gele`), et, si elle est partie sur un canal public, à la copie Discord.

## Qui entend quoi

- Canal 0 (général) : la carte, dans le combat de celui qui parle.
- `chat.canaux_serveur` (« 5, 6 » : commerce, recrutement) : tous les personnages en jeu.
- Canaux fermés (étape D1b-30, `Astresang/Canaux/CanauxDuJeu.cs`, numéros mesurés dans les captures) : **1 équipe** → les joueurs du même camp dans le combat de celui qui parle ; **2 guilde** → les membres de sa guilde en jeu, où qu'ils soient (`GuildStore`) ; **4 groupe** → les membres de son groupe en jeu, où qu'ils soient, sans les invités pas encore entrés (`Parties`) ; **3 alliance** → les alliances n'existent pas ici. Sans combat, guilde, groupe ou alliance, la ligne ne part pas (ni anti-flood, ni journal) et le joueur lit pourquoi (message d'information, fr/es/en). Le contrôle du chat (ci-dessus) s'applique ensuite comme aux autres canaux. Une panne de lecture des membres : la ligne ne revient qu'à celui qui parle.
- Les autres canaux : seulement celui qui parle.
- **Canaux décochés par le joueur** (étape D1b-72) : un joueur qui a décoché le commerce ou le recrutement ne les reçoit plus (voir « Le message `ktn` »). Les canaux carte, équipe, guilde et groupe sont toujours envoyés : c'est le client qui masque un canal coupé.

## Le message `ktn` (sens établi à l'étape D1b-72)

Envoyé une fois par le client à l'entrée en jeu : trois listes de numéros de canal (`repeated ksz`, packed). Le sens a été lu dans le client (REA, étape D1b-72 : `essais\rea\ktn.c`, `hbc2.c`) et recoupé avec l'officiel (`content/world/entry.json`, 11 `ktq` à l'entrée) :

- **f1 = les canaux coupés** (décochés dans les onglets du chat), par exemple 5, 6, 9, 11, 15 ;
- **f2 = les canaux actifs**, par exemple 0, 1, 2, 3, 4, 8, 10… ;
- **f3** : vide.

Le commerce (5) et le recrutement (6) sont **décochés par défaut** dans le client : ils arrivent donc en f1 chez un joueur qui n'a rien changé.

`Astresang/Canaux/OngletsChat.cs` lit le message, le garde pour la session (`OngletsChat.De(session)`) et l'écrit dans la console (`[Chat] Canaux du client (ktn) : …`). **Il agit maintenant sur qui entend quoi** : `ChatHandler.ATodosAsync` n'envoie plus un canal du serveur entier (`chat.canaux_serveur` : commerce, recrutement) à qui l'a coupé. Réglage `chat.respecter_canaux_coupes` (oui ; non = comme avant, tout le monde l'entend). Carte, équipe, guilde et groupe ne sont pas filtrés côté serveur. Tests : `OngletsChatTests.D1b72_*`, `CanauxChatHandlerTests.D1b72_le_commerce_ne_va_pas_a_qui_l_a_coupe`.

## Copie Discord

Éteinte au départ (`chat.discord_copie` = non, étape DP-40) : le responsable l'allume dans le panel (page Chat, onglet Copie Discord) après l'avoir essayée. Essai sans envoi réel : `Astresang.Tests/Admin/ChatCopieDiscordSimulateurTests.cs` (faux salon HTTP sur 127.0.0.1). Équipe, guilde, alliance et groupe passent par le même contrôle que les autres canaux (`ChatCanauxFermesTests`) et ne sont jamais recopiés.

`Admin/Chat/CopieDiscordChat.cs` : `chat.discord_canaux` (« 0=staff, 5=staff, 6=staff ») dit où va chaque canal : `staff` → secret `discord-chat` (salon privé du staff, DP-02), `public` → secret `discord-chat-public` (salon ouvert aux joueurs, à créer à l'ouverture du Discord), `non`. Les canaux 1, 2, 3, 4, 9, 10, 11 ne sortent jamais, quoi qu'on écrive. Regroupement toutes les `chat.discord_secondes` (5 s), au plus 4 messages de 1 900 caractères par salon et par tour. Le texte est rendu inoffensif (pas de mention, de mise en forme ni de lien cliquable). Sans droit d'envoyer (copie d'essai, `journal_staff.discord` éteint), la console montre `[Chat → Discord] Non envoyée (Discord coupé ici)` et le texte qui serait parti.

## Alertes du staff

Lien bloqué, mot interdit, muet anti-flood : `AlertesDuStaff.Alerter` (panel et Discord du staff), au plus une par compte et par genre toutes les `chat.alertes_minutes` (10). Un message privé n'est jamais recopié dans l'alerte. Aucune alerte pour un compte de test.

## Panel

Routes (`Admin/Chat/RoutesChat.cs`) : `GET /admin/v1/chat/resume` et `/chat/messages` (droit `comptes.consulter`, canaux seulement) ; `GET /admin/v1/chat/prives` (droit `messages.lire_prives`, un geste : chaque lecture est notée au journal du staff avec le filtre). Les réglages passent par `PUT /admin/v1/reglages` (droit `serveur.regler`). Page : `Astresang-Web/Panel/Modules/Chat` (`/r/chat`).
