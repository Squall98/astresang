using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Reseau
{
    /// <summary>
    /// Zéro sortie (étape D1b-145) : le seul point par où passe toute requête HTTP sortante du serveur et du launcher.
    /// Cette machine (127.0.0.1, ::1, localhost) passe toujours ; une autre adresse seulement si son hôte est dans la
    /// liste blanche (fichier <c>sorties.json</c> de chaque programme, vide par défaut sauf nos propres adresses).
    /// Tout le reste est refusé AVANT d'ouvrir une connexion : <see cref="SortieRefuseeException"/> (une
    /// <see cref="HttpRequestException"/>, que les appelants traitent déjà comme « pas de réseau »).
    /// Les redirections sont suivies ici (jamais par le transport), et chaque saut repasse par la liste.
    /// </summary>
    public sealed class GardeSorties
    {
        private readonly object _verrou = new();
        private readonly HashSet<string> _hotes = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _suffixes = new();
        private readonly List<string> _refus = new();

        /// <summary>La garde de ce programme (chargée par <c>SortiesDuServeur</c> ou <c>SortiesDuLanceur</c>).</summary>
        public static GardeSorties Processus { get; set; } = new();

        /// <summary>Des hôtes ajoutés à la volée (ex. l'adresse du site choisie dans les préférences) : nos propres adresses.</summary>
        public Func<IEnumerable<string?>>? HotesDuProgramme { get; set; }

        /// <summary>Appelé à chaque refus avec l'hôte refusé (jamais le chemin ni les paramètres).</summary>
        public Action<string>? Journal { get; set; }

        /// <summary>Nombre de sauts de redirection suivis au plus.</summary>
        public int RedirectionsMax { get; set; } = 5;

        /// <summary>Les hôtes refusés depuis le démarrage (pour les tests et le bilan).</summary>
        public IReadOnlyList<string> Refus { get { lock (_verrou) return _refus.ToList(); } }

        /// <summary>Ajoute un hôte (« exemple.fr ») ou un domaine entier (« *.exemple.fr »).</summary>
        public void Autoriser(string? hote)
        {
            hote = Normaliser(hote);
            if (hote.Length == 0) return;
            lock (_verrou)
            {
                if (hote.StartsWith("*.", StringComparison.Ordinal)) { if (!_suffixes.Contains(hote[1..])) _suffixes.Add(hote[1..]); }
                else _hotes.Add(hote);
            }
        }

        /// <summary>Ajoute l'hôte d'une adresse complète (« https://site/… »), si elle se lit.</summary>
        public void AutoriserAdresse(string? adresse)
        {
            if (Uri.TryCreate(adresse, UriKind.Absolute, out var u)) Autoriser(u.Host);
        }

        /// <summary>
        /// Lit un fichier <c>{ "autorises": ["hote", "*.domaine", …] }</c> (commentaires permis). Absent : rien n'est
        /// ajouté. Illisible : rien n'est ajouté non plus (la garde reste fermée) et le message est rendu.
        /// </summary>
        public string? Charger(string? fichier)
        {
            if (string.IsNullOrEmpty(fichier) || !File.Exists(fichier)) return null;
            try { return ChargerTexte(File.ReadAllText(fichier)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        }

        public string? ChargerTexte(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.TryGetProperty("autorises", out var liste) && liste.ValueKind == JsonValueKind.Array)
                    foreach (var e in liste.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.String) Autoriser(e.GetString());
                return null;
            }
            catch (JsonException e) { return e.Message; }
        }

        /// <summary>Vrai si cette adresse peut partir.</summary>
        public bool EstPermise(Uri? adresse)
        {
            if (adresse == null || !adresse.IsAbsoluteUri) return false;
            string hote = Normaliser(adresse.Host);
            if (hote.Length == 0) return false;
            if (EstCetteMachine(hote)) return true;
            lock (_verrou)
            {
                if (_hotes.Contains(hote)) return true;
                foreach (string s in _suffixes) if (hote.EndsWith(s, StringComparison.OrdinalIgnoreCase)) return true;
            }
            var dynamiques = HotesDuProgramme;
            if (dynamiques != null)
            {
                try
                {
                    foreach (string? h in dynamiques())
                        if (Normaliser(h) is { Length: > 0 } n && n == hote) return true;
                }
                catch { /* une préférence illisible n'ouvre rien */ }
            }
            return false;
        }

        /// <summary>Refuse (exception) si l'adresse ne peut pas partir ; note le refus.</summary>
        public void Verifier(Uri? adresse)
        {
            if (EstPermise(adresse)) return;
            string hote = adresse?.IsAbsoluteUri == true ? adresse.Host : "(adresse relative)";
            lock (_verrou) { if (_refus.Count < 1000) _refus.Add(hote); }
            try { Journal?.Invoke(hote); } catch { }
            throw new SortieRefuseeException(hote);
        }

        /// <summary>
        /// Un client HTTP qui passe par la garde. <paramref name="transport"/> garde ses options (délai de connexion,
        /// proxy…) ; s'il suivait les redirections, c'est la garde qui les suit à sa place.
        /// </summary>
        public HttpClient Client(TimeSpan? delai = null, SocketsHttpHandler? transport = null)
        {
            var client = new HttpClient(Handler(transport));
            if (delai != null) client.Timeout = delai.Value;
            return client;
        }

        public DelegatingHandler Handler(HttpMessageHandler? transport = null)
        {
            transport ??= new SocketsHttpHandler();
            bool suivre = false;
            if (transport is SocketsHttpHandler s) { suivre = s.AllowAutoRedirect; s.AllowAutoRedirect = false; }
            else if (transport is HttpClientHandler h) { suivre = h.AllowAutoRedirect; h.AllowAutoRedirect = false; }
            return new Gardien(this, transport, suivre);
        }

        /// <summary>Un transport quelconque (faux client des tests…), en disant si la garde suit les redirections.</summary>
        public DelegatingHandler Handler(HttpMessageHandler transport, bool suivreRedirections) => new Gardien(this, transport, suivreRedirections);

        public static bool EstCetteMachine(string hote)
        {
            hote = Normaliser(hote);
            if (hote is "localhost") return true;
            return IPAddress.TryParse(hote, out var ip) && IPAddress.IsLoopback(ip);
        }

        private static string Normaliser(string? hote)
        {
            if (string.IsNullOrWhiteSpace(hote)) return "";
            hote = hote.Trim().TrimEnd('.').ToLowerInvariant();
            if (hote.StartsWith('[') && hote.EndsWith(']')) hote = hote[1..^1];
            return hote;
        }

        private sealed class Gardien : DelegatingHandler
        {
            private readonly GardeSorties _garde;
            private readonly bool _suivre;

            public Gardien(GardeSorties garde, HttpMessageHandler transport, bool suivre) : base(transport)
            {
                _garde = garde;
                _suivre = suivre;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage demande, CancellationToken annuler)
            {
                _garde.Verifier(demande.RequestUri);
                var reponse = await base.SendAsync(demande, annuler).ConfigureAwait(false);
                for (int saut = 0; _suivre && saut < _garde.RedirectionsMax && EstRedirection(reponse) && reponse.Headers.Location != null; saut++)
                {
                    var vers = reponse.Headers.Location.IsAbsoluteUri ? reponse.Headers.Location : new Uri(demande.RequestUri!, reponse.Headers.Location);
                    var methode = (int)reponse.StatusCode is 307 or 308 ? demande.Method
                        : demande.Method == HttpMethod.Head ? HttpMethod.Head : HttpMethod.Get;
                    if (methode != HttpMethod.Get && methode != HttpMethod.Head) break; // un corps ne se renvoie pas ailleurs
                    _garde.Verifier(vers);
                    var suite = new HttpRequestMessage(methode, vers);
                    foreach (var en in demande.Headers)
                        if (!string.Equals(en.Key, "Authorization", StringComparison.OrdinalIgnoreCase) || vers.Host == demande.RequestUri!.Host)
                            suite.Headers.TryAddWithoutValidation(en.Key, en.Value);
                    reponse.Dispose();
                    demande = suite;
                    reponse = await base.SendAsync(demande, annuler).ConfigureAwait(false);
                }
                return reponse;
            }

            private static bool EstRedirection(HttpResponseMessage r) => (int)r.StatusCode is 301 or 302 or 303 or 307 or 308;
        }
    }

    /// <summary>Une sortie refusée par <see cref="GardeSorties"/> : aucune connexion n'a été ouverte.</summary>
    public sealed class SortieRefuseeException : HttpRequestException
    {
        public string Hote { get; }
        public SortieRefuseeException(string hote) : base($"Sortie refusée vers « {hote} » : hors de la liste blanche (sorties.json).") => Hote = hote;
    }
}
