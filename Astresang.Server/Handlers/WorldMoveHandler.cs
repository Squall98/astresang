using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Walking, and walking off the edge of a map, in the 3.6.10.10 protocol.
    ///
    /// The four Movimiento captures spell the whole exchange out. Nothing here is guessed:
    ///
    ///   C  jrw { f1: map, f2: the path }      the client asks to walk
    ///   S  jsj { f1: cells, f2: facing, f5: who }
    ///   C  jqi {}                             it reached the edge and wants out
    ///   S  jsq {}                             go ahead      <- on root field 3, not 1
    ///   C  jqk { f2: the map it wants }
    ///   S  jsd { f2: who, f3: por donde }    take it off the old map
    ///   S  jru { f2: the map }                load this one
    ///   S  lqu, lqn, hjk
    ///   C  kmv, jrh                           the map is loaded, who is on it
    ///   S  jss, lva
    ///
    /// The old handlers spoke joi/jos/jpp, which are the names of an earlier version and never
    /// matched anything the 3.6.10.10 client says. That is why the client walked around a map
    /// happily and then stopped dead at the edge.
    /// </summary>
    public static class WorldMoveHandler
    {
        /// <summary>
        /// Where a character lands on the next map, and which way it ends up facing.
        ///
        /// A map is fourteen cells across, laid out as a diamond, so leaving through the side
        /// moves the cell by thirteen and through the top or the bottom by five hundred and
        /// thirty-two. All four are read straight off the captures:
        ///
        ///   right   405 -> 392    -13,  facing 0
        ///   left    322 -> 335    +13,  facing 4
        ///   up       23 -> 555   +532,  facing 6
        ///   down    542 ->  10   -532,  facing 2
        /// </summary>
        private const int SideStep = 13;
        private const int VerticalStep = 532;

        private enum Way { None, Right, Left, Up, Down }

        /// <summary>Le sens d'un changement de carte dans le journal, en français (étape D1b-116, table <c>sens_carte</c>).</summary>
        private static string SensDuJournal(Way way) => Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.SensCarte, way.ToString());

        // ─── jrw: walking inside a map ──────────────────────────────────────────

        /// <summary>
        /// The client says where it is walking to, and gets its movement back.
        ///
        ///   jrw { f1: map id, f2: the path, packed, each entry facing &lt;&lt; 12 | cell }
        ///   jsj { f1: the cells, packed, f2: how it ends up facing, f5: whose it is }
        ///
        /// This went unanswered for a while, on the grounds that the jsj is how every OTHER client
        /// learns about the movement and there is nobody else here. That was wrong in a way that
        /// showed: walking off the left edge of a map, the character turned to face RIGHT in the
        /// instant before the screen faded. Facing right is orientation zero, which is what an
        /// actor falls back to when nothing has told the client otherwise — and nothing had,
        /// because we never confirmed the walk.
        ///
        /// The path travels back as the client sent it, cell by cell, which is not what the real
        /// server does: it expands the straight runs into every cell walked. Ours is the client's
        /// own keyframes, and since the client has already walked them it has nothing left to
        /// interpolate.
        /// </summary>
        public static async Task ConfirmMovementAsync(NetworkStream stream, byte[] payload)
        {
            // Étape D1b-212 (n° 8) : une fenêtre ouverte se ferme au premier pas, ou le pas est refusé (réglage
            // fenetres.au_premier_pas) ; le personnage est alors remis là où le serveur le garde.
            if (!await Astresang.Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.AvantLaMarcheAsync(SessionContext.Current, "marche"))
            {
                await TeleportHandler.ToMapAsync(stream, SessionContext.State.MapId, SessionContext.State.CellId, casePosee: true);
                return;
            }

            var (cells, facing) = Remember(payload, out bool refused);
            if (refused)
            {
                // The client has already drawn the walk it asked for; putting it back where the
                // server has it keeps the two from drifting apart (étape D1a-43). On that very cell
                // (casePosee, étape D1b-132): the trimmed list dragged a cell near a border inland.
                await TeleportHandler.ToMapAsync(stream, SessionContext.State.MapId, SessionContext.State.CellId, casePosee: true);
                return;
            }
            if (cells.Count == 0) return;

            byte[] moved = ConnectionProtocol.BuildActorMoved(
                Astresang.Server.Network.SessionContext.State.CharacterId, cells, facing);
            await SessionRegistry.BroadcastToMapAsync(SessionContext.State.MapId, moved);

            // Ce qui s'en va en marchant (le Touflage, étape D1b-49), avant le guet : qui bouge n'est plus caché.
            await Astresang.Server.Ajouts.Objets.DisparaitEnMarchant.ApresMarcheAsync(stream);

            // Il s'arrête quelque part : un groupe agressif qui le voit peut l'attaquer (étape D1b-34).
            await Astresang.Server.Ajouts.Agression.Guetteur.ApresMarcheAsync(cells);
        }

        /// <summary>
        /// Writes down where the walk ends. The map change works the way out from that cell, and
        /// until this was recorded the character was still officially standing wherever it logged
        /// in.
        /// </summary>
        private static (List<long> Cells, int Facing) Remember(byte[] payload, out bool refused)
        {
            refused = false;
            var nothing = (new List<long>(), Astresang.Server.Network.SessionContext.State.Orientation);

            byte[]? jrw = ConnectionProtocol.ReadPayload(payload, Op.Jrw);
            if (jrw == null || jrw.Length == 0) return nothing;

            long mapId = 0;
            var steps = new List<long>();

            foreach (var f in ProtoMessage.Parse(jrw).Fields)
            {
                if (f.FieldNumber == 1 && f.WireType == 0) mapId = f.VarIntValue;
                else if (f.FieldNumber == 2 && f.WireType == 2) steps = Unpack(f.BytesValue);
            }

            if (steps.Count == 0) return nothing;

            if (mapId > 0 && mapId != Astresang.Server.Network.SessionContext.State.MapId)
            {
                // The client believes it is on another map. Trusting it here would let a stray
                // message move the character anywhere, so it is refused and counted (étape D1a-30).
                Astresang.Server.Securite.Controles.Triches.Refuser("Marche",
                    $"le chemin est sur la carte {mapId}, le personnage sur la carte {SessionContext.State.MapId}");
                return nothing;
            }

            // Each step carries its cell in the low twelve bits and the way the character is
            // facing on that step above them.
            var cells = new List<long>();
            foreach (long step in steps) cells.Add(step & 0xFFF);

            // Nor is the path taken on trust any more: it has to start where the character stands
            // and end somewhere it can walk to (étape D1a-43).
            if (!Astresang.Server.Securite.Controles.ControleMarche.Accepte(
                    Astresang.Server.Network.SessionContext.State.MapId, cells))
            {
                refused = true;
                return nothing;
            }

            long mapIdDuChemin = Astresang.Server.Network.SessionContext.State.MapId;
            long last = steps[steps.Count - 1];
            int cell = (int)(last & 0xFFF);
            int facing = (int)(last >> 12);

            Astresang.Server.Network.SessionContext.State.CellId = cell;
            if (facing >= 0 && facing <= 7) Astresang.Server.Network.SessionContext.State.Orientation = facing;
            Astresang.Server.Network.SessionContext.State.PendingMovementMapId =
                Astresang.Server.Network.SessionContext.State.MapId;
            Astresang.Server.Network.SessionContext.State.PendingMovementCellId = cell;
            DatabaseManager.SaveCurrentCharacter();
            // Le jeu peut s'arrêter en chemin (jqe) puis repartir de là (étape D1b-132, INV-300).
            Ajouts.Marche.MarcheInterrompue.Noter(SessionContext.Current, mapIdDuChemin, cells);

            return (cells, Astresang.Server.Network.SessionContext.State.Orientation);
        }

        private static List<long> Unpack(byte[] packed)
        {
            var values = new List<long>();
            int i = 0;
            while (i < packed.Length)
            {
                long value = 0;
                int shift = 0;
                while (i < packed.Length)
                {
                    byte b = packed[i++];
                    value |= (long)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0) break;
                    shift += 7;
                }
                values.Add(value);
            }
            return values;
        }

        // ─── jqi: may I leave? ──────────────────────────────────────────────────

        /// <summary>
        /// The client has finished walking. At an edge this also asks permission to leave; on a
        /// floor passage it is the only notification that the destination cell was reached. The
        /// answer carries nothing but the id of the request, on root field 3.
        ///
        /// Without it the client never sends the jqk that names the map it wants, and the
        /// character stands on the border for good.
        /// </summary>
        public static async Task AllowMapExitAsync(NetworkStream stream, byte[] payload)
        {
            long request = ConnectionProtocol.RequestId(payload);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Jsq, null, request));

            // Toujours répondre avant de changer de map. L'ancien branchement retournait dès
            // qu'il trouvait une route sur la cellule et privait donc les sorties de bord de leur
            // jsq. Ici une cellule sans passage continue exactement vers le jqk habituel.
            Ajouts.Marche.MarcheInterrompue.Finir(SessionContext.Current);   // arrivé : plus rien à interrompre
            if (!TryTakeCompletedMovement(SessionContext.State, out long mapId, out int cellId))
                return;
            if (!Managers.TeleportManager.TryGetCellTrigger(mapId, cellId, out var route))
                return;
            if (!Managers.TeleportManager.PassageOuvert(route))   // étape D1b-256 : passage au sol à condition
            {
                Console.WriteLine($"[Téléportation] Case {cellId} sur {mapId} : condition « {route.Criterion} » non remplie.");
                return;
            }
            if (!await Astresang.Server.Ajouts.ZonesQuetes.GardeZones.PeutEntrerAsync(
                    stream, route.DestinationMapId, "Case de passage"))
                return;

            int landed = await TeleportHandler.ToRouteAsync(stream, route);
            if (landed >= 0)
            {
                Console.WriteLine($"[Téléportation] Cellule {cellId}, élément {route.ElementId}: " +
                                  $"{mapId} -> {route.DestinationMapId}, casilla {landed}.");
            }
        }

        /// <summary>
        /// Consomme une fin de mouvement une seule fois et seulement si la session se trouve
        /// encore exactement à la destination annoncée par le dernier <c>jrw</c>.
        /// </summary>
        internal static bool TryTakeCompletedMovement(SessionState state, out long mapId,
                                                      out int cellId)
        {
            mapId = state.PendingMovementMapId;
            cellId = state.PendingMovementCellId;
            state.PendingMovementMapId = 0;
            state.PendingMovementCellId = -1;

            return mapId > 0 && cellId >= 0 &&
                   state.MapId == mapId && state.CellId == cellId;
        }

        // ─── jqk: take me to this map ───────────────────────────────────────────

        public static async Task ChangeMapAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? jqk = ConnectionProtocol.ReadPayload(payload, Op.Jqk);
            if (jqk == null || jqk.Length == 0) return;

            long asked = 0;
            foreach (var f in ProtoMessage.Parse(jqk).Fields)
            {
                if (f.FieldNumber == 2 && f.WireType == 0) asked = f.VarIntValue;
            }
            if (asked <= 0) return;

            // Two ways of leaving a map that cannot happen, whatever the guess says: from inside a
            // fight, and from a cell off the border. The guess alone used to be enough to hop to
            // the map next door from anywhere on this one (étape D1a-30).
            if (GameState.IsInFight)
            {
                Astresang.Server.Securite.Controles.Triches.Refuser("Changement de carte",
                    $"vers la carte {asked} en plein combat");
                return;
            }
            if (FromEdge(Astresang.Server.Network.SessionContext.State.CellId) == Way.None)
            {
                Astresang.Server.Securite.Controles.Triches.Refuser("Changement de carte",
                    $"vers la carte {asked} depuis la case {Astresang.Server.Network.SessionContext.State.CellId}, loin du bord");
                return;
            }

            Way way = WayOut(Astresang.Server.Network.SessionContext.State.MapId, Astresang.Server.Network.SessionContext.State.CellId, asked);
            long target = TargetOf(Astresang.Server.Network.SessionContext.State.MapId, way,
                                   Astresang.Server.Network.SessionContext.State.CellId, asked);

            // Étape D1b-212 (n° 8) : même règle que la marche quand une fenêtre est ouverte.
            if (!await Astresang.Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.AvantLaMarcheAsync(SessionContext.Current, "changement de carte"))
            {
                await TeleportHandler.ToMapAsync(stream, SessionContext.State.MapId, SessionContext.State.CellId, casePosee: true);
                return;
            }

            if (target <= 0 || target == Astresang.Server.Network.SessionContext.State.MapId)
            {
                Console.WriteLine($"[Déplacement] Pas de carte {SensDuJournal(way)} de {Astresang.Server.Network.SessionContext.State.MapId}. " +
                                  $"Le client a demandé {asked} et reste où il est.");
                return;
            }

            // And never move onto a map the world data does not describe. The client cannot load
            // one either, so it would sit on the border while the database says it is somewhere
            // that does not exist — which is exactly what happened with 191105029.
            if (MapManager.GetMapInfo(target) == null)
            {
                Console.WriteLine($"[Déplacement] La carte {target} n'est pas dans les données du monde. Pas de déplacement.");
                return;
            }

            // Une zone fermée par une quête ne s'ouvre pas en marchant (étape D1b-09). Le client a déjà
            // lancé la sortie à l'écran : on lui recharge la carte où le serveur le garde.
            if (!await Astresang.Server.Ajouts.ZonesQuetes.GardeZones.PeutEntrerAsync(stream, target, "À pied"))
            {
                await TeleportHandler.ToMapAsync(stream, SessionContext.State.MapId, SessionContext.State.CellId, casePosee: true);
                return;
            }

            int arrival = Landing(target, Astresang.Server.Network.SessionContext.State.CellId, way);
            long oldMapId = SessionContext.State.MapId;

            // Étape D1b-132 (INV-352) : les fenêtres se ferment avant le chargement, comme pour une téléportation.
            await Astresang.Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.AvantDeChangerDeCarteAsync(
                SessionContext.Current, oldMapId, target);

            // El mapa cambia: lo que estuviera abierto en el anterior deja de estarlo.
            NpcHandler.Forget();
            WorkshopHandler.Forget();

            Astresang.Server.Network.SessionContext.State.MapId = target;
            Astresang.Server.Network.SessionContext.State.CellId = arrival;
            Astresang.Server.Network.SessionContext.State.Orientation = FacingFor(way, Astresang.Server.Network.SessionContext.State.Orientation);
            DatabaseManager.SaveCurrentCharacter();

            // Exactly the five the capture sends, in the same order. jsd first: the character is
            // leaving the map it was on, and the client has to be told before it is told to load
            // another one.
            byte[] actorLeft = ConnectionProtocol.BuildActorLeft(
                Astresang.Server.Network.SessionContext.State.CharacterId);
            await SessionContext.Current.SendAsync(actorLeft);
            await SessionRegistry.AnunciarMudanzaAsync(SessionContext.Current, oldMapId,
                Astresang.Server.Network.SessionContext.State.Orientation);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildLoadMap(target));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapClock());
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapDiscovered(target));

            Console.WriteLine($"[Déplacement] Changement de carte {SensDuJournal(way)} : {target}, arrivée sur la case {arrival} " +
                              $"orientée {Astresang.Server.Network.SessionContext.State.Orientation}. Attente du jrh.");
        }

        /// <summary>
        /// Teleports the current character to an arbitrary known roleplay map. The destination
        /// cell is selected from the map's walkable-cell data, as close to its centre as possible.
        /// Returns that cell, or null when the map cannot safely receive the character.
        /// </summary>
        public static async Task<int?> TeleportAsync(NetworkStream stream, long targetMapId)
        {
            if (targetMapId <= 0 || MapManager.GetMapInfo(targetMapId) == null) return null;
            // Les PNJ qui emmènent (bateaux, passeurs) ne passent pas une zone fermée (étape D1b-09).
            if (!await Astresang.Server.Ajouts.ZonesQuetes.GardeZones.PeutEntrerAsync(stream, targetMapId, "PNJ"))
                return null;

            IReadOnlyCollection<int> walkable;
            if (MapManager.WalkableCells.TryGetValue(targetMapId, out var roleplayCells) &&
                roleplayCells.Count > 0)
            {
                walkable = roleplayCells;
            }
            else
            {
                var fightCells = MapManager.GetFightWalkable(targetMapId);
                if (fightCells == null || fightCells.Count == 0) return null;
                walkable = fightCells;
            }

            const int centreCell = 280;
            int centreRow = centreCell / 14;
            int centreColumn = centreCell % 14;
            int arrival = -1;
            int bestDistance = int.MaxValue;
            foreach (int cell in walkable)
            {
                int row = cell / 14;
                int column = cell % 14;
                int distance = ((row - centreRow) * (row - centreRow)) +
                               ((column - centreColumn) * (column - centreColumn));
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                arrival = cell;
            }
            if (arrival < 0) return null;

            long oldMapId = SessionContext.State.MapId;
            await Astresang.Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.AvantDeChangerDeCarteAsync(
                SessionContext.Current, oldMapId, targetMapId);
            SessionContext.State.MapId = targetMapId;
            SessionContext.State.CellId = arrival;
            DatabaseManager.SaveCurrentCharacter();

            // Same map-change sequence as a normal border crossing. After jru the client answers
            // with jrh, and GameNodeProxy sends the actors and interactive elements of the map.
            byte[] actorLeft = ConnectionProtocol.BuildActorLeft(SessionContext.State.CharacterId);
            await SessionContext.Current.SendAsync(actorLeft);
            await SessionRegistry.AnunciarMudanzaAsync(SessionContext.Current, oldMapId);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildLoadMap(targetMapId));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapClock());
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapDiscovered(targetMapId));

            Console.WriteLine($"[Déplacement] Téléportation : carte {oldMapId} -> {targetMapId}, " +
                              $"case d'arrivée {arrival}. Attente du jrh.");
            return arrival;
        }

        /// <summary>
        /// Which way the character is leaving.
        ///
        /// The map id in jqk is a GUESS, not an instruction. The client works it out by arithmetic
        /// on the id it is standing on, and that only holds where the map next door happens to be
        /// the next id along. Two of the captures show the real server loading a different map
        /// from the one it was asked for, and the session of 14/08 shows the same thing from the
        /// other side: standing on 191105028 at [5,-17] and walking off the bottom, the client
        /// asked for 191105029, which does not exist. The map below is 188745734. We echoed the
        /// guess back in jru, the client had nothing to load, and the character stayed pinned to
        /// the border on cell 556 — every jrw after that starts from there.
        ///
        /// So the guess is only used when it happens to name one of the four neighbours, which is
        /// what makes it useful: it settles the corners, where the cell alone cannot say whether
        /// the character is leaving sideways or downwards. Otherwise the cell decides.
        /// </summary>
        private static Way WayOut(long from, int cell, long asked)
        {
            var scroll = MapManager.GetScrollAction(from);

            // Étape D1b-132 : d'abord un côté que la case touche. Dans un coin, la colonne gagnait toujours, et quand
            // deux côtés ont la même voisine le premier de la liste ci-dessous gagnait, même de l'autre bout de la carte.
            var asksFor = ToWay(Managers.BordsDeCarte.CoteDemande(from, cell, asked, scroll));
            if (asksFor != Way.None) return asksFor;
            if (scroll != null)
            {
                if (asked != 0 && scroll.RightMapId == asked) return Way.Right;
                if (asked != 0 && scroll.LeftMapId == asked) return Way.Left;
                if (asked != 0 && scroll.TopMapId == asked) return Way.Up;
                if (asked != 0 && scroll.BottomMapId == asked) return Way.Down;
            }

            return FromEdge(cell);
        }

        /// <summary>
        /// Which border the character is standing on. A map is fourteen cells across and forty
        /// rows down; the sides are the first and last column and the top and bottom are the first
        /// and last two rows, which is what the captured departures say: 405 and 322 leave
        /// sideways from columns 13 and 0, and 23 and 542 leave up and down from rows 1 and 38.
        ///
        /// A corner belongs to two of them at once. Sideways wins there, because the cell of
        /// arrival for a side is thirteen away and the one for a top or bottom is five hundred
        /// and thirty-two: getting a side wrong lands the character one row off, getting a
        /// vertical wrong lands it on the far side of the map.
        /// </summary>
        private static Way FromEdge(int cell)
        {
            int row = cell / 14;
            int column = cell % 14;

            if (column == 13) return Way.Right;
            if (column == 0) return Way.Left;
            if (row <= 1) return Way.Up;
            if (row >= 38) return Way.Down;

            Console.WriteLine($"[Déplacement] La case {cell} n'est sur aucun bord : impossible de savoir " +
                              "quelle sortie était voulue.");
            return Way.None;
        }

        private static Way ToWay(Managers.CoteDeCarte cote) => cote switch
        {
            Managers.CoteDeCarte.Droite => Way.Right,
            Managers.CoteDeCarte.Gauche => Way.Left,
            Managers.CoteDeCarte.Haut => Way.Up,
            Managers.CoteDeCarte.Bas => Way.Down,
            _ => Way.None,
        };

        private static Managers.CoteDeCarte ToCote(Way way) => way switch
        {
            Way.Right => Managers.CoteDeCarte.Droite,
            Way.Left => Managers.CoteDeCarte.Gauche,
            Way.Up => Managers.CoteDeCarte.Haut,
            Way.Down => Managers.CoteDeCarte.Bas,
            _ => Managers.CoteDeCarte.Aucun,
        };

        /// <summary>
        /// The client's own exception for that border first (its world graph, étape D1b-132), then the three goes below.
        /// </summary>
        private static long TargetOf(long from, Way way, int cell, long asked)
        {
            long forced = Managers.BordsDeCarte.Exception(from, ToCote(way), cell, faits: Managers.Quests.Log);
            if (forced != 0 && MapManager.GetMapInfo(forced) != null)
            {
                Console.WriteLine($"[Déplacement] Bord détourné d'après le client : {from}, {SensDuJournal(way)}, case {cell} : " +
                                  $"{forced} (demandé : {asked}).");
                return forced;
            }
            long voisine = Neighbour(from, way, asked);
            // Relecture D1b-185 (R2) : une variante sous condition du graphe ne passe pas par le repli sans sa condition.
            long gardee = Managers.BordsDeCarte.GarderLaVariante(from, ToCote(way), voisine, faits: Managers.Quests.Log);
            if (gardee != voisine)
                Console.WriteLine($"[Déplacement] Bord {from}, {SensDuJournal(way)}, case {cell} : {voisine} demande une condition " +
                                  $"non remplie, {(gardee == 0 ? "sortie refusée" : gardee.ToString())}.");
            return gardee;
        }

        /// <summary>
        /// The map that way, in three goes.
        ///
        /// The guess first, because most of the time it is right and it is the only one of the
        /// three that knows which of several maps sharing a square the player means. It is only
        /// taken when it names a map that exists AND sits on the square next door in the direction
        /// being walked, which is a real check: 191105029 passed neither.
        ///
        /// Then MapScrolls, which is the game's own list of neighbours. It is right where it is
        /// filled in, and it is filled in for 2.223 maps out of 15.360 — the map at [5,-16], where
        /// this went wrong twice, only has its top neighbour written down.
        ///
        /// And failing both, the coordinates, which every one of the 15.360 maps has. Where more
        /// than one map sits on a square the outdoor one wins, and within that the one in the same
        /// subarea: at [5,-17] there are four, one out in the open and three interiors.
        /// </summary>
        private static long Neighbour(long from, Way way, long asked)
        {
            if (way == Way.None) return 0;

            var here = MapManager.GetMapInfo(from);
            var guess = asked == 0 ? null : MapManager.GetMapInfo(asked);
            if (here != null && guess != null && IsNextDoor(here, guess, way)) return asked;

            var scroll = MapManager.GetScrollAction(from);
            long written = scroll == null ? 0 : way switch
            {
                Way.Right => scroll.RightMapId,
                Way.Left => scroll.LeftMapId,
                Way.Up => scroll.TopMapId,
                Way.Down => scroll.BottomMapId,
                _ => 0,
            };
            if (written != 0)
            {
                Console.WriteLine($"[Déplacement] Le client a demandé {asked} ; les données du monde disent que la carte " +
                                  $"{SensDuJournal(way)} de {from} est {written}.");
                return written;
            }

            if (here == null) return 0;
            long found = ByCoordinates(here, way);
            if (found != 0)
            {
                Console.WriteLine($"[Déplacement] Le client a demandé {asked} ; la carte {SensDuJournal(way)} de {from} " +
                                  $"est {found} d'après ses coordonnées.");
            }
            return found;
        }

        private static bool IsNextDoor(MapInfo here, MapInfo there, Way way) => way switch
        {
            Way.Right => there.PosX == here.PosX + 1 && there.PosY == here.PosY,
            Way.Left => there.PosX == here.PosX - 1 && there.PosY == here.PosY,
            Way.Up => there.PosY == here.PosY - 1 && there.PosX == here.PosX,
            Way.Down => there.PosY == here.PosY + 1 && there.PosX == here.PosX,
            _ => false,
        };

        private static long ByCoordinates(MapInfo here, Way way)
        {
            int x = here.PosX + (way == Way.Right ? 1 : way == Way.Left ? -1 : 0);
            int y = here.PosY + (way == Way.Down ? 1 : way == Way.Up ? -1 : 0);

            MapInfo? best = null;
            foreach (var candidate in MapManager.Maps.Values)
            {
                if (candidate.PosX != x || candidate.PosY != y) continue;
                if (best == null || Better(candidate, best, here)) best = candidate;
            }
            return best?.MapId ?? 0;
        }

        /// <summary>
        /// Out in the open beats an interior, the subarea we are already in beats another one,
        /// and after that the id nearest the one we are leaving — map ids are handed out in
        /// blocks, so a neighbour is usually numerically close.
        ///
        /// Measured against the 3.463 neighbours the world data does have written down: nearest
        /// id gets 71,0% of them right and lowest id 69,8%. Neither can do much better, because
        /// 27,2% of the real neighbours are not on the square next door at all — a good quarter of
        /// the borders in this game lead somewhere that is not simply one step over.
        /// </summary>
        private static bool Better(MapInfo candidate, MapInfo best, MapInfo here)
        {
            if (candidate.Outdoor != best.Outdoor) return candidate.Outdoor;

            bool candidateSame = candidate.SubAreaId == here.SubAreaId;
            bool bestSame = best.SubAreaId == here.SubAreaId;
            if (candidateSame != bestSame) return candidateSame;

            return Math.Abs(candidate.MapId - here.MapId) < Math.Abs(best.MapId - here.MapId);
        }

        /// <summary>
        /// The cell on the other side, checked against the map.
        ///
        /// The check is against the fight walkability and not against map_walkable_cells.json:
        /// that file trims the borders on purpose so that monsters do not spawn on them, and the
        /// border is precisely where somebody arriving from the next map lands. Asking it would
        /// drag every arrival several cells inland.
        /// </summary>
        private static int Landing(long map, int cell, Way way)
        {
            int arrival = way switch
            {
                Way.Right => cell - SideStep,
                Way.Left => cell + SideStep,
                Way.Up => cell + VerticalStep,
                Way.Down => cell - VerticalStep,
                _ => cell,
            };

            if (arrival < 0 || arrival > 559) arrival = cell;

            // D1b-52 : jugée sur la liste complète hors combat quand la carte l'a ; case bloquée : la plus proche
            // dans la partie qui touche le bord d'entrée (étape D1b-132, BordsDeCarte.Arrivee).
            int horsCombat = MapManager.RoleplayCells.TryGetValue(map, out var pleine)
                ? Managers.BordsDeCarte.Arrivee(pleine, arrival, Managers.BordsDeCarte.Oppose(ToCote(way)))
                : -1;
            if (horsCombat >= 0)
            {
                if (horsCombat != arrival)
                    Console.WriteLine($"[Déplacement] La case {arrival} de la carte {map} n'est pas praticable ; {horsCombat} à la place.");
                return horsCombat;
            }

            var walkable = MapManager.GetFightWalkable(map);
            if (walkable == null || walkable.Contains(arrival)) return arrival;

            int nearest = MapManager.GetNearestWalkableCell(map, arrival);
            Console.WriteLine($"[Déplacement] La case {arrival} de la carte {map} n'est pas praticable ; {nearest} à la place.");
            return nearest;
        }

        private static int FacingFor(Way way, int current) => way switch
        {
            Way.Right => 0,
            Way.Down => 2,
            Way.Left => 4,
            Way.Up => 6,
            _ => current,
        };
    }
}
