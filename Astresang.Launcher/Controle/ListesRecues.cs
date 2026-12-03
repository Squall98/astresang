using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Astresang.Launcher.Controle
{
    /// <summary>Une ligne d'une des deux listes : le nom d'un mod (ou le motif d'un fichier interdit) et, parfois, une empreinte.</summary>
    public sealed record LigneControle(string Nom, string Empreinte);

    /// <summary>
    /// Les deux listes du serveur (route <c>v1/controle/listes</c>, DP-30) : mods autorisés et fichiers interdits, avec leur
    /// <c>revision</c>. Le launcher les garde sur le PC (hors du dossier du jeu) pour juger quand le serveur ne répond pas.
    /// Les règles de jugement sont celles du serveur (<c>docs\api-launcher.md</c> § 4) : nom du fichier sans dossier,
    /// sans casse ; <c>*</c> et <c>?</c> pour les interdits ; une ligne avec empreinte n'accepte (ou ne vise) que ce fichier.
    /// </summary>
    public sealed class ListesRecues
    {
        public string Revision { get; init; } = "";
        public IReadOnlyList<LigneControle> ModsAutorises { get; init; } = Array.Empty<LigneControle>();
        public IReadOnlyList<LigneControle> FichiersInterdits { get; init; } = Array.Empty<LigneControle>();

        /// <summary>Aucune liste connue (premier lancement, serveur sans contrôle) : rien n'est jugé sur le PC.</summary>
        public static readonly ListesRecues Aucune = new();

        public bool Connue => Revision.Length > 0;

        /// <summary>Lit la réponse du serveur ; null si elle ne ressemble pas à des listes.</summary>
        public static ListesRecues? Lire(JsonElement corps)
        {
            if (corps.ValueKind != JsonValueKind.Object) return null;
            if (!corps.TryGetProperty("revision", out var rev) || rev.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(rev.GetString())) return null;
            return new ListesRecues
            {
                Revision = rev.GetString()!,
                ModsAutorises = Lignes(corps, "modsAutorises", "nom"),
                FichiersInterdits = Lignes(corps, "fichiersInterdits", "motif"),
            };
        }

        private static List<LigneControle> Lignes(JsonElement corps, string champ, string cle)
        {
            var r = new List<LigneControle>();
            if (!corps.TryGetProperty(champ, out var liste) || liste.ValueKind != JsonValueKind.Array) return r;
            foreach (var e in liste.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string nom = Texte(e, cle).Trim();
                if (nom.Length == 0) continue;
                r.Add(new LigneControle(nom, Texte(e, "empreinte").Trim().ToLowerInvariant()));
            }
            return r;
        }

        private static string Texte(JsonElement e, string champ)
            => e.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        // ─── Juger (comme le serveur) ───────────────────────────────────────────────────────

        /// <summary>Le nom du fichier sans dossier.</summary>
        public static string NomSeul(string fichier)
        {
            string n = (fichier ?? "").Replace('\\', '/');
            return n[(n.LastIndexOf('/') + 1)..].Trim();
        }

        /// <summary>Le nom d'un mod tel que la liste l'écrit : sans dossier ni extension <paramref name="extension"/>.</summary>
        public static string NomCourt(string fichier, string extension = ".dll")
        {
            string n = NomSeul(fichier);
            return extension.Length > 0 && n.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? n[..^extension.Length] : n;
        }

        public bool ModAutorise(string fichier, string empreinte, string extension = ".dll")
        {
            string nom = NomCourt(fichier, extension);
            return ModsAutorises.Any(e => string.Equals(e.Nom, nom, StringComparison.OrdinalIgnoreCase)
                                          && (e.Empreinte.Length == 0 || string.Equals(e.Empreinte, empreinte, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>Vrai si une ligne des interdits demande l'empreinte d'un fichier de ce nom (sinon on ne la calcule pas).</summary>
        public bool DemandeEmpreinte(string nom, IReadOnlyList<string> extensionsPourEtoile)
        {
            string n = NomSeul(nom);
            foreach (var e in FichiersInterdits)
            {
                if (e.Empreinte.Length == 0) continue;
                if (e.Nom == "*")
                {
                    if (extensionsPourEtoile.Any(x => n.EndsWith(x, StringComparison.OrdinalIgnoreCase))) return true;
                }
                else if (Correspond(e.Nom, n)) return true;
            }
            return false;
        }

        /// <summary>La ligne des interdits que ce fichier touche, ou null. L'empreinte n'est demandée que si une ligne en a besoin.</summary>
        public LigneControle? Interdit(string fichier, Func<string> empreinte)
        {
            string nom = NomSeul(fichier);
            string? lue = null;
            foreach (var e in FichiersInterdits)
            {
                if (e.Empreinte.Length == 0)
                {
                    if (Correspond(e.Nom, nom)) return e;
                    continue;
                }
                if (e.Nom != "*" && !Correspond(e.Nom, nom)) continue;
                lue ??= empreinte() ?? "";
                if (string.Equals(e.Empreinte, lue, StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }

        /// <summary><c>*</c> = n'importe quelle suite, <c>?</c> = un caractère, sans casse (comme le serveur).</summary>
        public static bool Correspond(string motif, string nom)
        {
            string regex = "^" + Regex.Escape(motif).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            try { return Regex.IsMatch(nom, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        // ─── Gardées sur le PC ──────────────────────────────────────────────────────────────

        private sealed record Fichier(string Revision, List<LigneControle> ModsAutorises, List<LigneControle> FichiersInterdits);

        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        public static string CheminDans(string dossierEtat) => Path.Combine(dossierEtat, "listes.json");

        public void Sauver(string dossierEtat)
        {
            try
            {
                Directory.CreateDirectory(dossierEtat);
                string chemin = CheminDans(dossierEtat);
                File.WriteAllText(chemin + ".tmp", JsonSerializer.Serialize(new Fichier(Revision, ModsAutorises.ToList(), FichiersInterdits.ToList()), Json));
                File.Move(chemin + ".tmp", chemin, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Launcher] Contrôle : listes non gardées sur le PC : {ex.Message}");
            }
        }

        public static ListesRecues Charger(string dossierEtat)
        {
            try
            {
                string chemin = CheminDans(dossierEtat);
                if (!File.Exists(chemin)) return Aucune;
                var f = JsonSerializer.Deserialize<Fichier>(File.ReadAllText(chemin));
                if (f == null || string.IsNullOrEmpty(f.Revision)) return Aucune;
                return new ListesRecues { Revision = f.Revision, ModsAutorises = f.ModsAutorises ?? new(), FichiersInterdits = f.FichiersInterdits ?? new() };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return Aucune;
            }
        }
    }
}
