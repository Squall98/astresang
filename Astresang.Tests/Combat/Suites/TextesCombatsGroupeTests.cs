using System;
using System.IO;
using Astresang.Server.Ajouts.CombatsGroupe;
using Xunit;

namespace Astresang.Tests.Combat.Suites
{
    /// <summary>D1a-62 : les phrases du chat des combats à plusieurs viennent d'un fichier JSON, avec un repli dans le code.</summary>
    [Collection("Textes des combats à plusieurs")]
    public sealed class TextesCombatsGroupeTests : IDisposable
    {
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"textes-cg-{Guid.NewGuid():N}.json");

        public void Dispose()
        {
            TextesCombatsGroupe.CheminForce = null;
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        [Fact]
        public void La_phrase_vient_du_fichier_dans_la_langue_du_joueur()
        {
            File.WriteAllText(_fichier, "{\"fr\":{\"rejoint\":\"{0} arrive !\"},\"es\":{\"rejoint\":\"¡{0} llega!\"}}");
            TextesCombatsGroupe.CheminForce = _fichier;

            Assert.Equal("Iop arrive !", TextesCombatsGroupe.Get("fr", "rejoint", "Iop"));
            Assert.Equal("¡Iop llega!", TextesCombatsGroupe.Get("es", "rejoint", "Iop"));
            Assert.Equal("Iop arrive !", TextesCombatsGroupe.Get("en", "rejoint", "Iop"));       // langue absente : le français du fichier
            Assert.Equal("Iop a quitté le combat.", TextesCombatsGroupe.Get("fr", "quitte", "Iop")); // clé absente : le repli
        }

        [Fact]
        public void Sans_fichier_ou_avec_un_fichier_abime_le_repli_du_code_parle()
        {
            TextesCombatsGroupe.CheminForce = _fichier + ".absent";
            Assert.Equal("Cra joins the fight.", TextesCombatsGroupe.Get("en", "rejoint", "Cra"));

            File.WriteAllText(_fichier, "{ pas du json");
            TextesCombatsGroupe.CheminForce = _fichier;
            Assert.Equal("Cra se une al combate.", TextesCombatsGroupe.Get("es", "rejoint", "Cra"));
        }

        [Fact]
        public void Le_fichier_livre_dit_les_memes_phrases_que_le_repli()
        {
            string livre = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "datos", TextesCombatsGroupe.Fichier);
            Assert.True(File.Exists(livre), livre);
            TextesCombatsGroupe.CheminForce = livre;
            Assert.Equal("Iop rejoint le combat.", TextesCombatsGroupe.Get("fr", "rejoint", "Iop"));
            Assert.Equal("Iop has left the fight.", TextesCombatsGroupe.Get("en", "quitte", "Iop"));
        }
    }
}
