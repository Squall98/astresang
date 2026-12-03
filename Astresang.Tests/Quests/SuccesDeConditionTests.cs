using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 (lot 6) : le <c>OA</c> (succès obtenu) d'une condition de prise, jugé sur les succès du personnage
    /// quand le journal les connaît. Avant, il valait toujours faux : la quête 2051 (« ((Qa=2048&amp;Qo&gt;14641)|Qf=2048)
    /// &amp;OA=1679&amp;PO=19629 ») et sept autres ne se prenaient jamais.
    /// </summary>
    public class SuccesDeConditionTests
    {
        [Fact]
        public void Succes_inconnus_OA_reste_faux_comme_avant()
        {
            var livre = new QuestCatalogue();
            if (!livre.Ready) return;
            var log = new QuestLog(livre, () => 200, () => 0);
            Assert.False(log.AchievementDone(1679));
            Assert.False(QuestCriterion.Judge("OA=1679", log).Met);
        }

        [Fact]
        public void OA_juge_sur_les_succes_du_personnage()
        {
            var livre = new QuestCatalogue();
            if (!livre.Ready) return;
            var log = new QuestLog(livre, () => 200, () => 0);
            log.Achievements = id => id == 1679;
            Assert.True(QuestCriterion.Judge("OA=1679", log).Met);
            Assert.False(QuestCriterion.Judge("OA=1680", log).Met);
            Assert.True(QuestCriterion.Judge("OA!1680", log).Met);
        }

        [Fact]
        public void La_quete_2051_se_prend_une_fois_2048_avancee_le_succes_et_l_objet_tenus()
        {
            var livre = new QuestCatalogue();
            if (!livre.Ready || livre.Of(2051) == null || livre.Of(2048) == null) return;
            var log = new QuestLog(livre, () => 200, () => 0);
            log.Restore(2048, 2701, "14641", false);
            log.Items = id => id == 19629 ? 1 : 0;
            Assert.False(log.CanStart(2051, out _));          // le succès 1679 manque
            log.Achievements = id => id == 1679;
            Assert.True(log.CanStart(2051, out _));
        }
    }
}
