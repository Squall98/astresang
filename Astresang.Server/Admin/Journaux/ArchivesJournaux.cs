using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Astresang.Server.Admin.JournalDuStaff;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournauxDuServeur
{
    /// <summary>Ce qu'a fait un export.</summary>
    /// <param name="Erreur">Ce qui a arrêté l'export, ou vide. Ce qui était déjà vérifié reste fait.</param>
    public sealed record BilanExport(List<string> Fichiers, long LignesJournal, long LignesStaff, string Erreur);

    /// <summary>Ce qu'a donné le contrôle de toute la chaîne du staff, archives comprises.</summary>
    public sealed record ControleComplet(bool Ok, long Lignes, int Archives, long PremiereFausse, string Raison);

    /// <summary>Ce que le panel montre d'une archive.</summary>
    public sealed record ArchiveVue(string Fichier, string Genre, string Mois, long Lignes, long Octets, string CreeeLe, bool Ouverte, bool Connue);

    /// <summary>
    /// Les archives des journaux (cahier 5.8, RF.20) : chaque mois qui a fait son temps part dans un
    /// fichier compressé et chiffré, et ne quitte la base qu'une fois <b>relu et trouvé identique</b>.
    /// Le journal du staff passe par le même chemin, sa chaîne reste entière (<see cref="Controler"/>),
    /// et ses archives ne s'expirent pas : leur durée se décide à l'ouverture (5.15).
    /// </summary>
    public sealed partial class ArchivesJournaux
    {
        public const string GenreJournaux = "journaux";
        public const string GenreStaff = "staff";
        public const string Extension = ".astj";

        /// <summary>Une archive ouverte en lecture se referme seule au bout de ce temps sans servir.</summary>
        public static readonly TimeSpan DureeOuverture = TimeSpan.FromHours(1);

        [GeneratedRegex(@"^(journaux|staff)-\d{4}-\d{2}(-\d+)?\.astj$")]
        private static partial Regex NomValide();

        private readonly MagasinJournaux _magasin;
        private readonly Func<MagasinJournalStaff?> _staff;
        private readonly Func<byte[]?> _cle;
        private readonly Func<DateTime> _maintenant;
        private readonly Dictionary<string, DateTime> _ouvertes = new(StringComparer.Ordinal);
        private readonly object _verrouExport = new();

        public string Dossier { get; }
        private string DossierTravail => Path.Combine(Dossier, "travail");
        private string DossierOuvertes => Path.Combine(Dossier, "ouvertes");

        /// <param name="cle">La clé des archives, ou null si elle n'est pas là : alors rien ne part.</param>
        public ArchivesJournaux(MagasinJournaux magasin, Func<MagasinJournalStaff?> staff, string dossier, Func<byte[]?> cle, Func<DateTime>? horloge = null)
        {
            _magasin = magasin;
            _staff = staff;
            Dossier = dossier;
            _cle = cle;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
            Directory.CreateDirectory(Dossier);
            // Ce qu'un arrêt brutal a laissé en clair.
            foreach (string d in new[] { DossierTravail, DossierOuvertes })
            {
                try { if (Directory.Exists(d)) Directory.Delete(d, recursive: true); }
                catch (IOException ex) { Console.WriteLine($"[Journaux] {d} : {ex.Message}"); }
            }
        }

        /// <summary>Tout ce qui est écrit avant ce moment a fait son temps : le début du mois d'il y a <paramref name="mois"/> mois.</summary>
        public static DateTime LimiteDeGarde(DateTime maintenantUtc, int mois)
        {
            var d = maintenantUtc.AddMonths(-mois);
            return new DateTime(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        }

        private static string Texte(DateTime utc) => utc.ToString("o", CultureInfo.InvariantCulture);

        // ─── Exporter ───────────────────────────────────────────────────────────────────────

        /// <summary>Sort tout ce qui est plus vieux que la limite, mois par mois.</summary>
        public BilanExport Exporter(DateTime limiteUtc)
        {
            var fichiers = new List<string>();
            byte[]? cle = _cle();
            if (cle == null) return new BilanExport(fichiers, 0, 0, "la clé des archives n'est pas rangée : rien n'est parti");

            lock (_verrouExport)
            {
                long journal = 0, staff = 0;
                string erreur = "";
                try
                {
                    Directory.CreateDirectory(DossierTravail);
                    _magasin.Vider(TimeSpan.FromSeconds(10));
                    lock (_magasin.Verrou) journal = ExporterJournal(limiteUtc, cle, fichiers);
                    staff = ExporterStaff(limiteUtc, cle, fichiers, out erreur);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException
                                           or System.Security.Cryptography.CryptographicException)
                {
                    erreur = ex.Message;
                    Console.WriteLine($"[Journaux] Export arrêté : {ex}");
                }
                finally
                {
                    try { if (Directory.Exists(DossierTravail)) Directory.Delete(DossierTravail, recursive: true); }
                    catch (IOException) { }
                }
                if (fichiers.Count > 0 || erreur.Length > 0)
                    Console.WriteLine($"[Journaux] Export : {fichiers.Count} archive(s), {journal} ligne(s) du journal, {staff} du staff." +
                                      (erreur.Length > 0 ? " Arrêté : " + erreur : ""));
                return new BilanExport(fichiers, journal, staff, erreur);
            }
        }

        private long ExporterJournal(DateTime limiteUtc, byte[] cle, List<string> fichiers)
        {
            string limite = Texte(limiteUtc);
            var mois = new List<(string Mois, long Lignes, long Premier, long Dernier)>();
            using (var c = new SqliteConnection(MagasinJournaux.Chaine(_magasin.Chemin)))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT substr(Quand, 1, 7), COUNT(*), MIN(N), MAX(N) FROM Lignes WHERE Quand < $limite GROUP BY 1 ORDER BY 1;";
                cmd.Parameters.AddWithValue("$limite", limite);
                using var r = cmd.ExecuteReader();
                while (r.Read()) mois.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)));
            }

            long total = 0;
            foreach (var m in mois)
            {
                string travail = Path.Combine(DossierTravail, $"{GenreJournaux}-{m.Mois}.db");
                MagasinJournaux.Preparer(travail);
                string comptes;
                using (var c = new SqliteConnection(MagasinJournaux.Chaine(travail)))
                {
                    c.Open();
                    using (var cmd = c.CreateCommand())
                    {
                        cmd.CommandText = "ATTACH DATABASE $source AS source;" +
                                          "INSERT INTO Lignes SELECT * FROM source.Lignes WHERE substr(Quand, 1, 7) = $mois AND Quand < $limite;" +
                                          "DETACH DATABASE source;" +
                                          "PRAGMA journal_mode = DELETE;";
                        cmd.Parameters.AddWithValue("$source", _magasin.Chemin);
                        cmd.Parameters.AddWithValue("$mois", m.Mois);
                        cmd.Parameters.AddWithValue("$limite", limite);
                        cmd.ExecuteNonQuery();
                    }
                    using var liste = c.CreateCommand();
                    liste.CommandText = "SELECT IFNULL(GROUP_CONCAT(DISTINCT Compte), '') FROM Lignes WHERE Compte > 0;";
                    comptes = (string)liste.ExecuteScalar()!;
                }

                Sceller(travail, GenreJournaux, m.Mois, m.Lignes, m.Premier, m.Dernier, comptes, cle, fichiers);

                // Relue et trouvée identique : maintenant seulement, elle quitte la base.
                using var vive = new SqliteConnection(MagasinJournaux.Chaine(_magasin.Chemin));
                vive.Open();
                using var effacer = vive.CreateCommand();
                effacer.CommandText = "DELETE FROM Lignes WHERE substr(Quand, 1, 7) = $mois AND Quand < $limite;";
                effacer.Parameters.AddWithValue("$mois", m.Mois);
                effacer.Parameters.AddWithValue("$limite", limite);
                effacer.ExecuteNonQuery();
                total += m.Lignes;
            }

            if (total > 0)
            {
                using var vive = new SqliteConnection(MagasinJournaux.Chaine(_magasin.Chemin));
                vive.Open();
                using var cmd = vive.CreateCommand();
                cmd.CommandText = "VACUUM;";
                cmd.ExecuteNonQuery();
            }
            return total;
        }

        private long ExporterStaff(DateTime limiteUtc, byte[] cle, List<string> fichiers, out string erreur)
        {
            erreur = "";
            var magasin = _staff();
            if (magasin == null) return 0;

            var mois = magasin.MoisAvant(Texte(limiteUtc));
            if (mois.Count == 0) return 0;

            var controle = magasin.Controler();
            if (!controle.Ok)
            {
                // Une chaîne cassée reste là où on peut la montrer : c'est une preuve.
                erreur = $"journal du staff non sorti : sa chaîne ne se vérifie plus (ligne {controle.PremiereFausse} : {controle.Raison})";
                return 0;
            }

            long total = 0;
            string derniere = "";
            foreach (var m in mois)
            {
                string travail = Path.Combine(DossierTravail, $"{GenreStaff}-{m.Mois}.db");
                magasin.Copier(travail, m.Premier, m.Dernier);
                derniere = Sceller(travail, GenreStaff, m.Mois, m.Lignes, m.Premier, m.Dernier, "", cle, fichiers);
                total += m.Lignes;
            }

            string? rate = magasin.Sortir(mois[^1].Dernier, derniere, _maintenant());
            if (rate != null)
            {
                // Les archives sont faites et les lignes toujours là : rien n'est perdu, le tour suivant recommence.
                erreur = "journal du staff non sorti : " + rate;
                return 0;
            }
            return total;
        }

        /// <summary>Chiffre, relit, compare, inscrit au registre. Rend le nom du fichier.</summary>
        private string Sceller(string travail, string genre, string mois, long lignes, long premier, long dernier, string comptes,
                               byte[] cle, List<string> fichiers)
        {
            string nom = NomLibre(genre, mois);
            string cible = Path.Combine(Dossier, nom);
            string relue = travail + ".relue";
            try
            {
                CoffreArchive.Chiffrer(travail, cible, cle);
                CoffreArchive.Dechiffrer(cible, relue, cle);
                if (CoffreArchive.Empreinte(relue) != CoffreArchive.Empreinte(travail))
                {
                    File.Delete(cible);
                    throw new InvalidDataException($"L'archive {nom} relue n'est pas identique : les lignes restent dans la base.");
                }
            }
            finally
            {
                if (File.Exists(relue)) File.Delete(relue);
            }

            _magasin.NoterArchive(new EntreeArchive(nom, genre, mois, lignes, premier, dernier, new FileInfo(cible).Length,
                CoffreArchive.Empreinte(cible), Texte(_maintenant()), comptes));
            fichiers.Add(nom);
            return nom;
        }

        private string NomLibre(string genre, string mois)
        {
            string nom = $"{genre}-{mois}{Extension}";
            for (int i = 2; File.Exists(Path.Combine(Dossier, nom)); i++) nom = $"{genre}-{mois}-{i}{Extension}";
            return nom;
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        /// <summary>Le registre, plus tout fichier du dossier qu'il ne connaît pas (une base des journaux perdue ne perd pas ses archives).</summary>
        public List<ArchiveVue> Liste()
        {
            var registre = _magasin.Registre();
            var vues = registre.Where(a => File.Exists(Path.Combine(Dossier, a.Fichier)))
                .Select(a => new ArchiveVue(a.Fichier, a.Genre, a.Mois, a.Lignes, a.Octets, a.CreeeLe, EstOuverte(a.Fichier), true)).ToList();
            foreach (string f in Directory.GetFiles(Dossier, "*" + Extension))
            {
                string nom = Path.GetFileName(f);
                if (registre.Any(a => a.Fichier == nom) || !NomValide().IsMatch(nom)) continue;
                var morceaux = nom.Split('-');
                vues.Add(new ArchiveVue(nom, morceaux[0], morceaux[1] + "-" + morceaux[2].Replace(Extension, ""), 0, new FileInfo(f).Length,
                    Texte(File.GetLastWriteTimeUtc(f)), EstOuverte(nom), false));
            }
            return vues;
        }

        private bool EstOuverte(string fichier)
        {
            lock (_ouvertes) return _ouvertes.ContainsKey(fichier);
        }

        /// <summary>« Ouvrir en lecture » : remet l'archive en clair, à part, le temps de la lire.</summary>
        /// <returns>Le texte de ce qui ne va pas, ou null.</returns>
        public string? Ouvrir(string fichier)
        {
            if (!NomValide().IsMatch(fichier)) return "Ce n'est pas le nom d'une archive.";
            string source = Path.Combine(Dossier, fichier);
            if (!File.Exists(source)) return "Cette archive n'est pas là.";
            byte[]? cle = _cle();
            if (cle == null) return "La clé des archives n'est pas rangée.";

            var connue = _magasin.Registre().FirstOrDefault(a => a.Fichier == fichier);
            if (connue != null && connue.Empreinte != CoffreArchive.Empreinte(source))
                return "Ce fichier a changé depuis qu'il a été écrit : il n'est pas ouvert.";

            lock (_ouvertes)
            {
                if (_ouvertes.ContainsKey(fichier))
                {
                    _ouvertes[fichier] = _maintenant();
                    return null;
                }
                Directory.CreateDirectory(DossierOuvertes);
                string cible = CheminOuvert(fichier);
                try
                {
                    CoffreArchive.Dechiffrer(source, cible, cle);
                }
                catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or InvalidDataException or EndOfStreamException)
                {
                    if (File.Exists(cible)) File.Delete(cible);
                    return "Cette archive ne se déchiffre pas : abîmée, ou faite avec une autre clé.";
                }
                _ouvertes[fichier] = _maintenant();
                return null;
            }
        }

        private string CheminOuvert(string fichier) => Path.Combine(DossierOuvertes, fichier + ".db");

        /// <summary>Le fichier en clair d'une archive ouverte, ou null ; une lecture repousse sa fermeture.</summary>
        public string? Ouverte(string fichier)
        {
            lock (_ouvertes)
            {
                if (!_ouvertes.ContainsKey(fichier)) return null;
                _ouvertes[fichier] = _maintenant();
                return CheminOuvert(fichier);
            }
        }

        public void Fermer(string fichier)
        {
            lock (_ouvertes)
            {
                if (!_ouvertes.Remove(fichier)) return;
                SupprimerOuverte(fichier);
            }
        }

        private void SupprimerOuverte(string fichier)
        {
            string cible = CheminOuvert(fichier);
            foreach (string f in new[] { cible, cible + "-wal", cible + "-shm", cible + "-journal" })
            {
                try { if (File.Exists(f)) File.Delete(f); }
                catch (IOException ex) { Console.WriteLine($"[Journaux] {f} : {ex.Message}"); }
            }
        }

        /// <summary>Ferme ce qui ne sert plus.</summary>
        public void FermerLesOubliees()
        {
            lock (_ouvertes)
            {
                foreach (var o in _ouvertes.Where(o => _maintenant() - o.Value > DureeOuverture).Select(o => o.Key).ToList())
                {
                    _ouvertes.Remove(o);
                    SupprimerOuverte(o);
                }
            }
        }

        // ─── Le temps qui passe ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Efface les archives du journal qui ont fait leur temps, sauf celles qui citent un compte dont
        /// une sanction est en cours [RF.20]. Celles du staff ne bougent pas (5.15). Rend (effacées, gardées).
        /// </summary>
        public (int Effacees, int Gardees) Expirer(int mois, Func<long, bool> sanctionEnCours)
        {
            int effacees = 0, gardees = 0;
            foreach (var a in _magasin.Registre().Where(a => a.Genre == GenreJournaux))
            {
                if (!DateTime.TryParseExact(a.Mois + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var debut)) continue;
                if (debut.AddMonths(1 + mois) > _maintenant()) continue;

                var comptes = a.Comptes.Split(',', StringSplitOptions.RemoveEmptyEntries);
                if (comptes.Any(x => long.TryParse(x, out long compte) && sanctionEnCours(compte)))
                {
                    gardees++;
                    continue;
                }

                Fermer(a.Fichier);
                string chemin = Path.Combine(Dossier, a.Fichier);
                if (File.Exists(chemin)) File.Delete(chemin);
                _magasin.OublierArchive(a.Fichier);
                ActivityJournal.Current.Write("journaux.archive_expiree", details: new { a.Fichier, a.Lignes });
                effacees++;
            }
            return (effacees, gardees);
        }

        // ─── La chaîne entière ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Relit toute la chaîne du staff, de la toute première ligne : chaque archive déchiffrée dans
        /// l'ordre, puis la base. Une archive retirée, changée ou manquante, ou une ancre qui ne
        /// colle pas, se voit ici.
        /// </summary>
        public ControleComplet Controler()
        {
            var magasin = _staff();
            if (magasin == null) return new ControleComplet(false, 0, 0, 0, "le journal du staff n'est pas ouvert");
            byte[]? cle = _cle();

            var controleVif = magasin.Controler();
            if (!controleVif.Ok) return new ControleComplet(false, controleVif.Lignes, 0, controleVif.PremiereFausse, controleVif.Raison);

            var ancres = magasin.Ancres();
            var suite = new SuiteChaine(ancres);
            var archives = _magasin.Registre().Where(a => a.Genre == GenreStaff).OrderBy(a => a.PremierN).ToList();
            if (archives.Count > 0 && cle == null)
                return new ControleComplet(false, 0, 0, 0, "la clé des archives n'est pas rangée");

            string dossier = Path.Combine(Dossier, "controle");
            try
            {
                Directory.CreateDirectory(dossier);
                foreach (var a in archives)
                {
                    string source = Path.Combine(Dossier, a.Fichier);
                    if (!File.Exists(source))
                        return new ControleComplet(false, suite.Dernier, archives.Count, a.PremierN, $"l'archive {a.Fichier} n'est plus là");
                    if (CoffreArchive.Empreinte(source) != a.Empreinte)
                        return new ControleComplet(false, suite.Dernier, archives.Count, a.PremierN, $"l'archive {a.Fichier} a changé");

                    string clair = Path.Combine(dossier, a.Fichier + ".db");
                    CoffreArchive.Dechiffrer(source, clair, cle!);
                    foreach (var l in new MagasinJournalStaff(clair).Toutes())
                    {
                        if (suite.Ajouter(l) is { } raison)
                            return new ControleComplet(false, l.N, archives.Count, l.N, $"{a.Fichier} : {raison}");
                    }
                }
                foreach (var l in magasin.Toutes())
                {
                    if (suite.Ajouter(l) is { } raison)
                        return new ControleComplet(false, l.N, archives.Count, l.N, raison);
                }
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or InvalidDataException or EndOfStreamException)
            {
                return new ControleComplet(false, suite.Dernier, archives.Count, suite.Dernier + 1, "une archive ne se déchiffre pas");
            }
            finally
            {
                try { if (Directory.Exists(dossier)) Directory.Delete(dossier, recursive: true); }
                catch (IOException) { }
            }

            if (suite.AncreManquante() is { } ancre)
                return new ControleComplet(false, suite.Dernier, archives.Count, ancre.N, $"l'ancre du {ancre.Jour} a vu la ligne {ancre.N}, qui n'existe plus");
            return new ControleComplet(true, suite.Dernier, archives.Count, 0, "");
        }

        /// <summary>La chaîne, ligne après ligne. Une ligne déjà vue et identique (un export repris) ne compte pas deux fois.</summary>
        private sealed class SuiteChaine
        {
            private readonly Dictionary<long, AncreStaff> _ancres;
            private string _empreinte = MagasinJournalStaff.Origine;

            public long Dernier { get; private set; }

            public SuiteChaine(IEnumerable<AncreStaff> ancres)
                => _ancres = ancres.GroupBy(a => a.N).ToDictionary(g => g.Key, g => g.First());

            /// <summary>Le texte de ce qui ne va pas, ou null.</summary>
            public string? Ajouter(LigneStaff l)
            {
                if (l.N <= Dernier) return null;
                if (l.N != Dernier + 1) return $"la ligne {Dernier + 1} a disparu";
                if (l.Precedente != _empreinte) return "elle ne s'accroche pas à la ligne d'avant";
                if (MagasinJournalStaff.Calculer(l.Precedente, l.N, l.Quand, l.Origine, l.Compte, l.Nom, l.Action, l.Cible, l.Details) != l.Empreinte)
                    return "son contenu a changé";
                if (_ancres.TryGetValue(l.N, out var a) && a.Empreinte != l.Empreinte)
                    return $"elle ne correspond plus à l'ancre du {a.Jour}";

                _empreinte = l.Empreinte;
                Dernier = l.N;
                return null;
            }

            public AncreStaff? AncreManquante() => _ancres.Values.Where(a => a.N > Dernier).OrderBy(a => a.N).FirstOrDefault();
        }
    }
}
