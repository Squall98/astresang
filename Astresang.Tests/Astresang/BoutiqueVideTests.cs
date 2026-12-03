using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.VentePnj;
using Astresang.Server.Handlers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-157 (parcours d'un joueur neuf) : « Acheter » chez un marchand sans catalogue ne faisait rien
    /// à l'écran. Le joueur reçoit maintenant une phrase, lue dans <c>datos\textes_vente_pnj.json</c>.
    /// </summary>
    public class BoutiqueVideTests
    {
        [Fact]
        public void La_phrase_du_marchand_vide_vient_du_fichier_dans_les_trois_langues()
        {
            string livre = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "datos", TextesVentePnj.Fichier);
            Assert.True(File.Exists(livre), livre);
            using var doc = JsonDocument.Parse(File.ReadAllText(livre));
            foreach (string langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (string cle in TextesVentePnj.Cles)
                    Assert.True(phrases.TryGetProperty(cle, out var p) && p.GetString()!.Length > 0, $"{langue}.{cle} manque");
            }

            Assert.Equal("Ce marchand n'a rien à vendre pour le moment.", NpcHandler.TexteBoutiqueVide("fr"));
            Assert.Equal("This merchant has nothing to sell for now.", NpcHandler.TexteBoutiqueVide("en"));
            Assert.Equal("Este comerciante no tiene nada que vender por ahora.", NpcHandler.TexteBoutiqueVide("es"));
            Assert.StartsWith("Ce marchand", NpcHandler.TexteBoutiqueVide(null));
            Assert.StartsWith("Ce marchand", NpcHandler.TexteBoutiqueVide("de"));
        }

        [Fact]
        public void Un_fichier_abime_garde_la_phrase_de_repli()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "d1b157-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            string f = Path.Combine(dossier, TextesVentePnj.Fichier);
            try
            {
                File.WriteAllText(f, "{ pas du json");
                TextesVentePnj.CheminForce = f;
                Assert.Equal("This merchant has nothing to sell for now.", TextesVentePnj.Get("en", "boutique.vide"));
            }
            finally
            {
                TextesVentePnj.CheminForce = null;
                try { Directory.Delete(dossier, true); } catch (IOException) { }
            }
        }

        [Fact]
        public void La_porte_de_la_banque_d_Astrub_est_un_passage_ecrit()
        {
            // D1b-157 : la sortie de la banque existait, pas l'entrée ; la porte (515308, case 288) mène aux banquiers.
            string fichier = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "content", "interactives", "teleports.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            var porte = doc.RootElement.GetProperty("passages").EnumerateArray()
                .Single(p => p.GetProperty("map").GetInt64() == 191104002 && p.GetProperty("element").GetInt32() == 515308);
            Assert.Equal(192415750, porte.GetProperty("toMap").GetInt64());
            Assert.Equal(288, porte.GetProperty("cell").GetInt32());
        }
    }
}
