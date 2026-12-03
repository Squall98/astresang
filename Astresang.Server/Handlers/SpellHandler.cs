using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Cambiar un hechizo por su variante.
    ///
    /// Los hechizos van en parejas y el personaje lleva una de las dos mitades. Cuando el jugador
    /// elige la otra —desde el panel o con el botón derecho sobre la barra— el cliente manda un
    /// hmt con el hechizo que quiere, y el servidor contesta dos cosas:
    ///
    ///   iuq   por cada hueco de la barra que tuviera la mitad vieja, con la nueva dentro
    ///   hng   el hechizo nuevo y el grado que le corresponde al nivel del personaje
    ///
    /// Sacado de cuatro capturas reales: absorción por furia y la vuelta, liberación por magnetismo
    /// y llamilla por llamita. En la de magnetismo salieron dos iuq porque el hechizo viejo estaba
    /// puesto en dos huecos de la barra, lo que confirma que va uno por hueco y no uno por cambio.
    /// </summary>
    public static class SpellHandler
    {
        public static async Task HandleVariantAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? hmt = ConnectionProtocol.ReadPayload(payload, Op.Hmt);
            if (hmt == null) return;

            int wanted = 0;
            foreach (var field in ProtoMessage.Parse(hmt).Fields)
            {
                if (field.FieldNumber == 1 && field.WireType == 0) wanted = (int)field.VarIntValue;
            }
            if (wanted == 0) return;

            var pair = SpellTable.PairOf(wanted);
            if (pair == null)
            {
                Console.WriteLine($"[Sorts] Le client demande le sort {wanted}, qui ne fait " +
                                  "paire avec aucun. Rien ne change.");
                return;
            }

            // Une paire commune à gagner (étape D1b-244) ne se choisit qu'une fois apprise.
            if (!SpellTable.EstOuverte(pair, SpellChoices.Chosen))
            {
                Console.WriteLine($"[Sorts] {wanted} est d'une paire commune pas encore gagnée. Rien ne change.");
                return;
            }

            int level = Astresang.Server.Network.SessionContext.State.CharacterLevel;
            int grade = SpellTable.GradeFor(wanted, level);
            if (grade == 0)
            {
                Console.WriteLine($"[Sorts] {wanted} demande plus de niveau que n'en a le personnage " +
                                  $"({level}). Rien ne change.");
                return;
            }

            // El hueco de la barra lo tenía la otra mitad, que es la que se va.
            int leaving = wanted == pair.Base ? pair.Variant : pair.Base;
            var slots = SpellChoices.SlotsHolding(leaving);

            SpellChoices.Choose(wanted);
            foreach (int slot in slots)
            {
                SpellChoices.PutInBar(slot, wanted);
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iuq, ConnectionProtocol.BuildShortcutChanged(slot, wanted)));
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hng, ConnectionProtocol.BuildSpellSwapped(wanted, grade)));

            await FightHandler.RefreshPlayerSpellBarAsync(stream);

            Console.WriteLine($"[Sorts] Pareja {pair.Id}: {leaving} -> {wanted} (grado {grade}), " +
                              $"{slots.Count} hueco(s) de la barra actualizados.");
        }
    }
}
