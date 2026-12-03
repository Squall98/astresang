using Astresang.Core.Securite;
using System;
using System.Text.RegularExpressions;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Nettoyage de chaque ligne avant qu'elle soit écrite (cahier 11.3, S8.16, S7.39) : rien de
    /// personnel ni de secret ne doit rester dans le journal, qui pourra partir avec un signalement.
    /// </summary>
    /// <remarks>
    /// Retiré : le nom du profil dans le dossier des utilisateurs de Windows (« Users » ou
    /// « Utilisateurs », puis le nom, qui devient &lt;utilisateur&gt;), le nom d'utilisateur et le nom du PC où qu'ils soient,
    /// le hash du Zaap sous ses trois formes (<c>ZAAP_HASH = …</c> de AstresangFix, <c>hash=…</c> de
    /// <c>ZaapClient.Connect</c>, <c>--hash, …</c> de la ligne de commande du jeu), les jetons,
    /// mots de passe, clés et tickets, les adresses IP et les adresses de
    /// courriel. Aucun nom interdit n'est écrit ici : la liste resterait dans un mod publié.
    /// </remarks>
    public sealed class Nettoyage
    {
        public const string Utilisateur = "<utilisateur>";
        public const string Pc = "<pc>";
        public const string Retire = "<retiré>";
        public const string Ip = "<ip>";
        public const string Courriel = "<courriel>";

        private static readonly Regex DossierUtilisateur = new Regex(
            @"(?i)(\b[a-z]:[\\/]+(?:users|utilisateurs|documents and settings)[\\/]+)(?!<utilisateur>)[^\\/\r\n""'<>|:*?]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly Regex _noms;

        /// <param name="nomUtilisateur">nom d'utilisateur Windows (Environment.UserName)</param>
        /// <param name="nomPc">nom du PC (Environment.MachineName)</param>
        public Nettoyage(string nomUtilisateur, string nomPc)
        {
            string motifs = "";
            // Moins de 3 lettres : on effacerait des morceaux de mots ordinaires.
            if (!string.IsNullOrWhiteSpace(nomUtilisateur) && nomUtilisateur.Trim().Length >= 3)
                motifs += "(?<u>" + Regex.Escape(nomUtilisateur.Trim()) + ")";
            if (!string.IsNullOrWhiteSpace(nomPc) && nomPc.Trim().Length >= 3)
                motifs += (motifs.Length > 0 ? "|" : "") + "(?<p>" + Regex.Escape(nomPc.Trim()) + ")";
            if (motifs.Length > 0)
                _noms = new Regex(@"(?i)(?<![\p{L}\p{N}_])(?:" + motifs + @")(?![\p{L}\p{N}_])",
                    RegexOptions.Compiled | RegexOptions.CultureInvariant);
        }

        public string Nettoyer(string texte)
        {
            if (string.IsNullOrEmpty(texte)) return texte ?? "";
            string t = DossierUtilisateur.Replace(texte, "$1" + Utilisateur);
            if (_noms != null)
                t = _noms.Replace(t, m => m.Groups["u"].Success ? Utilisateur : Pc);
            return MasquageJournal.Texte(t, Retire, Ip, Courriel);
        }
    }
}
