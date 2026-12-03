using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;

namespace Astresang.Server.Admin.Socle
{
    /// <summary>
    /// Les routes des rôles, de l'équipe et de la double validation (DP-10) : la page « Staff » du panel.
    /// Une demande de double validation garde sa requête en mémoire, jamais en base : elle peut porter un
    /// mot de passe. Un redémarrage perd donc ces demandes, et <see cref="DoubleValidation.ExpirerAuDemarrage"/> le dit.
    /// </summary>
    public sealed partial class ApiAdmin
    {
        private readonly ConcurrentDictionary<long, DemandeAdmin> _gestesEnAttente = new();

        /// <summary>Le geste attend un deuxième membre du staff : il n'est pas fait, et le journal le dit.</summary>
        private ReponseAdmin Demander(DoubleValidation v, DemandeAdmin d, long compte, string nom, string droit, string action, string cible, object? details)
        {
            string resume = details == null ? "" : JsonSerializer.Serialize(details);
            if (resume.Length > 500) resume = resume[..500];

            var demande = v.Demander(droit, action, cible, resume, compte, nom, JournalStaff.OriginePanel);
            if (!JournalStaff.Noter(JournalStaff.OriginePanel, compte, nom, "validation.demande", demande.Id.ToString(CultureInfo.InvariantCulture), new { droit, action, cible }))
                return ReponseAdmin.Erreur(503, "journal", "Le journal du staff ne peut pas écrire : le geste n'a pas été fait.");

            _gestesEnAttente[demande.Id] = d with { JetonStaff = null, Session = null };
            return new ReponseAdmin(202, JsonSerializer.Serialize(new
            {
                code = "double-validation",
                message = $"Demande n°{demande.Id} : un autre membre du staff doit la valider.",
                demande = demande.Id,
            }));
        }

        // ─── Les demandes ───────────────────────────────────────────────────────────────────

        private async Task<ReponseAdmin> ValidationsAsync(DemandeAdmin d, string[] m, string methode)
        {
            var v = _validation();
            if (v == null) return ReponseAdmin.Erreur(503, "droits", "La double validation n'est pas ouverte sur ce serveur.");

            if (m.Length == 2 && m[1] == "regles")
            {
                if (methode == "GET") return Lecture(d, DroitsStaff.RolesGerer, _ => LireRegles());
                return methode == "PUT" ? await ChangerReglesAsync(d) : MauvaiseMethode();
            }

            if (m.Length == 1)
                return methode != "GET" ? MauvaiseMethode() : Lecture(d, DroitsStaff.PanelAcceder, compte => LireDemandes(v, compte));

            if (m.Length != 3 || !long.TryParse(m[1], out long id)) return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            if (methode != "POST") return MauvaiseMethode();

            return m[2] switch
            {
                "valider" => await ValiderAsync(d, v, id),
                "refuser" => RefuserOuAnnuler(d, v, id, refuser: true),
                "annuler" => RefuserOuAnnuler(d, v, id, refuser: false),
                _ => ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas."),
            };
        }

        private ReponseAdmin LireDemandes(DoubleValidation v, long compte)
        {
            object Ligne(DemandeValidation x) => new
            {
                id = x.Id, droit = x.Droit, nomDroit = NomDroit(x.Droit), action = x.Action, cible = x.Cible, resume = x.Resume,
                demandeur = x.Demandeur, nomDemandeur = x.NomDemandeur, origine = x.Origine, creeLe = x.CreeLe, expireLe = x.ExpireLe,
                etat = x.Etat, nomValideur = x.NomValideur, traiteeLe = x.TraiteeLe, motif = x.Motif,
                peutValider = v.PourquoiNon(x, compte, _comptes.A, _comptes.Lies).Length == 0,
                aMoi = x.Demandeur == compte,
            };

            // Seul qui pourrait valider voit la demande, plus celui qui l'a faite.
            var enAttente = v.EnAttente().Where(x => x.Demandeur == compte || _comptes.A(compte, x.Droit)).Select(Ligne).ToList();
            var recentes = v.Recentes(30).Where(x => x.Demandeur == compte || _comptes.A(compte, x.Droit)).Select(Ligne).ToList();
            return ReponseAdmin.Bien(new { enAttente, recentes });
        }

