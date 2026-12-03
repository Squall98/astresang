using System;

namespace Astresang.World.Quests
{
    /// <summary>
    /// The experience and kamas a quest step pays, as the 3.6.10.11 client works them out to show
    /// them in the quest window (étape D1a-44). Read off GameAssembly.dll with REA: the experience
    /// is <c>lg.nza</c>, the kamas <c>lg.nzd</c>, called from <c>QuestsUI.UpdateRewards</c>
    /// (decompiled in the notes of étape D1a-44). The float steps are kept as the client has them, so
    /// that the number paid is the number the player was shown.
    /// </summary>
    public static class QuestRewardFormula
    {
        /// <summary>Above the step's level the reward mixes 30 % of the step's and 70 % of the player's.</summary>
        private const float OptimalShare = 0.3f, PlayerShare = 0.7f;

        /// <summary>Experience for one reward.</summary>
        /// <param name="playerLevel">The character's level; counted up to 200.</param>
        /// <param name="optimalLevel">The step's level.</param>
        /// <param name="ratio">The reward's experienceRatio.</param>
        /// <param name="duration">The step's duration.</param>
        /// <param name="bonusPercent">The character's experience bonus, in % (0 without one).</param>
        /// <param name="sharePercent">The share kept by the character, in % (100 = all of it).</param>
        public static long Experience(int playerLevel, int optimalLevel, double ratio, double duration,
                                      int bonusPercent = 0, int sharePercent = 100)
        {
            float bonus = bonusPercent / 100f + 1f;
            int level = playerLevel < 201 ? playerLevel : 200;
            int total;
            if (optimalLevel < level)
            {
                int capped = (int)(optimalLevel * 1.5f);
                if (level < capped) capped = level;
                float atOptimal = (long)(Base(optimalLevel) * duration * ratio) * OptimalShare;
                float atPlayer = (long)(Base(capped) * duration * ratio) * PlayerShare;
                total = (int)((float)((int)(long)atOptimal + (int)(long)atPlayer) * bonus);
            }
            else
            {
                total = (int)((float)(long)(Base(level) * duration * ratio) * bonus);
            }

            float share = Math.Clamp(sharePercent / 100f, 0f, 1f);
            float paid = total * share;
            return paid > 0f ? (long)(int)paid : 0;
        }

        /// <summary>Kamas for one reward: from the step's level, or the player's when it scales.</summary>
        public static long Kamas(int playerLevel, int optimalLevel, double ratio, double duration, bool scalesWithPlayer)
        {
            int level = scalesWithPlayer ? playerLevel : optimalLevel;
            float square = MathF.Pow(level, 2f);
            return (long)((double)(int)(square + level * 20 - 20f) * ratio * duration);
        }

        /// <summary>(int)pow(2·level + 100, 2) · level / 20, in floats like the client.</summary>
        private static double Base(int level)
            => (double)((float)((int)MathF.Pow(level * 2 + 100, 2f) * level) / 20f);
    }
}
