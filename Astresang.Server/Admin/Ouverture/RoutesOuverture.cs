using System;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Ajouts.Mondes;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.OuvertureDuServeur
{
    /// <summary>
    /// Les routes <c>/admin/v1/ouverture/…</c> (étape DP-17) [2.11, 2.5] :
    /// <c>GET ouverture</c> (l'état, les chiffres, la liste blanche, les pseudos réservés) et
    /// <c>POST ouverture/liste-blanche</c> <c>{login, ajouter}</c>, qui donne ou retire le rôle Bêta-testeur.
    /// Les deux avec « Gérer la liste blanche ». L'état, le plafond, le message et les pseudos se changent
    /// par <c>PUT reglages</c> : ce sont des réglages, avec leur historique.
    /// </summary>
    internal sealed class RoutesOuverture
    {
        public const string DroitListe = "beta.gerer";

        /// <summary>La clé du rôle hors staff qui met sur la liste blanche (matrice de départ).</summary>
        public const string RoleBeta = "beta_testeur";

        private readonly ApiAdmin _api;

        public RoutesOuverture(ApiAdmin api) => _api = api;

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (m.Length == 1)
                return methode == "GET" ? _api.Lecture(d, DroitListe, _ => Lire()) : ApiAdmin.MauvaiseMethode();
            if (m.Length == 2 && m[1] == "liste-blanche")
                return methode == "POST" ? await ListeBlancheAsync(d) : ApiAdmin.MauvaiseMethode();
            return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
        }

        private static string Valeur(string cle, string defaut)
        {
            try { return ReglagesServeur.Valeur(cle); } catch (Exception) { return defaut; }
        }

        /// <summary>La file d'attente (DP-32) : les comptes qui attendent, dans l'ordre, et les places réservées.</summary>
        private static object FileVue()
        {
            var enJeu = SessionRegistry.InWorld().Select(x => x.AccountId).ToHashSet();
            var (file, reservees) = Entree.FileAttente.Actuelle.Etat(enJeu, DateTime.UtcNow);
            return new
            {
                active = Valeur(ReglagesOuverture.FileAttente, "true") == "true",
                attente = file.Count,
                comptes = file,
                reservees,
                garde = long.TryParse(Valeur(ReglagesOuverture.FileGarde, "3"), out long g) ? g : 3,
            };
        }

        private static ReponseAdmin Lire()
        {
            var magasin = Autorisations.Magasin;
            var beta = magasin?.RoleParCle(RoleBeta);
            var liste = magasin == null || beta == null
                ? new object[0]
                : magasin.Equipe().Where(x => x.Role == beta.Id)
                    .Select(x => (object)new { compte = x.Compte, login = x.Login, pseudo = x.Pseudo, derniereConnexion = x.DerniereConnexion, compteTest = x.CompteTest })
                    .ToArray();

            return ReponseAdmin.Bien(new
            {
                etat = Ouverture.Etat,
                plafond = long.TryParse(Valeur(ReglagesOuverture.Plafond, "0"), out long p) ? p : 0,
                message = Valeur(ReglagesOuverture.Message, ""),
                enJeu = SessionRegistry.InWorld().Count(),
                fileAttente = FileVue(),
                capacite = Contract.ClientesEnTotal,
                mondes = new
                {
                    officiel = Mondes.Etat(Mondes.IdOfficiel),
                    test = Mondes.Etat(Mondes.IdTest),
                    testActif = Mondes.TestActif,
                },
                fonctions = Fonctions.Catalogue().Select(f => new { id = f.Id, nom = f.Nom, aide = f.Aide, cle = f.Cle, active = Fonctions.Active(f.Id) }),
                roleBeta = beta != null,
                listeBlanche = liste,
                pseudosReserves = PseudosReserves.Actuels().Select(x => new { nom = x.Nom, pour = x.Pour }),
            });
        }

        /// <summary>
        /// Ajouter à la liste blanche, c'est donner le rôle Bêta-testeur [2.5] ; retirer, rendre le compte
        /// joueur. Jamais sur un membre du staff : son rôle se change dans « L'équipe ».
        /// </summary>
        private Task<ReponseAdmin> ListeBlancheAsync(DemandeAdmin d)
        {
            string login = ApiAdmin.Texte(d.Corps, "login").Trim();
            bool ajouter = ApiAdmin.Booleen(d.Corps, "ajouter");
            if (login.Length == 0) return Task.FromResult(ReponseAdmin.Erreur(400, "login", "Quel compte ?"));
            if (Autorisations.Magasin is not { } magasin || magasin.RoleParCle(RoleBeta) is not { } beta)
                return Task.FromResult(ReponseAdmin.Erreur(503, "droits", "Les rôles ne sont pas ouverts sur ce serveur."));

            long cible = _api.ComptesAdmin.CompteDuLogin(login);
            if (cible <= 0) return Task.FromResult(ReponseAdmin.Erreur(404, "compte", "Aucun compte de ce nom."));

            return _api.GesteAsync(d, DroitListe, ajouter ? "liste_blanche.ajout" : "liste_blanche.retrait", login, new { compte = cible }, (_, _) =>
            {
                if (!magasin.LireCompte(cible, out int niveau, out long? role))
                    return Task.FromResult(ReponseAdmin.Erreur(404, "compte", "Aucun compte de ce nom."));
                bool estBeta = role == beta.Id;
                bool staff = !estBeta && (role != null || niveau > Roles.Jugador);
                if (staff)
                    return Task.FromResult(ReponseAdmin.Erreur(409, "staff",
                        "Ce compte est dans le staff : il entre déjà, et son rôle se change dans « L'équipe »."));
                if (ajouter == estBeta)
                    return Task.FromResult(ReponseAdmin.Bien(new { bien = true, change = false }));

                bool fait = ajouter ? magasin.PoserRole(cible, beta.Id, beta.Niveau) : magasin.PoserRole(cible, null, Roles.Jugador);
                return Task.FromResult(fait
                    ? ReponseAdmin.Bien(new { bien = true, change = true })
                    : ReponseAdmin.Erreur(404, "compte", "Aucun compte de ce nom."));
            }, compteCible: cible);
        }
    }
}
