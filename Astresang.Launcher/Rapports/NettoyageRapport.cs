using Astresang.Core.Securite;
using System;
using System.Text.RegularExpressions;

namespace Astresang.Launcher.Rapports
{
    /// <summary>
    /// Nettoie ce qui part avec un rapport (S8.16 : « nom d'utilisateur Windows retiré ») : le dossier du profil Windows,
    /// le nom d'utilisateur et le nom du PC où qu'ils soient, les valeurs de jeton, hash, mot de passe, clé ou ticket. Le
    /// journal du jeu l'est déjà à l'écriture (D1a-37) et le panel le refait (adresses, courriels) : ceci couvre aussi le
    /// petit journal du launcher. Mêmes marques que le mod (<c>&lt;utilisateur&gt;</c>, <c>&lt;pc&gt;</c>, <c>&lt;retiré&gt;</c>).
    /// </summary>
    public sealed class NettoyageRapport
    {
        public const string Utilisateur = "<utilisateur>";
        public const string Pc = "<pc>";
        public const string Retire = "<retiré>";

        private static readonly Regex DossierProfil = new(
            @"(?i)(\b[a-z]:[\\/]+(?:users|utilisateurs|documents and settings)[\\/]+)(?!<utilisateur>)[^\\/\r\n""'<>|:*?]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly Regex? _noms;

        public NettoyageRapport(string? nomUtilisateur = null, string? nomPc = null)
        {
            nomUtilisateur ??= Environment.UserName;
            nomPc ??= Environment.MachineName;
            string motifs = "";
            // Moins de 3 lettres : on effacerait des morceaux de mots ordinaires.
            if (!string.IsNullOrWhiteSpace(nomUtilisateur) && nomUtilisateur.Trim().Length >= 3)
                motifs += "(?<u>" + Regex.Escape(nomUtilisateur.Trim()) + ")";
            if (!string.IsNullOrWhiteSpace(nomPc) && nomPc.Trim().Length >= 3)
                motifs += (motifs.Length > 0 ? "|" : "") + "(?<p>" + Regex.Escape(nomPc.Trim()) + ")";
            if (motifs.Length > 0)
                _noms = new Regex(@"(?i)(?<![\p{L}\p{N}_])(?:" + motifs + @")(?![\p{L}\p{N}_])", RegexOptions.CultureInvariant);
        }

        public string Nettoyer(string? texte)
        {
            if (string.IsNullOrEmpty(texte)) return "";
            string t = DossierProfil.Replace(texte, "$1" + Utilisateur);
            if (_noms != null) t = _noms.Replace(t, m => m.Groups["u"].Success ? Utilisateur : Pc);
            return MasquageJournal.Texte(t, Retire);
        }
    }
}
