using Astresang.Core.Securite;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.ModerationIA
{
    /// <summary>Une requête à la porte de l'IA, sans rien savoir de HTTP. <paramref name="CleIA"/> et <paramref name="CleBot"/> : les deux en-têtes.</summary>
    public sealed record DemandeIA(string Methode, string Route, string? CleIA, string? CleBot, string Corps, string Ip = "");

    /// <summary>
    /// La porte de la MJ-IA (étape D4-24), <c>/ia/v1</c>, sur 127.0.0.1 (port admin + <c>moderation_ia.decalage_port</c>). Elle ne
    /// donne aucun droit du staff.
    /// <list type="bullet">
    /// <item>Le moteur (clé <c>ia-serveur</c>, en-tête <c>X-Astresang-IA</c>) : <c>GET etat</c> ; <c>POST tour</c> (il reçoit les
    /// messages douteux et les niveaux du panel ; rien si la MJ-IA est éteinte) ; <c>POST decision</c> (le serveur applique).</item>
    /// <item>Le bot Discord (clé <c>bot-serveur</c>, en-tête <c>X-Astresang-Bot</c>) : <c>POST discord/message</c> (un message douteux
    /// d'un salon public) ; <c>POST discord/tour</c> (les gestes à faire) ; <c>POST discord/taches/{n}</c> (ce qu'il en a fait).</item>
    /// </list>
    /// </summary>
    public sealed class PorteIA
    {
        public const string EnTeteCleIA = "X-Astresang-IA";
        public const string EnTeteCleBot = "X-Astresang-Bot";
        public const string Prefixe = "/ia/v1/";

        private readonly Func<string?> _cleIA;
        private readonly Func<string?> _cleBot;

        public PorteIA(Func<string?> cleIA, Func<string?> cleBot)
        {
            _cleIA = cleIA;
            _cleBot = cleBot;
        }

        private static ReponseAdmin Erreur(int code, string motif, string cle, params object[] v)
            => ReponseAdmin.Erreur(code, motif, TextesModerationIA.Get("fr", cle, v));

        private static ReponseAdmin Rendre(ResultatIA r) => r.Ok
            ? ReponseAdmin.Bien(new { bien = true, message = r.Message, decision = r.Decision, faits = r.Faits ?? Array.Empty<string>() })
            : ReponseAdmin.Erreur(r.Motif switch { "fermee" => 503, "eteinte" => 409, "message" or "decision" => 404, _ => 409 }, r.Motif, r.Message);

        public Task<ReponseAdmin> RepondreAsync(DemandeIA d)
        {
            string route = d.Route.Length > 1 ? d.Route.TrimEnd('/') : d.Route;
            if (!route.StartsWith(Prefixe, StringComparison.Ordinal)) return Task.FromResult(Erreur(404, "route", TextesModerationIA.RouteAbsente));
            string chemin = route[Prefixe.Length..];
            bool bot = chemin.StartsWith("discord/", StringComparison.Ordinal);
            if (!ApiAdmin.MemeCle(bot ? d.CleBot : d.CleIA, bot ? _cleBot() : _cleIA()))
            {
                Console.WriteLine($"[MJ-IA] Clé refusée ({MasquageJournal.Valeur(d.Ip)}, {MasquageJournal.Texte(d.Route)}).");
                return Task.FromResult(Erreur(401, "cle", TextesModerationIA.CleRefusee));
            }
            string methode = d.Methode.ToUpperInvariant();
            try
            {
                if (chemin == "etat") return Task.FromResult(methode == "GET" ? Etat() : Erreur(405, "methode", TextesModerationIA.Methode));
                if (methode != "POST") return Task.FromResult(Erreur(405, "methode", TextesModerationIA.Methode));
                return Task.FromResult(chemin switch
                {
                    "tour" => Tour(),
                    "decision" => Decision(d.Corps),
                    "discord/message" => MessageDiscord(d.Corps),
                    "discord/tour" => TourDiscord(),
                    _ when chemin.StartsWith("discord/taches/", StringComparison.Ordinal) && long.TryParse(chemin["discord/taches/".Length..], out long n)
                        => RapportDiscord(n, d.Corps),
                    _ => Erreur(404, "route", TextesModerationIA.RouteAbsente),
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MJ-IA] {methode} {route} : {ex}");
                return Task.FromResult(Erreur(500, "interne", TextesModerationIA.Interne));
            }
        }

        private static ReponseAdmin Etat() => ReponseAdmin.Bien(new
        {
            bien = true,
            version = 1,
            actif = ReglagesModerationIA.EstActive(),
            ouverte = ModerationApi.Magasin != null,
        });

        private static ReponseAdmin Tour()
        {
            if (ModerationApi.Magasin is not { } magasin) return Erreur(503, "fermee", TextesModerationIA.Fermee);
            if (!ReglagesModerationIA.EstActive())
                return ReponseAdmin.Bien(new { bien = true, actif = false, messages = Array.Empty<object>() });
            ModerationApi.Remplir();
            var messages = magasin.Donner(Math.Max(1, ReglagesModerationIA.Nombre(ReglagesModerationIA.MessagesParTour, 20)), ModerationApi.Maintenant,
                TimeSpan.FromMinutes(Math.Max(1, ReglagesModerationIA.Nombre(ReglagesModerationIA.RedonnerMinutes, 10))));
            return ReponseAdmin.Bien(new
            {
                bien = true,
                actif = true,
                niveaux = ReglagesModerationIA.Niveaux(),
                actions = ReglagesModerationIA.Actions(),
                muet = new
                {
                    minutes_min = ReglagesModerationIA.Nombre(ReglagesModerationIA.MuetMin, 10),
                    minutes_max = ReglagesModerationIA.Nombre(ReglagesModerationIA.MuetMax, 60),
                },
                messages = messages.Select(m => new
                {
                    id = m.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    texte = m.Texte,
                    source = m.Source,
                    etatFiltre = m.EtatFiltre,
                    canal = m.Canal,
                    prive = m.Prive,
                    signale = m.Signale,
                    compte = m.Compte,
                    personnage = m.Personnage,
                    nom = m.Nom,
                    discordId = m.DiscordId,
                    langue = m.Langue,
                }).ToList(),
            });
        }

        private static ReponseAdmin Decision(string corps)
        {
            long message = long.TryParse(ApiAdmin.Texte(corps, "message"), out long t) ? t : ApiAdmin.Nombre(corps, "message");
            double confiance = 0;
            int minutes = 0;
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(corps) ? "{}" : corps);
                if (doc.RootElement.TryGetProperty("confiance", out var c) && c.ValueKind == JsonValueKind.Number) confiance = c.GetDouble();
                if (doc.RootElement.TryGetProperty("minutes", out var mi) && mi.ValueKind == JsonValueKind.Number) minutes = mi.GetInt32();
            }
            catch (JsonException) { }
            return Rendre(ModerationApi.Recevoir(new DemandeDecisionIA(message, ApiAdmin.Texte(corps, "statut"), ApiAdmin.Texte(corps, "categorie"),
                confiance, minutes, ApiAdmin.Texte(corps, "motif"), ApiAdmin.Texte(corps, "modele"), ApiAdmin.Texte(corps, "raison"))));
        }

        private static ReponseAdmin MessageDiscord(string corps)
        {
            if (ModerationApi.Magasin == null) return Erreur(503, "fermee", TextesModerationIA.Fermee);
            if (!ReglagesModerationIA.EstActive()) return ReponseAdmin.Bien(new { bien = true, pris = false, actif = false });
            long id = ModerationApi.DepuisDiscord(ApiAdmin.Texte(corps, "discordId").Trim(), ModerationApi.Court(ApiAdmin.Texte(corps, "pseudo"), 80),
                ModerationApi.Court(ApiAdmin.Texte(corps, "salon"), 40), ModerationApi.Court(ApiAdmin.Texte(corps, "messageId"), 40),
                ApiAdmin.Texte(corps, "texte"), ModerationApi.Court(ApiAdmin.Texte(corps, "langue"), 5));
            return ReponseAdmin.Bien(new { bien = true, pris = id > 0, actif = true, id });
        }

        private static ReponseAdmin TourDiscord()
        {
            if (ModerationApi.Magasin is not { } magasin) return Erreur(503, "fermee", TextesModerationIA.Fermee);
            var taches = magasin.TachesAFaire(20, ModerationApi.EssaisDiscord).Select(t => (object)new
            {
                id = t.Id, genre = t.Genre, discordId = t.DiscordId, salon = t.Salon, messageId = t.MessageDiscord, minutes = t.Minutes, motif = t.Motif,
            }).ToList();
            return ReponseAdmin.Bien(new { bien = true, taches });
        }

        private static ReponseAdmin RapportDiscord(long id, string corps)
        {
            if (ModerationApi.Magasin is not { } magasin) return Erreur(503, "fermee", TextesModerationIA.Fermee);
            bool ok = ApiAdmin.Booleen(corps, "ok");
            if (!magasin.Rapporter(id, ok, ModerationApi.Court(ApiAdmin.Texte(corps, "message"), 300), ModerationApi.EssaisDiscord, ModerationApi.Maintenant))
                return Erreur(404, "tache", TextesModerationIA.TacheIntrouvable);
            Console.WriteLine($"[MJ-IA] Geste Discord n° {id} : {(ok ? "fait" : "raté")}.");
            return ReponseAdmin.Bien(new { bien = true });
        }
    }
}
