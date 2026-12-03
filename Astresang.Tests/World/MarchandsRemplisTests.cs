using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-140 : les marchands posés sans catalogue ont reçu le leur dans
    /// content/npcs/shops.json, et ceux qui se paient en objet leur monnaie dans
    /// datos/tiendas_en_fichas.json.
    /// </summary>
    /// <remarks>
    /// Le test lit les deux fichiers sans passer par NpcShops ni TokenShops : ces deux classes sont
    /// statiques et d'autres tests les remplissent en même temps.
    /// </remarks>
    public class MarchandsRemplisTests
    {
        private static Dictionary<int, JsonElement> Boutiques()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.ContentFile(NpcShops.AuthoredFile)));
            return doc.RootElement.GetProperty("shops").EnumerateArray()
                .ToDictionary(s => s.GetProperty("npc").GetInt32(), s => s.Clone());
        }

        private static Dictionary<int, JsonElement> Monnaies()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.TokenShopsJson));
            return doc.RootElement.GetProperty("tiendas").EnumerateObject()
                .ToDictionary(t => int.Parse(t.Name), t => t.Value.Clone());
        }

        private static int[] Objets(JsonElement boutique)
            => boutique.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("gid").GetInt32()).ToArray();

        [Theory]
        [InlineData(4361, 6857)]   // Tek Abir, taverne d'Astrub : Bière d'Astrub
        [InlineData(1272, 1334)]   // Ernest Laye, Frigost : Blague de Soufre
        [InlineData(7092, 28329)]  // Gobibine, auberge des compagnons : Corne du grand chef
        [InlineData(1447, 12582)]  // Otto Brikenbrok, Vulkania : Pierre Noire de Vulkania
        [InlineData(7738, 31584)]  // Collectrice Tramsandy : Voile Eidolonique de Balebz
        public void Un_marchand_rempli_vend_l_objet_que_les_guides_lui_donnent(int pnj, int gid)
        {
            var boutiques = Boutiques();
            Assert.True(boutiques.ContainsKey(pnj), $"le PNJ {pnj} n'a pas de catalogue");
            Assert.Contains(gid, Objets(boutiques[pnj]));
        }

        [Theory]
        [InlineData(7738, 15206, 31584, 1)]   // Tramsandy : Orichor, voile à 1
        [InlineData(1999, 13052, 15271, 200)] // Baron d'Ouillard : Avitons, tourmaline
        [InlineData(3816, 31434, 12740, 24)]  // Peltifera : Kolizéton contrefait, galet brasillant
        public void Une_boutique_a_monnaie_dit_sa_monnaie_et_son_prix(int pnj, int monnaie, int gid, long prix)
        {
            var t = Monnaies()[pnj];
            Assert.Equal(monnaie, t.GetProperty("moneda").GetInt32());
            Assert.Equal(prix, t.GetProperty("precios").GetProperty(gid.ToString()).GetInt64());
        }

        /// <summary>
        /// Une boutique à monnaie ne porte aucun prix dans shops.json : un prix écrit là vaut en
        /// kamas PARTOUT où l'objet se vend, et un galet à 24 kamas ouvrirait une source de kamas.
        /// Et chacun de ses objets a son prix en monnaie, sinon il coûterait un jeton.
        /// </summary>
        [Fact]
        public void Une_boutique_a_monnaie_n_ecrit_aucun_prix_en_kamas_et_prix_chaque_objet()
        {
            var boutiques = Boutiques();
            foreach (var (pnj, t) in Monnaies())
            {
                if (!t.TryGetProperty("precios", out var precios) || t.TryGetProperty("preciosPorTipo", out _)) continue;
                Assert.True(boutiques.ContainsKey(pnj), $"la boutique à monnaie {pnj} n'a pas de catalogue écrit");
                foreach (var item in boutiques[pnj].GetProperty("items").EnumerateArray())
                {
                    int gid = item.GetProperty("gid").GetInt32();
                    Assert.False(item.TryGetProperty("price", out _), $"PNJ {pnj}, objet {gid} : prix en kamas écrit");
                    Assert.True(precios.TryGetProperty(gid.ToString(), out _), $"PNJ {pnj}, objet {gid} : pas de prix en monnaie");
                }
            }
        }

        /// <summary>
        /// Monnaie maison coupée : seules ses 5 boutiques (Astresang Coin) ne sont pas posées. Avant
        /// la correction, tout PNJ du fichier disparaissait du monde, Orichor et Avitons compris.
        /// </summary>
        [Fact]
        public void Couper_la_monnaie_maison_ne_retire_que_ses_boutiques()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.TokenShopsJson));
            var coupees = Vendors.PayeesEnMonnaieMaison(doc.RootElement.GetProperty("tiendas")).ToHashSet();
            Assert.Equal(new HashSet<int> { 7562, 7563, 7564, 7565, 7566 }, coupees);
            Assert.DoesNotContain(1999, coupees);  // Baron d'Ouillard, Avitons
            Assert.DoesNotContain(7738, coupees);  // Collectrice Tramsandy, Orichor
        }

        [Fact]
        public void Aucun_catalogue_ecrit_n_est_vide_ni_ne_repete_un_objet()
        {
            foreach (var (pnj, b) in Boutiques())
            {
                var gids = Objets(b);
                Assert.NotEmpty(gids);
                Assert.Equal(gids.Length, gids.Distinct().Count());
            }
        }
    }
}
