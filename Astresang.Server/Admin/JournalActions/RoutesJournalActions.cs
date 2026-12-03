using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>
    /// Les routes <c>/admin/v1/actions/…</c> (étape DP-27). La page de la frise et « Annuler cette action » sont à DP-27b ;
    /// ici, ce que la preuve et le panel ont besoin de lire et le déblocage des doublons.
    /// <list type="bullet">
    /// <item><c>GET actions/compte/{n}?depuis=…&amp;jusqua=…</c> : la frise d'un compte (« Consulter les comptes »).</item>
    /// <item><c>GET actions/doublons[?tous=1]</c> : les objets en double, les gelés d'abord.</item>
    /// <item><c>POST actions/doublons/verifier</c> : cherche tout de suite dans toute la base.</item>
    /// <item><c>POST actions/doublons/{n}/lever</c> : le staff a vérifié et débloque (« Sécurité des comptes », geste au journal du staff).</item>
    /// <item>DP-27b : <c>POST actions/annuler/resume {compte, lignes}</c> (le résumé avant validation), <c>POST actions/annuler {compte, lignes}</c>
    /// (« Annuler cette action »), <c>GET|POST actions/compte/{n}/piratage</c> (le mode piratage sur une période),
    /// <c>GET actions/compte/{n}/manquants</c> (ce qui manque chez un voleur).</item>
    /// </list>
    /// </summary>
    internal sealed class RoutesJournalActions
    {
        public const string DroitLire = DroitsStaff.ComptesConsulter;
        public const string DroitLever = DroitsStaff.ComptesSecurite;
        /// <summary>Annuler une action, le mode piratage : « Sécurité des comptes » (récupérer un compte), geste au journal du staff.</summary>
        public const string DroitAnnuler = DroitsStaff.ComptesSecurite;

        private readonly ApiAdmin _api;

        public RoutesJournalActions(ApiAdmin api) => _api = api;

        private static ReponseAdmin Absent() => ReponseAdmin.Erreur(503, "actions", "La frise des actions n'est pas ouverte sur ce serveur.");

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (JournalActions.Magasin is not { } magasin || JournalActions.Doublons is not { } doublons) return Absent();

            if (m.Length == 3 && m[1] == "compte" && long.TryParse(m[2], out long compte) && compte > 0)
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                return _api.Lecture(d, DroitLire, _ =>
                {
                    DateTime? depuis = Date(d, "depuis"), jusqua = Date(d, "jusqua");
                    var lignes = magasin.Frise(compte, depuis, jusqua);
                    return ReponseAdmin.Bien(new { compte, depuis, jusqua, lignes = lignes.Select(Vue).ToList() });
                });
            }

            if (m.Length == 4 && m[1] == "compte" && long.TryParse(m[2], out long victime) && victime > 0 && m[3] == "manquants")
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                return _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(new
                {
                    compte = victime,
                    manquants = magasin.Manquants(victime).Select(x => new { id = x.Id, ligne = x.Ligne, genre = x.Genre, gid = x.Gid, quantite = x.Quantite, kamas = x.Kamas, quand = x.Quand, par = x.Par }).ToList(),
                }));
            }

            // Le mode piratage : une période, tout est coché, le bilan est calculé, un seul bouton [S2.7].
            if (m.Length == 4 && m[1] == "compte" && long.TryParse(m[2], out long pirate) && pirate > 0 && m[3] == "piratage")
            {
                if (JournalActions.Annulation is not { } an) return Absent();
                if (methode == "GET")
                    return _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(VuePlan(an.Piratage(pirate, Date(d, "depuis"), Date(d, "jusqua")))));
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                DateTime? depuis = DateCorps(d.Corps, "depuis"), jusqua = DateCorps(d.Corps, "jusqua");
                return await _api.GesteAsync(d, DroitAnnuler, "frise.piratage", pirate.ToString(CultureInfo.InvariantCulture), new { depuis, jusqua },
                    (staff, nom) => Task.FromResult(Appliquer(an, an.Piratage(pirate, depuis, jusqua), $"{nom} (compte {staff})")));
            }

            // « Annuler cette action » : le résumé (GET-like, en POST pour la liste), puis la validation.
            if (m.Length == 3 && m[1] == "annuler" && m[2] == "resume")
            {
                if (JournalActions.Annulation is not { } an) return Absent();
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                var lignes = Lignes(d.Corps);
                long pour = ApiAdmin.Nombre(d.Corps, "compte");
                return _api.Lecture(d, DroitLire, _ => lignes.Count == 0 || pour <= 0
                    ? ReponseAdmin.Erreur(400, "lignes", "Aucune ligne choisie, ou compte absent.")
                    : ReponseAdmin.Bien(VuePlan(an.Resumer(pour, lignes))));
            }

            if (m.Length == 2 && m[1] == "annuler")
            {
                if (JournalActions.Annulation is not { } an) return Absent();
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                var lignes = Lignes(d.Corps);
                long pour = ApiAdmin.Nombre(d.Corps, "compte");
                if (lignes.Count == 0 || pour <= 0) return ReponseAdmin.Erreur(400, "lignes", "Aucune ligne choisie, ou compte absent.");
                return await _api.GesteAsync(d, DroitAnnuler, "frise.annuler", pour.ToString(CultureInfo.InvariantCulture), new { lignes },
                    (staff, nom) => Task.FromResult(Appliquer(an, an.Resumer(pour, lignes), $"{nom} (compte {staff})")));
            }

            if (m.Length == 2 && m[1] == "doublons")
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                bool tous = Parametre(d, "tous") is "1" or "true";
                return _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(new
                {
                    doublons = magasin.Doublons(!tous).Select(x => new
                    {
                        id = x.Id, uid = x.Uid, gid = x.Gid, lieux = x.Lieux, comptes = Doublons.Liste(x.Comptes).ToList(),
                        vuLe = x.VuLe, leveLe = x.LeveLe, levePar = x.LevePar,
                    }).ToList(),
                }));
            }

            if (m.Length == 3 && m[1] == "doublons" && m[2] == "verifier")
            {
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                return _api.Lecture(d, DroitLire, _ =>
                {
                    var gels = doublons.Verifier();
                    return ReponseAdmin.Bien(new { geles = gels.Select(g => new { uid = g.Uid, gid = g.Gid, comptes = g.Comptes }).ToList() });
                });
            }

            if (m.Length == 4 && m[1] == "doublons" && m[3] == "lever" && long.TryParse(m[2], out long id) && id > 0)
            {
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                return await _api.GesteAsync(d, DroitLever, "doublon.lever", id.ToString(CultureInfo.InvariantCulture), null,
                    (staff, nom) =>
                    {
                        var r = doublons.Lever(id, $"{nom} (compte {staff})");
                        return Task.FromResult(r.Fait
                            ? ReponseAdmin.Bien(new { id, comptes = r.Comptes })
                            : r.Erreur == "absent"
                                ? ReponseAdmin.Erreur(404, "doublon", "Ce doublon n'existe pas.")
                                : ReponseAdmin.Erreur(409, "deja", "Ce doublon est déjà débloqué."));
                    });
            }

            return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
        }

        internal static object Vue(LigneAction l) => new
        {
            id = l.Id, quand = l.Quand, genre = l.Genre, compte = l.Compte, personnage = l.Personnage, ip = l.Ip, appareil = l.Appareil,
            versCompte = l.VersCompte, versPersonnage = l.VersPersonnage, versIp = l.VersIp, versAppareil = l.VersAppareil,
            uid = l.Uid, gid = l.Gid, quantite = l.Quantite, effets = l.Effets, kamas = l.Kamas, details = l.Details,
            restaureeLe = l.RestaureeLe, restaureePar = l.RestaureePar,
        };

        private static ReponseAdmin Appliquer(Annulation an, PlanAnnulation plan, string qui)
        {
            var (fait, erreur) = an.Appliquer(plan, qui);
            return erreur switch
            {
                "" => ReponseAdmin.Bien(VuePlan(fait)),
                "connectes" => ReponseAdmin.Erreur(409, "connectes", "Des comptes concernés sont en jeu : les déconnecter d'abord (Expulser), puis recommencer."),
                _ => ReponseAdmin.Erreur(409, "rien", "Rien à annuler (déjà restauré, ou pas une perte)."),
            };
        }

        internal static object VuePlan(PlanAnnulation p) => new
        {
            victime = p.Victime,
            possible = p.Possible,
            connectes = p.Connectes,
            objets = p.Objets,
            kamasRendus = p.KamasRendus,
            kamasManquants = p.KamasManquants,
            personnages = p.Personnages,
            aSanctionner = p.ASanctionner,
            etapes = p.Etapes.Select(e => new
            {
                ligne = e.Ligne, quand = e.Quand, genre = e.Genre, geste = e.Geste, texte = e.Texte, receveur = e.Receveur,
                source = e.CompteSource, lieu = e.LieuSource, uid = e.Uid, gid = e.Gid, quantite = e.Quantite, kamas = e.Kamas, manquants = e.KamasManquants,
            }).ToList(),
        };

        private static List<long> Lignes(string corps)
        {
            var l = new List<long>();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(corps) ? "{}" : corps);
                if (doc.RootElement.TryGetProperty("lignes", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var x in a.EnumerateArray())
                        if (x.TryGetInt64(out long n) && n > 0) l.Add(n);
            }
            catch (System.Text.Json.JsonException) { }
            return l.Distinct().Take(5000).ToList();
        }

        private static DateTime? DateCorps(string corps, string champ)
            => ApiAdmin.Texte(corps, champ) is { Length: > 0 } s && DateTime.TryParse(s, CultureInfo.InvariantCulture,
                   DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var v) ? v : null;

        private static string? Parametre(DemandeAdmin d, string nom)
        {
            foreach (string morceau in (d.Requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2 && kv[0] == nom) return Uri.UnescapeDataString(kv[1].Replace('+', ' '));
            }
            return null;
        }

        private static DateTime? Date(DemandeAdmin d, string nom)
            => Parametre(d, nom) is { Length: > 0 } s && DateTime.TryParse(s, CultureInfo.InvariantCulture,
                   DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var v) ? v : null;
    }
}
