using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using TextesRestrictions = Astresang.Server.Comptes.TextesRestrictions;

namespace Astresang.Server.Admin
{
    /// <summary>Ce qui pèse sur un compte.</summary>
    public enum GenreRestriction
    {
        /// <summary>24 h sans échange ni HDV après un changement d'email ou de mot de passe non confirmé par la 2FA [A11].</summary>
        DelaiSensible,

        /// <summary>1 h sans action à risque après 3 PIN ou codes email faux ; le jeu reste jouable [RF.15].</summary>
        GelRisque,

        /// <summary>Compte gelé : connexion possible pour lire le motif, mais ni parler, ni échanger, ni vendre [S7.35].</summary>
        CompteGele,

        /// <summary>Muet : seulement le chat (anti-flood et sanctions, étapes DP-19 et DP-21).</summary>
        Muet,

        /// <summary>
        /// Muet dans les canaux publics (général, commerce, recrutement) : messages privés, guilde, groupe
        /// et équipe restent ouverts. Le premier malus de l'échelle [S5.68], posé par une sanction (DP-21).
        /// </summary>
        MuetPublic,

        /// <summary>
        /// Un objet du compte existe en double (étape DP-27) : ni vente ni échange tant que le staff n'a pas vérifié et
        /// débloqué [C2, S4.23]. Posé par <c>Admin\JournalActions\Doublons.cs</c> ; rien n'est supprimé ni banni.
        /// </summary>
        DoublonGele,
    }

    /// <summary>Ce que le jeu demande la permission de faire.</summary>
    /// <remarks><see cref="ParlerPublic"/> : parler dans un canal public (le chat le demande en plus de <see cref="Parler"/>).</remarks>
    public enum ActionControlee { Parler, Echanger, Hdv, ModeMarchand, JeterDetruire, SupprimerPersonnage, DepenserOgrines, ParlerPublic }

    public sealed record Restriction(long Id, long Compte, GenreRestriction Genre, DateTime Debut, DateTime? Fin,
                                     string Motif, string Source);

    /// <summary>La réponse : permis, ou la restriction qui l'interdit.</summary>
    public sealed record VerdictRestriction(bool Permis, Restriction? Cause = null)
    {
        public static readonly VerdictRestriction Oui = new(true);

        /// <summary>Le texte pour le joueur, dans sa langue.</summary>
        public string Message(string? langue, DateTime maintenant) => Permis ? "" : Restrictions.Texte(Cause, langue, maintenant);
    }

    /// <summary>
    /// Le point unique pour savoir si un compte a le droit de faire quelque chose. Le jeu l'appelle
    /// (<c>GardeTransactions</c> en D1b-02, le chat en DP-19, les doublons en DP-27 : <see cref="GenreRestriction.DoublonGele"/>) ; le site lit
    /// <see cref="Actives"/> pour montrer le motif. Rien n'est effacé : une restriction levée garde sa ligne.
    /// </summary>
    public sealed class Restrictions
    {
        /// <summary>Le magasin du serveur ; null tant que la base n'est pas ouverte (outils, tests).</summary>
        public static Restrictions? Actuel { get; set; }

        /// <summary>Ce que chaque restriction interdit. Un seul endroit à changer.</summary>
        private static readonly Dictionary<GenreRestriction, ActionControlee[]> Interdit = new()
        {
            [GenreRestriction.DelaiSensible] = new[] { ActionControlee.Echanger, ActionControlee.Hdv, ActionControlee.ModeMarchand },
            [GenreRestriction.GelRisque] = new[]
            {
                ActionControlee.Echanger, ActionControlee.Hdv, ActionControlee.ModeMarchand, ActionControlee.JeterDetruire,
                ActionControlee.SupprimerPersonnage, ActionControlee.DepenserOgrines,
            },
            [GenreRestriction.CompteGele] = new[]
            {
                ActionControlee.Parler, ActionControlee.Echanger, ActionControlee.Hdv, ActionControlee.ModeMarchand,
                ActionControlee.ParlerPublic,
            },
            [GenreRestriction.Muet] = new[] { ActionControlee.Parler, ActionControlee.ParlerPublic },
            [GenreRestriction.MuetPublic] = new[] { ActionControlee.ParlerPublic },
            [GenreRestriction.DoublonGele] = new[] { ActionControlee.Echanger, ActionControlee.Hdv, ActionControlee.ModeMarchand },
        };

        private readonly string _conexion;
        private readonly Func<DateTime> _maintenant;

