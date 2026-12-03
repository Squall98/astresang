using System;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// La ventana de apariencias: ponerse y quitarse prendas cosméticas.
    ///
    /// Funciona por BORRADOR, y eso es lo que hay que respetar para que se vea bien:
    ///
    ///   cliente  lyk                    abre la ventana
    ///   cliente  lyy { f1: uuid }       pide el estado         → servidor lxo
    ///   cliente  lys { f1: objeto, f2: variante }              → servidor lxc + lwz { f1:1, f3: hueco }
    ///   cliente  lyf { f2: objeto, f3: hueco }                 → servidor lxc + lyj { f3: 1 }
    ///   cliente  lyf { f3: hueco }      quitar del hueco       → servidor lxc + lyj { f3: 1 }
    ///   cliente  lxg { f1: hueco, f3: 1 }  ocultar             → servidor lxc + lxk { f1: 1 }
    ///   cliente  lxs                    GUARDAR                → servidor jsn + kmb + lxc, y lyu
    ///
    /// La diferencia entre los dos de poner: el `lys` deja que el servidor decida el hueco —y se lo
    /// devuelve en el `lwz`— y admite variante, que es lo que usan los "objevivos" para imitar una
    /// prenda u otra. El `lyf` dice el hueco directamente y no tiene variante.
    ///
    /// Y lo importante: mientras se toquetea, el servidor manda SOLO `lxc`, que es la vista previa
    /// del panel y no la ve nadie más. Hasta que no llega el `lxs` no salen el `jsn` ni el `kmb`,
    /// que son los que enseñan el aspecto nuevo al resto del mapa. Comprobado en las catorce
    /// capturas que acaban guardando.
    /// </summary>
    public static class AppearanceHandler
    {
        /// <summary>El lyy trae un uuid de personaje; el lxo devuelve uno de vista previa.</summary>
        private static string DraftIdOf(long characterId)
            => ConnectionProtocol.LookIdOf(characterId * 31 + 7);

        /// <summary>Abrir la ventana. El lyk va solo y no lleva respuesta propia.</summary>
        public static async Task OpenAsync(NetworkStream stream, long accountId)
        {
            await PreviewAsync(stream);
            await Task.CompletedTask;
        }

        /// <summary>El estado completo de la ventana.</summary>
        public static async Task SendStateAsync(NetworkStream stream, byte[] frame)
        {
            var character = DatabaseManager.GetCharacterById(Astresang.Server.Network.SessionContext.State.CharacterId);
            if (character == null) return;

            // D1b-05 : le lyy est la demande de PORTER une tenue (OutfitEquipRequest) :
            // lyy { f1: uuid de la tenue, f2: ? }. À l'ouverture de la fenêtre, le client l'envoie avec
            // la tenue déjà portée ; un double-clic dans « Mes tenues » l'envoie avec une autre.
            string uuid = "";
            long genre = 0;
            byte[]? lyy = ConnectionProtocol.ReadPayload(frame, "lyy");
            if (lyy != null)
            {
                foreach (var f in ProtoMessage.Parse(lyy).Fields)
                {
                    if (f.FieldNumber == 1 && f.WireType == 2) uuid = Encoding.UTF8.GetString(f.BytesValue);
                    else if (f.FieldNumber == 2 && f.WireType == 0) genre = f.VarIntValue;
                }
            }
            bool change = await Ajouts.Tenues.ServiceTenues.PorterSiAutreAsync(character.Id, uuid, genre);
            if (change)
            {
                // D1b-133 : une tenue ne redonne pas un titre ou un ornement que le personnage ne possède pas.
                Ajouts.Tenues.ServiceTenues.OterNonPossedes(character.Id);
                character = DatabaseManager.GetCharacterById(character.Id) ?? character;
                Astresang.Server.Network.SessionContext.State.IsWardrobeDraftLoaded = false;
            }

            await PreviewAsync(stream);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lxo,
                    ConnectionProtocol.BuildAppearanceState(character, DraftIdOf(character.Id)),
                    ConnectionProtocol.RequestId(frame)));

            if (change)
            {
                // Porter une tenue change l'aspect tout de suite : la liste (marque « équipé »), le
                // personnage sur la carte chez soi, puis chez les autres.
                long compte = Astresang.Server.Network.SessionContext.Actual?.AccountId ?? 0;
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lyt, ConnectionProtocol.BuildOutfits(character)));
                await WardrobeHandler.AnnounceAsync(stream, compte);
                await WardrobeHandler.DiffuserAspectAsync(compte);
            }
        }

        /// <summary>Ponerse una prenda dejando que el servidor resuelva el hueco.</summary>
        public static async Task WearAsync(NetworkStream stream, byte[] frame)
        {
            byte[]? lys = ConnectionProtocol.ReadPayload(frame, Op.Lys);
            if (lys == null) return;

            int gid = 0, variant = 0;
            foreach (var f in ProtoMessage.Parse(lys).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) gid = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) variant = (int)f.VarIntValue;
            }

            int slot = Cosmetics.SlotOf(gid, variant);
            if (gid == 0 || slot < 0)
            {
                Console.WriteLine($"[Apparences] Le vêtement {gid} n'est pas dans le catalogue.");
                return;
            }

            Wardrobe.Wear(Astresang.Server.Network.SessionContext.State.CharacterId, slot, VariantUid(gid, variant), gid);

            await PreviewAsync(stream);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lwz, Pb.New().Var(1, 1).Var(3, slot).Build(),
                                          ConnectionProtocol.RequestId(frame)));

            Console.WriteLine($"[Apparences] Vêtement {gid} (variante {variant}) dans l'emplacement {slot}.");
        }

        /// <summary>Poner o quitar en un hueco concreto. Sin objeto, se vacía.</summary>
        public static async Task AssignAsync(NetworkStream stream, byte[] frame)
        {
            byte[]? lyf = ConnectionProtocol.ReadPayload(frame, Op.Lyf);
            if (lyf == null) return;

            int gid = 0, slot = 0;
            foreach (var f in ProtoMessage.Parse(lyf).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 2) gid = (int)f.VarIntValue;
                else if (f.FieldNumber == 3) slot = (int)f.VarIntValue;
            }

            long who = Astresang.Server.Network.SessionContext.State.CharacterId;
            if (gid == 0)
            {
                Wardrobe.TakeOff(who, slot);
                Console.WriteLine($"[Apparences] Emplacement {slot} vidé.");
            }
            else
            {
                Wardrobe.Wear(who, slot, VariantUid(gid, 0), gid);
                Console.WriteLine($"[Apparences] Vêtement {gid} dans l'emplacement {slot}.");
            }

            await PreviewAsync(stream);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lyj, Pb.New().Var(3, 1).Build(),
                                          ConnectionProtocol.RequestId(frame)));
        }

        /// <summary>
        /// Enseñar u ocultar lo que hay en un hueco.
        ///
        ///   lxg { f1: hueco, f3: 1 }   ocultar
        ///   lxg { f1: hueco }          enseñar
        ///
        /// Sale de la captura de jugar con mostrar/ocultar: con el f3 puesto, la piel de ese hueco
        /// desaparece de la lista del lxc siguiente; sin él, vuelve. La prenda no se quita, solo
        /// deja de dibujarse.
        /// </summary>
        public static async Task ToggleAsync(NetworkStream stream, byte[] frame)
        {
            byte[]? lxg = ConnectionProtocol.ReadPayload(frame, Op.Lxg);
            if (lxg != null)
            {
                int slot = -1;
                bool ocultar = false;
                foreach (var f in ProtoMessage.Parse(lxg).Fields)
                {
                    if (f.WireType != 0) continue;
                    if (f.FieldNumber == 1) slot = (int)f.VarIntValue;
                    else if (f.FieldNumber == 3) ocultar = f.VarIntValue != 0;
                }

                if (slot >= 0)
                {
                    Wardrobe.SetHidden(Astresang.Server.Network.SessionContext.State.CharacterId, slot, ocultar);
                    Console.WriteLine($"[Apparences] Emplacement {slot} {(ocultar ? "caché" : "visible")}.");
                }
            }

            await PreviewAsync(stream);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lxk, Pb.New().Var(1, 1).Build(),
                                          ConnectionProtocol.RequestId(frame)));
        }

        /// <summary>El aura, que es una subentidad del enganche 6.</summary>
        public static async Task AuraAsync(NetworkStream stream, byte[] frame)
        {
            byte[]? lxw = ConnectionProtocol.ReadPayload(frame, Op.Lxw);
            int aura = 0;
            if (lxw != null)
            {
                foreach (var f in ProtoMessage.Parse(lxw).Fields)
                {
                    if (f.FieldNumber == 2 && f.WireType == 0) aura = (int)f.VarIntValue;
                }
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lym,
                    aura == 0 ? Array.Empty<byte>() : Pb.New().Var(1, aura).Build()));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Answer(Op.Lwx, Pb.New().Var(1, 1).Build(),
                                          ConnectionProtocol.RequestId(frame)));

            Console.WriteLine($"[Apparences] Aura {aura}.");
        }

        /// <summary>
        /// La vista previa: solo el lxc, que es lo que ve el panel. Nadie más se entera hasta que
        /// se guarda.
        /// </summary>
        private static async Task PreviewAsync(NetworkStream stream)
        {
            var character = DatabaseManager.GetCharacterById(Astresang.Server.Network.SessionContext.State.CharacterId);
            if (character == null) return;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lxc, ConnectionProtocol.BuildLookChanged(character)));
        }

        /// <summary>
        /// Guardar: aquí es donde el aspecto sale al mundo. El título y el ornamento se guardan en
        /// el mismo botón, así que esto llama también a lo suyo.
        /// </summary>
        public static async Task SaveAsync(NetworkStream stream, byte[] frame, long accountId)
        {
            await WardrobeHandler.SaveAsync(stream, frame, accountId);
        }

        /// <summary>
        /// Un identificador para la prenda puesta. La ventana no manda uid de inventario —manda el
        /// número de plantilla—, así que se compone uno con la variante dentro para no perderla.
        /// </summary>
        private static long VariantUid(int gid, int variant) => gid * 1000L + variant;
    }
}
