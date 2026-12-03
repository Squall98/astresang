using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Étape D1b-253 (fiche panel.staff-82-0002) : la copie du chat sur Discord avec la vraie règle du serveur
    /// (<see cref="EnvoiDiscord.Permis"/>), hors ligne. Allumée, la ligne part par l'envoi (ici un faux, rien ne sort) ;
    /// coupée, elle est gardée et notée « Discord coupé ici ». Le vrai salon reste un geste du responsable.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ChatDiscordAllumeTests : System.IDisposable
    {
        private readonly ServiceReglages _reglages;
        private readonly List<(string Secret, string Texte)> _envois = new();

        public ChatDiscordAllumeTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
        }

        public void Dispose() => ReglagesServeur.Remplacer(null);

        private CopieDiscordChat Copie()
            => new((secret, texte) => { lock (_envois) _envois.Add((secret, texte)); return Task.FromResult(true); }, EnvoiDiscord.Permis);

        private void Regler(string cle, string valeur) => Assert.True(_reglages.Changer(cle, valeur, "essai D1b-253").Ok);

        [Fact]
        public async Task Allumee_la_ligne_part_dans_le_salon_du_staff()
        {
            Regler(ReglagesJournalStaff.Discord, "true");
            Regler(ReglagesJournalStaff.DiscordCopie, "true");
            Assert.True(EnvoiDiscord.Permis());

            var copie = Copie();
            Assert.True(copie.Ajouter(DestinationCopie.Staff, CanauxChat.Commerce, "Zorko", "Vends bois de frene, 10k le lot"));
            await copie.TourAsync();

            var (secret, texte) = Assert.Single(_envois);
            Assert.Equal(CopieDiscordChat.SecretStaff, secret);
            Assert.Equal("[Commerce] Zorko : Vends bois de frene, 10k le lot", texte);
            Assert.Empty(copie.NonEnvoyees);
            Assert.Equal(1, copie.Envoyees);
        }

        [Fact]
        public async Task Coupee_rien_ne_part_et_la_ligne_est_gardee()
        {
            Regler(ReglagesJournalStaff.Discord, "false");
            Assert.False(EnvoiDiscord.Permis());

            var copie = Copie();
            copie.Ajouter(DestinationCopie.Staff, CanauxChat.Commerce, "Zorko", "Vends bois");
            await copie.TourAsync();

            Assert.Empty(_envois);
            Assert.Contains("[Commerce] Zorko : Vends bois", Assert.Single(copie.NonEnvoyees));
        }

        [Fact]
        public void Une_copie_d_essai_n_envoie_que_si_on_le_lui_permet()
        {
            Regler(ReglagesJournalStaff.Discord, "true");
            Regler(ReglagesJournalStaff.DiscordCopie, "false");
            // Le vrai serveur (sans instancia.json) envoie ; une copie d'essai (instancia.json nommé) se tait.
            Assert.Equal(Instancia.Actual.Nombre.Length == 0, EnvoiDiscord.Permis());
        }
    }
}
