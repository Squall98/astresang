using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// La máquina de la lotería del merkasako. Ahora con réglages: loterie.active y
    /// loterie.tirages_par_jour (antes, sin límite de tiradas: se clicaba y salía algo).
    ///
    /// De las dos capturas reales de usarla, una con premio y otra rechazada por haberla usado ya
    /// ese día:
    ///
    ///   cliente  iwo { f1: uid de habilidad, f2: elemento }
    ///   servidor iwn { f1: 1, f2: elemento, f4: 184, f5: quién }
    ///   servidor jbs { f2: 406096900 }    con premio
    ///   servidor jbs { f3: 1 }            rechazada
    ///
    /// El f2 tiene la forma de un identificador de objeto, así que ahí va el del premio. El f3 es el
    /// motivo del rechazo y aquí no se usa nunca: la máquina no se agota.
    ///
    /// Detrás va el objeto a la bolsa, que eso ya es cosa nuestra —el servidor real lo entrega por
    /// otro camino que la captura no llega a enseñar—, y el peso.
    ///
    /// Lo que sale lleva efectos que ningún objeto del juego tiene —+3 PA, +3 PM, 500 y pico de una
    /// característica— y va firmado por #LOTTERY#, que es como el cliente pinta un exomago: el
    /// efecto 988 es "Fabricado por: #4".
    /// </summary>
    public static class LotteryHandler
    {
        /// <summary>El motivo del jbs rechazado de la captura: ya se ha tirado hoy.</summary>
        private const int RefusedAlreadyToday = 1;

        public static Task DrawAsync(NetworkStream stream, int elementId)
            => DrawAsync(stream, elementId, Lottery.Skill);

        public static async Task DrawAsync(NetworkStream stream, int elementId, int skillId)
        {
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    elementId, skillId, Astresang.Server.Network.SessionContext.State.CharacterId)));

            // Los réglages (D1a-11): la máquina se puede apagar —sale apagada, sus premios son
            // inventados— y tiene un tope de tiradas al día, uno como en el juego oficial. Cuando
            // dice que no, contesta lo que contesta el servidor real al que ya tiró ese día.
            long character = Astresang.Server.Network.SessionContext.State.CharacterId;
            string? refusal = Lottery.Refusal(character, DateTime.Now);
            if (refusal != null)
            {
                Console.WriteLine($"[Loterie] Tirage refusé : {refusal}.");
                ActivityJournal.Current.Write("lottery.refused",
                    Astresang.Server.Network.SessionContext.Current.AccountId, character,
                    new { elementId, skillId, refusal });
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Jbs, Pb.New().Var(3, RefusedAlreadyToday).Build()));
                return;
            }

            var prize = Lottery.Draw(Astresang.Server.Network.SessionContext.State.CharacterId);
            if (prize == null)
            {
                Console.WriteLine("[Loterie] Le tirage n'a rien donné.");
                ActivityJournal.Current.Write("lottery.empty",
                    Astresang.Server.Network.SessionContext.Current.AccountId,
                    Astresang.Server.Network.SessionContext.State.CharacterId,
                    new { elementId, skillId });
                return;
            }

            ActivityJournal.Current.Write("lottery.prize",
                Astresang.Server.Network.SessionContext.Current.AccountId,
                Astresang.Server.Network.SessionContext.State.CharacterId,
                new { elementId, skillId, uid = prize.Uid, gid = prize.Gid, quantity = prize.Quantity });

            // Lo que la máquina contesta, con la forma de la captura.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Jbs, ConnectionProtocol.BuildLotteryResult(prize.Uid)));

            // Y el premio a la BOLSA, que es el iua. El itd es el que mete en el cofre, y mandando
            // ése el objeto se creaba en la base de datos pero no aparecía por ninguna parte.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(ChestHandler.ArrivesInBag,
                    ConnectionProtocol.BuildItemArrived(
                        ChestHandler.FieldOf(ChestHandler.ArrivesInBag), prize)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iun,
                    ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max())));
        }
    }
}