        private async Task<ReponseAdmin> ValiderAsync(DemandeAdmin d, DoubleValidation v, long id)
        {
            var (compte, nom, refus) = Staff(d, DroitsStaff.PanelAcceder, "validation.valider");
            if (refus != null) return refus;

            var demande = v.Demande(id);
            string non = v.PourquoiNon(demande, compte, _comptes.A, _comptes.Lies);
            if (non.Length > 0)
            {
                JournalStaff.Noter(JournalStaff.OriginePanel, compte, nom, "refus.validation", id.ToString(CultureInfo.InvariantCulture), new { motif = non });
                return ReponseAdmin.Erreur(non == "droit" ? 403 : 409, non, TexteRefusValidation(non));
            }

            if (v.TresGrave(demande!.Droit) && _serviceComptes() is { } service && !service.DeuxFaAJour(d.JetonStaff))
                return DeuxFaRequise();

            DemandeAdmin? geste = null;
            bool enJeu = demande.Origine == JournalStaff.OrigineJeu;
            if (!enJeu && !_gestesEnAttente.TryRemove(id, out geste))
            {
                v.Refuser(id, compte, nom, "requête perdue");
                return ReponseAdmin.Erreur(409, "expiree", "Cette demande a été perdue au redémarrage du serveur : elle est à refaire.");
            }

            if (!v.Prendre(demande, compte, nom, EtatDemande.Validee))
                return ReponseAdmin.Erreur(409, "deja-traitee", TexteRefusValidation("deja-traitee"));

            if (!JournalStaff.Noter(JournalStaff.OriginePanel, compte, nom, "validation.validee", id.ToString(CultureInfo.InvariantCulture),
                    new { demande.Droit, demande.Action, demande.Cible, demandeur = demande.Demandeur, nomDemandeur = demande.NomDemandeur }))
                return ReponseAdmin.Erreur(503, "journal", "Le journal du staff ne peut pas écrire : le geste n'a pas été fait.");

            // Une commande du jeu a besoin de son joueur : il la retape, et elle passera.
            if (enJeu) return ReponseAdmin.Bien(new { bien = true, aRetaper = true });

            string route = geste!.Route.TrimEnd('/');
            var reponse = await AiguillerAsync(geste with { Rejeu = new RejeuValide(demande.Demandeur, id, compte, nom) }, route[Prefixe.Length..].Split('/'));
            v.Finir(id, reponse.Code < 400);
            return reponse.Code < 400
                ? ReponseAdmin.Bien(new { bien = true, fait = true })
                : new ReponseAdmin(reponse.Code, reponse.Json);
        }

        private ReponseAdmin RefuserOuAnnuler(DemandeAdmin d, DoubleValidation v, long id, bool refuser)
        {
            string action = refuser ? "validation.refusee" : "validation.annulee";
            var (compte, nom, refus) = Staff(d, DroitsStaff.PanelAcceder, action);
            if (refus != null) return refus;

            var demande = v.Demande(id);
            if (demande == null) return ReponseAdmin.Erreur(404, "demande", TexteRefusValidation("demande"));
            if (demande.Etat != EtatDemande.EnAttente) return ReponseAdmin.Erreur(409, "deja-traitee", TexteRefusValidation("deja-traitee"));

            // Refuser : qui pourrait valider. Annuler : celui qui a demandé.
            bool permis = refuser ? demande.Demandeur != compte && _comptes.A(compte, demande.Droit) : demande.Demandeur == compte;
            if (!permis) return ReponseAdmin.Erreur(403, "droit", TexteRefusValidation("droit"));

            string motif = Texte(d.Corps, "motif").Trim();
            if (!JournalStaff.Noter(JournalStaff.OriginePanel, compte, nom, action, id.ToString(CultureInfo.InvariantCulture), new { demande.Droit, demande.Action, motif }))
                return ReponseAdmin.Erreur(503, "journal", "Le journal du staff ne peut pas écrire : le geste n'a pas été fait.");

            bool fait = refuser ? v.Refuser(id, compte, nom, motif) : v.Annuler(id, compte, nom);
            _gestesEnAttente.TryRemove(id, out _);
            return fait ? ReponseAdmin.Bien(new { bien = true }) : ReponseAdmin.Erreur(409, "deja-traitee", TexteRefusValidation("deja-traitee"));
        }

