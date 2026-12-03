using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Ce que le serveur exige [B5] (route <c>/api/lanceur/v1/version</c>, <c>Network/LauncherApi/Version.cs</c>).</summary>
    public sealed record ExigencesServeur(string LauncherMin, long SerieMin, IReadOnlyDictionary<string, string> PaquetsMin)
    {
        public static readonly ExigencesServeur Aucune = new("", 0, new Dictionary<string, string>());
    }

    /// <summary>Le jugement : vide = rien à faire ; sinon ce qui manque (<c>launcher</c>, <c>serie</c>, <c>paquet:mod</c>).</summary>
    public sealed record VerdictVersion(IReadOnlyList<string> Manques)
    {
        public bool Permis => Manques.Count == 0;
    }

    /// <summary>
    /// La version minimale imposée par le serveur [B5] : le launcher la lit avant tout (sans jeton) ; s'il est en
    /// dessous, il se met à jour avant de laisser jouer ; si la mise à jour échoue, il montre « mise à jour en panne,
    /// l'équipe est prévenue » (cahier 11.5) au lieu de lancer un jeu que le serveur refuserait.
    /// </summary>
    public static class VersionMinimale
    {
        public const string Route = "/api/lanceur/v1/version";
        /// <summary>La même route, vue du fil du launcher (<c>ContratLanceur.Prefixe</c> devant).</summary>
        public const string RouteLanceur = "v1/version";

        /// <summary>La version de ce launcher (version d'information de l'assemblage, sans le « +commit »).</summary>
        public static string DuLauncher(Assembly? a = null)
        {
            a ??= typeof(VersionMinimale).Assembly;
            string v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                       ?? a.GetName().Version?.ToString() ?? "0";
            int plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }

        /// <summary>Les exigences du serveur ; <see cref="ExigencesServeur.Aucune"/> si la route n'existe pas (serveur d'avant DL-08).</summary>
        public static async Task<ExigencesServeur?> LireAsync(HttpClient http, Uri serveur, CancellationToken cancel)
        {
            try
            {
                using var r = await http.GetAsync(new Uri(serveur, Route), cancel).ConfigureAwait(false);
                if (r.StatusCode == System.Net.HttpStatusCode.NotFound) return ExigencesServeur.Aucune;
                if (!r.IsSuccessStatusCode) return null;
                return LireExigences(await r.Content.ReadAsStringAsync(cancel).ConfigureAwait(false));
            }
            catch (Exception e) when (e is HttpRequestException or System.IO.IOException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
            {
                return null;
            }
        }

        /// <summary>
        /// Un serveur sans la route répond 404. Une réponse indisponible ou invalide vaut null.
        /// </summary>
        public static async Task<ExigencesServeur?> LireAsync(Reseau.ITransportLanceur transport, TimeSpan delai, CancellationToken cancel)
        {
            var (arrivee, http, json) = await transport.Envoyer(HttpMethod.Get, RouteLanceur, "", delai, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (!arrivee) return null;
            if (http == 404) return ExigencesServeur.Aucune;
            return http == 200 ? LireExigences(json) : null;
        }

        internal static async Task<ExigencesServeur?> LireAvecCacheAsync(Reseau.ITransportLanceur transport,
            string chemin, TimeSpan delai, CancellationToken cancel)
        {
            var exigences = await LireAsync(transport, delai, cancel).ConfigureAwait(false);
            try
            {
                if (exigences == null || ReferenceEquals(exigences, ExigencesServeur.Aucune))
                {
                    if (!File.Exists(chemin)) return exigences;
                    using var fichier = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    using var lecteur = new StreamReader(fichier);
                    return LireExigences(await lecteur.ReadToEndAsync(cancel).ConfigureAwait(false));
                }

                Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
                var temporaire = chemin + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var flux = new FileStream(temporaire, FileMode.CreateNew, FileAccess.Write))
                    {
                        JsonSerializer.Serialize(flux, exigences, Astresang.Manifeste.Json.Options);
                        flux.Flush(flushToDisk: true);
                    }
                    File.Move(temporaire, chemin, overwrite: true);
                }
                finally { if (File.Exists(temporaire)) File.Delete(temporaire); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Launcher] Cache des exigences du relais : {ex.Message}");
                if (ReferenceEquals(exigences, ExigencesServeur.Aucune)) return null;
            }
            return exigences;
        }

        public static ExigencesServeur Lire(string json) => LireExigences(json) ?? ExigencesServeur.Aucune;

        private static ExigencesServeur? LireExigences(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var e = doc.RootElement;
                if (e.ValueKind != JsonValueKind.Object) return null;
                bool lanceur = e.TryGetProperty("launcherMin", out var lm);
                bool serie = e.TryGetProperty("serieMin", out var sm);
                bool paquets = e.TryGetProperty("paquetsMin", out var pm);
                if (!lanceur && !serie && !paquets) return null;
                if (lanceur && lm.ValueKind != JsonValueKind.String) return null;
                long s = 0;
                if (serie && (sm.ValueKind != JsonValueKind.Number || !sm.TryGetInt64(out s) || s < 0)) return null;
                if (paquets && pm.ValueKind != JsonValueKind.Object) return null;
                var p = new Dictionary<string, string>(StringComparer.Ordinal);
                if (paquets)
                    foreach (var x in pm.EnumerateObject())
                    {
                        if (x.Value.ValueKind != JsonValueKind.String) return null;
                        p[x.Name] = x.Value.GetString() ?? "";
                    }
                return new ExigencesServeur(lanceur ? lm.GetString() ?? "" : "", s, p);
            }
            catch (JsonException) { return null; }
        }

        public static VerdictVersion Juger(ExigencesServeur ex, string versionLauncher, long serieInstallee, IReadOnlyDictionary<string, string> paquetsInstalles)
        {
            var manques = new List<string>();
            if (ex.LauncherMin.Length > 0 && Comparer(versionLauncher, ex.LauncherMin) < 0) manques.Add("launcher");
            if (ex.SerieMin > 0 && serieInstallee < ex.SerieMin) manques.Add("serie");
            foreach (var (nom, min) in ex.PaquetsMin)
                if (!paquetsInstalles.TryGetValue(nom, out string? v) || Comparer(v, min) < 0) manques.Add("paquet:" + nom);
            return new VerdictVersion(manques);
        }

        /// <summary>Même règle que le serveur : morceau par morceau, en nombres ; un morceau manquant vaut 0.</summary>
        public static int Comparer(string a, string b)
        {
            static string N(string v) { v = (v ?? "").Trim(); int p = v.IndexOf('+'); return p >= 0 ? v[..p] : v; }
            string[] x = N(a).Split('.'), y = N(b).Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                string u = i < x.Length ? x[i] : "0", w = i < y.Length ? y[i] : "0";
                int c = long.TryParse(u, NumberStyles.None, CultureInfo.InvariantCulture, out long nu)
                        && long.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out long nw)
                    ? nu.CompareTo(nw) : string.CompareOrdinal(u, w);
                if (c != 0) return Math.Sign(c);
            }
            return 0;
        }
    }
}
