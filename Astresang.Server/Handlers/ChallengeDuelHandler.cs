using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Retar a otro jugador: ofrecer, aceptar y rechazar.
    /// </summary>
    /// <remarks>
    /// Medido en las cuatro capturas de desafío de la carpeta Combate, que entre las cuatro cubren
    /// los dos finales desde los dos lados. El intercambio entero son cuatro tramas:
    ///
    /// <code>
    ///   C-&gt;S  hph { f1: a quien se reta, f2: 1, f3: n }
    ///   S-&gt;C  hqc { f1: retador, f2: retado, f3: id }        a los dos
    ///   C-&gt;S  hpu { f1: id }                                 rechazar
    ///   C-&gt;S  hpu { f1: id, f2: 1 }                          aceptar
    ///   S-&gt;C  hpv { f1: retador, f2: id, f3: 1 si se acepto, f4: retado }
    /// </code>
    ///
    /// Lo que separa aceptar de rechazar es ese <c>f2</c> del hpu, y no hay dos opcodes: las dos
    /// capturas de rechazo mandan «08e903» y «08ea03» a secas, y la de aceptar «08ec031001». El
    /// hpv lo repite en su f3, que está en las dos aceptadas y en ninguna de las rechazadas.
    ///
    /// El <c>f3</c> del hph vale 146 en una captura y 106 en otra para el mismo par de personajes,
    /// así que no es ni el mapa ni una modalidad: se ignora. Decirlo es mejor que inventarle un
    /// significado.
    /// </remarks>
    public static class ChallengeDuelHandler
    {
        /// <summary>El cliente reta a alguien (hph).</summary>
        public static async Task OfferAsync(NetworkStream stream, byte[] payload)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Hph)) return;   // D1b-129b : hors de l'aiguillage
            byte[]? hph = ConnectionProtocol.ReadPayload(payload, Op.Hph);
            if (hph == null) return;

            long targetId = 0;
            bool amical = false;
            foreach (var field in ProtoMessage.Parse(hph).Fields)
            {
                if (field.FieldNumber == 1 && field.WireType == 0) targetId = field.VarIntValue;
                else if (field.FieldNumber == 2 && field.WireType == 0) amical = field.VarIntValue != 0;
            }

            // D1b-276 : le f2 est le « amical » du message (vrai dans toutes les captures de défi). Sans lui, c'est
            // l'entrée « Agresser » du menu du joueur : l'agression d'alignement, qui ne s'accepte pas.
            if (!amical)
            {
                await Ajouts.Alignements.Agression.TraiterAsync(stream, targetId);
                return;
            }

            long challengerId = GameState.CharacterId;
            if (targetId == 0 || challengerId == 0 || targetId == challengerId) return;

            var otro = SessionRegistry.FindByCharacter(targetId);
            if (otro == null || !otro.IsInWorld)
            {
                Console.WriteLine($"[Duel] {challengerId} défie {targetId}, qui n'est pas connecté.");
                return;
            }

            // En el mismo mapa. Un desafío es entre dos que se ven: retar desde otro mapa dejaría
            // al aceptar un combate que no se sabe dónde montar.
            if (otro.MapId != SessionContext.State.MapId)
            {
                Console.WriteLine($"[Duel] {challengerId} défie {targetId}, qui est sur une autre carte.");
                return;
            }

            // Uno a la vez, en cualquiera de los dos papeles. Sin esto se puede retar cien veces al
            // mismo y llenarle la pantalla, o retar a diez y aceptarlos todos.
            if (Duels.Busy(challengerId) || Duels.Busy(targetId))
            {
                Console.WriteLine($"[Duel] {challengerId} ou {targetId} est déjà en duel.");
                return;
            }

            var desafio = Duels.Open(challengerId, targetId, SessionContext.State.MapId);
            byte[] aviso = ConnectionProtocol.Push(Op.Hqc,
                FightProtocol.BuildChallengeOffered(challengerId, targetId, desafio.Id));

            // A los dos: el que reta también lo recibe, que es lo que le dibuja la espera.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, aviso);
            await otro.SendAsync(aviso);

            Console.WriteLine($"[Duel] #{desafio.Id} : {challengerId} défie {targetId}.");
        }

        /// <summary>La respuesta del retado (hpu): con f2 acepta, sin él rechaza.</summary>
        public static async Task AnswerAsync(NetworkStream stream, byte[] payload)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Hpu)) return;   // D1b-129b : hors de l'aiguillage
            byte[]? hpu = ConnectionProtocol.ReadPayload(payload, Op.Hpu);
            if (hpu == null) return;

            int id = 0;
            bool accepted = false;
            foreach (var field in ProtoMessage.Parse(hpu).Fields)
            {
                if (field.WireType != 0) continue;
                if (field.FieldNumber == 1) id = (int)field.VarIntValue;
                else if (field.FieldNumber == 2) accepted = field.VarIntValue != 0;
            }

            // Se saca de la lista al contestar, y de ahí sale la exclusión: dos respuestas a la vez
            // -- el hpu llega repetido en dos de las capturas -- y sólo una se lleva el desafío.
            var desafio = id == 0 ? null : Duels.Take(id);
            if (desafio == null) return;

            // Contesta el retado, o nadie. El id viaja por el cable y sin esto un tercero podría
            // aceptar por él con sólo acertar el número.
            if (GameState.CharacterId != desafio.TargetId)
            {
                Console.WriteLine($"[Duel] #{id} : {GameState.CharacterId} répond alors que ce n'est pas à lui.");
                return;
            }

            byte[] resultado = ConnectionProtocol.Push(Op.Hpv,
                FightProtocol.BuildChallengeAnswered(
                    desafio.ChallengerId, desafio.Id, accepted, desafio.TargetId));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, resultado);
            SessionRegistry.FindByCharacter(desafio.ChallengerId)?.SendAsync(resultado);

            Console.WriteLine($"[Duel] #{id} : {desafio.TargetId} " +
                              $"{(accepted ? "accepte" : "refuse")} le duel de {desafio.ChallengerId}.");

            if (!accepted) return;

            // Y el combate. Se comprueba otra vez que los dos siguen ahí y en el mismo mapa: entre
            // el reto y la respuesta cabe una desconexión o un cambio de mapa, y montar un duelo
            // con alguien que ya no está deja a uno solo en una arena.
            var retador = SessionRegistry.FindByCharacter(desafio.ChallengerId);
            var retado = SessionRegistry.FindByCharacter(desafio.TargetId);

            if (retador == null || retado == null || !retador.IsInWorld || !retado.IsInWorld
                || retador.MapId != retado.MapId)
            {
                Console.WriteLine($"[Duel] #{id} : accepté, mais les deux ne sont plus au " +
                                  $"même endroit ; le combat n'est pas lancé.");
                return;
            }

            await FightHandler.InitiateDuelAsync(retador, retado, retador.MapId, desafio.Id);
        }
    }
}
