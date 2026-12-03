using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.MissionsGuilde;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.MissionsGuilde
{
    internal static class Datos
    {
        public static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        private static DonneesMissionsGuilde? _d;
        public static DonneesMissionsGuilde Donnees()
            => _d ??= DonneesMissionsGuilde.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", DonneesMissionsGuilde.Fichier)));
    }

    /// <summary>Étape D1b-280 : les données du client dans datos, la semaine, le tirage et la relance (sans base).</summary>
    public sealed class DonneesEtTirageMissionsTests
    {
        [Fact]
        public void Les_donnees_du_client_sont_toutes_dans_datos()
        {
            var d = Datos.Donnees();
            Assert.Equal(464, d.Missions.Count);
            Assert.Equal(496, d.Objectifs.Count);
            Assert.Equal(5, d.Paliers.Count);
            Assert.Equal(20, d.Jalons.Count);
            Assert.Equal(5, d.Rangs.Count);
            Assert.Equal(6, d.Supercategories.Count);
            // Palier 1 : relance 50, 10 joueurs, jauge 25 000 ; palier 5 : relance 750, jauge 500 000 (client).
            Assert.Equal(50, d.Paliers[1].Relance);
            Assert.Equal(750, d.Paliers[5].Relance);
            Assert.Equal(25_000, d.JaugePleine(1));
            Assert.Equal(500_000, d.JaugePleine(5));
            Assert.Equal(new[] { 5_000, 10_000, 16_000, 25_000 }, d.JalonsDu(1).Select(j => j.Points));
            Assert.Equal(40, d.JalonsDu(1)[0].Xp);
            // Chaque mission a ses objectifs, et chaque objectif renvoie à sa mission.
            foreach (var m in d.Missions.Values)
                foreach (int o in m.Objectifs) Assert.Equal(m.Id, d.Objectifs[o].Mission);
            Assert.Equal("Cour du Bouftou Royal", d.Missions[2].Nom);
        }

        [Fact]
        public void Le_textes_du_fichier_couvrent_toutes_les_cles()
        {
            string chemin = Path.Combine(Datos.Racine(), "datos", TextesMissionsGuilde.Fichier);
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(chemin));
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in TextesMissionsGuilde.Cles)
                    Assert.True(doc.RootElement.GetProperty(langue).TryGetProperty(cle, out _), $"{langue}/{cle} manque");
        }

        [Theory]
        [InlineData("2026-12-01 06:59", "2026-11-24")]   // mardi avant 7 h : semaine d'avant
        [InlineData("2026-12-01 07:00", "2026-12-01")]   // mardi 7 h : nouvelle semaine
        [InlineData("2026-12-07 23:00", "2026-12-01")]   // lundi soir
        [InlineData("2026-11-30 12:00", "2026-11-24")]
        public void La_semaine_commence_le_mardi_a_7_h(string quand, string cle)
            => Assert.Equal(cle, SemaineMissions.Cle(DateTime.Parse(quand, System.Globalization.CultureInfo.InvariantCulture), 7));

        [Fact]
        public void La_prochaine_remise_est_le_mardi_suivant_a_7_h()
        {
            var t = new DateTime(2026, 11, 30, 12, 0, 0);
            Assert.Equal(new DateTime(2026, 12, 1, 7, 0, 0), SemaineMissions.ProchaineRemise(t, 7));
            Assert.Equal(new DateTime(2026, 12, 8, 7, 0, 0), SemaineMissions.ProchaineRemise(new DateTime(2026, 12, 1, 7, 0, 0), 7));
            Assert.Equal("2026-11-24", SemaineMissions.Precedente("2026-12-01"));
        }

        [Fact]
        public void Le_tirage_donne_12_missions_differentes_equilibrees_sur_les_rangs_coches()
        {
            var d = Datos.Donnees();
            var rangs = new[] { 1, 3, 5 };
            var cats = new[] { 1, 2, 3, 4, 5 };
            var t = TirageMissions.Tirer(d, rangs, cats, 12, new HashSet<int>(), new Random(42));
            Assert.Equal(12, t.Count);
            Assert.Equal(12, t.Distinct().Count());
            Assert.All(t, id => Assert.Contains(d.Missions[id].Rang, rangs));
            Assert.All(t, id => Assert.Contains(d.Missions[id].Supercategorie, cats));
            Assert.All(rangs, r => Assert.Equal(4, t.Count(id => d.Missions[id].Rang == r)));   // 12 / 3 rangs
            Assert.DoesNotContain(t, id => d.Missions[id].Supercategorie == 6);
        }

        [Fact]
        public void Le_tirage_est_le_meme_pour_la_meme_guilde_et_la_meme_semaine()
        {
            var d = Datos.Donnees();
            int a = TirageMissions.Graine(7, "2026-12-01"), b = TirageMissions.Graine(7, "2026-12-01"), c = TirageMissions.Graine(7, "2026-12-08");
            Assert.Equal(a, b);
            Assert.NotEqual(a, c);
            var r = new[] { 1, 2, 3, 4, 5 };
            var cats = new[] { 1, 2, 3, 4, 5 };
            Assert.Equal(TirageMissions.Tirer(d, r, cats, 12, new HashSet<int>(), new Random(a)),
                         TirageMissions.Tirer(d, r, cats, 12, new HashSet<int>(), new Random(b)));
        }

        [Fact]
        public void Le_tirage_saute_les_exclues_et_s_arrete_quand_il_n_y_a_plus_rien()
        {
            var d = Datos.Donnees();
            // Rang 1, Anomalie seule : 3 missions dans le client.
            var toutes = TirageMissions.Tirables(d, new[] { 1 }, new[] { 3 }, new HashSet<int>()).Select(m => m.Id).ToList();
            Assert.Equal(3, toutes.Count);
            var t = TirageMissions.Tirer(d, new[] { 1 }, new[] { 3 }, 12, new HashSet<int> { toutes[0] }, new Random(1));
            Assert.Equal(toutes.Skip(1).OrderBy(x => x), t.OrderBy(x => x));
        }

        [Fact]
        public void La_relance_garde_le_rang_et_la_categorie()
        {
            var d = Datos.Donnees();
            var a = d.Missions[2];   // Donjon, rang 1
            var reserve = new List<int> { 2, 3 };
            for (int i = 0; i < 20; i++)
            {
                int? n = TirageMissions.Relancer(d, 2, reserve, new HashSet<int>(), new Random(i));
                Assert.NotNull(n);
                Assert.DoesNotContain(n!.Value, reserve);
                Assert.Equal(a.Rang, d.Missions[n.Value].Rang);
                Assert.Equal(a.Supercategorie, d.Missions[n.Value].Supercategorie);
            }
            // Rang 1, Anomalie : 3 missions ; les deux autres prises ou exclues = plus rien.
            var anom = TirageMissions.Tirables(d, new[] { 1 }, new[] { 3 }, new HashSet<int>()).Select(m => m.Id).ToList();
            Assert.Null(TirageMissions.Relancer(d, anom[0], new List<int> { anom[0], anom[1] }, new HashSet<int> { anom[2] }, new Random(1)));
        }

        [Fact]
        public void Le_message_jgg_donne_les_rangs_et_les_categories_en_liste_tassee_ou_non()
        {
            // jgs { 1: [1, 3] tassé, 2: 2, 2: 5 non tassé }
            var jgs = new byte[] { 0x0A, 0x02, 0x01, 0x03, 0x10, 0x02, 0x10, 0x05 };
            var (rangs, cats) = RoutesMissionsGuilde.LireJgs(jgs);
            Assert.Equal(new[] { 1, 3 }, rangs);
            Assert.Equal(new[] { 2, 5 }, cats);
        }

        [Fact]
        public void La_relance_par_message_trouve_la_place_par_mission_ou_par_numero()
        {
            var d = Datos.Donnees();
            var e = new ServiceMissionsGuilde.Etat(1, "2026-11-24", 1, 0, 25_000, 0,
                new List<(int, DonneesMissionsGuilde.Mission, bool)> { (1, d.Missions[2], false), (2, d.Missions[3], false) },
                new[] { 1, 2 }, new[] { 1, 2, 3 }, null, false, 50, DateTime.Now);
            Assert.Equal(2, RoutesMissionsGuilde.PlaceDe(e, "3"));   // n° de mission
            Assert.Equal(1, RoutesMissionsGuilde.PlaceDe(e, "1"));   // place
            Assert.Equal(0, RoutesMissionsGuilde.PlaceDe(e, "999"));
            Assert.Equal(0, RoutesMissionsGuilde.PlaceDe(e, "abc"));
        }

        [Fact]
        public void Le_choix_demande_2_rangs_et_3_categories()
        {
            var d = Datos.Donnees();
            var r = new ReglesMissionsGuilde();
            Assert.Null(TirageMissions.Verifier(r, new[] { 1, 2 }, new[] { 1, 2, 3 }, d));
            Assert.Equal("rangs_invalides", TirageMissions.Verifier(r, new[] { 1 }, new[] { 1, 2, 3 }, d));
            Assert.Equal("rangs_invalides", TirageMissions.Verifier(r, new[] { 1, 9 }, new[] { 1, 2, 3 }, d));
            Assert.Equal("categories_invalides", TirageMissions.Verifier(r, new[] { 1, 2 }, new[] { 1, 2 }, d));
            Assert.Equal("categories_invalides", TirageMissions.Verifier(r, new[] { 1, 2 }, new[] { 1, 2, 6 }, d));
        }
    }

    /// <summary>Étape D1b-280 : la semaine, les choix, la relance payante et la remise du mardi, avec une vraie base.</summary>
    [Collection("guild raids")]
    public sealed class SemaineMissionsGuildeTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "missions-guilde-" + Guid.NewGuid().ToString("N"));
        private const long Alice = 301, Bob = 302;
        private DateTime _maintenant = new(2026, 11, 30, 12, 0, 0);   // lundi : semaine du mardi 24/11

        public SemaineMissionsGuildeTests()
        {
            Directory.CreateDirectory(_dossier);
            GuildStore.ConnectionStringOverride = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            ServiceMissionsGuilde.Horloge = () => _maintenant;
            ServiceMissionsGuilde.Decalage = TimeSpan.Zero;
            ServiceMissionsGuilde.Donnees = Datos.Donnees;
            ServiceMissionsGuilde.Regles = () => new ReglesMissionsGuilde();
            ServiceMissionsGuilde.SemaineVue(null);
        }

        public void Dispose()
        {
            GuildStore.ConnectionStringOverride = null;
            ServiceMissionsGuilde.Horloge = () => DateTime.Now;
            ServiceMissionsGuilde.Donnees = DonneesMissionsGuilde.Actuelles;
            ServiceMissionsGuilde.Regles = ReglagesMissionsGuilde.Actuelles;
            ServiceMissionsGuilde.SemaineVue(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static void Sql(string sql)
        {
            using var c = new SqliteConnection(GuildStore.ConnectionStringOverride);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private long Guilde()
        {
            var g = GuildStore.Create(Alice, "Les Missions", 1, 1, 0, 0);
            GuildStore.Join(Bob, g.Id);   // « À l'essai » : aucun droit
            return g.Id;
        }

        [Fact]
        public void Une_guilde_a_sa_reserve_de_12_missions_et_la_garde_toute_la_semaine()
        {
            long g = Guilde();
            var e = ServiceMissionsGuilde.SemaineDe(g);
            Assert.Equal("2026-11-24", e.Semaine);
            Assert.Equal(12, e.Reserve.Count);
            Assert.Equal(1, e.Palier);
            Assert.Equal(25_000, e.JaugePleine);
            Assert.Equal(50, e.CoutRelance);
            Assert.Equal(new DateTime(2026, 12, 1, 7, 0, 0), e.ProchaineRemise);
            _maintenant = _maintenant.AddHours(18);   // mardi 6 h : encore la même semaine
            Assert.Equal(e.Reserve.Select(p => p.Mission.Id), ServiceMissionsGuilde.SemaineDe(g).Reserve.Select(p => p.Mission.Id));
        }

        [Fact]
        public void Un_membre_sans_droit_ne_relance_ni_ne_choisit()
        {
            long g = Guilde();
            Assert.Equal("sans_droit", ServiceMissionsGuilde.Relancer(Bob, 1).Refus);
            Assert.Equal("sans_droit", ServiceMissionsGuilde.ChoisirPalier(Bob, 2).Refus);
            Assert.Equal("sans_droit", ServiceMissionsGuilde.ChoisirRangsEtCategories(Bob, new[] { 1, 2 }, new[] { 1, 2, 3 }).Refus);
            Assert.Equal("sans_guilde", ServiceMissionsGuilde.Relancer(999, 1).Refus);
        }

        [Fact]
        public void La_relance_coute_les_kamas_de_guilde_du_palier_et_garde_rang_et_categorie()
        {
            long g = Guilde();
            var avant = ServiceMissionsGuilde.SemaineDe(g);
            Assert.Equal("kamas_insuffisants", ServiceMissionsGuilde.Relancer(Alice, 1).Refus);
            Sql($"UPDATE Guilds SET GuildKamas = 120 WHERE Id = {g}");
            var r = ServiceMissionsGuilde.Relancer(Alice, 1);
            Assert.Null(r.Refus);
            Assert.Equal(70, GuildStore.GuildOf(Alice).GuildKamas);
            var a = avant.Reserve[0].Mission;
            var n = r.Etat!.Reserve[0].Mission;
            Assert.NotEqual(a.Id, n.Id);
            Assert.Equal(a.Rang, n.Rang);
            Assert.Equal(a.Supercategorie, n.Supercategorie);
            Assert.Equal(1, r.Etat.Relances);
            Assert.Equal(avant.Reserve.Skip(1).Select(p => p.Mission.Id), r.Etat.Reserve.Skip(1).Select(p => p.Mission.Id));
            Assert.Equal("place_invalide", ServiceMissionsGuilde.Relancer(Alice, 13).Refus);
        }

        [Fact]
        public void Le_premier_choix_retire_la_reserve_puis_les_suivants_valent_la_semaine_d_apres()
        {
            long g = Guilde();
            ServiceMissionsGuilde.SemaineDe(g);
            var r = ServiceMissionsGuilde.ChoisirRangsEtCategories(Alice, new[] { 4, 5 }, new[] { 1, 2, 5 });
            Assert.Null(r.Refus);
            Assert.Equal("retiree", r.Detail);
            Assert.All(r.Etat!.Reserve, p => Assert.Contains(p.Mission.Rang, new[] { 4, 5 }));
            Assert.All(r.Etat.Reserve, p => Assert.Contains(p.Mission.Supercategorie, new[] { 1, 2, 5 }));
            var garde = r.Etat.Reserve.Select(p => p.Mission.Id).ToList();

            var r2 = ServiceMissionsGuilde.ChoisirRangsEtCategories(Alice, new[] { 1, 2 }, new[] { 1, 2, 3 });
            Assert.Equal("semaine_suivante", r2.Detail);
            Assert.Equal(garde, r2.Etat!.Reserve.Select(p => p.Mission.Id));
            Assert.Equal("rangs_invalides", ServiceMissionsGuilde.ChoisirRangsEtCategories(Alice, new[] { 1 }, new[] { 1, 2, 3 }).Refus);
        }

        [Fact]
        public void La_remise_du_mardi_ouvre_une_nouvelle_semaine_avec_le_palier_choisi_sans_les_relancees()
        {
            long g = Guilde();
            Sql($"UPDATE Guilds SET GuildKamas = 1000 WHERE Id = {g}");
            var avant = ServiceMissionsGuilde.SemaineDe(g);
            Assert.Null(ServiceMissionsGuilde.ChoisirPalier(Alice, 3).Refus);
            Assert.Equal(1, ServiceMissionsGuilde.SemaineDe(g).Palier);          // pas la semaine en cours
            var r = ServiceMissionsGuilde.Relancer(Alice, 2);
            int relancee = avant.Reserve[1].Mission.Id;
            ServiceMissionsGuilde.AjouterPoints(g, 4_000);
            Assert.Equal(4_000, ServiceMissionsGuilde.SemaineDe(g).Points);
            ServiceMissionsGuilde.AjouterPoints(g, 99_000);
            Assert.Equal(25_000, ServiceMissionsGuilde.SemaineDe(g).Points);     // jauge pleine du palier 1

            ServiceMissionsGuilde.SemaineVue("2026-11-24");
            Assert.Equal(0, ServiceMissionsGuilde.VerifierLaSemaine());          // rien ne change encore
            _maintenant = new DateTime(2026, 12, 1, 7, 0, 30);                   // mardi 7 h
            Assert.Equal(1, ServiceMissionsGuilde.VerifierLaSemaine());
            var apres = ServiceMissionsGuilde.SemaineDe(g);
            Assert.Equal("2026-12-01", apres.Semaine);
            Assert.Equal(3, apres.Palier);
            Assert.Null(apres.PalierSuivant);
            Assert.Equal(0, apres.Points);
            Assert.Equal(0, apres.Relances);
            Assert.Equal(250, apres.CoutRelance);
            Assert.Equal(150_000, apres.JaugePleine);
            Assert.Equal(12, apres.Reserve.Count);
            Assert.DoesNotContain(apres.Reserve, p => p.Mission.Id == relancee);
            Assert.Equal(0, ServiceMissionsGuilde.VerifierLaSemaine());          // une seule fois
        }

        [Fact]
        public void Le_decalage_du_staff_avance_l_horloge_des_missions()
        {
            long g = Guilde();
            ServiceMissionsGuilde.SemaineDe(g);
            ServiceMissionsGuilde.SemaineVue("2026-11-24");
            ServiceMissionsGuilde.Decalage = TimeSpan.FromDays(1);               // mardi 12 h
            try
            {
                Assert.Equal(1, ServiceMissionsGuilde.VerifierLaSemaine());
                Assert.Equal("2026-12-01", ServiceMissionsGuilde.SemaineDe(g).Semaine);
            }
            finally { ServiceMissionsGuilde.Decalage = TimeSpan.Zero; }
        }
    }
}
