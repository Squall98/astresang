using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>
    /// Les routes <c>/admin/v1/evenements/…</c> (étape DP-33), chaque geste noté au journal du staff :
    /// <list type="bullet">
    /// <item><c>GET</c> (droit <c>evenements.gerer</c> ou <c>annonces.diffuser</c>) : les modèles et leur formulaire, les
    /// événements en cours, programmés et finis, les annonces programmées, l'heure du serveur, si Discord est permis ici ;</item>
    /// <item><c>POST</c> <c>{modele, titre, parametres:{…}, debut, dureeMinutes, annonce}</c> (droit du modèle) : lancer
    /// (début vide) ou programmer ; <c>POST {n}/arreter</c> : arrêter ou annuler ;</item>
    /// <item><c>POST annonces</c> <c>{texte, quand, jeu, discord}</c> et <c>POST annonces/{n}/annuler</c> (droit
    /// <c>annonces.diffuser</c>) : le planificateur d'annonces.</item>
    /// </list>
    /// Côté site (sans session) : <see cref="Site"/>, appelé par <c>RoutesSite</c> : <c>GET /site/v1/evenements</c>, les
    /// événements annoncés seulement (une surprise n'y est jamais).
    /// </summary>
    internal sealed class RoutesEvenements
    {
        internal const string Droit = "evenements.gerer";

        private readonly ApiAdmin _api;

        public RoutesEvenements(ApiAdmin api) => _api = api;

        private static ReponseAdmin Ferme() => ReponseAdmin.Erreur(503, "evenements", TextesEvenements.Fr(TextesEvenements.ErreurFerme));
        private static ReponseAdmin RouteAbsente() => ReponseAdmin.Erreur(404, "route", TextesEvenements.Fr(TextesEvenements.ErreurRoute));

        private static ReponseAdmin Rendu(ResultatEvenement r) => r.Ok
            ? ReponseAdmin.Bien(new
            {
                bien = true,
                evenement = r.Evenement == null ? null : ServiceEvenements.VuePanel(r.Evenement),
                annonce = r.Annonce == null ? null : ServiceEvenements.VueAnnonce(r.Annonce),
            })
            : ReponseAdmin.Erreur(400, "evenement", r.Message);

        /// <summary>Les paramètres du formulaire : un objet de textes (un nombre tapé est pris comme texte).</summary>
        internal static Dictionary<string, string> Parametres(string json)
        {
            var p = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("parametres", out var o)
                    && o.ValueKind == JsonValueKind.Object)
                    foreach (var v in o.EnumerateObject())
                        p[v.Name] = v.Value.ValueKind == JsonValueKind.String ? v.Value.GetString() ?? "" : v.Value.GetRawText();
            }
            catch (JsonException) { }
            return p;
        }

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (ServiceEvenements.Magasin is not { } magasin) return Ferme();

            if (m.Length == 1)
            {
                if (methode == "GET")
                {
                    // Lire : qui gère les événements, ou qui diffuse les annonces.
                    string droitLecture = _api.ADroit(d, Droit) ? Droit : DroitsStaff.AnnoncesDiffuser;
                    return _api.Lecture(d, droitLecture, _ => ReponseAdmin.Bien(new
                    {
                        modeles = ModelesEvenements.Tous.Select(ServiceEvenements.VueModele).ToList(),
                        enCours = magasin.Evenements(EtatEvenement.EnCours).Select(ServiceEvenements.VuePanel).ToList(),
                        programmes = magasin.Evenements(EtatEvenement.Programme).Select(ServiceEvenements.VuePanel).ToList(),
                        termines = magasin.Termines(20).Select(ServiceEvenements.VuePanel).ToList(),
                        annonces = magasin.Annonces(0, 50).Select(ServiceEvenements.VueAnnonce).ToList(),
                        maintenant = ServiceEvenements.Maintenant,
                        fuseau = ServiceEvenements.Fuseau().Id,
                        discordPermis = ServiceEvenements.DiscordPermis(),
                    }));
                }
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();

                string cle = ApiAdmin.Texte(d.Corps, "modele");
                var modele = ModelesEvenements.Trouver(cle);
                string titre = ApiAdmin.Texte(d.Corps, "titre");
                string debut = ApiAdmin.Texte(d.Corps, "debut");
                long duree = ApiAdmin.Nombre(d.Corps, "dureeMinutes");
                bool annonce = ApiAdmin.Booleen(d.Corps, "annonce");
                var parametres = Parametres(d.Corps);
                return await _api.GesteAsync(d, modele?.Droit ?? Droit, debut.Trim().Length == 0 ? "evenement.lancer" : "evenement.programmer", titre,
                    new { modele = cle, titre, parametres, debut, dureeMinutes = duree, annonce },
                    async (_, nom) => Rendu(await ServiceEvenements.ProgrammerAsync(cle, titre, parametres, debut, duree, annonce, nom)));
            }

            if (m[1] == "annonces")
            {
                if (m.Length == 2)
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    string texte = ApiAdmin.Texte(d.Corps, "texte");
                    string quand = ApiAdmin.Texte(d.Corps, "quand");
                    bool jeu = ApiAdmin.Booleen(d.Corps, "jeu"), discord = ApiAdmin.Booleen(d.Corps, "discord");
                    return await _api.GesteAsync(d, DroitsStaff.AnnoncesDiffuser, "annonce.programmer", "", new { texte, quand, jeu, discord },
                        async (_, nom) => Rendu(await ServiceEvenements.ProgrammerAnnonceAsync(texte, quand, jeu, discord, nom)));
                }
                if (m.Length == 4 && m[3] == "annuler" && long.TryParse(m[2], out long na) && na > 0)
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    return await _api.GesteAsync(d, DroitsStaff.AnnoncesDiffuser, "annonce.annuler", "annonce " + na, new { numero = na },
                        (_, _) => Task.FromResult(Rendu(ServiceEvenements.AnnulerAnnonce(na))));
                }
                return RouteAbsente();
            }

            if (!long.TryParse(m[1], out long numero) || numero <= 0) return RouteAbsente();
            var e = magasin.LireEvenement(numero);
            if (e == null) return ReponseAdmin.Erreur(404, "evenement", TextesEvenements.Fr(TextesEvenements.ErreurAbsent));

            if (m.Length == 2)
                return methode != "GET" ? ApiAdmin.MauvaiseMethode()
                    : _api.Lecture(d, Droit, _ => ReponseAdmin.Bien(new { evenement = ServiceEvenements.VuePanel(e) }));

            if (m.Length == 3 && m[2] == "arreter")
            {
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                string droit = ModelesEvenements.Trouver(e.Modele)?.Droit ?? Droit;
                return await _api.GesteAsync(d, droit, e.Etat == EtatEvenement.Programme ? "evenement.annuler" : "evenement.arreter",
                    "evenement " + numero, new { numero, e.Titre },
                    async (_, nom) => Rendu(await ServiceEvenements.ArreterAsync(numero, nom)));
            }

            return RouteAbsente();
        }

        /// <summary>Ce que le site lit sans compte : les événements annoncés, rien sur le staff, jamais une surprise.</summary>
        internal static class Site
        {
            public static bool Concerne(string chemin) => chemin == "evenements";

            public static ReponseAdmin Repondre(string methode, string chemin)
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                if (ServiceEvenements.Magasin == null) return Ferme();
                var maintenant = ServiceEvenements.Maintenant;
                var publics = ServiceEvenements.Publics(maintenant);
                return ReponseAdmin.Bien(new
                {
                    maintenant,
                    fuseau = ServiceEvenements.Fuseau().Id,
                    enCours = publics.Where(e => e.Etat == EtatEvenement.EnCours).Select(e => ServiceEvenements.VuePublique(e, maintenant)).ToList(),
                    aVenir = publics.Where(e => e.Etat == EtatEvenement.Programme).Select(e => ServiceEvenements.VuePublique(e, maintenant)).ToList(),
                    finis = publics.Where(e => EtatEvenement.Termine(e.Etat)).OrderByDescending(e => e.Fin)
                        .Select(e => ServiceEvenements.VuePublique(e, maintenant)).ToList(),
                });
            }
        }
    }
}
