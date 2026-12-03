using Astresang.Core.Securite;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.SignalementsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>Une requête du bot, sans rien savoir de HTTP.</summary>
    public sealed record DemandeBot(string Methode, string Route, string? Cle, string Corps, string Ip = "");

    /// <summary>
    /// La porte du bot Discord (étape DP-24), <c>/bot/v1</c>, à part de l'API d'administration : une autre clé
    /// (<c>bot-serveur</c>), un autre port, et seulement ce dont le bot a besoin. Elle ne donne aucun droit du staff :
    /// <list type="bullet">
    /// <item><c>GET etat</c> : la porte répond ;</item>
    /// <item><c>POST bug</c> : un /bug de Discord, relayé au panel comme bug déclaré, source <c>discord</c> (DP-48 ; en brouillon
    /// si le panel n'a pas encore la route) ; la clé <c>api-admin</c> reste au serveur ;</item>
    /// <item><c>POST signalement</c> : un signalement venu de Discord, même entrée que le jeu et le site (source <c>discord</c>) ;</item>
    /// <item><c>POST lien</c> et <c>POST lien/retirer</c> : le lien facultatif entre le compte Discord et le compte de jeu (2.7) ;</item>
    /// <item><c>POST tour</c> (DP-24b) : le bot dit qui il est et ses modules ; il reçoit les sanctions Discord à appliquer ou lever
    /// (s'il les prend en charge) et les modules à allumer ou éteindre demandés par le PanelBot ;</item>
    /// <item><c>POST sanctions/{n}</c> et <c>POST modules/{n}</c> (DP-24b) : ce que le bot a fait d'une tâche.</item>
    /// </list>
    /// </summary>
    public sealed class PorteBot
    {
        public const string EnTeteCle = "X-Astresang-Bot";
        public const string Prefixe = "/bot/v1/";
        public const int TitreMax = 120;
        public const int DescriptionMax = 4000;
        public const int ExtraitMax = 500;

        private readonly Func<string?> _cle;
        private readonly IRelaisPanel _panel;
        private readonly Func<MagasinLiensDiscord?> _liens;
        private readonly Func<DateTime> _horloge;
        private readonly Func<EtatBots?> _bots;
        private readonly Dictionary<string, List<DateTime>> _bugs = new(StringComparer.Ordinal);

        private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public PorteBot(Func<string?> cle, IRelaisPanel panel, Func<MagasinLiensDiscord?> liens, Func<DateTime>? horloge = null,
                        Func<EtatBots?>? bots = null)
        {
            _bots = bots ?? (() => ModuleDiscord.Bots);
            _cle = cle;
            _panel = panel;
            _liens = liens;
            _horloge = horloge ?? (() => DateTime.UtcNow);
        }

        private static ReponseAdmin Erreur(int code, string motif, string cle, params object[] v)
            => ReponseAdmin.Erreur(code, motif, TextesDiscord.Get("fr", cle, v));

        public async Task<ReponseAdmin> RepondreAsync(DemandeBot d)
        {
            if (!ApiAdmin.MemeCle(d.Cle, _cle()))
            {
                Console.WriteLine($"[Discord] Clé du bot refusée ({MasquageJournal.Valeur(d.Ip)}, {MasquageJournal.Texte(d.Route)}).");
                return Erreur(401, "cle", TextesDiscord.CleRefusee);
            }
            string route = d.Route.Length > 1 ? d.Route.TrimEnd('/') : d.Route;
            if (!route.StartsWith(Prefixe, StringComparison.Ordinal)) return Erreur(404, "route", TextesDiscord.RouteAbsente);
            string chemin = route[Prefixe.Length..];
            string methode = d.Methode.ToUpperInvariant();
            try
            {
                return chemin switch
                {
                    "etat" => methode == "GET" ? Etat() : Erreur(405, "methode", TextesDiscord.Methode),
                    "bug" => methode == "POST" ? await BugAsync(d.Corps) : Erreur(405, "methode", TextesDiscord.Methode),
                    "signalement" => methode == "POST" ? Signalement(d.Corps) : Erreur(405, "methode", TextesDiscord.Methode),
                    "lien" => methode == "POST" ? Lier(d.Corps) : Erreur(405, "methode", TextesDiscord.Methode),
                    "lien/retirer" => methode == "POST" ? Retirer(d.Corps) : Erreur(405, "methode", TextesDiscord.Methode),
                    "tour" => methode == "POST" ? Tour(d.Corps) : Erreur(405, "methode", TextesDiscord.Methode),
                    _ when chemin.StartsWith("sanctions/", StringComparison.Ordinal) && long.TryParse(chemin["sanctions/".Length..], out long s)
                        => methode == "POST" ? RapportSanction(s, d.Corps) : Erreur(405, "methode", TextesDiscord.Methode),
                    _ when chemin.StartsWith("modules/", StringComparison.Ordinal) && long.TryParse(chemin["modules/".Length..], out long n)
                        => methode == "POST" ? RapportModule(n, d.Corps) : Erreur(405, "methode", TextesDiscord.Methode),
                    _ => Erreur(404, "route", TextesDiscord.RouteAbsente),
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Discord] {methode} {route} : {ex}");
                return Erreur(500, "interne", TextesDiscord.Interne);
            }
        }

        private ReponseAdmin Etat() => ReponseAdmin.Bien(new
        {
            bien = true,
            version = 1,
            signalements = ServiceSignalements.Magasin != null,
            liens = _liens() != null,
            sanctions = ServiceSanctionsDiscord.Magasin != null,
            modules = _bots() != null,
        });

        // ─── /bug ───────────────────────────────────────────────────────────────────────────

        private async Task<ReponseAdmin> BugAsync(string corps)
        {
            string discord = ApiAdmin.Texte(corps, "discordId").Trim();
            if (!MagasinLiensDiscord.IdentifiantValide(discord)) return Erreur(400, "discord", TextesDiscord.DiscordManquant);
            string titre = Court(ApiAdmin.Texte(corps, "titre"), TitreMax);
            string description = Long(ApiAdmin.Texte(corps, "description"), DescriptionMax);
            if (titre.Length == 0 || description.Length == 0) return Erreur(400, "titre", TextesDiscord.TitreManquant);

            int max = (int)Math.Max(1, ReglagesServeur.Entier(ReglagesDiscord.BugsParHeure));
            DateTime maintenant = _horloge();
            lock (_bugs)
            {
                if (!_bugs.TryGetValue(discord, out var faits)) _bugs[discord] = faits = new List<DateTime>();
                faits.RemoveAll(t => t <= maintenant.AddHours(-1));
                if (faits.Count >= max) return Erreur(429, "limite", TextesDiscord.BugLimite, max);
                faits.Add(maintenant);
            }

            string pseudo = Court(ApiAdmin.Texte(corps, "pseudoDiscord"), 80);
            string categorie = Court(ApiAdmin.Texte(corps, "categorie"), 60);
            string fil = Court(ApiAdmin.Texte(corps, "fil"), 300);
            long compte = SansErreur(() => _liens()?.Compte(discord) ?? 0);

            string journal = TextesDiscord.Get("fr", TextesDiscord.BugJournal, pseudo, discord, titre, categorie, description, fil);
            var contexte = new { origine = "discord", discordId = discord, pseudoDiscord = pseudo, titre, categorie, description, fil };
            // DP-48 : le bug arrive complet, directement « À traiter », source « discord » (POST /api/bugs/declare).
            var declare = new Dictionary<string, object?>
            {
                ["source"] = "discord",
                ["compte"] = compte > 0 ? compte : null,
                ["pseudo"] = pseudo.Length > 0 ? pseudo : null,
                ["categorie"] = categorie,
                ["titre"] = titre,
                ["description"] = description,
                ["journal"] = journal,
                ["contexte"] = contexte,
            };
            var reponse = await _panel.DeclarerAsync(JsonSerializer.Serialize(declare, Options));
            bool brouillon = false;
            if (reponse.Code == 404)
            {
                // Un panel d'avant DP-48 (sans la route) : le bug part en brouillon, comme en DP-24.
                Console.WriteLine("[Discord] Le panel n'a pas la route des bugs déclarés : /bug envoyé en brouillon.");
                var envoi = new Dictionary<string, object?>
                {
                    ["source"] = "jeu",
                    ["compte"] = compte > 0 ? compte : null,
                    ["pseudo"] = pseudo.Length > 0 ? pseudo : null,
                    ["journal"] = journal,
                    ["contexte"] = contexte,
                };
                reponse = await _panel.BrouillonAsync(JsonSerializer.Serialize(envoi, Options));
                brouillon = true;
            }
            if (reponse.Code == 0)
            {
                Annuler(discord, maintenant);
                return Erreur(503, "panel", TextesDiscord.PanelAbsent);
            }
            if (reponse.Code >= 400)
            {
                Annuler(discord, maintenant);
                Console.WriteLine($"[Discord] Le panel a refusé le /bug ({reponse.Code}).");
                return Erreur(502, "panel", TextesDiscord.PanelRefus, reponse.Code);
            }
            long id = ApiAdmin.Nombre(reponse.Json, "id");
            string adresse = ApiAdmin.Texte(reponse.Json, "adresse");
            string expire = ApiAdmin.Texte(reponse.Json, "expireLe");
            Console.WriteLine($"[Discord] /bug n° {id} relayé au panel (Discord {discord}{(compte > 0 ? $", compte {compte}" : "")}).");
            // La clé du brouillon voyage dans l'adresse : on la rend au bot pour le seul joueur (message éphémère), jamais au journal.
            return ReponseAdmin.Bien(new { bien = true, id, adresse, expireLe = expire, lie = compte > 0, brouillon });
        }

        private void Annuler(string discord, DateTime quand)
        {
            lock (_bugs) if (_bugs.TryGetValue(discord, out var faits)) faits.Remove(quand);
        }

        // ─── Signalements ───────────────────────────────────────────────────────────────────

        private ReponseAdmin Signalement(string corps)
        {
            string discord = ApiAdmin.Texte(corps, "discordId").Trim();
            if (!MagasinLiensDiscord.IdentifiantValide(discord)) return Erreur(400, "discord", TextesDiscord.DiscordManquant);
            if (_liens() is not { } liens) return Erreur(503, "liens", TextesDiscord.LiensFermes);
            long compte = liens.Compte(discord);
            if (compte <= 0) return Erreur(403, "lien", TextesDiscord.NonLie);

            string raison = Long(ApiAdmin.Texte(corps, "raison"), ServiceSignalements.RaisonMax);
            string extrait = Court(ApiAdmin.Texte(corps, "extrait"), ExtraitMax);
            string lienMessage = Court(ApiAdmin.Texte(corps, "lienMessage"), 300);
            if (extrait.Length > 0 && raison.Length >= ServiceSignalements.RaisonMin)
                raison += "\n" + TextesDiscord.Get("fr", TextesDiscord.ExtraitMessage, extrait, lienMessage);

            string pseudo = Court(ApiAdmin.Texte(corps, "pseudoDiscord"), 80);
            var r = ServiceSignalements.Deposer(new DemandeSignalement(SourceSignalement.Discord, LieuSignalement.Autre, compte, 0,
                pseudo, ApiAdmin.Texte(corps, "cible"), raison), ApiAdmin.Texte(corps, "langue") is { Length: > 0 } l ? l : "fr");
            if (!r.Ok)
            {
                int code = r.Motif switch { "signalements" or "session" => 503, "joueur" => 404, "limite" => 429, "deja" => 409, _ => 400 };
                return ReponseAdmin.Erreur(code, r.Motif, r.Message);
            }
            return ReponseAdmin.Bien(new { bien = true, id = r.Id, message = r.Message, restants = r.Restants, messages = r.Messages });
        }

        // ─── Le lien Discord ↔ compte ───────────────────────────────────────────────────────

        private ReponseAdmin Lier(string corps)
        {
            string discord = ApiAdmin.Texte(corps, "discordId").Trim();
            if (!MagasinLiensDiscord.IdentifiantValide(discord)) return Erreur(400, "discord", TextesDiscord.DiscordManquant);
            if (_liens() is not { } liens) return Erreur(503, "liens", TextesDiscord.LiensFermes);
            long compte = liens.Lier(discord, ApiAdmin.Texte(corps, "code"));
            if (compte <= 0) return Erreur(400, "code", TextesDiscord.CodeFaux);
            Console.WriteLine($"[Discord] Compte {compte} lié à un compte Discord.");
            return ReponseAdmin.Bien(new { bien = true, message = TextesDiscord.Get("fr", TextesDiscord.Lie) });
        }

        private ReponseAdmin Retirer(string corps)
        {
            string discord = ApiAdmin.Texte(corps, "discordId").Trim();
            if (!MagasinLiensDiscord.IdentifiantValide(discord)) return Erreur(400, "discord", TextesDiscord.DiscordManquant);
            if (_liens() is not { } liens) return Erreur(503, "liens", TextesDiscord.LiensFermes);
            return liens.Retirer(discord)
                ? ReponseAdmin.Bien(new { bien = true, message = TextesDiscord.Get("fr", TextesDiscord.Delie) })
                : Erreur(404, "lien", TextesDiscord.NonLie);
        }

        // ─── Le tour du bot (DP-24b) : sanctions Discord et modules ─────────────────────────

        private ReponseAdmin Tour(string corps)
        {
            string identite = ApiAdmin.Texte(corps, "identite").Trim().ToLowerInvariant();
            if (!EtatBots.IdentiteValide(identite)) return Erreur(400, "identite", TextesDiscord.IdentiteInconnue);
            bool sanctions = ApiAdmin.Booleen(corps, "sanctions");
            var bots = _bots();
            bots?.Noter(identite, LireModules(corps), sanctions);

            var taches = sanctions
                ? ServiceSanctionsDiscord.Taches((int)Math.Max(1, ReglagesServeur.Entier(ReglagesDiscord.TachesParTour)))
                    .Where(s => s.Essais < ServiceSanctionsDiscord.EssaisMax).Select(ServiceSanctionsDiscord.Tache).ToList()
                : new List<object>();
            var modules = bots?.EnAttente(identite).Select(m => (object)new { m.Id, m.Nom, m.Allume }).ToList() ?? new List<object>();
            return ReponseAdmin.Bien(new { bien = true, taches, modules });
        }

        private static List<ModuleBot> LireModules(string corps)
        {
            var l = new List<ModuleBot>();
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(corps) ? "{}" : corps);
                if (!doc.RootElement.TryGetProperty("modules", out var v) || v.ValueKind != JsonValueKind.Array) return l;
                foreach (var e in v.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    string nom = e.TryGetProperty("nom", out var n) && n.ValueKind == JsonValueKind.String ? Court(n.GetString(), 60) : "";
                    string description = e.TryGetProperty("description", out var de) && de.ValueKind == JsonValueKind.String ? de.GetString() ?? "" : "";
                    bool allume = e.TryGetProperty("allume", out var a) && a.ValueKind == JsonValueKind.True;
                    if (nom.Length > 0) l.Add(new ModuleBot(nom, description, allume));
                }
            }
            catch (JsonException) { }
            return l;
        }

        private static ReponseAdmin RapportSanction(long id, string corps)
        {
            string action = ApiAdmin.Texte(corps, "action").Trim().ToLowerInvariant();
            if (action != "appliquer" && action != "lever") return Erreur(400, "action", TextesDiscord.ActionInconnue);
            var r = ServiceSanctionsDiscord.Rapporter(id, action, ApiAdmin.Booleen(corps, "ok"), ApiAdmin.Texte(corps, "message"),
                ApiAdmin.Booleen(corps, "absent"));
            if (!r.Ok)
                return ReponseAdmin.Erreur(r.Motif switch { "sanctions" => 503, "sanction" => 404, _ => 409 }, r.Motif, r.Message);
            return ReponseAdmin.Bien(new { bien = true, etat = r.Sanction!.Etat });
        }

        private ReponseAdmin RapportModule(long id, string corps)
        {
            if (_bots() is not { } bots) return Erreur(503, "modules", TextesDiscord.ModulesFermes);
            string identite = ApiAdmin.Texte(corps, "identite").Trim().ToLowerInvariant();
            if (!EtatBots.IdentiteValide(identite)) return Erreur(400, "identite", TextesDiscord.IdentiteInconnue);
            bool ok = ApiAdmin.Booleen(corps, "ok");
            if (!bots.Rapporter(id, identite, ok, ApiAdmin.Texte(corps, "message"))) return Erreur(404, "demande", TextesDiscord.DemandeIntrouvable);
            Console.WriteLine($"[Discord] Demande de module n° {id} : {(ok ? "faite" : "refusée")} par {identite}.");
            return ReponseAdmin.Bien(new { bien = true });
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        private static long SansErreur(Func<long> lire)
        {
            try { return lire(); }
            catch (Exception ex) { Console.WriteLine($"[Discord] Lien illisible : {ex.Message}"); return 0; }
        }

        /// <summary>Une ligne : sans caractères de contrôle, bornée.</summary>
        internal static string Court(string? s, int max)
        {
            var t = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            return t.Length > max ? t[..max] : t;
        }

        /// <summary>Un texte : retours à la ligne gardés, autres caractères de contrôle retirés, borné.</summary>
        internal static string Long(string? s, int max)
        {
            var t = new string((s ?? "").Replace("\r\n", "\n").Where(c => !char.IsControl(c) || c == '\n').ToArray()).Trim();
            return t.Length > max ? t[..max] : t;
        }
    }
}
