using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-102 : le prix des maisons sans modèle connu suit leur taille dans leur ville.</summary>
    [Collection("Maisons")]
    public sealed class PrixSelonTailleTests : IDisposable
    {
        // Une table d'essai : la sous-zone 95 (Astrub) et ses paliers, comme le fichier fabriqué par le script.
        private const string Table = @"{ ""groupes"": { ""astrub"": { ""sous_zones"": [95], ""paliers"": [
            { ""taille"": 1, ""pieces"": 1, ""prix"": 1000000, ""modele"": 395 },
            { ""taille"": 2, ""pieces"": 2, ""prix"": 1500000, ""modele"": 396 },
            { ""taille"": 3, ""pieces"": 3, ""prix"": 2500000, ""modele"": 399 },
            { ""taille"": 0, ""pieces"": 9, ""prix"": 9, ""modele"": 1 } ] } } }";

        public void Dispose() => PrixSelonTaille.Oublier();

        private static Houses.Door Porte(int modele, long prix, int sousZone, int taille)
            => new(880001, 5151, 100, 0, 880002, modele, "", prix, 1, 1, sousZone, taille);

        [Fact]
        public void Une_porte_sans_modele_prend_le_prix_et_le_modele_de_sa_taille()
        {
            PrixSelonTaille.Charger(Table);
            Assert.Equal(1, PrixSelonTaille.Groupes);
            var porte = Porte(0, 0, 95, 3);
            Assert.Equal(2_500_000, Maisons.PrixDonnees(porte));
            Assert.Equal(399, Maisons.ModeleDe(porte));                     // le nom vient d'une maison d'Astrub à 3 pièces
            Assert.Equal(1_000_000, Maisons.PrixDonnees(Porte(0, 0, 95, 1)));
            Assert.Equal(2_500_000, Maisons.PrixDonnees(Porte(0, 0, 95, 7))); // plus grand que le groupe : le plus grand palier
        }

        [Fact]
        public void Une_porte_connue_garde_son_prix_officiel_et_son_modele()
        {
            PrixSelonTaille.Charger(Table);
            var porte = Porte(442, 2_500_000, 95, 1);
            Assert.Equal(2_500_000, Maisons.PrixDonnees(porte));
            Assert.Equal(442, Maisons.ModeleDe(porte));
        }

        [Fact]
        public void Sans_taille_ou_hors_des_groupes_le_defaut_d_avant()
        {
            PrixSelonTaille.Charger(Table);
            long defaut = Maisons.PrixDonnees(Porte(0, 0, 0, 0));
            int modele = Maisons.ModeleDe(Porte(0, 0, 0, 0));
            Assert.Equal(defaut, Maisons.PrixDonnees(Porte(0, 0, 95, 0)));   // pas de taille
            Assert.Equal(defaut, Maisons.PrixDonnees(Porte(0, 0, 4242, 2))); // sous-zone sans groupe
            Assert.Equal(modele, Maisons.ModeleDe(Porte(0, 0, 4242, 2)));
            Assert.False(PrixSelonTaille.Trouver(95, 0, out _));
        }

        [Fact]
        public void Une_table_illisible_ne_casse_rien()
        {
            PrixSelonTaille.Charger(@"{ ""groupes"": { ""vide"": { ""sous_zones"": [95], ""paliers"": [] } } }");
            Assert.Equal(0, PrixSelonTaille.Groupes);
            Assert.False(PrixSelonTaille.Trouver(95, 1, out _));
        }

        private static string Datos(string fichier)
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                string essai = Path.Combine(d.FullName, "datos", fichier);
                if (File.Exists(essai)) return essai;
            }
            throw new FileNotFoundException(fichier);
        }

        [Fact]
        public void Les_vraies_donnees_donnent_un_prix_officiel_a_chaque_porte()
        {
            PrixSelonTaille.Charger(File.ReadAllText(Datos(PrixSelonTaille.Fichier)));
            using var modeles = JsonDocument.Parse(File.ReadAllText(Datos("casas_3.6.10.10.json")));
            using var table = JsonDocument.Parse(File.ReadAllText(Datos(PrixSelonTaille.Fichier)));
            // Chaque palier est un prix officiel du client : son modèle existe et coûte ce prix-là.
            foreach (var g in table.RootElement.GetProperty("groupes").EnumerateObject())
                foreach (var p in g.Value.GetProperty("paliers").EnumerateArray())
                {
                    var m = modeles.RootElement.GetProperty(p.GetProperty("modele").GetInt32().ToString());
                    Assert.Equal(m.GetProperty("price").GetInt64(), p.GetProperty("prix").GetInt64());
                    Assert.Equal(m.GetProperty("rooms").GetInt32(), p.GetProperty("pieces").GetInt32());
                }

            using var mundo = JsonDocument.Parse(File.ReadAllText(Datos("casas_mundo_3.6.10.10.json")));
            int connues = 0, selonTaille = 0;
            var prix = new HashSet<long>();
            foreach (var e in mundo.RootElement.GetProperty("puertas").EnumerateArray())
            {
                if (e.TryGetProperty("casa", out var casa))
                {
                    // Les portes mesurées gardent leur prix officiel, et ne reçoivent pas de taille estimée.
                    connues++;
                    Assert.False(e.TryGetProperty("taille", out _));
                    var porte = Porte(casa.GetInt32(), e.GetProperty("precio").GetInt64(), e.GetProperty("subzona").GetInt32(), 0);
                    Assert.Equal(e.GetProperty("precio").GetInt64(), Maisons.PrixDonnees(porte));
                    continue;
                }
                var d = Porte(0, 0, e.GetProperty("subzona").GetInt32(), e.GetProperty("taille").GetInt32());
                Assert.True(PrixSelonTaille.Trouver(d.SubArea, d.Size, out var palier), $"porte {e.GetProperty("elemento")}");
                Assert.Equal(palier.Prix, Maisons.PrixDonnees(d));
                Assert.InRange(palier.Prix, 1_000_000, 60_000_000);
                prix.Add(palier.Prix);
                selonTaille++;
            }
            Assert.Equal(37, connues);
            Assert.Equal(1400, selonTaille);
            Assert.True(prix.Count >= 5, "les prix varient avec la taille");
        }
    }
}
