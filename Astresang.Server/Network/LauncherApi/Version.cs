using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Astresang.Server.Reglages;

namespace Astresang.Server.Network
{
    /// <summary>
    /// La version minimale imposée par le serveur [B5] (étape DL-08) : route <c>/api/lanceur/v1/version</c>, lue par le
    /// launcher <b>avant</b> la connexion (GET ou POST, sans jeton). Elle dit :
    /// <list type="bullet">
    /// <item><c>launcherMin</c> : la plus petite version du launcher acceptée (vide = aucune) ;</item>
    /// <item><c>serieMin</c> : la plus petite série de la liste signée (<c>paquets.json</c>) acceptée : un launcher qui
    /// ne voit qu'une liste plus ancienne (cache, adresse bloquée) sait qu'il n'est pas à jour ;</item>
    /// <item><c>paquetsMin</c> : la plus petite version par paquet (<c>mod</c>, <c>client</c>…), réglage
    /// <c>lanceur.paquets_min</c> écrit <c>mod=3;client=1</c>.</item>
    /// </list>
    /// Le motif est stable (le launcher met sa phrase) : un ticket demandé par un launcher trop vieux est refusé en
    /// <c>426 version</c> (<see cref="Refus"/>) ; un launcher qui ne dit pas sa version n'est refusé que si une version
    /// minimale est posée. Rien d'Ankama ici : les fichiers viennent de la liste signée d'Astresang [S8.1, S8.2].
    /// </summary>
    public static class VersionLanceur
    {
        public const string Route = "v1/version";
        public const string Motif = "version";
        public const int CodeHttp = 426;

        public static bool EstAMoi(string chemin) => chemin == Route;

        /// <summary>Ce que le launcher lit au démarrage.</summary>
        public static ControlApi.Respuesta Responder()
        {
            var (launcher, serie, paquets) = Actuelles();
            return new ControlApi.Respuesta(200, JsonSerializer.Serialize(new
            {
                launcherMin = launcher,
                serieMin = serie,
                paquetsMin = paquets,
            }));
        }

        /// <summary>
        /// Le refus d'un ticket demandé par un launcher plus vieux que <c>launcherMin</c> ; null si permis.
        /// <paramref name="versionLanceur"/> : le champ <c>versionLanceur</c> du corps (vide pour un launcher d'avant DL-08).
        /// </summary>
        public static ControlApi.Respuesta? Refus(string versionLanceur, string langue = "fr")
        {
            string min = Actuelles().Launcher;
            if (min.Length == 0) return null;
            if (versionLanceur.Length > 0 && Comparer(versionLanceur, min) >= 0) return null;
            return new ControlApi.Respuesta(CodeHttp, JsonSerializer.Serialize(new
            {
                code = Motif,
                message = Phrase(langue),
                launcherMin = min,
            }));
        }

        /// <summary>Les valeurs en cours (réglages du panel ; repli : aucune contrainte).</summary>
        public static (string Launcher, long Serie, Dictionary<string, string> Paquets) Actuelles()
        {
            string launcher = Lire(ReglagesVersionLanceur.LauncherMin, "").Trim();
            long serie = 0;
            try { serie = ReglagesServeur.Entier(ReglagesVersionLanceur.SerieMin); }
            catch (Exception) { serie = 0; }
            return (launcher, serie, Paquets(Lire(ReglagesVersionLanceur.PaquetsMin, "")));
        }

        /// <summary><c>mod=3;client=1</c> → { mod: 3, client: 1 } (entrées mal formées ignorées).</summary>
        public static Dictionary<string, string> Paquets(string brut)
        {
            var sortie = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string morceau in brut.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int egal = morceau.IndexOf('=');
                if (egal <= 0 || egal == morceau.Length - 1) continue;
                sortie[morceau[..egal].Trim()] = morceau[(egal + 1)..].Trim();
            }
            return sortie;
        }

        /// <summary>
        /// Compare deux versions « 1.2.10 » morceau par morceau, en nombres (1.10 &gt; 1.9) ; un morceau non numérique se
        /// compare en texte. Un morceau manquant vaut 0 (1.2 = 1.2.0).
        /// </summary>
        public static int Comparer(string a, string b)
        {
            string[] x = Nettoyer(a).Split('.');
            string[] y = Nettoyer(b).Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                string u = i < x.Length ? x[i] : "0";
                string v = i < y.Length ? y[i] : "0";
                int c = long.TryParse(u, NumberStyles.None, CultureInfo.InvariantCulture, out long nu)
                        && long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out long nv)
                    ? nu.CompareTo(nv)
                    : string.CompareOrdinal(u, v);
                if (c != 0) return Math.Sign(c);
            }
            return 0;
        }

        // « 1.2.3+abcdef » (version d'assemblage avec le commit) : seule la partie avant « + » compte.
        private static string Nettoyer(string v)
        {
            v = (v ?? "").Trim();
            int plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }

        /// <summary>
        /// La phrase du refus : clé <c>lanceur.version</c> de <c>datos/textes_connexion.json</c> si elle y est, sinon
        /// le repli (le launcher met de toute façon sa propre phrase sur le motif).
        /// </summary>
        public const string ClePhrase = "lanceur.version";
        public const string PhraseRepli = "Une mise à jour du launcher est nécessaire pour jouer.";

        public static string Phrase(string langue)
        {
            string p = TextesConnexion.Get(langue, ClePhrase);
            return p == ClePhrase ? PhraseRepli : p;
        }

        private static string Lire(string cle, string repli)
        {
            try { return ReglagesServeur.Valeur(cle) ?? repli; }
            catch (Exception) { return repli; }
        }
    }

    /// <summary>Les réglages de la version minimale [B5], dans le panel (module « Launcher »).</summary>
    internal sealed class ReglagesVersionLanceur : IDeclareReglages
    {
        public const string Module = "Launcher";
        public const string LauncherMin = "lanceur.version_min";
        public const string SerieMin = "lanceur.serie_min";
        public const string PaquetsMin = "lanceur.paquets_min";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(LauncherMin, Module,
                "Version la plus ancienne du launcher acceptée (ex. 1.2.0). Vide : aucune. Un launcher plus vieux se met à jour avant de jouer, sinon le ticket est refusé.",
                "");
            yield return Reglage.Nombre(SerieMin, Module,
                "Série la plus ancienne de la liste des fichiers signée acceptée (0 : aucune). À monter après une mise à jour obligatoire.",
                0, 0, long.MaxValue);
            yield return Reglage.Texte(PaquetsMin, Module,
                "Version la plus ancienne par paquet, écrite « mod=3;client=1 ». Vide : aucune.",
                "");
        }
    }
}
