using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>Un module d'un bot, tel que le bot le dit à chaque tour.</summary>
    public sealed record ModuleBot(string Nom, string Description, bool Allume);

    /// <summary>Ce qu'on sait d'un bot : son dernier tour et ses modules à ce moment.</summary>
    public sealed record PassageBot(string Identite, DateTime VuLe, IReadOnlyList<ModuleBot> Modules, bool Sanctions);

    /// <summary>Une demande du PanelBot : allumer ou éteindre un module d'un bot. Le bot l'applique à son tour suivant.</summary>
    public sealed record DemandeModuleBot
    {
        public long Id { get; init; }
        public string Identite { get; init; } = "";
        public string Nom { get; init; } = "";
        public bool Allume { get; init; }
        public DateTime DemandeLe { get; init; }
        public string ParNom { get; init; } = "";
        public DateTime? FaiteLe { get; init; }
        public bool? Reussie { get; init; }
        public string Message { get; init; } = "";
    }

    /// <summary>
    /// Les bots Discord vus du serveur (étape DP-24b, panel du bot S7.20 et S7.21) : leur dernier tour (en mémoire : le bot
    /// le redit toutes les quelques secondes) et les demandes de modules du PanelBot (table <c>DemandesModulesBot</c> d'<c>auth.db</c>,
    /// rien ne s'efface). Les identités connues sont celles du bot : <c>heraut</c> et <c>sentinelle</c>.
    /// </summary>
    public sealed class EtatBots
    {
        public static readonly IReadOnlyList<string> Identites = new[] { "heraut", "sentinelle" };

        /// <summary>Les modules qui portent le lien avec le serveur : les éteindre depuis le PanelBot couperait le PanelBot lui-même.</summary>
        public static readonly IReadOnlySet<string> ModulesDeLiaison = new HashSet<string>(StringComparer.Ordinal) { "Serveur", "SanctionsServeur" };

        private readonly string _connexion;
        private readonly Func<DateTime> _horloge;
        private readonly Dictionary<string, PassageBot> _passages = new(StringComparer.Ordinal);

        public EtatBots(string connexion, Func<DateTime>? horloge = null)
        {
            _connexion = connexion;
            _horloge = horloge ?? (() => DateTime.UtcNow);
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS DemandesModulesBot (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Identite TEXT NOT NULL,
                    Nom TEXT NOT NULL,
                    Allume INTEGER NOT NULL,
                    DemandeLe TEXT NOT NULL,
                    ParCompte INTEGER NOT NULL,
                    ParNom TEXT NOT NULL,
                    FaiteLe TEXT,
                    Reussie INTEGER,
                    Message TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS IX_DemandesModulesBot_Attente ON DemandesModulesBot(Identite, FaiteLe);";
            t.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        private static string Date(DateTime d) => MagasinSanctionsDiscord.Date(d);

        private static DateTime? DateLue(object o)
            => o is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : null;

        public static bool IdentiteValide(string? identite) => identite != null && Identites.Contains(identite);

        /// <summary>Le bot vient de passer : on garde ses modules (au plus 64, noms et descriptions bornés).</summary>
        public void Noter(string identite, IEnumerable<ModuleBot> modules, bool sanctions)
        {
            var liste = modules.Where(m => m.Nom.Length is > 0 and <= 60).Take(64)
                .Select(m => m with { Description = PorteBot.Court(m.Description, 200) }).ToList();
            lock (_passages) _passages[identite] = new PassageBot(identite, _horloge(), liste, sanctions);
        }

        public PassageBot? Passage(string identite)
        {
            lock (_passages) return _passages.TryGetValue(identite, out var p) ? p : null;
        }

        public IReadOnlyList<PassageBot> Passages()
        {
            lock (_passages) return _passages.Values.OrderBy(p => p.Identite, StringComparer.Ordinal).ToList();
        }

        public long Demander(string identite, string nom, bool allume, long parCompte, string parNom)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"INSERT INTO DemandesModulesBot (Identite, Nom, Allume, DemandeLe, ParCompte, ParNom)
                                VALUES ($i, $n, $a, $le, $par, $parNom) RETURNING Id";
            cmd.Parameters.AddWithValue("$i", identite);
            cmd.Parameters.AddWithValue("$n", nom);
            cmd.Parameters.AddWithValue("$a", allume ? 1 : 0);
            cmd.Parameters.AddWithValue("$le", Date(_horloge()));
            cmd.Parameters.AddWithValue("$par", parCompte);
            cmd.Parameters.AddWithValue("$parNom", parNom);
            return (long)cmd.ExecuteScalar()!;
        }

        /// <summary>Les demandes pas encore faites de ce bot, les plus vieilles d'abord.</summary>
        public IReadOnlyList<DemandeModuleBot> EnAttente(string identite) => Lire("WHERE Identite = $i AND FaiteLe IS NULL ORDER BY Id LIMIT 20", ("$i", identite));

        public IReadOnlyList<DemandeModuleBot> Dernieres(int combien) => Lire("ORDER BY Id DESC LIMIT $n", ("$n", Math.Clamp(combien, 1, 200)));

        public DemandeModuleBot? LireDemande(long id)
        {
            var l = Lire("WHERE Id = $id", ("$id", id));
            return l.Count > 0 ? l[0] : null;
        }

        /// <summary>Ce que le bot a fait d'une demande ; une fois seulement, et seulement par le bot visé.</summary>
        public bool Rapporter(long id, string identite, bool reussie, string message)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE DemandesModulesBot SET FaiteLe = $le, Reussie = $r, Message = $m WHERE Id = $id AND Identite = $i AND FaiteLe IS NULL";
            cmd.Parameters.AddWithValue("$le", Date(_horloge()));
            cmd.Parameters.AddWithValue("$r", reussie ? 1 : 0);
            cmd.Parameters.AddWithValue("$m", PorteBot.Court(message, 300));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$i", identite);
            return cmd.ExecuteNonQuery() > 0;
        }

        private List<DemandeModuleBot> Lire(string fin, params (string Nom, object Valeur)[] parametres)
        {
            var l = new List<DemandeModuleBot>();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Id, Identite, Nom, Allume, DemandeLe, ParNom, FaiteLe, Reussie, Message FROM DemandesModulesBot " + fin;
            foreach (var (nom, valeur) in parametres) cmd.Parameters.AddWithValue(nom, valeur);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                l.Add(new DemandeModuleBot
                {
                    Id = r.GetInt64(0), Identite = r.GetString(1), Nom = r.GetString(2), Allume = r.GetInt64(3) != 0,
                    DemandeLe = DateLue(r.GetValue(4)) ?? DateTime.MinValue, ParNom = r.GetString(5), FaiteLe = DateLue(r.GetValue(6)),
                    Reussie = r.IsDBNull(7) ? null : r.GetInt64(7) != 0, Message = r.GetString(8),
                });
            }
            return l;
        }
    }
}
