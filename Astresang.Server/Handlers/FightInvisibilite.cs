using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.Protocol;
using Astresang.World.Fights;

namespace Astresang.Server.Handlers;

/// <summary>
/// Étape D1b-233o : l'invisibilité (150) se voit au client. Avant, la ligne 150 n'allait qu'au panneau
/// des envoûtements : l'IA des monstres la lisait (D1a-66), mais tout le monde voyait encore le
/// personnage ou le monstre debout sur sa case. Le basculement de visibilité est celui des illusions
/// (jwe 150, f34 { f1 : état, f4 : qui }), mesuré pour « 1 » (son camp le voit translucide) et « 2 »
/// (de nouveau visible) ; « 0 », l'invisible tout court pour le camp d'en face, est SUPPOSÉ (premier
/// rang de l'énumération lbk du protocole 3.6.10.10, l'INVISIBLE de Giny), à prouver au bot.
/// </summary>
public static partial class FightHandler
{
    /// <summary>L'état « invisible » du basculement pour qui ne le voit plus (supposé, voir plus haut).</summary>
    internal const int EtatInvisible = 0;

    /// <summary>
    /// Ceux dont l'invisibilité a changé depuis le dernier avis : il l'a prise (pose de la 150) ou
    /// perdue (202, désenvoûtement, durée finie, ligne relevée). Marque l'avis comme donné.
    /// </summary>
    internal static List<(Fighter Quien, bool Invisible)> VisibilidadPorAnunciar(FightInstance fight)
    {
        var cambios = new List<(Fighter, bool)>();
        foreach (var quien in TodosLosCombatientes(fight))
        {
            if (quien == null) continue;
            bool ahora = quien.IsAlive && quien.Buffs.Invisible;
            if (ahora == quien.InvisibleAnunciado) continue;
            quien.InvisibleAnunciado = ahora;
            // Mort, il quitte la carte : rien à basculer.
            if (!quien.IsAlive) continue;
            cambios.Add((quien, ahora));
        }
        return cambios;
    }

    /// <summary>
    /// Les basculements dus : invisible, son camp le voit translucide (1) et l'autre ne le voit plus (0) ;
    /// visible de nouveau, tout le monde le revoit (2).
    /// </summary>
    internal static async Task AnunciarLaInvisibilidadAsync(FightInstance fight)
    {
        foreach (var (quien, invisible) in VisibilidadPorAnunciar(fight))
        {
            if (invisible)
            {
                await ASuBandoAsync(fight, quien.TeamId, ConnectionProtocol.Push(Op.Jwe,
                    FightProtocol.BuildVisibility(quien.Id, quien.Id, FightProtocol.Hidden)));
                await AlOtroBandoAsync(fight, quien.TeamId, ConnectionProtocol.Push(Op.Jwe,
                    FightProtocol.BuildVisibility(quien.Id, quien.Id, EtatInvisible)));
            }
            else
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    FightProtocol.BuildVisibility(quien.Id, quien.Id, FightProtocol.Visible)));
            }
            Program.LogDebug($"[Combat] {quien.Id} devient {(invisible ? "invisible" : "visible")} (effet 150), case {quien.CellId}.");
        }
    }

    /// <summary>Une trame pour tous ceux du combat qui ne sont PAS de ce camp.</summary>
    private static async Task AlOtroBandoAsync(FightInstance fight, int teamId, byte[] frame)
    {
        await AbrirLoDebidoAsync(fight);
        foreach (var sesion in Publico(fight))
        {
            var suyo = fight.Buscar(sesion.State.CharacterId);
            if (suyo != null && suyo.TeamId == teamId) continue;
            try
            {
                await sesion.SendAsync(frame);
                if (sesion.Stream != null) FightStaff.Reflejar(sesion.Stream, frame);
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Combat] Impossible d'écrire à {sesion.Id} : {ex.Message}");
            }
        }
    }
}
