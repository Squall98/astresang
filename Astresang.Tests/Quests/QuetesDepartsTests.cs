using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 (lot T) : les départs sans PNJ (datos/quetes_departs.json) et les donneurs de repli posés
    /// (content/npcs/spawns.json, datos/quetes_donneurs_repli.json).
    /// </summary>
    public class QuetesDepartsTests
    {
        private static string Datos(string f) => Path.Combine(Paths.Root, "datos", f);

        private static QuetesDeparts.Donnees Fichier() => QuetesDeparts.Charger(Datos(QuetesDeparts.Fichier));

        [Fact]
        public void Le_fichier_se_lit_et_chaque_ligne_a_sa_preuve()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Datos(QuetesDeparts.Fichier)));
            foreach (var section in new[] { "a_l_arrivee", "au_debut_de" })
                foreach (var l in doc.RootElement.GetProperty(section).EnumerateArray())
                {
                    Assert.False(string.IsNullOrWhiteSpace(l.GetProperty("why").GetString()));
                    Assert.StartsWith("guide ", l.GetProperty("source").GetString());
                }
            var d = Fichier();
            Assert.Equal(new[] { 2545, 2502, 2490, 712, 687 }, d.ALArrivee.Select(a => a.Quete));   // 712 : lot 7 ; 687 : lot 16
        }

        [Fact]
        public void Le_tresor_du_Mansot_Royal_commence_dans_la_premiere_salle_de_son_donjon()
        {
            // Lot 16 (D1b-235) : 687 n'a ni donneur ni phrase ; elle part en arrivant dans la 1re salle (donjon 55).
            var d = Fichier();
            Assert.Contains(687, QuetesDeparts.ALArriveeSur(d, 56098816, () => 0));
            Assert.DoesNotContain(687, QuetesDeparts.ALArriveeSur(d, 54165815, () => 0));
        }

        [Fact]
        public void Le_tutoriel_commence_sur_la_carte_de_la_statue_et_nulle_part_ailleurs()
        {
            var d = Fichier();
            // 241437185 : début du tutoriel guidé (Tutoriel.CarteDebut). Serveur classique (0) : pas d'Osatopia.
            Assert.Equal(new[] { 2545, 2502 }, QuetesDeparts.ALArriveeSur(d, Astresang.Server.Ajouts.Tutoriel.Tutoriel.CarteDebut, () => 0));
            Assert.Empty(QuetesDeparts.ALArriveeSur(d, 154010371, () => 0));
        }

        [Fact]
        public void Osatopia_ne_part_que_sur_un_serveur_Temporis()
        {
            var d = Fichier();
            Assert.DoesNotContain(2490, QuetesDeparts.ALArriveeSur(d, 154010371, () => 0));
            Assert.Equal(new[] { 2490 }, QuetesDeparts.ALArriveeSur(d, 154010371, () => 5));
        }

        [Fact]
        public void Les_quetes_de_la_Bourgade_lancent_le_calendrier_et_l_artisan()
        {
            var d = Fichier();
            foreach (int recolte in Enumerable.Range(530, 6)) Assert.Equal(new[] { 1268 }, QuetesDeparts.AuDebutDe(d, recolte));
            foreach (int artisanat in Enumerable.Range(1270, 16)) Assert.Equal(new[] { 1269 }, QuetesDeparts.AuDebutDe(d, artisanat));
            Assert.Empty(QuetesDeparts.AuDebutDe(d, 1268));
            Assert.Empty(QuetesDeparts.AuDebutDe(d, 529));
        }

        [Fact]
        public void Les_quetes_de_depart_sont_celles_que_le_client_conditionne_par_ces_metiers()
        {
            // La condition de 1268 (et 1269) cite les métiers des quêtes qui la lancent, dans leur ordre (client).
            using var doc = JsonDocument.Parse(File.ReadAllText(Datos("quests_3.6.10.10.json")));
            var quetes = doc.RootElement.GetProperty("quests");
            string Critere(int q) => quetes.GetProperty(q.ToString()).GetProperty("criterion").GetString()!;
            static IEnumerable<string> Metiers(string c) => System.Text.RegularExpressions.Regex.Matches(c, @"PJ>\d+").Select(m => m.Value);

            var d = Fichier();
            foreach (int suivie in new[] { 1268, 1269 })
            {
                var lanceuses = d.AuDebutDe.Where(p => p.Value.Contains(suivie)).Select(p => p.Key).OrderBy(q => q).ToList();
                Assert.Equal(Metiers(Critere(suivie)), lanceuses.SelectMany(q => Metiers(Critere(q))));
            }
        }

        [Fact]
        public void Un_fichier_vide_ou_absent_ne_donne_rien()
        {
            var d = QuetesDeparts.Lire("{}");
            Assert.Empty(QuetesDeparts.ALArriveeSur(d, 1, () => 0));
            Assert.Empty(QuetesDeparts.AuDebutDe(d, 530));
            Assert.Empty(QuetesDeparts.Charger(Path.Combine(Path.GetTempPath(), "absent-d1b235.json")).ALArrivee);
        }

        [Theory]
        // Waldos (1300, quête 687) : déjà posé comme gardien de donjon (entrees_donjons.json), pas dans spawns.json.
        [InlineData(5172, 154010371, 2103)]
        [InlineData(5178, 191106048, 2104)]
        [InlineData(5181, 88212247, 2105)]
        public void Les_donneurs_de_repli_du_lot_T_sont_poses_sur_leur_carte(int pnj, long carte, int quete)
        {
            Assert.Contains((pnj, carte, quete), Astresang.Server.Managers.Quests.DonneursDuRepli());

            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Paths.Root, "content", "npcs", "spawns.json")));
            var poses = doc.RootElement.GetProperty("spawns").EnumerateArray()
                .Where(s => s.GetProperty("npc").GetInt32() == pnj && s.GetProperty("map").GetInt64() == carte).ToList();
            var pose = Assert.Single(poses);
            Assert.Contains("supposée", pose.GetProperty("why").GetString());

            // La case est marchable sur cette carte (datos/map_walkable_cells.json).
            using var marche = JsonDocument.Parse(File.ReadAllText(Datos("map_walkable_cells.json")));
            int cell = pose.GetProperty("cell").GetInt32();
            Assert.Contains(marche.RootElement.GetProperty(carte.ToString()).EnumerateArray(), c => c.GetInt32() == cell);
        }
    }
}
