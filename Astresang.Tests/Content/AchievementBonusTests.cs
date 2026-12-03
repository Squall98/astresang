using System.IO;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Achievements;
using Xunit;

namespace Astresang.Tests.Content
{
    /// <summary>
    /// Étape D1b-78 : le bonus d'XP que la fenêtre Succès ajoute, et que le serveur doit payer aussi.
    /// </summary>
    /// <remarks>
    /// D1b-40 avait vu « Le repos du dragon » afficher 315 000 XP au niveau 50 et le serveur en
    /// donner 300 000. La source : le message <c>hox</c> de l'entrée en jeu, rejoué depuis la capture
    /// officielle (<c>{1: 105, 2: 105, 4: 100}</c>), que le client lit dans <c>ees.wtx</c> comme
    /// « bonus = f2 − 100 » et « part = f4 ». Ces tests verrouillent la lecture et le paiement.
    /// </remarks>
    [Collection(EntreeEnJeu.Nom)]
    public class AchievementBonusTests
    {
        /// <summary>Le hox de la capture : f1 = 105, f2 = 105, f4 = 100.</summary>
        private static readonly byte[] HoxCapture = { 0x08, 0x69, 0x10, 0x69, 0x20, 0x64 };

        private static Achievement Of(int level, params AchievementReward[] rewards)
            => new Achievement { Id = 1, Level = level, Rewards = rewards };

        [Fact]
        public void Le_hox_de_la_capture_donne_5_pour_cent_de_bonus_et_toute_la_part()
        {
            Assert.Equal((5, 100), Achievements.ExperienceModifierOf(HoxCapture));
        }

        [Fact]
        public void Un_hox_a_100_ne_donne_aucun_bonus_et_un_champ_absent_vaut_zero()
        {
            // f2 = 100, f4 = 100 : plus de bonus.
            Assert.Equal((0, 100), Achievements.ExperienceModifierOf(new byte[] { 0x10, 0x64, 0x20, 0x64 }));
            // Rien du tout : comme le client, f2 absent fait −100 et f4 absent 0.
            Assert.Equal((-100, 0), Achievements.ExperienceModifierOf(System.Array.Empty<byte>()));
        }

        [Fact]
        public void Le_bonus_s_applique_a_l_xp_comme_dans_lg_nza_et_pas_aux_kamas()
        {
            var a = Of(10, new AchievementReward { ExperienceRatio = 1 }, new AchievementReward { KamasRatio = 1 });

            // Base(10) = 7 200. × 1.05f en flottants comme le client : 7 559 (7 559,9995 tronqué).
            var (xp, kamas) = Achievements.Amounts(a, a.Rewards, 10, bonusPercent: 5, sharePercent: 100);
            Assert.Equal(7_559, xp);
            Assert.Equal(280, kamas);

            // La part : moitié, rien, et bornée à 100 %.
            Assert.Equal(3_600, Achievements.Amounts(a, a.Rewards, 10, 0, 50).Experience);
            Assert.Equal(0, Achievements.Amounts(a, a.Rewards, 10, 5, 0).Experience);
            Assert.Equal(7_200, Achievements.Amounts(a, a.Rewards, 10, 0, 150).Experience);
        }

        [Fact]
        public void Le_repos_du_dragon_au_niveau_50_paie_ce_que_la_fenetre_affiche()
        {
            if (!File.Exists(Paths.AchievementsJson) || !File.Exists(Paths.QuestsJson)) return;

            var badge = new AchievementCatalogue().Of(568);
            Assert.NotNull(badge);

            // Capture d'écran de D1b-40 : 315 000 XP et 10 440 kamas affichés au niveau 50.
            var avecBonus = Achievements.Amounts(badge!, badge!.Rewards, 50, 5, 100);
            Assert.Equal((315_000L, 10_440L), avecBonus);

            // Ce que le serveur donnait avant (sans le bonus) : 300 000.
            Assert.Equal(300_000L, Achievements.Amounts(badge, badge.Rewards, 50).Experience);
        }

        [Fact]
        public void Le_serveur_lit_le_bonus_dans_le_hox_qu_il_envoie_a_l_entree_en_jeu()
        {
            string manifest = Paths.ContentFile(WorldEntryContent.AuthoredFile);
            if (!File.Exists(manifest)) return;

            WorldEntryContent.Load(manifest);
            Assert.True(WorldEntryContent.Ready);

            // Le fichier rejoue le hox officiel : +5 %, toute la part. S'il change, ce test dit de
            // quoi : la valeur affichée et la valeur payée bougent ensemble.
            Assert.Equal((5, 100), Achievements.ExperienceModifier());
        }
    }

    /// <summary>
    /// Les classes de tests qui chargent <c>content/world/entry.json</c> dans <see cref="WorldEntryContent"/>
    /// (état partagé) passent l'une après l'autre.
    /// </summary>
    [CollectionDefinition(Nom)]
    public sealed class EntreeEnJeu
    {
        public const string Nom = "Entrée en jeu (WorldEntryContent)";
    }
}
