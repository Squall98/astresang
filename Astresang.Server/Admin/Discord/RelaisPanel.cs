using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>La réponse du panel : son code HTTP et son JSON ; code 0 = le panel n'a pas répondu.</summary>
    public sealed record ReponsePanel(int Code, string Json);

    /// <summary>Ce que le serveur demande au panel pour le bot. Le vrai passe par HTTP ; les tests donnent le leur.</summary>
    public interface IRelaisPanel
    {
        /// <summary><c>POST /api/bugs/brouillon</c> du panel (DP-16, <c>Astresang-Web\docs\api-bugs.md</c>).</summary>
        Task<ReponsePanel> BrouillonAsync(string json, CancellationToken arret = default);

        /// <summary>
        /// <c>POST /api/bugs/declare</c> du panel (DP-48) : un bug complet (titre, description, catégorie), directement
        /// « À traiter », avec son origine (<c>discord</c>) et le lien du fil du forum.
        /// </summary>
        Task<ReponsePanel> DeclarerAsync(string json, CancellationToken arret = default);
    }

    /// <summary>
    /// Le relais vers le panel : son adresse (<c>panel.adresse</c>), la clé de service <c>api-admin</c> (jamais donnée au bot).
    /// Seulement vers cette machine (127.0.0.1, localhost, ::1) : un panel ailleurs est refusé, rien ne part au dehors.
    /// </summary>
    public sealed class RelaisPanelHttp : IRelaisPanel
    {
        private static readonly HttpClient Client = Astresang.Server.Securite.SortiesDuServeur.Client(transport: new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });

        private readonly Func<string> _adresse;
        private readonly Func<string?> _cle;
        private readonly Func<int> _secondes;

        public RelaisPanelHttp(Func<string>? adresse = null, Func<string?>? cle = null, Func<int>? secondes = null)
        {
            _adresse = adresse ?? (() => ReglagesServeur.Valeur(ReglagesApiAdmin.AdressePanel));
            _cle = cle ?? (() => Secrets.Lire(Secrets.ApiAdmin));
            _secondes = secondes ?? (() => (int)Math.Max(1, ReglagesServeur.Entier(ReglagesDiscord.SecondesPanel)));
        }

        /// <summary>L'adresse du panel si elle est sur cette machine, sinon null.</summary>
        public static Uri? Locale(string? adresse)
        {
            if (!Uri.TryCreate((adresse ?? "").Trim(), UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
            bool locale = uri.IsLoopback || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
            return locale ? uri : null;
        }

        public const string RouteBrouillon = "/api/bugs/brouillon";
        public const string RouteDeclare = "/api/bugs/declare";

        public Task<ReponsePanel> BrouillonAsync(string json, CancellationToken arret = default) => EnvoyerAsync(RouteBrouillon, json, arret);

        public Task<ReponsePanel> DeclarerAsync(string json, CancellationToken arret = default) => EnvoyerAsync(RouteDeclare, json, arret);

        private async Task<ReponsePanel> EnvoyerAsync(string route, string json, CancellationToken arret)
        {
            var base_ = Locale(_adresse());
            string? cle = _cle();
            if (base_ == null || string.IsNullOrEmpty(cle)) return new ReponsePanel(0, "");
            using var delai = CancellationTokenSource.CreateLinkedTokenSource(arret);
            delai.CancelAfter(TimeSpan.FromSeconds(_secondes()));
            try
            {
                using var requete = new HttpRequestMessage(HttpMethod.Post, new Uri(base_, route))
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                requete.Headers.Add(ApiAdmin.EnTeteCle, cle);
                using var reponse = await Client.SendAsync(requete, delai.Token);
                return new ReponsePanel((int)reponse.StatusCode, await reponse.Content.ReadAsStringAsync(delai.Token));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                Console.WriteLine($"[Discord] Panel injoignable : {ex.GetType().Name}");
                return new ReponsePanel(0, "");
            }
        }
    }
}
