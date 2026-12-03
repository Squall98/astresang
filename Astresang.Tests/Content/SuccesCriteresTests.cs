using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.World.Achievements;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.Content
{
    /// <summary>
    /// Étape D1b-135 : un cas par type de critère des succès, qui le donne et qui ne doit pas le donner,
    /// puis un succès réel de chaque grande famille, pris dans le catalogue du client.
    /// </summary>
    public class SuccesCriteresTests
    {
        /// <summary>Un personnage qui a fait exactement ce que dit le test.</summary>
        internal sealed class Joueur : IAchievementFacts
        {
            public int Level { get; set; } = 1;
            public long MapId { get; set; }
            public HashSet<int> Finies { get; } = new();
            public HashSet<int> EnCours { get; } = new();
            public HashSet<int> Objectifs { get; } = new();
            public Dictionary<(string, int), long> Compteurs { get; } = new();
            public Dictionary<int, long> Sac { get; } = new();
            public Dictionary<int, int> Metiers { get; } = new();
            public HashSet<int> AutreDuCompte { get; } = new();
            public int? AlignmentSide { get; set; }
            public int? AlignmentLevel { get; set; }
            public int? AlignmentRank { get; set; }
            public int ServerType { get; set; }

            public bool Finished(int questId) => Finies.Contains(questId);
            public bool Active(int questId) => EnCours.Contains(questId);
            public bool ObjectiveDone(int objectiveId) => Objectifs.Contains(objectiveId);
            public long Count(string counter, int id) => Compteurs.TryGetValue((counter, id), out long n) ? n : 0;
            public long ItemCount(int itemId) => Sac.TryGetValue(itemId, out long n) ? n : 0;
            public IEnumerable<(int Job, int Level)> Jobs => Metiers.Select(m => (m.Key, m.Value));
            public int FinishedQuests => Finies.Count;
            public bool EarnedByAnotherOfTheAccount(int achievementId) => AutreDuCompte.Contains(achievementId);
        }

        private sealed class Monde
        {
            public Joueur J { get; } = new();
            public HashSet<int> Succes { get; } = new();
            public int Points { get; set; }

            public Answer Juger(string critere)
                => AchievementCriterion.Judge(critere, new AchievementCriterion.Who(J, Succes.Contains, () => Points, new[] { 19718 }));
        }

        /// <summary>Type, critère, ce qui le remplit, ce qui en est tout près et ne doit pas le remplir.</summary>
        private static readonly (string Type, string Critere, Action<Monde> Oui, Action<Monde> Non)[] Cas =
        {
            ("PL", "PL>29", m => m.J.Level = 30, m => m.J.Level = 29),
            ("Qf", "(Qf=2502)", m => m.J.Finies.Add(2502), m => m.J.EnCours.Add(2502)),
            ("Qc", "Qc=715", m => m.J.Finies.Add(715), m => m.J.Finies.Add(716)),
            ("Qa", "Qa=890", m => m.J.EnCours.Add(890), m => m.J.Finies.Add(890)),
            ("Qo", "(Qo>5285)", m => m.J.Objectifs.Add(5285), m => m.J.Objectifs.Add(5286)),
            ("Pm", "Pm=214698244", m => m.J.MapId = 214698244, m => m.J.MapId = 214698243),
            ("OA", "(OA=8518)", m => m.Succes.Add(8518), m => m.Succes.Add(8519)),
            ("Oa", "(Oa>1336)", m => m.Points = 1337, m => m.Points = 1336),
            ("Ob", "Ob!37", m => m.J.AutreDuCompte.Add(38), m => m.J.AutreDuCompte.Add(37)),
            ("Ps", "Ps=1", m => m.J.AlignmentSide = 1, m => m.J.AlignmentSide = 2),
            ("Pa", "(Pa>9)", m => m.J.AlignmentLevel = 10, m => m.J.AlignmentLevel = 9),
            ("SC", "SC=5", m => m.J.ServerType = 5, m => m.J.ServerType = 0),
            ("QQ", "(QQ>1)", m => { m.J.Finies.Add(1); m.J.Finies.Add(2); }, m => m.J.Finies.Add(1)),
            ("QF", "(QF>1200,1)", m => m.J.Compteurs[("QF", 1200)] = 2, m => m.J.Finies.Add(1200)),
            ("PO", "(PO>13345,99)", m => m.J.Sac[13345] = 100, m => m.J.Sac[13345] = 99),
            ("PO", "(PO=20735)", m => m.J.Sac[20735] = 1, m => m.J.Sac[20736] = 1),
            ("PO", "PO!10207", m => m.J.Sac[10208] = 1, m => m.J.Sac[10207] = 1),
            ("PJ", "PJ>a,9", m => m.J.Metiers[28] = 10, m => m.J.Metiers[28] = 9),
            ("PJ", "PJ>28,49", m => m.J.Metiers[28] = 50, m => m.J.Metiers[27] = 50),
            ("METIERS", "METIERS>199,1", m => { m.J.Metiers[2] = 200; m.J.Metiers[28] = 200; }, m => { m.J.Metiers[2] = 200; m.J.Metiers[28] = 199; }),
            ("EM", "(EM>147,0,d)", m => m.J.Compteurs[("EMd", 147)] = 1, m => m.J.Compteurs[("EM", 147)] = 9),
            ("EM", "EM>5684,0", m => m.J.Compteurs[("EM", 5684)] = 1, m => m.J.Compteurs[("EM", 5683)] = 1),
            ("Ef", "(Ef>168,4)", m => m.J.Compteurs[("Ef", 168)] = 5, m => m.J.Compteurs[("Ef", 168)] = 4),
            ("EH", "(EH>250,0)", m => m.J.Compteurs[("EH", 250)] = 1, m => m.J.Compteurs[("EH", 251)] = 1),
            ("EA", "(EA>9)", m => m.J.Compteurs[("EA", 0)] = 10, m => m.J.Compteurs[("Ea", 0)] = 10),
            ("Ea", "(Ea>9)", m => m.J.Compteurs[("Ea", 0)] = 10, m => m.J.Compteurs[("EA", 0)] = 10),
            ("ES", "(ES>320,0)", m => m.J.Compteurs[("ES", 320)] = 1, m => m.J.Compteurs[("ES", 321)] = 1),
            ("EC", "(EC>0,99)", m => m.J.Compteurs[("EC", 0)] = 100, m => m.J.Compteurs[("EC", 0)] = 99),
            ("EC", "(EC>13007,4)", m => m.J.Compteurs[("EC", 13007)] = 5, m => m.J.Compteurs[("EC", 0)] = 500),
            ("Eu", "(Eu>0,99)", m => m.J.Compteurs[("Eu", 0)] = 100, m => m.J.Compteurs[("EC", 0)] = 100),
            ("Et", "Et>4,999", m => { m.J.Compteurs[("Et", 4)] = 400; m.J.Compteurs[("Et", 10)] = 600; }, m => m.J.Compteurs[("Et", 3)] = 1000),
            ("Ez", "Ez>8,99", m => m.J.Compteurs[("Ez", 9)] = 100, m => m.J.Compteurs[("Et", 9)] = 100),
            ("HD", "HD>19718,0", m => m.J.Compteurs[("HD", 19718)] = 1, m => m.J.Compteurs[("HD", 19719)] = 1),
            ("BRISE", "BRISE>1728,0", m => m.J.Compteurs[("BRISE", 1728)] = 1, m => m.J.Compteurs[("BRISE", 6718)] = 1),
            ("EI", "(EI>27734,499)", m => m.J.Compteurs[("EI", 27734)] = 500, m => m.J.Compteurs[("EI", 27734)] = 499),
            // Étape D1b-310 : objectifs BI du client remplacés (PNJ parlé, carte vue) et hall de sa guilde.
            ("PARLER", "(PARLER>6309,0|PARLER>6401,0)", m => m.J.Compteurs[("PARLER", 6401)] = 1, m => m.J.Compteurs[("PARLER", 6310)] = 1),
            ("CARTE", "(CARTE>85983744,0)", m => m.J.Compteurs[("CARTE", 85983744)] = 1, m => m.J.Compteurs[("CARTE", 85983745)] = 1),
            // Étape D1b-313 : recrue des Justiciers entraînée (objectifs BI du succès 1030).
            ("RECRUE", "(RECRUE>3593,0)", m => m.J.Compteurs[("RECRUE", 3593)] = 1, m => m.J.Compteurs[("RECRUE", 3594)] = 1),
            ("HP", "HP=1,1&(Pm=217057540|Pm=214698244)", m => { m.J.Compteurs[("HP", 1)] = 1; m.J.MapId = 217057540; },
                m => m.J.MapId = 217057540),
            // Étape D1b-297 : les systèmes ajoutés à la V1.
            ("Pr", "(Pr=6|Pr=11|Pr=17)", m => m.J.AlignmentRank = 11, m => m.J.AlignmentRank = 10),
            ("EB", "(EB>38,0)", m => m.J.Compteurs[("EB", 38)] = 1, m => m.J.Compteurs[("EB", 0)] = 50),
            ("EB", "(EB>0,9)", m => m.J.Compteurs[("EB", 0)] = 10, m => m.J.Compteurs[("EB", 0)] = 9),
            ("NC", "NC>1,4", m => m.J.Compteurs[("NC", 1)] = 5, m => m.J.Compteurs[("NC", 2)] = 5),
            ("NT", "NT>99", m => m.J.Compteurs[("NT", 0)] = 100, m => m.J.Compteurs[("NT", 0)] = 99),
            ("lB", "lB=16|lB=17|lB=47", m => m.J.Compteurs[("lB", 17)] = 1, m => m.J.Compteurs[("lB", 10)] = 1),
            ("EJ", "EJ>9016,0", m => m.J.Compteurs[("EJ", 9016)] = 1, m => m.J.Compteurs[("EJ", 9017)] = 1),
            ("ET", "ET>4,999", m => { m.J.Compteurs[("ET", 4)] = 500; m.J.Compteurs[("ET", 9)] = 500; }, m => m.J.Compteurs[("ET", 3)] = 1000),
            ("EY", "EY>1,499", m => m.J.Compteurs[("EY", 2)] = 500, m => m.J.Compteurs[("ET", 2)] = 500),
            ("EW", "EW>8,499", m => m.J.Compteurs[("EW", 10)] = 500, m => m.J.Compteurs[("EW", 7)] = 500),
            ("EZ", "EZ>4,499", m => m.J.Compteurs[("EZ", 4)] = 500, m => m.J.Compteurs[("EZ", 4)] = 499),
        };

        public static IEnumerable<object[]> ChaqueCas() => Enumerable.Range(0, Cas.Length).Select(i => new object[] { i, Cas[i].Type, Cas[i].Critere });

        [Theory]
        [MemberData(nameof(ChaqueCas))]
        public void Chaque_type_donne_et_refuse(int rang, string type, string critere)
        {
            Assert.Equal(type, Cas[rang].Type);

            var oui = new Monde();
            Cas[rang].Oui(oui);
            Assert.Equal(Answer.True, oui.Juger(critere));

            var non = new Monde();
            Cas[rang].Non(non);
            Assert.Equal(Answer.False, non.Juger(critere));
        }

        [Fact]
        public void Aucun_type_juge_sans_son_cas()
        {
            var testes = Cas.Select(c => c.Type).ToHashSet();
            Assert.Empty(AchievementCriterion.Judged.Where(t => !testes.Contains(t)));
        }

        [Theory]
        [InlineData("BI=1")]            // serveur seulement dans le client
        [InlineData("Sc=4012")]         // événement du serveur, aucun ne tourne
        [InlineData("ST!7")]            // saison
        [InlineData("HD>33001,0")]      // « capturer » : un certificat acheté ne le prouve pas
        [InlineData("Kv>0,EVENT")]
        [InlineData("EM>147,0,x")]      // un troisième argument jamais vu
        [InlineData("POE14271")]
        [InlineData("(PL>1")]
        [InlineData("PL>1)")]
        public void Ce_qui_n_est_pas_prouve_reste_inconnu(string critere)
        {
            var m = new Monde();
            m.J.Level = 200;
            Assert.Equal(Answer.Unknown, m.Juger(critere));
        }

        /// <summary>D1b-313 : « capturer » une monture sauvage, prouvé par le compteur de la capture, jamais par l'objet détenu.</summary>
        [Fact]
        public void Capturer_une_monture_se_prouve_par_la_capture()
        {
            var capture = new Monde();
            capture.J.Compteurs[("HD", 33001)] = 1;
            Assert.Equal(Answer.True, capture.Juger("HD>33001,0"));

            var detenue = new Monde();
            detenue.J.Sac[33001] = 1;
            Assert.Equal(Answer.Unknown, detenue.Juger("HD>33001,0"));
        }

        [Fact]
        public void Un_inconnu_ne_decide_jamais_seul()
        {
            var m = new Monde();
            Assert.Equal(Answer.Unknown, m.Juger("Qf=1|XX=1"));          // rien de vrai : refusé
            Assert.Equal(Answer.Unknown, m.Juger("PL>0&XX=1"));
            Assert.Equal(Answer.False, m.Juger("PL>5&XX=1"));
            Assert.Equal(Answer.True, m.Juger("(SC=0|(SC=5&ST!7)|SC=4)")); // classique : la saison ne compte pas
            m.J.ServerType = 5;
            Assert.Equal(Answer.Unknown, m.Juger("(SC=0|(SC=5&ST!7)|SC=4)"));
        }

        [Fact]
        public void La_recompense_par_compte_se_repaie_sur_un_serveur_epique()
        {
            var m = new Monde();
            m.J.AutreDuCompte.Add(37);
            Assert.Equal(Answer.False, m.Juger("Ob!37"));
            Assert.Equal(Answer.True, m.Juger("Ob=37"));
            m.J.ServerType = 4;
            Assert.Equal(Answer.True, m.Juger("Ob!37"));
        }

        // ─── Le catalogue réel ────────────────────────────────────────────────

        private static readonly Lazy<AchievementCatalogue> Livre = new(() => new AchievementCatalogue());

        [Fact]
        public void Le_complement_est_lu_avec_le_catalogue()
        {
            Assert.True(File.Exists(Paths.Resolve(AchievementSupplement.FileName)), "succes_supplements.json manque");
            var livre = Livre.Value;
            Assert.True(livre.Supplement.ObjectiveCount >= 298);
            Assert.Equal("SC=5", livre.Of(3036)!.Visibility);
            Assert.Equal("", livre.Of(3)!.Visibility);

            // Le client n'a pas 322 objectifs ; ceux qu'on ne sait pas restent sans critère, jamais oubliés.
            // D1b-310 : 21 (objectifs 910 « Cryptes » ES>7,0 et 2783 « Darwin Chester » reçus).
            Assert.Equal(21, livre.Every.SelectMany(a => a.Objectives).Count(o => o.Criterion.Length == 0));
        }

        /// <summary>Un succès du client par grande famille : rien avant, lui après, rien de plus en refaisant.</summary>
        public static IEnumerable<object[]> Familles() => new[]
        {
            new object[] { "niveau", 3 }, new object[] { "exploration", 415 }, new object[] { "donjon", 37 },
            new object[] { "défi de donjon", 431 }, new object[] { "monstre et défi", 139 }, new object[] { "métier", 14 },
            new object[] { "atelier", 121 }, new object[] { "défis", 117 }, new object[] { "quêtes", 813 },
            new object[] { "concasseur", 769 }, new object[] { "points", 862 }, new object[] { "tutoriel", 8518 },
        };

        [Theory]
        [MemberData(nameof(Familles))]
        public void Un_succes_de_chaque_famille(string famille, int succes)
        {
            var livre = Livre.Value;
            var vide = new Joueur();
            var avant = new AchievementLog(livre, vide);
            Assert.False(avant.Holds(succes), $"{famille} : donné à qui n'a rien fait");

            var j = new Joueur();
            var log = new AchievementLog(livre, j);
            switch (succes)
            {
                case 3: j.Level = 10; break;
                case 415: j.Compteurs[("ES", int.Parse(Objectif(succes).Substring(3).Split(',')[0]))] = 1; break;
                case 37: j.Level = 30; j.Compteurs[("EMd", 147)] = 1; break;
                case 431: j.Level = 50; j.Compteurs[("EH", 250)] = 1; break;
                case 139: j.Level = 200; j.Compteurs[("Ef", 168)] = 5; break;
                case 14: j.Metiers[28] = 10; break;
                case 121: j.Compteurs[("EC", 0)] = 100; break;
                case 117: j.Compteurs[("EA", 0)] = 10; break;
                case 813: for (int q = 1; q <= 10; q++) j.Finies.Add(q); break;
                case 769: j.Compteurs[("Eu", 0)] = 100; break;
                case 862:
                    int points = 0;
                    foreach (var a in livre.Every.OrderByDescending(a => a.Points))
                    {
                        if (a.Id == succes) continue;
                        log.Restore(a.Id, claimed: true);
                        if ((points += a.Points) > 1336) break;
                    }
                    break;
                case 8518: j.Finies.Add(2545); j.Finies.Add(2511); break;
            }

            Assert.Contains(succes, log.Sweep());
            Assert.DoesNotContain(succes, log.Sweep());

            string Objectif(int id) => livre.Of(id)!.Objectives[0].Criterion;
        }

        [Fact]
        public void Vaincre_le_boss_hors_de_son_donjon_ou_trop_bas_ne_donne_rien()
        {
            var dehors = new Joueur { Level = 30 };
            dehors.Compteurs[("EM", 147)] = 1;
            Assert.False(new AchievementLog(Livre.Value, dehors).Holds(37));

            var tropBas = new Joueur { Level = 29 };
            tropBas.Compteurs[("EMd", 147)] = 1;
            Assert.False(new AchievementLog(Livre.Value, tropBas).Holds(37));
        }

        [Fact]
        public void Un_succes_que_le_serveur_ne_montre_pas_ne_se_gagne_pas()
        {
            var j = new Joueur { Level = 200 };
            var log = new AchievementLog(Livre.Value, j);
            Assert.False(log.Holds(3036));      // « Niveau 10 » de Temporis
            Assert.True(log.Holds(3));          // « Débutant », le même niveau, sur tous les serveurs

            j.ServerType = 5;
            Assert.True(new AchievementLog(Livre.Value, j).Holds(3036));
        }

        [Fact]
        public void Le_niveau_seul_reveille_ses_succes_sans_balayer_le_reste()
        {
            var j = new Joueur { Level = 20 };
            var gagnes = new AchievementLog(Livre.Value, j).Wake(new[] { new AchievementSignal("PL") });
            Assert.Contains(3, gagnes);
            Assert.Contains(4, gagnes);
            Assert.DoesNotContain(5, gagnes);   // niveau 40
        }

        [Fact]
        public void Un_evenement_ne_reveille_que_les_siens()
        {
            var livre = Livre.Value;
            Assert.Contains(415, livre.WaitingOn(new AchievementSignal("ES")));
            Assert.Contains(37, livre.WaitingOn(new AchievementSignal("EM", 147)));
            Assert.DoesNotContain(37, livre.WaitingOn(new AchievementSignal("EM", 148)));
        }

        [Fact]
        public void La_cascade_ne_s_arrete_pas_au_seizieme()
        {
            // Finir toutes les quêtes et tous les compteurs ne doit rien laisser derrière : un second passage est vide.
            var livre = Livre.Value;
            var j = new Joueur { Level = 200 };
            foreach (var signal in livre.Every.SelectMany(a => a.Objectives).SelectMany(o => AchievementCriterion.WakesOn(o.Criterion)))
            {
                if (signal.Id == AchievementCriterion.Whatever) continue;
                j.Finies.Add(signal.Id);
                j.Compteurs[(signal.Code, signal.Id)] = 100_000;
                if (signal.Code == "EM") j.Compteurs[("EMd", signal.Id)] = 100_000;
            }

            var log = new AchievementLog(livre, j);
            Assert.True(log.Sweep().Count > 1000);
            Assert.Empty(log.Sweep());
        }

        [Fact]
        public void Retirer_un_gain_non_enregistre_rend_ses_points()
        {
            var log = new AchievementLog(Livre.Value, new Joueur { Level = 10 });
            Assert.True(log.Check(3).Earned);
            int points = log.Points;
            log.Forget(3);
            Assert.False(log.Has(3));
            Assert.Equal(points - Livre.Value.Of(3)!.Points, log.Points);
            Assert.True(log.Check(3).Earned);
        }
    }
}
