namespace Astresang.Manifeste
{
    /// <summary>
    /// Le contrôle des chemins d'une liste [11.5] : ni chemin absolu, ni <c>..</c>, ni <c>:</c>, jamais
    /// hors du dossier d'installation ; jonctions et liens refusés. Une liste signée mais piégée est
    /// refusée quand même : la signature dit qui l'a faite, pas qu'elle est sans erreur.
    /// </summary>
    public static class CheminSur
    {
        private static readonly HashSet<string> Reserves = new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
            "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
            "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
        };

        private const string Interdits = "\\:*?\"<>|";

        /// <summary>Vrai si le chemin relatif est acceptable ; sinon <paramref name="raison"/> dit pourquoi (code court).</summary>
        public static bool EstValide(string? chemin, out string raison, int longueurMax = 240)
        {
            raison = "";
            if (string.IsNullOrEmpty(chemin)) { raison = "vide"; return false; }
            if (chemin.Length > longueurMax) { raison = "trop-long"; return false; }
            if (chemin[0] == '/') { raison = "absolu"; return false; }

            foreach (char c in chemin)
            {
                if (c < 0x20 || c == 0x7f) { raison = "controle"; return false; }
                if (Interdits.IndexOf(c) >= 0) { raison = c == ':' ? "deux-points" : c == '\\' ? "barre-inverse" : "caractere"; return false; }
            }

            foreach (string morceau in chemin.Split('/'))
            {
                if (morceau.Length == 0) { raison = "morceau-vide"; return false; }
                if (morceau == "." || morceau == "..") { raison = "point"; return false; }
                if (morceau.Length > 255) { raison = "trop-long"; return false; }
                if (morceau[^1] == '.' || morceau[^1] == ' ' || morceau[0] == ' ') { raison = "fin"; return false; }
                int point = morceau.IndexOf('.');
                string tete = point < 0 ? morceau : morceau[..point];
                if (Reserves.Contains(tete.TrimEnd())) { raison = "nom-reserve"; return false; }
            }
            return true;
        }

        public static void Exiger(string? chemin, int longueurMax = 240)
        {
            if (!EstValide(chemin, out string raison, longueurMax))
                throw new ManifesteException(Motifs.Chemin, raison + " : " + (chemin ?? ""));
        }

        /// <summary>
        /// Le chemin complet d'une entrée sous <paramref name="racine"/>. Refuse un chemin qui sort de la
        /// racine et tout lien ou jonction déjà présent entre la racine et le fichier.
        /// </summary>
        public static string Resoudre(string racine, string chemin, int longueurMax = 240)
        {
            Exiger(chemin, longueurMax);
            string baseComplete = Path.GetFullPath(racine);
            string avecSep = Path.EndsInDirectorySeparator(baseComplete) ? baseComplete : baseComplete + Path.DirectorySeparatorChar;
            string complet = Path.GetFullPath(Path.Combine(avecSep, chemin.Replace('/', Path.DirectorySeparatorChar)));

            StringComparison comparaison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!complet.StartsWith(avecSep, comparaison))
                throw new ManifesteException(Motifs.Chemin, "hors-racine : " + chemin);

            // Chaque morceau déjà présent sur le disque : ni lien symbolique, ni jonction.
            string courant = avecSep.TrimEnd(Path.DirectorySeparatorChar);
            foreach (string morceau in chemin.Split('/'))
            {
                courant = Path.Combine(courant, morceau);
                FileSystemInfo? info = Directory.Exists(courant) ? new DirectoryInfo(courant)
                                     : File.Exists(courant) ? new FileInfo(courant) : null;
                if (info == null) break;
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null)
                    throw new ManifesteException(Motifs.Lien, chemin);
            }
            return complet;
        }

        /// <summary>Clé de comparaison d'un chemin (Windows ne distingue pas la casse).</summary>
        public static string Cle(string chemin) => chemin.ToUpperInvariant();
    }
}
