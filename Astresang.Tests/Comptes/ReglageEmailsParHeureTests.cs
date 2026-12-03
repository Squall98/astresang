using Astresang.Server.Comptes;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// Réglage <c>comptes.emails_par_heure</c> passé de 5 à 10 (étape DP-48, décision de la conversation principale, DV.105) :
    /// même valeur de départ dans le réglage déclaré (panel) et dans le repli du code.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ReglageEmailsParHeureTests
    {
        [Fact]
        public void Emails_par_heure_vaut_10_au_depart_dans_le_reglage_et_dans_le_repli()
        {
            Assert.Equal(10, new ReglesComptes().EmailsParHeure);
            try
            {
                ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
                Assert.Equal(10, ReglagesServeur.Entier(ReglagesComptes.EmailsParHeure));
                Assert.Equal(10, ReglagesComptes.Actuelles().EmailsParHeure);
            }
            finally { ReglagesServeur.Remplacer(null); }
        }
    }
}
