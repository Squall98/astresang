using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 (DV.214) : le critère SC (type du serveur) des conditions de quête. Les quêtes d'Osatopia
    /// (SC=5, serveur Temporis) sont refusées sur un serveur classique (0) ; sans type connu, le terme passe et
    /// il est signalé, comme avant.
    /// </summary>
    public class TypeDeServeurQuetesTests
    {
        private sealed class Faits : IQuestFacts
        {
            public int? Type { get; init; }
            public int Level => 50;
            public long MapId => 0;
            public bool Finished(int questId) => false;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
            public int? ServerType => Type;
        }

        [Fact]
        public void Une_quete_d_Osatopia_est_refusee_sur_un_serveur_classique()
        {
            var v = QuestCriterion.Judge("SC=5&ST=7", new Faits { Type = 0 });
            Assert.False(v.Met);
        }

        [Fact]
        public void Une_quete_d_Osatopia_passe_sur_un_serveur_Temporis()
        {
            Assert.True(QuestCriterion.Judge("SC=5", new Faits { Type = 5 }).Met);
        }

        [Fact]
        public void Sans_type_connu_le_terme_passe_et_il_est_signale()
        {
            var v = QuestCriterion.Judge("SC=5", new Faits());
            Assert.True(v.Met);
            Assert.False(v.FullyJudged);
        }

        [Fact]
        public void Le_journal_du_personnage_porte_le_type_du_serveur()
        {
            var log = new QuestLog(new QuestCatalogue(), () => 50, () => 0) { ServerTypeOf = () => 0 };
            Assert.False(QuestCriterion.Judge("SC=5", log).Met);
            Assert.True(QuestCriterion.Judge("SC!5", log).Met);
        }
    }
}
