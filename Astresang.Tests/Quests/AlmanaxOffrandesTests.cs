using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 : les offrandes de l'Almanax se jouent jusqu'au bout. « Prier devant l'autel de la saison » (texte
    /// libre) se ferme en cliquant l'autel de la salle de la saison, et le Méryde du jour, posé nulle part dans le monde,
    /// apparaît dans cette salle après la prière.
    /// </summary>
    public class AlmanaxOffrandesTests
    {
        private static string Datos(string f) => Path.Combine(Paths.Root, "datos", f);

        [Fact]
        public void Chaque_priere_a_l_autel_est_liee_a_un_autel_de_sa_salle()
        {
            var livre = QuestBindingContent.Load(Path.Combine(Paths.Root, "content", QuestBindingContent.AuthoredFile));
            using var q = JsonDocument.Parse(File.ReadAllText(Datos("quests_3.6.10.10.json")));
            using var el = JsonDocument.Parse(File.ReadAllText(Datos("interactive_elements.json")));
            int prieres = 0;
            foreach (var quete in q.RootElement.GetProperty("quests").EnumerateObject())
            {
                if (!quete.Value.TryGetProperty("category", out var c) || c.GetInt32() != 31) continue;
                foreach (var etape in quete.Value.GetProperty("steps").EnumerateArray())
                foreach (var o in q.RootElement.GetProperty("steps").GetProperty(etape.GetInt32().ToString()).GetProperty("objectives").EnumerateArray())
                {
                    var b = livre.Of(o.GetInt32());
                    if (b == null || b.Kind != QuestBindingKind.Click || !b.Why.Contains("Prier devant l'autel")) continue;
                    prieres++;
                    Assert.Equal(int.Parse(quete.Name), b.QuestId);
                    // Lot 10 (Q21 de p/176) : 1065 (offrande à Bryss, saison inconnue) prend un des 16 autels des 4 salles.
                    if (b.QuestId == 1065) Assert.Equal(16, b.Elements.Count); else Assert.Equal(4, b.Elements.Count);
                    foreach ((long carte, int element) in b.Elements)
                        Assert.Contains(el.RootElement.GetProperty(carte.ToString()).EnumerateArray(),
                            e => e.GetProperty("e").GetInt32() == element && e.GetProperty("c").GetInt32() == 384);
                }
            }
            Assert.Equal(373, prieres);   // 372 jours + 1065 (lot 10)
        }

        [Fact]
        public void Le_meryde_apparait_dans_la_salle_de_sa_priere_apres_elle()
        {
            PnjsDObjectif.Recharger(Datos(PnjsDObjectif.Fichier));
            var livre = QuestBindingContent.Load(Path.Combine(Paths.Root, "content", QuestBindingContent.AuthoredFile));
            Assert.True(PnjsDObjectif.Count >= 372);   // les 372 Mérydes, puis les PNJ du lot H

            // Lucyvan (1717), quête 1000 « Offrande à Lucyvan » : prière 5952 à l'autel de l'automne.
            var lucyvan = PnjsDObjectif.Of(1717);
            Assert.NotNull(lucyvan);
            Assert.Equal(5952, lucyvan!.Apres);
            var priere = livre.Of(5952)!;
            Assert.True(priere.Elements.All(e => lucyvan.Cartes.Contains(e.MapId)));
            Assert.Contains(101450241L, lucyvan.Cartes);
        }
    }
}
