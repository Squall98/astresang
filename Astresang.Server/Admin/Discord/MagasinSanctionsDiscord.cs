using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>Ce qu'une sanction fait sur Discord : bannir (le compte ne revient pas), exclure (muet le temps donné), expulser.</summary>
    public enum GenreSanctionDiscord { Ban, Exclusion, Expulsion }

    /// <summary>
    /// Où en est une sanction Discord. Le serveur la pose, le bot l'applique au tour suivant et dit s'il a pu :
    /// <list type="bullet">
    /// <item><c>attente</c> : le bot ne l'a pas encore appliquée ;</item>
    /// <item><c>faite</c> : appliquée sur Discord ;</item>
    /// <item><c>lever</c> : levée demandée (par le staff, ou fin d'un ban à durée) : le bot doit la défaire ;</item>
    /// <item><c>levee</c> : défaite sur Discord ; <c>annulee</c> : levée avant d'avoir été appliquée ;</item>
    /// <item><c>echec</c> : le bot n'a pas pu, après le nombre d'essais permis (son message dit pourquoi).</item>
    /// </list>
    /// </summary>
    public static class EtatSanctionDiscord
    {
        public const string Attente = "attente";
        public const string Faite = "faite";
        public const string Lever = "lever";
        public const string Levee = "levee";
        public const string Annulee = "annulee";
        public const string Echec = "echec";
    }

    /// <summary>Une sanction Discord (étape DP-24b, décision S7.23) : une ligne de la table <c>SanctionsDiscord</c> d'<c>auth.db</c>.</summary>
    public sealed record SanctionDiscord
    {
        public long Id { get; init; }
        public long Compte { get; init; }
        public string DiscordId { get; init; } = "";
        public GenreSanctionDiscord Genre { get; init; }

        /// <summary>Durée en minutes ; -1 : définitif (un ban seulement) ; 0 : sans durée (expulsion).</summary>
        public int Minutes { get; init; }

        public string Motif { get; init; } = "";
        public long ParCompte { get; init; }
        public string ParNom { get; init; } = "";
        public DateTime CreeLe { get; init; }
        public DateTime? FinLe { get; init; }

        /// <summary>Le bannissement du jeu posé dans la même action (« des deux côtés »), ou 0.</summary>
        public long Bannissement { get; init; }

        public string Etat { get; init; } = EtatSanctionDiscord.Attente;
        public int Essais { get; init; }
        public DateTime? FaiteLe { get; init; }
        public string Message { get; init; } = "";
        public DateTime? LeveeLe { get; init; }
        public string LeveePar { get; init; } = "";
        public string MotifLevee { get; init; } = "";

        /// <summary>Elle pèse encore sur Discord (ou va peser) : ni levée, ni finie, ni ratée.</summary>
        public bool EnCours(DateTime maintenant)
            => Etat is EtatSanctionDiscord.Attente or EtatSanctionDiscord.Faite
               && Genre != GenreSanctionDiscord.Expulsion
               && (FinLe == null || FinLe > maintenant);
    }

    /// <summary>
    /// La table des sanctions Discord dans <c>auth.db</c> (étape DP-24b). Rien ne s'efface : une sanction levée garde ses dates.
    /// </summary>
    public sealed class MagasinSanctionsDiscord
    {
        private readonly string _connexion;

        public MagasinSanctionsDiscord(string connexion)
        {
            _connexion = connexion;
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS SanctionsDiscord (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Compte INTEGER NOT NULL,
                    DiscordId TEXT NOT NULL,
                    Genre TEXT NOT NULL,
                    Minutes INTEGER NOT NULL,
                    Motif TEXT NOT NULL,
                    ParCompte INTEGER NOT NULL,
                    ParNom TEXT NOT NULL,
                    CreeLe TEXT NOT NULL,
                    FinLe TEXT,
                    Bannissement INTEGER NOT NULL DEFAULT 0,
                    Etat TEXT NOT NULL,
                    Essais INTEGER NOT NULL DEFAULT 0,
                    FaiteLe TEXT,
                    Message TEXT NOT NULL DEFAULT '',
                    LeveeLe TEXT,
                    LeveePar TEXT NOT NULL DEFAULT '',
                    MotifLevee TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS IX_SanctionsDiscord_Compte ON SanctionsDiscord(Compte);
                CREATE INDEX IF NOT EXISTS IX_SanctionsDiscord_Etat ON SanctionsDiscord(Etat);";
            t.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        internal static string Date(DateTime d) => d.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        private static DateTime? DateLue(object o)
            => o is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : null;

        public static string Nom(GenreSanctionDiscord g) => g switch
        {
            GenreSanctionDiscord.Ban => "ban",
            GenreSanctionDiscord.Exclusion => "exclusion",
            _ => "expulsion",
        };

        public static GenreSanctionDiscord? Genre(string? nom) => (nom ?? "").Trim().ToLowerInvariant() switch
        {
            "ban" or "bannissement" => GenreSanctionDiscord.Ban,
            "exclusion" or "mute" or "timeout" => GenreSanctionDiscord.Exclusion,
            "expulsion" or "kick" => GenreSanctionDiscord.Expulsion,
            _ => null,
        };

        public long Ajouter(SanctionDiscord s)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"INSERT INTO SanctionsDiscord (Compte, DiscordId, Genre, Minutes, Motif, ParCompte, ParNom, CreeLe, FinLe, Bannissement, Etat)
                                VALUES ($compte, $discord, $genre, $minutes, $motif, $par, $parNom, $cree, $fin, $ban, $etat) RETURNING Id";
            cmd.Parameters.AddWithValue("$compte", s.Compte);
            cmd.Parameters.AddWithValue("$discord", s.DiscordId);
            cmd.Parameters.AddWithValue("$genre", Nom(s.Genre));
            cmd.Parameters.AddWithValue("$minutes", s.Minutes);
            cmd.Parameters.AddWithValue("$motif", s.Motif);
            cmd.Parameters.AddWithValue("$par", s.ParCompte);
            cmd.Parameters.AddWithValue("$parNom", s.ParNom);
            cmd.Parameters.AddWithValue("$cree", Date(s.CreeLe));
            cmd.Parameters.AddWithValue("$fin", s.FinLe is { } f ? Date(f) : DBNull.Value);
            cmd.Parameters.AddWithValue("$ban", s.Bannissement);
            cmd.Parameters.AddWithValue("$etat", s.Etat);
            return (long)cmd.ExecuteScalar()!;
        }

        public SanctionDiscord? Lire(long id)
        {
            var l = Requete("WHERE Id = $id", ("$id", id));
            return l.Count > 0 ? l[0] : null;
        }

        public IReadOnlyList<SanctionDiscord> DuCompte(long compte) => Requete("WHERE Compte = $c ORDER BY Id DESC", ("$c", compte));

        public IReadOnlyList<SanctionDiscord> Dernieres(int combien)
            => Requete("ORDER BY Id DESC LIMIT $n", ("$n", Math.Clamp(combien, 1, 1000)));

        /// <summary>Ce que le bot a à faire : appliquer (<c>attente</c>) ou défaire (<c>lever</c>), les plus vieilles d'abord.</summary>
        public IReadOnlyList<SanctionDiscord> AFaire(int combien)
            => Requete("WHERE Etat IN ('attente', 'lever') ORDER BY Id LIMIT $n", ("$n", Math.Clamp(combien, 1, 100)));

        /// <summary>Les bans à durée, appliqués, dont la fin est passée : ils deviennent « à lever » (un ban Discord n'a pas de fin à lui).</summary>
        public int LeverLesBansFinis(DateTime maintenant, string par)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"UPDATE SanctionsDiscord SET Etat = 'lever', Essais = 0, LeveePar = $par
                                WHERE Etat = 'faite' AND Genre = 'ban' AND FinLe IS NOT NULL AND FinLe <= $le";
            cmd.Parameters.AddWithValue("$le", Date(maintenant));
            cmd.Parameters.AddWithValue("$par", par);
            return cmd.ExecuteNonQuery();
        }

        /// <summary>Change l'état seulement s'il vaut encore <paramref name="attendu"/> (deux gestes en même temps : un seul passe).</summary>
        public bool Changer(long id, string attendu, string etat, int essais, DateTime? faiteLe, string message,
                            DateTime? leveeLe = null, string? leveePar = null, string? motifLevee = null)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"UPDATE SanctionsDiscord SET Etat = $etat, Essais = $essais, FaiteLe = COALESCE($faite, FaiteLe), Message = $message,
                                       LeveeLe = COALESCE($levee, LeveeLe), LeveePar = COALESCE($par, LeveePar), MotifLevee = COALESCE($motifL, MotifLevee)
                                WHERE Id = $id AND Etat = $attendu";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$attendu", attendu);
            cmd.Parameters.AddWithValue("$etat", etat);
            cmd.Parameters.AddWithValue("$essais", essais);
            cmd.Parameters.AddWithValue("$faite", faiteLe is { } f ? Date(f) : DBNull.Value);
            cmd.Parameters.AddWithValue("$message", message);
            cmd.Parameters.AddWithValue("$levee", leveeLe is { } l ? Date(l) : DBNull.Value);
            cmd.Parameters.AddWithValue("$par", (object?)leveePar ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$motifL", (object?)motifLevee ?? DBNull.Value);
            return cmd.ExecuteNonQuery() > 0;
        }

        public int Compter(string etat)
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM SanctionsDiscord WHERE Etat = $e";
            cmd.Parameters.AddWithValue("$e", etat);
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        private List<SanctionDiscord> Requete(string fin, params (string Nom, object Valeur)[] parametres)
        {
            var l = new List<SanctionDiscord>();
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"SELECT Id, Compte, DiscordId, Genre, Minutes, Motif, ParCompte, ParNom, CreeLe, FinLe, Bannissement, Etat, Essais,
                                       FaiteLe, Message, LeveeLe, LeveePar, MotifLevee FROM SanctionsDiscord " + fin;
            foreach (var (nom, valeur) in parametres) cmd.Parameters.AddWithValue(nom, valeur);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                l.Add(new SanctionDiscord
                {
                    Id = r.GetInt64(0),
                    Compte = r.GetInt64(1),
                    DiscordId = r.GetString(2),
                    Genre = Genre(r.GetString(3)) ?? GenreSanctionDiscord.Ban,
                    Minutes = r.GetInt32(4),
                    Motif = r.GetString(5),
                    ParCompte = r.GetInt64(6),
                    ParNom = r.GetString(7),
                    CreeLe = DateLue(r.GetValue(8)) ?? DateTime.MinValue,
                    FinLe = DateLue(r.GetValue(9)),
                    Bannissement = r.GetInt64(10),
                    Etat = r.GetString(11),
                    Essais = r.GetInt32(12),
                    FaiteLe = DateLue(r.GetValue(13)),
                    Message = r.GetString(14),
                    LeveeLe = DateLue(r.GetValue(15)),
                    LeveePar = r.GetString(16),
                    MotifLevee = r.GetString(17),
                });
            }
            return l;
        }
    }
}
