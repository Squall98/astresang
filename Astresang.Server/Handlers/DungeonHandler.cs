using System;
using Astresang.Server.Ajouts.Expeditions;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Getting into a dungeon, and getting out of it again.
    /// </summary>
    /// <remarks>
    /// The whole shape of this came off <c>Mazmorras\mazmorra de los jalatós completa</c>, a real
    /// playthrough of the Corte del Jalató Real from the door to the way out. What it shows is:
    ///
    /// <code>
    ///   iov  -> the guardian NPC on the entrance map, action 3, "talk"
    ///   ios  -> line 646, the guardian complaining about his jalatós
    ///   ioy  -> the player answers
    ///   ios  -> line 17040, "¿Seguro que quieres utilizar el manojo de llaves para entrar?"
    ///   ioy  -> the player answers
    ///   kld  -> the conversation closes
    ///   jru  -> map 121373185, which is room 0 of dungeon 1
    /// </code>
    ///
    /// Then, five times over: arrive in the room, walk on, fight, and be moved to the next room.
    /// After the last one, back to map 120063489 — the entrance, which for this dungeon is also
    /// the exit, as it is for 152 of the 187.
    ///
    /// <b>Two things here are ours and not Ankama's, and they are worth naming.</b>
    ///
    /// Ankama's dungeon is a chain of eleven maps: five rooms with a corridor between each pair,
    /// walked through with ordinary doors. This emulator has none of those doors — not one of the
    /// 187 dungeons has a single one of its internal passages, in the extracted table or in
    /// Ankama's own world graph — so a player put in room 0 would be stuck in it. What happens
    /// instead is that winning a fight in a room moves you to the next one, which is the shape the
    /// rooms table can actually support.
    ///
    /// And the guardian's conversation is one reply, not two lines with a confirmation, because
    /// the authored dialogue tree for these NPCs does not exist yet. Line 17040 is a line the
    /// server supplies, exactly like the quest ones; writing it into the tree is a job for the
    /// editor, not for this class.
    /// </remarks>
    public static class DungeonHandler
    {
        /// <summary>The keyring. Opens 107 of the 187 dungeons without their own key.</summary>
        /// <remarks>
        /// Item 10207, "Manojo de llaves". Named here as a constant with its number in the open
        /// rather than read from the dungeon data, because the dungeon data says <em>whether</em> a
        /// dungeon accepts the keyring and never says which item the keyring is.
        /// </remarks>
        public const int Keyring = 10207;

        /// <summary>"No tienes el nivel requerido."</summary>
        /// <remarks>
        /// This used to be <c>InfoMessages.JobLevelTooLow</c>, which is a different sentence: "No
        /// tienes el nivel <b>de oficio</b> necesario." A player turned away from a level 10 door
        /// was being told to go and level a profession.
        /// </remarks>
        private const int NotHighEnough = InfoMessages.LevelTooLow;

        /// <summary>
        /// The player has answered the guardian of a dungeon. Try to let them in.
        /// </summary>
        /// <remarks>
        /// Returns true when the player went in, so the caller knows the conversation ended in a
        /// map change and there is nothing more to say.
        ///
        /// Called on <em>any</em> reply, which is the same simplification the quest handover makes
        /// and for the same reason: nothing in the captured data marks which reply is the yes. The
        /// guardian's own tree, once somebody writes one, is where that belongs.
        /// </remarks>
        /// <summary>
        /// What the guardian of this map should offer, on top of whatever else it says.
        /// </summary>
        /// <remarks>
        /// The keyring ALWAYS when the dungeon takes it, because the free entry it gives is the
        /// player's to spend and hiding the option would hide the reason they cannot get in. The
        /// loose key ONLY when it is in the bag: an option that can never work is worse than no
        /// option, since the player has no way to tell it apart from a broken door.
        ///
        /// Empty when this map is not a dungeon entrance, or when the guardian declares neither
        /// reply -- see <see cref="DungeonDoor"/>, which finds them by wording rather than by id.
        /// </remarks>
        public static long[] DoorReplies(int npcId, long mapId)
        {
            // Le gardien de la salle de sortie propose de sortir (étape D1b-121).
            var sortie = DungeonEntrances.SortieGardee(npcId, mapId);
            if (sortie != null) return new[] { sortie.Reponse };

            // Une carte peut porter la porte de deux donjons (étape D1b-236) : le gardien propose
            // les réponses de chacun de ceux qu'il garde.
            var offer = new List<long>(3);
            foreach (var dungeon in DonjonsDuGardien(mapId, npcId))
            {
                foreach (long r in RepliquesDeLaPorte(dungeon, npcId))
                    if (!offer.Contains(r)) offer.Add(r);
            }

            return offer.ToArray();
        }

        /// <summary>
        /// Les donjons de cette carte d'entrée que ce PNJ peut ouvrir (étape D1b-236) : ceux dont il
        /// est le gardien déclaré d'abord, puis ceux sans gardien déclaré ; un seul donjon sur la
        /// carte : lui seul, comme avant.
        /// </summary>
        internal static List<DungeonManager.Dungeon> DonjonsDuGardien(long mapId, int npcId)
        {
            var tous = DungeonManager.AllAtEntrance(mapId).Where(d => d.FirstRoom != 0).ToList();
            var siens = tous.Where(d => DungeonEntrances.GardienDe(d) == npcId && npcId != 0).ToList();
            siens.AddRange(tous.Where(d => DungeonEntrances.GardienDe(d) == 0));
            return siens;
        }

        /// <summary>
        /// Le donjon que cette réponse ouvre sur cette carte (étape D1b-236) : celui dont la
        /// réplique (clef, trousseau, reprise) est la réponse choisie, sinon le premier que ce PNJ
        /// garde ; null si aucun.
        /// </summary>
        internal static DungeonManager.Dungeon? DonjonDeLaReponse(long mapId, int npcId, long reply)
        {
            var candidats = DonjonsDuGardien(mapId, npcId);
            if (reply != 0)
            {
                foreach (var d in candidats)
                {
                    var o = DungeonEntrances.RepliquesDe(d, npcId);
                    if (reply == o.Key || reply == o.Keyring || reply == o.Resume) return d;
                }
            }

            return candidats.FirstOrDefault();
        }

        private static List<long> RepliquesDeLaPorte(DungeonManager.Dungeon dungeon, int npcId)
        {
            var options = DungeonEntrances.RepliquesDe(dungeon, npcId);
            var offer = new List<long>(3);

            // La reprise d'abord, quand une salle est gardée (étape D1a-23) : c'est le choix qui ne
            // coûte rien, et celui qu'on vient chercher après une défaite.
            if (options.Resume != 0 && SalleGardee(dungeon) != 0) offer.Add(options.Resume);
            if (dungeon.OnKeyring && options.Keyring != 0) offer.Add(options.Keyring);
            if (options.Key != 0 && HasAKeyFor(dungeon)) offer.Add(options.Key);
            // Faire venir le groupe, seulement s'il y a quelqu'un à faire venir (étape D1b-08).
            if (options.Group != 0 && AppelActif && MembresAppelables(dungeon).Count > 0) offer.Add(options.Group);

            return offer;
        }

        /// <summary>La salle où ce joueur peut reprendre ce donjon, ou 0.</summary>
        private static long SalleGardee(DungeonManager.Dungeon dungeon)
            => SalleAtteinte.Lire(SessionContext.State.CharacterId, dungeon, DateTime.Now);

        /// <summary>Whether one of the keys this dungeon asks for is in the bag right now.</summary>
        private static bool HasAKeyFor(DungeonManager.Dungeon dungeon)
        {
            foreach (var (wanted, count) in dungeon.Required)
            {
                if (FindInBag(wanted, count) != 0) return true;
            }

            return false;
        }

        public static async Task<bool> AtTheDoorAsync(NetworkStream stream, long mapId, long reply = 0)
        {
            var state = SessionContext.State;
            if (await SortirAsync(stream, mapId, reply)) return true;

            // Deux donjons sur la même carte : la réponse choisie dit lequel (étape D1b-236).
            var dungeon = DonjonDeLaReponse(mapId, state.OpenDialogueNpcId, reply) ?? DungeonManager.AtEntrance(mapId);
            if (dungeon == null || dungeon.FirstRoom == 0) return false;

            // Quand le gardien de cette entrée est connu, lui seul ouvre : la réponse à un PNJ de
            // quête de la même carte ne prend plus la clef (étape D1b-121).
            if (!PeutOuvrir(DungeonEntrances.GardienDe(dungeon), state.OpenDialogueNpcId)) return false;

            // Which of the two the player actually picked, when the guardian is one we recognise.
            //
            // When it is not -- and 60 of the 126 entrances have no guardian placed at all, while
            // some of the placed ones declare neither reply -- the old rule stands: ANY answer
            // opens the door. That rule is wrong and it is deliberate. Replacing it with "only the
            // right reply opens" would shut those dungeons completely, and a door that opens on
            // the wrong answer is a smaller lie than one that never opens.
            var options = DungeonEntrances.RepliquesDe(dungeon, state.OpenDialogueNpcId);
            bool recognised = options.Keyring != 0 || options.Key != 0;

            // « Teletransportar a los miembros del grupo » (étape D1b-08) : les membres viennent
            // devant l'entrée ; personne n'entre, chacun passe ensuite la porte avec sa clef.
            if (options.Group != 0 && reply == options.Group)
            {
                await NpcHandler.CloseAsync(stream);
                await AppelerLeGroupeAsync(stream, dungeon);
                return true;
            }

            // « Retomar … donde la dejaste » : retour à la salle atteinte, sans clef ni trousseau
            // (étape D1a-23, S4.10). Et chez un gardien qui ne déclare pas cette réplique, la porte
            // qui s'ouvre « à n'importe quelle réponse » ramène aussi à la salle gardée plutôt que
            // de reprendre une clef : la clef n'est dépensée qu'au boss.
            long gardee = SalleGardee(dungeon);
            bool reprendre = gardee != 0
                             && ((options.Resume != 0 && reply == options.Resume) || !recognised);
            if (reprendre)
            {
                if (dungeon.MinLevel > 0 && state.CharacterLevel < dungeon.MinLevel)
                {
                    await WarnAsync(stream, NotHighEnough);
                    return false;
                }

                await NpcHandler.CloseAsync(stream);
                Console.WriteLine($"[Donjon] {dungeon.Name} : reprise à la salle " +
                                  $"{SalleAtteinte.Numero(dungeon, gardee)} sur {dungeon.Rooms.Count}, sans clef.");
                await PoserAsync(stream, dungeon, gardee);
                return true;
            }

            if (recognised && reply != 0 && reply != options.Keyring && reply != options.Key)
            {
                return false;
            }

            if (dungeon.MinLevel > 0 && state.CharacterLevel < dungeon.MinLevel)
            {
                Console.WriteLine($"[Donjon] {dungeon.Name} : il faut le niveau {dungeon.MinLevel} et " +
                                  $"le personnage a {state.CharacterLevel}.");
                await WarnAsync(stream, NotHighEnough);
                return false;
            }

            // The keyring FIRST when its free entry is still there this week, and the loose key
            // only after that. Backwards from how it was, and it matters to the player: the key is
            // a craftable item somebody paid for or made, and the keyring entry expires unused
            // every Tuesday whether or not it is spent. Burning the key while a free entry was
            // sitting there is throwing away the one that cannot be got back.
            bool freeEntry = dungeon.OnKeyring
                             && DungeonKeyring.FreeEntryLeft(state.CharacterId, dungeon.Id, DateTime.Now);

            // And when the player said WHICH, that decides it rather than the order above. Picking
            // "Darle la llave y entrar" and having the keyring spent instead would be the server
            // overruling a choice it had just offered.
            if (recognised && reply == options.Key && reply != 0) freeEntry = false;

            // And when it is the keyring that is spent rather than missing, say which of the two it
            // is. "No tienes el objeto necesario" would be a lie: the keyring is right there in the
            // bag, it is this week's entry that is gone, and the two send the player to do
            // completely different things about it.
            bool keyringSpent = dungeon.OnKeyring && !freeEntry && FindInBag(Keyring, 1) != 0;

            // Le joueur a choisi le trousseau et il est en recharge : on le lui dit, et la clef du
            // sac n'y passe pas à sa place (étape D1a-23). Elle partait sans un mot.
            if (recognised && reply != 0 && reply == options.Keyring && keyringSpent)
            {
                await SayKeyringIsRechargingAsync(stream, dungeon);
                return false;
            }

            if (!TryTakeTheKey(dungeon, freeEntry, out long uid, out int item))
            {
                // Told to the PLAYER, not only to the console. This branch used to return in
                // silence: the guardian's dialogue closed, nothing happened, and nothing on screen
                // said why. From the player's chair that is indistinguishable from the dungeon not
                // being implemented at all -- and it is what "no veo opcion de usar el llavero"
                // looks like from the inside, with the server log saying, correctly and only to
                // itself, "falta la llave (8143 x1, o el manojo 10207) y no hay manojo".
                if (keyringSpent)
                {
                    await SayKeyringIsRechargingAsync(stream, dungeon);
                    return false;
                }

                Console.WriteLine($"[Donjon] {dungeon.Name} : clef manquante " +
                                  $"({Wanted(dungeon)}) et pas de trousseau.");
                await WarnAsync(stream, InfoMessages.MissingItem);
                return false;
            }

            await DepenserAsync(stream, dungeon, uid, item);

            // Une entrée par la porte repart de la première salle : c'est elle qui est gardée.
            SalleAtteinte.Noter(state.CharacterId, dungeon.Id, dungeon.FirstRoom, DateTime.Now);

            // La ventana del guardián se cierra antes de mover a nadie. El cliente no la cierra por
            // su cuenta -- no manda nada al terminar una conversación, espera el kld --, así que
            // sin esto se quedaba abierta encima de la mazmorra y ni la equis la quitaba. Antes del
            // teletransporte y no después, que es el orden de la captura: el kld sale delante de lo
            // que cambia el mapa.
            await NpcHandler.CloseAsync(stream);

            Console.WriteLine($"[Donjon] Entre dans {dungeon.Name}, salle 1 sur {dungeon.Rooms.Count}.");
            await PoserAsync(stream, dungeon, Parcours.Arrivee(dungeon));
            return true;
        }

        /// <summary>Ce PNJ ouvre-t-il cette entrée ? Le gardien connu seul, n'importe lequel sinon.</summary>
        internal static bool PeutOuvrir(int gardienConnu, int pnjDeLaConversation)
            => gardienConnu == 0 || pnjDeLaConversation == gardienConnu;

        /// <summary>Cette réponse fait-elle sortir ? Seulement au gardien de la sortie, sur sa carte.</summary>
        internal static DungeonEntrances.Sortie? SortieDemandee(int pnj, long carteDuDialogue, long carteDuJoueur,
                                                                long reponse)
        {
            if (carteDuDialogue != carteDuJoueur) return null;
            var sortie = DungeonEntrances.SortieGardee(pnj, carteDuDialogue);
            return sortie != null && reponse == sortie.Reponse ? sortie : null;
        }

        /// <summary>« Quitter le miausolée » : de la salle de sortie à devant le gardien (étape D1b-121).</summary>
        private static async Task<bool> SortirAsync(NetworkStream stream, long mapId, long reply)
        {
            var state = SessionContext.State;
            var sortie = SortieDemandee(state.OpenDialogueNpcId, mapId, state.MapId, reply);
            if (sortie == null) return false;

            var dungeon = DungeonManager.Get(sortie.Donjon);
            if (dungeon == null) return false;

            await NpcHandler.CloseAsync(stream);
            Console.WriteLine($"[Donjon] {dungeon.Name} : sortie par le gardien {sortie.Gardien.Pnj}, " +
                              $"vers {dungeon.EntranceMapId}.");
            await PoserAsync(stream, dungeon, dungeon.EntranceMapId);
            return true;
        }

        /// <summary>
        /// Pose le joueur sur une carte du donjon. Une case du client se juge sur la liste complète des
        /// cases de marche, comme l'arrivée d'un passage : la liste rognée de map_walkable_cells.json
        /// déplaçait 491 en 478 et retire 505 (étape D1b-121).
        /// </summary>
        private static Task<int> PoserAsync(NetworkStream stream, DungeonManager.Dungeon dungeon, long carte)
        {
            int cellule = DungeonEntrances.CaseSur(dungeon, carte);
            return cellule == 0
                ? TeleportHandler.ToMapAsync(stream, carte)
                : TeleportHandler.ToMapAsync(stream, carte, TeleportHandler.RouteLanding(carte, cellule), casePosee: true);
        }

        /// <summary>
        /// La clef rendue au gardien (détruite et le client prévenu), ou l'entrée de la semaine du
        /// trousseau dépensée. Rien quand le donjon ne demande rien.
        /// </summary>
        private static async Task DepenserAsync(NetworkStream stream, DungeonManager.Dungeon dungeon, long uid, int item)
        {
            var state = SessionContext.State;
            if (uid != 0)
            {
                // Spent, and the client told, exactly the way destroying an item by hand does it.
                // A key taken only from the database would come back the moment the bag is redrawn.
                if (DatabaseManager.DestroyCharacterItem(state.CharacterId, uid, 1))
                {
                    Equipment.Remove(uid, 1);
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
                    Console.WriteLine($"[Donjon] {dungeon.Name} : l'objet {item} est consommé.");
                }
            }

            if (item == Keyring)
            {
                // One free entry per dungeon per week, and the week turns over on Tuesday. See
                // DungeonKeyring: this is the client's own help text, not a house rule.
                DungeonKeyring.SpendFreeEntry(state.CharacterId, dungeon.Id, DateTime.Now);
                Console.WriteLine($"[Donjon] {dungeon.Name} : entre avec le trousseau. L'entrée " +
                                  $"gratuite revient le {DungeonKeyring.NextFreeEntry(state.CharacterId, dungeon.Id):dd/MM HH:mm}.");
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Entrer par la recherche de donjon (étape D1b-21)
        // ═══════════════════════════════════════════════════════════════════════
        //
        // La file (Astresang\RechercheDonjon) prend une clef comme une entrée normale (IV.19, V.7) :
        // le trousseau d'abord s'il n'est pas en recharge, puis la clef du sac ; pas d'entrée gratuite.
        // Le niveau : celui de la zone, et au plus 20 niveaux sous le niveau conseillé du donjon (V.7,
        // comme Stasis ; aucune limite vers le haut).

        /// <summary>
        /// Ce qui manque au joueur de la session courante pour passer par la file vers ce donjon, ou
        /// null s'il a tout (niveau, et clef ou trousseau quand le donjon en demande).
        /// </summary>
        public static string? AccesPourLaFile(DungeonManager.Dungeon dungeon, int ecartNiveau)
        {
            if (dungeon.IsExpedition) return CatalogueExpeditions.Actuel.TexteHorsFile;
            var state = SessionContext.State;
            if (dungeon.FirstRoom == 0) return "ce donjon n'a pas de salle connue";
            if (dungeon.MinLevel > 0 && state.CharacterLevel < dungeon.MinLevel)
                return $"il faut le niveau {dungeon.MinLevel}";
            int niveauDonjon = NiveauDuDonjon(dungeon);
            if (niveauDonjon > 0 && state.CharacterLevel < niveauDonjon - ecartNiveau)
                return $"au plus {ecartNiveau} niveaux sous le donjon (niveau {niveauDonjon})";
            if (dungeon.Required.Count == 0) return null;

            bool trousseau = dungeon.OnKeyring && FindInBag(Keyring, 1) != 0
                             && DungeonKeyring.FreeEntryLeft(state.CharacterId, dungeon.Id, DateTime.Now);
            if (trousseau || HasAKeyFor(dungeon)) return null;
            return dungeon.OnKeyring
                ? "il faut la clef du donjon, ou le trousseau hors recharge"
                : "il faut la clef du donjon";
        }

        /// <summary>Le niveau du donjon pour la règle des 20 niveaux : le niveau conseillé, sinon celui de la zone.</summary>
        public static int NiveauDuDonjon(DungeonManager.Dungeon dungeon)
            => dungeon.OptimalLevel > 0 ? dungeon.OptimalLevel : dungeon.MinLevel;

        /// <summary>
        /// Fait entrer le joueur de la session courante, amené par la file : paie l'entrée (trousseau
        /// d'abord, puis la clef), garde la salle 1 et l'y téléporte. Faux si l'entrée n'a pas pu être payée.
        /// </summary>
        public static async Task<bool> EntrerParLaFileAsync(NetworkStream stream, DungeonManager.Dungeon dungeon)
        {
            if (dungeon.IsExpedition) return false;
            var state = SessionContext.State;
            bool freeEntry = dungeon.OnKeyring && DungeonKeyring.FreeEntryLeft(state.CharacterId, dungeon.Id, DateTime.Now);
            if (!TryTakeTheKey(dungeon, freeEntry, out long uid, out int item)) return false;

            await DepenserAsync(stream, dungeon, uid, item);
            SalleAtteinte.Noter(state.CharacterId, dungeon.Id, dungeon.FirstRoom, DateTime.Now);
            Console.WriteLine($"[Donjon] Entre dans {dungeon.Name} par la recherche de donjon, salle 1 sur {dungeon.Rooms.Count}" +
                              (uid != 0 ? $", avec la clef {item}." : item == Keyring ? ", avec le trousseau." : ", sans clef (il n'en demande pas)."));
            return await PoserAsync(stream, dungeon, Parcours.Arrivee(dungeon)) >= 0;
        }

        /// <summary>
        /// Where a fight in a dungeon room should leave the winner: the next room, or the way out.
        /// </summary>
        /// <remarks>
        /// Answered rather than acted on, because the one safe place to move a player at the end
        /// of a fight is inside <c>EndFightAsync</c>, before it sends the map it was going to send.
        /// A teleport issued after that returns is undone: the client answers the fight's own map
        /// message and the handler for that answer writes the old map back over this one.
        ///
        /// Zero means "not in a dungeon, or not somewhere this should interfere with", and the
        /// fight goes on doing what it did before.
        /// </remarks>
        public static long AfterAWinIn(long roomMapId)
        {
            var dungeon = DungeonManager.OfRoom(roomMapId);
            // Une salle annexe (étape D1b-236) : sa victoire mène où le dit salles_annexes.json, ou nulle part.
            if (dungeon == null) return SallesAnnexes.ApresVictoire(roomMapId);
            if (dungeon.IsExpedition) return 0;

            // Un couloir sans monstre entre deux combats : on y repart à pied (étape D1a-38).
            long couloir = Parcours.Apres(roomMapId);
            if (couloir != 0) return couloir;

            long next = DungeonManager.NextRoom(dungeon, roomMapId);
            if (next != 0) return next;

            // The last room. Out through the exit, which for most of them is the door they came
            // in by.
            return DungeonManager.WayOut(dungeon);
        }

        /// <summary>
        /// Après une victoire dans une salle (étape D1a-23) : la salle suivante est gardée ; le boss
        /// mort, le point s'efface et la clef est dépensée pour de bon.
        /// </summary>
        public static void NoterLaVictoire(long personnage, long salle, long suivante)
        {
            var dungeon = DungeonManager.OfRoom(salle);
            if (dungeon == null) return;

            if (dungeon.LastRoom == salle)
            {
                SalleAtteinte.Effacer(personnage, dungeon.Id);
                Console.WriteLine($"[Donjon] {dungeon.Name} : boss vaincu, la salle atteinte est effacée.");
            }
            else
            {
                // Le prochain combat, même quand la victoire mène d'abord à un couloir (étape D1a-38).
                long prochain = dungeon.Rooms.Contains(suivante) ? suivante : DungeonManager.NextRoom(dungeon, salle);
                if (prochain != 0) SalleAtteinte.Noter(personnage, dungeon.Id, prochain, DateTime.Now);
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Faire venir le groupe devant l'entrée (étape D1b-08)
        // ═══════════════════════════════════════════════════════════════════════
        //
        // Comme l'officiel (Dofus 2.40, « Téléporter les membres du groupe ») : le gardien amène
        // les membres du groupe DEVANT l'entrée, où qu'ils soient, au plus une fois toutes les
        // 5 minutes pour chacun ; la clef n'est ni prise ni demandée, chacun entre ensuite avec la
        // sienne (ou son trousseau, ou sa reprise : la salle atteinte reste à chacun, comme
        // l'officiel, qui ne mélange pas les progressions des membres).
        // L'officiel demande à chaque membre d'accepter ; le message du client pour cette demande
        // n'est pas connu, alors on n'amène que ceux qui sont libres (pas en combat, pas dans un
        // songe), et chacun lit qui l'a fait venir.

        /// <summary>Un membre du groupe, vu de la porte.</summary>
        public readonly record struct Membre(long Id, bool Connecte, bool EnJeu, long Carte, bool Occupe,
                                             int Niveau, DateTime? DernierAppel);

        /// <summary>Le dernier moment où chaque personnage a été amené devant une entrée.</summary>
        private static readonly ConcurrentDictionary<long, DateTime> _appeles = new();

        private static bool AppelActif => Reglages.ReglagesServeur.Booleen("donjon.appel_groupe");

        private static TimeSpan DelaiAppel
            => TimeSpan.FromMinutes(Reglages.ReglagesServeur.Entier("donjon.appel_groupe_minutes"));

        /// <summary>
        /// Qui peut être amené devant cette entrée : les autres membres, connectés, en jeu, libres,
        /// pas déjà sur la carte, du niveau du donjon, et pas amenés depuis moins du délai.
        /// </summary>
        public static List<long> QuiAppeler(long moi, long entree, IEnumerable<Membre> membres,
                                            int niveauMin, DateTime maintenant, TimeSpan delai)
        {
            var qui = new List<long>();
            foreach (var m in membres)
            {
                if (m.Id == moi || !m.Connecte || !m.EnJeu || m.Occupe) continue;
                if (m.Carte == entree) continue;
                if (niveauMin > 0 && m.Niveau < niveauMin) continue;
                if (m.DernierAppel is DateTime d && maintenant - d < delai) continue;
                qui.Add(m.Id);
            }
            return qui;
        }

        /// <summary>Les membres du groupe de ce joueur que la porte peut faire venir maintenant.</summary>
        private static List<long> MembresAppelables(DungeonManager.Dungeon dungeon)
        {
            long moi = SessionContext.State.CharacterId;
            var groupe = Parties.Of(moi);
            if (groupe == null || !Parties.IsInParty(moi)) return new List<long>();

            var membres = new List<Membre>();
            foreach (long id in Parties.MembersOf(groupe))
            {
                var s = SessionRegistry.FindByCharacter(id);
                bool occupe = s != null && (s.State.IsInFight || s.State.FightId != 0
                                            || Dreams.IsDreamMap(s.State.MapId));
                membres.Add(new Membre(id, s?.Stream != null, s?.IsInWorld == true, s?.MapId ?? 0, occupe,
                                       s?.State.CharacterLevel ?? 0,
                                       _appeles.TryGetValue(id, out var d) ? d : null));
            }

            return QuiAppeler(moi, dungeon.EntranceMapId, membres, dungeon.MinLevel, DateTime.Now, DelaiAppel);
        }

        /// <summary>Amène les membres libres du groupe devant l'entrée, chacun par sa propre session.</summary>
        private static async Task AppelerLeGroupeAsync(NetworkStream stream, DungeonManager.Dungeon dungeon)
        {
            string qui = SessionContext.State.CharacterName;
            var ids = AppelActif ? MembresAppelables(dungeon) : new List<long>();

            // Avec l'accord de chacun (étape D1b-56, comme l'officiel) : une proposition dans le chat,
            // .venir oui / non. Le délai de 5 minutes compte dès la proposition (pas de rafale).
            var appelant = SessionContext.Actual;
            if (Ajouts.RechercheDonjon.AppelDuGroupe.Accord && appelant != null)
            {
                foreach (long id in ids) _appeles[id] = DateTime.Now;
                int prevenus = await Ajouts.RechercheDonjon.AppelDuGroupe.ProposerAsync(appelant, dungeon, ids);
                await TellAsync(stream, Ajouts.RechercheDonjon.AppelDuGroupe.ProposeesTexte(appelant, prevenus));
                return;
            }

            int venus = 0;

            foreach (long id in ids)
            {
                var s = SessionRegistry.FindByCharacter(id);
                if (s?.Stream == null) continue;
                try
                {
                    using (SessionContext.Push(s))
                    {
                        int casilla = await TeleportHandler.ToMapAsync(s.Stream, dungeon.EntranceMapId);
                        if (casilla < 0) continue;
                        _appeles[id] = DateTime.Now;
                        venus++;
                        await TellAsync(s.Stream, ArriveeDuGroupe(qui));
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Donjon] Impossible de faire venir {id} : {ex.Message}");
                }
            }

            Console.WriteLine($"[Donjon] {dungeon.Name} : {qui} fait venir {venus} membre(s) du groupe à l'entrée.");
            await TellAsync(stream, AppelFait(venus));
        }

        /// <summary>Ce que lit le membre amené devant l'entrée.</summary>
        public static string ArriveeDuGroupe(string qui)
            => $"{qui} t'a fait venir devant l'entrée du donjon. Ta clef, ton trousseau ou ta reprise t'y font entrer.";

        /// <summary>Ce que lit celui qui a appelé son groupe.</summary>
        public static string AppelFait(int venus)
            => venus == 0
                ? "Personne de ton groupe ne peut venir pour l'instant (en combat, déjà ici ou appelé il y a moins de 5 minutes)."
                : $"{venus} membre{(venus > 1 ? "s" : "")} de ton groupe arrive{(venus > 1 ? "nt" : "")} devant l'entrée.";

        private static Task SayKeyringIsRechargingAsync(NetworkStream stream, DungeonManager.Dungeon dungeon)
        {
            var vuelve = DungeonKeyring.NextFreeEntry(SessionContext.State.CharacterId, dungeon.Id) ?? DateTime.Now;
            Console.WriteLine($"[Donjon] {dungeon.Name} : le trousseau revient le {vuelve:dd/MM HH:mm}.");
            return TellAsync(stream, TrousseauEnRecharge(DungeonKeyring.Remaining(DateTime.Now, vuelve)));
        }

        /// <summary>Le texte dit au joueur quand le trousseau ne peut pas encore rouvrir ce donjon.</summary>
        public static string TrousseauEnRecharge(string reste)
            => $"Ton trousseau de clefs se recharge pour ce donjon : encore {reste}. " +
               "Une clef ouvre la porte à tout moment.";

        /// <summary>Whether this map is the last room of a dungeon, where the boss stands.</summary>
        public static bool IsBossRoom(long mapId)
        {
            var dungeon = DungeonManager.OfRoom(mapId);
            return dungeon != null && dungeon.LastRoom == mapId;
        }

        /// <summary>
        /// Finds the key in the bag. Returns false when there is nothing that opens the door.
        /// </summary>
        /// <remarks>
        /// The dungeon's own key first, the keyring second, and a dungeon that asks for nothing
        /// opens for anybody — 61 of the 187 do. <paramref name="uid"/> comes back zero when
        /// nothing has to be spent, which is not the same as failing and must not be read as it.
        ///
        /// Two kinds of key and they behave differently, which is the whole reason this is not one
        /// lookup. The dungeon's OWN key is an ordinary craftable item (handyman) and is SPENT:
        /// handed to the guardian and gone from the bag. The keyring is a quest item, given once
        /// for finishing the tutorial, and is NEVER spent — 107 of the 187 dungeons take it, and
        /// it has to still be there for the next one.
        /// </remarks>
        private static bool TryTakeTheKey(DungeonManager.Dungeon dungeon, bool freeEntry,
                                          out long uid, out int item)
        {
            uid = 0;
            item = 0;

            if (dungeon.Required.Count == 0) return true;

            if (freeEntry && TryTheKeyring(out item)) return true;

            foreach (var (wanted, count) in dungeon.Required)
            {
                long found = FindInBag(wanted, count);
                if (found != 0)
                {
                    uid = found;
                    item = wanted;
                    return true;
                }
            }

            return false;
        }

        /// <summary>The keyring, if it is in the bag. Never spent, so there is no uid to give back.</summary>
        private static bool TryTheKeyring(out int item)
        {
            item = 0;

            {
                long found = FindInBag(Keyring, 1);
                if (found != 0)
                {
                    // Opens the door and IS NOT SPENT, which is why uid stays zero: it is handed
                    // out once, when the tutorial is finished, and it opens every dungeon that
                    // accepts it for the rest of the character's life. Returning its uid here --
                    // which this did -- meant the caller destroyed it on first use, and the player
                    // silently lost the one item that opens 107 of the 187 doors.
                    //
                    // The 80 that refuse it are not a special case anybody has to write down:
                    // availableOnKeyring is in the game's own data and says so. They are the
                    // Expedicion / Expedicion de Audacia / Expedicion de Bravura runs and the
                    // dimensional ones -- La Gelexta Dimension, Memoria de Orukam, Recuerdo de
                    // Imagiro -- and every one of them wants its own loose key.
                    item = Keyring;
                    return true;
                }
            }

            return false;
        }

        /// <summary>The uid of a stack of that item holding at least that many, or zero.</summary>
        private static long FindInBag(int template, int count)
        {
            foreach (var item in Equipment.All)
            {
                if (item.Template == template && item.Quantity >= Math.Max(1, count)) return item.Uid;
            }

            return 0;
        }

        /// <summary>What the door is asking for, for the log.</summary>
        private static string Wanted(DungeonManager.Dungeon dungeon)
        {
            var parts = new List<string>();
            foreach (var (item, count) in dungeon.Required) parts.Add($"{item} x{count}");
            if (dungeon.OnKeyring) parts.Add($"o el manojo {Keyring}");
            return parts.Count == 0 ? "nada" : string.Join(", ", parts);
        }

        /// <summary>
        /// Una frase cualquiera al jugador, por el canal de información y sólo para él.
        /// </summary>
        /// <remarks>
        /// Por la plantilla vacía del cliente — <see cref="InfoMessages.FreeText"/>, cuyo texto es
        /// <c>{0}</c> — porque lo que hay que decir aquí, cuándo vuelve la entrada gratis, no lo
        /// dice ninguna de las frases que el cliente trae escritas.
        ///
        /// En el canal Info y no en Warning : con Warning, el cliente lee el 0 como un número de error
        /// y enseña « L'erreur n°0 est survenue » en lugar de la frase (visto en juego, étape D1a-23).
        /// </remarks>
        private static Task TellAsync(NetworkStream stream, string text)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(text)));

        private static Task WarnAsync(NetworkStream stream, int messageId)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn,
                    ConnectionProtocol.BuildInfoMessage(InfoMessages.Warning, messageId)));
    }
}
