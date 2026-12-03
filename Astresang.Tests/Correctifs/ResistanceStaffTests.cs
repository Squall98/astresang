using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-236 (DV.209) : <c>.carac resistance &lt;0 à 90&gt;</c>, une résistance en % sur les cinq éléments du
/// personnage pour les combats qui suivent, de la session seulement (les essais de donjon du bot renforcé).
/// </summary>
[Collection("Réglages du serveur")]
public sealed class ResistanceStaffTests : IDisposable
{
    public ResistanceStaffTests()
        => ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));

    public void Dispose() => ReglagesServeur.Remplacer(null);

    [Theory]
    [InlineData("resistance 50", 50)]
    [InlineData("résistance 0", 0)]
    [InlineData("res 90", 90)]
    [InlineData("Résistances 25", 25)]
    public void La_resistance_du_staff_se_pose_sans_toucher_la_fiche(string arguments, int attendu)
    {
        var e = new SessionState { StatVitality = 12, StatStrength = 7, ResistanceStaff = 3 };
        var (change, texte) = CommandesCaracteristiques.Carac(e, arguments);
        Assert.False(change);                       // la fiche (points répartis) ne change pas
        Assert.Equal(attendu, e.ResistanceStaff);
        Assert.Equal(12, e.StatVitality);
        Assert.Equal(7, e.StatStrength);
        Assert.Contains(attendu + " %", texte);
    }

    [Theory]
    [InlineData("resistance 91")]
    [InlineData("resistance -1")]
    [InlineData("resistance")]
    [InlineData("resistance beaucoup")]
    public void Une_resistance_hors_des_bornes_ne_change_rien(string arguments)
    {
        var e = new SessionState { ResistanceStaff = 40 };
        var (change, texte) = CommandesCaracteristiques.Carac(e, arguments);
        Assert.False(change);
        Assert.Equal(40, e.ResistanceStaff);
        Assert.Contains(CommandesCaracteristiques.ResistanceStaffMax.ToString(), texte);
    }

    [Fact]
    public void Une_session_neuve_n_a_aucune_resistance_du_staff()
        => Assert.Equal(0, new SessionState().ResistanceStaff);
}
