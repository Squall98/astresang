using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using MelonLoader;

namespace AstresangFix.Astresang.Commun
{
    /// <summary>
    /// Astresang (étape D1b-02) : le canal serveur → mod, côté mod. Une seule porte pour tout ce que
    /// le serveur donne au mod : <c>GET /astresang/mod/&lt;sujet&gt;.json</c> sur le HAAPI de la copie
    /// (<see cref="Ports.HaapiUrl"/>), servi par <c>Astresang\Commun\CanalMod.cs</c> du serveur. Un patch
    /// qui a besoin d'une donnée du serveur la lit par <see cref="Lire"/> au lieu d'ouvrir sa propre route.
    /// </summary>
    /// <remarks>
    /// Journal : « [Astresang] Canal : serveur joint (version 1, N sujet(s) : …) » au démarrage, ou
    /// « [Astresang] Canal : serveur injoignable » (le jeu continue sans).
    /// </remarks>
    public static class CanalServeur
    {
        public const string Prefixe = "/astresang/mod/";

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        private static readonly ConcurrentDictionary<string, string> Cache = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>La version du canal annoncée par le serveur (0 tant qu'il n'a pas répondu).</summary>
        public static int VersionServeur { get; private set; }

        /// <summary>
        /// Le JSON d'un sujet, ou null (serveur muet, sujet absent). Gardé pour la session du jeu sauf
        /// <paramref name="frais"/>. Bloque au plus 3 s : à appeler hors du fil de l'image.
        /// </summary>
        public static string Lire(string sujet, bool frais = false)
        {
            if (string.IsNullOrEmpty(sujet)) return null;
            if (!frais && Cache.TryGetValue(sujet, out string connu)) return connu;
            try
            {
                string json = Http.GetStringAsync(Ports.HaapiUrl + Prefixe + Uri.EscapeDataString(sujet) + ".json").GetAwaiter().GetResult();
                Cache[sujet] = json;
                return json;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Annonce le canal au journal, en tâche de fond (ne retarde pas le démarrage du jeu).</summary>
        public static void Annoncer(MelonLogger.Instance log)
        {
            Task.Run(() =>
            {
                string json = null;
                for (int essai = 1; essai <= 3 && json == null; essai++)
                {
                    json = Lire("sujets", frais: true);
                    if (json == null) System.Threading.Thread.Sleep(2000);
                }
                if (json == null)
                {
                    log.Warning("Canal : serveur injoignable ; le mod continue sans.");
                    return;
                }
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    VersionServeur = doc.RootElement.GetProperty("version").GetInt32();
                    var sujets = doc.RootElement.GetProperty("sujets");
                    var noms = new System.Collections.Generic.List<string>();
                    foreach (var s in sujets.EnumerateArray()) noms.Add(s.GetString());
                    log.Msg($"Canal : serveur joint (version {VersionServeur}, {noms.Count} sujet(s){(noms.Count > 0 ? " : " + string.Join(", ", noms) : "")}).");
                }
                catch (Exception ex)
                {
                    log.Warning($"Canal : réponse illisible ({ex.Message}).");
                }
            });
        }
    }
}
