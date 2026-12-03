using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Launcher;
using Astresang.Server.Reglages;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Le numéro de version du projet (« V265 ») mis dans les rapports de bugs et de plantage (D1b-130, INV-149) : la
    /// version en place notée par <c>outils\versions\versions.py</c>. Relu quand le fichier change, car la version se
    /// fait après la publication. Fichier absent (copie d'atelier, autre machine) : la version de l'assemblage.
    /// </summary>
    public static class VersionDuProjet
    {
        private static readonly Regex Forme = new(@"^V[0-9]{1,6}$", RegexOptions.CultureInvariant);
        private static readonly object Verrou = new();
        private static (string Chemin, DateTime Ecrit, string Version) _lue;

        public static string Actuelle()
        {
            try
            {
                string relatif = ReglagesServeur.Valeur(ReglagesVersionDuProjet.Fichier).Trim();
                if (relatif.Length > 0 && Lire(Path.GetFullPath(Path.Combine(Paths.Root, relatif))) is { Length: > 0 } v) return v;
            }
            catch (Exception ex) { Console.WriteLine($"[Version] Version du projet illisible : {ex.GetType().Name}"); }
            return typeof(VersionDuProjet).Assembly.GetName().Version?.ToString() ?? "";
        }

        /// <summary>La version en place écrite dans ce fichier, ou vide.</summary>
        internal static string Lire(string chemin)
        {
            if (!File.Exists(chemin)) return "";
            DateTime ecrit = File.GetLastWriteTimeUtc(chemin);
            lock (Verrou)
            {
                if (_lue.Chemin == chemin && _lue.Ecrit == ecrit) return _lue.Version;
                string version = "";
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                    if (doc.RootElement.TryGetProperty("en_place", out var v) && v.ValueKind == JsonValueKind.String
                        && Forme.IsMatch(v.GetString() ?? "")) version = v.GetString()!;
                }
                catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
                _lue = (chemin, ecrit, version);
                return version;
            }
        }
    }

    internal sealed class ReglagesVersionDuProjet : IDeclareReglages
    {
        public const string Fichier = "serveur.version_fichier";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(Fichier, "Launcher",
                "Le fichier qui dit la version du projet en place, mise dans les rapports de bugs (chemin depuis le dossier du serveur).",
                "../versions/etat.json");
        }
    }
}
