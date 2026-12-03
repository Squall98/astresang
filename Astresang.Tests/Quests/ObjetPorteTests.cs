using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Astresang.Launcher;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-172 : le <c>PO</c> (objet porté) des conditions de quête, jugé seulement quand
    /// quelqu'un compte le sac ; sinon laissé passer et signalé, comme avant.
    /// </summary>
    public class ObjetPorteTests
    {
        private sealed class Perso : IQuestFacts
        {
            public Dictionary<int, long>? Sac { get; set; }
            public int Level => 200;
            public long MapId => 0;
            public bool Finished(int questId) => true;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => true;
            public long? HeldItems(int itemId) => Sac == null ? null : Sac.TryGetValue(itemId, out var n) ? n : 0;
            public int? Classe { get; set; }
            public int? Breed => Classe;
        }

        private static CriterionVerdict Juger(string condition, Dictionary<int, long>? sac)
            => QuestCriterion.Judge(condition, new Perso { Sac = sac });

        [Fact]
        public void Sac_inconnu_le_PO_passe_et_se_signale()
        {
            var v = Juger("PL>99&PO=19414", null);
            Assert.True(v.Met);
            Assert.Contains("PO=19414", v.Skipped);
        }

        [Fact]
        public void PO_egal_veut_l_objet()
        {
            Assert.False(Juger("PO=19414", new()).Met);
            var v = Juger("PO=19414", new() { [19414] = 1 });
            Assert.True(v.Met);
            Assert.True(v.FullyJudged);
        }

        [Fact]
        public void PO_different_veut_ne_pas_l_avoir()
        {
            Assert.True(Juger("Qf=582&PO!11277", new()).Met);
            Assert.False(Juger("Qf=582&PO!11277", new() { [11277] = 3 }).Met);
        }

        [Fact]
        public void PO_superieur_et_inferieur_comptent_la_quantite()
        {
            Assert.False(Juger("PO>11540,9", new() { [11540] = 9 }).Met);
            Assert.True(Juger("PO>11540,9", new() { [11540] = 10 }).Met);
            Assert.True(Juger("PO<21471,99", new() { [21471] = 98 }).Met);
            Assert.False(Juger("PO<21471,99", new() { [21471] = 99 }).Met);
        }

        [Fact]
        public void PG_juge_la_classe_seulement_si_on_la_connait()
        {
            const string c = "Qf=1958&PG=12&PZ=1&PL>8";
            var inconnue = QuestCriterion.Judge(c, new Perso());
            Assert.True(inconnue.Met);
            Assert.Contains("PG=12", inconnue.Skipped);
            Assert.True(QuestCriterion.Judge(c, new Perso { Classe = 12 }).Met);
            Assert.False(QuestCriterion.Judge(c, new Perso { Classe = 3 }).Met);
        }

        [Fact]
        public void La_faute_POE_reste_laissee_passer()
        {
            var v = Juger("PL>162&POE11563", new());
            Assert.True(v.Met);
            Assert.Contains("POE11563", v.Skipped);
        }

        [Fact]
        public void Le_journal_ne_juge_le_PO_que_si_on_lui_donne_le_sac()
        {
            var livre = new QuestCatalogue();
            if (!livre.Ready) return;
            var log = new QuestLog(livre, () => 200, () => 0);
            Assert.Null(log.HeldItems(19414));
            log.Items = id => id == 19414 ? 2 : 0;
            Assert.Equal(2, log.HeldItems(19414));
        }

        /// <summary>
        /// Ce que le réglage quetes.objet_verifie fermerait, compté sur le vrai catalogue : les quêtes
        /// qu'un personnage au sac vide prenait et ne prend plus (tout le reste de la condition vrai).
        /// </summary>
        [Fact]
        public void Ce_que_le_reglage_fermerait_est_compte()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var livre = new QuestCatalogue();
            Assert.True(livre.Ready);
            int fermees = 0, avecPO = 0;
            foreach (var q in livre.All())
            {
                if (!Regex.IsMatch(q.Criterion, @"PO[=!<>]\d")) continue;
                avecPO++;
                bool avant = Juger(q.Criterion, null).Met;
                bool apres = Juger(q.Criterion, new()).Met;
                if (avant && !apres) fermees++;
            }
            Assert.Equal(69, avecPO);
            // Mesuré le 23/11/2026 : voir developpement\D1b-172-quetes-pilote\QUESTIONS.md.
            Assert.Equal(FermeesMesurees, fermees);
        }

        internal const int FermeesMesurees = 36;
    }
}
