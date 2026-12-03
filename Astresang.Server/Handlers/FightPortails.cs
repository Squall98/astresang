using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;
using Astresang.World.Combat;
using Astresang.World.Fights;

namespace Astresang.Server.Handlers;

public static partial class FightHandler
{
    private static Task AnnoncerPortailAsync(FightInstance combat, Portail portail)
    {
        int numero = combat.Portails.Count(p => p.Equipe == portail.Equipe && p.Id <= portail.Id);
        return ATodosAsync(combat, ConnectionProtocol.Push(Op.Jwe, FightProtocol.BuildPortal(portail, numero)));
    }

    private static Task RetirerPortailAsync(FightInstance combat, Portail portail)
        => ATodosAsync(combat, ConnectionProtocol.Push(Op.Jwe, FightProtocol.BuildGlyphGone(portail.Proprietaire, portail.Id)));

    private static Task ActivationPortailAsync(FightInstance combat, long auteur, Portail portail)
        => ATodosAsync(combat, ConnectionProtocol.Push(Op.Jwe, FightProtocol.BuildPortalActivation(auteur, portail)));

    internal static async Task ActualiserLesPortailsAsync(FightInstance combat, Fighter joueur)
    {
        foreach (var portail in combat.Portails.ToArray())
        {
            var proprietaire = combat.Buscar(portail.Proprietaire);
            bool tourDuProprietaire = portail.Proprietaire == joueur.Id ||
                proprietaire is { EsInvocado: true, JuegaTurno: false } && proprietaire.Invocador == joueur.Id;
            if (proprietaire is not { IsAlive: true }
                || tourDuProprietaire && portail.ExpireRonde > 0 && portail.ExpireRonde <= combat.RoundNumber)
            {
                combat.Portails.Remove(portail);
                await RetirerPortailAsync(combat, portail);
                continue;
            }

            bool etaitFerme = !portail.Ouvert;
            if (portail.RouvreAuTour <= combat.TurnSequence) portail.RouvreAuTour = 0;
            if (tourDuProprietaire && portail.ToursDuProprietaireAvantReouverture is > 0 and < int.MaxValue)
                portail.ToursDuProprietaireAvantReouverture--;
            if (etaitFerme && portail.Ouvert) await ActivationPortailAsync(combat, joueur.Id, portail);
        }
    }

    private static async Task RetirerLesPortailsDuMortAsync(FightInstance combat, Fighter mort)
    {
        foreach (var portail in combat.Portails.Where(p => p.Proprietaire == mort.Id).ToArray())
        {
            combat.Portails.Remove(portail);
            await RetirerPortailAsync(combat, portail);
        }
    }

    private static async Task TeleportationDePortailAsync(FightInstance combat, Fighter voyageur,
                                                        Portails.Trajet trajet, int cellule)
    {
        await ATodosAsync(combat, ConnectionProtocol.Push(Op.Jwe, FightProtocol.BuildTeleport(voyageur.Id, voyageur.Id, cellule)));
        await ActivationPortailAsync(combat, voyageur.Id, trajet.Entree);
        await ActivationPortailAsync(combat, voyageur.Id, trajet.Sortie);
    }

    private static async Task<bool> SortieDeMarcheParPortailAsync(FightInstance combat, Fighter marcheur)
    {
        var trajet = Portails.Chercher(combat, marcheur, marcheur.CellId);
        if (trajet == null) return false;
        marcheur.MoverA(trajet.Sortie.Case);
        CarriedFollows(combat, marcheur);
        Portails.FermerApresPassage(combat, trajet);
        await TeleportationDePortailAsync(combat, marcheur, trajet, marcheur.CellId);
        return true;
    }

    private static async Task DispararLePassageAsync(NetworkStream stream, FightInstance combat, Fighter voyageur)
    {
        await DispararAsync(stream, combat, voyageur, Portails.PortailTraverse);
        foreach (var temoin in combat.Todos.Where(f => f.IsAlive).ToArray())
            await DispararAsync(stream, combat, temoin, Portails.UnPortailEstTraverse);
    }

    private static async Task AnnoncerUnDeplacementParPortailsAsync(FightInstance combat, Fighter auteur, Outcome c)
    {
        int depuis = c.CasillaDesde;
        if (EsTeletransporte(c.Efecto.EffectId) || c.Efecto.EffectId == EffectSupport.UsePortal)
        {
            await TeleportationDePortailAsync(combat, c.Sobre, c.TraverseesDePortails[0], c.CasillaHasta);
            return;
        }
        foreach (var trajet in c.TraverseesDePortails)
        {
            await Segment(trajet.Entree.Case);
            await TeleportationDePortailAsync(combat, c.Sobre, trajet, trajet.Sortie.Case);
            depuis = trajet.Sortie.Case;
        }
        await Segment(c.CasillaHasta);

        Task Segment(int arrivee) => depuis == arrivee ? Task.CompletedTask :
            ATodosAsync(combat, ConnectionProtocol.Push(Op.Jwe, FightProtocol.BuildDisplacement(
                auteur.Id, FightProtocol.Alejarse, c.Sobre.Id, depuis, arrivee)));
    }
}
