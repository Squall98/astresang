using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Alignements;
using Astresang.World.Quests;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Alignements
{
    /// <summary>Étape D1b-277 : honneur d'agression, dons et titres, et les 24 quêtes d'ordre (109-114, 120-125, 421-426, 1916-1921).</summary>
    public class HonneurDonsEtQuetesTests
    {
        private readonly ITestOutputHelper _sortie;
        public HonneurDonsEtQuetesTests(ITestOutputHelper sortie) => _sortie = sortie;

        private static readonly QuestCatalogue Catalogue = new();
        private static readonly DonneesAlignement Data = DonneesAlignement.Lire(
            Paths.Resolve(DonneesAlignement.Fichier), Catalogue.All());

        // ─── Honneur d'agression ───

        [Theory]
        [InlineData(100, 100, 100, 100)]
        [InlineData(100, 200, 100, 50)]   // vaincu deux fois plus faible : la moitié
        [InlineData(100, 100, 200, 150)]  // vaincu deux fois plus fort : plafond ×1,5
        [InlineData(0, 100, 100, 0)]
        public void Le_gain_suit_le_rapport_des_niveaux_borne(int base_, int vainqueur, int vaincu, int attendu)
            => Assert.Equal(attendu, HonneurAgression.Gain(base_, vainqueur, vaincu));

        [Fact]
        public void L_honneur_se_paie_une_seule_fois_par_combat_meme_si_la_fin_arrive_deux_fois()
        {
            // D1b-298 : combat #1019 du bot, FightEvents.Acaba reçu deux fois, honneur versé deux fois.
            var combat = new Astresang.World.Fights.FightInstance(1019, 1);
            Assert.True(HonneurAgression.PremiereFin(combat));
            Assert.False(HonneurAgression.PremiereFin(combat));
            Assert.True(HonneurAgression.PremiereFin(new Astresang.World.Fights.FightInstance(1020, 1)));
        }

        [Fact]
        public void Le_vainqueur_gagne_et_le_vaincu_perd()
        {
            var ecarts = HonneurAgression.Repartir(
                new[] { new HonneurAgression.Combattant(1, 150) },
                new[] { new HonneurAgression.Combattant(2, 100) }, 100, 100);
            Assert.Contains((1L, 67), ecarts);
            Assert.Contains((2L, -67), ecarts);
            Assert.Empty(HonneurAgression.Repartir(new[] { new HonneurAgression.Combattant(1, 1) },
                Array.Empty<HonneurAgression.Combattant>(), 100, 100));
            Assert.Contains((2L, -33), HonneurAgression.Repartir(
                new[] { new HonneurAgression.Combattant(1, 150) }, new[] { new HonneurAgression.Combattant(2, 100) }, 100, 50));
        }

        [Fact]
        public void L_honneur_reste_entre_zero_et_le_maximum_et_le_grade_suit()
        {
            var bontarien = new EtatAlignement(1, Honneur: 450, Ailes: true);
            var plus = bontarien.ChangerHonneur(100, Data.HonneurMaximum);
            Assert.Equal(550, plus.Honneur);
            Assert.Equal(Data.Grade(450) + 1, Data.Grade(plus.Honneur));
            Assert.Equal(0, bontarien.ChangerHonneur(-1000, Data.HonneurMaximum).Honneur);
            Assert.Equal(Data.HonneurMaximum, bontarien.ChangerHonneur(int.MaxValue / 2, Data.HonneurMaximum).Honneur);
            Assert.Same(EtatAlignement.Neutre, EtatAlignement.Neutre.ChangerHonneur(100, Data.HonneurMaximum));
            Assert.Equal(0, plus.DernierGainHonneur);
        }

        // ─── Dons et titres ───

        [Fact]
        public void Titres_par_camp_et_grade_dons_par_rang()
        {
            Assert.Equal((0, 0), DonsEtTitres.Titre(0, 5));
            var (nom, court) = DonsEtTitres.Titre(1, 0);
            Assert.NotEqual(0, nom);
            Assert.NotEqual(0, court);
            Assert.Equal(DonsEtTitres.Titre(1, 10), DonsEtTitres.Titre(1, 99));
            Assert.NotEqual(DonsEtTitres.Titre(1, 3), DonsEtTitres.Titre(2, 3));
            Assert.Empty(DonsEtTitres.Dons(1));
            Assert.Empty(DonsEtTitres.Dons(18));
            Assert.Equal(30, DonsEtTitres.Dons(2).Count);
            Assert.All(DonsEtTitres.Dons(6), d => Assert.NotEqual(0, DonsEtTitres.NomDuDon(d)));
            Assert.True(DonsEtTitres.Dons(6).Count > DonsEtTitres.Dons(2).Count);
            Assert.Equal(290, DonsEtTitres.NombreDeDons);
        }

        [Fact]
        public void Resume_des_dons_pour_un_neutre_et_un_bontarien()
        {
            Assert.Single(DonsEtTitres.Resume(EtatAlignement.Neutre, 0, "fr"));
            var lignes = DonsEtTitres.Resume(new EtatAlignement(1, Honneur: 600, Rang: 3), Data.Grade(600), "fr", 5).ToList();
            foreach (var l in lignes) _sortie.WriteLine(l);
            Assert.Equal(2 + 5, lignes.Count);
            Assert.Contains($"grade {Data.Grade(600)}", lignes[0]);
        }

        // ─── Les 24 quêtes d'ordre retirées par D1b-235 ───

        public static readonly int[] QuetesDOrdre =
            { 109, 110, 111, 112, 113, 114, 120, 121, 122, 123, 124, 125, 421, 422, 423, 424, 425, 426, 1916, 1917, 1918, 1919, 1920, 1921 };

        /// <summary>Les quêtes de promotion qui mènent au rang que demande cette quête (sa chaîne d'ordre).</summary>
        private static List<int> ChaineAvant(int quete)
        {
            var promotions = Data.Promotions;
            var p = promotions.Single(x => x.Quete == quete);
            var chaine = new List<int>();
            int rang = p.RangAvant;
            while (promotions.FirstOrDefault(x => x.RangApres == rang) is { } avant)
            {
                chaine.Insert(0, avant.Quete);
                rang = avant.RangAvant;
            }
            return chaine;
        }

        /// <summary>
        /// Un personnage du bon camp, aux paliers d'alignement tous finis, qui a fini la chaîne de son ordre jusqu'au
        /// rang demandé (et rien d'un autre ordre) : chaque quête d'ordre lui est offerte.
        /// </summary>
        [Fact]
        public void Les_24_quetes_d_ordre_sont_prenables_par_un_personnage_aligne()
        {
            var ordres = Data.Promotions.Select(p => p.Quete).ToHashSet();
            foreach (int quete in QuetesDOrdre)
            {
                var q = Catalogue.Of(quete)!;
                int camp = Data.CampDe(q);
                Assert.True(camp is 1 or 2, $"quête {quete} sans camp");
                var chaine = ChaineAvant(quete);
                var finies = Data.QuetesDuCamp(camp).Where(id => !ordres.Contains(id)).Concat(chaine).ToHashSet();
                var etat = Data.AvecProgression(new EtatAlignement(camp), finies.Contains);

                var journal = new QuestLog(Catalogue, () => 200, () => 0);
                foreach (int f in finies) journal.Restore(f, Catalogue.Of(f)!.Steps.Last().Id, null, true);
                journal.Alignment = () => (camp, etat.Niveau);
                journal.Rank = () => etat.Rang;
                journal.StartAllowed = x => ServiceAlignement.PeutPrendre(Data, true, camp, x, journal.Active);
                bool ok = journal.CanStart(quete, out var verdict);
                _sortie.WriteLine($"{quete} camp {camp} niveau {etat.Niveau} rang {etat.Rang} « {q.Criterion} » → {ok}");
                Assert.True(ok, $"quête {quete} ({q.Criterion}) refusée : niveau {etat.Niveau}, rang {etat.Rang}");

                // L'autre camp, ou le même camp sans la quête d'avant, ne la prend pas.
                var adverse = new QuestLog(Catalogue, () => 200, () => 0)
                {
                    Alignment = () => (3 - camp, 100),
                    Rank = () => etat.Rang,
                    StartAllowed = x => ServiceAlignement.PeutPrendre(Data, true, 3 - camp, x)
                };
                Assert.False(adverse.CanStart(quete, out _));
                var sansChaine = Data.AvecProgression(new EtatAlignement(camp), id => finies.Contains(id) && !chaine.Contains(id));
                var debutant = new QuestLog(Catalogue, () => 200, () => 0)
                {
                    Alignment = () => (camp, sansChaine.Niveau),
                    Rank = () => sansChaine.Rang,
                    StartAllowed = x => ServiceAlignement.PeutPrendre(Data, true, camp, x)
                };
                Assert.False(debutant.CanStart(quete, out _));
            }
        }
    }
}