        public Restrictions(string conexion, Func<DateTime>? horloge = null)
        {
            _conexion = conexion;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
        }

        /// <summary>Raccourci pour le jeu. Sans magasin, rien n'est interdit (outils, tests qui n'en parlent pas).</summary>
        public static VerdictRestriction Verifier(long compte, ActionControlee action)
            => Actuel?.Controler(compte, action) ?? VerdictRestriction.Oui;

        public VerdictRestriction Controler(long compte, ActionControlee action)
        {
            try
            {
                // Plusieurs peuvent courir à la fois (D1b-130) : on montre celle qui tient le plus longtemps.
                var cause = Actives(compte).Where(r => Interdit[r.Genre].Contains(action))
                                           .OrderByDescending(r => r.Fin ?? DateTime.MaxValue).FirstOrDefault();
                return cause == null ? VerdictRestriction.Oui : new VerdictRestriction(false, cause);
            }
            catch (Exception ex)
            {
                // Base en panne : on laisse parler, on ne laisse pas sortir d'objet ni de kamas.
                Console.WriteLine($"[Restrictions] Compte {compte}, {action} : {ex.Message}");
                return new VerdictRestriction(action == ActionControlee.Parler);
            }
        }

        public List<Restriction> Actives(long compte)
        {
            string maintenant = Date(_maintenant());
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Id, Compte, Genre, Debut, Fin, Motif, Source FROM Restrictions
                              WHERE Compte = $c AND LeveeLe IS NULL AND (Fin IS NULL OR Fin > $m) ORDER BY Id;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$m", maintenant);
            return Lire(q);
        }

        public List<Restriction> Toutes(long compte, int combien = 100)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Id, Compte, Genre, Debut, Fin, Motif, Source FROM Restrictions
                              WHERE Compte = $c ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", combien);
            return Lire(q);
        }

        /// <summary>
        /// Pose une restriction ; sans <paramref name="duree"/>, jusqu'à ce qu'on la lève. S'il y en
        /// a déjà une du même genre, elle est prolongée si la nouvelle va plus loin, jamais raccourcie :
        /// rejouer un gel ne peut pas en sortir plus tôt.
        /// <para>Un muet ou un gel posé par une décision de l'IA de modération garde sa propre ligne : le lever ne lève
        /// que lui (D1b-130, INV-147).</para>
        /// </summary>
        public Restriction Poser(long compte, GenreRestriction genre, TimeSpan? duree, string motif, string source)
        {
            DateTime maintenant = _maintenant();
            DateTime? fin = duree.HasValue ? maintenant + duree.Value : null;
            using var c = Ouvrir();
            using var transaction = c.BeginTransaction(deferred: false);

            using (var existe = c.CreateCommand())
            {
                existe.Transaction = transaction;
                string memeLigne = "";
                if (genre is GenreRestriction.Muet or GenreRestriction.MuetPublic or GenreRestriction.CompteGele)
                {
                    if ((source ?? "").StartsWith(SourceIA, StringComparison.Ordinal))
                    {
                        memeLigne = " AND Source = $s";
                        existe.Parameters.AddWithValue("$s", source);
                    }
                    else memeLigne = $" AND Source NOT LIKE '{SourceIA}%'";
                }
                existe.CommandText = @"SELECT Id, Fin FROM Restrictions
                                       WHERE Compte = $c AND Genre = $g AND LeveeLe IS NULL AND (Fin IS NULL OR Fin > $m)" + memeLigne + " LIMIT 1;";
                existe.Parameters.AddWithValue("$c", compte);
                existe.Parameters.AddWithValue("$g", genre.ToString());
                existe.Parameters.AddWithValue("$m", Date(maintenant));
                using var lu = existe.ExecuteReader();
                if (lu.Read())
                {
                    long id = lu.GetInt64(0);
                    DateTime? finLue = lu.IsDBNull(1) ? null : LireDate(lu.GetString(1));
                    lu.Close();
                    DateTime? gardee = finLue == null || fin == null ? null : (finLue > fin ? finLue : fin);
                    using var prolonger = c.CreateCommand();
                    prolonger.Transaction = transaction;
                    prolonger.CommandText = "UPDATE Restrictions SET Fin = $f, Motif = $mo WHERE Id = $i;";
                    prolonger.Parameters.AddWithValue("$f", gardee.HasValue ? Date(gardee.Value) : DBNull.Value);
                    prolonger.Parameters.AddWithValue("$mo", motif ?? "");
                    prolonger.Parameters.AddWithValue("$i", id);
                    prolonger.ExecuteNonQuery();
                    transaction.Commit();
                    return new Restriction(id, compte, genre, maintenant, gardee, motif ?? "", source ?? "");
                }
            }

            using var ajouter = c.CreateCommand();
            ajouter.Transaction = transaction;
            ajouter.CommandText = @"INSERT INTO Restrictions (Compte, Genre, Debut, Fin, Motif, Source)
                                    VALUES ($c, $g, $d, $f, $mo, $s); SELECT last_insert_rowid();";
            ajouter.Parameters.AddWithValue("$c", compte);
            ajouter.Parameters.AddWithValue("$g", genre.ToString());
            ajouter.Parameters.AddWithValue("$d", Date(maintenant));
            ajouter.Parameters.AddWithValue("$f", fin.HasValue ? Date(fin.Value) : DBNull.Value);
            ajouter.Parameters.AddWithValue("$mo", motif ?? "");
            ajouter.Parameters.AddWithValue("$s", source ?? "");
            long nouvelle = (long)ajouter.ExecuteScalar()!;
            transaction.Commit();
            ActivityJournal.Current.Write("compte.restriction", compte, details: new { genre = genre.ToString(), fin, source });
            return new Restriction(nouvelle, compte, genre, maintenant, fin, motif ?? "", source ?? "");
        }

