using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Ajouts.Alterations;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Ajouts.Transformations;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-305 : les 113 objets utilisables restés KO faute de données du client (D1b-299). Effets supposés
    /// (datos/objets_supposes.json), choix du client à options téléportation et altération (Ankres, compensation),
    /// montres du Xélorium. Même collection que les boîtes supposées : tables statiques rechargées sans course.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ObjetsSupposesD305Tests
    {
        private static long Max(long a, long b) => b;
        private static EtatUsage Etat(int niveau = 200) => new(niveau, 0, new Dictionary<int, int>(), 100);

        private const string Json = "{\"actif\":true,\"familles\":{\"A\":{\"actif\":true},\"B\":{\"actif\":false}}," +
            "\"references\":{\"990001\":[54167842,300]}," +
            "\"objets\":{\"1\":{\"famille\":\"A\",\"source\":\"s\",\"effets\":[[193,0,15018,1]]}," +
            "\"2\":{\"famille\":\"A\",\"source\":\"s\",\"remplace\":true,\"tirage\":[{\"poids\":1,\"effets\":[[221,20475]]},{\"poids\":3,\"effets\":[[221,20476]]}]}," +
            "\"3\":{\"famille\":\"B\",\"source\":\"s\",\"effets\":[[193,0,1,1]]}}}";

        [Fact]
        public void La_lecture_ajoute_remplace_tire_et_se_coupe()
        {
            var d = ObjetsSupposes.Lire(Json);
            Assert.Equal(new[] { 1, 2 }, d.Objets.Keys.OrderBy(k => k));        // famille B coupée
            Assert.Equal((54167842L, 300), d.References[990001]);
            Assert.Empty(ObjetsSupposes.Lire(Json.Replace("{\"actif\":true", "{\"actif\":false")).Objets);
            var avant = ObjetsSupposes.Hasard;
            try
            {
                ObjetsSupposes.Lues = d;
                var client = new[] { new Equipment.ItemEffect(983, 0, 0, 0) };
                var un = ObjetsSupposes.Completer(1, client);
                Assert.Equal(new[] { 983, 193 }, un.Select(e => e.Effect));          // ajouté
                Assert.Equal(15018, un[1].DiceNum);
                ObjetsSupposes.Hasard = _ => 0;
                Assert.Equal(20475, Assert.Single(ObjetsSupposes.Completer(2, client)).Value);   // remplacé, 1er tiré
                ObjetsSupposes.Hasard = _ => 3;
                Assert.Equal(20476, Assert.Single(ObjetsSupposes.Completer(2, client)).Value);   // poids 3
                Assert.Same(client, ObjetsSupposes.Completer(3, client));            // coupé : comme le client
                Assert.Equal((54167842L, 300), DonneesUsage.Reference(990001));      // référence supposée
                Assert.Null(DonneesUsage.Reference(990002));
            }
            finally { ObjetsSupposes.Lues = null!; ObjetsSupposes.Hasard = avant; }
        }

        private static HashSet<long> Ids(SqliteConnection cx, string sql)
        {
            var s = new HashSet<long>();
            using var q = cx.CreateCommand();
            q.CommandText = sql;
            using var r = q.ExecuteReader();
            while (r.Read()) s.Add(r.GetInt64(0));
            return s;
        }

        [Fact]
        public void Les_93_objets_supposes_du_monde_servent_avec_chacune_de_leurs_options()
        {
            ObjetsSupposes.Lues = null!;
            DonneesUsage.Charger(Paths.Resolve("objets_usage.json"));
            var d = ObjetsSupposes.Lues;
            Assert.Equal(93, d.Objets.Count);

            using var cx = new SqliteConnection($"Data Source={Paths.WorldDb};Mode=ReadOnly");
            cx.Open();
            var objets = Ids(cx, "SELECT Id FROM ItemTemplates;");
            var cartes = Ids(cx, "SELECT Id FROM MapTemplates;");
            var monstres = Ids(cx, "SELECT Id FROM Monsters;");

            var refus = new List<string>();
            foreach (var (modele, entree) in d.Objets)
            {
                Assert.Contains(modele, objets);
                foreach (var option in entree.Options)
                {
                    var client = ItemUseHandler.EffetsDuModele(modele) ?? new List<Equipment.ItemEffect>();
                    var effets = entree.Remplace ? option.Effets.ToList() : client.Concat(option.Effets).ToList();
                    foreach (var e in option.Effets)
                    {
                        bool ok = e.Effect switch
                        {
                            193 => objets.Contains(e.DiceNum),
                            209 => objets.Contains(e.Value) && e.DiceSide > 0,
                            221 => EffetAspectAleatoire.AspectValable((int)e.Value),
                            826 => DonneesUsage.Reference((int)e.Value) is (long carte, _) && cartes.Contains(carte),
                            4057 => true,
                            4058 => monstres.Contains(e.Value) && e.DiceNum is >= 1 and <= 5,
                            _ => false,
                        };
                        if (!ok) refus.Add($"{modele} : effet {e.Effect}/{e.Value}/{e.DiceNum}");
                    }
                    var plan = UsageObjets.Planifier(effets, ItemUseHandler.Criteres(modele), Etat() with { Modele = modele }, false, Max);
                    if (!plan.Consomme || plan.Actions.Count == 0 || plan.Inconnus.Count > 0)
                        refus.Add($"{modele} : plan {plan.Refus} ({plan.Actions.Count} actions, inconnus {string.Join(",", plan.Inconnus)})");
                    if (option.Effets.Any(e => e.Effect == 4058) && option.Effets.Count(e => e.Effect == 4058) > 8)
                        refus.Add($"{modele} : plus de 8 monstres");
                }
            }
            Assert.True(refus.Count == 0, "Refusés : " + string.Join(" ; ", refus.Take(30)));
            Assert.True(d.Objets.Values.Where(e => e.Famille == "pierres d'âme").All(e => ObjetsSupposes.Libere(e.Objet, 4057)));
        }

        [Fact]
        public void Les_choix_du_client_ankres_et_compensation_sont_au_catalogue_et_lisent_le_niveau()
        {
            var catalogue = ChoixObjets.Lire(Path.Combine(Paths.Root, "datos", "objets_choix.json"));
            DonneesUsage.Charger(Paths.Resolve("objets_usage.json"));
            foreach (int k in new[] { 28, 29, 30, 31, 32 })
            {
                var options = catalogue[k];
                Assert.Equal(3, options.Count(o => o.Genre == ChoixObjets.GenreTeleportation));
                Assert.All(options.Where(o => o.Genre == ChoixObjets.GenreTeleportation),
                    o => Assert.NotNull(DonneesUsage.Reference(o.Modele)));
                Assert.Single(options, o => o.Genre == ChoixObjets.GenreObjet);   // « Ne pas se téléporter »
            }
            Assert.Equal(new[] { 779, 780, 781 }, catalogue[22].Select(o => o.Modele));
            Assert.All(catalogue[22], o => { Assert.Equal(ChoixObjets.GenreAlteration, o.Genre); Assert.NotNull(CatalogueAlterations.De(o.Modele)); });

            var ankre = new[] { new Equipment.ItemEffect(3008, 31, 0, 0) };
            const string criteres = "OA=1409&PL>49&PZ=1";
            Func<string, bool> niveau(int n) => c => Criteres.Refus(c, Etat(n)) == null;
            Assert.Equal(31, ChoixObjets.ChoixDuModele(ankre, criteres, niveau(50)));
            Assert.Equal(0, ChoixObjets.ChoixDuModele(ankre, criteres, niveau(49)));
            Assert.Equal(0, ChoixObjets.ChoixDuModele(ankre, criteres));          // sans lecteur : fermé, comme avant
            Assert.Equal(22, ChoixObjets.ChoixDuModele(new[] { new Equipment.ItemEffect(983, 0, 0, 0), new Equipment.ItemEffect(3008, 22, 0, 0) }, ""));
        }

        [Fact]
        public void Les_montres_passent_d_une_epoque_du_xelorium_a_l_autre()
        {
            var zones = new Dictionary<long, int> { [144966916] = 836, [144704772] = 837, [144442628] = 838, [1] = 100 };
            var avant = EffetMontres.SousZone;
            try
            {
                EffetMontres.SousZone = m => zones.TryGetValue(m, out var z) ? z : null;
                Assert.Equal(144704772, EffetMontres.Jumelle(144966916, +1));
                Assert.Equal(144442628, EffetMontres.Jumelle(144704772, +1));
                Assert.Equal(0, EffetMontres.Jumelle(144442628, +1));       // déjà au futur
                Assert.Equal(144704772, EffetMontres.Jumelle(144442628, -1));
                Assert.Equal(0, EffetMontres.Jumelle(144966916, -1));       // déjà au passé
                Assert.Equal(0, EffetMontres.Jumelle(1, +1));               // hors du Xélorium
            }
            finally { EffetMontres.SousZone = avant; }

            using var cx = new SqliteConnection($"Data Source={Paths.WorldDb};Mode=ReadOnly");
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = "SELECT a.MapId FROM MapPositions a JOIN MapPositions b ON b.MapId = a.MapId - 262144 " +
                            "WHERE a.SubAreaId = 836 AND b.SubAreaId = 837;";
            using var r = q.ExecuteReader();
            int n = 0;
            while (r.Read()) n++;
            Assert.True(n >= 10, $"{n} cartes jumelles 836 -> 837");
        }
    }
}
