using System;
using System.IO;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// The keyring's free entry: one per dungeon, back 48 hours after it was used, 24 with the VIP
    /// (étape D1a-23, décisions S4.12 et RF.43, cahier 6.4).
    /// </summary>
    /// <remarks>
    /// Until D1a-23 this followed the client's help text (once a week, back on Tuesdays), Ankama's
    /// rule from 2.45 to 2.69. The cahier's is a rolling delay, so these pin the arithmetic of a
    /// rolling delay: Wednesday 20:00 comes back on Friday 20:00, not on the next Tuesday.
    /// </remarks>
    public class DungeonKeyringTests : IDisposable
    {
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"trousseau-{Guid.NewGuid():N}.db");
        private string Base => $"Data Source={_fichier};Pooling=False";

        public void Dispose()
        {
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        private static readonly DateTime Mercredi = new DateTime(2026, 10, 28, 20, 0, 0);

        [Fact]
        public void Les_valeurs_de_depart_sont_celles_du_cahier()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal("48", s.Valeur("trousseau.recharge_heures"));
            Assert.Equal("24", s.Valeur("trousseau.recharge_vip_heures"));
        }

        [Fact]
        public void Par_defaut_le_trousseau_rouvre_le_mardi_comme_l_officiel()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal("true", s.Valeur("trousseau.recharge_le_mardi"));
            Assert.Equal("7", s.Valeur("trousseau.mardi_heure"));
        }

        [Fact]
        public void Le_prochain_mardi_est_strictement_apres_l_entree()
        {
            // Mercredi 28/10/2026 20 h -> mardi 3/11 7 h.
            Assert.Equal(new DateTime(2026, 11, 3, 7, 0, 0), DungeonKeyring.ProchainMardi(Mercredi, 7));
            var mardiMatin = new DateTime(2026, 11, 3, 6, 59, 0);
            Assert.Equal(new DateTime(2026, 11, 3, 7, 0, 0), DungeonKeyring.ProchainMardi(mardiMatin, 7));
            var mardiPile = new DateTime(2026, 11, 3, 7, 0, 0);
            Assert.Equal(new DateTime(2026, 11, 10, 7, 0, 0), DungeonKeyring.ProchainMardi(mardiPile, 7));
        }

        [Fact]
        public void Le_vip_n_existe_pas_encore()
            => Assert.False(DungeonKeyring.EstVip(1));

        [Fact]
        public void La_recharge_court_48_h_et_pas_jusqu_au_mardi()
        {
            Assert.Equal(Mercredi.AddDays(2), DungeonKeyring.AvailableAgain(Mercredi, TimeSpan.FromHours(48)));
            Assert.Equal(Mercredi.AddDays(1), DungeonKeyring.AvailableAgain(Mercredi, TimeSpan.FromHours(24)));
        }

        [Fact]
        public void Une_entree_ferme_ce_donjon_48_h_et_pas_les_autres()
        {
            Assert.True(DungeonKeyring.FreeEntryLeft(Base, 7, 1, Mercredi));

            DungeonKeyring.SpendFreeEntry(Base, 7, 1, Mercredi, TimeSpan.FromHours(48));

            Assert.False(DungeonKeyring.FreeEntryLeft(Base, 7, 1, Mercredi.AddHours(47).AddMinutes(59)));
            Assert.True(DungeonKeyring.FreeEntryLeft(Base, 7, 1, Mercredi.AddHours(48)));
            Assert.True(DungeonKeyring.FreeEntryLeft(Base, 7, 2, Mercredi), "un autre donjon reste ouvert");
            Assert.True(DungeonKeyring.FreeEntryLeft(Base, 8, 1, Mercredi), "un autre personnage aussi");
            Assert.Equal(Mercredi.AddHours(48), DungeonKeyring.NextFreeEntry(Base, 7, 1));
        }

        [Fact]
        public void Avec_le_vip_la_porte_rouvre_en_24_h()
        {
            DungeonKeyring.SpendFreeEntry(Base, 7, 1, Mercredi, TimeSpan.FromHours(24));
            Assert.False(DungeonKeyring.FreeEntryLeft(Base, 7, 1, Mercredi.AddHours(23)));
            Assert.True(DungeonKeyring.FreeEntryLeft(Base, 7, 1, Mercredi.AddHours(24)));
        }

        [Fact]
        public void Une_base_illisible_laisse_entrer()
            => Assert.True(DungeonKeyring.FreeEntryLeft("Data Source=Z:\\nulle\\part.db;Mode=ReadOnly", 7, 1, Mercredi));

        [Theory]
        [InlineData(0, "0 h 00")]
        [InlineData(61, "1 h 01")]
        [InlineData(48 * 60, "48 h 00")]
        public void Le_temps_qui_reste_se_dit_en_heures_et_minutes(int minutes, string attendu)
            => Assert.Equal(attendu, DungeonKeyring.Remaining(Mercredi, Mercredi.AddMinutes(minutes)));
    }
}