        /// <summary>Le début de la source des décisions de l'IA de modération, qui se lèvent une par une (une constante du code).</summary>
        private const string SourceIA = "mjia:";
        internal static string SourceDecision(long id) => SourceIA + id;

        internal Restriction? ReconcilierEtLever(long compte, string source, IReadOnlyList<Restriction> attendues,
                                                  string qui, out List<GenreRestriction> levees)
        {
            levees = new List<GenreRestriction>();
            DateTime maintenant = _maintenant();
            using var c = Ouvrir();
            using var transaction = c.BeginTransaction(deferred: false);
            List<Restriction> historique;
            List<Restriction> actives;
            using (var q = c.CreateCommand())
            {
                q.Transaction = transaction;
                q.CommandText = @"SELECT Id, Compte, Genre, Debut, Fin, Motif, Source FROM Restrictions
                                  WHERE Compte = $c;";
                q.Parameters.AddWithValue("$c", compte);
                historique = Lire(q);
                q.CommandText = @"SELECT Id, Compte, Genre, Debut, Fin, Motif, Source FROM Restrictions
                                  WHERE Compte = $c AND LeveeLe IS NULL AND (Fin IS NULL OR Fin > $m);";
                q.Parameters.AddWithValue("$m", Date(maintenant));
                actives = Lire(q);
            }

            foreach (var attendue in attendues)
            {
                if (attendue.Fin <= maintenant ||
                    historique.Any(r => r.Genre == attendue.Genre && r.Source == attendue.Source)) continue;

                // V268 gardait la source de la première ligne qu'elle prolongeait. Une ligne manuelle
                // ou plusieurs lignes compatibles ne permettent pas d'établir ce lien.
                var candidates = actives.Where(r => r.Genre == attendue.Genre && r.Debut <= attendue.Debut
                    && (r.Fin == null || (attendue.Fin != null && r.Fin >= attendue.Fin))).ToList();
                if (candidates.Count != 1 || !attendues.Any(r => r.Source == candidates[0].Source && r.Genre == attendue.Genre))
                    return attendue;

                using var ajouter = c.CreateCommand();
                ajouter.Transaction = transaction;
                ajouter.CommandText = @"INSERT INTO Restrictions (Compte, Genre, Debut, Fin, Motif, Source)
                                        VALUES ($c, $g, $d, $f, $mo, $s);";
                ajouter.Parameters.AddWithValue("$c", compte);
                ajouter.Parameters.AddWithValue("$g", attendue.Genre.ToString());
                ajouter.Parameters.AddWithValue("$d", Date(attendue.Debut));
                ajouter.Parameters.AddWithValue("$f", attendue.Fin is { } fin ? Date(fin) : DBNull.Value);
                ajouter.Parameters.AddWithValue("$mo", attendue.Motif);
                ajouter.Parameters.AddWithValue("$s", attendue.Source);
                ajouter.ExecuteNonQuery();
            }

            foreach (var genre in new[] { GenreRestriction.Muet, GenreRestriction.CompteGele })
                if (Lever(c, transaction, compte, genre, qui, source, saufIA: false) > 0) levees.Add(genre);
            transaction.Commit();
            foreach (var genre in levees)
                ActivityJournal.Current.Write("compte.restriction_levee", compte, details: new { genre = genre.ToString(), qui });
            return null;
        }

