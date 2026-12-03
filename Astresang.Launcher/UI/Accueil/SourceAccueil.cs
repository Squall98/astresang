using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Accueil
{
    /// <summary>Une actualité ou une note de mise à jour, telle que la route du site la donne (DP-18).</summary>
    public sealed record Actualite(long Id, string Genre, string Titre, string Resume, string Version, DateTime? PublieLe, string Lien)
    {
        public bool EstNote => Genre == "notes";
    }

    /// <summary>Où en sont les actualités.</summary>
    public enum EtatActualites { Chargement, Pretes, Vides, SansAdresse, Indisponibles }

    /// <summary>
    /// Ce que l'accueil montre (étape DL-07), sans aucun contrôle Avalonia : la vitrine du serveur
    /// (<c>GET /api/lanceur/vitrine</c> : ouverture, maintenance, joueurs, redémarrage prévu) et les actualités du site
    /// (<c>GET &lt;site&gt;/api/launcher/actualites</c>, DP-18). Chaque appel part hors du fil de l'interface et a son
    /// délai : serveur ou site muet, la fenêtre ne gèle jamais, l'accueil dit « hors ligne » ou « indisponibles ».
    /// </summary>
    public sealed class SourceAccueil : IDisposable
    {
        private readonly ITransportLanceur _serveur;
        private readonly ITransportSite _site;
        private readonly ReglagesLanceur _r;
        private readonly Action<Action> _surLeFil;
        private readonly Func<DateTime> _horloge;
        private readonly CancellationTokenSource _arret = new();
        private int _demarre;

        public SourceAccueil(ITransportLanceur serveur, ITransportSite site, ReglagesLanceur reglages, Action<Action> surLeFil, Func<DateTime>? horloge = null)
        {
            _serveur = serveur; _site = site; _r = reglages; _surLeFil = surLeFil;
            _horloge = horloge ?? (() => DateTime.UtcNow);
            if (AdresseActualites.Length == 0) Actualites = EtatActualites.SansAdresse;
        }

        public event Action? Change;

        // ─── La vitrine du serveur ──────────────────────────────────────────────────────────

        /// <summary>null : pas encore de réponse ; vrai : la vitrine a répondu ; faux : le serveur est muet.</summary>
        public bool? EnLigne { get; private set; }

        /// <summary>Vrai si le serveur a répondu sans connaître la vitrine (ancien serveur) : seul l'état compte.</summary>
        public bool SansVitrine { get; private set; }

        public string Ouverture { get; private set; } = "";
        public bool Maintenance { get; private set; }
        public string MessageServeur { get; private set; } = "";

        /// <summary>Les joueurs en jeu, ou null si le serveur le cache.</summary>
        public int? Joueurs { get; private set; }
        public long Plafond { get; private set; }

        /// <summary>Le redémarrage prévu : secondes restantes au moment de la lecture, et ce moment.</summary>
        public int? RedemarrageSecondes { get; private set; }
        public string MotifRedemarrage { get; private set; } = "";
        private DateTime _luLe;

        /// <summary>Le temps qui reste avant le redémarrage prévu, compté depuis la dernière lecture (jamais négatif).</summary>
        public TimeSpan? ResteAvantRedemarrage
        {
            get
            {
                if (RedemarrageSecondes is not int s) return null;
                var reste = TimeSpan.FromSeconds(s) - (_horloge() - _luLe);
                return reste > TimeSpan.Zero ? reste : TimeSpan.Zero;
            }
        }

        // ─── Les actualités du site ─────────────────────────────────────────────────────────

        /// <summary>
        /// L'adresse des actualités, relue à chaque fois (D1b-224, L1) : le site peut n'arriver qu'avec la vitrine du
        /// serveur. Vide : pas de site connu, aucun appel.
        /// </summary>
        public string AdresseActualites => AdresseDesActualites(_r);

        /// <summary>D1b-224 (L1, L3) : les liens ou le nom du monde dits par la vitrine ont changé (l'accueil refait ses boutons).</summary>
        public int VersionDesLiens { get; private set; }
        public EtatActualites Actualites { get; private set; } = EtatActualites.Chargement;
        public IReadOnlyList<Actualite> Liste { get; private set; } = Array.Empty<Actualite>();
        public Actualite? DerniereNote { get; private set; }

        // ─── Le travail ─────────────────────────────────────────────────────────────────────

        /// <summary>Lance les deux sondes, chacune à son rythme (réglages <c>accueil.*</c>), sans attendre.</summary>
        public void Demarrer()
        {
            if (Interlocked.Exchange(ref _demarre, 1) == 1) return;
            _ = Boucle(LireVitrine, _r.Secondes("accueil.intervalle_vitrine_secondes", 15), _arret.Token);
            // Toujours lancée (D1b-224) : sans site connu, chaque tour ne fait rien ; le site peut arriver par la vitrine.
            _ = Boucle(LireActualitesQuandSite, _r.Secondes("accueil.intervalle_actualites_secondes", 600), _arret.Token);
        }

        private static async Task Boucle(Func<Task> lire, TimeSpan intervalle, CancellationToken arret)
        {
            if (intervalle < TimeSpan.FromSeconds(1)) intervalle = TimeSpan.FromSeconds(1);
            while (!arret.IsCancellationRequested)
            {
                try { await lire().ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Console.WriteLine($"[Launcher] Accueil : lecture ratée ({ex.Message})."); }
                try { await Task.Delay(intervalle, arret).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Lit la vitrine une fois (hors du fil de l'interface), puis publie.</summary>
        public Task LireVitrine()
        {
            var arret = _arret.Token;
            return Task.Run(async () =>
            {
                var (arrivee, http, json) = await _serveur.Envoyer(HttpMethod.Get, _r.Texte("accueil.route_vitrine", "vitrine"), "",
                    _r.DelaiSonde, arret).ConfigureAwait(false);
                var rep = ReponseLanceur.Lire(arrivee, http, json);
                DateTime maintenant = _horloge();
                Publier(() =>
                {
                    if (!rep.Arrivee) { EnLigne = false; SansVitrine = false; RedemarrageSecondes = null; Joueurs = null; return; }
                    EnLigne = true;
                    SansVitrine = !rep.Ok;
                    if (!rep.Ok) { Joueurs = null; RedemarrageSecondes = null; Ouverture = ""; Maintenance = false; MessageServeur = ""; return; }
                    var c = rep.Corps;
                    // D1b-224 (L1, L3) : les liens et le nom du monde du serveur, pour ce que les réglages laissent vide.
                    if (Socle.LiensAppris.Retenir(c)) VersionDesLiens++;
                    Ouverture = rep.Texte("ouverture");
                    Maintenance = rep.Vrai("maintenance");
                    MessageServeur = rep.Texte("message");
                    Joueurs = c.TryGetProperty("joueurs", out var j) && j.ValueKind == JsonValueKind.Number && j.TryGetInt32(out int n) ? n : null;
                    Plafond = rep.Nombre("plafond");
                    if (c.TryGetProperty("redemarrage", out var rd) && rd.ValueKind == JsonValueKind.Object
                        && rd.TryGetProperty("dansSecondes", out var ds) && ds.TryGetInt32(out int s))
                    {
                        RedemarrageSecondes = Math.Max(0, s);
                        MotifRedemarrage = rd.TryGetProperty("motif", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
                        _luLe = maintenant;
                    }
                    else { RedemarrageSecondes = null; MotifRedemarrage = ""; }
                });
            }, arret);
        }

        private bool _actualitesLues;

        /// <summary>
        /// Le tour des actualités : la première vitrine d'abord (elle peut donner le site), puis la lecture ; tant
        /// qu'aucun site n'est connu, on revient voir au bout de quelques secondes plutôt qu'au tour suivant (10 min).
        /// </summary>
        private async Task LireActualitesQuandSite()
        {
            for (int i = 0; i < 12 && AdresseActualites.Length == 0 && !_arret.IsCancellationRequested; i++)
                await Task.Delay(TimeSpan.FromSeconds(5), _arret.Token).ConfigureAwait(false);
            await LireActualites().ConfigureAwait(false);
        }

        /// <summary>Lit les actualités du site une fois (hors du fil de l'interface), puis publie.</summary>
        public Task LireActualites()
        {
            string adresse = AdresseActualites;
            if (adresse.Length == 0)
            {
                if (!_actualitesLues && Actualites != EtatActualites.SansAdresse) Publier(() => Actualites = EtatActualites.SansAdresse);
                return Task.CompletedTask;
            }
            var arret = _arret.Token;
            return Task.Run(async () =>
            {
                var (arrivee, http, json) = await _site.Lire(adresse, _r.Secondes("accueil.delai_actualites_secondes", 8), arret).ConfigureAwait(false);
                int max = Math.Max(1, _r.Entier("accueil.actualites_max", 4));
                var (liste, note, lisible) = arrivee && http == 200 ? LireCorps(json, max) : (new List<Actualite>(), null, false);
                Publier(() =>
                {
                    _actualitesLues = true;
                    if (!lisible) { Actualites = EtatActualites.Indisponibles; return; } // on garde la liste déjà lue
                    Liste = liste;
                    DerniereNote = note;
                    Actualites = liste.Count == 0 && note == null ? EtatActualites.Vides : EtatActualites.Pretes;
                });
            }, arret);
        }

        /// <summary>Lit le JSON de la route du site : <c>{ actualites: [...], derniereNote }</c>.</summary>
        public static (List<Actualite> Liste, Actualite? Note, bool Lisible) LireCorps(string json, int max)
        {
            var liste = new List<Actualite>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                var racine = doc.RootElement;
                if (racine.ValueKind != JsonValueKind.Object) return (liste, null, false);
                if (racine.TryGetProperty("actualites", out var tab) && tab.ValueKind == JsonValueKind.Array)
                    foreach (var a in tab.EnumerateArray())
                        if (Une(a) is { } x && liste.Count < max) liste.Add(x);
                Actualite? note = racine.TryGetProperty("derniereNote", out var n) && n.ValueKind == JsonValueKind.Object ? Une(n) : null;
                return (liste, note, true);
            }
            catch (JsonException) { return (liste, null, false); }
        }

        private static Actualite? Une(JsonElement a)
        {
            if (a.ValueKind != JsonValueKind.Object) return null;
            string S(string champ) => a.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string titre = S("titre");
            if (titre.Length == 0) return null;
            DateTime? date = DateTime.TryParse(S("publieLe"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            long id = a.TryGetProperty("id", out var i) && i.TryGetInt64(out long l) ? l : 0;
            return new Actualite(id, S("genre"), titre, S("resume"), S("version"), date, S("lien"));
        }

        /// <summary>
        /// L'adresse de la route des actualités : <c>accueil.actualites_adresse</c> si posée, sinon le site
        /// (<see cref="ReglagesLanceur.Lien"/> : réglage, serveur, site local) suivi de <c>accueil.actualites_chemin</c> ;
        /// vide sans site (pas d'appel).
        /// Seulement http(s).
        /// </summary>
        public static string AdresseDesActualites(ReglagesLanceur r)
        {
            string adresse = r.Texte("accueil.actualites_adresse", "").Trim();
            if (adresse.Length == 0)
            {
                string site = r.Lien("site").Trim();
                if (site.Length == 0) return "";
                adresse = site.TrimEnd('/') + "/" + r.Texte("accueil.actualites_chemin", "api/launcher/actualites").TrimStart('/');
            }
            return LienSur(adresse) ? adresse : "";
        }

        /// <summary>Un lien qu'on peut ouvrir : absolu, en http ou https, rien d'autre.</summary>
        public static bool LienSur(string adresse)
            => Uri.TryCreate(adresse, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

        private void Publier(Action a) => _surLeFil(() => { a(); Change?.Invoke(); });

        public void Dispose() => _arret.Cancel();
    }

    /// <summary>Le fil vers le site (GET d'une adresse complète) : remplaçable par un faux dans les tests.</summary>
    public interface ITransportSite
    {
        Task<(bool Arrivee, int Http, string Json)> Lire(string adresse, TimeSpan delai, CancellationToken annuler);
    }

    /// <summary>Le vrai fil vers le site : un GET, certificat vérifié normalement (jamais ignoré).</summary>
    public sealed class TransportSite : ITransportSite
    {
        private static readonly HttpClient Client = Astresang.Launcher.Reseau.SortiesDuLanceur.Client(Timeout.InfiniteTimeSpan); // garde des sorties (D1b-145)

        public async Task<(bool Arrivee, int Http, string Json)> Lire(string adresse, TimeSpan delai, CancellationToken annuler)
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(annuler);
            limite.CancelAfter(delai);
            try
            {
                using var reponse = await Client.GetAsync(adresse, limite.Token).ConfigureAwait(false);
                return (true, (int)reponse.StatusCode, await reponse.Content.ReadAsStringAsync(limite.Token).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.IOException)
            {
                return (false, 0, "");
            }
        }
    }
}
