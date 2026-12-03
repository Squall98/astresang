using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Astresang.Launcher
{
    /// <summary>
    /// La version que le dossier du client dit être (étape D1b-224, L2) : la ligne <c>Version=…</c> de
    /// <c>Dofus_Data\StreamingAssets\version</c>. Le serveur l'annonce (vitrine, état, panel) et le launcher la
    /// montre : c'est le client réellement installé (3.6.10.11), pas la constante du protocole (<c>Contract.Version</c>).
    /// </summary>
    public static class VersionDuClient
    {
        /// <summary>Le fichier de la version, depuis le dossier du client.</summary>
        public static string CheminRelatif { get; } = Path.Combine("Dofus_Data", "StreamingAssets", "version");

        /// <summary>Des chiffres et des points seulement : la valeur finit dans des adresses et des noms de fichier.</summary>
        private static readonly Regex Forme = new(@"^\d{1,6}(\.\d{1,6}){1,5}$", RegexOptions.CultureInvariant);

        /// <summary>La version du client (ex. <c>3.6.10.11</c>), ou null si elle ne se lit pas.</summary>
        public static string? Lire(string? dossierClient)
        {
            if (string.IsNullOrEmpty(dossierClient)) return null;
            try
            {
                string chemin = Path.Combine(dossierClient, CheminRelatif);
                if (!File.Exists(chemin)) return null;
                foreach (string ligne in File.ReadLines(chemin))
                {
                    int egal = ligne.IndexOf('=');
                    if (egal <= 0) continue;
                    if (!ligne.Substring(0, egal).Trim().Equals("Version", StringComparison.OrdinalIgnoreCase)) continue;
                    string valeur = ligne.Substring(egal + 1).Trim();
                    return Forme.IsMatch(valeur) ? valeur : null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }
}
