using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Moving an item between the bag and a slot.
    ///
    ///   C  iuk { f1: how many, f2: item uid, f3: where it goes }
    ///   S  ivq { f1: item uid, f2: where it went }
    ///   S  lym { f1: 206 }        the same 206 in every capture
    ///   S  hie { f1: 2 }          likewise
    ///   S  hii { f1: 2 }          likewise
    ///   S  iun                    pods, because what is worn still weighs
    ///
    /// Positions come from the captures and from a session of the real client: 0 the amulet,
    /// 2 to 5 the rings and the belt, 6 the hat, 7 the cloak, 8 the pet or the mount, 9 to 14 the
    /// dofus, and 63 the bag, which is where an item goes when it is taken off.
    ///
    /// The dofus slots said "12 to 14" here and that was wrong: in
    /// «Equipables/equipar 6 dofus.pcapng» the six ivq answers carry f2 = 09 0a 0b 0c 0d 0e, so
    /// they are 9 to 14 -- six slots, not three. Measured in the same session: the weapon is 1
    /// (and 0x3f, the bag, when taken off), the hat 6, the two rings 2 and 4, and the dragoturkey 8.
    ///
    /// En cada hueco cabe una cosa, y eso lo hace cumplir este handler: lo que ya estuviera puesto
    /// sale a la bolsa con su propio ivq antes de que entre lo nuevo.
    ///
    /// Al mover algo se actualiza tambien la cache de lo que se lleva puesto, que es la que
    /// alimenta StatsHandler.GetEquipBonus y con ella la ficha de COMBATE -vida maxima,
    /// iniciativa-. No la de caracteristicas: esa se construye con Equipment.Bonuses() sobre el
    /// inventario de verdad y nunca estuvo vieja por esta ruta. Antes la cache si lo estaba, y los
    /// bonus de combate no llegaban hasta la siguiente seleccion de personaje.
    /// </summary>
    public static class EquipmentHandler
    {
        /// <summary>Where an item goes when it is taken off.</summary>
        public const int Bag = 63;

        public static async Task MoveAsync(NetworkStream stream, byte[] payload, long accountId = 0)
        {
            byte[]? iuk = ConnectionProtocol.ReadPayload(payload, Op.Iuk);
            if (iuk == null || iuk.Length == 0) return;

            // Position zero, not the bag. The amulet's slot IS zero, so proto3 leaves the field
            // out and the message arrives with nothing but the uid — which is exactly what the
            // client sends when you try to put an amulet on. Defaulting to the bag answered
            // "it went back in the bag" every time, and the amulet was the one piece of equipment
            // that could never be put on.
            long uid = 0;
            int position = 0;
            foreach (var f in ProtoMessage.Parse(iuk).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 2) uid = f.VarIntValue;
                else if (f.FieldNumber == 3) position = (int)f.VarIntValue;
            }
            if (uid == 0) return;
            await MoveItemAsync(stream, uid, position, accountId);
        }

        /// <summary>
        /// Pone un objeto en un hueco (o en la bolsa, 63) con todos los controles y avisos de un iuk.
        /// Lo usan el iuk y los preréglages (étape D1b-16). Devuelve true si el objeto se movió.
        /// </summary>
        /// <remarks>
        /// Étape D1b-134 : d'abord on vérifie, ensuite on écrit tout d'un coup
        /// (<see cref="Astresang.Objets.DeplacementEquipement"/>), et seulement après on retire l'occupant.
        /// La quantité du iuk n'est pas lue : un emplacement ne porte jamais qu'une unité.
        /// </remarks>
        public static async Task<bool> MoveItemAsync(NetworkStream stream, long uid, int position, long accountId = 0)
        {
            // D1b-134 : pas au joueur, rien ne bouge (avant, l'occupant de l'emplacement partait au sac).
            var objet = Ajouts.Objets.DeplacementEquipement.Objet(uid);
            if (objet == null)
            {
                Console.WriteLine($"[Équipement] Objet {uid} demandé en {position} : pas au personnage. Rien ne bouge.");
                return false;
            }
            int origine = objet.Position;

            // Emplacement, doublón de anillo o dofus, condiciones y combate (étape D1a-43). El
            // objeto vuelve a donde estaba, como con el nivel.
            if (!Securite.Controles.ControleEquipement.Accepte(uid, position))
            {
                await RemettreAsync(stream, uid, origine);
                return false;
            }

            // NO SE PONE LO QUE NO SE PUEDE LLEVAR. El servidor no miraba el nivel del objeto, asi
            // que un personaje de nivel 1 se equipaba un arma de nivel 110 y se quedaba con sus
            // bonus: el cliente lo pinta en gris y no deja arrastrarlo, pero un cliente tocado
            // manda el iuk igual y aqui se aceptaba sin preguntar.
            //
            // El nivel sale del campo level de la plantilla, que lo traen LAS 21.748 -no hay que
            // adivinarlo para ninguna-. Solo se comprueba al PONER: sacar algo a la bolsa siempre
            // se puede, que si no un personaje que perdiera nivel se quedaria sin poder desnudarse.
            if (position != Bag)
            {
                int pide = DatabaseManager.ItemLevelRequirement(objet.Template);

                if (pide > SessionContext.State.CharacterLevel)
                {
                    Console.WriteLine($"[Équipement] L'objet {uid} demande le niveau {pide} et le personnage " +
                                      $"est au niveau {SessionContext.State.CharacterLevel}. Pas équipé.");

                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(
                            Managers.InfoMessages.Warning, Managers.InfoMessages.LevelTooLow)));

                    // Y se le devuelve a donde estaba, que si no el cliente lo deja dibujado en el
                    // hueco nuevo hasta que algo le refresque el inventario.
                    await RemettreAsync(stream, uid, origine);
                    return false;
                }
            }

            // En un hueco cabe uno. Lo que hubiera puesto sale a la bolsa antes de que entre lo
            // nuevo, y se le manda su propio ivq: sin eso las dos cosas se quedaban en el mismo
            // hueco a la vez y el aspecto lo decidía la primera que se encontrase, no la que el
            // jugador acababa de ponerse.
            var evinces = Managers.Equipment.Occupants(position, uid);
            var ecrit = Ajouts.Objets.DeplacementEquipement.Ecrire(uid, position, evinces);
            if (ecrit == null)
            {
                Console.WriteLine($"[Équipement] Objet {uid} vers {position} : pas écrit en base. Rien ne bouge.");
                await RemettreAsync(stream, uid, origine);
                return false;
            }

            var evictedUids = new System.Collections.Generic.List<long>();
            foreach (var evicted in evinces)
            {
                evictedUids.Add(evicted.Uid);
                // Par Move et non « Position = » : le sac de session suit (AlignerSac, D1b-119).
                Managers.Equipment.Move(evicted.Uid, Bag);
                Managers.Equipment.RememberWorn(evicted.Uid, Bag, evicted.Effects);

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ivq, Pb.New().Var(1, evicted.Uid).Var(2, Bag).Build()));

                Console.WriteLine($"[Équipement] L'emplacement {position} était occupé par {evicted.Uid} ; " +
                                  "dans le sac.");
            }

            // D'une pile, une seule unité est portée : la case passe à 1 avant de bouger, le reste suit.
            if (ecrit.Reste != null)
            {
                objet.Quantity = 1;
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, Ajouts.Objets.PilesAffichees.Total(uid, 1));
            }

            Managers.Equipment.Move(uid, position);
            // La cache de lo puesto alimenta la ficha de combate: se escribe en cada movimiento.
            Managers.Equipment.RememberWorn(uid, position, objet.Effects);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ivq, Pb.New().Var(1, uid).Var(2, position).Build()));

            if (ecrit.Reste != null)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    Ajouts.Objets.DeplacementEquipement.SuivreLeReste(ecrit.Reste));
                Console.WriteLine($"[Équipement] Pile {uid} : 1 équipé, {ecrit.Reste.Quantite} au sac " +
                                  $"({ecrit.Reste.Arrivee.Uid}).");
            }

            // Ce qui vient de quitter un emplacement rejoint sa pile, sinon elle s'émietterait.
            var retires = new System.Collections.Generic.List<Managers.Equipment.Item>(evinces);
            if (position == Bag && Managers.Equipment.IsWorn(origine)) retires.Add(objet);
            foreach (var retire in retires)
                foreach (var trame in Ajouts.Objets.DeplacementEquipement.RangerDansSaPile(retire))
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame);

            await RafraichirAsync(stream, true, accountId);

            Journaliser(uid, position, true, accountId, evictedUids);

            // Étape D1b-235c (lot 10) : « Équiper des objets » (liaison « equip », tutoriel 2511) se ferme ici.
            if (position != Bag && Managers.Equipment.IsWorn(position))
                await Managers.Quests.OnItemEquippedAsync(stream, objet.Template);
            return true;
        }

        internal static void Journaliser(long uid, int position, bool known, long accountId, IReadOnlyList<long> evicted)
        {
            Console.WriteLine($"[Équipement] Objet {uid} -> position {position}"
                              + (position == Bag ? " (retiré)." : ".")
                              + (known ? "" : " Pas à nous ; la fiche n'est pas touchée."));
            ActivityJournal.Current.Write("equipment.moved",
                accountId > 0 ? accountId : SessionContext.Current.AccountId,
                SessionContext.State.CharacterId,
                new { uid, position, known, evicted });
        }

        internal static async Task RafraichirAsync(NetworkStream stream, bool known, long accountId)
        {
            // The three of unknown meaning that travel with it, each with the value it carries in
            // every equip and unequip capture there is.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lym, Pb.New().Var(1, 206).Build()));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hie, Pb.New().Var(1, 2).Build()));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hii, Pb.New().Var(1, 2).Build()));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iun,
                    ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max())));

            // Y el aspecto, que es lo que hace que el personaje se suba a la montura sin tener que
            // recargar el mapa. Son dos mensajes y hacen falta los dos: el jsn redibuja al muñeco
            // del mapa y el lxc actualiza el de la ficha. En la captura salen en este orden, entre
            // los tres de arriba y el peso.
            var character = DatabaseManager.GetCharacterById(Astresang.Server.Network.SessionContext.State.CharacterId);
            if (character != null)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                        character, Astresang.Server.Network.SessionContext.State.CellId, Astresang.Server.Network.SessionContext.State.Orientation, accountId)));

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lxc, ConnectionProtocol.BuildLookChanged(character)));

                // Les AUTRES de la carte : avant, monture, familier ou chapeau ne changeaient que chez soi.
                await WardrobeHandler.DiffuserAspectAsync(accountId);
            }

            // And the sheet, because what the item gives goes with it. Without this the numbers
            // only caught up on the next entry into the world.
            if (known)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }
        }

        /// <summary>L'objet refusé revient là où il était dans la fenêtre du joueur.</summary>
        private static Task RemettreAsync(NetworkStream stream, long uid, int position)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ivq, Pb.New().Var(1, uid).Var(2, position).Build()));
    }
}
