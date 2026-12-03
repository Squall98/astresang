using Astresang.Server.Admin.ComptesDeJeu;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Étape D1b-204 : le fondateur et le haut du staff créent leurs personnages sans les règles des noms.</summary>
    public class CreationLibreTests
    {
        [Theory]
        [InlineData(5, true, 1, true)]    // le fondateur, quel que soit son niveau
        [InlineData(5, false, 5, true)]   // un administrateur
        [InlineData(5, false, 4, false)]  // un chef modo : les règles des joueurs
        [InlineData(5, false, 1, false)]  // un joueur
        [InlineData(0, true, 5, false)]   // réglage à 0 : personne
        [InlineData(3, false, 3, true)]
        public void Le_niveau_regle_et_le_fondateur_decident(long niveau, bool fondateur, int role, bool attendu)
            => Assert.Equal(attendu, CreationLibre.Pour(niveau, fondateur, role));

        [Theory]
        [InlineData("KillaxD", true)]      // refusé par la forme du jeu, permis au staff
        [InlineData("Kil-LaxD", true)]
        [InlineData("Él", true)]
        [InlineData("[MJ]Bob", false)]
        [InlineData("Killax2", false)]
        [InlineData("Kil lax", false)]
        [InlineData(" Bob", false)]
        [InlineData("K", false)]
        [InlineData("", false)]
        [InlineData("Abcdefghijklmnopqrstu", false)] // 21 lettres
        public void Il_reste_un_nom_que_le_jeu_sait_afficher(string nom, bool attendu)
            => Assert.Equal(attendu, CreationLibre.NomAffichable(nom));

        [Fact]
        public void Le_reglage_est_declare_a_5_par_defaut()
        {
            var r = Assert.Single(new ReglagesCreationLibre().Declarer());
            Assert.Equal(ReglagesCreationLibre.Niveau, r.Cle);
        }
    }
}
