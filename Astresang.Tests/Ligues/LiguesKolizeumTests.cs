using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Ligues;
using Astresang.Server.Handlers;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ligues
{
    /// <summary>Étape D1b-278 : tables du client, formule de cote, table des cotes, fin de combat, fiche.</summary>
    [Collection("Ligues")]
    public class LiguesKolizeumTests
    {
        private static readonly DonneesLigues Data = DonneesLigues.Lire(Paths.Resolve(DonneesLigues.Fichier));
        private static readonly ParametresCote Elo = new(1000, 32, 0);

        private static SqliteConnection Base()
        {
            var c = new SqliteConnection("Data Source=:memory:");
            c.Open();
            return c;
        }

        [Fact]
        public void Les_tables_du_client_donnent_26_ligues_et_11_saisons()
        {
            Assert.Equal(26, Data.Ligues.Count);
            Assert.Equal(11, Data.Saisons.Count);
            Assert.Equal("Bronze I", Data.Ligues[0].Nom);
            Assert.Equal(0, Data.Ligues[0].Min);
            var legende = Data.Ligues[^1];
            Assert.True(legende.Derniere);
            Assert.Equal(47, legende.Id);
            Assert.Equal(71, Data.Saisons[^1].Id);
            Assert.All(Data.Ligues, l => Assert.True(l.Min <= l.Max));
            Assert.All(Data.Ligues, l => Assert.False(string.IsNullOrWhiteSpace(l.Nom)));
        }

        [Theory]
        [InlineData(1000, 10)]   // Bronze V (820-1019) : la plus basse qui couvre la cote de départ
        [InlineData(0, 6)]
        [InlineData(400, 6)]
        [InlineData(4500, 47)]
        public void Une_premiere_cote_prend_la_plus_basse_ligue_qui_la_couvre(int cote, int ligue)
            => Assert.Equal(ligue, Data.LigueApres(null, cote).Id);

        [Fact]
        public void La_marge_entre_deux_ligues_garde_sa_ligue()
        {
            var bronze1 = Data.ParId(6)!;
            var bronze2 = Data.ParId(7)!;
            Assert.Equal(6, Data.LigueApres(bronze1, 400).Id);   // dans la marge 370-419 : on reste
            Assert.Equal(7, Data.LigueApres(bronze2, 400).Id);
            Assert.Equal(7, Data.LigueApres(bronze1, 420).Id);   // au-dessus de 419 : on monte
            Assert.Equal(6, Data.LigueApres(bronze2, 369).Id);   // sous 370 : on descend
            Assert.Equal(16, Data.LigueApres(Data.ParId(10)!, 1020).Id);  // Bronze V → Argent I
            Assert.Equal(47, Data.LigueApres(Data.ParId(46)!, 4001).Id);  // Diamant V → Légende
        }

        [Fact]
        public void La_saison_suit_le_calendrier_et_la_derniere_continue()
        {
            Assert.Equal(28, Data.SaisonA(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc))!.Id);
            Assert.Equal(70, Data.SaisonA(new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc))!.Id);
            Assert.Equal(71, Data.SaisonA(new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc))!.Id);
            Assert.Equal(28, Data.SaisonA(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc))!.Id);
        }

        [Fact]
        public void Elo_a_egalite_donne_la_moitie_de_K()
        {
            Assert.Equal(1016, CoteElo.Apres(1000, 1000, true, 32));
            Assert.Equal(984, CoteElo.Apres(1000, 1000, false, 32));
            Assert.Equal(0.5, CoteElo.Attendu(1200, 1200), 6);
        }

        [Fact]
        public void Elo_un_favori_gagne_peu_et_perd_beaucoup()
        {
            int gagne = CoteElo.Apres(1400, 1000, true, 32) - 1400;
            int perd = 1400 - CoteElo.Apres(1400, 1000, false, 32);
            Assert.InRange(gagne, 1, 5);
            Assert.InRange(perd, 27, 31);
            Assert.Equal(4, CoteElo.Apres(20, 20, false, 32));
            Assert.Equal(10, CoteElo.Apres(20, 20, false, 32, plancher: 10));
            Assert.Equal(3000, CoteElo.Apres(3000, 0, true, 32));    // jamais de baisse pour un gagnant
        }

        [Fact]
        public void Fin_de_combat_1v1_gagnant_monte_perdant_baisse_et_tout_est_en_base()
        {
            using var c = Base();
            var ch = CalculLigues.Appliquer(c, Data, 71, new[] { (1L, "Bleu") }, new[] { (2L, "Rouge") }, true, Elo, 100);
            Assert.Equal(2, ch.Count);
            var bleu = ch.Single(x => x.Personnage == 1);
            var rouge = ch.Single(x => x.Personnage == 2);
            Assert.Equal((1000, 1016, true), (bleu.Avant, bleu.Apres, bleu.Gagne));
            Assert.Equal((1000, 984, false), (rouge.Avant, rouge.Apres, rouge.Gagne));
            Assert.Equal(1, bleu.Mode);

            var b = MagasinLigues.Lire(c, 1, 1, 71)!;
            var r = MagasinLigues.Lire(c, 2, 1, 71)!;
            Assert.Equal((1016, 1, 0, 1016, 100L), (b.Cote, b.Victoires, b.Defaites, b.Meilleure, b.MisAJour));
            Assert.Equal((984, 0, 1, 1000), (r.Cote, r.Victoires, r.Defaites, r.Meilleure));
            Assert.Equal(1, MagasinLigues.Rang(c, 1, 71, b.Cote));
            Assert.Equal(2, MagasinLigues.Rang(c, 1, 71, r.Cote));

            // Revanche : chacun part de sa cote enregistrée.
            var revanche = CalculLigues.Appliquer(c, Data, 71, new[] { (1L, "Bleu") }, new[] { (2L, "Rouge") }, false, Elo, 200);
            var bleu2 = revanche.Single(x => x.Personnage == 1);
            Assert.Equal(1016, bleu2.Avant);
            Assert.True(bleu2.Apres < 1016);
            Assert.Equal((1, 1), (MagasinLigues.Lire(c, 1, 1, 71)!.Victoires, MagasinLigues.Lire(c, 1, 1, 71)!.Defaites));
        }

        [Fact]
        public void Modes_et_saisons_sont_separes()
        {
            using var c = Base();
            CalculLigues.Appliquer(c, Data, 71, new[] { (1L, "A") }, new[] { (2L, "B") }, true, Elo, 1);
            CalculLigues.Appliquer(c, Data, 71, new[] { (1L, "A"), (3L, "C") }, new[] { (2L, "B"), (4L, "D") }, false, Elo, 2);
            CalculLigues.Appliquer(c, Data, 70, new[] { (1L, "A") }, new[] { (2L, "B") }, false, Elo, 3);
            Assert.Equal(1016, MagasinLigues.Lire(c, 1, 1, 71)!.Cote);
            Assert.Equal(984, MagasinLigues.Lire(c, 1, 2, 71)!.Cote);
            Assert.Equal(984, MagasinLigues.Lire(c, 1, 1, 70)!.Cote);
            Assert.Equal(2, MagasinLigues.DuPersonnage(c, 1, 71).Count);
            var (victoires, meilleure) = MagasinLigues.Compteurs(c, 1);
            Assert.Equal((1, 1016), (victoires, meilleure));
        }

        [Fact]
        public void En_equipe_chacun_bouge_contre_la_moyenne_d_en_face()
        {
            using var c = Base();
            MagasinLigues.Initialiser(c);
            MagasinLigues.Ecrire(c, new CoteKolizeum(1, 2, 71, 1200, 16, 0, 0, 1200, 0));
            var ch = CalculLigues.Appliquer(c, Data, 71, new[] { (1L, "Fort"), (3L, "Neuf") },
                new[] { (2L, "X"), (4L, "Y") }, true, Elo, 5);
            int gainFort = ch.Single(x => x.Personnage == 1).Apres - 1200;
            int gainNeuf = ch.Single(x => x.Personnage == 3).Apres - 1000;
            Assert.True(gainFort < gainNeuf, $"{gainFort} < {gainNeuf}");
            // En face, chacun (1000) perd contre une moyenne de 1100 : moins que les 16 d'un combat égal.
            Assert.All(ch.Where(x => x.Personnage is 2 or 4), x => Assert.Equal(988, x.Apres));
        }

        [Fact]
        public void Monter_au_dessus_de_la_borne_change_de_ligue()
        {
            using var c = Base();
            MagasinLigues.Initialiser(c);
            MagasinLigues.Ecrire(c, new CoteKolizeum(1, 1, 71, 1010, 10, 0, 0, 1010, 0));
            var ch = CalculLigues.Appliquer(c, Data, 71, new[] { (1L, "A") }, new[] { (2L, "B") }, true, Elo, 1).Single(x => x.Personnage == 1);
            Assert.Equal(10, ch.LigueAvant.Id);
            Assert.Equal(16, ch.LigueApres.Id);
            Assert.Equal(16, MagasinLigues.Lire(c, 1, 1, 71)!.Ligue);
        }

        [Fact]
        public void Seuls_les_personnages_comptent_ni_monstres_ni_invoques()
        {
            var camp = new List<Fighter>
            {
                new() { Id = 7, Name = "Perso" },
                new() { Id = -3, Name = "Invoc", IsMonster = true, Invocador = 7 },
                new() { Id = 9, Name = "Double", Invocador = 7 },
            };
            Assert.Equal(new[] { (7L, "Perso") }, ServiceLigues.Joueurs(camp));
        }

        [Fact]
        public void Le_service_ecrit_dans_la_base_donnee()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"ligues-{Guid.NewGuid():N}.db");
            var chaine = ServiceLigues.Chaine;
            var heure = ServiceLigues.Maintenant;
            try
            {
                ServiceLigues.Chaine = () => $"Data Source={fichier};Pooling=False";
                ServiceLigues.Maintenant = () => new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
                var ch = ServiceLigues.Enregistrer(new() { (11L, "Gagnant") }, new() { (12L, "Perdant") }, true);
                Assert.Equal(71, ch[0].Saison);
                Assert.True(ch.Single(x => x.Personnage == 11).Apres > 1000);
                Assert.True(ch.Single(x => x.Personnage == 12).Apres < 1000);
                var fiche = ServiceLigues.Fiche(11, "fr");
                Assert.Contains("Saison Kolizéum 11", fiche[0]);
                Assert.Contains("1 contre 1 : cote 1016", fiche[1]);
                Assert.Contains("rang 1", fiche[1]);
                Assert.Contains("Aucun", ServiceLigues.Fiche(99, "fr")[1]);
            }
            finally
            {
                ServiceLigues.Chaine = chaine;
                ServiceLigues.Maintenant = heure;
                SqliteConnection.ClearAllPools();
                try { File.Delete(fichier); } catch (IOException) { }
            }
        }

        [Fact]
        public void Le_module_est_branche_par_FightEvents_sans_toucher_FightHandler()
        {
            string source = File.ReadAllText(Path.Combine(Raiz(), "Astresang.Server", "Handlers", "FightHandler.cs"));
            Assert.DoesNotContain("Ligues", source);
            Assert.Contains(new ServiceLigues().Modules(), m => m.Nom == "Ligues");
            Assert.Same(FightRules.Koliseo, FightRules.Koliseo);
        }

        private static string Raiz()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, ".astresang-root"))) dir = dir.Parent;
            return dir?.FullName ?? throw new DirectoryNotFoundException(".astresang-root");
        }
    }
}
