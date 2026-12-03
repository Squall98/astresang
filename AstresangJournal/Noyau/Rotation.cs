using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Les fichiers du dossier <c>UserData\Journal\</c> : un nom par session, et la rotation qui ne
    /// garde que les 10 dernières sessions (cahier 11.3). Seuls les fichiers <c>session-*</c> du mod
    /// sont touchés ; ceux des mods d'essai (essai-fluidite-*.log) restent.
    /// </summary>
    public static class Rotation
    {
        public const string Prefixe = "session-";
        public const string Resume = "derniere-session.json";
        public const int Garder = 10;
        /// <summary>La copie complète des messages de Unity d'une session (son Player.log à elle).</summary>
        public const string PrefixeUnity = "unity-";

        /// <summary>« session-20261028-101500 » → « unity-20261028-101500.log ».</summary>
        public static string NomUnity(string session) =>
            PrefixeUnity + (session.StartsWith(Prefixe, StringComparison.Ordinal) ? session.Substring(Prefixe.Length) : session) + ".log";

        public static string NomSession(DateTime debut) =>
            Prefixe + debut.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

        /// <summary>Un nom libre : si le nom de la seconde est pris (deux lancements dans la même seconde), on ajoute -2, -3…</summary>
        public static string NomLibre(string dossier, DateTime debut)
        {
            string nom = NomSession(debut);
            string essai = nom;
            for (int i = 2; File.Exists(Path.Combine(dossier, essai + ".log")); i++) essai = nom + "-" + i;
            return essai;
        }

        /// <summary>Les sessions du dossier, de la plus ancienne à la plus récente (nom sans extension).</summary>
        public static List<string> Sessions(string dossier)
        {
            if (!Directory.Exists(dossier)) return new List<string>();
            return Directory.EnumerateFiles(dossier, Prefixe + "*.log")
                .Select(Path.GetFileNameWithoutExtension)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Avant d'ouvrir une nouvelle session : ne garde que les <paramref name="garderAvant"/> plus
        /// récentes (journal, résumé et copie de Unity ensemble), pour qu'avec la nouvelle il y en ait <see cref="Garder"/>.
        /// Renvoie le nombre de sessions retirées. Un fichier encore ouvert ailleurs est laissé.
        /// </summary>
        public static int Tourner(string dossier, int garderAvant = Garder - 1)
        {
            List<string> sessions = Sessions(dossier);
            int retirees = 0;
            for (int i = 0; i < sessions.Count - Math.Max(0, garderAvant); i++)
            {
                bool ok = true;
                foreach (string nom in new[] { sessions[i] + ".log", sessions[i] + ".json", NomUnity(sessions[i]) })
                {
                    string f = Path.Combine(dossier, nom);
                    try { if (File.Exists(f)) File.Delete(f); }
                    catch (IOException) { ok = false; }
                    catch (UnauthorizedAccessException) { ok = false; }
                }
                if (ok) retirees++;
            }
            return retirees;
        }
    }
}
