using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Les types et les sanctions, dans <c>auth.db</c> à côté des restrictions (deux tables à elles, créées
    /// au démarrage). Rien n'est effacé : une sanction levée garde sa ligne, un type éteint reste.
    /// </summary>
    public sealed class MagasinSanctions
    {
        private readonly string _conexion;

        public MagasinSanctions(string conexion)
        {
            _conexion = conexion;
            Preparer();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        private void Preparer()
        {
            using var c = Ouvrir();
            using (var t = c.CreateCommand())
            {
                t.CommandText = @"
                    CREATE TABLE IF NOT EXISTS TypesSanction (
                        Code TEXT PRIMARY KEY,
                        Nom TEXT NOT NULL,
                        Explication TEXT NOT NULL DEFAULT '',
                        Niveau INTEGER NOT NULL,
                        MuetPublicMinutes INTEGER NOT NULL DEFAULT 0,
                        MuetMinutes INTEGER NOT NULL DEFAULT 0,
                        GainsGardes INTEGER NOT NULL DEFAULT 100,
                        MalusCombats INTEGER NOT NULL DEFAULT 0,
                        MalusGains TEXT NOT NULL DEFAULT '',
                        Emissaire INTEGER NOT NULL DEFAULT 0,
                        BanJours INTEGER NOT NULL DEFAULT 0,
                        Actif INTEGER NOT NULL DEFAULT 1,
                        DeBase INTEGER NOT NULL DEFAULT 0,
                        ModifieLe TEXT NOT NULL DEFAULT '',
                        ModifiePar TEXT NOT NULL DEFAULT ''
                    );
                    CREATE TABLE IF NOT EXISTS Sanctions (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Compte INTEGER NOT NULL,
                        Type TEXT NOT NULL,
                        Nom TEXT NOT NULL,
                        Niveau INTEGER NOT NULL,
                        Debut TEXT NOT NULL,
                        FinMuet TEXT,
                        GainsGardes INTEGER NOT NULL DEFAULT 100,
                        Gains TEXT NOT NULL DEFAULT '',
                        CombatsTotal INTEGER NOT NULL DEFAULT 0,
                        CombatsRestants INTEGER NOT NULL DEFAULT 0,
                        Emissaire INTEGER NOT NULL DEFAULT 0,
                        BanJours INTEGER NOT NULL DEFAULT 0,
                        Motif TEXT NOT NULL DEFAULT '',
                        ParCompte INTEGER NOT NULL DEFAULT 0,
                        ParNom TEXT NOT NULL DEFAULT '',
                        Combat INTEGER NOT NULL DEFAULT 0,
                        Personnage INTEGER NOT NULL DEFAULT 0,
                        LeveeLe TEXT,
                        LeveePar TEXT NOT NULL DEFAULT '',
                        MotifLevee TEXT NOT NULL DEFAULT '',
                        Annulee INTEGER NOT NULL DEFAULT 0,
                        FinBan TEXT
                    );
                    CREATE INDEX IF NOT EXISTS SanctionsParCompte ON Sanctions (Compte, Id);";
                t.ExecuteNonQuery();
            }

            // DP-21b : la fin du bannissement, sur une table créée avant cette étape.
            using (var cols = c.CreateCommand())
            {
                cols.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Sanctions') WHERE name = 'FinBan';";
                if ((long)cols.ExecuteScalar()! == 0)
                {
                    using var alter = c.CreateCommand();
                    alter.CommandText = "ALTER TABLE Sanctions ADD COLUMN FinBan TEXT;";
                    alter.ExecuteNonQuery();
                }
            }

            // L'échelle de départ : seulement ce qui manque, jamais par-dessus un type changé dans le panel.
            foreach (var type in TypeSanction.DeDepart)
                Ecrire(c, type, "départ", remplacer: false);
        }

        // ─── Les types ──────────────────────────────────────────────────────────────────────

        public List<TypeSanction> Types()
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = @"SELECT Code, Nom, Explication, Niveau, MuetPublicMinutes, MuetMinutes, GainsGardes, MalusCombats,
                                     MalusGains, Emissaire, BanJours, Actif, DeBase FROM TypesSanction ORDER BY Niveau, Code;";
            var types = new List<TypeSanction>();
            using var l = q.ExecuteReader();
            while (l.Read())
            {
                types.Add(new TypeSanction
                {
                    Code = l.GetString(0), Nom = l.GetString(1), Explication = l.GetString(2), Niveau = l.GetInt32(3),
                    MuetPublicMinutes = l.GetInt32(4), MuetMinutes = l.GetInt32(5), GainsGardes = l.GetInt32(6),
                    MalusCombats = l.GetInt32(7), MalusGains = l.GetString(8), InterditEmissaire = l.GetInt64(9) != 0,
                    BanJours = l.GetInt32(10), Actif = l.GetInt64(11) != 0, DeBase = l.GetInt64(12) != 0,
                });
            }
            return types;
        }

        public TypeSanction? Type(string code) => Types().Find(t => t.Code == code);

        /// <summary>Crée ou change un type. Un type de base le reste (il ne se supprime pas).</summary>
        public void EnregistrerType(TypeSanction type, string qui)
        {
            using var c = Ouvrir();
            Ecrire(c, type, qui, remplacer: true);
        }

        private static void Ecrire(SqliteConnection c, TypeSanction t, string qui, bool remplacer)
        {
            using var w = c.CreateCommand();
            w.CommandText = (remplacer ? "INSERT INTO" : "INSERT OR IGNORE INTO") + @" TypesSanction
                    (Code, Nom, Explication, Niveau, MuetPublicMinutes, MuetMinutes, GainsGardes, MalusCombats, MalusGains,
                     Emissaire, BanJours, Actif, DeBase, ModifieLe, ModifiePar)
                VALUES ($code, $nom, $ex, $niv, $mp, $m, $g, $mc, $mg, $em, $ban, $actif, $base, $le, $par)" +
                (remplacer ? @" ON CONFLICT(Code) DO UPDATE SET Nom = $nom, Explication = $ex, Niveau = $niv,
                     MuetPublicMinutes = $mp, MuetMinutes = $m, GainsGardes = $g, MalusCombats = $mc, MalusGains = $mg,
                     Emissaire = $em, BanJours = $ban, Actif = $actif, ModifieLe = $le, ModifiePar = $par" : "") + ";";
            w.Parameters.AddWithValue("$code", t.Code);
            w.Parameters.AddWithValue("$nom", t.Nom.Trim());
            w.Parameters.AddWithValue("$ex", t.Explication.Trim());
            w.Parameters.AddWithValue("$niv", t.Niveau);
            w.Parameters.AddWithValue("$mp", t.MuetPublicMinutes);
            w.Parameters.AddWithValue("$m", t.MuetMinutes);
            w.Parameters.AddWithValue("$g", t.GainsGardes);
            w.Parameters.AddWithValue("$mc", t.MalusCombats);
            w.Parameters.AddWithValue("$mg", t.MalusGains.Trim());
            w.Parameters.AddWithValue("$em", t.InterditEmissaire ? 1 : 0);
            w.Parameters.AddWithValue("$ban", t.BanJours);
            w.Parameters.AddWithValue("$actif", t.Actif ? 1 : 0);
            w.Parameters.AddWithValue("$base", t.DeBase ? 1 : 0);
            w.Parameters.AddWithValue("$le", Date(DateTime.UtcNow));
            w.Parameters.AddWithValue("$par", qui ?? "");
            w.ExecuteNonQuery();
        }

        // ─── Les sanctions ──────────────────────────────────────────────────────────────────

        public Sanction Ajouter(Sanction s)
        {
            using var c = Ouvrir();
            using var w = c.CreateCommand();
            w.CommandText = @"INSERT INTO Sanctions (Compte, Type, Nom, Niveau, Debut, FinMuet, GainsGardes, Gains, CombatsTotal,
                                  CombatsRestants, Emissaire, BanJours, Motif, ParCompte, ParNom, Combat, Personnage, FinBan)
                              VALUES ($c, $t, $n, $niv, $d, $f, $g, $gains, $ct, $cr, $em, $ban, $mo, $pc, $pn, $co, $p, $fb);
                              SELECT last_insert_rowid();";
            w.Parameters.AddWithValue("$c", s.Compte);
            w.Parameters.AddWithValue("$t", s.Type);
            w.Parameters.AddWithValue("$n", s.Nom);
            w.Parameters.AddWithValue("$niv", s.Niveau);
            w.Parameters.AddWithValue("$d", Date(s.Debut));
            w.Parameters.AddWithValue("$f", s.FinMuet is { } f ? Date(f) : DBNull.Value);
            w.Parameters.AddWithValue("$g", s.GainsGardes);
            w.Parameters.AddWithValue("$gains", s.Gains);
            w.Parameters.AddWithValue("$ct", s.CombatsTotal);
            w.Parameters.AddWithValue("$cr", s.CombatsRestants);
            w.Parameters.AddWithValue("$em", s.Emissaire ? 1 : 0);
            w.Parameters.AddWithValue("$ban", s.BanJours);
            w.Parameters.AddWithValue("$mo", s.Motif);
            w.Parameters.AddWithValue("$pc", s.ParCompte);
            w.Parameters.AddWithValue("$pn", s.ParNom);
            w.Parameters.AddWithValue("$co", s.Combat);
            w.Parameters.AddWithValue("$p", s.Personnage);
            w.Parameters.AddWithValue("$fb", s.FinBan is { } fb ? Date(fb) : DBNull.Value);
            long id = (long)w.ExecuteScalar()!;
            return s with { Id = id };
        }

        private const string Colonnes = @"Id, Compte, Type, Nom, Niveau, Debut, FinMuet, GainsGardes, Gains, CombatsTotal, CombatsRestants,
                                          Emissaire, BanJours, Motif, ParCompte, ParNom, Combat, Personnage, LeveeLe, LeveePar, MotifLevee, Annulee, FinBan";

        public Sanction? Lire(long id)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Sanctions WHERE Id = $i;";
            q.Parameters.AddWithValue("$i", id);
            var l = LireTout(q);
            return l.Count > 0 ? l[0] : null;
        }

        /// <summary>Toutes celles d'un compte, de la plus récente à la plus ancienne.</summary>
        public List<Sanction> DuCompte(long compte, int combien = 200)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Sanctions WHERE Compte = $c ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$c", compte);
            q.Parameters.AddWithValue("$n", combien);
            return LireTout(q);
        }

        /// <summary>Les dernières données, tous comptes confondus (la page du panel).</summary>
        public List<Sanction> Dernieres(int combien = 100, bool enCoursSeulement = false, DateTime? maintenant = null)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT {Colonnes} FROM Sanctions " +
                            (enCoursSeulement ? "WHERE LeveeLe IS NULL AND (FinMuet > $m OR CombatsRestants > 0 OR Emissaire = 1 OR BanJours < 0 OR FinBan > $m) " : "") +
                            "ORDER BY Id DESC LIMIT $n;";
            q.Parameters.AddWithValue("$n", combien);
            q.Parameters.AddWithValue("$m", Date(maintenant ?? DateTime.UtcNow));
            return LireTout(q);
        }

        /// <summary>Les malus de gains qui pèsent encore sur ce compte.</summary>
        public List<Sanction> MalusActifs(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = $@"SELECT {Colonnes} FROM Sanctions
                               WHERE Compte = $c AND LeveeLe IS NULL AND CombatsRestants > 0 AND GainsGardes < 100 ORDER BY Id;";
            q.Parameters.AddWithValue("$c", compte);
            return LireTout(q);
        }

        public void ChangerCombatsRestants(long id, int restants)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Sanctions SET CombatsRestants = $r WHERE Id = $i;";
            u.Parameters.AddWithValue("$r", Math.Max(0, restants));
            u.Parameters.AddWithValue("$i", id);
            u.ExecuteNonQuery();
        }

        /// <summary>Lève une sanction encore là. Faux si elle était déjà levée.</summary>
        public bool Lever(long id, string qui, string motif, bool annulee, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = @"UPDATE Sanctions SET LeveeLe = $q, LeveePar = $par, MotifLevee = $m, Annulee = $a
                              WHERE Id = $i AND LeveeLe IS NULL;";
            u.Parameters.AddWithValue("$q", Date(quand));
            u.Parameters.AddWithValue("$par", qui ?? "");
            u.Parameters.AddWithValue("$m", motif ?? "");
            u.Parameters.AddWithValue("$a", annulee ? 1 : 0);
            u.Parameters.AddWithValue("$i", id);
            return u.ExecuteNonQuery() > 0;
        }

        /// <summary>L'Émissaire est passé : les interdictions en attente de ce compte sont faites.</summary>
        public int EmissairePasse(long compte)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE Sanctions SET Emissaire = 0 WHERE Compte = $c AND Emissaire = 1 AND LeveeLe IS NULL;";
            u.Parameters.AddWithValue("$c", compte);
            return u.ExecuteNonQuery();
        }

        public bool EmissaireInterdit(long compte)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM Sanctions WHERE Compte = $c AND Emissaire = 1 AND LeveeLe IS NULL LIMIT 1;";
            q.Parameters.AddWithValue("$c", compte);
            return q.ExecuteScalar() != null;
        }

        private static List<Sanction> LireTout(SqliteCommand q)
        {
            var lignes = new List<Sanction>();
            using var l = q.ExecuteReader();
            while (l.Read())
            {
                lignes.Add(new Sanction
                {
                    Id = l.GetInt64(0), Compte = l.GetInt64(1), Type = l.GetString(2), Nom = l.GetString(3), Niveau = l.GetInt32(4),
                    Debut = LireDate(l.GetString(5)), FinMuet = l.IsDBNull(6) ? null : LireDate(l.GetString(6)),
                    GainsGardes = l.GetInt32(7), Gains = l.GetString(8), CombatsTotal = l.GetInt32(9), CombatsRestants = l.GetInt32(10),
                    Emissaire = l.GetInt64(11) != 0, BanJours = l.GetInt32(12), Motif = l.GetString(13), ParCompte = l.GetInt64(14),
                    ParNom = l.GetString(15), Combat = l.GetInt64(16), Personnage = l.GetInt64(17),
                    LeveeLe = l.IsDBNull(18) ? null : LireDate(l.GetString(18)), LeveePar = l.GetString(19), MotifLevee = l.GetString(20),
                    Annulee = l.GetInt64(21) != 0, FinBan = l.IsDBNull(22) ? null : LireDate(l.GetString(22)),
                });
            }
            return lignes;
        }

        internal static string Date(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        internal static DateTime LireDate(string s)
            => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
    }
}
