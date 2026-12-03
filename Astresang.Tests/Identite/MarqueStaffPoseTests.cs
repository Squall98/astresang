using AstresangFix.Astresang.MarqueStaff;
using Xunit;

namespace Astresang.Tests.Identite;

public sealed class MarqueStaffPoseTests
{
    [Fact]
    public void Le_formateur_a_une_ou_deux_entrees_est_cible_par_type()
    {
        var cibles = Pose.Cibles(typeof(Formateur), typeof(Message)).Select(m => m.Name).Order();
        Assert.Equal(new[] { nameof(Formateur.AvecTexte), nameof(Formateur.Simple) }, cibles);
    }

    [Theory]
    [InlineData("[MJ] Kaelis", true)]
    [InlineData("Bobby [MJ]", false)]
    [InlineData("[MJ]", false)]
    [InlineData("Bobby", false)]
    public void Seul_un_nom_d_entete_avec_la_marque_peut_etre_colore(string auteur, bool marque)
    {
        var reglage = new Texte.Reglage { Marque = "[MJ]", Couleur = "#E8A33D" };
        Assert.Equal(marque, Pose.PorteMarque(auteur, reglage));
    }

    private sealed class Message { }
    private static class Formateur
    {
        public static string Simple(Message message) => "";
        public static string AvecTexte(Message message, string texte) => texte;
        public static string AutreEntree(Message message, int canal) => "";
        public static string AutreType(object message) => "";
        public static int AutreResultat(Message message) => 0;
    }
}
