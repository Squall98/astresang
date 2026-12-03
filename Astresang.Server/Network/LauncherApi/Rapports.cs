using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Les rapports automatiques du launcher (étape DL-15, S8.16, S8.17, cahier 5.9 et 11.3) : quand le jeu finit mal
    /// (fin anormale ou gel, lu dans le journal du client de D1a-37), le launcher envoie une <b>fiche « Plantage »</b> sur
    /// <c>POST /api/lanceur/v1/rapports/plantage</c> ; quand il revient à la version précédente du mod après deux
    /// lancements ratés, il envoie <c>POST /api/lanceur/v1/rapports/retour-arriere</c>. Le serveur reconnaît le compte
    /// par le jeton du launcher sur ce PC, <b>nomme les fonctions de la pile</b> par la carte du client
    /// (<c>carte.db</c> de <c>missions\carte-du-client</c>, si elle est là), ajoute pseudo et version du serveur, puis
    /// relaie au panel (<c>/api/bugs/plantage</c>, <c>/api/bugs/retour-arriere</c>, <c>Astresang-Web\docs\api-bugs.md</c>)
    /// avec la clé de service, qui ne quitte jamais le serveur. Le panel regroupe les plantages identiques par signature.
    /// </summary>
    /// <remarks>
    /// Réglages <c>rapports.*</c> (panel, module « Rapports du launcher ») ; chemin de la carte et phrases dans
    /// <c>datos\rapports_lanceur.json</c>, repli ici. Journal du serveur : « [Rapports] Plantage relayé au panel : fiche n° N
    /// (xK) » ; jamais le jeton ni le journal du joueur.
    /// </remarks>
    public static class RapportsLanceur
    {
        public const string Version = "v1";
        public const string Prefixe = Version + "/rapports/";
        public const string RoutePlantage = Prefixe + "plantage";
        public const string RouteRetourArriere = Prefixe + "retour-arriere";

        public static bool EstAMoi(string chemin) => chemin.StartsWith(Prefixe, StringComparison.Ordinal);

        // ─── Points d'essai (les tests mettent les leurs) ───────────────────────────────────

        internal static IRelaisRapports Panel = new RelaisRapportsHttp();
        internal static Func<DateTime> Horloge = () => DateTime.UtcNow;
        internal static Func<string, string, long> CompteDuJeton = CompteDuLauncher;
        internal static Func<long, string> PseudoDe = PseudoDuCompte;
        internal static Func<string?> CheminCarte = CarteDuClient;

        private static readonly Dictionary<long, List<DateTime>> Envois = new();

        internal static void Oublier() { lock (Envois) Envois.Clear(); NommeurCarte.Oublier(); }

        // ─── La route ───────────────────────────────────────────────────────────────────────

        /// <summary>Appelé par <see cref="LauncherApi"/> pour <c>v1/rapports/…</c>.</summary>
        public static ControlApi.Respuesta Responder(string chemin, string metodo, string cuerpo, string ip)
        {
            string langue = "fr";
            try
            {
                chemin = chemin.TrimEnd('/');
                bool plantage = chemin == RoutePlantage;
                if (!plantage && chemin != RouteRetourArriere) return Erreur(404, "route", langue, TextesRapports.Route);
                if (!metodo.Equals("POST", StringComparison.OrdinalIgnoreCase)) return Erreur(405, "methode", langue, TextesRapports.Methode);

                JsonElement corps;
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrEmpty(cuerpo) ? "{}" : cuerpo);
                    corps = doc.RootElement.Clone();
                }
                catch (JsonException) { return Erreur(400, "json", langue, TextesRapports.Json); }
                if (corps.ValueKind != JsonValueKind.Object) return Erreur(400, "json", langue, TextesRapports.Json);
                if (Texte(corps, "langue") is { Length: > 0 and <= 5 } l) langue = l.ToLowerInvariant();

                if (!OuiNon(ReglagesRapports.Actif, true)) return Erreur(403, "coupe", langue, TextesRapports.Coupe);

                long compte = SansErreur(() => CompteDuJeton(Texte(corps, "jeton"), Texte(corps, "appareil")));
                if (compte <= 0) return Erreur(401, "session", langue, TextesRapports.Session);

                if (plantage && Texte(corps, "type").Trim().Length == 0) return Erreur(400, "type", langue, TextesRapports.Type);
                if (!plantage && Texte(corps, "versionDe").Trim().Length == 0) return Erreur(400, "version", langue, TextesRapports.VersionAbsente);

                int max = (int)Math.Max(1, Entier(ReglagesRapports.ParHeure, ReglagesRapports.ParHeureDefaut));
                DateTime maintenant = Horloge();
                lock (Envois)
                {
                    if (!Envois.TryGetValue(compte, out var faits)) Envois[compte] = faits = new List<DateTime>();
                    faits.RemoveAll(t => t <= maintenant.AddHours(-1));
                    if (faits.Count >= max) return Erreur(429, "limite", langue, TextesRapports.Limite, max);
                    faits.Add(maintenant);
                }

                string pseudo = SansErreur(() => PseudoDe(compte)) ?? "";
                string envoi = plantage ? PreparerPlantage(compte, corps, pseudo) : PreparerRetour(compte, corps, pseudo);

                ReponsePanel reponse;
                try
                {
                    reponse = (plantage ? Panel.PlantageAsync(envoi) : Panel.RetourArriereAsync(envoi)).GetAwaiter().GetResult();
                }
                catch (Exception ex) { Console.WriteLine($"[Rapports] Panel injoignable : {ex.GetType().Name}"); reponse = new ReponsePanel(0, ""); }

                if (reponse.Code == 0 || reponse.Code >= 400)
                {
                    Annuler(compte, maintenant);
                    if (reponse.Code != 0) Console.WriteLine($"[Rapports] Le panel a refusé le rapport ({reponse.Code}).");
                    return reponse.Code == 0
                        ? Erreur(503, "panel", langue, TextesRapports.PanelAbsent)
                        : Erreur(502, "panel", langue, TextesRapports.PanelRefus);
                }

                long id = ApiAdmin.Nombre(reponse.Json, "id");
                long occurrences = ApiAdmin.Nombre(reponse.Json, "occurrences");
                bool nouveau = Vrai(reponse.Json, "nouveau"), rouvert = Vrai(reponse.Json, "rouvert");
                Console.WriteLine($"[Rapports] {(plantage ? "Plantage" : "Retour arrière")} relayé au panel : fiche n° {id} (x{occurrences}" +
                                  (nouveau ? ", nouvelle" : "") + (rouvert ? ", rouverte" : "") + $", compte {compte}).");
                return new(200, JsonSerializer.Serialize(new
                {
                    bien = true,
                    id,
                    occurrences,
                    nouveau,
                    rouvert,
                    message = TextesRapports.Get(langue, plantage ? TextesRapports.PlantageRecu : TextesRapports.RetourRecu),
                }));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Rapports] Rapport : {ex.GetType().Name} : {ex.Message}");
                return Erreur(500, "erreur", langue, TextesRapports.PanelAbsent);
            }
        }

        // ─── Ce qui part au panel ───────────────────────────────────────────────────────────

        /// <summary>
        /// Le plantage pour <c>POST /api/bugs/plantage</c> : type, fonctions <b>nommées par la carte du client</b> (la
        /// signature du panel les prend telles quelles), message, fin, journal borné, et en contexte le résumé du journal
        /// (compteurs seulement), la durée, la session et le détail des fonctions (assemblage, RVA, texte utilisé).
        /// </summary>
        internal static string PreparerPlantage(long compte, JsonElement corps, string pseudo)
        {
            int maxFonctions = (int)Math.Clamp(Entier(ReglagesRapports.Fonctions, ReglagesRapports.FonctionsDefaut), 1, 50);
            var brutes = Liste(corps, "fonctions").Select(TeteDeFonction).Where(f => f.Length > 0).Take(maxFonctions).ToList();
            var carte = NommeurCarte.Pour(CheminCarte());
            var nommees = brutes.Select(f => carte?.Nommer(f)).ToList();

            string fin = Texte(corps, "fin").Trim().ToLowerInvariant();
            if (fin is not ("anormale" or "gel" or "forcee" or "exception")) fin = "anormale";

            var contexte = new Dictionary<string, object?>
            {
                ["origine"] = "launcher",
                ["resume"] = BugsLanceur.Resume(corps),
                ["dureeS"] = NombreReel(corps, "dureeS") is > 0 and var d ? Math.Round(d, 1) : null,
                ["session"] = Court(Texte(corps, "session"), 60) is { Length: > 0 } s ? s : null,
                ["lancementRate"] = corps.TryGetProperty("lancementRate", out var lr) && lr.ValueKind == JsonValueKind.True ? true : null,
                ["carteDuClient"] = carte != null,
                ["fonctionsNommees"] = nommees.Any(n => n != null)
                    ? brutes.Select((f, i) => nommees[i] is { } n
                        ? new Dictionary<string, object?> { ["fonction"] = f, ["type"] = n.Type, ["rva"] = $"0x{n.Rva:X}", ["texte"] = n.TexteUtilise }
                        : new Dictionary<string, object?> { ["fonction"] = f }).ToList()
                    : null,
            };
            var envoi = Commun(compte, corps, pseudo);
            envoi["type"] = Court(Texte(corps, "type").Trim(), 200);
            envoi["fonctions"] = brutes.Select((f, i) => nommees[i]?.Lisible ?? f).ToList();
            envoi["message"] = Court(Texte(corps, "message"), 2000) is { Length: > 0 } m ? m : null;
            envoi["fin"] = fin;
            envoi["journal"] = BugsLanceur.DernieresLignes(Texte(corps, "journal"), Lignes());
            envoi["contexte"] = SansVides(contexte);
            return JsonSerializer.Serialize(SansVides(envoi));
        }

        /// <summary>Le retour arrière pour <c>POST /api/bugs/retour-arriere</c> (regroupé par version de départ au panel).</summary>
        internal static string PreparerRetour(long compte, JsonElement corps, string pseudo)
        {
            var envoi = Commun(compte, corps, pseudo);
            envoi["versionDe"] = Court(Texte(corps, "versionDe").Trim(), 80);
            envoi["versionVers"] = Court(Texte(corps, "versionVers").Trim(), 80) is { Length: > 0 } v ? v : null;
            envoi["motif"] = Court(Texte(corps, "motif"), 2000) is { Length: > 0 } m ? m : null;
            envoi["journal"] = BugsLanceur.DernieresLignes(Texte(corps, "journal"), Lignes());
            return JsonSerializer.Serialize(SansVides(envoi));
        }

        private static Dictionary<string, object?> Commun(long compte, JsonElement corps, string pseudo) => new()
        {
            ["source"] = BugsLanceur.SourceLauncher,
            ["compte"] = compte,
            ["pseudo"] = pseudo.Length > 0 ? pseudo : null,
            ["versionClient"] = Court(Texte(corps, "versionClient"), 40) is { Length: > 0 } vc ? vc : null,
            ["versionMod"] = Court(Texte(corps, "versionMod"), 40) is { Length: > 0 } vm ? vm : null,
            ["versionLauncher"] = Court(Texte(corps, "versionLauncher"), 40) is { Length: > 0 } vl ? vl : null,
            ["versionServeur"] = VersionDuProjet.Actuelle(),
            ["heureJeu"] = Court(Texte(corps, "heureJeu"), 40) is { Length: > 0 } h ? h : Horloge().ToString("O", CultureInfo.InvariantCulture),
            ["langue"] = Court(Texte(corps, "langue"), 5) is { Length: > 0 } la ? la : "fr",
        };

        /// <summary>
        /// « Ankama.X.Y.Methode (System.Boolean a) » → « Ankama.X.Y.Methode » : sans arguments, sans adresse, sans « à »
        /// devant (format du journal du client) ; le séparateur « --- » est sauté.
        /// </summary>
        internal static string TeteDeFonction(string ligne)
        {
            string t = (ligne ?? "").Trim();
            if (t.StartsWith("à ", StringComparison.Ordinal)) t = t.Substring(2).Trim();
            if (t.StartsWith("at ", StringComparison.Ordinal)) t = t.Substring(3).Trim();
            if (t == "---" || t.Length == 0) return "";
            int p = t.IndexOf(" (", StringComparison.Ordinal);
            if (p < 0) p = t.IndexOf('(');
            if (p > 0) t = t.Substring(0, p);
            t = Regex.Replace(t, @"\s*\[0x[0-9a-fA-F]+\]|\s*\+\s*0x[0-9a-fA-F]+", "").Trim();
            return Court(t, 300);
        }

        private static int Lignes() => (int)Math.Clamp(Entier(ReglagesRapports.LignesJournal, ReglagesRapports.LignesJournalDefaut), 1, 5000);

        // ─── Ce que le serveur sait ─────────────────────────────────────────────────────────

        private static long CompteDuLauncher(string jeton, string appareil)
            => jeton.Length > 0 && ServiceComptes.Actuel is { } s && s.SessionLauncher(jeton, appareil) is { } session ? session.Compte : 0;

        private static string PseudoDuCompte(long compte)
        {
            if (ServiceComptes.Actuel is not { } s) return "";
            var profil = JsonSerializer.SerializeToElement(s.ProfilLauncher(compte));
            return profil.TryGetProperty("pseudo", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        }

        /// <summary>Le chemin de la carte du client : le réglage du panel s'il est posé, sinon <c>datos\rapports_lanceur.json</c>.</summary>
        private static string? CarteDuClient()
        {
            string r = "";
            try { r = ReglagesServeur.Valeur(ReglagesRapports.CarteClient); } catch (Exception) { }
            if (!string.IsNullOrWhiteSpace(r)) return r.Trim();
            return TextesRapports.Valeur("carte_client");
        }

        // ─── Petits outils ──────────────────────────────────────────────────────────────────

        private static void Annuler(long compte, DateTime quand)
        {
            lock (Envois) if (Envois.TryGetValue(compte, out var faits)) faits.Remove(quand);
        }

        private static Dictionary<string, object?> SansVides(Dictionary<string, object?> d)
        {
            foreach (string vide in d.Where(p => p.Value == null || p.Value is string { Length: 0 } && p.Key != "journal").Select(p => p.Key).ToList()) d.Remove(vide);
            return d;
        }

        private static T? SansErreur<T>(Func<T> f)
        {
            try { return f(); }
            catch (Exception) { return default; }
        }

        private static long Entier(string cle, long defaut)
        {
            try { return ReglagesServeur.Entier(cle); }
            catch (Exception) { return defaut; }
        }

        private static bool OuiNon(string cle, bool defaut)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return defaut; }
        }

        private static bool Vrai(string json, string champ)
        {
            try
            {
                using var d = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                return d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.True;
            }
            catch (JsonException) { return false; }
        }

        private static string Texte(JsonElement e, string champ)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static double NombreReel(JsonElement e, string champ)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        private static IEnumerable<string> Liste(JsonElement e, string champ)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(champ, out var v) || v.ValueKind != JsonValueKind.Array) yield break;
            foreach (var x in v.EnumerateArray().Take(200))
                if (x.ValueKind == JsonValueKind.String) yield return x.GetString() ?? "";
        }

        private static string Court(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        private static ControlApi.Respuesta Erreur(int code, string motif, string langue, string cle, params object[] valeurs)
            => new(code, JsonSerializer.Serialize(new { code = motif, message = TextesRapports.Get(langue, cle, valeurs) }));
    }

    /// <summary>Une fonction de la pile reconnue dans la carte du client.</summary>
    public sealed record FonctionNommee(string Fonction, string Type, long Rva, string? TexteUtilise, bool Brouillee = false)
    {
        /// <summary>
        /// Ce que voit le panel (titre et signature), sans adresse : un nom brouillé du client (« ecg.vpl ») reçoit son
        /// type et le texte qu'il charge (« ecg.vpl [Il2Cpp.ecg, « configs/… »] ») ; un nom déjà lisible reste tel quel (le
        /// détail, RVA comprise, part dans le contexte de la fiche).
        /// </summary>
        public string Lisible => !Brouillee ? Fonction : $"{Fonction} [{Type}" + (TexteUtilise is { Length: > 0 } t ? $", « {t} »" : "") + "]";
    }

    /// <summary>
    /// Nomme une fonction de la pile par la carte du client (<c>carte.db</c>, tables <c>types</c>, <c>methodes</c>,
    /// <c>textes_utilises</c>, comme <c>outils\lire_journal.py</c>) : type complet de l'assemblage, RVA dans
    /// <c>GameAssembly.dll</c>, et le texte le plus long que la fonction charge (utile pour les noms brouillés à 3
    /// lettres). Lecture seule ; carte absente = aucun nom ajouté.
    /// </summary>
    public sealed class NommeurCarte
    {
        private static readonly ConcurrentDictionary<string, NommeurCarte> Ouverts = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _chemin;
        private readonly ConcurrentDictionary<string, FonctionNommee?> _vus = new(StringComparer.Ordinal);

        private NommeurCarte(string chemin) => _chemin = chemin;

        internal static void Oublier() => Ouverts.Clear();

        /// <summary>Le nommeur de cette carte, ou null si elle n'est pas là.</summary>
        public static NommeurCarte? Pour(string? chemin)
        {
            if (string.IsNullOrWhiteSpace(chemin) || !File.Exists(chemin)) return null;
            return Ouverts.GetOrAdd(Path.GetFullPath(chemin), c => new NommeurCarte(c));
        }

        /// <summary>Un nom de type brouillé par l'obfuscation du client : 2 à 4 lettres minuscules (« ecg », « gjj »).</summary>
        private static readonly Regex Brouille = new(@"^[a-z]{2,4}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex Tete = new(@"^(?<type>.+?)[.:](?<meth><?[\w`<>]+>?\w*)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public FonctionNommee? Nommer(string fonction)
        {
            if (string.IsNullOrWhiteSpace(fonction)) return null;
            return _vus.GetOrAdd(fonction, Chercher);
        }

        private FonctionNommee? Chercher(string fonction)
        {
            var m = Tete.Match(fonction);
            if (!m.Success) return null;
            string typeComplet = m.Groups["type"].Value, meth = m.Groups["meth"].Value;
            string nomCourt = Regex.Split(typeComplet, @"[.+/]").Last();
            try
            {
                using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _chemin, Mode = SqliteOpenMode.ReadOnly }.ToString());
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT t.complet, t.nom_mod, m.rva FROM methodes m JOIN types t ON t.id = m.type_id " +
                                "WHERE t.nom = $n AND m.nom = $m AND m.rva > 0 ORDER BY (t.complet = $c) DESC LIMIT 1";
                q.Parameters.AddWithValue("$n", nomCourt);
                q.Parameters.AddWithValue("$m", meth);
                q.Parameters.AddWithValue("$c", typeComplet.Replace('+', '/'));
                string complet, type;
                long rva;
                using (var r = q.ExecuteReader())
                {
                    if (!r.Read()) return null;
                    complet = r.IsDBNull(0) ? "" : r.GetString(0);
                    type = r.IsDBNull(1) || r.GetString(1).Length == 0 ? complet : r.GetString(1);
                    rva = r.GetInt64(2);
                }
                using var t = c.CreateCommand();
                t.CommandText = "SELECT x.texte FROM textes_utilises u JOIN textes x ON x.id = u.texte_id WHERE u.de = $r ORDER BY length(x.texte) DESC LIMIT 1";
                t.Parameters.AddWithValue("$r", rva);
                string? texte = t.ExecuteScalar() as string;
                if (texte != null)
                {
                    texte = Regex.Replace(texte.Trim(), @"\s+", " ");
                    if (texte.Length > 60) texte = texte.Substring(0, 60) + "…";
                    if (texte.Length == 0) texte = null;
                }
                return new FonctionNommee(fonction, type, rva, texte, Brouille.IsMatch(nomCourt));
            }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Rapports] Carte du client illisible : {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>Ce que le serveur relaie au panel pour le launcher. Le vrai passe par HTTP ; les tests donnent le leur.</summary>
    public interface IRelaisRapports
    {
        /// <summary><c>POST /api/bugs/plantage</c> du panel (DP-16).</summary>
        Task<ReponsePanel> PlantageAsync(string json, CancellationToken arret = default);

        /// <summary><c>POST /api/bugs/retour-arriere</c> du panel (DP-16).</summary>
        Task<ReponsePanel> RetourArriereAsync(string json, CancellationToken arret = default);
    }

    /// <summary>
    /// Le relais vers le panel (même adresse et même clé de service que <see cref="RelaisPanelHttp"/>), seulement vers
    /// cette machine (127.0.0.1, localhost, ::1) : rien ne part au dehors.
    /// </summary>
    public sealed class RelaisRapportsHttp : IRelaisRapports
    {
        public const string RoutePlantage = "/api/bugs/plantage";
        public const string RouteRetourArriere = "/api/bugs/retour-arriere";

        private static readonly HttpClient Client = Astresang.Server.Securite.SortiesDuServeur.Client(transport: new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });

        private readonly Func<string> _adresse;
        private readonly Func<string?> _cle;
        private readonly Func<int> _secondes;

        public RelaisRapportsHttp(Func<string>? adresse = null, Func<string?>? cle = null, Func<int>? secondes = null)
        {
            _adresse = adresse ?? (() => ReglagesServeur.Valeur(ReglagesApiAdmin.AdressePanel));
            _cle = cle ?? (() => Secrets.Lire(Secrets.ApiAdmin));
            _secondes = secondes ?? (() =>
            {
                try { return (int)Math.Max(1, ReglagesServeur.Entier(ReglagesRapports.SecondesPanel)); }
                catch (Exception) { return (int)ReglagesRapports.SecondesPanelDefaut; }
            });
        }

        public Task<ReponsePanel> PlantageAsync(string json, CancellationToken arret = default) => EnvoyerAsync(RoutePlantage, json, arret);

        public Task<ReponsePanel> RetourArriereAsync(string json, CancellationToken arret = default) => EnvoyerAsync(RouteRetourArriere, json, arret);

        private async Task<ReponsePanel> EnvoyerAsync(string route, string json, CancellationToken arret)
        {
            var base_ = RelaisPanelHttp.Locale(_adresse());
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
                using var reponse = await Client.SendAsync(requete, delai.Token).ConfigureAwait(false);
                return new ReponsePanel((int)reponse.StatusCode, await reponse.Content.ReadAsStringAsync(delai.Token).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                Console.WriteLine($"[Rapports] Panel injoignable : {ex.GetType().Name}");
                return new ReponsePanel(0, "");
            }
        }
    }

    /// <summary>Les réglages des rapports du launcher (DL-15). Tous réglables dans le panel.</summary>
    internal sealed class ReglagesRapports : IDeclareReglages
    {
        public const string Module = "Rapports du launcher";

        public const string Actif = "rapports.actif";
        public const string ParHeure = "rapports.par_heure";
        public const string LignesJournal = "rapports.lignes_journal";
        public const string Fonctions = "rapports.fonctions";
        public const string SecondesPanel = "rapports.secondes_panel";
        public const string CarteClient = "rapports.carte_client";

        public const long ParHeureDefaut = 20, LignesJournalDefaut = 300, FonctionsDefaut = 12, SecondesPanelDefaut = 10;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module,
                "Plantages et retours arrière envoyés tout seuls par le launcher (fiche « Plantage » et « Mise à jour en panne » au panel).", true);
            yield return Reglage.Nombre(ParHeure, Module,
                "Combien de rapports automatiques un même compte peut envoyer en une heure.", ParHeureDefaut, 1, 500);
            yield return Reglage.Nombre(LignesJournal, Module,
                "Combien de dernières lignes du journal du jeu partent avec un plantage.", LignesJournalDefaut, 10, 5000);
            yield return Reglage.Nombre(Fonctions, Module,
                "Combien de fonctions de la pile d'un plantage sont gardées et nommées (le panel regroupe sur les 3 premières).", FonctionsDefaut, 1, 50);
            yield return Reglage.Nombre(SecondesPanel, Module,
                "Combien de secondes le serveur attend le panel quand il lui relaie un rapport du launcher.", SecondesPanelDefaut, 1, 120);
            yield return Reglage.Texte(CarteClient, Module,
                "Chemin de la carte du client (carte.db) qui nomme les fonctions des plantages ; vide = celui de datos\\rapports_lanceur.json.", "");
        }
    }

    /// <summary>
    /// Les phrases des routes (fr/es/en) et le chemin de la carte : <c>datos\rapports_lanceur.json</c>, repli ici. Le motif reste
    /// stable : le launcher met sa propre phrase sur le motif.
    /// </summary>
    public static class TextesRapports
    {
        public const string Fichier = "rapports_lanceur.json";

        public const string Route = "rapports.route";
        public const string Methode = "rapports.methode";
        public const string Json = "rapports.json";
        public const string Coupe = "rapports.coupe";
        public const string Session = "rapports.session";
        public const string Type = "rapports.type";
        public const string VersionAbsente = "rapports.version";
        public const string Limite = "rapports.limite";
        public const string PanelAbsent = "rapports.panel_absent";
        public const string PanelRefus = "rapports.panel_refus";
        public const string PlantageRecu = "rapports.plantage_recu";
        public const string RetourRecu = "rapports.retour_recu";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            [Route] = ("Cette route n'existe pas.", "Esta ruta no existe.", "This route does not exist."),
            [Methode] = ("Cette route se demande en POST.", "Esta ruta se pide por POST.", "This route only accepts POST."),
            [Json] = ("Rapport illisible.", "Informe ilegible.", "Unreadable report."),
            [Coupe] = ("Les rapports automatiques sont coupés pour le moment.", "Los informes automáticos están desactivados por ahora.",
                       "Automatic reports are switched off for now."),
            [Session] = ("Reconnectez-vous dans le launcher.", "Vuelve a conectarte en el launcher.", "Please sign in again in the launcher."),
            [Type] = ("Le type du plantage manque.", "Falta el tipo del fallo.", "The crash type is missing."),
            [VersionAbsente] = ("La version de départ manque.", "Falta la versión de partida.", "The starting version is missing."),
            [Limite] = ("Déjà {0} rapports cette heure-ci : les suivants attendront.", "Ya hay {0} informes en esta hora: los siguientes esperarán.",
                        "Already {0} reports this hour: the next ones will wait."),
            [PanelAbsent] = ("Le suivi des bugs ne répond pas : le launcher réessaiera.", "El seguimiento de errores no responde: el launcher lo reintentará.",
                             "Bug tracking is not responding: the launcher will try again."),
            [PanelRefus] = ("Le suivi des bugs a refusé le rapport.", "El seguimiento de errores ha rechazado el informe.", "Bug tracking refused the report."),
            [PlantageRecu] = ("L'équipe a reçu le rapport du plantage.", "El equipo ha recibido el informe del fallo.", "The team has received the crash report."),
            [RetourRecu] = ("L'équipe est prévenue.", "El equipo está avisado.", "The team has been notified."),
        };

        private static readonly object Verrou = new();
        private static JsonElement? _lu;
        private static string? _chemin;
        private static DateTime _date;

        internal static string? CheminForce { get; set; }
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = Phrase(l, cle) ?? Phrase("fr", cle);
            if (modele == null)
            {
                if (!Repli.TryGetValue(cle, out var t)) return cle;
                modele = l switch { "es" => t.Es, "en" => t.En, _ => t.Fr };
            }
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        /// <summary>Une valeur de premier niveau du fichier (ex. <c>carte_client</c>), ou null.</summary>
        public static string? Valeur(string cle)
        {
            var r = Lire();
            return r is { } e && e.TryGetProperty(cle, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
                ? Environment.ExpandEnvironmentVariables(v.GetString()!.Trim()) : null;
        }

        private static string? Phrase(string langue, string cle)
        {
            var r = Lire();
            if (r is not { } e || !e.TryGetProperty("textes", out var textes) || textes.ValueKind != JsonValueKind.Object) return null;
            return textes.TryGetProperty(langue, out var phrases) && phrases.ValueKind == JsonValueKind.Object
                   && phrases.TryGetProperty(cle, out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
                ? p.GetString() : null;
        }

        private static JsonElement? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!File.Exists(chemin)) return null;
                var date = File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lu != null && _chemin == chemin && _date == date) return _lu;
                    using var doc = JsonDocument.Parse(File.ReadAllText(chemin, Encoding.UTF8),
                        new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                    (_lu, _chemin, _date) = (doc.RootElement.Clone(), chemin, date);
                    return _lu;
                }
            }
            catch (Exception) { return null; }
        }
    }
}
