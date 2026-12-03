using System;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>
    /// Les routes <c>/admin/v1/discord/…</c> du panel et du PanelBot (étape DP-24b), branchées par une ligne dans
    /// <c>Admin\Socle\ApiAdmin.cs</c> :
    /// <list type="bullet">
    /// <item><c>GET compte/{n}</c> : la partie Discord de la rubrique « Sanctions » du compte (S7.23) : son lien Discord, ses
    /// sanctions Discord, ce qu'on peut poser ;</item>
    /// <item><c>POST compte/{n}/delier</c> : le staff retire le lien Discord du compte (droit « Modifier un compte ») ;</item>
    /// <item><c>POST sanctions</c> (<c>{compte, genre, minutes, motif}</c>) et <c>POST sanctions/{id}/lever</c> (<c>{motif}</c>) :
    /// des gestes, avec le rang de la cible, la 2FA et le deuxième membre du staff si les droits le demandent ; un ban demande
    /// le droit de bannir, une exclusion ou une expulsion celui des sanctions ;</item>
    /// <item><c>GET bot</c> et <c>POST bot/modules</c> (<c>{identite, nom, allume}</c>) : le PanelBot (S7.20, S7.21), droit
    /// « Gérer les modules Discord ».</item>
    /// </list>
    /// </summary>
    internal sealed class RoutesDiscordAdmin
    {
        private readonly ApiAdmin _api;

        public RoutesDiscordAdmin(ApiAdmin api) => _api = api;

        internal const string DroitDiscord = "discord.gerer";

        private static ReponseAdmin Erreur(int code, string motif, string cle, params object[] v)
            => ReponseAdmin.Erreur(code, motif, TextesDiscord.Get("fr", cle, v));

        private static ReponseAdmin Fermees() => Erreur(503, "sanctions", TextesDiscord.SanctionsFermees);

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            string quoi = m.Length > 1 ? m[1] : "";
            switch (quoi)
            {
                case "compte" when m.Length == 3 && long.TryParse(m[2], out long compte):
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    return _api.Lecture(d, DroitsStaff.ComptesConsulter, _ => Fiche(compte));

                case "compte" when m.Length == 4 && m[3] == "delier" && long.TryParse(m[2], out long aDelier):
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    if (ModuleDiscord.Liens is not { } liens) return Erreur(503, "liens", TextesDiscord.LiensFermes);
                    string motif = ApiAdmin.Texte(d.Corps, "motif");
                    return await _api.GesteAsync(d, DroitsStaff.ComptesModifier, "discord.delier", "compte " + aDelier,
                        new { longueurMotif = motif.Length },
                        (_, nom) =>
                        {
                            string? id = liens.Discord(aDelier);
                            if (id == null || !liens.Retirer(id)) return Task.FromResult(Erreur(404, "lien", TextesDiscord.SiteAucunLien));
                            Console.WriteLine($"[Discord] Compte {aDelier} délié de Discord par {nom} (panel).");
                            return Task.FromResult(ReponseAdmin.Bien(new { bien = true, message = TextesDiscord.Get("fr", TextesDiscord.StaffDelie) }));
                        },
                        compteCible: aDelier);
                }

                case "sanctions" when m.Length == 2:
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    if (ServiceSanctionsDiscord.Magasin == null) return Fermees();
                    long cible = ApiAdmin.Nombre(d.Corps, "compte");
                    if (cible <= 0) return ReponseAdmin.Erreur(400, "compte", "Quel compte ?");
                    string genre = ApiAdmin.Texte(d.Corps, "genre");
                    if (MagasinSanctionsDiscord.Genre(genre) is not { } g) return Erreur(400, "genre", TextesDiscord.SanctionGenre);
                    int minutes = (int)ApiAdmin.Nombre(d.Corps, "minutes");
                    string motif = ApiAdmin.Texte(d.Corps, "motif");
                    string droit = g == GenreSanctionDiscord.Ban ? RoutesSanctions.DroitBannir : DroitsStaff.SanctionsAppliquer;
                    // Ce qui se voit sans rien faire est refusé avant le geste : le journal du staff ne garde que de vrais gestes.
                    // (sans le droit, le geste refuse et le note : on n'apprend rien du compte).
                    if (_api.ADroit(d, droit))
                    {
                        if (ModuleDiscord.Liens?.Discord(cible) == null) return Erreur(400, "lien", TextesDiscord.SanctionSansLien, cible);
                        if (g == GenreSanctionDiscord.Exclusion && (minutes <= 0 || minutes > ServiceSanctionsDiscord.ExclusionMax))
                            return Erreur(400, "minutes", TextesDiscord.SanctionDuree, ServiceSanctionsDiscord.ExclusionMax);
                    }
                    return await _api.GesteAsync(d, droit, "discord.sanction", "compte " + cible,
                        new { genre = MagasinSanctionsDiscord.Nom(g), minutes, longueurMotif = motif.Length },
                        (staff, nom) => Task.FromResult(Rendre(ServiceSanctionsDiscord.Poser(
                            new DemandeSanctionDiscord(cible, genre, minutes, motif, staff, $"{nom} (compte {staff})")))),
                        compteCible: cible);
                }

                case "sanctions" when m.Length == 4 && m[3] == "lever" && long.TryParse(m[2], out long numero):
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    if (ServiceSanctionsDiscord.Magasin is not { } magasin) return Fermees();
                    var s = magasin.Lire(numero);
                    if (s == null) return Erreur(404, "sanction", TextesDiscord.SanctionIntrouvable);
                    string motif = ApiAdmin.Texte(d.Corps, "motif");
                    string droit = s.Genre == GenreSanctionDiscord.Ban ? RoutesSanctions.DroitBannir : DroitsStaff.SanctionsAppliquer;
                    return await _api.GesteAsync(d, droit, "discord.sanction.lever", "compte " + s.Compte,
                        new { sanction = numero, genre = MagasinSanctionsDiscord.Nom(s.Genre) },
                        (staff, nom) => Task.FromResult(Rendre(ServiceSanctionsDiscord.Lever(numero, $"{nom} (compte {staff})", motif))),
                        compteCible: s.Compte);
                }

                case "bot" when m.Length == 2:
                    if (methode != "GET") return ApiAdmin.MauvaiseMethode();
                    return _api.Lecture(d, DroitDiscord, _ => EtatDuBot());

                case "bot" when m.Length == 3 && m[2] == "modules":
                {
                    if (methode != "POST") return ApiAdmin.MauvaiseMethode();
                    if (ModuleDiscord.Bots is not { } bots) return Erreur(503, "modules", TextesDiscord.ModulesFermes);
                    string identite = ApiAdmin.Texte(d.Corps, "identite").Trim().ToLowerInvariant();
                    string nomModule = ApiAdmin.Texte(d.Corps, "nom").Trim();
                    bool allume = ApiAdmin.Booleen(d.Corps, "allume");
                    if (!EtatBots.IdentiteValide(identite)) return Erreur(400, "identite", TextesDiscord.IdentiteInconnue);
                    if (EtatBots.ModulesDeLiaison.Contains(nomModule)) return Erreur(400, "liaison", TextesDiscord.ModuleLiaison);
                    if (bots.Passage(identite)?.Modules.Any(x => x.Nom == nomModule) != true) return Erreur(404, "module", TextesDiscord.ModuleInconnu);
                    return await _api.GesteAsync(d, DroitDiscord, allume ? "discord.module.allumer" : "discord.module.eteindre", identite + "/" + nomModule,
                        new { identite, module = nomModule, allume },
                        (staff, nom) =>
                        {
                            long id = bots.Demander(identite, nomModule, allume, staff, $"{nom} (compte {staff})");
                            return Task.FromResult(ReponseAdmin.Bien(new { bien = true, id, message = TextesDiscord.Get("fr", TextesDiscord.ModuleDemande) }));
                        });
                }

                default:
                    return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            }
        }

        private static ReponseAdmin Rendre(ResultatSanctionDiscord r)
            => r.Ok && r.Sanction != null
                ? ReponseAdmin.Bien(new { sanction = ServiceSanctionsDiscord.Vue(r.Sanction, ServiceSanctionsDiscord.Maintenant), message = r.Message })
                : ReponseAdmin.Erreur(r.Motif switch { "sanctions" or "liens" => 503, "sanction" => 404, "deja" => 409, _ => 400 }, r.Motif, r.Message);

        /// <summary>La partie Discord de la rubrique « Sanctions » de la fiche du compte.</summary>
        private static ReponseAdmin Fiche(long compte)
        {
            var maintenant = ServiceSanctionsDiscord.Maintenant;
            var liens = ModuleDiscord.Liens;
            var lien = liens?.Lien(compte);
            var sanctions = ServiceSanctionsDiscord.Magasin?.DuCompte(compte) ?? Array.Empty<SanctionDiscord>();
            return ReponseAdmin.Bien(new
            {
                compte,
                ouvert = liens != null && ServiceSanctionsDiscord.Magasin != null,
                lie = lien != null,
                discordId = lien?.DiscordId ?? "",
                lieLe = lien?.LieLe,
                anciensLiens = liens?.Historique(compte).Count(l => l.RetireLe != null) ?? 0,
                enCours = sanctions.Where(s => s.EnCours(maintenant)).Select(s => ServiceSanctionsDiscord.Vue(s, maintenant)),
                historique = sanctions.Select(s => ServiceSanctionsDiscord.Vue(s, maintenant)),
                exclusionMax = ServiceSanctionsDiscord.ExclusionMax,
                genres = new[] { "ban", "exclusion", "expulsion" },
            });
        }

        /// <summary>Ce que le PanelBot montre : chaque bot (vu quand, ses modules), les demandes de modules, les sanctions Discord.</summary>
        private static ReponseAdmin EtatDuBot()
        {
            var maintenant = ServiceSanctionsDiscord.Maintenant;
            int absent = (int)Math.Max(10, ReglagesServeur.Entier(ReglagesDiscord.SecondesAbsent));
            var bots = ModuleDiscord.Bots;
            var magasin = ServiceSanctionsDiscord.Magasin;
            return ReponseAdmin.Bien(new
            {
                ouvert = bots != null,
                secondesAbsent = absent,
                bots = EtatBots.Identites.Select(i =>
                {
                    var p = bots?.Passage(i);
                    double depuis = p == null ? -1 : Math.Max(0, (maintenant - p.VuLe).TotalSeconds);
                    return new
                    {
                        identite = i,
                        vuLe = p?.VuLe,
                        secondes = depuis < 0 ? -1 : (int)depuis,
                        present = p != null && depuis <= absent,
                        sanctions = p?.Sanctions ?? false,
                        modules = (p?.Modules ?? Array.Empty<ModuleBot>()).Select(x => new
                        {
                            x.Nom, x.Description, x.Allume, liaison = EtatBots.ModulesDeLiaison.Contains(x.Nom),
                        }),
                    };
                }),
                demandes = (bots?.Dernieres(30) ?? Array.Empty<DemandeModuleBot>()).Select(x => new
                {
                    x.Id, x.Identite, x.Nom, x.Allume, demandeLe = x.DemandeLe, x.ParNom, faiteLe = x.FaiteLe, x.Reussie, x.Message,
                }),
                sanctions = (magasin?.Dernieres(100) ?? Array.Empty<SanctionDiscord>()).Select(s => ServiceSanctionsDiscord.Vue(s, maintenant)),
                enAttente = magasin == null ? 0 : magasin.Compter(EtatSanctionDiscord.Attente) + magasin.Compter(EtatSanctionDiscord.Lever),
            });
        }
    }
}
