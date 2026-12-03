using System;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using Google.Protobuf;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    public static class MapChangeHandler
    {
        public static async Task HandleMapChangeRequest(NetworkStream stream, byte[] payload)
        {
            LogDebug("[Changement de carte] Reçu une demande de changement de carte (jos)");
            byte[]? inner = NetworkEnvelope.ExtractMessagePayload(payload, Op.Uri(Op.Jos));
            if (inner != null)
            {
                try
                {
                    // Natively parse jos using the compiled Protobuf class
                    var josMsg = Astresang.Protocol.Messages.jos.Parser.ParseFrom(inner);
                    long requestedMapId = josMsg.Fuou; // Field 1: destination map ID

                    if (requestedMapId > 0)
                    {
                        long oldMapId = SessionContext.State.MapId;
                        LogDebug($"[Changement de carte] Le client demande à passer sur la carte : {requestedMapId}");
                        
                        if (requestedMapId == Astresang.Server.Network.SessionContext.State.MapId)
                        {
                            LogDebug("[Changement de carte] La carte demandée est la carte actuelle. Passage ignoré.");
                            return;
                        }

                        // The destination comes from the client, and until now that was the end of
                        // it: whatever number arrived here was written into the session and saved.
                        // One edited packet reached any of the 15,360 maps in the game. Walking off
                        // an edge can only land on a map that touches this one, and MapScrolls says
                        // which four those are -- see MapManager.IsNeighbour.
                        if (!MapManager.IsNeighbour(SessionContext.State.MapId, requestedMapId))
                        {
                            Console.WriteLine($"[Changement de carte] Demande de passer de {SessionContext.State.MapId} " +
                                              $"à {requestedMapId}, qui ne sont pas des cartes voisines. Rien n'est fait.");
                            return;
                        }

                        // Zones fermées par une quête (étape D1b-09).
                        if (!await Astresang.Server.Ajouts.ZonesQuetes.GardeZones.PeutEntrerAsync(
                                stream, requestedMapId, "À pied (jos)"))
                            return;

                        // Calculate spawn cell on the new map based on transition direction
                        string direction = "Right"; // fallback
                        var oldMapInfo = MapManager.GetMapInfo(Astresang.Server.Network.SessionContext.State.MapId);
                        var newMapInfo = MapManager.GetMapInfo(requestedMapId);
                        if (oldMapInfo != null && newMapInfo != null)
                        {
                            if (newMapInfo.PosX > oldMapInfo.PosX) direction = "Right";
                            else if (newMapInfo.PosX < oldMapInfo.PosX) direction = "Left";
                            else if (newMapInfo.PosY > oldMapInfo.PosY) direction = "Down";
                            else if (newMapInfo.PosY < oldMapInfo.PosY) direction = "Up";
                        }
                        
                        int spawnCellId = GetTransitionSpawnCell(requestedMapId, Astresang.Server.Network.SessionContext.State.CellId, direction);
                        LogDebug($"[Changement de carte] Direction du passage : {direction} | Dernière case : {Astresang.Server.Network.SessionContext.State.CellId} | Nouvelle case d'arrivée : {spawnCellId}");
                        
                        int newOrientation = Astresang.Server.Network.SessionContext.State.Orientation;
                        if (direction == "Right") newOrientation = 1;
                        else if (direction == "Left") newOrientation = 5;
                        else if (direction == "Down") newOrientation = 3;
                        else if (direction == "Up") newOrientation = 7;
                        Astresang.Server.Network.SessionContext.State.Orientation = newOrientation;

                        Astresang.Server.Network.SessionContext.State.CellId = spawnCellId;
                        Astresang.Server.Network.SessionContext.State.MapId = requestedMapId;
                        DatabaseManager.SaveCurrentCharacter();
                        LogDebug($"[Changement de carte] Carte, case (CellId={spawnCellId}) et orientation ({Astresang.Server.Network.SessionContext.State.Orientation}) enregistrées dans la base.");

                        // Natively build and send joh (CurrentMapMessage)
                        var johMsg = new Astresang.Protocol.Messages.joh
                        {
                            Fumx = requestedMapId // Field 2: Map ID
                        };
                        byte[] johBytes = johMsg.ToByteArray();
                        byte[] johPacket = NetworkEnvelope.BuildGameNodePacket(Op.Uri(Op.Joh), johBytes);
                        
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, johPacket);

                        // Los dos avisos —jsd al mapa que deja, jsn al que llega— los da la misma
                        // pieza para los cuatro caminos que cambian de mapa. Aquí estaban escritos
                        // a mano, y era la única de las cuatro que los daba: el zaap, el borde y
                        // el .teleport se quedaron sin ellos y sólo se notaba jugando de dos en dos.
                        // Va detrás del joh para que el que llega esté ya contado en el mapa nuevo.
                        //
                        // La dirección que viaja en el jsd es la CARDINAL de las capturas —0
                        // derecha, 2 abajo, 4 izquierda, 6 arriba—, no el newOrientation de aquí
                        // arriba, que usa las impares (1/5/3/7). Las cuatro medidas están en la
                        // cabecera de WorldMoveHandler, sacadas de las capturas de Movimiento.
                        int haciaDonde = direction switch
                        {
                            "Right" => 0,
                            "Down" => 2,
                            "Left" => 4,
                            "Up" => 6,
                            _ => 0,
                        };
                        await SessionRegistry.AnunciarMudanzaAsync(SessionContext.Current, oldMapId, haciaDonde);

                        LogDebug($"[Changement de carte] Envoyé : joh natif (CurrentMapMessage) pour la carte : {requestedMapId}");
                    }
                }
                catch (Exception ex)
                {
                    LogDebug($"[-] Erreur de traitement natif du changement de carte : {ex.Message}");
                }
            }
        }

        public static async Task HandleMovementRequest(NetworkStream stream, byte[] payload)
        {
            if (Astresang.Server.Network.SessionContext.State.IsInFight)
            {
                // GameNodeProxy routes combat movement straight to FightHandler. Getting here means
                // the routing has changed and combat movement would end up being handled as
                // roleplay movement (a teleport, with no MP spent).
                Program.LogDebug("[Déplacement][ATTENTION] Un joi de combat est arrivé dans MapChangeHandler. " +
                                 "Vérifie l'aiguillage de GameNodeProxy : il doit aller à FightHandler.");
                return;
            }

            LogDebug("[Déplacement] Reçu GameMapMovementRequestMessage (joi)");
            byte[]? inner = NetworkEnvelope.ExtractMessagePayload(payload, "type.ankama.com/joi");
            if (inner != null)
            {
                try
                {
                    // Natively parse joi using the compiled Protobuf class
                    var joiMsg = Astresang.Protocol.Messages.joi.Parser.ParseFrom(inner);
                    var pathList = joiMsg.Fune;

                    // The map is NOT taken from the request. It used to be, with a comment saying
                    // it prevented desynchronisation, and what it actually did was let a movement
                    // packet -- the most ordinary one in the game, sent on every step -- carry any
                    // map id it liked and be believed: written into the session, saved to the
                    // database, and broadcast to whoever was standing there. Walking cannot change
                    // which map you are on. That is what jos is for, and jos now checks the two
                    // maps touch. If the client thinks it is somewhere else, the server is right.
                    //
                    // It has to be replaced HERE and not further down, because mapId is also what
                    // the broadcast and the mob-collision check below go by.
                    if (joiMsg.Funb != SessionContext.State.MapId)
                    {
                        Console.WriteLine($"[Déplacement] Le client dit se déplacer sur la carte {joiMsg.Funb} " +
                                          $"et il est sur la carte {SessionContext.State.MapId}. On garde celle du serveur.");
                    }

                    long mapId = SessionContext.State.MapId;

                    int lastCell = 0;
                    int orientation = Astresang.Server.Network.SessionContext.State.Orientation;
                    if (pathList.Count > 0)
                    {
                        lastCell = pathList[^1] % 4096;
                        int extractedOrientation = pathList[^1] / 4096;
                        if (extractedOrientation >= 0 && extractedOrientation <= 7)
                        {
                            orientation = extractedOrientation;
                        }
                    }

                    if (lastCell > 0)
                    {
                        Astresang.Server.Network.SessionContext.State.CellId = lastCell;
                        Astresang.Server.Network.SessionContext.State.Orientation = orientation;
                        Console.WriteLine($"[Déplacement] Mis à jour : CellId = {lastCell}, MapId = {mapId}, Orientation = {orientation}");
                        DatabaseManager.SaveCurrentCharacter();
                        Console.WriteLine("[Déplacement] Case, carte et orientation enregistrées dans la base.");
                    }

                    // Build and send joo (Movement Broadcast) natively using compiled class
                    var jooMsg = new Astresang.Protocol.Messages.joo
                    {
                        Funv = Astresang.Server.Network.SessionContext.State.CharacterId,
                        Funz = 2
                    };
                    jooMsg.Funw.AddRange(pathList);

                    byte[] jooBytes = jooMsg.ToByteArray();
                    byte[] jooPacket = NetworkEnvelope.BuildGameNodePacket("type.ankama.com/joo", jooBytes);
                    int delivered = await SessionRegistry.BroadcastToMapAsync(mapId, jooPacket);
                    Console.WriteLine($"[Déplacement] joo diffusé pour le personnage {Astresang.Server.Network.SessionContext.State.CharacterId} à {delivered} session(s)");

                    // Mob Collision Detection: Check if the destination cell has a mob group
                    if (!Astresang.Server.Network.SessionContext.State.IsInFight && lastCell > 0)
                    {
                        var mob = Managers.MobSpawnManager.GetMobAtCell(mapId, lastCell);
                        if (mob != null)
                        {
                            Console.ForegroundColor = ConsoleColor.Magenta;
                            Console.WriteLine($"[COMBAT !] Le joueur touche le groupe de monstres #{mob.MobId} sur la case {mob.CellId} de la carte {mapId} ! Lancement du combat PvM...");
                            Console.ResetColor();
                            await FightHandler.InitiateFightFromMobCollision(stream, mob, mapId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Déplacement] Erreur de traitement du déplacement natif : {ex.Message}");
                }
            }
        }

        public static async Task HandleMovementConfirm(NetworkStream stream)
        {
            Console.WriteLine("[Nœud de jeu] Reçu la confirmation de déplacement (jpp)");
            
            using var ms = new MemoryStream();
            var output = new CodedOutputStream(ms);
            output.WriteTag((uint)((3 << 3) | 0)); // Field 3, VarInt
            output.WriteInt64(-1); // Validation status / reference
            output.Flush();
            
            byte[] joqPayload = ms.ToArray();
            byte[] joqPacket = NetworkEnvelope.BuildGameNodePacket("type.ankama.com/joq", joqPayload);
            
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, joqPacket);
            Console.WriteLine("[Nœud de jeu] Envoyé : joq généré à la volée (validation du déplacement)");
        }

        private static int GetTransitionSpawnCell(long targetMapId, int lastCellId, string direction)
        {
            int row = lastCellId / 14;
            int col = lastCellId % 14;

            if (row < 10) row = 10;
            if (row > 26) row = 26;
            if (col < 4) col = 4;
            if (col > 9) col = 9;
            
            int rawCell = lastCellId;
            if (direction == "Right")
            {
                rawCell = row * 14 + 2;
            }
            else if (direction == "Left")
            {
                rawCell = row * 14 + 11;
            }
            else if (direction == "Down")
            {
                rawCell = 8 * 14 + col;
            }
            else if (direction == "Up")
            {
                rawCell = 28 * 14 + col;
            }

            return MapManager.GetNearestWalkableCell(targetMapId, rawCell);
        }

        private static void LogDebug(string msg)
        {
            Program.LogDebug(msg);
        }
    }
}
