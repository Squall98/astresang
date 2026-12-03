using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Socle;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Les routes <c>/admin/v1/sanctions/…</c> (cahier 5.6, étape DP-21) :
    /// <list type="bullet">
    /// <item><c>GET types</c> (« Appliquer un malus ») ; <c>PUT types</c> crée ou change un type (« Régler le serveur ») ;</item>
    /// <item><c>GET compte/{n}</c> : historique, en cours et marche suivante proposée (« Consulter les comptes ») ;</item>
    /// <item><c>GET recentes</c> (<c>?enCours=1</c>) : les dernières, tous comptes ;</item>
    /// <item><c>POST appliquer</c> et <c>POST {id}/lever</c> : des gestes, avec le rang de la cible, la 2FA et le
    /// deuxième membre du staff si les droits le demandent, et leur ligne au journal du staff.</item>
    /// </list>
    /// </summary>
    internal sealed class RoutesSanctions
    {
        private readonly ApiAdmin _api;

        public RoutesSanctions(ApiAdmin api) => _api = api;

        private static ReponseAdmin Absent() => ReponseAdmin.Erreur(503, "sanctions", "Les sanctions ne sont pas ouvertes sur ce serveur.");

        private static ReponseAdmin Introuvable() => ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");

        /// <summary>Les droits des bannissements (matrice de départ, DP-08) : compte, comptes liés en une action, IP et PC.</summary>
        internal const string DroitBannir = "comptes.bannir";
        internal const string DroitBannirMasse = "comptes.bannir_masse";
        internal const string DroitBannirReseau = "reseau.bannir";
        internal const string DroitContestations = "contestations.analyser";

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (ServiceSanctions.Magasin is not { } magasin) return Absent();
            string quoi = m.Length > 1 ? m[1] : "";

            switch (quoi)
            {
                case "ip-partagees" when m.Length == 2:
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    return _api.Lecture(d, DroitBannirReseau, _ => ReponseAdmin.Bien(new
                    {
                        ips = ServiceBannissements.SuggestionsIpPartagees().Select(x => new { ip = x.Ip, pcs = x.Pcs }),
                    }));
                case "types" when m.Length == 2:
                    if (methode == "GET")
                        return _api.Lecture(d, DroitsStaff.SanctionsAppliquer, _ => ReponseAdmin.Bien(new { types = magasin.Types().Select(Vue) }));
                    if (methode != "PUT") return ApiAdmin.MauvaiseMethode();
                    return await ChangerTypeAsync(d, magasin);

                case "compte" when m.Length == 3 && long.TryParse(m[2], out long compte):
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    return _api.Lecture(d, DroitsStaff.ComptesConsulter, _ => Fiche(magasin, compte));

                case "recentes" when m.Length == 2:
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    bool enCours = (d.Requete ?? "").Contains("enCours=1", StringComparison.Ordinal);
                    return _api.Lecture(d, DroitsStaff.SanctionsAppliquer, _ =>
                        ReponseAdmin.Bien(new { sanctions = magasin.Dernieres(200, enCours).Select(s => Vue(s, DateTime.UtcNow)) }));

                case "contestations" when m.Length == 2:
                {
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    if (ServiceContestations.Magasin is not { } contestations) return Absent();
                    bool attente = (d.Requete ?? "").Contains("attente=1", StringComparison.Ordinal);
                    return _api.Lecture(d, DroitContestations, _ =>
                        ReponseAdmin.Bien(new { contestations = contestations.Dernieres(attente).Select(ServiceContestations.Vue) }));
                }

                case "contestations" when m.Length == 4 && m[3] == "repondre" && long.TryParse(m[2], out long numeroC):
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    if (ServiceContestations.Magasin is not { } magC) return Absent();
                    var c = magC.Lire(numeroC);
                    if (c == null) return ReponseAdmin.Erreur(404, "contestation", "Cette contestation n'existe pas.");
                    bool accepter = ApiAdmin.Booleen(d.Corps, "accepter");
                    string reponse = ApiAdmin.Texte(d.Corps, "reponse");
                    return await _api.GesteAsync(d, DroitContestations, accepter ? "contestation.acceptee" : "contestation.refusee",
                        "compte " + c.Compte, new { contestation = numeroC, sanction = c.Sanction, accepter },
                        (staff, nom) =>
                        {
                            var r = ServiceContestations.Repondre(numeroC, accepter, reponse, staff, $"{nom} (compte {staff})");
                            return Task.FromResult(r.Ok ? ReponseAdmin.Bien(r.Corps!)
                                : ReponseAdmin.Erreur(r.Motif == "deja" ? 409 : 400, r.Motif, r.Message));
                        },
                        compteCible: c.Compte);
                }

                case "bannir" when m.Length == 2:
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    return await BannirAsync(d);

                case "bannissements" when m.Length == 2:
                {
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    if (ServiceBannissements.Magasin is not { } bans) return Absent();
                    bool actifs = (d.Requete ?? "").Contains("enCours=1", StringComparison.Ordinal);
                    return _api.Lecture(d, DroitBannir, _ =>
                        ReponseAdmin.Bien(new { bannissements = bans.Dernieres(200, actifs).Select(b => Vue(b, DateTime.UtcNow)) }));
                }

                case "bannissements" when m.Length == 4 && m[2] == "compte" && long.TryParse(m[3], out long duCompte):
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    if (ServiceBannissements.Magasin is not { } magBans) return Absent();
                    return _api.Lecture(d, DroitsStaff.ComptesConsulter, _ => FicheBans(magBans, duCompte));

                case "bannissements" when m.Length == 4 && m[3] == "lever" && long.TryParse(m[2], out long numeroBan):
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    if (ServiceBannissements.Magasin is not { } magLever) return Absent();
                    var b = magLever.Lire(numeroBan);
                    if (b == null) return ReponseAdmin.Erreur(404, "bannissement", "Ce bannissement n'existe pas.");
                    string motifLevee = ApiAdmin.Texte(d.Corps, "motif");
                    return await _api.GesteAsync(d, b.Genre == GenreBan.Compte ? DroitBannir : DroitBannirReseau, "bannissement.lever",
                        MagasinBannissements.Nom(b.Genre) + " " + (b.Genre == GenreBan.Compte ? b.Cible : "du compte " + b.Compte),
                        new { bannissement = numeroBan },
                        (staff, nom) => Task.FromResult(RendreBan(ServiceBannissements.Lever(numeroBan, $"{nom} (compte {staff})", motifLevee))),
                        compteCible: b.Compte);
                }

                case "appliquer" when m.Length == 2:
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    long cible = ApiAdmin.Nombre(d.Corps, "compte");
                    string type = ApiAdmin.Texte(d.Corps, "type");
                    string motif = ApiAdmin.Texte(d.Corps, "motif");
                    long combat = ApiAdmin.Nombre(d.Corps, "combat");
                    long personnage = ApiAdmin.Nombre(d.Corps, "personnage");
                    if (cible <= 0) return ReponseAdmin.Erreur(400, "compte", "Quel compte ?");
                    // Un type à bannissement demande le droit de bannir, pas seulement celui des malus.
                    bool bannit = magasin.Type(type.Trim())?.EstUnBannissement ?? false;
                    return await _api.GesteAsync(d, bannit ? DroitBannir : DroitsStaff.SanctionsAppliquer, bannit ? "sanction.bannir" : "sanction.poser", "compte " + cible,
                        new { type, combat, longueurMotif = motif.Length },
                        (staff, nom) => Task.FromResult(Rendre(ServiceSanctions.Appliquer(
                            new DemandeSanction(cible, type, motif, staff, $"{nom} (compte {staff})", combat, personnage)))),
                        compteCible: cible);
                }

                case var id when m.Length == 3 && m[2] == "lever" && long.TryParse(id, out long numero):
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    var s = magasin.Lire(numero);
                    if (s == null) return ReponseAdmin.Erreur(404, "sanction", "Cette sanction n'existe pas.");
                    string motif = ApiAdmin.Texte(d.Corps, "motif");
                    bool annuler = ApiAdmin.Booleen(d.Corps, "annuler");
                    return await _api.GesteAsync(d, s.BanJours != 0 ? DroitBannir : DroitsStaff.SanctionsAppliquer, annuler ? "sanction.annuler" : "sanction.lever",
                        "compte " + s.Compte, new { sanction = numero, annuler },
                        (staff, nom) => Task.FromResult(Rendre(ServiceSanctions.Lever(numero, $"{nom} (compte {staff})", motif, annuler))),
                        compteCible: s.Compte);
                }

                default:
                    return Introuvable();
            }
        }

        /// <summary>
        /// Bannir un compte, et s'il le coche ses IP, ses PC et ses comptes liés, en une action [C10, S2.10, S2.14]. Le droit
        /// le plus exigeant passe par le geste (2FA, deuxième membre du staff) ; les autres sont vérifiés avant.
        /// </summary>
        private async Task<ReponseAdmin> BannirAsync(DemandeAdmin d)
        {
            if (ServiceBannissements.Magasin == null) return Absent();
            long cible = ApiAdmin.Nombre(d.Corps, "compte");
            if (cible <= 0) return ReponseAdmin.Erreur(400, "compte", "Quel compte ?");
            var ips = Liste(d.Corps, "ips");
            var pcs = Liste(d.Corps, "pcs");
            var lies = Liste(d.Corps, "comptesLies").Select(s => long.TryParse(s, out long n) ? n : 0).Where(n => n > 0 && n != cible).Distinct().ToList();

            var droits = new List<string> { DroitBannir };
            if (ips.Count > 0 || pcs.Count > 0) droits.Add(DroitBannirReseau);
            if (lies.Count > 0) droits.Add(DroitBannirMasse);
            // Le geste porte le plus exigeant ; les autres doivent être là aussi.
            string droitGeste = lies.Count > 0 ? DroitBannirMasse : ips.Count > 0 || pcs.Count > 0 ? DroitBannirReseau : DroitBannir;
            foreach (string droit in droits.Where(x => x != droitGeste))
            {
                var (_, _, refus) = _api.StaffAvecDroit(d, droit, "bannir");
                if (refus != null) return refus;
            }

            var demande = new DemandeBannissement(cible, ApiAdmin.Texte(d.Corps, "motif"), 0, "", ApiAdmin.Texte(d.Corps, "type"),
                (int)ApiAdmin.Nombre(d.Corps, "minutes"), ips, (int)ApiAdmin.Nombre(d.Corps, "ipJours"), pcs,
                (int)ApiAdmin.Nombre(d.Corps, "pcMinutes"), Champ(d.Corps, "site", 1) != 0, lies,
                ApiAdmin.Nombre(d.Corps, "combat"), ApiAdmin.Nombre(d.Corps, "personnage"));
            // DP-24b (S7.23) : « bannir des deux côtés » : le même geste pose aussi le ban Discord des comptes bannis qui ont lié Discord.
            bool discord = ApiAdmin.Booleen(d.Corps, "discord");

            return await _api.GesteAsync(d, droitGeste, "sanction.bannir", "compte " + cible,
                new { minutes = demande.Minutes, type = demande.Type, ips = ips.Count, pcs = pcs.Count, lies, longueurMotif = demande.Motif.Length, discord },
                (staff, nom) =>
                {
                    var comptes = _api.ComptesAdmin;
                    var r = ServiceBannissements.Bannir(demande with { ParCompte = staff, ParNom = $"{nom} (compte {staff})" },
                                                        lie => comptes.PeutAgirSur(staff, lie));
                    if (!r.Ok || !discord) return Task.FromResult(RendreBan(r));
                    var surDiscord = DiscordDuJeu.ServiceSanctionsDiscord.BannirAvecLeJeu(r.Bannissements, demande.Motif, staff, $"{nom} (compte {staff})");
                    return Task.FromResult(RendreBan(r, new
                    {
                        posees = surDiscord.Posees.Select(s => DiscordDuJeu.ServiceSanctionsDiscord.Vue(s, DateTime.UtcNow)),
                        sansLien = surDiscord.SansLien,
                        message = surDiscord.Message,
                    }));
                },
                compteCible: cible);
        }

        /// <summary>Ce que le panel montre pour bannir un compte : ses bannissements, ses IP et ses PC, ses comptes liés.</summary>
        private static ReponseAdmin FicheBans(MagasinBannissements bans, long compte)
        {
            var maintenant = DateTime.UtcNow;
            var (ips, pcs) = bans.Traces(compte, ServiceBannissements.RefusIp);
            return ReponseAdmin.Bien(new
            {
                compte,
                bannissements = bans.DuCompte(compte).Select(b => Vue(b, maintenant)),
                ips = ips.Select(t => new { ip = t.Cible, vu = t.DernierVu, autresComptes = t.AutresComptes, pcs = t.Pcs, refus = t.Refus }),
                pcs = pcs.Select(t => new
                {
                    empreinte = t.Cible, court = t.Cible[..8], nom = t.Nom, vu = t.DernierVu, autresComptes = t.AutresComptes,
                    banni = bans.Actif(GenreBan.Pc, t.Cible, maintenant) != null,
                }),
                lies = bans.Lies(compte).Select(l => new { l.Compte, l.Pseudo, l.Raison, l.Foyer }),
                ipJoursMax = ServiceBannissements.IpJoursMax,
            });
        }

        private static ReponseAdmin RendreBan(ResultatBannissement r, object? discord = null)
            => r.Ok
                ? ReponseAdmin.Bien(new
                {
                    sanctions = r.Sanctions.Select(s => Vue(s, DateTime.UtcNow)),
                    bannissements = r.Bannissements.Select(b => Vue(b, DateTime.UtcNow)),
                    discord,
                })
                : ReponseAdmin.Erreur(r.Motif switch { "base" => 503, "bannissement" => 404, "rang" => 403, "deja" => 409, _ => 400 }, r.Motif, r.Message);

        /// <summary>Une liste du corps : un tableau de textes ou de nombres, ou un texte séparé par des virgules.</summary>
        private static List<string> Liste(string json, string nom)
        {
            var l = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                if (!doc.RootElement.TryGetProperty(nom, out var v)) return l;
                if (v.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in v.EnumerateArray())
                        l.Add(e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.GetRawText());
                }
                else if (v.ValueKind == JsonValueKind.String)
                    l.AddRange((v.GetString() ?? "").Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            }
            catch (JsonException) { }
            return l.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        }

        private async Task<ReponseAdmin> ChangerTypeAsync(DemandeAdmin d, MagasinSanctions magasin)
        {
            string code = ApiAdmin.Texte(d.Corps, "code").Trim().ToLowerInvariant();
            var avant = magasin.Type(code);
            var type = new TypeSanction
            {
                Code = code,
                Nom = ApiAdmin.Texte(d.Corps, "nom").Trim(),
                Explication = ApiAdmin.Texte(d.Corps, "explication").Trim(),
                Niveau = (int)ApiAdmin.Nombre(d.Corps, "niveau"),
                MuetPublicMinutes = (int)ApiAdmin.Nombre(d.Corps, "muetPublicMinutes"),
                MuetMinutes = (int)ApiAdmin.Nombre(d.Corps, "muetMinutes"),
                GainsGardes = Champ(d.Corps, "gainsGardes", 100),
                MalusCombats = (int)ApiAdmin.Nombre(d.Corps, "malusCombats"),
                MalusGains = ApiAdmin.Texte(d.Corps, "malusGains").Trim(),
                InterditEmissaire = ApiAdmin.Booleen(d.Corps, "interditEmissaire"),
                BanJours = (int)ApiAdmin.Nombre(d.Corps, "banJours"),
                Actif = !ApiAdmin.Booleen(d.Corps, "eteint"),
                DeBase = avant?.DeBase ?? false,
            };
            string erreur = type.Erreur();
            if (erreur.Length > 0) return ReponseAdmin.Erreur(400, "type", erreur);

            return await _api.GesteAsync(d, DroitsStaff.ServeurRegler, avant == null ? "sanction.type_cree" : "sanction.type_change", code,
                new { type.Nom, type.Niveau, effets = type.Effets(), type.Actif },
                (staff, nom) =>
                {
                    magasin.EnregistrerType(type, $"{nom} (compte {staff})");
                    return Task.FromResult(ReponseAdmin.Bien(new { type = Vue(magasin.Type(code)!) }));
                });
        }

        /// <summary>Un nombre du corps, ou sa valeur par défaut s'il n'y est pas (0 est une vraie valeur ici).</summary>
        private static int Champ(string json, string nom, int sinon)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                return doc.RootElement.TryGetProperty(nom, out var v) && v.TryGetInt32(out int n) ? n : sinon;
            }
            catch (JsonException) { return sinon; }
        }

        private static ReponseAdmin Fiche(MagasinSanctions magasin, long compte)
        {
            var maintenant = DateTime.UtcNow;
            var historique = magasin.DuCompte(compte);
            var p = ServiceSanctions.Proposer(compte);
            return ReponseAdmin.Bien(new
            {
                compte,
                enCours = historique.Where(s => s.EnCours(maintenant)).Select(s => Vue(s, maintenant)),
                historique = historique.Select(s => Vue(s, maintenant)),
                proposition = new { type = p.Type?.Code ?? "", nom = p.Type?.Nom ?? "", raison = p.Raison, niveauAtteint = p.NiveauAtteint, comptees = p.Comptees },
                emissaireInterdit = ServiceSanctions.EmissaireInterdit(compte),
                types = magasin.Types().Where(t => t.Actif).Select(Vue),
            });
        }

        private static ReponseAdmin Rendre(ResultatSanction r)
            => r.Ok && r.Sanction != null
                ? ReponseAdmin.Bien(new { sanction = Vue(r.Sanction, DateTime.UtcNow) })
                : ReponseAdmin.Erreur(r.Motif is "base" ? 503 : r.Motif is "sanction" ? 404 : 409, r.Motif, r.Message);

        internal static object Vue(TypeSanction t) => new
        {
            t.Code, t.Nom, t.Explication, t.Niveau, t.MuetPublicMinutes, t.MuetMinutes, t.GainsGardes, t.MalusCombats, t.MalusGains,
            t.InterditEmissaire, t.BanJours, t.Actif, t.DeBase, effets = t.Effets(), posable = t.Actif,
        };

        internal static object Vue(Bannissement b, DateTime maintenant) => new
        {
            b.Id, genre = MagasinBannissements.Nom(b.Genre),
            cible = b.Genre == GenreBan.Pc ? b.Cible[..Math.Min(8, b.Cible.Length)] : b.Cible,
            b.NomCible, b.Compte, b.Sanction, debut = b.Debut, fin = b.Fin, b.Definitif, b.Site, b.Motif, b.ParNom,
            leveeLe = b.LeveeLe, b.LeveePar, b.MotifLevee, actif = b.Actif(maintenant), reste = b.Reste(maintenant),
        };

        internal static object Vue(Sanction s, DateTime maintenant) => new
        {
            s.Id, s.Compte, s.Type, s.Nom, s.Niveau, debut = s.Debut, finMuet = s.FinMuet, s.GainsGardes, s.Gains, s.CombatsTotal,
            s.CombatsRestants, s.Emissaire, s.BanJours, finBan = s.FinBan, s.Motif, s.ParNom, s.Combat, s.Personnage, leveeLe = s.LeveeLe, s.LeveePar,
            s.MotifLevee, s.Annulee, enCours = s.EnCours(maintenant), reste = s.Reste(maintenant),
        };
    }
}
