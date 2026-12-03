using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.Socle;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>Une contestation : le texte du joueur, puis la réponse finale du staff.</summary>
    public sealed record Contestation
    {
        public const string EnAttente = "attente";
        public const string Acceptee = "acceptee";
        public const string Refusee = "refusee";

        public long Id { get; init; }
        public long Sanction { get; init; }
        public long Compte { get; init; }
        public string Texte { get; init; } = "";
        public DateTime CreeLe { get; init; }
        public string Etat { get; init; } = EnAttente;
        public string Reponse { get; init; } = "";
        public long ParCompte { get; init; }
        public string ParNom { get; init; } = "";
        public DateTime? RepondueLe { get; init; }
    }

    /// <summary>La table <c>Contestations</c> de <c>auth.db</c> : une par sanction (contrainte de la base), jamais effacée.</summary>
    public sealed class MagasinContestations
    {
        private readonly string _conexion;

        public MagasinContestations(string conexion)
        {
            _conexion = conexion;
            using var c = Ouvrir();
            using var t = c.CreateCommand();
            t.CommandText = @"
                CREATE TABLE IF NOT EXISTS Contestations (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Sanction INTEGER NOT NULL UNIQUE,
                    Compte INTEGER NOT NULL,
                    Texte TEXT NOT NULL,
                    CreeLe TEXT NOT NULL,
                    Etat TEXT NOT NULL DEFAULT 'attente',
                    Reponse TEXT NOT NULL DEFAULT '',
                    ParCompte INTEGER NOT NULL DEFAULT 0,
                    ParNom TEXT NOT NULL DEFAULT '',
                    RepondueLe TEXT
                );
                CREATE INDEX IF NOT EXISTS ContestationsParCompte ON Contestations (Compte, Id);";
            t.ExecuteNonQuery();
        }

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_conexion);
            c.Open();
            return c;
        }

        /// <summary>Ajoute ; faux si cette sanction a déjà sa contestation.</summary>
        public Contestation? Ajouter(long sanction, long compte, string texte, DateTime quand)
        {
            using var c = Ouvrir();
            using var w = c.CreateCommand();
            w.CommandText = @"INSERT OR IGNORE INTO Contestations (Sanction, Compte, Texte, CreeLe) VALUES ($s, $c, $t, $q);
                              SELECT changes();";
            w.Parameters.AddWithValue("$s", sanction);
            w.Parameters.AddWithValue("$c", compte);
            w.Parameters.AddWithValue("$t", texte);
            w.Parameters.AddWithValue("$q", MagasinSanctions.Date(quand));
            if ((long)w.ExecuteScalar()! == 0) return null;
            return DeLaSanction(sanction);
        }

        /// <summary>La réponse finale : faux si elle a déjà reçu la sienne.</summary>
        public bool Repondre(long id, bool acceptee, string reponse, long parCompte, string parNom, DateTime quand)
        {
            using var c = Ouvrir();
            using var u = c.CreateCommand();
            u.CommandText = @"UPDATE Contestations SET Etat = $e, Reponse = $r, ParCompte = $pc, ParNom = $pn, RepondueLe = $q
                              WHERE Id = $i AND Etat = 'attente';";
            u.Parameters.AddWithValue("$e", acceptee ? Contestation.Acceptee : Contestation.Refusee);
            u.Parameters.AddWithValue("$r", reponse);
            u.Parameters.AddWithValue("$pc", parCompte);
            u.Parameters.AddWithValue("$pn", parNom);
            u.Parameters.AddWithValue("$q", MagasinSanctions.Date(quand));
            u.Parameters.AddWithValue("$i", id);
            return u.ExecuteNonQuery() > 0;
        }

        private const string Colonnes = "Id, Sanction, Compte, Texte, CreeLe, Etat, Reponse, ParCompte, ParNom, RepondueLe";

        public Contestation? Lire(long id) => Requete($"SELECT {Colonnes} FROM Contestations WHERE Id = $v;", id).FirstOrDefault();

        public Contestation? DeLaSanction(long sanction) => Requete($"SELECT {Colonnes} FROM Contestations WHERE Sanction = $v;", sanction).FirstOrDefault();

        public List<Contestation> DuCompte(long compte) => Requete($"SELECT {Colonnes} FROM Contestations WHERE Compte = $v ORDER BY Id DESC;", compte);

        public List<Contestation> Dernieres(bool enAttenteSeulement, int combien = 200)
            => Requete($"SELECT {Colonnes} FROM Contestations {(enAttenteSeulement ? "WHERE Etat = 'attente'" : "")} ORDER BY Id DESC LIMIT {Math.Clamp(combien, 1, 1000)};", 0);

        private List<Contestation> Requete(string sql, long valeur)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.Parameters.AddWithValue("$v", valeur);
            var l = new List<Contestation>();
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                l.Add(new Contestation
                {
                    Id = r.GetInt64(0), Sanction = r.GetInt64(1), Compte = r.GetInt64(2), Texte = r.GetString(3),
                    CreeLe = MagasinSanctions.LireDate(r.GetString(4)), Etat = r.GetString(5), Reponse = r.GetString(6),
                    ParCompte = r.GetInt64(7), ParNom = r.GetString(8), RepondueLe = r.IsDBNull(9) ? null : MagasinSanctions.LireDate(r.GetString(9)),
                });
            }
            return l;
        }
    }

    /// <summary>
    /// Contester une sanction (cahier 5.6, S7.31, étape DP-21b) : un formulaire du site, connecté à son compte, même
    /// banni du jeu ; une contestation par sanction ; réponse finale du staff (droit « Analyser une contestation »).
    /// Acceptée : la sanction est annulée (c'était une erreur : elle sort du barème, son bannissement est levé).
    /// </summary>
    public static class ServiceContestations
    {
        public static MagasinContestations? Magasin { get; private set; }

        private static Func<DateTime> _horloge = () => DateTime.UtcNow;

        internal static void Brancher(MagasinContestations? magasin) => Magasin = magasin;

        internal static void PourLesTests(MagasinContestations? magasin, Func<DateTime>? horloge = null)
        {
            Magasin = magasin;
            _horloge = horloge ?? (() => DateTime.UtcNow);
        }

        /// <summary>Les sanctions du compte, telles que le joueur les lit sur le site, avec leur contestation.</summary>
        public static object PourLeJoueur(long compte)
        {
            var sanctions = ServiceSanctions.Magasin?.DuCompte(compte, 100) ?? new List<Sanction>();
            var contestations = Magasin?.DuCompte(compte).ToDictionary(c => c.Sanction) ?? new Dictionary<long, Contestation>();
            DateTime maintenant = _horloge();
            return new
            {
                ouvert = Magasin != null,
                sanctions = sanctions.Where(s => !s.Annulee || contestations.ContainsKey(s.Id)).Select(s =>
                {
                    contestations.TryGetValue(s.Id, out var c);
                    return new
                    {
                        s.Id, s.Nom, debut = s.Debut, s.Motif, enCours = s.EnCours(maintenant), reste = s.Reste(maintenant),
                        contestable = c == null && !s.Annulee && Magasin != null,
                        contestation = c == null ? null : new { c.Etat, c.Texte, creeLe = c.CreeLe, c.Reponse, repondueLe = c.RepondueLe },
                    };
                }).ToList(),
            };
        }

        public static ResultatGeste Deposer(long compte, long sanction, string texte)
        {
            var magasin = Magasin;
            var sanctions = ServiceSanctions.Magasin;
            if (magasin == null || sanctions == null) return new(false, "contestations", "Les contestations ne sont pas ouvertes pour le moment.");
            texte = (texte ?? "").Trim();
            if (texte.Length is < 10 or > 2000) return new(false, "texte", "Expliquez en 10 à 2 000 caractères pourquoi cette sanction est une erreur.");
            var s = sanctions.Lire(sanction);
            if (s == null || s.Compte != compte) return new(false, "sanction", "Cette sanction n'existe pas sur votre compte.");
            if (s.Annulee) return new(false, "sanction", "Cette sanction a déjà été annulée.");
            var c = magasin.Ajouter(sanction, compte, texte, _horloge());
            if (c == null) return new(false, "deja", "Cette sanction a déjà été contestée : une seule contestation par sanction.");
            ActivityJournal.Current.Write("sanction.contestee", compte, details: new { sanction, contestation = c.Id });
            AlerterStaff(compte, sanction);
            return new(true, Corps: new { contestation = c.Id, etat = c.Etat });
        }

        /// <summary>La réponse finale. Acceptée : la sanction est annulée (sortie du barème, bannissement levé).</summary>
        public static ResultatGeste Repondre(long id, bool accepter, string reponse, long parCompte, string parNom)
        {
            var magasin = Magasin;
            if (magasin == null) return new(false, "contestations", "Les contestations ne sont pas ouvertes sur ce serveur.");
            reponse = (reponse ?? "").Trim();
            if (reponse.Length is < 3 or > 2000) return new(false, "reponse", "La réponse est obligatoire (3 à 2 000 caractères) : le joueur la lira.");
            var c = magasin.Lire(id);
            if (c == null) return new(false, "contestation", "Cette contestation n'existe pas.");
            if (c.Etat != Contestation.EnAttente) return new(false, "deja", "Cette contestation a déjà sa réponse (elle est finale).");
            if (!magasin.Repondre(id, accepter, reponse, parCompte, parNom, _horloge()))
                return new(false, "deja", "Cette contestation a déjà sa réponse (elle est finale).");

            if (accepter && ServiceSanctions.Magasin?.Lire(c.Sanction) is { LeveeLe: null })
            {
                var levee = ServiceSanctions.Lever(c.Sanction, parNom, "Contestation acceptée : " + reponse, annuler: true);
                if (!levee.Ok) Console.WriteLine($"[Contestations] Sanction {c.Sanction} non levée : {levee.Message}");
            }
            ActivityJournal.Current.Write("sanction.contestation_repondue", c.Compte, details: new { id, accepter, par = parCompte });
            return new(true, Corps: new { contestation = Vue(magasin.Lire(id)!) });
        }

        public static object Vue(Contestation c)
        {
            var s = ServiceSanctions.Magasin?.Lire(c.Sanction);
            return new
            {
                c.Id, c.Sanction, c.Compte, c.Texte, creeLe = c.CreeLe, c.Etat, c.Reponse, c.ParNom, repondueLe = c.RepondueLe,
                sanctionNom = s?.Nom ?? "", sanctionMotif = s?.Motif ?? "", sanctionDebut = s?.Debut, sanctionReste = s?.Reste(DateTime.UtcNow) ?? "",
            };
        }

        /// <summary>Le staff apprend qu'une contestation attend (alertes du staff).</summary>
        private static void AlerterStaff(long compte, long sanction)
        {
            try { JournauxDuServeur.AlertesDuStaff.Alerter("sanctions", $"⚖️ Contestation déposée : compte n° {compte}, sanction n° {sanction}."); }
            catch (Exception ex) { Console.WriteLine($"[Contestations] Alerte du staff : {ex.Message}"); }
        }
    }
}