        /// <summary>
        /// Lève les restrictions de ce genre ; avec <paramref name="source"/>, seulement celle que cette décision a posée ;
        /// avec <paramref name="saufIA"/>, sans toucher à ce que l'IA a posé (S7.36 : le staff tranche celles-là à part).
        /// Le nombre levé.
        /// </summary>
        public int Lever(long compte, GenreRestriction genre, string qui, string? source = null, bool saufIA = false)
        {
            using var c = Ouvrir();
            int levees = Lever(c, null, compte, genre, qui, source, saufIA);
            if (levees > 0) ActivityJournal.Current.Write("compte.restriction_levee", compte, details: new { genre = genre.ToString(), qui });
            return levees;
        }

        private int Lever(SqliteConnection c, SqliteTransaction? transaction, long compte, GenreRestriction genre,
                          string qui, string? source, bool saufIA)
        {
            using var u = c.CreateCommand();
            u.Transaction = transaction;
            u.CommandText = @"UPDATE Restrictions SET LeveeLe = $m, LeveePar = $q
                              WHERE Compte = $c AND Genre = $g AND LeveeLe IS NULL AND (Fin IS NULL OR Fin > $m)
                                AND ($s IS NULL OR Source = $s)" + (saufIA ? $" AND Source NOT LIKE '{SourceIA}%'" : "") + ";";
            u.Parameters.AddWithValue("$s", (object?)source ?? DBNull.Value);
            u.Parameters.AddWithValue("$m", Date(_maintenant()));
            u.Parameters.AddWithValue("$q", qui ?? "");
            u.Parameters.AddWithValue("$c", compte);
            u.Parameters.AddWithValue("$g", genre.ToString());
            return u.ExecuteNonQuery();
        }

        /// <summary>
        /// Le texte d'une restriction. Le motif du staff va tel quel ; aucun texte ne dit « comment en sortir » à un voleur.
        /// Les phrases sont dans <c>datos\comptes\textes_restrictions.json</c> (DP-34), le code garde le repli.
        /// </summary>
        public static string Texte(Restriction? r, string? langue, DateTime maintenant)
        {
            if (r == null) return TextesRestrictions.Get(langue, TextesRestrictions.Generique);
            // Un muet sans fin (la mise en attente de la MJ-IA, D4-24) n'a pas de temps qui reste : il dit qu'il attend le staff.
            if (r.Genre == GenreRestriction.Muet && !r.Fin.HasValue) return ModerationIA.TextesModerationIA.Attente(langue, r.Motif ?? "");

            string reste = r.Fin.HasValue ? Reste(r.Fin.Value - maintenant, langue) : "";
            string cle = r.Genre switch
            {
                GenreRestriction.DelaiSensible => TextesRestrictions.DelaiSensible,
                GenreRestriction.GelRisque => TextesRestrictions.GelRisque,
                GenreRestriction.CompteGele => TextesRestrictions.CompteGele,
                GenreRestriction.MuetPublic => TextesRestrictions.MuetPublic,
                GenreRestriction.DoublonGele => TextesRestrictions.DoublonGele,
                _ => TextesRestrictions.Muet,
            };
            return TextesRestrictions.Get(langue, cle, reste, r.Motif ?? "");
        }

        private static string Reste(TimeSpan t, string? langue)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t.TotalHours >= 1)
            {
                int h = (int)Math.Ceiling(t.TotalHours);
                return langue switch { "es" or "en" => $"{h} h", _ => $"{h} h" };
            }
            return $"{Math.Max(1, (int)Math.Ceiling(t.TotalMinutes))} min";
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private static List<Restriction> Lire(SqliteCommand q)
        {
            var lignes = new List<Restriction>();
            using var l = q.ExecuteReader();
            while (l.Read())
            {
                if (!Enum.TryParse<GenreRestriction>(l.GetString(2), out var genre)) continue;
                lignes.Add(new Restriction(l.GetInt64(0), l.GetInt64(1), genre, LireDate(l.GetString(3)),
                    l.IsDBNull(4) ? null : LireDate(l.GetString(4)), l.GetString(5), l.GetString(6)));
            }
            return lignes;
        }

        internal static string Date(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        internal static DateTime LireDate(string s)
            => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
    }
}
