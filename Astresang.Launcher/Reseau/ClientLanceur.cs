using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Reseau
{
    /// <summary>Ce que le serveur a répondu (ou le silence), lu une fois.</summary>
    public sealed class ReponseLanceur
    {
        public bool Arrivee { get; init; }
        public int Http { get; init; }
        public JsonElement Corps { get; init; }

        /// <summary>Le motif d'un refus (<c>code</c> du corps), ou <c>injoignable</c>, ou <c>reponse</c>.</summary>
        public string Motif { get; init; } = "";

        /// <summary>Pour <c>attente</c> : le temps à attendre, quand le serveur le connaît (DP-38).</summary>
        public int? AttenteSecondes { get; init; }

        public bool Ok => Arrivee && Http == 200 && Motif.Length == 0;

        public string Texte(string champ)
            => Corps.ValueKind == JsonValueKind.Object && Corps.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        public long Nombre(string champ)
            => Corps.ValueKind == JsonValueKind.Object && Corps.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

        public bool Vrai(string champ)
            => Corps.ValueKind == JsonValueKind.Object && Corps.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.True;

        public static ReponseLanceur Silence() => new() { Arrivee = false, Motif = ContratLanceur.MotifInjoignable };

        /// <summary>Lit la réponse brute : 200 = réussite ; sinon le motif du corps (<c>{ code, message }</c>).</summary>
        public static ReponseLanceur Lire(bool arrivee, int http, string json)
        {
            if (!arrivee) return Silence();
            JsonElement corps;
            try { corps = json.Length == 0 ? default : JsonDocument.Parse(json).RootElement.Clone(); }
            catch (JsonException) { return new ReponseLanceur { Arrivee = true, Http = http, Motif = ContratLanceur.MotifReponse }; }

            if (http == 200) return new ReponseLanceur { Arrivee = true, Http = http, Corps = corps };

            string motif = corps.ValueKind == JsonValueKind.Object && corps.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() ?? "" : "";
            int? attente = corps.ValueKind == JsonValueKind.Object && corps.TryGetProperty("attenteSecondes", out var a) && a.TryGetInt32(out int s) ? s : null;
            return new ReponseLanceur
            {
                Arrivee = true, Http = http, Corps = corps,
                Motif = motif.Length > 0 ? motif : "http-" + http,
                AttenteSecondes = attente,
            };
        }
    }

    /// <summary>Le fil vers le serveur : remplaçable par un faux dans les tests.</summary>
    public interface ITransportLanceur
    {
        Task<(bool Arrivee, int Http, string Json)> Envoyer(HttpMethod methode, string route, string corps, TimeSpan delai, CancellationToken annuler);
    }

    /// <summary>
    /// Le vrai fil : HTTP vers <c>127.0.0.1</c> et le port HAAPI de cette copie. En distant, c'est le relais local
    /// qui chiffre tout jusqu'au terminal TLS du serveur (D1a-28, <see cref="Network.RemoteRelay"/>) : ce fil ne
    /// change rien à ce chemin, le mot de passe ne passe jamais en clair sur le réseau.
    /// </summary>
    public sealed class TransportHttp : ITransportLanceur
    {
        private static readonly HttpClient Client = SortiesDuLanceur.Client(Timeout.InfiniteTimeSpan); // garde des sorties (D1b-145)

        public string Base { get; init; } = Network.ControlClient.Base;

        public async Task<(bool Arrivee, int Http, string Json)> Envoyer(HttpMethod methode, string route, string corps, TimeSpan delai, CancellationToken annuler)
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(annuler);
            limite.CancelAfter(delai);
            try
            {
                using var demande = new HttpRequestMessage(methode, Base + ContratLanceur.Prefixe + route);
                if (methode != HttpMethod.Get) demande.Content = new StringContent(corps, Encoding.UTF8, "application/json");
                using var reponse = await Client.SendAsync(demande, limite.Token).ConfigureAwait(false);
                string texte = await reponse.Content.ReadAsStringAsync(limite.Token).ConfigureAwait(false);
                return (true, (int)reponse.StatusCode, texte);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.IOException)
            {
                // Pas de serveur, ou pas à temps : la situation normale pendant qu'il démarre.
                return (false, 0, "");
            }
        }
    }

    /// <summary>
    /// Le client du nouveau lien (<c>/api/lanceur/…</c>, contrat <c>docs\api-launcher.md</c>). Tout est
    /// asynchrone et part hors du fil de l'interface (<see cref="Task.Run(Func{Task})"/>) : la fenêtre ne gèle
    /// jamais, même serveur éteint.
    /// </summary>
    public sealed class ClientLanceur
    {
        private readonly ITransportLanceur _transport;
        private readonly ReglagesLanceur _reglages;

        public ClientLanceur(ITransportLanceur? transport = null, ReglagesLanceur? reglages = null)
        {
            _transport = transport ?? new TransportHttp();
            _reglages = reglages ?? ReglagesLanceur.Actuels;
        }

        public Task<ReponseLanceur> Etat(CancellationToken annuler = default)
            => Appeler(HttpMethod.Get, ContratLanceur.RouteEtat, null, _reglages.DelaiSonde, annuler);

        public Task<ReponseLanceur> Connexion(string identifiant, string motDePasse, string appareil, string nomAppareil, CancellationToken annuler = default)
            => Post(ContratLanceur.RouteConnexion, new Dictionary<string, object?> { ["identifiant"] = identifiant, ["motDePasse"] = motDePasse, ["appareil"] = appareil, ["nomAppareil"] = nomAppareil, ["captcha"] = "" }, annuler);

        public Task<ReponseLanceur> Code(string defi, string code, CancellationToken annuler = default)
            => Post(ContratLanceur.RouteConnexionCode, new Dictionary<string, object?> { ["defi"] = defi, ["code"] = code }, annuler);

        /// <summary>« Se connecter avec le site », étape 2 (DL-10) : <c>port</c> part en nombre, comme le lit le serveur.</summary>
        public Task<ReponseLanceur> SiteDemande(string appareil, string nomAppareil, int port, string etat, string defi, CancellationToken annuler = default)
            => Post(ContratLanceur.RouteSiteDemande, new Dictionary<string, object?> { ["appareil"] = appareil, ["nomAppareil"] = nomAppareil, ["port"] = port, ["etat"] = etat, ["defi"] = defi }, annuler);

        /// <summary>« Se connecter avec le site », étape 5 : le code reçu du navigateur et le vérificateur (PKCE).</summary>
        public Task<ReponseLanceur> SiteEchanger(string code, string verificateur, string appareil, CancellationToken annuler = default)
            => Post(ContratLanceur.RouteSiteEchanger, new Dictionary<string, object?> { ["code"] = code, ["verificateur"] = verificateur, ["appareil"] = appareil }, annuler);

        public Task<ReponseLanceur> Reprendre(string jeton, string appareil, CancellationToken annuler = default)
            => Post(ContratLanceur.RouteReprendre, AvecJeton(jeton, appareil), annuler);

        public Task<ReponseLanceur> Ticket(string jeton, string appareil, string idioma, CancellationToken annuler = default)
        {
            var corps = AvecJeton(jeton, appareil);
            corps["idioma"] = idioma;
            corps["versionLanceur"] = Distribution.VersionMinimale.DuLauncher(); // L01 : la version minimale du serveur [B5]
            return Post(ContratLanceur.RouteTicket, corps, annuler);
        }

        public Task<ReponseLanceur> Personnages(string jeton, string appareil, CancellationToken annuler = default)
            => Post(ContratLanceur.RoutePersonnages, AvecJeton(jeton, appareil), annuler);

        public Task<ReponseLanceur> Fin(string jeton, string appareil, CancellationToken annuler = default)
            => Post(ContratLanceur.RouteFin, AvecJeton(jeton, appareil), annuler);

        public Task<ReponseLanceur> Deconnexion(string jeton, string appareil, CancellationToken annuler = default)
            => Post(ContratLanceur.RouteDeconnexion, AvecJeton(jeton, appareil), annuler);

        private static Dictionary<string, object?> AvecJeton(string jeton, string appareil)
            => new() { ["jeton"] = jeton, ["appareil"] = appareil };

        private Task<ReponseLanceur> Post(string route, Dictionary<string, object?> corps, CancellationToken annuler)
            => Appeler(HttpMethod.Post, route, corps, _reglages.DelaiRequete, annuler);

        private Task<ReponseLanceur> Appeler(HttpMethod methode, string route, Dictionary<string, object?>? corps, TimeSpan delai, CancellationToken annuler)
        {
            string json = corps == null ? "" : JsonSerializer.Serialize(corps);
            // Hors du fil de l'interface, toujours : même un transport qui bloquerait ne gèle pas la fenêtre.
            return Task.Run(async () =>
            {
                var (arrivee, http, texte) = await _transport.Envoyer(methode, route, json, delai, annuler).ConfigureAwait(false);
                return ReponseLanceur.Lire(arrivee, http, texte);
            }, annuler);
        }
    }
}
