using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Ressource = Astresang.Server.Managers.Resources.Resource;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Étape D1b-81 : la distance de récolte. Une ressource se récolte depuis une case voisine, ou
/// jusqu'à la portée de sa compétence (<c>Skills.Range</c> : 10 pour la pêche, D1b-65), ou, si
/// aucune case marchable n'est plus près, depuis la case marchable la plus proche plus une marge
/// (24,8 % des ressources n'ont aucune case marchable collée, D1b-52). Au-delà : refus noté
/// « [Triche] Récolte » (réglage <see cref="ReglagesControles.DistanceRecolte"/>, allumé).
///
/// Deux moments :
/// - au clic (<c>iwo</c>), par <see cref="ControleInteractifs.Accepte"/> : de trop loin, rien ne part ;
/// - à la fin du geste (3 s), par <see cref="ToujoursAPortee"/>, appelé dans <c>GatheringHandler</c> :
///   le jeu officiel annule la récolte quand le personnage s'en va pendant le geste. Ce n'est pas une
///   triche (un joueur peut cliquer ailleurs) : la récolte est annulée, sans ligne « [Triche] ».
///   Sans ce second regard, on lançait une récolte, on marchait jusqu'à la suivante et on en
///   récoltait plusieurs à la fois.
/// </summary>
public static class ControleRecolte
{
    /// <summary>Le nom du contrôle dans la ligne « [Triche] … refusé ».</summary>
    public const string Nom = "Récolte";

    /// <summary>Le contrôle est-il allumé ? (réglage, allumé par défaut.)</summary>
    public static bool Actif => ReglagesServeur.Booleen(ReglagesControles.DistanceRecolte);

    /// <summary>La marge au-delà de la case marchable la plus proche (réglage, 1 par défaut).</summary>
    public static int Marge => (int)ReglagesServeur.Entier(ReglagesControles.MargeRecolte);

    /// <summary>La règle seule, sans réglage ni session : ce que testent les tests.</summary>
    public static Verdict APortee(int casePerso, int caseRessource, Func<int, bool>? marchable,
                                  int porteeCompetence, int marge = ControleInteractifs.MargeParDefaut)
        => ControleInteractifs.APortee(casePerso, caseRessource, marchable, porteeCompetence, marge);

    /// <summary>La règle avec les données du serveur (cases marchables et portée de la compétence).</summary>
    public static Verdict Juger(long carte, int casePerso, Ressource ressource)
    {
        if (!Actif) return Verdict.Oui;
        return APortee(casePerso, ressource.Cell, c => ControleMarche.Marchable(carte, c),
                       ControleInteractifs.PorteeDe(carte, ressource.ElementId), Marge);
    }

    /// <summary>Au clic : true si accepté, sinon la ligne « [Triche] Récolte » est écrite.</summary>
    public static bool Accepte(long carte, int casePerso, Ressource ressource)
    {
        if (casePerso <= 0) return true;   // sans position connue, on ne juge pas
        var verdict = Juger(carte, casePerso, ressource);
        return verdict.Accepte
            || Triches.Refuser(Nom, $"ressource {ressource.ElementId} : {verdict.Motif}");
    }

    /// <summary>
    /// À la fin du geste, dans la session du joueur : est-il encore à portée de la ressource ?
    /// Sans position connue ou contrôle éteint : oui (on n'annule jamais sur un doute).
    /// </summary>
    public static bool ToujoursAPortee(Ressource ressource)
    {
        int ici = SessionContext.State.CellId;
        if (ici <= 0) return true;
        return Juger(ressource.MapId, ici, ressource).Accepte;
    }
}