        private static string TexteRefusValidation(string code) => code switch
        {
            "demande" => "Cette demande n'existe pas.",
            "deja-traitee" => "Cette demande a déjà été traitée.",
            "expiree" => "Cette demande a expiré.",
            "soi-meme" => "Il faut un autre membre du staff : on ne valide pas sa propre demande.",
            "compte-lie" => "Il faut un autre membre du staff : ce compte est lié à celui qui demande.",
            _ => "Ce compte n'a pas ce droit, il ne peut pas valider ce geste.",
        };

        private static ReponseAdmin DeuxFaRequise()
            => ReponseAdmin.Erreur(428, "2fa-requise", "Action très grave : entrez votre code de double authentification.");

        // ─── Les règles : quels gestes demandent quoi ───────────────────────────────────────

        private static ReponseAdmin LireRegles()
        {
            var magasin = Autorisations.Magasin;
            if (magasin == null) return SansBase();
            var regles = magasin.Regles().ToDictionary(r => r.Droit);
            return ReponseAdmin.Bien(new
            {
                regles = MatriceDepart.Droits.Select(x => new
                {
                    droit = x.Id, nom = x.Nom, categorie = x.Categorie, description = x.Description,
                    doubleValidation = regles.TryGetValue(x.Id, out var r) && r.Double,
                    tresGrave = regles.TryGetValue(x.Id, out var g) && g.TresGrave,
                }),
            });
        }

        private Task<ReponseAdmin> ChangerReglesAsync(DemandeAdmin d)
        {
            var magasin = Autorisations.Magasin;
            if (magasin == null) return Task.FromResult(SansBase());

            var demandees = new List<RegleDroit>();
            using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(d.Corps) ? "{}" : d.Corps))
                if (doc.RootElement.TryGetProperty("regles", out var liste) && liste.ValueKind == JsonValueKind.Array)
                    foreach (var x in liste.EnumerateArray())
                        demandees.Add(new RegleDroit(x.GetProperty("droit").GetString() ?? "", x.GetProperty("doubleValidation").GetBoolean(), x.GetProperty("tresGrave").GetBoolean()));
            if (demandees.Any(r => !DroitsStaff.Connu(r.Droit)))
                return Task.FromResult(ReponseAdmin.Erreur(400, "droit-inconnu", "Ce droit n'existe pas."));

            var actuelles = magasin.Regles();
            var changees = demandees.Where(r => !actuelles.Contains(r)).ToList();
            if (changees.Count == 0) return Task.FromResult(ReponseAdmin.Bien(new { bien = true, changees = 0 }));

