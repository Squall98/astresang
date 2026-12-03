using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Succes;
using Astresang.Server.Network;
using Astresang.World.Achievements;
using Astresang.World.Content;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// The achievements: earning them, and paying for them.
    /// </summary>
    /// <remarks>
    /// Same two halves as the quests. Ankama's catalogue is the same for everybody and is read once
    /// at startup; what one character has earned lives on <see cref="SessionState"/> and is reached
    /// through <c>SessionContext.State</c>. A static dictionary here would hand somebody else's
    /// badge to whoever logged in second.
    ///
    /// <b>Earning and being paid are two different things</b>, and the capture is what says so.
    /// <c>Logros\aceptar recompensas de un logro</c> is a player pressing the claim button: the
    /// client sends <c>mga {1: 8990}</c> and only then does the reward arrive. So the server marks
    /// an achievement earned when it is earned, and hands over the items when it is asked.
    ///
    /// The protocol was measured, not guessed. Across the captures every id carried by
    /// <c>mfs</c> and <c>mfu</c> is a real achievement, and the meanings line up with what the
    /// player was doing: the tutorial capture earns 8518 "Primer tiempo", whose objective reads
    /// <c>(Qf=2511)</c>, right after finishing quest 2511 "Primeras armas". The long-route capture
    /// earns "Landas de Cania" and "Bosque de Litneg" while crossing them, and the guild capture
    /// earns "Recibidor de gremio amakneano" on walking in.
    /// </remarks>
    public static class Achievements
    {
        /// <summary>
        /// Volatile, and assigned only once the catalogue is fully built: readers take no lock,
        /// so this assignment is what publishes it to them.
        /// </summary>
        private static volatile AchievementCatalogue? _book;
        private static readonly object _loadLock = new object();

        /// <summary>Ankama's catalogue. Null until <see cref="Load"/> has run.</summary>
        public static AchievementCatalogue? Book => _book;

        public static bool Ready => _book != null && _book.Ready;

        /// <summary>This character's badges. Null before entering the world.</summary>
        public static AchievementLog? Log => SessionContext.State.Achievements;

        /// <summary>Reads the catalogue. Once, at startup.</summary>
        public static void Load()
        {
            if (_book != null) return;
            lock (_loadLock)
            {
                if (_book != null) return;

                // The catalogue is finished the moment the constructor returns -- unlike Quests,
                // nothing else is indexed off it afterwards -- so publishing it here is already
                // publishing something complete. The volatile write is what makes that visible to
                // readers, who take no lock.
                var book = new AchievementCatalogue(null, Console.WriteLine);
                _book = book;

                if (!book.Ready)
                {
                    Console.WriteLine("[Succès] Pas de catalogue. Aucun succès ne sera obtenu.");
                    return;
                }

                Console.WriteLine($"[Succès] {book.Count:N0} succès, {book.ObjectiveCount:N0} objectifs, " +
                                  $"{book.RewardCount:N0} récompenses, {book.FromQuestsCount:N0} " +
                                  "obtenus en finissant des quêtes.");
            }
        }

        /// <summary>
        /// Los puntos de logro de un personaje cualquiera, conectado o no: lo que la lista de
        /// miembros del gremio enseña en su columna «Logros».
        /// </summary>
        public static int PointsOf(long characterId)
        {
            if (_book == null || !_book.Ready) return 0;

            int total = 0;
            foreach (var (achievement, _) in DatabaseManager.LoadAchievements(characterId))
            {
                total += _book.Of(achievement)?.Points ?? 0;
            }

            return total;
        }

        /// <summary>
        /// Puts this character's badges and counters on, from the database.
        /// </summary>
        /// <remarks>
        /// No earned one is re-checked on login, deliberately. An achievement earned under an older
        /// version of the rules stays earned: taking somebody's badge away because this emulator
        /// got better at judging is worse than leaving one that should not have been given. The
        /// others are all looked at once, on the first map (<see cref="ReveillerAsync"/>).
        /// </remarks>
        public static void LoadFrom(long characterId)
        {
            var state = SessionContext.State;
            var quests = state.Quests;
            state.Achievements = null;
            if (_book == null || !_book.Ready || quests == null) return;

            AchievementLog log;
            int rows = 0;
            try
            {
                var store = MagasinSucces.Actuel;
                var suivi = new SuiviSucces(characterId, state, quests, store, ServiceSucces.TypeDeServeur);
                log = new AchievementLog(_book, suivi);

                long account = SessionContext.Current.AccountId;
                if (account > 0) store.InscrireLesAnciens(account);
                suivi.Charger(DatabaseManager.LoadChallengesDone(characterId));

                foreach (var (achievement, claimed) in DatabaseManager.LoadAchievements(characterId))
                {
                    log.Restore(achievement, claimed);
                    rows++;
                }

                // A payment the server was stopped in the middle of: settled before the bag can move.
                foreach (int id in log.Unclaimed()) SettleInterrupted(suivi, store, id);
            }
            catch (Exception ex)
            {
                PannesSucces.Noter($"entrée en jeu du personnage {characterId}, ni gain ni paiement pour cette connexion", ex);
                return;
            }

            state.Achievements = log;
            try
            {
                CatchUpTitles(characterId, log);
            }
            catch (Exception ex)
            {
                PannesSucces.Noter($"titres des succès du personnage {characterId}", ex);
            }
            if (rows > 0)
            {
                Console.WriteLine($"[Succès] {rows} dans la vitrine du personnage {characterId}, " +
                                  $"{log.Points} points.");
            }
        }

        /// <summary>
        /// A quest has just been finished. Grant whatever that earned.
        /// </summary>
        public static async Task AfterQuestAsync(NetworkStream stream, int questId)
        {
            var log = Log;
            if (log == null) return;

            try
            {
                await AnnounceAsync(stream, log, log.AfterQuest(questId));

                // And what finishing it changed: the bag, the alignment, the counters.
                await ReveillerAsync(stream, new AchievementSignal("PO"), new AchievementSignal("Pa"));
            }
            catch (Exception ex)
            {
                PannesSucces.Noter($"fin de la quête {questId}", ex);
                ForgetUnwritten(log);
            }
        }

        /// <summary>
        /// Something happened: grant what that, and whatever was waiting, earned (étape D1b-135).
        /// </summary>
        /// <remarks>
        /// The first call of a connection looks at the whole catalogue. It is the only one that does,
        /// and it is what gives an existing character the achievements of what it had already done.
        /// </remarks>
        public static async Task ReveillerAsync(NetworkStream? stream, params AchievementSignal[] signals)
        {
            var log = Log;
            if (log == null) return;

            try
            {
                var suivi = log.Character as SuiviSucces;
                var awake = suivi?.PrendreCeQuiEstARevoir() ?? new HashSet<AchievementSignal>();
                if (suivi != null && suivi.NiveauAChange()) awake.Add(new AchievementSignal("PL"));

                List<int> earned;
                if (suivi is { Balaye: false })
                {
                    suivi.Balaye = true;
                    earned = log.Sweep();
                }
                else
                {
                    awake.UnionWith(signals);
                    earned = log.Wake(awake);
                }

                await AnnounceAsync(stream, log, earned);
            }
            catch (Exception ex)
            {
                PannesSucces.Noter("réveil", ex);
                ForgetUnwritten(log);
            }
        }

        /// <summary>
        /// After a look that broke half way: what it had earned in memory was never written nor
        /// announced. It is taken back, and the next look is at the whole catalogue again.
        /// </summary>
        private static void ForgetUnwritten(AchievementLog log)
        {
            if (log.Character is not SuiviSucces suivi) return;

            foreach (int id in log.Unclaimed())
            {
                if (suivi.Gagne(id) == null) log.Forget(id);
            }

            suivi.Balaye = false;
        }

        /// <summary>The account's achievements, on entering the world (mft, étape D1b-135).</summary>
        /// <remarks>
        /// The client clears its list on it. The level is sent only for what this character still has
        /// to claim: that field is what puts the « Accepter » button there (<c>epj.bapx</c>, <c>hb+0x20</c>).
        /// The other characters' are there for the rewards that are paid once per account.
        /// </remarks>
        public static async Task SendListAsync(NetworkStream stream)
        {
            try
            {
                var log = Log;
                if (log == null || log.Character is not SuiviSucces suivi) return;

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(
                    Op.Mft, AchievementProtocol.BuildList(ListOf(log, suivi, SessionContext.State.CharacterLevel))));
            }
            catch (Exception ex)
            {
                PannesSucces.Noter("liste à l'entrée en jeu", ex);
            }
        }

        internal static List<(int Achievement, long Character, int PendingLevel)> ListOf(
            AchievementLog log, SuiviSucces suivi, int currentLevel)
        {
            var list = new List<(int, long, int)>();

            // This character's first: the client's window takes the first entry of an id.
            foreach (int id in log.Earned.OrderBy(id => id))
            {
                int pending = 0;
                if (!log.WasClaimed(id))
                {
                    int at = suivi.Gagne(id)?.Niveau ?? 0;
                    pending = Math.Max(1, at > 0 ? at : currentLevel);
                }

                list.Add((id, suivi.Personnage, pending));
            }

            var seen = new HashSet<(int, long)>();
            foreach (var line in suivi.Compte)
            {
                if (line.Personnage == suivi.Personnage || !seen.Add((line.Succes, line.Personnage))) continue;
                list.Add((line.Succes, line.Personnage, 0));
            }

            return list;
        }

        /// <summary>
        /// Writes down what was just earned, all of it, then tells the client.
        /// </summary>
        /// <remarks>
        /// One message each, <c>mfu</c>, with the <em>character's</em> level and not the achievement's
        /// — 1 and 2 in the tutorial where the player was levelling, 200 in the long-route capture for
        /// achievements whose own levels are 30, 50, 110 and 140.
        ///
        /// <c>mfs</c> used to follow it. The client reads that one as "reward paid" (<c>epj.bapr</c>:
        /// it zeroes the pending level), so « Accepter » never showed (étape D1b-135). It now goes
        /// only when the reward has been paid.
        /// </remarks>
        private static async Task AnnounceAsync(NetworkStream? stream, AchievementLog log, IReadOnlyList<int> earned)
        {
            if (earned.Count == 0) return;

            var state = SessionContext.State;
            var suivi = log.Character as SuiviSucces;
            var kept = new List<int>();
            foreach (int id in earned)
            {
                if (suivi != null)
                {
                    var written = suivi.Magasin.Gagner(suivi.Personnage, id, state.CharacterLevel);
                    if (written == null)
                    {
                        log.Forget(id);
                        continue;
                    }

                    suivi.Retenir(written);
                }

                kept.Add(id);
                string name = _book?.Of(id)?.Name ?? "";
                Console.WriteLine($"[Succès] Obtenu : {id}" + (name.Length > 0 ? $" « {name} »" : "") +
                                  $" (personnage {state.CharacterId}, niveau {state.CharacterLevel}).");
            }

            if (stream == null) return;
            foreach (int id in kept)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Mfu, AchievementProtocol.BuildEarned(
                        state.CharacterLevel, state.CharacterId, id)));
            }
        }

        /// <summary>
        /// The client is asking for the reward of an achievement it has earned (mga).
        /// </summary>
        /// <remarks>
        /// <paramref name="achievementId"/> of -1 is the client asking for everything it is owed,
        /// which is what it sends on entering the world in three of the captures.
        ///
        /// A reward can carry its own criterion — one achievement paying different people
        /// differently — and one that this engine cannot judge is <b>not</b> paid. That is the
        /// opposite of what the quest start conditions do, on purpose: letting an unreadable
        /// condition through there costs somebody a quest they get anyway, and letting one through
        /// here hands over an item nobody earned. Since étape D1b-135 it is not lost either: the
        /// achievement stays to claim.
        ///
        /// <b>Claimed is written after paying.</b> Each part of a reward has its own mark
        /// (<see cref="PaiementSucces"/>), so asking again pays what is missing and nothing more.
        /// </remarks>
        public static async Task ClaimAsync(NetworkStream stream, int achievementId)
        {
            var log = Log;
            if (log == null || _book == null || log.Character is not SuiviSucces suivi) return;

            await suivi.Paiement.WaitAsync();
            try
            {
                var owed = new List<int>();
                if (achievementId > 0)
                {
                    if (log.Has(achievementId) && !log.WasClaimed(achievementId)) owed.Add(achievementId);
                }
                else
                {
                    owed.AddRange(log.Unclaimed().OrderBy(id => id));
                }

                if (owed.Count == 0) return;
                suivi.RelireLeCompte();

                foreach (int id in owed)
                {
                    try
                    {
                        if (!await PayAsync(stream, log, suivi, id)) continue;

                        suivi.Magasin.Reclamer(suivi.Personnage, id);
                        log.MarkClaimed(id);
                        await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                            ConnectionProtocol.Push(Op.Mfs, AchievementProtocol.BuildFinished(id)));
                    }
                    catch (Exception ex)
                    {
                        PannesSucces.Noter($"récompense du {id}, elle reste à réclamer", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                PannesSucces.Noter("demande de récompense", ex);
            }
            finally
            {
                suivi.Paiement.Release();
            }

            await ReveillerAsync(stream, new AchievementSignal("PO"));
        }

        /// <summary>
        /// Hands over what is still missing of what an achievement promised. True: all of it is paid.
        /// </summary>
        /// <remarks>
        /// Items, titles, ornaments and emotes per reward row. The experience and the kamas are worked
        /// out the way the 3.6.10.11 client does it to fill the reward box of its achievement window
        /// (étape D1b-40, REA: <c>epl.basa</c> / <c>epl.basb</c> → <c>od.ouj</c> / <c>od.oui</c> →
        /// <c>lg.nza</c> / <c>lg.nzd</c>, the very functions the quests use, with a duration of 1),
        /// so the number paid is the number shown.
        ///
        /// The rows are chosen once, at the first claim, and kept: the window judges them on the
        /// character as they are when they press the button (<c>od.oun</c>), and paying changes the
        /// character — 8520 gives the very item its own <c>PO!10207</c> forbids.
        ///
        /// Guild points and spells have nothing to pay: the 6,394 rows of the client 3.6.10.11 all
        /// say 0 guild points and no spell (étape D1b-135).
        /// </remarks>
        private static async Task<bool> PayAsync(NetworkStream stream, AchievementLog log, SuiviSucces suivi,
                                                 int achievementId)
        {
            var achievement = _book?.Of(achievementId);
            var earned = suivi.Gagne(achievementId);
            if (achievement == null || earned == null) return false;

            var store = suivi.Magasin;
            if (earned.Lignes == null)
            {
                var chosen = ChooseRows(log, achievement);
                if (chosen == null)
                {
                    Console.WriteLine($"[Succès] Le {achievementId} a une récompense au critère illisible : il reste à réclamer.");
                    return false;
                }

                store.RetenirLignes(suivi.Personnage, achievementId, chosen);
                earned = earned with { Lignes = chosen };
                suivi.Retenir(earned);
            }

            var rows = earned.Lignes!;
            var owed = achievement.Rewards.Where(reward => rows.Contains(reward.Id)).ToList();
            bool whole = true;

            foreach (var reward in owed)
            {
                for (int at = 0; at < reward.Items.Count; at++)
                {
                    var (item, count) = reward.Items[at];
                    bool given = await PayItemAsync(stream, suivi, achievementId,
                        PaiementSucces.PartObjet(reward.Id, at), item, count);
                    if (!given)
                    {
                        whole = false;
                        Console.WriteLine($"[Succès] L'objet {item} du succès {achievementId} n'a pas pu être " +
                                          "donné en entier : le succès reste à réclamer.");
                    }
                }

                // Títulos y ornamentos: apuntados para siempre y la lista del cliente renovada (étape D1b-39).
                if (reward.Titles.Count > 0 || reward.Ornaments.Count > 0)
                {
                    await Ajouts.Decouvertes.GainsTitres.DonnerAsync(stream, SessionContext.State.CharacterId,
                        reward.Titles, reward.Ornaments, $"succès {achievementId}");
                }

                // Attitudes: retenues y anunciadas al jugador (khi, « nouvelle attitude ») (étape D1b-32).
                if (reward.Emotes.Count > 0)
                {
                    await Ajouts.Emotes.GainsAttitudes.DonnerAsync(stream, SessionContext.State.CharacterId,
                        reward.Emotes, $"succès {achievementId}");
                }
            }

            // Not before every item: a retry would find the level moved by this very experience.
            if (!whole) return false;

            await PayGainsAsync(stream, suivi, store, achievement, owed, earned.Niveau);
            return true;
        }

        /// <summary>The reward rows this character gets, or null when one of them cannot be judged.</summary>
        internal static int[]? ChooseRows(AchievementLog log, Achievement achievement)
        {
            var chosen = new List<int>();
            foreach (var reward in achievement.Rewards)
            {
                switch (log.JudgeReward(reward))
                {
                    case Answer.True: chosen.Add(reward.Id); break;
                    case Answer.Unknown: return null;
                }
            }

            return chosen.ToArray();
        }

        private static async Task<bool> PayItemAsync(NetworkStream stream, SuiviSucces suivi, int succes,
                                                     string part, int item, int count)
        {
            var store = suivi.Magasin;
            long personnage = suivi.Personnage;
            if (PaiementSucces.Reprendre(store, personnage, succes, part, item, count).Finie) return true;
            if (!DatabaseManager.TryGetItemTemplateEffects(item, out string effets)) return false;
            bool empilable = Ajouts.Familiers.EmpilageFamiliers.Empilable(item);
            if (!empilable) effets = Ajouts.Familiers.NaissanceFamiliers.EffetsNeufs(item, effets) ?? effets;
            return await PaiementSucces.RemettreObjetAsync(store, personnage, succes, part, item, count, effets,
                empilable, Ajouts.Objets.RegroupementPiles.Regrouper(item), DatabaseManager.NextItemUid,
                (arrivee, quantite) =>
                {
                    if (!arrivee.Regroupe)
                        Ajouts.Commun.Accroches.PublierObjetAjoute(personnage, arrivee.Uid, item, quantite);
                    var trame = Ajouts.Objets.RegroupementPiles.Suivre(arrivee, item, quantite, effets);
                    return Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame);
                });
        }

        /// <summary>The experience and the kamas, written in the same transaction as their mark.</summary>
        /// <param name="earnedLevel">The level it was earned at; 0 for one older than étape D1b-135.</param>
        internal static async Task PayGainsAsync(NetworkStream stream, SuiviSucces suivi, MagasinSucces store,
                                                Achievement achievement, List<AchievementReward> owed, int earnedLevel)
        {
            var state = SessionContext.State;
            int level = earnedLevel > 0 ? earnedLevel : state.CharacterLevel;
            var (bonus, share) = ExperienceModifier();
            var (xp, kamas) = Amounts(achievement, owed, level, bonus, share);
            if (xp <= 0 && kamas <= 0) return;
            if (store.Part(suivi.Personnage, achievement.Id, PaiementSucces.PartGains).Finie) return;

            int previousLevel = state.CharacterLevel;
            var gain = Experiencia.Calculer(state, xp);
            long newKamas = state.Kamas + Math.Max(0, kamas);
            store.NoterGains(suivi.Personnage, achievement.Id, PaiementSucces.PartGains, gain.Niveau,
                             gain.Experience, newKamas, gain.Points, gain.Niveau > previousLevel);
            Experiencia.Appliquer(state, gain);
            state.Kamas = newKamas;
            if (gain.Niveau > previousLevel) await Experiencia.AnnoncerNiveauAsync(stream, gain.Niveau);

            if (kamas > 0)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(state.Kamas)));
            }
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            Console.WriteLine($"[Succès] Le {achievement.Id} rapporte {xp} d'expérience et {kamas} kamas " +
                              $"(niveau {level}, bonus d'expérience {bonus} %, part {share} %).");
        }

        /// <summary>Closes the item parts of a payment that was cut in the middle.</summary>
        private static void SettleInterrupted(SuiviSucces suivi, MagasinSucces store, int achievementId)
        {
            var rows = suivi.Gagne(achievementId)?.Lignes;
            var achievement = _book?.Of(achievementId);
            if (rows == null || achievement == null) return;

            foreach (var reward in achievement.Rewards)
            {
                if (!rows.Contains(reward.Id)) continue;
                for (int at = 0; at < reward.Items.Count; at++)
                {
                    PaiementSucces.Reprendre(store, suivi.Personnage, achievementId,
                                             PaiementSucces.PartObjet(reward.Id, at), reward.Items[at].Item, reward.Items[at].Count);
                }
            }
        }

        /// <summary>
        /// The experience and kamas of an achievement for a level, from the reward rows this
        /// character is owed — as the client adds them up (<c>oc.ouf</c>): the rows are not
        /// summed, the LAST row with an experience ratio gives the experience ratio, and the last
        /// row with a kamas ratio gives the kamas ratio and whether they scale with the player.
        /// </summary>
        /// <param name="bonusPercent">The experience bonus the client was told (<see cref="ExperienceModifier"/>).</param>
        /// <param name="sharePercent">The share of it the character keeps, in % (100 = all of it).</param>
        public static (long Experience, long Kamas) Amounts(Achievement achievement,
                                                            IEnumerable<AchievementReward> owed, int level,
                                                            int bonusPercent = 0, int sharePercent = 100)
        {
            double xpRatio = 0, kamasRatio = 0;
            bool scale = false;
            foreach (var reward in owed)
            {
                if (reward.ExperienceRatio > 0) xpRatio = reward.ExperienceRatio;
                if (reward.KamasRatio > 0)
                {
                    kamasRatio = reward.KamasRatio;
                    scale = reward.KamasScale;
                }
            }

            const double Duration = 1.0; // la constante que pasa el cliente (0x1851d7c18)
            long xp = xpRatio > 0
                ? World.Quests.QuestRewardFormula.Experience(level, achievement.Level, xpRatio, Duration,
                                                              bonusPercent, sharePercent)
                : 0;
            long kamas = kamasRatio > 0
                ? World.Quests.QuestRewardFormula.Kamas(level, achievement.Level, kamasRatio, Duration, scale)
                : 0;
            return (xp, kamas);
        }

        /// <summary>The message that carries the server's experience rate at world entry.</summary>
        private const string ExperienceRateOpcode = "hox";

        /// <summary>Without a <c>hox</c> the client counts no bonus and the whole share.</summary>
        private const int NoBonus = 0, WholeShare = 100;

        /// <summary>
        /// The <c>hox</c> field the achievement window takes its bonus from: f2, stored at
        /// <c>eet+0x218</c> and read through <c>ezw</c> slot 0x60 (<c>oc</c>/<c>od</c>, étape D1b-78).
        /// </summary>
        public const int AchievementRateField = 2;

        /// <summary>
        /// The <c>hox</c> field the QUEST window takes its bonus from: f1, stored at <c>eet+0x214</c>
        /// and read through <c>ezw</c> slot 0x5e (<c>ld.nyf</c>, <c>ld.hqe</c>, <c>hc.*</c>, étape D1b-83).
        /// </summary>
        public const int QuestRateField = 1;

        /// <summary>
        /// The experience bonus and share the client applies to the reward box of its achievement
        /// (and quest) window, read from the <c>hox</c> the server sends at world entry.
        /// </summary>
        /// <remarks>
        /// Étape D1b-78, REA on <c>ees.wtx</c>, the client's handler for <c>hox</c>: it stores
        /// <c>f2 − 100</c> as the bonus (<c>eet+0x218</c>, what <c>lg.nza</c> multiplies by
        /// <c>1 + bonus/100</c>) and <c>f4</c> as the share (<c>eet+0x21c</c>, clamped to 0..1 after
        /// dividing by 100). The world entry replays the official server's <c>{1: 105, 2: 105, 4: 100}</c>
        /// (<c>content/world/entry.json</c>), which is the 5 % D1b-40 saw the window add. Paying with
        /// the same two numbers keeps "shown" and "paid" equal whatever that file says: set f2 to 100
        /// there and the bonus disappears from both sides at once.
        /// </remarks>
        /// <param name="rateField">Which <c>hox</c> field holds the rate: <see cref="AchievementRateField"/>
        /// (the default) for achievements, <see cref="QuestRateField"/> for quests.</param>
        public static (int BonusPercent, int SharePercent) ExperienceModifier(int rateField = AchievementRateField)
        {
            foreach (string block in new[] { WorldEntry.BlockAfterCharacter, WorldEntry.BlockAfterConfirm, WorldEntry.BlockMap })
            {
                foreach (var row in WorldEntryContent.Rows(block))
                {
                    if (!string.Equals(row.Opcode, ExperienceRateOpcode, StringComparison.Ordinal)) continue;
                    byte[]? payload = ConnectionProtocol.ReadPayload(row.Frame, ExperienceRateOpcode);
                    if (payload != null) return ExperienceModifierOf(payload, rateField);
                }
            }
            return (NoBonus, WholeShare);
        }

        /// <summary>
        /// The bonus and share one <c>hox</c> body gives, read as the client reads it (<c>ees.wtx</c>):
        /// the rate field less 100, f4 is the share as sent (a missing field is 0, as protobuf says).
        /// f2 is cut to a short before 100 is taken, f1 after: that is how <c>ees.wtx</c> writes them.
        /// </summary>
        public static (int BonusPercent, int SharePercent) ExperienceModifierOf(byte[] payload,
                                                                                int rateField = AchievementRateField)
        {
            long rate = 0, share = 0;
            foreach (var field in ProtoMessage.Parse(payload).Fields)
            {
                if (field.WireType != 0) continue;
                if (field.FieldNumber == rateField) rate = field.VarIntValue;
                else if (field.FieldNumber == 4) share = field.VarIntValue;
            }
            int bonus = rateField == QuestRateField ? (short)(rate - 100) : (short)rate - 100;
            return (bonus, (int)share);
        }

        /// <summary>
        /// Los títulos y ornamentos de los logros YA cobrados, apuntados al entrar. Cubre lo cobrado
        /// antes de que se guardaran (étape D1b-39): sin esto, quien cobró un logro con título se
        /// quedaba sin él al apagar titres.tous_d_office. No manda nada: el hhy sale después.
        /// </summary>
        private static void CatchUpTitles(long characterId, AchievementLog log)
        {
            if (_book == null) return;
            var suivi = log.Character as SuiviSucces;
            var titles = new List<int>();
            var ornaments = new List<int>();
            foreach (int id in log.Claimed)
            {
                var achievement = _book.Of(id);
                if (achievement == null) continue;
                var paid = suivi?.Gagne(id)?.Lignes;
                foreach (var reward in achievement.Rewards)
                {
                    if (reward.Titles.Count == 0 && reward.Ornaments.Count == 0) continue;
                    if (paid != null ? !paid.Contains(reward.Id) : log.JudgeReward(reward) != Answer.True) continue;
                    titles.AddRange(reward.Titles);
                    ornaments.AddRange(reward.Ornaments);
                }
            }
            if (titles.Count + ornaments.Count > 0)
                Ajouts.Decouvertes.GainsTitres.Retenir(characterId, titles, ornaments, "succès déjà réclamés");
        }

    }
}
