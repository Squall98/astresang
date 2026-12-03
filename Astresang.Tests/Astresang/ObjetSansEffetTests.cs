using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-199 (parcours de joueur D1b-194) : utiliser un objet sans effet connu donnait la confirmation, puis
    /// rien. Le joueur reçoit maintenant une phrase, lue dans <c>datos\textes_objets.json</c>.
    /// </summary>
    public class ObjetSansEffetTests
    {
        [Fact]
        public void La_phrase_vient_du_fichier_dans_les_trois_langues()
        {
            string livre = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "datos", TextesObjets.Fichier);
            Assert.True(File.Exists(livre), livre);
            using var doc = JsonDocument.Parse(File.ReadAllText(livre));
            foreach (string langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (string cle in TextesObjets.Cles)
                    Assert.True(phrases.TryGetProperty(cle, out var p) && p.GetString()!.Length > 0, $"{langue}.{cle} manque");
            }
            string fr = doc.RootElement.GetProperty("fr").GetProperty(TextesObjets.SansEffet).GetString()!;
            Assert.Equal(fr, TextesObjets.Get("fr", TextesObjets.SansEffet));
            Assert.Equal(fr, TextesObjets.Get("de", TextesObjets.SansEffet));
        }

        [Fact]
        public void L_avis_envoye_porte_la_phrase()
        {
            byte[] trame = ItemUseHandler.AvisSansEffet("fr");
            string phrase = TextesObjets.Get("fr", TextesObjets.SansEffet);
            Assert.Contains(phrase, Encoding.UTF8.GetString(trame), StringComparison.Ordinal);
        }
    }
}