            return GesteAsync(d, DroitsStaff.RolesGerer, "validation.regles", "", new { changees }, (_, _) =>
            {
                foreach (var r in changees) magasin.ChangerRegle(r.Droit, r.Double, r.TresGrave);
                return Task.FromResult(ReponseAdmin.Bien(new { bien = true, changees = changees.Count }));
            });
        }

        // ─── Les rôles ──────────────────────────────────────────────────────────────────────

        private static ReponseAdmin SansBase() => ReponseAdmin.Erreur(503, "droits", "Les rôles ne sont pas ouverts sur ce serveur.");

        private static string NomDroit(string droit) => MatriceDepart.Droits.FirstOrDefault(x => x.Id == droit)?.Nom ?? droit;

        private async Task<ReponseAdmin> RolesAsync(DemandeAdmin d, string[] m, string methode)
        {
            var magasin = Autorisations.Magasin;
            if (magasin == null) return SansBase();

            if (m.Length == 1)
            {
                if (methode == "GET") return Lecture(d, DroitsStaff.RolesAttribuer, _ => LireRoles(magasin));
                return methode == "POST" ? await CreerRoleAsync(d, magasin) : MauvaiseMethode();
            }

            if (m.Length != 2 || !long.TryParse(m[1], out long id)) return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            var role = magasin.Role(id);
            if (role == null) return ReponseAdmin.Erreur(404, "role", "Ce rôle n'existe pas.");

            if (methode == "PUT") return await ChangerRoleAsync(d, magasin, role);
            if (methode != "DELETE") return MauvaiseMethode();

            return await GesteAsync(d, DroitsStaff.RolesGerer, "role.retire", role.Nom, new { role.Id }, (_, _) =>
            {
                if (role.Systeme) return Task.FromResult(ReponseAdmin.Erreur(400, "role-depart", "Un rôle de départ ne se retire pas."));
                if (magasin.Membres(role.Id) > 0) return Task.FromResult(ReponseAdmin.Erreur(409, "membres", "Des comptes ont encore ce rôle."));
                magasin.RetirerRole(role.Id);
                return Task.FromResult(ReponseAdmin.Bien(new { bien = true }));
            });
        }

        private static ReponseAdmin LireRoles(MagasinDroits magasin) => ReponseAdmin.Bien(new
        {
            roles = magasin.Roles().Select(r => new
            {
                id = r.Id, cle = r.Cle, nom = r.Nom, niveau = r.Niveau, rang = r.Rang, horsStaff = r.HorsStaff, systeme = r.Systeme,
                droits = r.Droits.ToList(), membres = magasin.Membres(r.Id),
            }),
            catalogue = MatriceDepart.Droits.Select(x => new { id = x.Id, categorie = x.Categorie, nom = x.Nom, description = x.Description }),
        });

        private Task<ReponseAdmin> CreerRoleAsync(DemandeAdmin d, MagasinDroits magasin)
        {
            string nom = Texte(d.Corps, "nom").Trim();
            if (nom.Length is < 2 or > 40) return Task.FromResult(ReponseAdmin.Erreur(400, "nom", "Un nom de 2 à 40 caractères."));
            long copieDe = Nombre(d.Corps, "copieDe");
            bool horsStaff = Booleen(d.Corps, "horsStaff");

            return GesteAsync(d, DroitsStaff.RolesGerer, "role.cree", nom, new { copieDe, horsStaff }, (compte, _) =>
            {
                var source = copieDe > 0 ? magasin.Role(copieDe) : null;
                if (copieDe > 0 && source == null) return Task.FromResult(ReponseAdmin.Erreur(404, "role", "Le rôle à copier n'existe pas."));

                int sonRang = _comptes.Rang(compte);
                int rang = Math.Clamp(source?.Rang ?? 10, 1, Math.Max(1, Math.Min(sonRang - 1, 99)));
                var siens = _comptes.Droits(compte).ToHashSet();
                var droits = (source?.Droits ?? new HashSet<string>()).Where(siens.Contains).ToList();
                bool hors = source?.HorsStaff ?? horsStaff;
                int niveau = source?.Niveau ?? (hors ? Roles.Jugador : Roles.Moderador);

                string cle = "perso-" + Guid.NewGuid().ToString("N")[..8];
                long id = magasin.CreerRole(cle, nom, Math.Min(niveau, Math.Max(_comptes.Role(compte), Roles.Jugador)), rang, hors, droits);
                return Task.FromResult(ReponseAdmin.Bien(new { bien = true, id }));
            });
        }

        /// <summary>Un rôle ne peut pas donner un droit qu'il n'a pas, ni toucher un rang égal au sien [S2.22, S2.23].</summary>
        private Task<ReponseAdmin> ChangerRoleAsync(DemandeAdmin d, MagasinDroits magasin, RoleStaff role)
        {
            string nom = Texte(d.Corps, "nom").Trim();
            if (nom.Length > 40) return Task.FromResult(ReponseAdmin.Erreur(400, "nom", "Un nom de 40 caractères au plus."));

            List<string>? droits = null;
            using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(d.Corps) ? "{}" : d.Corps))
                if (doc.RootElement.TryGetProperty("droits", out var liste) && liste.ValueKind == JsonValueKind.Array)
                    droits = liste.EnumerateArray().Select(x => x.GetString() ?? "").Distinct().ToList();
            if (droits?.Any(x => !DroitsStaff.Connu(x)) == true)
                return Task.FromResult(ReponseAdmin.Erreur(400, "droit-inconnu", "Ce droit n'existe pas."));

            var ajoutes = droits?.Except(role.Droits).ToList() ?? new List<string>();
            var retires = droits == null ? new List<string>() : role.Droits.Except(droits).ToList();

            return GesteAsync(d, DroitsStaff.RolesGerer, "role.change", role.Nom, new { nom, ajoutes, retires }, (compte, _) =>
            {
                if (role.Cle == MatriceDepart.Fondateur)
                    return Task.FromResult(ReponseAdmin.Erreur(403, "fondateur", "Le fondateur a tous les droits, ça ne se change pas."));
                if (_comptes.Rang(compte) <= role.Rang)
                    return Task.FromResult(ReponseAdmin.Erreur(403, "rang", "Seulement un rôle plus bas que le vôtre."));
                var siens = _comptes.Droits(compte).ToHashSet();
                if (ajoutes.FirstOrDefault(Autorisations.ReserveAuFondateur) is { } reserve)
                    return Task.FromResult(ReponseAdmin.Erreur(403, "fondateur-seul", $"Réservé au fondateur, ça ne se donne pas à un rôle : {NomDroit(reserve)}."));
                if (ajoutes.FirstOrDefault(x => !siens.Contains(x)) is { } manquant)
                    return Task.FromResult(ReponseAdmin.Erreur(403, "droit-manquant", $"On ne donne pas un droit qu'on n'a pas : {NomDroit(manquant)}."));

                if (nom.Length >= 2 && nom != role.Nom) magasin.RenommerRole(role.Id, nom);
                if (droits != null) magasin.ChangerCases(role.Id, droits);
                return Task.FromResult(ReponseAdmin.Bien(new { bien = true, ajoutes = ajoutes.Count, retires = retires.Count }));
            });
        }

        // ─── L'équipe, et un compte ─────────────────────────────────────────────────────────

        private ReponseAdmin LireEquipe(MagasinDroits magasin)
        {
            var roles = magasin.Roles();
            return ReponseAdmin.Bien(new
            {
                membres = magasin.Equipe().Select(x =>
                {
                    var role = Autorisations.RoleDe(x.Compte);
                    return new
                    {
                        compte = x.Compte, login = x.Login, pseudo = x.Pseudo, niveau = x.Niveau,
                        role = role?.Id ?? 0, nomRole = Autorisations.NomRole(x.Compte), rang = _comptes.Rang(x.Compte),
                        fondateur = _comptes.EstFondateur(x.Compte), derniereConnexion = x.DerniereConnexion, deuxFa = x.DeuxFa, compteTest = x.CompteTest,
                        exceptions = magasin.Exceptions(x.Compte).Select(e => new { e.Droit, nom = NomDroit(e.Droit), e.Accorde, e.Motif, e.Par, e.Quand }),
                    };
                }),
                roles = roles.Where(r => r.Cle != MatriceDepart.Fondateur).Select(r => new { id = r.Id, nom = r.Nom, rang = r.Rang, horsStaff = r.HorsStaff }),
            });
        }

        /// <summary>Donner un rôle : il pose aussi le niveau de 1 à 5, seul à être lu par le launcher et le mod.</summary>
        private Task<ReponseAdmin> DonnerRoleAsync(DemandeAdmin d, MagasinDroits magasin, long cible)
        {
            long idRole = Nombre(d.Corps, "role");
            string motif = Texte(d.Corps, "motif").Trim();
            var role = idRole > 0 ? magasin.Role(idRole) : null;
            if (idRole > 0 && role == null) return Task.FromResult(ReponseAdmin.Erreur(404, "role", "Ce rôle n'existe pas."));

            return GesteAsync(d, DroitsStaff.RolesAttribuer, "role.donne", cible.ToString(CultureInfo.InvariantCulture), new { role = role?.Nom ?? "aucun", motif }, (compte, _) =>
            {
                if (role?.Cle == MatriceDepart.Fondateur)
                    return Task.FromResult(ReponseAdmin.Erreur(403, "fondateur", "Il n'y a qu'un fondateur : il se règle sur le serveur."));
                if (role != null && _comptes.Rang(compte) <= role.Rang)
                    return Task.FromResult(ReponseAdmin.Erreur(403, "rang", "On ne donne qu'un rôle plus bas que le sien."));
                return Task.FromResult(magasin.PoserRole(cible, role?.Id, role?.Niveau ?? Roles.Jugador)
                    ? ReponseAdmin.Bien(new { bien = true })
                    : ReponseAdmin.Erreur(404, "compte", "Ce compte n'existe pas."));
            }, compteCible: cible);
        }

        /// <summary>Une exception pour une personne : rare, avec un motif, et un droit qu'on a soi-même [S2.22].</summary>
        private Task<ReponseAdmin> ExceptionDroitAsync(DemandeAdmin d, MagasinDroits magasin, long cible)
        {
            string droit = Texte(d.Corps, "droit");
            string motif = Texte(d.Corps, "motif").Trim();
            bool retirer = Booleen(d.Corps, "retirer");
            bool accorde = Booleen(d.Corps, "accorde");
            if (!DroitsStaff.Connu(droit)) return Task.FromResult(ReponseAdmin.Erreur(400, "droit-inconnu", "Ce droit n'existe pas."));
            if (!retirer && motif.Length == 0) return Task.FromResult(ReponseAdmin.Erreur(400, "motif", "Le motif est obligatoire : une exception reste rare."));

            return GesteAsync(d, DroitsStaff.RolesGerer, "droit.exception", cible.ToString(CultureInfo.InvariantCulture), new { droit, accorde, retirer, motif }, (compte, nom) =>
            {
                if (retirer)
                {
                    magasin.RetirerExceptions(cible, droit);
                    return Task.FromResult(ReponseAdmin.Bien(new { bien = true }));
                }
                if (accorde && Autorisations.ReserveAuFondateur(droit))
                    return Task.FromResult(ReponseAdmin.Erreur(403, "fondateur-seul", "Réservé au fondateur : ça ne se donne pas en exception."));
                if (accorde && !_comptes.A(compte, droit))
                    return Task.FromResult(ReponseAdmin.Erreur(403, "droit-manquant", "On ne donne pas un droit qu'on n'a pas."));
                magasin.PoserException(cible, droit, accorde, motif, $"{nom} (compte {compte})", DateTime.UtcNow);
                return Task.FromResult(ReponseAdmin.Bien(new { bien = true }));
            }, compteCible: cible);
        }

        /// <summary>Le départ d'un membre du staff [D8] : tout ce que le serveur peut couper, d'un coup ; le reste, on le lui dit.</summary>
        private Task<ReponseAdmin> DepartAsync(DemandeAdmin d, MagasinDroits magasin, Comptes.ServiceComptes s, long cible)
        {
            string motif = Texte(d.Corps, "motif").Trim();
            if (motif.Length == 0) return Task.FromResult(ReponseAdmin.Erreur(400, "motif", "Le motif est obligatoire."));

            return GesteAsync(d, DroitsStaff.RolesAttribuer, "staff.depart", cible.ToString(CultureInfo.InvariantCulture), new { motif }, (compte, nom) =>
            {
                string qui = $"{nom} (compte {compte})";
                var r = s.PartirDuStaff(cible, motif, qui);
                if (!r.Ok) return Task.FromResult(Rendre(r));
                magasin.PoserRole(cible, null, Roles.Jugador);
                int exceptions = magasin.RetirerExceptions(cible);
                int demandes = _validation()?.AnnulerCellesDe(cible, compte, nom) ?? 0;
                return Task.FromResult(ReponseAdmin.Bien(new
                {
                    bien = true, exceptions, demandes,
                    aFaireALaMain = new[]
                    {
                        "Retirer son rôle sur le Discord du staff.",
                        "Retirer sa clé du VPN d'administration, s'il en a une.",
                        "Le retirer de la page « L'équipe » du site.",
                        "Changer les secrets qu'il a pu voir (procédure : docs/depart-staff.md).",
                    },
                }));
            }, compteCible: cible);
        }
    }
}
