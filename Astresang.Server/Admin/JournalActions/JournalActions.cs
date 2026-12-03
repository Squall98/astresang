using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.Commun;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>
    /// La frise des actions en jeu (étape DP-27) [S1.18] : chaque compte a la liste de ce qu'il a fait de ses objets et de
    /// ses kamas, avec la date, le personnage, l'IP et l'appareil.
    /// <list type="bullet">
    /// <item><b>Abonnée à <see cref="GardeTransactions"/></b> : échange, HDV, mode marchand, banque, coffres, vente aux PNJ
    /// (une ligne par objet, une pour les kamas).</item>
    /// <item><b>Appelée par les handlers</b> : objet détruit (<c>DestroyItemHandler</c>), personnage supprimé
    /// (<c>CharacterDeletionHandler</c>, avec le personnage tel qu'il était, pour pouvoir l'annuler) ; jeter dans une
    /// poubelle et recycler n'existent pas encore dans le jeu : <see cref="Noter"/> est prêt pour eux.</item>
    /// <item><b>Alerte « gros transfert »</b> (<see cref="GrosTransferts"/>) et <b>gel des doublons</b> (<see cref="Doublons"/>).</item>
    /// </list>
    /// Rien ici ne fait jamais tomber le geste du joueur : une panne se dit au journal du serveur et c'est tout.
    /// </summary>
    public static class JournalActions
    {
        public static MagasinActions? Magasin { get; private set; }
        public static Doublons? Doublons { get; private set; }
        public static Annulation? Annulation { get; private set; }

        private static string? _monde;
        private static string? _auth;
        private static bool _abonne;

        /// <summary>D'où joue un compte en ce moment (IP, appareil) ; par défaut le ticket du launcher.</summary>
        internal static Func<long, (string Ip, string Appareil)> Lancement { get; set; } = LancementDuRegistre;

        /// <summary>La couleur d'un compte dans les comptes suspects (null : inconnue ou module coupé).</summary>
        internal static Func<long, string?> CouleurSuspect { get; set; } = CouleurParDefaut;

        internal static Func<DateTime> Maintenant { get; set; } = () => DateTime.UtcNow;

        /// <summary>L'alerte du staff (texte, compte) ; par défaut <c>AlertesDuStaff.Alerter("transferts", …)</c>.</summary>
        internal static Action<string, long> Alerter { get; set; } = AlerterParDefaut;

        /// <summary>Les règles ; par défaut celles du panel (les tests les fixent).</summary>
        internal static Func<ReglesJournalActions> Regles { get; set; } = ReglagesJournalActions.Actuelles;

        /// <summary>Ouvre la frise et s'abonne à la garde. Appelé par <see cref="ModuleJournalActions"/> (ou un test).</summary>
        public static void Brancher(MagasinActions magasin, string mondeConnexion, string authConnexion, Doublons? doublons = null, Annulation? annulation = null)
        {
            Magasin = magasin;
            _monde = mondeConnexion;
            _auth = authConnexion;
            Doublons = doublons ?? new Doublons(mondeConnexion, magasin);
            Annulation = annulation ?? new Annulation(mondeConnexion, magasin, ComptesLiesDe, ComptesEnJeu);
            if (_abonne) return;
            GardeTransactions.ObjetChangeDeProprietaire += SurObjet;
            GardeTransactions.KamasChangentDeMains += SurKamas;
            _abonne = true;
        }

        /// <summary>Pour les tests : se désabonne et oublie tout.</summary>
        internal static void Debrancher()
        {
            GardeTransactions.ObjetChangeDeProprietaire -= SurObjet;
            GardeTransactions.KamasChangentDeMains -= SurKamas;
            _abonne = false;
            Magasin = null;
            Doublons = null;
            Annulation = null;
            _monde = _auth = null;
            Lancement = LancementDuRegistre;
            CouleurSuspect = CouleurParDefaut;
            Maintenant = () => DateTime.UtcNow;
            Alerter = AlerterParDefaut;
            Regles = ReglagesJournalActions.Actuelles;
        }

        // ── Les transactions (garde) ───────────────────────────────────────────────────────────

        private static void SurObjet(ChangementProprietaire c)
        {
            Ecrire(c.Genre.ToString(), c.De, c.Vers, c.Objet.Uid, c.Objet.Gid, c.Objet.Quantite, c.Objet.Effets, 0, null, c.Quand);
            // L'objet a bougé : est-il maintenant à deux endroits ? (une copie se voit au moment où elle circule)
            try
            {
                if (Doublons is { } d && c.Objet.Uid > 0 && Regles().GelDoublons) d.Verifier(new[] { c.Objet.Uid });
            }
            catch (Exception ex) { Console.WriteLine($"[Frise] Doublons de {c.Objet.Uid} : {ex.GetType().Name} {ex.Message}"); }
        }

        private static void SurKamas(ChangementKamas k)
        {
            Ecrire(k.Genre.ToString(), k.De, k.Vers, 0, 0, 0, null, k.Kamas,
                k.VenteHdv > 0 ? new { venteHdv = k.VenteHdv } : null, k.Quand);
            try { VerifierGrosTransfert(k); }
            catch (Exception ex) { Console.WriteLine($"[Frise] Gros transfert : {ex.GetType().Name} {ex.Message}"); }
        }

        /// <summary>Le verdict rendu (null : rien à dire), après avoir alerté s'il le faut.</summary>
        internal static VerdictGrosTransfert? VerifierGrosTransfert(ChangementKamas k)
        {
            var r = Regles();
            if (!r.AlerteGrosTransfert) return null;
            var v = GrosTransferts.Decider(k, r, Fortune, CreeLe, CouleurSuspect, Maintenant());
            if (v == null) return null;
            string texte = GrosTransferts.Texte(k, v, Nom);
            Console.WriteLine("[Frise] " + texte);
            try
            {
                ActivityJournal.Current.Write("alerte.gros_transfert", k.De.Compte, k.De.Personnage,
                    new { vers = k.Vers?.Compte, kamas = k.Kamas, genre = k.Genre.ToString(), raison = v.Raison, renforcee = v.Renforcee, fortune = v.FortuneAvant });
            }
            catch (Exception) { }
            Alerter(texte, k.De.Compte);
            return v;
        }

        /// <summary>Des kamas sans provenance (D1b-130) : le journal et l'alerte du staff, rien d'autre.</summary>
        internal static void SignalerSansProvenance(EcartKamas e)
        {
            string texte = TextesJournalActions.Get("alerte.kamas.sans_provenance", Nom(e.Compte), e.Kamas.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")));
            Console.WriteLine("[Kamas] " + texte);
            try { ActivityJournal.Current.Write("alerte.kamas_sans_provenance", e.Compte, details: new { kamas = e.Kamas }); }
            catch (Exception) { }
            Alerter(texte, e.Compte);
        }

        // ── Les gestes des handlers ────────────────────────────────────────────────────────────

        /// <summary>
        /// Une action qui ne passe pas par la garde : objet détruit, jeté, recyclé, ogrines. <paramref name="details"/> : ce
        /// qu'il faut garder pour l'annuler. Ne lève jamais d'exception.
        /// </summary>
        public static void Noter(string genre, long compte, long personnage, long uid = 0, int gid = 0, int quantite = 0,
                                 string? effets = null, long kamas = 0, object? details = null)
            => Ecrire(genre, new Partie(compte, personnage), null, uid, gid, quantite, effets, kamas, details, Maintenant());

        /// <summary>Le modèle et les effets d'un objet du sac, lus avant de le détruire (null : introuvable ou frise coupée).</summary>
        public static (int Gid, string? Effets)? ObjetDuSac(long personnage, long uid)
        {
            if (Magasin == null || _monde == null) return null;
            try
            {
                using var c = new SqliteConnection(_monde);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT Gid, Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u LIMIT 1;";
                q.Parameters.AddWithValue("$p", personnage);
                q.Parameters.AddWithValue("$u", uid);
                using var l = q.ExecuteReader();
                if (!l.Read()) return null;
                return (l.GetInt32(0), l.IsDBNull(1) ? null : l.GetString(1));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Frise] Objet {uid} illisible : {ex.GetType().Name}");
                return null;
            }
        }

        /// <summary>
        /// Le personnage tel qu'il est en base (sa ligne et ses objets), en JSON, à garder avant de le supprimer : c'est ce
        /// qui permettra de l'annuler (DP-27b). Null si la frise est coupée ou s'il est illisible.
        /// </summary>
        public static string? InstantanePersonnage(long personnage)
        {
            if (Magasin == null || _monde == null || personnage <= 0) return null;
            try
            {
                using var c = new SqliteConnection(_monde);
                c.Open();
                var perso = Lignes(c, "SELECT * FROM Characters WHERE Id = $p;", personnage).FirstOrDefault();
                if (perso == null) return null;
                var objets = Lignes(c, "SELECT * FROM CharacterItems WHERE CharacterId = $p ORDER BY Uid;", personnage);
                return JsonSerializer.Serialize(new { personnage = perso, objets });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Frise] Personnage {personnage} illisible : {ex.GetType().Name}");
                return null;
            }
        }

        /// <summary>Le personnage est supprimé : une ligne, avec son instantané pris juste avant.</summary>
        public static void PersonnageSupprime(long compte, long personnage, string nom, string? instantane)
        {
            Ecrire(GenresAction.PersonnageSupprime, new Partie(compte, personnage), null, 0, 0, 0, null, 0,
                   new RawJson(instantane, nom), Maintenant());
        }

        // ── Lecture pour la frise ──────────────────────────────────────────────────────────────

        /// <summary>« Pseudo (n° 12) » ; « ? (n° 12) » si le compte est illisible.</summary>
        public static string Nom(long compte)
        {
            string pseudo = "";
            if (_auth != null && compte > 0)
            {
                try
                {
                    using var c = new SqliteConnection(_auth);
                    c.Open();
                    using var q = c.CreateCommand();
                    q.CommandText = "SELECT IFNULL(NULLIF(Nickname, ''), Login) FROM Accounts WHERE Id = $c;";
                    q.Parameters.AddWithValue("$c", compte);
                    pseudo = q.ExecuteScalar() as string ?? "";
                }
                catch (Exception) { }
            }
            return TextesJournalActions.Get("compte", compte, pseudo.Length > 0 ? pseudo : "?");
        }

        /// <summary>Les kamas d'un compte : ceux de ses personnages et ceux de sa banque.</summary>
        internal static long Fortune(long compte)
        {
            if (_monde == null || compte <= 0) return 0;
            try
            {
                using var c = new SqliteConnection(_monde);
                c.Open();
                long total = 0;
                using (var q = c.CreateCommand())
                {
                    q.CommandText = "SELECT IFNULL(SUM(Kamas), 0) FROM Characters WHERE AccountId = $c;";
                    q.Parameters.AddWithValue("$c", compte);
                    total += Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                using (var b = c.CreateCommand())
                {
                    b.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'BanqueKamas';";
                    if (b.ExecuteScalar() != null)
                    {
                        b.CommandText = "SELECT IFNULL(SUM(Kamas), 0) FROM BanqueKamas WHERE Compte = $c;";
                        b.Parameters.AddWithValue("$c", compte);
                        total += Convert.ToInt64(b.ExecuteScalar(), CultureInfo.InvariantCulture);
                    }
                }
                return total;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Frise] Fortune du compte {compte} illisible : {ex.GetType().Name}");
                return 0;
            }
        }

        /// <summary>La date de création du compte (null : inconnue).</summary>
        internal static DateTime? CreeLe(long compte)
        {
            if (_auth == null || compte <= 0) return null;
            try
            {
                using var c = new SqliteConnection(_auth);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT CreeLe FROM Accounts WHERE Id = $c;";
                q.Parameters.AddWithValue("$c", compte);
                return q.ExecuteScalar() is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture,
                           DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            }
            catch (Exception) { return null; }
        }

        // ── Dedans ─────────────────────────────────────────────────────────────────────────────

        /// <summary>Des détails déjà en JSON (l'instantané d'un personnage), avec son nom.</summary>
        private sealed record RawJson(string? Json, string Nom);

        private static void Ecrire(string genre, Partie de, Partie? vers, long uid, int gid, int quantite, string? effets,
                                   long kamas, object? details, DateTime quand)
        {
            var magasin = Magasin;
            if (magasin == null) return;
            try
            {
                var (ip, appareil) = de.Compte > 0 ? Lancement(de.Compte) : ("", "");
                var (vip, vapp) = vers != null && vers.Compte > 0 ? Lancement(vers.Compte) : ("", "");
                string json = details switch
                {
                    null => "{}",
                    RawJson r => "{\"nom\":" + JsonSerializer.Serialize(r.Nom) + ",\"instantane\":" + (string.IsNullOrEmpty(r.Json) ? "null" : r.Json) + "}",
                    _ => JsonSerializer.Serialize(details),
                };
                magasin.Ajouter(new LigneAction(0, quand, genre, de.Compte, de.Personnage, ip, appareil,
                    vers?.Compte ?? 0, vers?.Personnage ?? 0, vip, vapp, uid, gid, quantite, effets, kamas, json));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Frise] Ligne {genre} du compte {de.Compte} non écrite : {ex.GetType().Name} {ex.Message}");
            }
        }

        private static List<Dictionary<string, object?>> Lignes(SqliteConnection c, string sql, long personnage)
        {
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.Parameters.AddWithValue("$p", personnage);
            using var l = q.ExecuteReader();
            var lignes = new List<Dictionary<string, object?>>();
            while (l.Read())
            {
                var d = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (int i = 0; i < l.FieldCount; i++)
                    d[l.GetName(i)] = l.IsDBNull(i) ? null : l.GetValue(i) is byte[] b ? Convert.ToBase64String(b) : l.GetValue(i);
                lignes.Add(d);
            }
            return lignes;
        }

        private static (string, string) LancementDuRegistre(long compte)
            => Network.ClientLaunchRegistry.TryGetByAccount(compte, out var l) && l != null ? (l.Ip ?? "", l.Appareil ?? "") : ("", "");

        /// <summary>Les comptes liés au receveur (même PC, IP, foyer… : <c>ComptesLies</c> de DP-26), où un objet volé se reprend.</summary>
        private static IEnumerable<long> ComptesLiesDe(long compte)
        {
            if (_auth == null) return Array.Empty<long>();
            try { return Droits.ComptesLies.Proposer(_auth, compte, combien: 200).Select(l => l.Compte).ToList(); }
            catch (Exception ex) { Console.WriteLine($"[Frise] Comptes liés de {compte} illisibles : {ex.GetType().Name}"); return Array.Empty<long>(); }
        }

        private static IEnumerable<long> ComptesEnJeu()
            => Network.SessionRegistry.InWorld().Select(s => s.AccountId).Where(a => a > 0).Distinct().ToList();

        private static string? CouleurParDefaut(long compte)
        {
            try { return Suspects.ServiceSuspects.Actuel?.Calculer(compte).Couleur; }
            catch (Exception) { return null; }
        }

        private static void AlerterParDefaut(string texte, long compte)
            => JournauxDuServeur.AlertesDuStaff.Alerter("transferts", texte, compte);
    }
}
