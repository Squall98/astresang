using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.CombatsGroupe
{
    /// <summary>
    /// L'option de groupe « rejoindre automatiquement les combats du groupe » (étape D1b-246), comme
    /// l'officiel : un membre qui l'a cochée entre d'office dans le combat qu'un membre de son groupe
    /// engage sur la même carte ; les autres rejoignent par l'épée (<see cref="RejoindreCombat"/>).
    /// Le choix est gardé par personnage, en base (table <c>CombatsGroupeAuto</c>).
    /// </summary>
    /// <remarks>
    /// Lu dans le client 3.6.10.11 (Core.UILogic.Party.PartyMember.ToggleAutoJoinValueChanged, ffd, ffl ;
    /// noms officiels de <c>datos/nombres_reales_3.6.10.10.tsv</c>, rangés sous Protocol.Party) :
    /// <list type="bullet">
    /// <item>C→S <c>ilf</c> FightAutoJoinActivationRequest (vide) : la case cochée dans le cadre du groupe.</item>
    /// <item>C→S <c>int</c> FightAutoJoinDeactivationRequest (vide) : la case décochée.</item>
    /// <item>S→C <c>ilc</c> { f1 : le membre } : il a activé l'option (le client allume sa case, ou son
    /// icône sur la ligne d'un autre membre).</item>
    /// <item>S→C <c>ijy</c> { f1 : le membre } : il l'a désactivée.</item>
    /// </list>
    /// Le client garde aussi la case dans ses options locales ; le serveur reste la référence.
    /// </remarks>
    public static class RejoindreAutomatique
    {
        public const string OpActiver = "ilf", OpDesactiver = "int", OpActive = "ilc", OpDesactive = "ijy";

        // ─── La base ────────────────────────────────────────────────────────────────────

        /// <summary>Pour les tests : une autre base (null : celle du monde).</summary>
        internal static string? ConnexionForcee { get; set; }

        private static string Connexion => ConnexionForcee ?? DatabaseManager.WorldConnectionString;

        private static readonly ConcurrentDictionary<long, bool> _cache = new();
        private static readonly object Verrou = new();
        private static string? _tablePrete;

        private static SqliteConnection Ouvrir()
        {
            var cx = new SqliteConnection(Connexion);
            cx.Open();
            lock (Verrou)
            {
                if (_tablePrete != Connexion)
                {
                    using var cmd = cx.CreateCommand();
                    cmd.CommandText = "CREATE TABLE IF NOT EXISTS CombatsGroupeAuto (" +
                                      "CharacterId INTEGER PRIMARY KEY, Actif INTEGER NOT NULL DEFAULT 0, Quand TEXT);";
                    cmd.ExecuteNonQuery();
                    _tablePrete = Connexion;
                    _cache.Clear();
                }
            }
            return cx;
        }

        /// <summary>Ce personnage a-t-il coché l'option ? Non par défaut (comme l'officiel).</summary>
        public static bool Coche(long perso)
        {
            if (perso <= 0) return false;
            if (_cache.TryGetValue(perso, out bool v) && _tablePrete == Connexion) return v;
            try
            {
                using var cx = Ouvrir();
                using var cmd = cx.CreateCommand();
                cmd.CommandText = "SELECT Actif FROM CombatsGroupeAuto WHERE CharacterId=$p";
                cmd.Parameters.AddWithValue("$p", perso);
                v = cmd.ExecuteScalar() is long n && n != 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Groupe] Option « rejoindre automatiquement » de {perso} illisible : {ex.Message}");
                return false;
            }
            _cache[perso] = v;
            return v;
        }

        /// <summary>Garde le choix du personnage. Vrai si écrit.</summary>
        public static bool Changer(long perso, bool actif)
        {
            if (perso <= 0) return false;
            try
            {
                using var cx = Ouvrir();
                using var cmd = cx.CreateCommand();
                cmd.CommandText = "INSERT INTO CombatsGroupeAuto (CharacterId, Actif, Quand) VALUES ($p, $a, $q) " +
                                  "ON CONFLICT(CharacterId) DO UPDATE SET Actif=excluded.Actif, Quand=excluded.Quand";
                cmd.Parameters.AddWithValue("$p", perso);
                cmd.Parameters.AddWithValue("$a", actif ? 1 : 0);
                cmd.Parameters.AddWithValue("$q", DateTime.UtcNow.ToString("o"));
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Groupe] Option « rejoindre automatiquement » de {perso} non gardée : {ex.Message}");
                return false;
            }
            _cache[perso] = actif;
            return true;
        }

        /// <summary>
        /// Ce membre entre-t-il d'office dans le combat d'un membre de son groupe ? Oui s'il a coché
        /// l'option, ou si le serveur force l'entrée de tout le groupe (<c>combats_groupe.actif</c>,
        /// non par défaut). Code pur, testé.
        /// </summary>
        public static bool EntreDOffice(bool forceParLeServeur, bool coche) => forceParLeServeur || coche;

        // ─── Ce que voit le client ─────────────────────────────────────────────────────

        internal static byte[] Etat(long membre, bool actif)
            => ConnectionProtocol.Push(actif ? OpActive : OpDesactive, Pb.New().Var(1, membre).Build());

        /// <summary>Les sessions du groupe de ce personnage (lui compris), ou lui seul sans groupe.</summary>
        private static IEnumerable<GameSession> GroupeDe(long perso)
        {
            var party = Managers.Parties.Of(perso);
            IEnumerable<long> ids = party != null && Managers.Parties.IsInParty(perso)
                ? Managers.Parties.MembersOf(party)
                : new[] { perso };
            foreach (long id in ids.Distinct())
                if (SessionRegistry.FindByCharacter(id) is { } s) yield return s;
        }

        /// <summary>La case cochée ou décochée par le joueur.</summary>
        public static async Task ChoisirAsync(GameSession s, bool actif)
        {
            long moi = s.CharacterId;
            if (moi <= 0) return;
            Changer(moi, actif);
            Console.WriteLine($"[Groupe] {s.State.CharacterName} ({moi}) {(actif ? "active" : "désactive")} « rejoindre automatiquement les combats du groupe ».");
            byte[] trame = Etat(moi, actif);
            foreach (var autre in GroupeDe(moi))
            {
                try { await autre.SendAsync(trame); }
                catch (Exception ex) { Program.LogDebug($"[Groupe] État de l'option non envoyé à {autre.CharacterId} : {ex.Message}"); }
            }
        }

        /// <summary>
        /// Quelqu'un vient d'entrer dans le groupe : il voit les cases de ceux qui l'ont cochée, et les
        /// autres voient la sienne s'il l'a cochée.
        /// </summary>
        public static async Task AnnoncerEntreeAsync(long nouveau)
        {
            var party = Managers.Parties.Of(nouveau);
            if (party == null) return;
            var lui = SessionRegistry.FindByCharacter(nouveau);
            foreach (long id in Managers.Parties.MembersOf(party))
            {
                if (!Coche(id)) continue;
                try
                {
                    if (id == nouveau)
                    {
                        byte[] trame = Etat(id, true);
                        foreach (var s in GroupeDe(id)) await s.SendAsync(trame);
                    }
                    else if (lui != null) await lui.SendAsync(Etat(id, true));
                }
                catch (Exception ex) { Program.LogDebug($"[Groupe] État de l'option de {id} non envoyé : {ex.Message}"); }
            }
        }

        /// <summary>Pour les tests.</summary>
        internal static void Oublier() { _cache.Clear(); _tablePrete = null; }
    }

    /// <summary>Les routes de la case « rejoindre automatiquement les combats du groupe ».</summary>
    internal sealed class RoutesRejoindreAutomatique : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(RejoindreAutomatique.OpActiver,
                "groupe : rejoindre automatiquement les combats du groupe (FightAutoJoinActivationRequest)",
                c => RejoindreAutomatique.ChoisirAsync(c.Session, true));
            yield return new RouteMessage(RejoindreAutomatique.OpDesactiver,
                "groupe : ne plus rejoindre automatiquement les combats du groupe (FightAutoJoinDeactivationRequest)",
                c => RejoindreAutomatique.ChoisirAsync(c.Session, false));
        }
    }
}
