using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.Actualites
{
    /// <summary>
    /// Les routes <c>/admin/v1/actualites/…</c> (étape DP-18), toutes au droit « Publier une actualité ou un patchlog »
    /// (<c>actualites.publier</c>), chaque geste noté au journal du staff :
    /// <list type="bullet">
    /// <item><c>GET</c> : tous les textes (brouillons compris), et si Discord est permis ici ;</item>
    /// <item><c>POST</c> <c>{id, genre, titre, resume, corps, version}</c> : écrire (id 0) ou corriger ;</item>
    /// <item><c>GET {n}</c> ; <c>POST {n}/publier</c> <c>{discord}</c> ; <c>POST {n}/retirer</c> (jamais effacé).</item>
    /// </list>
    /// Côté site (sans session) : <see cref="Site"/>, appelé par <c>RoutesSite</c> : <c>GET /site/v1/actualites</c>
    /// (<c>?genre=notes&amp;max=5</c>) et <c>GET /site/v1/actualites/{n}</c>, les textes publiés seulement.
    /// </summary>
    internal sealed class RoutesActualites
    {
        internal const string Droit = "actualites.publier";

        private readonly ApiAdmin _api;

        public RoutesActualites(ApiAdmin api) => _api = api;

        private static ReponseAdmin Ferme() => ReponseAdmin.Erreur(503, "actualites", TextesActualites.Fr(TextesActualites.Ferme));
        private static ReponseAdmin Absente() => ReponseAdmin.Erreur(404, "actualite", TextesActualites.Fr(TextesActualites.Absente));
        private static ReponseAdmin Refus(ResultatActualite r) => ReponseAdmin.Erreur(400, "actualite", r.Message);

        private static ReponseAdmin Rendu(ResultatActualite r)
            => r.Ok ? ReponseAdmin.Bien(new { bien = true, actualite = ServiceActualites.VuePanel(r.Actualite!), discord = r.Discord }) : Refus(r);

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (ServiceActualites.Magasin is not { } magasin) return Ferme();

            if (m.Length == 1)
            {
                if (methode == "GET")
                    return _api.Lecture(d, Droit, _ => ReponseAdmin.Bien(new
                    {
                        actualites = magasin.Derniers(200, false).Select(ServiceActualites.VuePanel).ToList(),
                        publiees = magasin.Compter(true),
                        total = magasin.Compter(),
                        discordPermis = ServiceActualites.DiscordPermis(),
                    }));
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();

                long id = ApiAdmin.Nombre(d.Corps, "id");
                string titre = ApiAdmin.Texte(d.Corps, "titre");
                return await _api.GesteAsync(d, Droit, id > 0 ? "actualite.corriger" : "actualite.ecrire", id > 0 ? "actualite " + id : "",
                    new { id, genre = ApiAdmin.Texte(d.Corps, "genre"), titre }, (_, nom) => Task.FromResult(Rendu(ServiceActualites.Ecrire(
                        id, ApiAdmin.Texte(d.Corps, "genre"), titre, ApiAdmin.Texte(d.Corps, "resume"), ApiAdmin.Texte(d.Corps, "corps"),
                        ApiAdmin.Texte(d.Corps, "version"), nom))));
            }

            if (!long.TryParse(m[1], out long numero) || numero <= 0)
                return ReponseAdmin.Erreur(404, "route", TextesActualites.Fr(TextesActualites.RouteAbsente));
            var a = magasin.Lire(numero);
            if (a == null) return Absente();

            if (m.Length == 2)
                return methode != "GET" ? ApiAdmin.MauvaiseMethode()
                    : _api.Lecture(d, Droit, _ => ReponseAdmin.Bien(new { actualite = ServiceActualites.VuePanel(a), discordPermis = ServiceActualites.DiscordPermis() }));

            if (m.Length == 3 && m[2] == "publier")
            {
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                bool discord = ApiAdmin.Booleen(d.Corps, "discord");
                return await _api.GesteAsync(d, Droit, "actualite.publier", "actualite " + numero, new { numero, a.Titre, discord },
                    async (_, nom) => Rendu(await ServiceActualites.PublierAsync(numero, nom, discord)));
            }

            if (m.Length == 3 && m[2] == "retirer")
            {
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                return await _api.GesteAsync(d, Droit, "actualite.retirer", "actualite " + numero, new { numero, a.Titre },
                    (_, nom) => Task.FromResult(Rendu(ServiceActualites.Retirer(numero, nom))));
            }

            return ReponseAdmin.Erreur(404, "route", TextesActualites.Fr(TextesActualites.RouteAbsente));
        }

        /// <summary>Ce que le site et le launcher lisent sans compte : les textes publiés, rien sur le staff.</summary>
        internal static class Site
        {
            /// <summary>Vrai si la route est à nous (<c>actualites</c> ou <c>actualites/{n}</c>).</summary>
            public static bool Concerne(string chemin)
                => chemin == "actualites" || chemin.StartsWith("actualites/", StringComparison.Ordinal);

            public static ReponseAdmin Repondre(string methode, string chemin, string requete)
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                if (ServiceActualites.Magasin is not { } magasin) return Ferme();

                if (chemin == "actualites")
                {
                    var q = Requete(requete);
                    string genre = q.TryGetValue("genre", out var g) && GenreActualite.Tous.Contains(g) ? g : "";
                    int max = q.TryGetValue("max", out var mx) && int.TryParse(mx, out int n) ? n : ServiceActualites.ParPage;
                    var derniereNote = magasin.Derniers(1, true, GenreActualite.Notes).FirstOrDefault();
                    return ReponseAdmin.Bien(new
                    {
                        actualites = ServiceActualites.Publiees(genre, max),
                        derniereNote = derniereNote == null ? null : ServiceActualites.VuePublique(derniereNote),
                    });
                }

                string reste = chemin["actualites/".Length..];
                if (!long.TryParse(reste, out long id) || id <= 0) return ReponseAdmin.Erreur(404, "route", TextesActualites.Fr(TextesActualites.RouteAbsente));
                var a = magasin.Lire(id);
                return a is { Publiee: true } ? ReponseAdmin.Bien(new { actualite = ServiceActualites.VuePublique(a) }) : Absente();
            }

            private static Dictionary<string, string> Requete(string requete)
            {
                var q = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var morceau in (requete ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int egal = morceau.IndexOf('=');
                    if (egal <= 0) continue;
                    q[Uri.UnescapeDataString(morceau[..egal])] = Uri.UnescapeDataString(morceau[(egal + 1)..]);
                }
                return q;
            }
        }
    }
}
