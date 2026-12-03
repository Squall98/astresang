using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.StaffDuJeu
{
    /// <summary>
    /// Les routes <c>/admin/v1/noms/…</c> (étape DP-20), avec « Régler le serveur » :
    /// <c>GET noms</c> (les listes et ce qui ressemble au staff aujourd'hui) et <c>POST noms/essayer</c>
    /// <c>{nom, login}</c>, qui dit si ce nom serait accepté à la création, et pourquoi. Les listes se changent par
    /// <c>PUT reglages</c> : ce sont des réglages, avec leur historique.
    /// </summary>
    internal sealed class RoutesNoms
    {
        public const string Droit = DroitsStaff.ServeurRegler;

        private readonly ApiAdmin _api;

        public RoutesNoms(ApiAdmin api) => _api = api;

        public Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (m.Length == 1)
                return Task.FromResult(methode == "GET" ? _api.Lecture(d, Droit, _ => Lire()) : ApiAdmin.MauvaiseMethode());
            if (m.Length == 2 && m[1] == "existants")
                return Task.FromResult(methode == "GET" ? _api.Lecture(d, Droit, _ => Existants()) : ApiAdmin.MauvaiseMethode());
            if (m.Length == 2 && m[1] == "essayer")
                return Task.FromResult(methode == "POST" ? _api.Lecture(d, Droit, _ => Essayer(d)) : ApiAdmin.MauvaiseMethode());
            return Task.FromResult(ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas."));
        }

        private static ReponseAdmin Lire()
        {
            var l = NomsInterdits.Actuelles();
            return ReponseAdmin.Bien(new
            {
                interdits = l.Interdits,
                passeDroits = l.PasseDroits.Select(p => new { nom = p.Nom, login = p.Login }),
                motsDuChat = l.MotsDuChat.Count,
                nomsDuStaff = l.NomsDuStaff.Select(n => n.Nom).Distinct().OrderBy(n => n),
                formeDuJeu = l.FormeDuJeu,
                marque = StaffEnJeu.Marque(),
                couleur = StaffEnJeu.Couleur(),   // étape DP-41 : la couleur que le mod pose sur la marque (vide : sans)
            });
        }

        /// <summary>Les personnages déjà créés que les règles refuseraient aujourd'hui (D1b-130, INV-376) : lecture seule.</summary>
        private static ReponseAdmin Existants()
        {
            var refuses = NomsInterdits.Existants();
            return ReponseAdmin.Bien(new
            {
                noms = refuses.Select(x => new { personnage = x.Personnage, compte = x.Compte, nom = x.Nom, motif = x.Refus.Motif, mot = x.Refus.Mot }),
            });
        }

        private ReponseAdmin Essayer(DemandeAdmin d)
        {
            string nom = ApiAdmin.Texte(d.Corps, "nom").Trim();
            string login = ApiAdmin.Texte(d.Corps, "login").Trim();
            if (nom.Length == 0) return ReponseAdmin.Erreur(400, "nom", TextesStaffEnJeu.Get(TextesStaffEnJeu.NomQuel));
            long compte = login.Length > 0 ? _api.ComptesAdmin.CompteDuLogin(login) : 0;
            var r = NomsInterdits.Juger(nom, login, compte, NomsInterdits.Actuelles());
            return ReponseAdmin.Bien(new
            {
                nom,
                permis = r == null,
                motif = r?.Motif ?? "",
                message = r?.Message ?? TextesStaffEnJeu.Get(TextesStaffEnJeu.NomAccepte),
                mot = r?.Mot ?? "",
            });
        }
    }
}
