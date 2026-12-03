using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ModerationIA
{
    /// <summary>
    /// Les routes <c>/admin/v1/moderation-ia/…</c> de la page « Décisions de l'IA » (étape D4-24, S7.36) :
    /// <c>resume</c> et <c>decisions</c> (lecture, « Trancher une mise en attente de l'IA ») ; <c>decisions/{n}</c> (le détail ; le texte d'un
    /// message privé signalé seulement avec « Lire les messages privés », lecture notée) ; <c>decisions/{n}/lever</c> et
    /// <c>decisions/{n}/verdict</c> (« elle avait raison » / « elle s'est trompée »), des gestes notés au journal du staff.
    /// Les réglages (allumer, contenu des niveaux) passent par <c>PUT reglages</c> avec « Régler le serveur ».
    /// </summary>
    internal sealed class RoutesModerationIA
    {
        public const string DroitLire = "ia.trancher";
        public const string DroitPrives = "messages.lire_prives";

        public static readonly string[] Reglables =
        {
            ReglagesModerationIA.Actif, ReglagesModerationIA.Niveau1, ReglagesModerationIA.Niveau2, ReglagesModerationIA.Niveau3,
            ReglagesModerationIA.Actions1, ReglagesModerationIA.Actions2, ReglagesModerationIA.Actions3,
            ReglagesModerationIA.MuetMin, ReglagesModerationIA.MuetMax, ReglagesModerationIA.EtatsDouteux, ReglagesModerationIA.MotsDouteux,
            ReglagesModerationIA.PrivesSignales, ReglagesModerationIA.DiscordAttenteMinutes, ReglagesModerationIA.DeuxCotesNiveau3,
        };

        private readonly ApiAdmin _api;

        public RoutesModerationIA(ApiAdmin api) => _api = api;

        private static ReponseAdmin Fermee() => ReponseAdmin.Erreur(503, "fermee", TextesModerationIA.Get("fr", TextesModerationIA.Fermee));

        private static Dictionary<string, string> Requete(string texte)
        {
            var valeurs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string morceau in (texte ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2) valeurs[kv[0]] = Uri.UnescapeDataString(kv[1].Replace('+', ' ')).Trim();
            }
            return valeurs;
        }

        private static long N(Dictionary<string, string> q, string nom) => q.TryGetValue(nom, out var v) && long.TryParse(v, out long n) ? n : 0;

        private static ReponseAdmin Rendre(ResultatIA r) => r.Ok
            ? ReponseAdmin.Bien(new { bien = true, message = r.Message, decision = r.Decision, faits = r.Faits ?? Array.Empty<string>() })
            : ReponseAdmin.Erreur(r.Motif switch { "fermee" or "restriction-indisponible" => 503, "decision" => 404, "verdict" => 400, _ => 409 }, r.Motif, r.Message);

        /// <summary>Une décision vue du panel : le texte d'un message privé est caché (il se lit dans le détail, avec son droit).</summary>
        private static object Vue(DecisionIA d, bool texte) => new
        {
            d.Id, d.Quand, d.Message, d.Source, d.Compte, d.DiscordId, d.Nom, Texte = d.Prive && !texte ? "" : d.Texte, d.Prive, d.Niveau,
            d.Categorie, d.Confiance, Actions = d.Actions.Split(',', StringSplitOptions.RemoveEmptyEntries), d.Minutes, d.Motif, d.Modele,
            d.Statut, d.Raison, d.Appliquees, d.Verdict, d.VerdictPar, d.VerdictLe, d.Note, d.LeveeLe, d.LeveePar,
            AValider = d.Statut == "decide" && d.Niveau >= 2 && d.LeveeLe.Length == 0 && d.Verdict.Length == 0,
        };

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (ModerationApi.Magasin is not { } magasin) return Fermee();
            var q = Requete(d.Requete);

            if (m.Length == 2 && m[1] == "resume")
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                return _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(new
                {
                    actif = ReglagesModerationIA.EstActive(),
                    chiffres = magasin.Resume(),
                    reglages = Reglables.ToDictionary(k => k, k => { try { return ReglagesServeur.Valeur(k) ?? ""; } catch (Exception) { return ""; } }),
                    port = ModuleModerationIA.Ecouteur?.Port ?? 0,
                }));
            }

            if (m.Length == 2 && m[1] == "decisions")
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                string quoi = q.TryGetValue("quoi", out var v) ? v : "";
                return _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(new
                {
                    decisions = magasin.Decisions(quoi, N(q, "compte"), N(q, "avant"), (int)Math.Clamp(N(q, "combien") is > 0 and var c ? c : 100, 1, 500))
                        .Select(x => Vue(x, false)).ToList(),
                }));
            }

            if (m.Length >= 3 && m[1] == "decisions" && long.TryParse(m[2], out long id))
            {
                var dec = magasin.Decision(id);
                if (m.Length == 3)
                {
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    if (dec == null) return ReponseAdmin.Erreur(404, "decision", TextesModerationIA.Get("fr", TextesModerationIA.DecisionIntrouvable));
                    object Detail(bool texte) => new { decision = Vue(dec, texte), taches = magasin.TachesDe(id) };
                    if (!dec.Prive) return _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(Detail(true)));
                    // Le texte d'un message privé signalé : avec son droit, et la lecture est notée [S7.26].
                    return await _api.GesteAsync(d, DroitPrives, "mjia.lire_prive", "décision " + id, new { decision = id },
                        (_, _) => Task.FromResult(ReponseAdmin.Bien(Detail(true))), sansDeuxieme: true);
                }
                if (m.Length == 4 && methode != "POST") return ApiAdmin.MauvaiseMethode();
                if (m.Length == 4 && dec == null) return ReponseAdmin.Erreur(404, "decision", TextesModerationIA.Get("fr", TextesModerationIA.DecisionIntrouvable));
                if (m.Length == 4 && m[3] == "lever")
                {
                    string motif = ApiAdmin.Texte(d.Corps, "motif");
                    return await _api.GesteAsync(d, DroitLire, "mjia.lever", "décision " + id, new { decision = id, motif },
                        (compte, nom) => Task.FromResult(Rendre(ModerationApi.Lever(id, $"{nom} (compte {compte})", motif))),
                        compteCible: dec!.Compte);
                }
                if (m.Length == 4 && m[3] == "verdict")
                {
                    string verdict = ApiAdmin.Texte(d.Corps, "verdict"), note = ApiAdmin.Texte(d.Corps, "note");
                    return await _api.GesteAsync(d, DroitLire, "mjia.verdict", "décision " + id, new { decision = id, verdict },
                        (compte, nom) => Task.FromResult(Rendre(ModerationApi.Juger(id, verdict, $"{nom} (compte {compte})", note))),
                        compteCible: dec!.Compte);
                }
            }
            return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
        }
    }
}
