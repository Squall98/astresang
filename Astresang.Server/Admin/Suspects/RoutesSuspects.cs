using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.Suspects
{
    /// <summary>
    /// Les routes <c>/admin/v1/suspects/…</c> (étape DP-26), pour la page « Comptes suspects » et le badge de la fiche
    /// du compte. Toutes en lecture (« Consulter les comptes ») : rien d'automatique, le staff décide.
    /// <list type="bullet">
    /// <item><c>GET suspects</c> : les comptes qui ont des points, du plus suspect au moins suspect, avec leurs « logs »,
    /// les seuils et le nombre de groupes d'adresses proches.</item>
    /// <item><c>GET suspects/{compte}</c> : le score d'un compte (badge de sa fiche), ses PC (code d'appareil, début de
    /// l'empreinte) et ses IP (pays, ville, opérateur, crédit DB-IP) [S1.3], et ses comptes liés proposés (cochés, sauf le
    /// foyer déclaré) [S2.14].</item>
    /// <item><c>GET suspects/emails</c> : les adresses e-mail qui se ressemblent [RF.12].</item>
    /// <item><c>POST suspects/verifier</c> : refait le calcul et alerte pour les comptes qui viennent de passer au rouge
    /// (le serveur le fait aussi tout seul, réglage <c>suspects.verification_minutes</c>).</item>
    /// </list>
    /// </summary>
    internal sealed class RoutesSuspects
    {
        public const string DroitLire = DroitsStaff.ComptesConsulter;

        private readonly ApiAdmin _api;

        public RoutesSuspects(ApiAdmin api) => _api = api;

        private static ReponseAdmin Absent() => ReponseAdmin.Erreur(503, "suspects", "Le score des comptes suspects n'est pas ouvert sur ce serveur.");

        public Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (ServiceSuspects.Actuel is not { } s) return Task.FromResult(Absent());
            var r = ReglagesSuspects.Actuelles();

            if (m.Length == 1)
                return Task.FromResult(methode == "GET"
                    ? _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(new
                    {
                        comptes = s.Liste().Select(Vue).ToList(),
                        seuils = new { orange = r.SeuilOrange, rouge = r.SeuilRouge },
                        fenetreJours = r.FenetreJours,
                        emailsProches = s.Magasin.EmailsProches().Count,
                    }))
                    : ApiAdmin.MauvaiseMethode());

            if (m.Length == 2 && m[1] == "emails")
                return Task.FromResult(methode == "GET"
                    ? _api.Lecture(d, DroitLire, _ => ReponseAdmin.Bien(new
                    {
                        groupes = s.Magasin.EmailsProches().Select(g => new
                        {
                            cle = g.Cle,
                            comptes = g.Comptes.Select(x => new { compte = x.Compte, pseudo = x.Pseudo, email = x.Email, exception = x.Exception }).ToList(),
                        }).ToList(),
                    }))
                    : ApiAdmin.MauvaiseMethode());

            if (m.Length == 2 && m[1] == "verifier")
                return Task.FromResult(methode == "POST"
                    ? _api.Lecture(d, DroitLire, _ =>
                    {
                        var alertes = s.Verifier();
                        return ReponseAdmin.Bien(new { alertes = alertes.Select(a => new { compte = a.Compte, pseudo = a.Pseudo, score = a.Score }).ToList() });
                    })
                    : ApiAdmin.MauvaiseMethode());

            if (m.Length == 2 && long.TryParse(m[1], out long compte) && compte > 0)
            {
                if (methode != "GET") return Task.FromResult(ApiAdmin.MauvaiseMethode());
                return Task.FromResult(_api.Lecture(d, DroitLire, _ =>
                {
                    if (s.Magasin.Compte(compte) == null) return ReponseAdmin.Erreur(404, "compte", "Ce compte n'existe pas.");
                    var score = s.Calculer(compte);
                    var lies = ComptesLies.Proposer(s.Magasin.Auth, compte);
                    return ReponseAdmin.Bien(new
                    {
                        score = Vue(score),
                        seuils = new { orange = r.SeuilOrange, rouge = r.SeuilRouge },
                        pcs = s.Magasin.Pcs(compte).Select(p => new
                        {
                            nom = p.Nom, code = p.Code, empreinte = p.Empreinte, dernierVu = p.DernierVu, derniereIp = p.DerniereIp, autresComptes = p.AutresComptes,
                        }).ToList(),
                        ips = s.Magasin.Ips(compte).Select(i => new
                        {
                            ip = i.Ip, pays = i.Pays, ville = i.Ville, operateur = i.Operateur, fois = i.Fois, derniere = i.Derniere, autresComptes = i.AutresComptes,
                        }).ToList(),
                        credit = Securite.ListesIp.Credits.Sources[0].Texte,
                        lies = lies.Select(l => new
                        {
                            compte = l.Compte, pseudo = l.Pseudo, raison = l.Raison, foyer = l.Foyer, coche = l.Coche,
                            raisons = l.Raisons.Select(x => new { genre = x.Genre, texte = x.Texte, fois = x.Fois }).ToList(),
                        }).ToList(),
                    });
                }));
            }

            return Task.FromResult(ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas."));
        }

        internal static object Vue(ScoreSuspect s) => new
        {
            compte = s.Compte,
            pseudo = s.Pseudo,
            score = s.Score,
            couleur = s.Couleur,
            test = s.Test,
            multicompte = s.Multicompte,
            vpnAutorise = s.VpnAutorise,
            foyer = s.Foyer,
            preuves = s.Preuves.Select(p => new { critere = p.Critere, points = p.Points, texte = p.Texte, comptes = p.Comptes, derniere = p.Derniere }).ToList(),
        };
    }
}
