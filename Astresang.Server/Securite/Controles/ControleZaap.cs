using Astresang.Server.Network;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Le voyage en zaap ou en zaapi. Il faut une fenêtre de zaap (ou de zaapi) ouverte sur la carte où
/// l'on est, et en zaapi la destination doit appartenir au réseau de la ville : avant, un jeu modifié
/// allait sur n'importe quelle carte pour 20 kamas.
/// </summary>
public static class ControleZaap
{
    public static Verdict Voyage(long fenetreOuverte, long carteActuelle, bool zaapi, long destination,
                                 IEnumerable<long>? reseauZaapi)
    {
        if (fenetreOuverte == 0)
            return Verdict.Non($"voyage vers la carte {destination} sans fenêtre de zaap ouverte");
        if (fenetreOuverte != carteActuelle)
            return Verdict.Non($"fenêtre ouverte sur la carte {fenetreOuverte}, personnage sur la carte {carteActuelle}");
        if (zaapi && (reseauZaapi == null || !reseauZaapi.Contains(destination)))
            return Verdict.Non($"zaapi vers la carte {destination}, hors du réseau de la carte {fenetreOuverte}");
        return Verdict.Oui;
    }

    /// <summary>Le contrôle branché dans <c>ZaapTravelHandler.TravelAsync</c>.</summary>
    public static bool Accepte(bool zaapi, long destination)
    {
        long ouverte = SessionContext.State.OpenZaapMapId;
        var reseau = zaapi ? Managers.Zaapis.NetworkOn(ouverte)?.Destinations.Select(d => d.MapId) : null;
        return Triches.Juger(zaapi ? "Zaapi" : "Zaap",
            Voyage(ouverte, SessionContext.State.MapId, zaapi, destination, reseau));
    }
}
