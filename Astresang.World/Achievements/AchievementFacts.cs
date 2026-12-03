using System.Collections.Generic;

namespace Astresang.World.Achievements
{
    /// <summary>
    /// What an achievement can ask that a quest never does (étape D1b-135): counters, the bag, the
    /// jobs, the kind of server, the rest of the account.
    /// </summary>
    /// <remarks>
    /// An extension of <see cref="Quests.IQuestFacts"/> and not more members on it: a caller that only
    /// knows the quest facts leaves every term that needs these Unknown, and Unknown never grants.
    /// Every member answers from memory: they are read for each objective of each achievement looked at.
    /// </remarks>
    public interface IAchievementFacts : Quests.IQuestFacts
    {
        /// <summary>How many times this has happened to the character. See <see cref="AchievementCounters"/>.</summary>
        long Count(string counter, int id);

        /// <summary>How many of an item are in the bag, worn ones included.</summary>
        long ItemCount(int itemId);

        /// <summary>The level of every job the character has practised, by job id.</summary>
        IEnumerable<(int Job, int Level)> Jobs { get; }

        /// <summary>How many different quests are finished, for <c>QQ</c>.</summary>
        int FinishedQuests { get; }

        /// <summary>The client's GameServerType: 0 classic, 1 heroic, 4 epic, 5 Temporis.</summary>
        int ServerType { get; }

        /// <summary>
        /// Whether another character of the account got this achievement before this one did, for
        /// <c>Ob</c>: the reward that is paid once per account.
        /// </summary>
        bool EarnedByAnotherOfTheAccount(int achievementId);
    }

    /// <summary>
    /// The names of the counters, which are the criterion's own letters wherever Ankama has some.
    /// </summary>
    public static class AchievementCounters
    {
        /// <summary>A monster beaten, anywhere.</summary>
        public const string Beaten = "EM";

        /// <summary>A monster beaten in a dungeon: the <c>,d</c> of <c>EM&gt;147,0,d</c>.</summary>
        public const string BeatenInDungeon = "EMd";

        /// <summary>Challenges achieved against a monster.</summary>
        public const string ChallengeAgainst = "Ef";

        /// <summary>A challenge achieved, by challenge id.</summary>
        public const string Challenge = "EH";

        /// <summary>Challenges achieved against a group of a higher level.</summary>
        public const string HardChallenge = "EA";

        /// <summary>The same, in a dungeon.</summary>
        public const string HardDungeonChallenge = "Ea";

        /// <summary>A subarea walked into.</summary>
        public const string Visited = "ES";

        /// <summary>Times a quest was finished.</summary>
        public const string QuestRepeated = "QF";

        /// <summary>Items crafted, by item id, and under <see cref="Any"/> all of them.</summary>
        public const string Crafted = "EC";

        /// <summary>Runes got out of the grinder.</summary>
        public const string Runes = "Eu";

        /// <summary>Items put through the grinder (a name of this server, not of the client).</summary>
        public const string Broken = "BRISE";

        /// <summary>
        /// An item used from the bag, by item id (étape D1b-255) : « Utiliser N fois » of the client's
        /// objectives (<c>EI&gt;27734,499</c>, <c>EI&gt;12817,0</c>).
        /// </summary>
        public const string Used = "EI";

        /// <summary>An item obtained at least once.</summary>
        public const string Obtained = "HD";

        /// <summary>Monsters beaten in the dreams, by intensity.</summary>
        public const string DreamMonsters = "Et";

        /// <summary>Dungeon guardians beaten in the dreams, by intensity.</summary>
        public const string DreamBosses = "Ez";

        /// <summary>Mounts born at the character's (étape D1b-297), by ride model, and under <see cref="Any"/> all of them.</summary>
        public const string Births = "EB";

        /// <summary>Guild missions done, by mission supercategory (1 dungeon … 5 contract) (étape D1b-297).</summary>
        public const string GuildMissions = "NC";

        /// <summary>Guild tokens obtained, under <see cref="Any"/> (étape D1b-297).</summary>
        public const string GuildTokens = "NT";

        /// <summary>Kolizeum leagues the character is in, by league id (étape D1b-297).</summary>
        public const string League = "lB";

        /// <summary>Dream fragments by intensity: all, without sand, without buying, neither (étape D1b-283).</summary>
        public const string DreamFragments = "ET", DreamFragmentsNoSand = "EY", DreamFragmentsNoBuy = "EW", DreamFragmentsPerfect = "EZ";

        /// <summary>A dream trial won, by the id of its achievement (étape D1b-283).</summary>
        public const string DreamTrial = "EJ";

        /// <summary>
        /// Étape D1b-310 : les objectifs « serveur seulement » du client (BI) prouvés autrement, par
        /// datos/succes_supplements.json (« remplaces ») : un PNJ à qui l'on a parlé (par son modèle), une carte
        /// vue (par son numéro), le hall de sa guilde visité (clé 1). Écrits une fois, à la première fois.
        /// </summary>
        public const string TalkedTo = "PARLER", MapSeen = "CARTE", GuildHall = "HP";

        /// <summary>
        /// Étape D1b-313 : une recrue des Justiciers entraînée (objectifs BI du succès 1030 « Bizutage »), par n° de
        /// monstre de la recrue (3593 à 3598), comptée à la fin d'une quête « Formation des … année » (supposée).
        /// </summary>
        public const string Recruit = "RECRUE";

        /// <summary>The key of a counter that has no id, and of "any item".</summary>
        public const int Any = 0;
    }
}
