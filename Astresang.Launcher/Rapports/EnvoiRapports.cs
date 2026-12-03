using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Reseau;

namespace Astresang.Launcher.Rapports
{
    /// <summary>
    /// L'envoi des rapports au serveur (étape DL-15), par le même fil que le reste du launcher (<see cref="ITransportLanceur"/> :
    /// 127.0.0.1 et le port HAAPI de cette copie, ou le relais TLS en distant). Le jeton du launcher et l'empreinte du PC
    /// sont ajoutés au moment de l'envoi. Un rapport automatique qui ne part pas (serveur éteint, panel muet) attend sur le
    /// disque <b>sans le jeton</b> et repart au lancement suivant (<see cref="RenvoyerEnAttenteAsync"/>).
    /// </summary>
    public sealed class EnvoiRapports
    {
        private readonly ITransportLanceur _transport;
        private readonly ReglagesRapports _r;

        public EnvoiRapports(ITransportLanceur? transport = null, ReglagesRapports? reglages = null)
        {
            _transport = transport ?? new TransportHttp();
            _r = reglages ?? ReglagesRapports.Charger();
        }

        public ReglagesRapports Reglages => _r;

        public Func<DateTimeOffset> Horloge { get; init; } = () => DateTimeOffset.UtcNow;

        /// <summary>Envoie <paramref name="corps"/> sur <paramref name="route"/> avec le jeton de ce PC.</summary>
        public async Task<ReponseLanceur> EnvoyerAsync(string route, IReadOnlyDictionary<string, object?> corps, string jeton, string appareil, CancellationToken annuler = default)
        {
            if (string.IsNullOrEmpty(jeton)) return ReponseLanceur.Lire(true, 401, "{\"code\":\"session\"}");
            var avec = new Dictionary<string, object?>(corps) { ["jeton"] = jeton, ["appareil"] = appareil };
            string json = JsonSerializer.Serialize(avec);
            return await Task.Run(async () =>
            {
                var (arrivee, http, texte) = await _transport.Envoyer(HttpMethod.Post, route, json, _r.DelaiEnvoi, annuler).ConfigureAwait(false);
                return ReponseLanceur.Lire(arrivee, http, texte);
            }, annuler).ConfigureAwait(false);
        }

        /// <summary>
        /// Un rapport automatique : envoyé tout de suite si possible ; sinon gardé pour plus tard (serveur injoignable,
        /// panel muet, pas de jeton). Un refus net (400, 403) n'est pas gardé : il serait refusé encore.
        /// </summary>
        public async Task<(ReponseLanceur Reponse, bool Garde)> EnvoyerOuGarderAsync(string route, IReadOnlyDictionary<string, object?> corps, string jeton, string appareil, CancellationToken annuler = default)
        {
            var rep = await EnvoyerAsync(route, corps, jeton, appareil, annuler).ConfigureAwait(false);
            if (rep.Ok) return (rep, false);
            bool aGarder = !rep.Arrivee || rep.Http is 401 or 429 or 500 or 502 or 503;
            if (aGarder && Garder(route, corps)) return (rep, true);
            return (rep, false);
        }

        /// <summary>Range un rapport à renvoyer ; faux si l'attente est pleine ou le disque refuse.</summary>
        public bool Garder(string route, IReadOnlyDictionary<string, object?> corps)
        {
            try
            {
                if (_r.AttenteMax <= 0) return false;
                Directory.CreateDirectory(_r.DossierAttente);
                if (Directory.GetFiles(_r.DossierAttente, "*.json").Length >= _r.AttenteMax) return false;
                var garde = new JsonObject
                {
                    ["route"] = route,
                    ["le"] = Horloge().ToString("O"),
                    ["corps"] = JsonSerializer.SerializeToNode(corps.Where(p => p.Key is not ("jeton" or "appareil")).ToDictionary(p => p.Key, p => p.Value)),
                };
                string nom = Horloge().ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..8] + ".json";
                string chemin = Path.Combine(_r.DossierAttente, nom);
                File.WriteAllText(chemin + ".tmp", garde.ToJsonString());
                File.Move(chemin + ".tmp", chemin);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        public int EnAttente => Directory.Exists(_r.DossierAttente) ? Directory.GetFiles(_r.DossierAttente, "*.json").Length : 0;

        /// <summary>Renvoie les rapports gardés (le plus ancien d'abord) ; s'arrête au premier qui ne passe pas. Rend le nombre partis.</summary>
        public async Task<int> RenvoyerEnAttenteAsync(string jeton, string appareil, CancellationToken annuler = default)
        {
            if (string.IsNullOrEmpty(jeton) || !Directory.Exists(_r.DossierAttente)) return 0;
            int partis = 0;
            foreach (string f in Directory.GetFiles(_r.DossierAttente, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                Dictionary<string, object?>? corps;
                string route;
                try
                {
                    var n = JsonNode.Parse(File.ReadAllText(f)) as JsonObject;
                    route = n?["route"]?.GetValue<string>() ?? "";
                    corps = n?["corps"] is JsonObject c ? c.ToDictionary(p => p.Key, p => (object?)p.Value?.DeepClone()) : null;
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { continue; }
                if (route.Length == 0 || corps == null) continue;
                var rep = await EnvoyerAsync(route, corps, jeton, appareil, annuler).ConfigureAwait(false);
                if (rep.Ok || (rep.Arrivee && rep.Http is 400 or 403 or 404))
                {
                    // Parti, ou refusé pour de bon : il ne reste pas en attente (le rapport du launcher n'est pas une donnée du joueur).
                    try { File.Delete(f); } catch (IOException) { }
                    if (rep.Ok) partis++;
                    continue;
                }
                break;
            }
            return partis;
        }
    }
}
