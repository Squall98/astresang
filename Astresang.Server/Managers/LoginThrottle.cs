using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// How many times one address, or one account name, may be guessed at before it has to wait,
    /// and how long the wait gets when it keeps happening: 1 min, then 5 min, then 30 min [A3].
    /// </summary>
    /// <remarks>
    /// This used to be a dictionary and two helpers inside <see cref="DatabaseManager"/>, and it had
    /// four holes worth naming because each one has a different shape:
    ///
    /// <list type="number">
    /// <item>Read, then write. The check looked at the count and the increment happened at the far
    /// end of the method, with a password hash in between. Twenty connections firing at once all
    /// read "0 attempts" and all proceeded, so the limit of five bought nothing against the thing it
    /// exists for: Argon2id is deliberately expensive, and the cheapest way to spend somebody else's
    /// CPU was to ask for it in parallel. The attempt is now counted <b>before</b> the hash, under a
    /// lock, and the count that comes back is the one the decision is made on.</item>
    ///
    /// <item>A success wiped the counter. Anyone holding one working account -- a free one on a
    /// public test server -- could log into it to reset the limit and go back to guessing. A success
    /// now takes back only its own attempt, so honest logins cost nothing and failures still add up.</item>
    ///
    /// <item>Per address only. Guessing one password from a thousand addresses never tripped
    /// anything. The account name is now counted too, and either side can block.</item>
    ///
    /// <item>The dictionary only ever grew. Every address that ever failed stayed in memory for the
    /// life of the process; on a public server that is an attacker-chosen leak. Stale rows are swept
    /// once there are enough of them to be worth sweeping.</item>
    /// </list>
    ///
    /// <b>The steps (D1a-13).</b> A flat one-minute wait let anybody guess five passwords a minute
    /// forever, 7 200 a day. Now each lockout climbs one step (<c>connexion.paliers_minutes</c>,
    /// 1, 5, 30 by default, the last one repeating), and the step is only forgotten after a quiet
    /// spell with no lockout (<c>connexion.oubli_heures</c>, 24 h). Failures are counted over a
    /// window (<c>connexion.fenetre_minutes</c>, 15 min), not a minute: four tries every 61 seconds
    /// slipped under the old one indefinitely.
    ///
    /// A blocked attempt does <b>not</b> push the deadline back. Sliding it would sound stricter and
    /// is worse: it lets whoever is hammering hold everybody behind their NAT out for as long as they
    /// keep going. The lockout runs from the last attempt that counted.
    /// </remarks>
    public static class LoginThrottle
    {
        /// <summary>Failures allowed inside the window before the wait starts.</summary>
        public static int MaxAttempts => (int)ReglagesServeur.Entier(ReglagesConnexion.EssaisMax);

        /// <summary>How long failures are remembered for the count.</summary>
        public static TimeSpan Window => TimeSpan.FromMinutes(ReglagesServeur.Entier(ReglagesConnexion.FenetreMinutes));

        /// <summary>How long the steps are remembered once lockouts stop.</summary>
        public static TimeSpan Forget => TimeSpan.FromHours(ReglagesServeur.Entier(ReglagesConnexion.OubliHeures));

        /// <summary>The waits, one per lockout, the last one repeating.</summary>
        public static IReadOnlyList<TimeSpan> Steps
            => ReglagesConnexion.LirePaliers(ReglagesServeur.Valeur(ReglagesConnexion.PaliersMinutes))!
                   .Select(m => TimeSpan.FromMinutes(m)).ToList();

        /// <summary>Rows to reach before stale ones are swept. Nothing sacred, just "enough to bother".</summary>
        private const int SweepAt = 4096;

        private sealed class Slot
        {
            public int Attempts;
            public DateTime Last;
            /// <summary>Lockouts so far: the next one waits <c>Steps[Level]</c>.</summary>
            public int Level;
            public DateTime BlockedUntil = DateTime.MinValue;
        }

        private static readonly ConcurrentDictionary<string, Slot> _slots
            = new ConcurrentDictionary<string, Slot>(StringComparer.Ordinal);

        /// <summary>How many addresses and names are being counted. For the tests and for eyeballing.</summary>
        public static int Watched => _slots.Count;

        /// <summary>Forgets everybody. Tests only -- calling this in the server hands out free retries.</summary>
        public static void Clear() => _slots.Clear();

        /// <summary>
        /// Books one attempt against the address and the account name. False means do not go on.
        /// </summary>
        /// <remarks>
        /// Call this <b>before</b> touching the database or hashing anything: the whole point is that
        /// the expensive part never runs for an attempt that is over the limit.
        /// </remarks>
        public static bool TryBegin(string? clientIp, string? login, DateTime now, out string error)
            => TryBegin(clientIp, login, now, out error, out _);

        /// <summary>
        /// The same, and how long is left to wait when it says no (DP-38: the new launcher link and the
        /// site give the wait in seconds, and say it in French). The message is a text key in
        /// <c>datos	extes_connexion.json</c> (<see cref="Network.TextesConnexion.Attente"/>).
        /// </summary>
        public static bool TryBegin(string? clientIp, string? login, DateTime now, out string error, out TimeSpan wait)
            => TryBeginAddress(clientIp, now, out error, out wait)
                && TryBeginName(clientIp, login, now, out error, out wait);

        internal static bool TryBeginAddress(string? clientIp, DateTime now, out string error, out TimeSpan wait)
        {
            bool ok = Bump("ip:" + (clientIp ?? ""), now, MaxAttempts, Window, Forget, Steps, out wait);
            error = ok ? "" : Wait(wait);
            return ok;
        }

        /// <summary>Complète un essai déjà réservé par adresse, après résolution de son identifiant.</summary>
        internal static bool TryBeginName(string? clientIp, string? login, DateTime now, out string error, out TimeSpan wait)
        {
            error = "";
            wait = TimeSpan.Zero;
            if (!string.IsNullOrEmpty(login) && !Bump("user:" + login, now, MaxAttempts, Window, Forget, Steps, out wait))
            {
                // The address was already charged for this attempt and it is not going to happen,
                // so give it back. Otherwise a locked-out account name would drag its address down
                // with it, which is how one person guessing at "admin" locks out their whole office.
                Give("ip:" + (clientIp ?? ""));
                error = Wait(wait);
                return false;
            }

            Sweep(now, Forget);
            return true;
        }

        /// <summary>
        /// The password was right. Takes back the attempt this login booked, and clears the name.
        /// </summary>
        /// <remarks>
        /// The name is cleared outright because whoever just typed its password is its owner, and
        /// the count against it existed to protect them. The address is only given its one attempt
        /// back: the failures before this one were still failures, and were quite possibly somebody
        /// else's.
        /// </remarks>
        public static void Succeeded(string? clientIp, string? login)
        {
            Give("ip:" + (clientIp ?? ""));
            if (!string.IsNullOrEmpty(login)) _slots.TryRemove("user:" + login, out _);
        }

        /// <summary>The step a key is on (0 = never locked out, or forgotten). Tests and eyeballing.</summary>
        public static int LevelOf(string key) => _slots.TryGetValue(key, out var s) ? s.Level : 0;

        private static bool Bump(string key, DateTime now, int max, TimeSpan window, TimeSpan forget,
                                 IReadOnlyList<TimeSpan> steps, out TimeSpan remaining)
        {
            remaining = TimeSpan.Zero;
            var slot = _slots.GetOrAdd(key, _ => new Slot { Last = now });

            lock (slot)
            {
                // A full count turns into a lockout the next time anyone knocks, whenever that is:
                // waiting it out still counts as having been locked out, or the steps never climb.
                // Decided here rather than on the failing attempt itself, because that attempt may
                // still turn out right and give itself back.
                if (slot.Attempts >= max)
                {
                    if (slot.Level > 0 && slot.Last - slot.BlockedUntil >= forget) slot.Level = 0;
                    TimeSpan wait = steps[Math.Min(slot.Level, steps.Count - 1)];
                    slot.BlockedUntil = slot.Last + wait;
                    slot.Level++;
                    slot.Attempts = 0;
                }

                if (now < slot.BlockedUntil)
                {
                    remaining = slot.BlockedUntil - now;
                    return false;
                }

                if (now - slot.Last >= window) slot.Attempts = 0;
                if (slot.Level > 0 && now - slot.BlockedUntil >= forget) slot.Level = 0;

                slot.Attempts++;
                slot.Last = now;
                return true;
            }
        }

        private static void Give(string key)
        {
            if (!_slots.TryGetValue(key, out var slot)) return;
            lock (slot)
            {
                if (slot.Attempts > 0) slot.Attempts--;
            }
        }

        /// <summary>
        /// What the player reads. It used to be English ("[Anti-DDoS] Too many failed attempts…", seen as
        /// is by the launcher); now a French sentence by text key, with the wait rounded up (DP-38).
        /// </summary>
        private static string Wait(TimeSpan wait) => Network.TextesConnexion.Attente(wait);

        private static void Sweep(DateTime now, TimeSpan forget)
        {
            if (_slots.Count < SweepAt) return;

            var gone = new List<string>();
            foreach (var pair in _slots)
            {
                lock (pair.Value)
                {
                    // Gone only once nothing about it matters any more: not blocked, step forgotten.
                    if (now >= pair.Value.BlockedUntil && now - pair.Value.Last >= forget) gone.Add(pair.Key);
                }
            }

            foreach (string key in gone) _slots.TryRemove(key, out _);
        }
    }

    /// <summary>Les réglages de l'anti-force brute à la connexion [A3], changeables dans le panel.</summary>
    public sealed class ReglagesConnexion : IDeclareReglages
    {
        public const string EssaisMax = "connexion.essais_max";
        public const string FenetreMinutes = "connexion.fenetre_minutes";
        public const string PaliersMinutes = "connexion.paliers_minutes";
        public const string OubliHeures = "connexion.oubli_heures";

        /// <summary>« 1, 5, 30 » → [1, 5, 30] ; null si ce n'est pas une liste de minutes qui ne baissent pas.</summary>
        public static List<int>? LirePaliers(string? texte)
        {
            var paliers = new List<int>();
            foreach (string morceau in (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(morceau, NumberStyles.None, CultureInfo.InvariantCulture, out int m) || m < 1 || m > 10_080) return null;
                if (paliers.Count > 0 && m < paliers[^1]) return null;
                paliers.Add(m);
            }
            return paliers.Count is >= 1 and <= 10 ? paliers : null;
        }

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(EssaisMax, "Connexion",
                "Mots de passe faux permis (par compte et par adresse) avant d'attendre.", 5, 1, 100) with
            {
                Dangereux = v => long.Parse(v, CultureInfo.InvariantCulture) > 20,
                PourquoiDangereux = "au-delà de 20 essais, on laisse deviner les mots de passe",
            };

            yield return Reglage.Nombre(FenetreMinutes, "Connexion",
                "Pendant combien de minutes les essais faux s'additionnent.", 15, 1, 1440);

            yield return Reglage.Texte(PaliersMinutes, "Connexion",
                "Attentes après chaque blocage, en minutes (la dernière se répète).", "1,5,30") with
            {
                Verifier = v => LirePaliers(v) is { } p ? string.Join(",", p) : null,
                Attendu = "des minutes séparées par des virgules, qui ne baissent pas (ex. 1,5,30)",
            };

            yield return Reglage.Nombre(OubliHeures, "Connexion",
                "Heures sans blocage avant de revenir à la première attente.", 24, 1, 720);
        }
    }
}
