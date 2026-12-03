using System;
using System.Collections.Generic;
using System.IO;
using MelonLoader;
using MelonLoader.Utils;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : les cinématiques officielles sont lues depuis le PC, plus depuis le CDN d'Ankama.
    /// </summary>
    /// <remarks>
    /// Décision MA.8 (étape D0-05). Le client fabrique l'adresse en dur, dans fud.binq :
    ///   https://dofus2.cdn.ankama.com/content/cinematics_videos/{n°}.mp4   (le n° 10 : .../{langue}/10.mp4)
    /// Les fichiers ont été téléchargés une fois, au même chemin, dans le dossier « contenu » du client :
    ///   &lt;client&gt;\contenu\cinematics_videos\1.mp4, ...\fr\10.mp4
    /// Toute adresse du CDN sous « content/ » est donc réécrite vers ce dossier si le fichier y est ;
    /// sinon elle reste telle quelle et le garde Zéro Ankama la bloque. Plus tard, le serveur
    /// d'Astresang pourra les servir : il suffira de changer le dossier en adresse.
    ///
    /// Journal : « [Astresang] Cinématiques : lue depuis le PC : … » (ou « absente du PC »).
    /// </remarks>
    internal static class Cinematiques
    {
        private const string Cdn = "https://dofus2.cdn.ankama.com/content/";

        private static string _dossier;
        private static readonly HashSet<string> Absents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string Dossier
        {
            get
            {
                if (_dossier != null) return _dossier;
                try { _dossier = Path.GetFullPath(Path.Combine(MelonEnvironment.GameRootDirectory, "contenu")); }
                catch { _dossier = ""; }
                return _dossier;
            }
        }

        /// <summary>
        /// Une adresse du CDN dont le fichier est sur le PC devient ce fichier : un chemin pour
        /// VideoPlayer, une adresse file:/// pour UnityWebRequest (<paramref name="enUri"/>).
        /// </summary>
        public static bool VersFichier(ref string url, bool enUri)
        {
            if (url == null || !url.StartsWith(Cdn, StringComparison.OrdinalIgnoreCase) || Dossier.Length == 0) return false;

            string relatif = url.Substring(Cdn.Length);
            int fin = relatif.IndexOfAny(new[] { '?', '#' });
            if (fin >= 0) relatif = relatif.Substring(0, fin);
            string chemin = Path.GetFullPath(Path.Combine(Dossier, relatif.Replace('/', Path.DirectorySeparatorChar)));

            // Rien en dehors du dossier (« ../ » dans une adresse).
            if (!chemin.StartsWith(Dossier + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            if (!File.Exists(chemin))
            {
                lock (Absents)
                {
                    if (Absents.Add(chemin)) MelonLogger.Msg($"Cinématiques : absente du PC, bloquée : {url}");
                }
                return false;
            }

            string avant = url;
            url = enUri ? new Uri(chemin).AbsoluteUri : chemin;
            MelonLogger.Msg($"Cinématiques : lue depuis le PC : {avant} -> {url}");
            return true;
        }
    }
}
