using System;
using System.IO;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Les clefs sur les monstres et la reprise à la salle atteinte (étape D1a-23, cahier 6.4,
    /// décisions S4.10, S4.13, MA.16, MA.17).
    /// </summary>
    public class ClefsEtReprisesTests : IDisposable
    {
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"reprise-{Guid.NewGuid():N}.db");
        private string Base => $"Data Source={_fichier};Pooling=False";

        public void Dispose()
        {
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        private static ServiceReglages Reel()
            => new(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);

        private static double ChanceParDefaut(int monstres)
        {
            var s = Reel();
            return ClefsDesMonstres.Chance(monstres, s.Entier("clefs.chance_base"),
                                           s.Entier("clefs.chance_par_monstre"), s.Entier("clefs.chance_max"));
        }

        // Le tableau du cahier, 6.4 : « Chance d'une clef pour le combat ».
        [Theory]
        [InlineData(1, 2.5)]
        [InlineData(2, 3.0)]
        [InlineData(3, 3.5)]
        [InlineData(4, 4.0)]
        [InlineData(5, 4.5)]
        [InlineData(6, 5.0)]
        [InlineData(8, 5.0)]
        public void La_chance_suit_le_tableau_du_cahier(int monstres, double attendu)
            => Assert.Equal(attendu, ChanceParDefaut(monstres), 6);

        [Fact]
        public void Sans_monstre_pas_de_clef()
            => Assert.Equal(0, ChanceParDefaut(0));

        [Fact]
        public void La_formule_ne_depend_que_des_reglages_des_clefs()
        {
            // Hors taux de butin et hors bonus (S4.13) : la chance ne prend que le nombre de monstres
            // et les trois réglages des clefs ; aucun taux, événement ni bonus n'y entre.
            Assert.Equal(4.0, ClefsDesMonstres.Chance(4, 20, 5, 50), 6);
            Assert.Equal(3.0, ClefsDesMonstres.Chance(4, 10, 5, 30), 6);
        }

        [Fact]
        public void Le_tirage_donne_la_clef_sous_la_chance_et_rien_au_dessus()
        {
            var clefs = new[] { 8143 };
            Assert.Equal(8143, ClefsDesMonstres.Tirer(clefs, 4.0, 3.99, 0.5));
            Assert.Equal(0, ClefsDesMonstres.Tirer(clefs, 4.0, 4.0, 0.5));
            Assert.Equal(0, ClefsDesMonstres.Tirer(Array.Empty<int>(), 100, 0, 0));
        }

        [Fact]
        public void Deux_donjons_dans_la_zone_un_seul_tirage_et_une_clef_de_l_un_d_eux()
        {
            var clefs = new[] { 8143, 8437 };
            Assert.Equal(8143, ClefsDesMonstres.Tirer(clefs, 5, 1, 0.0));
            Assert.Equal(8437, ClefsDesMonstres.Tirer(clefs, 5, 1, 0.99));
        }

        [Fact]
        public void La_clef_d_un_donjon_est_l_objet_de_type_clef_qu_il_demande()
        {
            var donjon = new DungeonManager.Dungeon { Id = 8 };
            donjon.Required.Add((1234, 1));
            donjon.Required.Add((8143, 1));
            Assert.Equal(8143, ClefsDesMonstres.ClefDe(donjon, new System.Collections.Generic.HashSet<int> { 8143 }));
            Assert.Equal(0, ClefsDesMonstres.ClefDe(new DungeonManager.Dungeon(), new System.Collections.Generic.HashSet<int> { 8143 }));
        }

        private static DungeonManager.Dungeon Donjon()
        {
            var d = new DungeonManager.Dungeon { Id = 90, Name = "Crypte" };
            d.Rooms.AddRange(new long[] { 101, 102, 103, 104 });
            return d;
        }

        private static readonly DateTime Midi = new DateTime(2026, 10, 30, 12, 0, 0);

        [Fact]
        public void Rien_de_garde_rien_a_reprendre()
            => Assert.Equal(0, SalleAtteinte.Lire(Base, 7, Donjon(), Midi, 0));

        [Fact]
        public void La_salle_atteinte_est_gardee_sans_limite_comme_l_officiel()
        {
            var d = Donjon();
            SalleAtteinte.Noter(Base, 7, d.Id, 103, Midi);
            Assert.Equal(103, SalleAtteinte.Lire(Base, 7, d, Midi.AddDays(60), 0));
            Assert.Equal(3, SalleAtteinte.Numero(d, 103));
            Assert.Equal(0, SalleAtteinte.Lire(Base, 8, d, Midi, 0));
        }

        [Fact]
        public void Avec_le_reglage_de_secours_la_garde_dure_une_heure()
        {
            var d = Donjon();
            SalleAtteinte.Noter(Base, 7, d.Id, 103, Midi);
            Assert.Equal(103, SalleAtteinte.Lire(Base, 7, d, Midi.AddMinutes(59), 1));
            Assert.Equal(0, SalleAtteinte.Lire(Base, 7, d, Midi.AddMinutes(61), 1));
        }

        [Fact]
        public void Une_salle_qui_n_est_plus_dans_le_donjon_ne_se_reprend_pas()
        {
            var d = Donjon();
            SalleAtteinte.Noter(Base, 7, d.Id, 999, Midi);
            Assert.Equal(0, SalleAtteinte.Lire(Base, 7, d, Midi, 0));
        }

        [Fact]
        public void La_salle_suivante_remplace_la_precedente_et_le_boss_efface_tout()
        {
            var d = Donjon();
            SalleAtteinte.Noter(Base, 7, d.Id, 101, Midi);
            SalleAtteinte.Noter(Base, 7, d.Id, 102, Midi);
            Assert.Equal(102, SalleAtteinte.Lire(Base, 7, d, Midi, 0));

            SalleAtteinte.Effacer(Base, 7, d.Id);
            Assert.Equal(0, SalleAtteinte.Lire(Base, 7, d, Midi, 0));
        }

        [Fact]
        public void La_reprise_est_reglable_et_sans_limite_au_depart()
        {
            var s = Reel();
            Assert.Equal("0", s.Valeur("donjon.reprise_heures"));
            Assert.Equal("20", s.Valeur("clefs.chance_base"));
            Assert.Equal("5", s.Valeur("clefs.chance_par_monstre"));
            Assert.Equal("50", s.Valeur("clefs.chance_max"));
        }

        [Fact]
        public void Le_texte_du_trousseau_dit_le_temps_qui_reste()
            => Assert.Contains("encore 31 h 05", DungeonHandler.TrousseauEnRecharge("31 h 05"));
    }
}
