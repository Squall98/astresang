using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.SignalementsDuJeu
{
    /// <summary>
    /// Les routes <c>/admin/v1/signalements/…</c> (étape DP-22, cahier 5.7), toutes au droit « Appliquer un malus »
    /// (le staff qui juge est celui qui sanctionne) :
    /// <list type="bullet">
    /// <item><c>GET</c> (<c>?etat=nouveau</c>) : les derniers, avec la fiabilité des deux côtés ;</item>
    /// <item><c>GET {n}</c> : le signalement, ses messages joints (sans les messages privés), la marche proposée par le barème,
    /// les autres signalements des deux comptes ;</item>
    /// <item><c>GET {n}/prives</c> : les messages privés joints, un geste au droit « Lire les messages privés », noté au journal du staff ;</item>
    /// <item><c>POST {n}/juger</c> : fondé, non fondé ou abusif, et la sanction s'il y en a une (droit de bannir pour un bannissement) ;</item>
    /// <item><c>GET compte/{n}</c> : la fiabilité d'un compte, comme auteur et comme cible (fiche du compte).</item>
    /// </list>
    /// Côté site : <see cref="Site"/>, appelé par <c>RoutesSite</c> (<c>GET</c> et <c>POST /site/v1/signalements</c>).
    /// </summary>
    internal sealed class RoutesSignalements
    {
        internal const string DroitPrives = "messages.lire_prives";

        private readonly ApiAdmin _api;

        public RoutesSignalements(ApiAdmin api) => _api = api;

        private static ReponseAdmin Absent() => ReponseAdmin.Erreur(503, "signalements", TextesSignalements.Get("fr", TextesSignalements.JugerFerme));

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (ServiceSignalements.Magasin is not { } magasin) return Absent();

            if (m.Length == 1)
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                var q = Requete(d.Requete);
                string etat = q.TryGetValue("etat", out var e) ? e : "";
                return _api.Lecture(d, DroitsStaff.SanctionsAppliquer, _ =>
                    ReponseAdmin.Bien(new
                    {
                        signalements = magasin.Derniers(200, etat).Select(s => ServiceSignalements.Vue(s, magasin)).ToList(),
                        aTraiter = magasin.Compter(EtatSignalement.Nouveau),
                        parJour = (int)Math.Max(1, ReglagesServeur.Entier(ReglagesSignalements.ParJour)),
                        total = magasin.Compter(),
                    }));
            }

            if (m.Length == 3 && m[1] == "compte" && long.TryParse(m[2], out long duCompte))
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                return _api.Lecture(d, DroitsStaff.ComptesConsulter, _ => ReponseAdmin.Bien(new
                {
                    compte = duCompte,
                    commeAuteur = ServiceSignalements.Fiabilite(duCompte, true),
                    commeCible = ServiceSignalements.Fiabilite(duCompte, false),
                    envoyes = magasin.DeLAuteur(duCompte, 20).Select(s => ServiceSignalements.Vue(s, magasin)).ToList(),
                    recus = magasin.ContreLeCompte(duCompte, 20).Select(s => ServiceSignalements.Vue(s, magasin)).ToList(),
                }));
            }

            if (!long.TryParse(m[1], out long numero)) return ReponseAdmin.Erreur(404, "route", TextesSignalements.Get("fr", TextesSignalements.RouteAbsente));
            var s = magasin.Lire(numero);
            if (s == null) return ReponseAdmin.Erreur(404, "signalement", TextesSignalements.Get("fr", TextesSignalements.JugerAbsent));

            if (m.Length == 2)
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                return _api.Lecture(d, DroitsStaff.SanctionsAppliquer, staff => Fiche(magasin, s, staff));
            }

            if (m.Length == 3 && m[2] == "prives")
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                return await _api.GesteAsync(d, DroitPrives, "signalement.lire_prives", "signalement " + numero,
                    new { signalement = numero, comptes = new[] { s.CompteAuteur, s.CompteCible } },
                    (_, _) => Task.FromResult(ReponseAdmin.Bien(new { messages = magasin.Messages(numero).Where(l => l.Prive).Select(VueMessage).ToList() })));
            }

            if (m.Length == 3 && m[2] == "juger")
            {
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                string decision = ApiAdmin.Texte(d.Corps, "decision");
                string note = ApiAdmin.Texte(d.Corps, "note");
                string type = ApiAdmin.Texte(d.Corps, "type").Trim();
                string motif = ApiAdmin.Texte(d.Corps, "motif");
                bool bannit = type.Length > 0 && (ServiceSanctions.Magasin?.Type(type)?.EstUnBannissement ?? false);
                string droit = bannit ? RoutesSanctions.DroitBannir : DroitsStaff.SanctionsAppliquer;
                return await _api.GesteAsync(d, droit, type.Length > 0 ? "signalement.juger_sanctionner" : "signalement.juger",
                    "signalement " + numero, new { signalement = numero, decision, type, compte = s.CompteCible },
                    (staff, nom) =>
                    {
                        var r = ServiceSignalements.Juger(numero, decision, note, staff, $"{nom} (compte {staff})", type, motif);
                        return Task.FromResult(r.Ok
                            ? ReponseAdmin.Bien(new { signalement = ServiceSignalements.Vue(r.Signalement!, magasin), sanction = r.Sanction?.Id ?? 0 })
                            : ReponseAdmin.Erreur(r.Motif switch { "deja" => 409, "signalement" => 404, "signalements" or "base" => 503, _ => 400 }, r.Motif, r.Message));
                    },
                    // Le rang ne compte que pour sanctionner : juger un signalement contre un membre du staff reste permis.
                    compteCible: type.Length > 0 ? s.CompteCible : 0);
            }

            return ReponseAdmin.Erreur(404, "route", TextesSignalements.Get("fr", TextesSignalements.RouteAbsente));
        }

        private ReponseAdmin Fiche(MagasinSignalements magasin, Signalement s, long staff)
        {
            var messages = magasin.Messages(s.Id);
            object? proposition = null;
            List<object> types = new();
            if (ServiceSanctions.Magasin is { } sanctions)
            {
                var p = ServiceSanctions.Proposer(s.CompteCible);
                proposition = new { type = p.Type?.Code ?? "", nom = p.Type?.Nom ?? "", raison = p.Raison };
                types = sanctions.Types().Where(t => t.Actif)
                    .Select(t => (object)new { code = t.Code, nom = t.Nom, niveau = t.Niveau, bannissement = t.EstUnBannissement, effets = t.Effets() })
                    .ToList();
            }
            return ReponseAdmin.Bien(new
            {
                signalement = ServiceSignalements.Vue(s, magasin),
                messages = messages.Where(l => !l.Prive).Select(VueMessage).ToList(),
                prives = messages.Count(l => l.Prive),
                peutLirePrives = _api.ComptesAdmin.A(staff, DroitPrives),
                proposition,
                types,
                autresContreLaCible = magasin.ContreLeCompte(s.CompteCible, 11).Where(x => x.Id != s.Id).Take(10)
                    .Select(x => ServiceSignalements.Vue(x, magasin)).ToList(),
                autresDeLAuteur = magasin.DeLAuteur(s.CompteAuteur, 11).Where(x => x.Id != s.Id).Take(10)
                    .Select(x => ServiceSignalements.Vue(x, magasin)).ToList(),
            });
        }

        private static object VueMessage(MessageJoint l) => new
        {
            n = l.N,
            quand = l.Quand,
            compte = l.Compte,
            nom = l.Nom,
            canal = l.Canal,
            nomCanal = ChatDuJeu.CanauxChat.Nom(l.Canal),
            texte = l.Texte,
            cibleNom = l.CibleNom,
            etat = l.Etat,
        };

        private static Dictionary<string, string> Requete(string? requete)
        {
            var r = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string paire in (requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int i = paire.IndexOf('=');
                if (i <= 0) continue;
                r[Uri.UnescapeDataString(paire[..i])] = Uri.UnescapeDataString(paire[(i + 1)..].Replace('+', ' '));
            }
            return r;
        }

        // ─── Le site ────────────────────────────────────────────────────────────────────────

        /// <summary>Les routes du site, pour un compte connecté : ses signalements, et en envoyer un.</summary>
        internal static class Site
        {
            public static ReponseAdmin Lire(long compte) => ReponseAdmin.Bien(ServiceSignalements.PourLeJoueur(compte));

            public static ReponseAdmin Envoyer(long compte, string corps)
            {
                string lieu = ApiAdmin.Texte(corps, "lieu");
                var r = ServiceSignalements.Deposer(new DemandeSignalement(SourceSignalement.Site,
                    LieuSignalement.Tous.Contains(lieu) && lieu != LieuSignalement.Commande ? lieu : LieuSignalement.Autre,
                    compte, 0, ApiAdmin.Texte(corps, "pseudo"), ApiAdmin.Texte(corps, "cible"), ApiAdmin.Texte(corps, "raison")), "fr");
                return r.Ok
                    ? ReponseAdmin.Bien(new { id = r.Id, restants = r.Restants, messages = r.Messages, message = r.Message })
                    : ReponseAdmin.Erreur(r.Motif switch { "limite" => 429, "joueur" => 404, "deja" => 409, "signalements" => 503, _ => 400 }, r.Motif, r.Message);
            }
        }
    }
}
