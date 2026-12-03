using System;
using System.IO;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Google.Protobuf;
using Astresang.Server.Network;
using Astresang.Protocol.Messages;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    public static class CharacterSelectionHandler
    {
        /// <summary>
        /// Effect action IDs used inside irm effect entries (f11), keyed by internal stat ID.
        /// Observed in the official capture: 125=Vitality, 174=Initiative, 138=Power.
        /// </summary>
        private static readonly Dictionary<int, int> EffectActionIdByStatId = new Dictionary<int, int>
        {
            { 1, 111 },  // AP
            { 2, 128 },  // MP
            { 10, 118 }, // Strength
            { 11, 125 }, // Vitality
            { 12, 124 }, // Wisdom
            { 13, 123 }, // Chance
            { 14, 119 }, // Agility
            { 15, 126 }, // Intelligence
            { 16, 112 }, // Damage
            { 18, 115 }, // Critical
            { 25, 138 }, // Power
            { 44, 174 }, // Initiative
        };

        private static readonly HashSet<int> IntrepidSetGids = new HashSet<int> { 10784, 10785, 10794, 10797, 10798, 10799, 10800, 10801 };

        /// <summary>
        /// Builds the real inventory message (irm) payload from Astresang.Server.Network.SessionContext.State.Inventory.
        /// Schema observed in the official world-entering capture (frame #11):
        ///   irm { repeated f3: { f2: position (63 = bag, 0-15 = equipped slot, omitted when 0),
        ///                        f5: { f1: quantity,
        ///                              repeated f2: effect { f10: value, f11: actionId },
        ///                              f4: uid, f5: gid } } }
        /// NOTE: the former target "icw" is NOT the inventory — the official icw payload carries
        /// guild territory data (coordinates + guild emblems) and must stream through untouched.
        /// </summary>
        public static byte[] BuildDynamicIrmPayload()
        {
            var irmMsg = new ProtoMessage();

            foreach (var item in Astresang.Server.Network.SessionContext.State.GetInventoryCopy())
            {
                var detailMsg = new ProtoMessage();

                // f1: quantity
                detailMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = item.Quantity });

                // repeated f2: stat effects { f10: value, f11: actionId }
                    foreach (var kvp in item.Effects)
                    {
                        var effectMsg = new ProtoMessage();
                        if (kvp.Value != 0)
                            effectMsg.Fields.Add(new ProtoField { FieldNumber = 10, WireType = 0, VarIntValue = kvp.Value });
                        effectMsg.Fields.Add(new ProtoField { FieldNumber = 11, WireType = 0, VarIntValue = kvp.Key });
                        detailMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = effectMsg.ToByteArray() });
                    }

                // Weapon damage roll of the starter sword, as seen in the capture: { f4: dice{f1:6,f2:5}, f11:95 }
                if (item.ItemId == 10797)
                {
                    var diceMsg = new ProtoMessage();
                    diceMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 0, VarIntValue = 6 });
                    diceMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = 5 });
                    var dmgMsg = new ProtoMessage();
                    dmgMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 2, BytesValue = diceMsg.ToByteArray() });
                    dmgMsg.Fields.Add(new ProtoField { FieldNumber = 11, WireType = 0, VarIntValue = 95 });
                    detailMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = dmgMsg.ToByteArray() });
                }

                // Marker effect present on every Intrepid set piece in the official capture (f11=981, no value)
                if (IntrepidSetGids.Contains(item.ItemId))
                {
                    var markerMsg = new ProtoMessage();
                    markerMsg.Fields.Add(new ProtoField { FieldNumber = 11, WireType = 0, VarIntValue = 981 });
                    detailMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = markerMsg.ToByteArray() });
                }

                // f4: uid, f5: gid
                detailMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = item.Uid });
                detailMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 0, VarIntValue = item.ItemId });

                var itemMsg = new ProtoMessage();
                if (item.Position != 0)
                    itemMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = item.Position });
                itemMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 2, BytesValue = detailMsg.ToByteArray() });

                irmMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 2, BytesValue = itemMsg.ToByteArray() });
            }

            // Field 4 is kamas
            irmMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = Astresang.Server.Network.SessionContext.State.Kamas });

            return irmMsg.ToByteArray();
        }

        public static async Task HandleAuthRequest(NetworkStream stream, byte[] payload, string payloadStr)
        {
            if (payloadStr.Contains("type.ankama.com/jtk"))
            {
                Console.WriteLine("[Nœud de jeu] Reçu une nouvelle demande d'authentification (jtk)");
                byte[] jtmFrame = NetworkEnvelope.ConvertHexStringToByteArray("33-0A-31-12-2F-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6A-74-6D-12-18-08-01-12-14-32-30-33-35-2D-30-31-2D-30-31-54-30-30-3A-30-30-3A-30-30-5A");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, jtmFrame);
                Console.WriteLine("[Nœud de jeu] Envoyé : nouvelle authentification acceptée (jtm)");
            }
            else if (payloadStr.Contains("type.ankama.com/knx"))
            {
                Console.WriteLine("[Nœud de jeu] Reçu une nouvelle demande d'authentification (knx) [3.6]");
                byte[] frame557 = NetworkEnvelope.ConvertHexStringToByteArray("19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6F-66-24-1A-22-0A-20-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6C-6F-72-12-09-08-78-10-DC-BC-D5-D9-05-19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-68-6E-70-19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6E-72-19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6D-66-61-19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6D-65-7A-19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-68-6E-76");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, frame557);
                Console.WriteLine("[Nœud de jeu] Envoyé : authentification acceptée et paquets de poignée de main (frame557)");

                byte[] klpFrame = NetworkEnvelope.ConvertHexStringToByteArray("1D-1A-1B-0A-19-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6C-70-12-02-10-00");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, klpFrame);
                Console.WriteLine("[Nœud de jeu] Envoyé : liste des personnages (klp) - vide [nouvelle version]");
            }
            else
            {
                Console.WriteLine("[Nœud de jeu] Reçu une demande d'authentification (ise)");
                byte[] iuaFrame = NetworkEnvelope.ConvertHexStringToByteArray("28-0A-26-12-24-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-69-75-61-12-0D-0A-02-14-23-10-06-18-A2-82-D8-B0-AF-1A");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, iuaFrame);
                Console.WriteLine("[Nœud de jeu] Envoyé : authentification acceptée (iua) [ancienne version]");
                
                byte[] isjFrame = NetworkEnvelope.ConvertHexStringToByteArray("19-0A-17-12-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-69-75-6A");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, isjFrame);
                Console.WriteLine("[Nœud de jeu] Envoyé : liste des personnages (isj) - vide [ancienne version]");
            }
        }

        /// <summary>
        /// Character list requests from older client builds.
        ///
        /// In 3.6.10.10 the list is no longer requested this way: it arrives inside the welcome
        /// burst as soon as the client presents its ticket. This is kept for the old opcodes.
        /// </summary>
        public static async Task HandleCharacterListRequest(NetworkStream stream, byte[] payload, string payloadStr, long accountId, int serverId)
        {
            if (payloadStr.Contains("type.ankama.com/kpc"))
            {
                Console.WriteLine("[Nœud de jeu] Reçu une demande de ticket/ping (kpc) [3.6]");
                byte[] frame558 = NetworkEnvelope.ConvertHexStringToByteArray("19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6F-73");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, frame558);
                Console.WriteLine("[Nœud de jeu] Envoyé : état de sélection du serveur (frame558) en réponse à kpc");
            }
            else if (payloadStr.Contains(Op.Uri(Op.Ksx)))
            {
                Console.WriteLine("[Nœud de jeu] Reçu une demande de liste des personnages (ksx) [3.6] - en attente de kpa");
            }
            else if (payloadStr.Contains(Op.Uri(Op.Kpa)))
            {
                Console.WriteLine("[Nœud de jeu] Reçu une demande de liste des personnages (kpa) [3.6] - envoi de la liste");
                
                var dbChars = DatabaseManager.GetCharactersByAccountId(accountId, serverId);
                string activeCharName = "";
                long activeCharId = 0;
                int level = 1;
                string lookHex = "";

                if (dbChars.Count > 0)
                {
                    activeCharName = dbChars[0].Name;
                    activeCharId = dbChars[0].Id;
                    level = dbChars[0].Level;
                    lookHex = dbChars[0].LookHex;
                }

                byte[] frame562 = NetworkEnvelope.ConvertHexStringToByteArray("19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6D-65-73");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, frame562);
                
                byte[] frame563 = NetworkEnvelope.ConvertHexStringToByteArray("1F-1A-1D-0A-1B-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6E-76-12-04-08-01-10-01");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, frame563);
                
                byte[] frame564 = NetworkEnvelope.ConvertHexStringToByteArray("1D-1A-1B-0A-19-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6E-76-12-02-08-01");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, frame564);
                
                byte[] frame565 = NetworkEnvelope.ConvertHexStringToByteArray("19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6B-6E-76");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, frame565);
                
                // Send ksq (character list containing active character name/ID)
                byte[] frame566 = BuildKsqPacket(activeCharName, activeCharId, level);
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, frame566);
                
                byte[] frame568 = NetworkEnvelope.ConvertHexStringToByteArray("19-1A-17-0A-15-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6A-72-66");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, frame568);
                
                Console.WriteLine("[Nœud de jeu] Envoyé : liste des personnages (ksq) et monde prêt (jrf)");
            }
            else
            {
                Console.WriteLine("[Nœud de jeu] Reçu une demande de liste des personnages (jto)");
                byte[] ldtFrame = NetworkEnvelope.ConvertHexStringToByteArray("1B-0A-19-12-17-0A-13-74-79-70-65-2E-61-6E-6B-61-6D-61-2E-63-6F-6D-2F-6C-64-74-12-00");
                await Astresang.Protocol.NetworkMessage.WriteRawFrameAsync(stream, ldtFrame);
                Console.WriteLine("[Nœud de jeu] Envoyé : liste des personnages (ldt) - vide");
            }
        }

        /// <summary>
        /// Character selection. The id comes in field 1 of the message, inside the wrapper
        /// (kvw in 3.6.10.10, ksl in older builds). The kvl sent immediately after character
        /// creation is different: field 1 is the success boolean and field 2 is the character id.
        ///
        /// Returns false if the character does not exist or does not belong to the session's
        /// account. There used to be a default id: when the message carried none, the same
        /// character was always loaded, so any account ended up playing with it.
        /// </summary>
        public static bool HandleCharacterSelectionRequest(byte[] framePayload, long accountId)
        {
            long characterIdToLoad = 0;
            try
            {
                characterIdToLoad = ReadSelectedCharacterId(framePayload);
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[-] Erreur de lecture de l'id du personnage : {ex.Message}");
            }

            return SelectCharacter(characterIdToLoad, accountId);
        }

        /// <summary>
        /// The same selection when the SERVER names the character: the kwb of a reconnection
        /// into a fight carries no id, the fight does.
        /// </summary>
        public static bool SelectCharacter(long characterIdToLoad, long accountId)
        {
            if (characterIdToLoad <= 0)
            {
                Console.WriteLine("[Nœud de jeu] La sélection de personnage ne contenait aucun id de personnage.");
                return false;
            }

            // Sin cuenta no se selecciona nada. Esto estaba escrito como «accountId > 0 && ...»,
            // o sea que la comprobación se apagaba sola justo en el caso que tenía que cazar: un
            // socket que manda el kvw ANTES del kqz llega aquí con cuenta cero, se salta la
            // comprobación entera y carga la ficha de quien quiera. Y como después se escribe
            // encima al guardar, no era sólo mirar.
            //
            // La cuenta se resuelve al canjear el ticket en kqz, y si el ticket no vale la sesión
            // se cierra ahí mismo, así que en el camino bueno esto nunca es cero.
            if (accountId <= 0)
            {
                Console.WriteLine($"[Nœud de jeu] Sélection de personnage sans compte résolu " +
                                  $"(personnage {characterIdToLoad}). Le ticket n'a pas été présenté.");
                return false;
            }

            if (!DatabaseManager.CharacterBelongsToAccount(characterIdToLoad, accountId))
            {
                Console.WriteLine($"[Nœud de jeu] Le personnage {characterIdToLoad} n'appartient pas au " +
                                  $"compte {accountId}.");
                return false;
            }

            // Ya en juego en otra conexión: esa se cierra y guarda ANTES de cargar (étape D1a-43).
            // Vérifier et prendre la place d'un seul geste (étape D1b-123) : deux connexions qui choisissaient
            // le même personnage au même instant passaient toutes les deux, aucune ne le portant encore.
            bool dbCharacterLoaded;
            lock (Securite.Controles.ControleConnexion.PorteDe(characterIdToLoad))
            {
                if (!Securite.Controles.ControleConnexion.LibererLaPlace(characterIdToLoad)) return false;

                Console.WriteLine($"[Nœud de jeu] Personnage {characterIdToLoad} sélectionné.");
                dbCharacterLoaded = DatabaseManager.LoadCharacter(characterIdToLoad);
            }
            if (!dbCharacterLoaded)
            {
                Console.WriteLine($"[Nœud de jeu] Impossible de charger le personnage {characterIdToLoad}.");
                return false;
            }
            // Primero se lee la visita anterior y sólo después se pisa: al revés, lo que se le
            // enseñaría al jugador es la conexión de ahora mismo, que no le dice nada.
            // La visite précédente du COMPTE, tous personnages confondus (DP-32, A13) : qu'un autre soit entré
            // avec un autre personnage se voit aussi. Aucune : c'est une première entrée, et rien ne se
            // rappelle. Le repli sur le personnage rendait alors la visite qu'on venait d'écrire
            // (« Dernière connexion : aujourd'hui » à un personnage neuf, étape D1b-123).
            SessionContext.State.PreviousVisit = Admin.Entree.Accueil.VisitePrecedente(accountId);
            DatabaseManager.TouchLastConnection(characterIdToLoad, SessionContext.State.ClientIp);

            try
            {
                var statsMsg = new ProtoMessage();
                
                var breedSexMsg = new ProtoMessage();
                breedSexMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = Astresang.Server.Network.SessionContext.State.Breed });
                breedSexMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = Astresang.Server.Network.SessionContext.State.Sex });
                statsMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = breedSexMsg.ToByteArray() });
                
                statsMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 0, VarIntValue = Astresang.Server.Network.SessionContext.State.CharacterLevel });
                
                statsMsg.Fields.Add(new ProtoField { FieldNumber = 4, WireType = 0, VarIntValue = accountId });

                var alignMsg = new ProtoMessage();
                alignMsg.Fields.Add(new ProtoField { FieldNumber = 6, WireType = 0, VarIntValue = 1 });
                statsMsg.Fields.Add(new ProtoField { FieldNumber = 5, WireType = 2, BytesValue = alignMsg.ToByteArray() });

                statsMsg.Fields.Add(new ProtoField { FieldNumber = 7, WireType = 0, VarIntValue = 1 });

                var lgkMsg = new ProtoMessage();
                lgkMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = statsMsg.ToByteArray() });
                lgkMsg.Fields.Add(new ProtoField { FieldNumber = 3, WireType = 2, BytesValue = System.Text.Encoding.UTF8.GetBytes(Astresang.Server.Network.SessionContext.State.CharacterName) });

                var humanoidInfo = new ProtoMessage();
                humanoidInfo.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = lgkMsg.ToByteArray() });

                var detailsMsg = new ProtoMessage();
                if (Astresang.Server.Network.SessionContext.State.LookBytes != null && Astresang.Server.Network.SessionContext.State.LookBytes.Length > 0)
                {
                    detailsMsg.Fields.Add(new ProtoField { FieldNumber = 1, WireType = 2, BytesValue = Astresang.Server.Network.SessionContext.State.LookBytes });
                }
                detailsMsg.Fields.Add(new ProtoField { FieldNumber = 2, WireType = 2, BytesValue = humanoidInfo.ToByteArray() });

                Astresang.Server.Network.SessionContext.State.PlayerActorDetails = detailsMsg.ToByteArray();
                Program.LogDebug($"[Nœud de jeu] PlayerActorDetails construit depuis la base (nom : {Astresang.Server.Network.SessionContext.State.CharacterName}, race : {Astresang.Server.Network.SessionContext.State.Breed}, niveau : {Astresang.Server.Network.SessionContext.State.CharacterLevel}, longueur : {Astresang.Server.Network.SessionContext.State.PlayerActorDetails.Length} octets).");
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[-] Erreur de construction des détails de l'acteur joueur : {ex.Message}");
            }
            
            if (dbCharacterLoaded)
            {
                Program.LogDebug($"[Stats de départ] Stats chargées depuis la base pour {Astresang.Server.Network.SessionContext.State.CharacterName} (capital : {Astresang.Server.Network.SessionContext.State.CharacterRemainingPoints}).");
            }
            else
            {
                Program.LogDebug($"[Stats de départ] Personnage {characterIdToLoad} introuvable dans la base — les stats gardent les valeurs par défaut en mémoire.");
            }

            var dbInventory = DatabaseManager.LoadInventory(characterIdToLoad);
            if (dbInventory.Count == 0)
            {
                // Étape D1b-237b : un sac vide reste vide. Avant, un inventaire « de départ » écrit en dur (la panoplie
                // de l'intrépide et 9 objets de l'émulateur d'origine, toujours les mêmes uid) était posé ici à chaque
                // chargement d'un sac vide : un personnage né dans le tutoriel (le kit vient à la sortie) le recevait
                // malgré depart.kit, et un joueur qui vidait son sac le recevait de nouveau. Le kit ne vient que de
                // depart.kit (CharacterCreationHandler.StarterItems, Tutoriel.SortirAsync).
                Program.LogDebug("[Chargement de l'inventaire] Sac vide en base : rien n'est ajouté (le kit vient de depart.kit).");
                Astresang.Server.Network.SessionContext.State.SetInventory(new List<PlayerItem>());
            }
            else
            {
                Program.LogDebug($"[Chargement de l'inventaire] {dbInventory.Count} objets chargés depuis la base. Ils deviennent l'inventaire actif.");
                Astresang.Server.Network.SessionContext.State.SetInventory(dbInventory);
            }

            Astresang.Server.Network.SessionContext.State.ClearEquippedItems();
            foreach (var item in Astresang.Server.Network.SessionContext.State.GetInventoryCopy())
            {
                Managers.Equipment.RememberWorn(item.Uid, item.Position, item.RawEffects);
            }

            return true;
        }

        /// <summary>
        /// Un choix de personnage qui arrive alors qu'on est déjà dans le monde (étape D1b-123). Le jeu
        /// envoie son <c>kvw</c> deux fois à ~50 ms d'écart : le second renvoyait tout le bloc d'entrée
        /// et republiait l'entrée. Il est ignoré. Un autre personnage, sans être repassé par la liste
        /// (<c>kqq</c>, qui sauve et sort du monde), n'est pas un geste du jeu : refusé et noté.
        /// </summary>
        /// <returns>Vrai si le choix était le même personnage (un doublon).</returns>
        internal static bool IgnorerChoixEnJeu(GameSession session, byte[] framePayload)
        {
            long demande;
            try { demande = ReadSelectedCharacterId(framePayload); }
            catch (Exception) { demande = 0; }

            // Le kwb (revenir dans son combat) ne nomme personne : c'est forcément le sien.
            if (demande == 0 || demande == session.CharacterId)
            {
                Console.WriteLine($"[Nœud de jeu] Choix du personnage {session.CharacterId} reçu une seconde fois : " +
                                  "il est déjà en jeu, le bloc d'entrée ne repart pas.");
                return true;
            }
            Securite.Controles.Triches.Refuser("Connexion", $"choix du personnage {demande} sans quitter le monde");
            return false;
        }

        /// <summary>Reads the two selection layouts without mistaking kvl's success flag for id 1.</summary>
        internal static long ReadSelectedCharacterId(byte[] framePayload)
        {
            byte[]? selection = ConnectionProtocol.ReadPayload(framePayload, Op.Kvw)
                                ?? ConnectionProtocol.ReadPayload(framePayload, Op.Ksl);
            int idField = 1;

            if (selection == null)
            {
                selection = ConnectionProtocol.ReadPayload(framePayload, Op.Kvl);
                idField = 2;
            }

            if (selection == null || selection.Length == 0) return 0;
            var message = ProtoMessage.Parse(selection);
            return message.Fields.FirstOrDefault(
                field => field.FieldNumber == idField && field.WireType == 0)?.VarIntValue ?? 0;
        }

        private static byte[] BuildKsqPacket(string characterName, long characterId, int level)
        {
            // 1. Build character details (lgz.lgy.lgx)
            using var detailsMs = new MemoryStream();
            {
                var output = new CodedOutputStream(detailsMs);
                byte[] lookBytes = NetworkEnvelope.ConvertHexStringToByteArray("12-26-08-01-18-03-22-18-A2-8B-9B-0F-CB-E5-F6-15-A4-E1-B9-19-92-A6-C8-20-88-8C-A0-28-F5-B7-CB-34-2A-03-5B-E4-10-42-01-34-32-02-20-01-38-09");
                
                if (Astresang.Server.Network.SessionContext.State.PlayerActorDetails != null)
                {
                    try
                    {
                        var detailsMsg = ProtoMessage.Parse(Astresang.Server.Network.SessionContext.State.PlayerActorDetails);
                        var gbfoField = detailsMsg.Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
                        if (gbfoField != null)
                        {
                            var gbfoMsg = ProtoMessage.Parse(gbfoField.BytesValue);
                            var gbewField = gbfoMsg.Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
                            if (gbewField != null)
                            {
                                byte[] lookRawBytes = gbewField.BytesValue;
                                using var wrapMs = new MemoryStream();
                                var wrapOut = new CodedOutputStream(wrapMs);
                                wrapOut.WriteTag((uint)((2 << 3) | 2));
                                wrapOut.WriteBytes(ByteString.CopyFrom(lookRawBytes));
                                wrapOut.Flush();
                                lookBytes = wrapMs.ToArray();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Program.LogDebug($"[Paquet ksq] Erreur d'extraction de l'apparence sans schéma : {ex.Message}");
                    }
                }
                
                output.WriteTag((uint)((2 << 3) | 2));
                output.WriteBytes(ByteString.CopyFrom(lookBytes));

                // Tag 3 (wire type 2): Name
                output.WriteTag((uint)((3 << 3) | 2));
                output.WriteString(characterName);

                // Tag 6 (wire type 0): Level
                output.WriteTag((uint)((6 << 3) | 0));
                output.WriteInt32(level);

                output.Flush();
            }
            byte[] detailsBytes = detailsMs.ToArray();

            // 2. Build character (lgz)
            using var characterMs = new MemoryStream();
            {
                var output = new CodedOutputStream(characterMs);
                // Tag 1 (wire type 2): details
                output.WriteTag((uint)((1 << 3) | 2));
                output.WriteBytes(ByteString.CopyFrom(detailsBytes));

                // Tag 2 (wire type 0): character ID
                output.WriteTag((uint)((2 << 3) | 0));
                output.WriteInt64(characterId);

                output.Flush();
            }
            byte[] characterBytes = characterMs.ToArray();

            // 3. Build ksq
            using var ksqMs = new MemoryStream();
            {
                var output = new CodedOutputStream(ksqMs);
                // Tag 1 (wire type 2): repeated character
                output.WriteTag((uint)((1 << 3) | 2));
                output.WriteBytes(ByteString.CopyFrom(characterBytes));
                output.Flush();
            }
            byte[] ksqBytes = ksqMs.ToArray();

            return NetworkEnvelope.BuildGameNodePacket("type.ankama.com/ksq", ksqBytes);
        }

        // The character list (kvi) is now built by ConnectionProtocol.BuildCharactersList.
        // The version that used to live here could not work: it put the character id where the
        // level goes, the level inside the look block and the account id where the character id
        // goes, on top of wrapping the message in the wrong root field.
    }
}
