using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Content;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Le butin (étape D1a-24) : la prospection, les conditions, et le banc de tirage sur tous les monstres de world.db.
    /// </summary>
    public class TirageButinTests
    {
        private readonly ITestOutputHelper _sortie;

        public TirageButinTests(ITestOutputHelper sortie) => _sortie = sortie;

        private sealed class Faits : IFaitsDuButin
        {
            public int Niveau { get; set; } = 50;
            public long Carte { get; set; } = 1000;
            public int SousZone { get; set; } = 10;
            public bool MonstreBoss { get; set; }
            public Dictionary<int, int> Sac = new();
            public HashSet<int> Finies = new(), EnCours = new(), Faits_ = new(), Ouverts = new(), Succes = new();
            public Dictionary<int, int> Metiers = new();
            public bool ArmeDeChasse { get; set; }
            public int Quantite(int objet) => Sac.TryGetValue(objet, out int n) ? n : 0;
            public bool QueteFinie(int quete) => Finies.Contains(quete);
            public bool QueteEnCours(int quete) => EnCours.Contains(quete);
            public bool ObjectifFait(int objectif) => Faits_.Contains(objectif);
            public bool ObjectifOuvert(int objectif) => Ouverts.Contains(objectif);
            public bool SuccesObtenu(int succes) => Succes.Contains(succes);
            public int NiveauMetier(int metier) => Metiers.TryGetValue(metier, out int n) ? n : 0;
        }

        private static Answer Dit(string condition, IFaitsDuButin f)
            => Criterion.Evaluate(condition, c => ConditionsDuButin.Repondre(c, f));

        private static readonly ServiceReglages Defaut = new(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);

        private static ContexteTaux Taux() => new ContexteTaux { Niveau = 50, Personnage = 1, Reglages = Defaut };

        // ─── La prospection ─────────────────────────────────────────────────────

        [Theory]
        [InlineData(10.0, 100, 15.0)]   // ×1,5 du serveur, prospection de départ
        [InlineData(10.0, 200, 30.0)]   // deux fois plus de prospection, deux fois plus de chance
        [InlineData(10.0, 300, 45.0)]
        [InlineData(1.0, 250, 3.75)]
        [InlineData(80.0, 200, 100.0)]  // jamais plus de 100 %
        public void La_prospection_multiplie_la_chance(double pourcent, int prospection, double attendu)
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var ligne = new MonsterDrop { ObjectId = 1, PercentDrop = pourcent };
            Assert.Equal(attendu, TirageButin.Chance(registre, ligne, Taux(), prospection), 6);
        }

        [Fact]
        public void Une_ligne_sans_modificateur_ignore_la_prospection_mais_garde_le_taux_global()
        {
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var ligne = new MonsterDrop { ObjectId = 1, PercentDrop = 1, SansProspection = true };
            Assert.Equal(1.5, TirageButin.Chance(registre, ligne, Taux(), 500), 6);
        }

        [Fact]
        public void La_limite_coupe_les_doublons_d_un_meme_combat()
        {
            var table = new[] { new MonsterDrop { ObjectId = 7, PercentDrop = 100, Limite = 1 } };
            var butin = new Dictionary<int, int>();
            for (int monstre = 0; monstre < 5; monstre++)
                TirageButin.Tirer(table, _ => true, l => l.PercentDrop, () => 0, butin);
            Assert.Equal(1, butin[7]);
        }

        [Fact]
        public void Sans_limite_chaque_monstre_tire_le_sien()
        {
            var table = new[] { new MonsterDrop { ObjectId = 7, PercentDrop = 100, Limite = 63 } };
            var butin = new Dictionary<int, int>();
            for (int monstre = 0; monstre < 5; monstre++)
                TirageButin.Tirer(table, _ => true, l => l.PercentDrop, () => 0, butin);
            Assert.Equal(5, butin[7]);
        }

        // ─── Les conditions ─────────────────────────────────────────────────────

        [Fact]
        public void Un_equipement_tombe_dans_sa_tranche_de_niveau_seulement()
        {
            const string corbalame = "Sc!629&Ms=0&PL>53&PL<161";
            Assert.Equal(Answer.True, Dit(corbalame, new Faits { Niveau = 100 }));
            Assert.Equal(Answer.False, Dit(corbalame, new Faits { Niveau = 53 }));
            Assert.Equal(Answer.False, Dit(corbalame, new Faits { Niveau = 161 }));
        }

        [Fact]
        public void Un_objet_de_quete_suit_la_quete_et_le_sac()
        {
            const string oeil = "Qa=385&PO<2269,10";
            var f = new Faits();
            Assert.Equal(Answer.False, Dit(oeil, f));
            f.EnCours.Add(385);
            Assert.Equal(Answer.True, Dit(oeil, f));
            f.Sac[2269] = 10;
            Assert.Equal(Answer.False, Dit(oeil, f));
        }

        [Fact]
        public void Qo_se_lit_comme_une_position_dans_la_quete()
        {
            var f = new Faits();
            f.EnCours.Add(1237);
            Assert.Equal(Answer.False, Dit("Qs=1237&Qo>4096&Qo<4098", f));
            f.Faits_.Add(4096);
            Assert.Equal(Answer.True, Dit("Qs=1237&Qo>4096&Qo<4098", f));
            f.Faits_.Add(4098);
            Assert.Equal(Answer.False, Dit("Qs=1237&Qo>4096&Qo<4098", f));

            Assert.Equal(Answer.False, Dit("Qo=6211", f));
            f.Ouverts.Add(6211);
            Assert.Equal(Answer.True, Dit("Qo=6211", f));
        }

        [Fact]
        public void La_viande_demande_le_metier_et_l_arme_de_chasse()
        {
            const string viande = "Pj>41,9&CU>0";
            var f = new Faits();
            Assert.Equal(Answer.False, Dit(viande, f));
            f.Metiers[41] = 10;
            Assert.Equal(Answer.False, Dit(viande, f));
            f.ArmeDeChasse = true;
            Assert.Equal(Answer.True, Dit(viande, f));
            f.Metiers[41] = 9;
            Assert.Equal(Answer.False, Dit(viande, f));
        }

        [Fact]
        public void Mt_distingue_les_boss_des_autres_monstres()
        {
            Assert.Equal(Answer.True, Dit("Mt=1&Ms=0", new Faits { MonstreBoss = true }));
            Assert.Equal(Answer.False, Dit("Mt=1&Ms=0", new Faits { MonstreBoss = false }));
            Assert.Equal(Answer.True, Dit("Mt=0&Ms=0", new Faits { MonstreBoss = false }));
        }

        [Theory]
        [InlineData("Sc=947")]                  // un événement : pas sans lui
        [InlineData("HA=52|HS=3385")]           // les altérations
        [InlineData("Sv=946,5")]
        [InlineData("WE=229|WE=254")]
        [InlineData("POE6449")]                 // la coquille d'Ankama
        [InlineData("XX=1")]
        public void Ce_qui_n_est_pas_connu_ne_tombe_pas(string condition)
        {
            Assert.Equal(Answer.Unknown, Dit(condition, new Faits()));
            Assert.False(Criterion.Met(condition, c => ConditionsDuButin.Repondre(c, new Faits())));
        }

        [Fact]
        public void Le_serveur_est_classique_et_tout_le_monde_est_abonne()
        {
            Assert.Equal(Answer.True, Dit("(SC!5|ST!5)&PL>0&PL<65", new Faits { Niveau = 10 }));
            Assert.Equal(Answer.False, Dit("ST=2", new Faits()));
            Assert.Equal(Answer.True, Dit("PZ=1&Ms=0", new Faits()));
        }

        // ─── Le banc de tirage, sur tous les monstres ───────────────────────────

        /// <summary>
        /// Chaque ligne de chaque monstre, à chaque grade lu, est tirée au sort par le code du jeu : la fréquence
        /// doit tomber sur la chance attendue (base × prospection / 100 × 1,5, 100 % au plus). Sur 400 tirages, une ligne
        /// à 0,06 % n'a rien d'une courbe en cloche : on calcule la vraie probabilité du résultat (loi binomiale), écart
        /// en dessous d'une chance sur un milliard ; et le total de toutes les lignes doit tomber à 5 écarts-types, ce qui
        /// attraperait un biais sur les lignes rares. Déterministe : le hasard a une graine fixe.
        /// </summary>
        [Fact]
        public void Banc_de_tirage_sur_tous_les_monstres()
        {
            if (!File.Exists(Astresang.Launcher.Paths.WorldDb)) return;

            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var taux = Taux();
            var hasard = new Random(2024);
            const int tirages = 400;

            int monstres = 0, lignes = 0, sansCondition = 0, ouvertes = 0, fermees = 0, inconnues = 0, ecarts = 0;
            double totalAttendu = 0, totalVariance = 0, totalTombes = 0;
            var codesInconnus = new Dictionary<string, int>();
            var rapport = new StringBuilder();

            foreach (int monstre in TousLesMonstres())
            {
                monstres++;
                foreach (var (prospection, grade) in new[] { (100, 0), (250, 4) })
                {
                    foreach (var ligne in DatabaseManager.GetMonsterLoot(monstre, grade))
                    {
                        if (ligne.AlterationId > 0) continue;   // D1b-287 : une altération, pas un objet (SourcesAlterationsTests)
                        lignes++;
                        var reponse = Criterion.Evaluate(ligne.ReceiverCriterion, c =>
                        {
                            var r = ConditionsDuButin.Repondre(c, new Faits { Niveau = 100 });
                            if (r == Answer.Unknown)
                            {
                                codesInconnus.TryGetValue(c.Code, out int n);
                                codesInconnus[c.Code] = n + 1;
                            }
                            return r;
                        });
                        if (string.IsNullOrWhiteSpace(ligne.ReceiverCriterion)) sansCondition++;
                        else if (reponse == Answer.True) ouvertes++;
                        else if (reponse == Answer.False) fermees++;
                        else inconnues++;

                        double attendu = TirageButin.Chance(registre, ligne, taux, prospection);
                        Assert.InRange(attendu, 0, 100);
                        Assert.Equal(Math.Min(100, ligne.PercentDrop * (ligne.SansProspection ? 1 : prospection / 100.0) * 1.5), attendu, 6);

                        // Le code du jeu, sans la limite (elle coupe les doublons d'un combat, pas la chance d'une ligne).
                        var sansLimite = new[] { new MonsterDrop { ObjectId = ligne.ObjectId, PercentDrop = ligne.PercentDrop } };
                        var butin = new Dictionary<int, int>();
                        for (int i = 0; i < tirages; i++)
                            TirageButin.Tirer(sansLimite, _ => true, _ => attendu, () => hasard.NextDouble() * 100.0, butin);
                        butin.TryGetValue(ligne.ObjectId, out int tombes);

                        double p = attendu / 100.0;
                        totalAttendu += tirages * p;
                        totalVariance += tirages * p * (1 - p);
                        totalTombes += tombes;
                        if (ProbabiliteDuResultat(tirages, p, tombes) < 1e-9)
                        {
                            ecarts++;
                            rapport.AppendLine($"ÉCART monstre {monstre} objet {ligne.ObjectId} : {tombes}/{tirages}, attendu {attendu:0.###} %");
                        }
                    }
                }
            }

            string bilan = $"{monstres} monstres, {lignes} tirages de ligne (2 prospections) : {sansCondition} sans condition, " +
                           $"{ouvertes} ouvertes pour un niveau 100, {fermees} fermées, {inconnues} inconnues, {ecarts} écarts ; " +
                           $"total tombé {totalTombes:0} pour {totalAttendu:0} attendus. " +
                           $"Inconnues : {string.Join(", ", codesInconnus.OrderByDescending(k => k.Value).Take(12).Select(k => $"{k.Key} {k.Value}"))}";
            _sortie.WriteLine(bilan);
            string? ou = Environment.GetEnvironmentVariable("ASTRESANG_BANC_BUTIN");
            if (!string.IsNullOrEmpty(ou)) File.WriteAllText(ou, bilan + Environment.NewLine + rapport);

            Assert.True(monstres > 5000, $"{monstres} monstres seulement");
            Assert.True(ouvertes > 1000, "les lignes à condition doivent s'ouvrir");
            Assert.Equal(0, ecarts);
            Assert.InRange(totalTombes, totalAttendu - 5 * Math.Sqrt(totalVariance), totalAttendu + 5 * Math.Sqrt(totalVariance));
        }

        /// <summary>La probabilité d'un résultat au moins aussi éloigné, du côté où il est (loi binomiale exacte).</summary>
        private static double ProbabiliteDuResultat(int n, double p, int k)
        {
            if (p <= 0) return k == 0 ? 1 : 0;
            if (p >= 1) return k == n ? 1 : 0;
            if (p > 0.5) return ProbabiliteDuResultat(n, 1 - p, n - k);   // 0,1^400 ne tient pas dans un double
            double masse = Math.Pow(1 - p, n), dessous = 0, dessus = 0;
            for (int i = 0; i <= n; i++)
            {
                if (i <= k) dessous += masse;
                if (i >= k) dessus += masse;
                masse *= (n - i) / (i + 1.0) * p / (1 - p);
            }
            return Math.Min(dessous, dessus);
        }

        /// <summary>Le taux lu est celui du grade du monstre : le Cadeau Dofusien ne tombe qu'à partir du grade 3.</summary>
        [Fact]
        public void La_table_suit_le_grade_du_monstre()
        {
            if (!File.Exists(Astresang.Launcher.Paths.WorldDb)) return;

            Assert.DoesNotContain(DatabaseManager.GetMonsterLoot(2819, 0), l => l.PercentDrop >= 100 && l.ReceiverCriterion.StartsWith("PL>"));
            Assert.Contains(DatabaseManager.GetMonsterLoot(2819, 2), l => l.PercentDrop >= 100 && l.ReceiverCriterion.StartsWith("PL>"));
        }

        /// <summary>Une âme de boss ne tombe pas à chaque victoire.</summary>
        [Fact]
        public void Les_ames_ne_sont_pas_dans_le_butin()
        {
            if (!File.Exists(Astresang.Launcher.Paths.WorldDb)) return;

            // La Gelée Royale Bleue garde son âme (33701) dans son champ souls : une capture, pas un butin.
            Assert.DoesNotContain(DatabaseManager.GetMonsterLoot(58, 0), l => l.ObjectId == 33701);
        }

        /// <summary>Le corbac lâche enfin son équipement : les 4 pièces sont dans sa table, à 0,04 %, sans prospection.</summary>
        [Fact]
        public void Un_monstre_a_ses_equipements_dans_sa_table()
        {
            if (!File.Exists(Astresang.Launcher.Paths.WorldDb)) return;

            var table = DatabaseManager.GetMonsterLoot(281, 0);
            var corbalame = table.Single(l => l.ObjectId == 2544);
            Assert.True(corbalame.SansProspection);
            Assert.Equal(0.04, corbalame.PercentDrop, 4);
            Assert.Contains("PL>53", corbalame.ReceiverCriterion);

            // La peau de ce monstre : sans condition, à 34 %, avec prospection.
            var patte = table.Single(l => l.ObjectId == 2060);
            Assert.False(patte.SansProspection);
            Assert.Equal(34, patte.PercentDrop, 4);
            Assert.Equal("", patte.ReceiverCriterion);
        }

        private static IEnumerable<int> TousLesMonstres()
        {
            using var connexion = new Microsoft.Data.Sqlite.SqliteConnection(
                DatabaseManager.WorldConnectionString);
            connexion.Open();
            using var commande = connexion.CreateCommand();
            commande.CommandText = "SELECT Id FROM MonsterTemplates ORDER BY Id;";
            using var lecteur = commande.ExecuteReader();
            var ids = new List<int>();
            while (lecteur.Read()) ids.Add(lecteur.GetInt32(0));
            return ids;
        }
    }
}
