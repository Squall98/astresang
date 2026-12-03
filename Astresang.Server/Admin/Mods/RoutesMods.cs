using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.ModsDuJeu
{
    /// <summary>
    /// Les routes <c>/admin/v1/mods/…</c> (étape DP-30), pour la page « Mods autorisés et fichiers interdits » du panel :
    /// <list type="bullet">
    /// <item><c>GET mods</c> (« Consulter les comptes ») : les deux listes lues comme le launcher les lit, leur révision,
    /// les comptes au badge « suspect » et le nombre de signaux à classer.</item>
    /// <item><c>GET mods/signaux?compte=&amp;type=&amp;etat=&amp;n=&amp;avant=</c> (« Consulter les comptes ») : les signaux reçus.</item>
    /// <item><c>POST mods/signaux/{id}/classer</c> (« Appliquer une sanction ») : le staff a vu ; le badge tombe quand
    /// tout est classé. Noté au journal du staff.</item>
    /// <item><c>POST mods/essayer</c> <c>{fichier, empreinte}</c> (« Consulter les comptes ») : ce que le contrôle dirait
    /// de ce fichier (mod autorisé, fichier interdit, ou mod inconnu).</item>
    /// </list>
    /// Les listes se changent par <c>PUT reglages</c> (<c>controle.mods_autorises</c>, <c>controle.fichiers_interdits</c>) :
    /// ce sont des réglages, avec leur historique et le droit « Régler le serveur ».
    /// </summary>
    internal sealed class RoutesMods
    {
        public const string DroitLire = DroitsStaff.ComptesConsulter;
        public const string DroitClasser = DroitsStaff.SanctionsAppliquer;

        private readonly ApiAdmin _api;

        public RoutesMods(ApiAdmin api) => _api = api;

        private static ReponseAdmin Absent() => ReponseAdmin.Erreur(503, "controle", "Le contrôle du jeu n'est pas ouvert sur ce serveur.");

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (m.Length == 1)
                return methode == "GET" ? _api.Lecture(d, DroitLire, _ => Lire()) : ApiAdmin.MauvaiseMethode();

            if (m.Length == 2 && m[1] == "essayer")
                return methode == "POST" ? _api.Lecture(d, DroitLire, _ => Essayer(d)) : ApiAdmin.MauvaiseMethode();

            if (ServiceControle.Magasin is not { } magasin) return Absent();

            if (m.Length == 2 && m[1] == "signaux")
            {
                if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                var q = Requete(d.Requete);
                long compte = q.TryGetValue("compte", out var c) && long.TryParse(c, out long cc) ? cc : 0;
                string type = q.TryGetValue("type", out var t) && TypeSignal.Connu(t) ? t : "";
                string etat = q.TryGetValue("etat", out var e) && (e == EtatSignal.Nouveau || e == EtatSignal.Classe) ? e : "";
                int n = q.TryGetValue("n", out var nn) && int.TryParse(nn, out int ni) ? ni : 100;
                long avant = q.TryGetValue("avant", out var a) && long.TryParse(a, out long av) ? av : 0;
                return _api.Lecture(d, DroitLire, _ =>
                {
                    var liste = magasin.Liste(compte, type, etat, n, avant);
                    return ReponseAdmin.Bien(new
                    {
                        signaux = liste.Select(s => ServiceControle.Vue(s, _api.ComptesAdmin.Nom)).ToList(),
                        suivant = liste.Count == Math.Clamp(n, 1, 500) ? liste[^1].Id : (long?)null,
                        badge = compte > 0 && magasin.ABadge(compte),
                    });
                });
            }

            if (m.Length == 4 && m[1] == "signaux" && m[3] == "classer" && long.TryParse(m[2], out long id))
            {
                if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                var s = magasin.Un(id);
                if (s == null) return ReponseAdmin.Erreur(404, "signal", "Ce signal n'existe pas.");
                return await _api.GesteAsync(d, DroitClasser, "controle.classer", "signal " + id, new { s.Compte, s.Type, s.Fichier },
                    (staff, nom) =>
                    {
                        bool fait = magasin.Classer(id, $"{nom} (compte {staff})", DateTime.UtcNow);
                        return Task.FromResult(fait
                            ? ReponseAdmin.Bien(new { bien = true, badge = magasin.ABadge(s.Compte) })
                            : ReponseAdmin.Erreur(409, "deja", "Ce signal est déjà classé."));
                    });
            }

            return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
        }

        private ReponseAdmin Lire()
        {
            var l = ListesControle.Actuelles();
            var magasin = ServiceControle.Magasin;
            return ReponseAdmin.Bien(new
            {
                revision = l.Revision,
                modsAutorises = l.ModsAutorises.Select(Entree).ToList(),
                fichiersInterdits = l.FichiersInterdits.Select(Entree).ToList(),
                cleMods = ReglagesMods.ModsAutorises,
                cleInterdits = ReglagesMods.FichiersInterdits,
                ouvert = magasin != null,
                aClasser = magasin?.CompterEtat(EtatSignal.Nouveau) ?? 0,
                badges = magasin?.Badges().Select(b => new { compte = b.Compte, nomCompte = _api.ComptesAdmin.Nom(b.Compte), signaux = b.Signaux, dernier = b.Dernier }).ToList()
                         ?? new(),
                types = TypeSignal.Tous.Select(t => new { id = t, nom = TextesControle.Get(null, TextesControle.NomType(t)), badge = TypeSignal.PoseBadge(t) }).ToList(),
            });
        }

        private static object Entree(EntreeListe e) => new { nom = e.Nom, empreinte = e.Empreinte, commentaire = e.Commentaire };

        private static ReponseAdmin Essayer(DemandeAdmin d)
        {
            string fichier = ApiAdmin.Texte(d.Corps, "fichier").Trim();
            string empreinte = ApiAdmin.Texte(d.Corps, "empreinte").Trim();
            if (fichier.Length == 0) return ReponseAdmin.Erreur(400, "fichier", "Quel fichier ?");
            var l = ListesControle.Actuelles();
            var vu = new FichierVu(fichier, empreinte);
            var interdit = l.Interdit(vu);
            bool estMod = fichier.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            string verdict = interdit != null ? "interdit" : !estMod ? "libre" : l.ModAutorise(vu) ? "autorise" : "inconnu";
            return ReponseAdmin.Bien(new
            {
                fichier,
                verdict,
                ligne = interdit == null ? null : Entree(interdit),
            });
        }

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
    }
}
