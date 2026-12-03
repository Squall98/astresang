using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-303 : les 176 boîtes (effet 222) dont le groupe manque aux tables RandomDropGroups du client 3.6.10.11
    /// prennent un contenu SUPPOSÉ dans datos/boites_supposees.json (web ou règle de famille), réglable.
    /// Même collection que DonjonsDeBaseTests : la table statique des boîtes est rechargée, sans course.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class BoitesSupposeesTests
    {
        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0)
            => new(effet, valeur, num, side);

        private static long Max(long a, long b) => b;

        private static string Dossier(string usage, string supposees)
        {
            string d = Path.Combine(Path.GetTempPath(), "d1b303-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "objets_usage.json"), usage);
            if (supposees != null) File.WriteAllText(Path.Combine(d, "boites_supposees.json"), supposees);
            return Path.Combine(d, "objets_usage.json");
        }

        private const string Usage = "{\"referencias_mapa\":{},\"grupos\":{\"5\":[[100,-1,1,1]]}}";
        private const string Supposees = "{\"actif\":true,\"familles\":{\"A\":{\"actif\":true},\"B\":{\"actif\":false}}," +
            "\"grupos\":{\"5\":{\"famille\":\"A\",\"source\":\"supposé (famille)\",\"lots\":[[999,-1,1,1]]}," +
            "\"7\":{\"famille\":\"A\",\"source\":\"supposée (web)\",\"lots\":[[200,-1,2,2],[201,1,1,1],[202,3,1,1]]}," +
            "\"8\":{\"famille\":\"B\",\"source\":\"supposé (famille)\",\"lots\":[[300,-1,1,1]]}}}";

        [Fact]
        public void Le_groupe_mele_donne_les_lots_fixes_et_un_seul_tire()
        {
            var g = new List<DonneesUsage.Lot> { new(200, -1, 2, 2), new(201, 1, 1, 1), new(202, 3, 1, 1) };
            Assert.Equal(new[] { (200, 2L), (201, 1L) }, EffetsSuite.Tirer(g, () => 0.1, Max));
            Assert.Equal(new[] { (200, 2L), (202, 1L) }, EffetsSuite.Tirer(g, () => 0.9, Max));
            // Le client : tout à -1 (tout) ou tout pondéré (un seul) ne change pas.
            Assert.Equal(new[] { (1, 1L), (2, 3L) }, EffetsSuite.Tirer(
                new List<DonneesUsage.Lot> { new(1, -1, 1, 1), new(2, -1, 3, 3) }, () => 0.5, Max));
        }

        [Fact]
        public void Les_supposees_completent_sans_remplacer_et_se_coupent()
        {
            try
            {
                DonneesUsage.Charger(Dossier(Usage, Supposees));
                Assert.Equal(100, Assert.Single(DonneesUsage.Groupe(5)!).Modele);   // le client prime
                Assert.Null(DonneesUsage.Supposee(5));
                Assert.Equal(3, DonneesUsage.Groupe(7)!.Count);
                Assert.Equal("supposée (web)", DonneesUsage.Supposee(7));
                Assert.Null(DonneesUsage.Groupe(8));                                // famille B coupée
                var plan = UsageObjets.Planifier(new[] { E(222, 1, 0, 7) }, "",
                    new EtatUsage(50, 0, new Dictionary<int, int>(), 100), false, Max);
                Assert.True(plan.Consomme);

                DonneesUsage.Charger(Dossier(Usage, Supposees.Replace("{\"actif\":true", "{\"actif\":false")));
                Assert.Null(DonneesUsage.Groupe(7));                                // tout coupé

                DonneesUsage.Charger(Dossier(Usage, null));
                Assert.Null(DonneesUsage.Groupe(7));                                // pas de fichier
            }
            finally { DonneesUsage.Charger(Paths.Resolve("objets_usage.json")); }
        }

        [Fact]
        public void Les_176_boites_du_monde_partent_et_donnent_des_objets_qui_existent()
        {
            DonneesUsage.Charger(Paths.Resolve("objets_usage.json"));
            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("boites_supposees.json")));
            var supposes = doc.RootElement.GetProperty("grupos").EnumerateObject()
                .ToDictionary(p => int.Parse(p.Name), p => p.Value);
            Assert.Equal(176, supposes.Count);

            using var cx = new SqliteConnection($"Data Source={Paths.WorldDb};Mode=ReadOnly");
            cx.Open();
            var existe = new HashSet<int>();
            using (var q = cx.CreateCommand())
            {
                q.CommandText = "SELECT Id FROM ItemTemplates;";
                using var r = q.ExecuteReader();
                while (r.Read()) existe.Add(r.GetInt32(0));
            }

            var refus = new List<string>();
            int boites = 0;
            foreach (var (groupe, fiche) in supposes)
            {
                Assert.NotNull(DonneesUsage.Supposee(groupe));
                var lots = DonneesUsage.Groupe(groupe)!;
                Assert.All(lots, l => Assert.Contains(l.Modele, existe));
                Assert.NotEmpty(EffetsSuite.Tirer(lots, () => 0.5, Max));

                int modele = fiche.GetProperty("objet").GetInt32();
                var effets = ItemUseHandler.EffetsDuModele(modele)!;
                Assert.Contains(effets, e => e.Effect == 222 && (int)e.Value == groupe);
                var plan = UsageObjets.Planifier(effets, ItemUseHandler.Criteres(modele),
                    new EtatUsage(200, 0, new Dictionary<int, int>(), 100), false, Max);
                if (!plan.Consomme || !plan.Actions.Any(a => a.Effet.Effect == 222))
                    refus.Add($"{modele} (groupe {groupe}) : {plan.Refus}");
                boites++;
            }
            Assert.Equal(176, boites);
            Assert.True(refus.Count == 0, "Refusées : " + string.Join(" ; ", refus));
        }
    }
}
