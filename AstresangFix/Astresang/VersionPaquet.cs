using System;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : le mod dit la version du paquet « mod » publié, pas un numéro écrit dans son code.
    /// </summary>
    /// <remarks>
    /// Étape DL-18 (défaut n° 10 de la recette DL-17 : le journal disait « Version: 1.4.0 » alors que le paquet publié
    /// était le 1.5.0). Le launcher donne au jeu les versions des paquets posés dans la variable d'environnement
    /// <c>ASTRESANG_VERSIONS_PAQUETS</c> (réglage <c>jeu.variable_versions</c> de son <c>distribution.json</c>), sous la forme
    /// « chargeur=0.7.3+6.0.36;client=3.6.10.11;mod=1.5.0 ». Sans elle (jeu lancé à la main, copie de développement jamais
    /// mise à jour) : la version de la DLL (<c>MelonInfo</c>), suivie de « (DLL) ».
    ///
    /// Journal : la ligne « Version: 1.5.0 (paquet publié) » de l'en-tête du mod (Class1.cs). Sans Unity ni MelonLoader :
    /// compilé aussi dans les tests (<c>VersionPaquetTests</c>).
    /// </remarks>
    internal static class VersionPaquet
    {
        /// <summary>Le nom de la variable, le même que le réglage du launcher (valeur de repli de son code).</summary>
        internal const string Variable = "ASTRESANG_VERSIONS_PAQUETS";

        /// <summary>Le nom du paquet du mod dans la liste signée (<c>paquets.base</c> du launcher).</summary>
        internal const string PaquetMod = "mod";

        /// <summary>La ligne de l'en-tête, depuis l'environnement du jeu.</summary>
        internal static string Lire(string versionDll)
            => Texte(Environment.GetEnvironmentVariable(Variable), versionDll);

        /// <summary>« 1.5.0 (paquet publié) », ou « 1.4.0 (DLL) » si le launcher n'a rien donné.</summary>
        internal static string Texte(string brut, string versionDll)
        {
            string paquet = Version(brut, PaquetMod);
            return paquet.Length > 0 ? paquet + " (paquet publié)" : versionDll + " (DLL)";
        }

        /// <summary>La version d'un paquet dans « a=1;b=2 » (vide si absent ou mal écrit).</summary>
        internal static string Version(string brut, string paquet)
        {
            if (string.IsNullOrWhiteSpace(brut)) return "";
            foreach (string morceau in brut.Split(';'))
            {
                int egal = morceau.IndexOf('=');
                if (egal <= 0) continue;
                if (!string.Equals(morceau.Substring(0, egal).Trim(), paquet, StringComparison.Ordinal)) continue;
                string v = morceau.Substring(egal + 1).Trim();
                // Une version, pas une phrase : chiffres, lettres, points, plus et tirets, courte.
                if (v.Length == 0 || v.Length > 40) return "";
                foreach (char c in v)
                    if (!(char.IsLetterOrDigit(c) || c == '.' || c == '+' || c == '-')) return "";
                return v;
            }
            return "";
        }
    }
}
