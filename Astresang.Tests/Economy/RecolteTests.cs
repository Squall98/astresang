using System.IO;
using System.Text.Json;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>Récolte et cases de marche (étape D1a-34), sur les vrais fichiers de datos\.</summary>
    [Collection("forgemagic")]
    public class RecolteTests
    {
        private static JsonDocument? Fichier()
        {
            string ruta = Paths.Resolve("recursos_3.6.10.10.json");
            return File.Exists(ruta) ? JsonDocument.Parse(File.ReadAllText(ruta)) : null;
        }

        [Theory]
        [InlineData(1081, 24, 312, 1)]     // Fer
        [InlineData(1079, 24, 313, 160)]   // Or
        [InlineData(1072, 24, 350, 120)]   // Argent
        public void Les_minerais_sont_recoltables_avec_leur_niveau(int dessin, int metier, int objet, int niveau)
        {
            using var doc = Fichier();
            if (doc == null) return;
            var v = doc.RootElement.GetProperty("recursos").GetProperty(dessin.ToString());
            Assert.Equal(metier, v.GetProperty("oficio").GetInt32());
            Assert.Equal(objet, v.GetProperty("objeto").GetInt32());
            Assert.Equal(niveau, v.GetProperty("nivel").GetInt32());
        }

        [Fact]
        public void Un_element_prend_son_espece_de_poisson_avec_son_niveau()
        {
            using var doc = JsonDocument.Parse(@"{
                ""habilidades"": { ""125"": { ""tipo"": 74, ""oficio"": 36, ""objeto"": 1844, ""nivel"": 20 } },
                ""elementos"": { ""100:7"": 125, ""100:8"": 999, ""mal:9"": 125 } }");
            var propios = Resources.LeerElementos(doc.RootElement);
            var truite = Assert.Single(propios).Value;   // compétence inconnue et carte illisible : ignorées
            Assert.True(propios.ContainsKey((100L, 7)));
            Assert.Equal((74, 125, 36, 1844, 20),
                         (truite.Type, truite.SkillId, truite.JobId, truite.ItemId, truite.LevelMin));
        }

        [Fact]
        public void Un_passage_au_dessin_de_ressource_reste_un_passage()
        {
            using var doc = Fichier();
            if (doc == null) return;
            Assert.Contains((97261059L, 496166), Resources.LeerNoRecurso(doc.RootElement));
        }

        [Fact]
        public void Toutes_les_especes_de_poisson_du_fichier_sont_placees()
        {
            using var doc = Fichier();
            if (doc == null) return;
            var propios = Resources.LeerElementos(doc.RootElement);
            Assert.True(propios.Values.Select(k => k.ItemId).Distinct().Count() >= 20);
            Assert.All(propios.Values, k => Assert.Equal(36, k.JobId));
        }

        [Fact]
        public void Une_case_de_la_liste_complete_se_lit_bit_par_bit()
        {
            var octets = new byte[70];
            octets[0] = 0b0000_0100;    // case 2
            octets[69] = 0b1000_0000;   // case 559
            var cases = MapManager.DecodificarCasillas(System.Convert.ToHexString(octets));
            Assert.Equal(new[] { 2, 559 }, cases.OrderBy(c => c).ToArray());
        }

        [Fact]
        public void La_liste_complete_decide_seule_quand_la_carte_y_est()
        {
            const long carte = 990000002;
            try
            {
                MapManager.WalkableCells[carte] = new System.Collections.Generic.List<int> { 300 };
                MapManager.FightWalkableCells[carte] = new System.Collections.Generic.HashSet<int> { 15 };
                MapManager.RoleplayCells[carte] = new System.Collections.Generic.HashSet<int> { 15, 7 };
                Assert.True(ControleMarche.Marchable(carte, 7));     // au bord, absente des deux autres listes
                Assert.False(ControleMarche.Marchable(carte, 300));  // l'ancienne liste ne compte plus
            }
            finally
            {
                MapManager.WalkableCells.Remove(carte);
                MapManager.FightWalkableCells.Remove(carte);
                MapManager.RoleplayCells.Remove(carte);
            }
        }

        [Fact]
        public void La_repousse_se_regle_et_part_de_cinq_minutes()
            => Assert.Equal(System.TimeSpan.FromMinutes(5), Resources.Regrowth);
    }
}
