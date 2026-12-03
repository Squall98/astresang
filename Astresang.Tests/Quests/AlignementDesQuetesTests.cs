using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Ajouts.Alignements;
using QuestsServeur = Astresang.Server.Managers.Quests;
using Astresang.Server.Reglages;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-118 (lot J01, INV-047) : les conditions <c>Ps</c> (camp) et <c>Pa</c> (niveau
    /// d'alignement) des quêtes. Avant, elles étaient laissées passer : n'importe quel personnage
    /// prenait les avis de recherche de Bonta et de Brâkmar et les quêtes des ordres.
    /// Étape D1b-180 : le réglage juge l'alignement de la session par défaut.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class AlignementDesQuetesTests
    {
        /// <summary>Un personnage dont on donne le niveau et l'alignement (null : inconnu).</summary>
        private sealed class Perso : IQuestFacts
        {
            public int Level { get; init; } = 200;
            public long MapId => 0;
            public int? AlignmentSide { get; init; }
            public int? AlignmentLevel { get; init; }
            public bool Finished(int questId) => false;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
        }

        private static ServiceReglages ReglagesDeDepart()
            => new(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);

        /// <summary>Un journal branché sur le réglage, comme celui d'un personnage qui se connecte.</summary>
        private static QuestLog JournalDuServeur(QuestCatalogue livre, SessionState? session = null)
        {
            var journal = new QuestLog(livre, () => 200, () => 0);
            ServiceAlignement.Lier(journal, session ?? new SessionState());
            return journal;
        }

        // Conditions recopiées du catalogue officiel (quests_3.6.10.10.json).
        private const string AvisMilice10 = "(Ps=1|Ps=2)&Pa>9";            // avis 1682, 1683
        private const string NeutreSeulement = "PL>59&Ps!1&Ps!2";
        private const string OrdreBontaNiveau12 = "Ps=1&Pa=12&PL>49";

        [Fact]
        public void Alignement_inconnu_laisse_passer_et_le_dit_comme_avant()
        {
            Assert.True(QuestCriterion.IsAlignment("Ps"));
            Assert.True(QuestCriterion.IsAlignment("Pa"));
            Assert.True(QuestCriterion.IsAlignment("Pr"));

            var v = QuestCriterion.Judge(AvisMilice10, new Perso());
            Assert.True(v.Met);
            Assert.Contains("Ps=1", v.Skipped);
            Assert.Contains("Pa>9", v.Skipped);
        }

        [Fact]
        public void Un_neutre_est_refuse_aux_avis_des_milices_et_pris_a_la_quete_des_neutres()
        {
            var neutre = new Perso { Level = 60, AlignmentSide = 0, AlignmentLevel = 0 };
            var avis = QuestCriterion.Judge(AvisMilice10, neutre);
            Assert.False(avis.Met);
            Assert.True(avis.FullyJudged);

            Assert.True(QuestCriterion.Judge(NeutreSeulement, neutre).Met);
            Assert.False(QuestCriterion.Judge(NeutreSeulement, new Perso { Level = 60, AlignmentSide = 2, AlignmentLevel = 0 }).Met);
        }

        [Theory]
        [InlineData(2, 10, true)]   // Brâkmar niveau 10 : Pa>9
        [InlineData(1, 10, true)]   // Bonta aussi : les deux milices donnent les mêmes avis
        [InlineData(2, 9, false)]   // un niveau trop bas
        [InlineData(0, 50, false)]  // neutre, quel que soit le niveau
        [InlineData(3, 50, false)]  // mercenaire
        public void L_avis_suit_le_camp_et_le_niveau(int camp, int niveau, bool pris)
        {
            var v = QuestCriterion.Judge(AvisMilice10, new Perso { AlignmentSide = camp, AlignmentLevel = niveau });
            Assert.Equal(pris, v.Met);
        }

        [Fact]
        public void Pa_egal_est_le_niveau_exact_des_quetes_d_ordre()
        {
            Assert.True(QuestCriterion.Judge(OrdreBontaNiveau12, new Perso { AlignmentSide = 1, AlignmentLevel = 12 }).Met);
            Assert.False(QuestCriterion.Judge(OrdreBontaNiveau12, new Perso { AlignmentSide = 1, AlignmentLevel = 13 }).Met);
            Assert.False(QuestCriterion.Judge(OrdreBontaNiveau12, new Perso { AlignmentSide = 2, AlignmentLevel = 12 }).Met);
        }

        [Fact]
        public void Le_journal_des_quetes_refuse_le_vrai_avis_de_Brakmar_a_un_neutre()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var livre = new QuestCatalogue();
            var quete = livre.Of(1683);
            Assert.NotNull(quete);
            Assert.Contains("Ps=", quete!.Criterion);

            (int, int)? alignement = (0, 0);
            var log = new QuestLog(livre, () => 200, () => 0) { Alignment = () => alignement };
            Assert.False(log.CanStart(1683, out var v));
            Assert.True(v.FullyJudged);
            Assert.Null(log.Start(1683));

            alignement = (2, 10);
            Assert.True(log.CanStart(1683, out _));
            Assert.NotNull(log.Start(1683));
        }

        [Fact]
        public void Les_succes_voient_aussi_l_alignement_du_journal()
        {
            var faits = new Perso { AlignmentSide = 2, AlignmentLevel = 10 };
            var enveloppe = new QuestsServeur.FaitsSansQuetesDAvant(faits, new HashSet<int>(), null);
            Assert.Equal(2, enveloppe.AlignmentSide);
            Assert.Equal(10, enveloppe.AlignmentLevel);
        }

        [Fact]
        public void Allume_le_serveur_lit_chaque_session_et_eteint_il_ignore_les_criteres()
        {
            try
            {
                var s = ReglagesDeDepart();
                ReglagesServeur.Remplacer(s);
                var session = new SessionState();
                var livre = new QuestCatalogue();
                var joueur = JournalDuServeur(livre, session);
                var autre = JournalDuServeur(livre);
                Assert.Equal(0, joueur.AlignmentSide);
                session.Alignement = new EtatAlignement(2, Niveau: 10, Rang: 18);
                Assert.Equal(2, joueur.AlignmentSide);
                Assert.Equal(10, joueur.AlignmentLevel);
                Assert.Equal(18, joueur.AlignmentRank);
                Assert.Equal(0, autre.AlignmentSide);

                s.Changer(QuestsServeur.ReglageAlignement, "false", "test");
                Assert.Null(joueur.AlignmentSide);
                Assert.Null(joueur.AlignmentLevel);
                Assert.Null(joueur.AlignmentRank);
            }
            finally
            {
                ReglagesServeur.Remplacer(null);
            }
        }

        [Fact]
        public void Le_reglage_est_allume_par_defaut()
        {
            Assert.Equal("true", ReglagesDeDepart().Valeur(QuestsServeur.ReglageAlignement));
        }

        [Fact]
        public void Par_defaut_l_avis_de_Brakmar_est_refuse_et_eteint_il_est_donne_comme_avant()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            try
            {
                ReglagesServeur.Remplacer(null);
                var livre = new QuestCatalogue();
                var log = JournalDuServeur(livre);
                Assert.False(log.CanStart(1683, out var refuse));
                Assert.True(refuse.FullyJudged);
                Assert.Null(log.Start(1683));

                var s = ReglagesDeDepart();
                s.Changer(QuestsServeur.ReglageAlignement, "false", "test");
                ReglagesServeur.Remplacer(s);
                Assert.True(log.CanStart(1683, out var donne));
                Assert.Contains("Ps=1", donne.Skipped);
                Assert.Contains("Pa>9", donne.Skipped);
                Assert.NotNull(log.Start(1683));
            }
            finally
            {
                ReglagesServeur.Remplacer(null);
            }
        }

        [Fact]
        public void Eteint_chaque_quete_du_catalogue_est_jugee_comme_sans_alignement()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            try
            {
                var s = ReglagesDeDepart();
                s.Changer(QuestsServeur.ReglageAlignement, "false", "test");
                ReglagesServeur.Remplacer(s);
                var livre = new QuestCatalogue();
                var serveur = JournalDuServeur(livre);
                var sansAlignement = new QuestLog(livre, () => 200, () => 0);   // le journal d'avant V263
                int vues = 0;
                foreach (var quete in livre.All())
                {
                    bool attendu = sansAlignement.CanStart(quete.Id, out var a);
                    Assert.Equal(attendu, serveur.CanStart(quete.Id, out var v));
                    Assert.Equal(a.Skipped, v.Skipped);
                    vues++;
                }
                Assert.True(vues > 0);
            }
            finally
            {
                ReglagesServeur.Remplacer(null);
            }
        }
    }
}
