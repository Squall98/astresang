using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Reglages
{
    /// <summary>Le redémarrage planifié et ses annonces [3.6] (D1a-11).</summary>
    public class RedemarrageTests
    {
        private sealed class Banc
        {
            public Horloge Horloge { get; } = new();
            public List<string> Annonces { get; } = new();
            public List<string> Redemarrages { get; } = new();
            public PlanificateurRedemarrage P { get; }

            public Banc(string paliers = "60,30,15,10,5,3,2,1")
            {
                P = new PlanificateurRedemarrage(Horloge.Lire,
                    texte => { Annonces.Add(texte("fr")); return Task.CompletedTask; },
                    motif => Redemarrages.Add(motif),
                    () => PlanificateurRedemarrage.PaliersPar(paliers));
            }

            /// <summary>Fait passer le temps seconde par seconde, comme la minuterie du serveur.</summary>
            public async Task PasserAsync(TimeSpan duree)
            {
                for (int i = 0; i < (int)duree.TotalSeconds; i++)
                {
                    Horloge.Avancer(TimeSpan.FromSeconds(1));
                    await P.TicAsync();
                }
            }
        }

        [Fact]
        public async Task Un_redemarrage_dans_10_minutes_est_annonce_a_chaque_palier_puis_a_lieu()
        {
            var b = new Banc();
            Assert.True(await b.P.PlanifierAsync(TimeSpan.FromMinutes(10), "staff", "mise à jour"));
            Assert.Equal("Le serveur redémarrera dans 10 minutes (mise à jour). Pensez à finir vos combats avant.", b.Annonces[0]);

            await b.PasserAsync(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));

            Assert.Equal(new[]
            {
                "Le serveur redémarrera dans 10 minutes (mise à jour). Pensez à finir vos combats avant.",
                "Redémarrage du serveur dans 5 minutes. Terminez vos combats et mettez-vous à l'abri.",
                "Redémarrage du serveur dans 3 minutes. Terminez vos combats et mettez-vous à l'abri.",
                "Redémarrage du serveur dans 2 minutes. Terminez vos combats et mettez-vous à l'abri.",
                "Redémarrage du serveur dans 1 minute. Terminez vos combats et mettez-vous à l'abri.",
                "Redémarrage du serveur dans 30 secondes. Terminez vos combats et mettez-vous à l'abri.",
                "Redémarrage du serveur dans 10 secondes. Terminez vos combats et mettez-vous à l'abri.",
                "Le serveur redémarre maintenant. À tout de suite !",
            }, b.Annonces);
            Assert.Equal(new[] { "mise à jour" }, b.Redemarrages);
            Assert.True(b.P.Lance);

            await b.PasserAsync(TimeSpan.FromSeconds(5));
            Assert.Single(b.Redemarrages);                       // une seule fois
        }

        [Fact]
        public async Task Une_heure_avant_les_annonces_suivent_le_reglage()
        {
            var b = new Banc("60,15,5");
            await b.P.PlanifierAsync(TimeSpan.FromHours(1), "staff");
            Assert.StartsWith("Le serveur redémarrera dans 1 h.", b.Annonces[0]);
            await b.PasserAsync(TimeSpan.FromMinutes(46));
            Assert.Equal(2, b.Annonces.Count);
            Assert.Contains("dans 15 minutes", b.Annonces[1]);
            Assert.Empty(b.Redemarrages);
        }

        [Fact]
        public async Task Un_redemarrage_annule_ne_se_fait_pas_et_l_annulation_est_annoncee()
        {
            var b = new Banc();
            await b.P.PlanifierAsync(TimeSpan.FromMinutes(2), "staff");
            await b.PasserAsync(TimeSpan.FromSeconds(30));
            Assert.True(await b.P.AnnulerAsync("staff"));
            await b.PasserAsync(TimeSpan.FromMinutes(3));

            Assert.Empty(b.Redemarrages);
            Assert.Null(b.P.Reste);
            Assert.Equal("Le redémarrage prévu est annulé. Bon jeu !", b.Annonces.Last());
            Assert.False(await b.P.AnnulerAsync("staff"));
        }

        [Fact]
        public async Task Replanifier_remplace_l_heure_prevue()
        {
            var b = new Banc();
            await b.P.PlanifierAsync(TimeSpan.FromMinutes(30), "staff");
            await b.P.PlanifierAsync(TimeSpan.FromMinutes(1), "staff");
            Assert.Equal(TimeSpan.FromMinutes(1), b.P.Reste);
            await b.PasserAsync(TimeSpan.FromSeconds(61));
            Assert.Single(b.Redemarrages);
        }

        [Fact]
        public async Task Un_serveur_qui_a_rate_des_secondes_ne_fait_qu_une_annonce()
        {
            var b = new Banc();
            await b.P.PlanifierAsync(TimeSpan.FromMinutes(10), "staff");
            b.Horloge.Avancer(TimeSpan.FromMinutes(8));          // 8 minutes sans tic
            await b.P.TicAsync();
            Assert.Equal(2, b.Annonces.Count);
            Assert.Contains("dans 2 minutes", b.Annonces[1]);
        }

        [Theory]
        [InlineData("60,30,15,10,5,3,2,1", "60,30,15,10,5,3,2,1")]
        [InlineData("5 ; 60 , 5", "60,5")]
        public void Les_paliers_se_lisent_et_se_rangent(string texte, string attendu)
            => Assert.Equal(attendu, string.Join(",", PlanificateurRedemarrage.LirePaliers(texte)!));

        [Theory]
        [InlineData("dix")]
        [InlineData("0")]
        [InlineData("5,-1")]
        public void Des_paliers_qui_ne_vont_pas_sont_refuses(string texte)
            => Assert.Null(PlanificateurRedemarrage.LirePaliers(texte));

        [Fact]
        public void Le_reglage_des_paliers_refuse_un_texte_qui_ne_va_pas()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(PlanificateurRedemarrage).Assembly), null, Profil.Developpement);
            Assert.False(s.Changer("redemarrage.annonces_minutes", "bientôt", "test").Ok);
            Assert.True(s.Changer("redemarrage.annonces_minutes", "10, 5,1", "test").Ok);
            Assert.Equal("10,5,1", s.Valeur("redemarrage.annonces_minutes"));
        }

        [Fact]
        public void Les_textes_existent_dans_les_trois_langues_avec_les_memes_trous()
        {
            var fr = TextesReglages.Catalogue("fr");
            foreach (string langue in TextesReglages.Langues)
            {
                var c = TextesReglages.Catalogue(langue);
                Assert.Equal(fr.Keys.OrderBy(k => k), c.Keys.OrderBy(k => k));
                foreach (var (cle, texte) in fr)
                    Assert.Equal(Trous(texte), Trous(c[cle]));
            }

            static string Trous(string t) => string.Join(",", System.Text.RegularExpressions.Regex.Matches(t, @"\{\d\}").Select(m => m.Value).OrderBy(x => x));
        }

        [Theory]
        [InlineData(10, "10 secondes")]
        [InlineData(60, "1 minute")]
        [InlineData(600, "10 minutes")]
        [InlineData(3600, "1 h")]
        [InlineData(5400, "1 h 30 min")]
        public void Les_durees_se_disent_comme_on_les_dit(int secondes, string attendu)
            => Assert.Equal(attendu, TextesReglages.Duree("fr", TimeSpan.FromSeconds(secondes)));
    }
}
