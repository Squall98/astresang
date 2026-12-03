using System.Collections.Generic;

namespace Astresang.Server.Reglages;

internal sealed class ReglagesPortails : IDeclareReglages
{
    internal const string Limite = "combat.portails.limite_equipe";
    internal const string Horaire = "combat.portails.depart_horaire_degres";
    internal const string EtatPortail = "combat.portails.etat_portail";
    internal const string EtatErrance = "combat.portails.etat_errance";
    internal const string BonusParTroncon = "combat.portails.bonus_par_troncon";

    public IEnumerable<Reglage> Declarer()
    {
        const string module = "Combats";
        yield return Reglage.Nombre(Limite, module, "Portails simultanés par équipe.", 4, 2, 4);
        yield return Reglage.Nombre(Horaire, module, "Angle de départ supposé du départage horaire.", 0, 0, 359);
        yield return Reglage.Nombre(EtatPortail, module, "État de la variante Portail.", 3737, 1, 9999);
        yield return Reglage.Nombre(EtatErrance, module, "État de la variante Errance.", 3738, 1, 9999);
        yield return Reglage.OuiNon(BonusParTroncon, module, "Calcul supposé du bonus sur chaque tronçon parcouru.", true);
    }
}
