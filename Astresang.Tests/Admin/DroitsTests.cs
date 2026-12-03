using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Tests.Comptes;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>La matrice de départ et le registre des commandes : ce qui a été validé ne bouge pas par accident.</summary>
    public sealed class MatriceDepartTests
    {
        [Theory]
        [InlineData("fondateur", 68)]
        [InlineData("admin", 61)]
        [InlineData("chef_modo", 33)]
        [InlineData("modo", 16)]
        [InlineData("animateur", 15)]
        [InlineData("support", 10)]
        [InlineData("beta_testeur", 1)]
        public void Chaque_role_a_ses_droits_valides(string cle, int combien)
        {
            var role = MatriceDepart.Roles.Single(r => r.Cle == cle);
            Assert.Equal(combien, MatriceDepart.Droits.Count(d => MatriceDepart.Coche(d, role)));
        }

        [Fact]
        public void Vingt_gestes_a_deux_et_soixante_huit_droits_tous_differents()
        {
            Assert.Equal(20, MatriceDepart.Droits.Count(d => d.DoubleValidation));
            Assert.Equal(68, DroitsStaff.Tous.Distinct().Count());
            Assert.All(MatriceDepart.TresGraves, g => Assert.True(DroitsStaff.Connu(g), g));
        }

        [Theory]
        [InlineData(5, "admin")]
        [InlineData(4, "chef_modo")]
        [InlineData(3, "animateur")]
        [InlineData(2, "modo")]
        public void Un_ancien_niveau_donne_un_role_de_depart(int niveau, string cle)
            => Assert.Equal(cle, MatriceDepart.DuNiveau(niveau)!.Cle);

        [Fact]
        public void Le_niveau_de_chaque_role_reste_ce_que_lisent_le_launcher_et_le_mod()
        {
            int Niveau(string cle) => MatriceDepart.Roles.Single(r => r.Cle == cle).Niveau;
            Assert.Equal(Roles.Administrador, Niveau("fondateur"));
            Assert.Equal(Roles.Administrador, Niveau("admin"));
            Assert.Equal(Roles.Jugador, Niveau("beta_testeur"));
            Assert.Null(MatriceDepart.DuNiveau(Roles.Jugador));
        }

        [Theory]
        [InlineData(".kamas")]
        [InlineData(".level")]
        [InlineData(".teleport")]
        [InlineData(".relative")]
        [InlineData(".shop")]
        [InlineData(".size")]
        [InlineData(".item")]
        [InlineData(".itemset")]
        [InlineData(".receta")]
        [InlineData(".packets")]
        [InlineData(".gremio")]
        [InlineData(".raid")]
        [InlineData(".oficio")]
        [InlineData(".oficios")]
        [InlineData(".forgegod")]
        [InlineData(".dream")]
        [InlineData(".reglage")]
        [InlineData(".redemarrage")]
        [InlineData(".garder")]
        [InlineData(".combats")]
        [InlineData(".gagner")]
        [InlineData(".annuler")]
        [InlineData(".observer")]
        public void Toute_commande_a_sa_ligne_et_un_droit_qui_existe(string commande)
        {
            Assert.True(RegistreCommandes.Connait(commande));
            string? droit = RegistreCommandes.Droit(commande, "");
            if (commande == ".gremio") Assert.Null(droit);
            else Assert.True(DroitsStaff.Connu(droit!), droit);
        }

        [Fact]
        public void Une_commande_oubliee_demande_un_droit_du_haut()
        {
            string droit = RegistreCommandes.Droit(".nouvelle", "")!;
            Assert.False(DroitsStaff.A(Roles.GameMaster, droit));
            Assert.True(DroitsStaff.A(Roles.Administrador, droit));
        }

        [Fact]
        public void Un_modo_n_a_pas_level()
        {
            string droit = RegistreCommandes.Droit(".level", "200")!;
            Assert.Equal("progression.modifier", droit);
            Assert.False(DroitsStaff.A(Roles.Moderador, droit));
        }
    }

    [Collection("Réglages du serveur")]
    public sealed class RegistreDonsTests
    {
        [Theory]
        [InlineData("100", "monnaies.donner")]
        [InlineData("100000", "monnaies.donner")]
        [InlineData("100001", "monnaies.grosse_somme")]
        [InlineData("-5", "monnaies.grosse_somme")]
        public void Petite_ou_grosse_somme(string montant, string droit)
            => Assert.Equal(droit, RegistreCommandes.Droit(".kamas", montant));

        [Theory]
        [InlineData("annuler", true)]
        [InlineData("5 maintenance", false)]
        public void Annuler_un_redemarrage_en_jeu_n_attend_personne(string arguments, bool attendu)
            => Assert.Equal(attendu, RegistreCommandes.SansDeuxieme(".redemarrage", arguments));

        [Fact]
        public void Sans_liste_tout_objet_est_rare_et_la_purge_reste_au_fondateur()
        {
            Assert.Equal("objets.donner_rare", RegistreCommandes.Droit(".item", "2469"));
            Assert.Equal("objets.donner_rare", RegistreCommandes.Droit(".item", "2469 5"));
            Assert.Equal("serveur.regler", RegistreCommandes.Droit(".combats", "purge"));
            Assert.Equal("combats.observer", RegistreCommandes.Droit(".combats", "12"));
        }
    }

    /// <summary>Des comptes pour de faux, avec leurs droits, et la vraie double validation sur une vraie base.</summary>
    internal sealed class ComptesAvecDroits : IComptesAdmin
    {
        public Dictionary<string, long> Jetons { get; } = new()
        {
            ["fondateur"] = 1, ["admin"] = 2, ["admin2"] = 3, ["modo"] = 4, ["chef"] = 5, ["lie"] = 6,
        };

        public long Resoudre(string? jeton) => jeton != null && Jetons.TryGetValue(jeton, out long c) ? c : 0;
        public int Role(long compte) => compte switch { 1 or 2 or 3 or 6 => Roles.Administrador, 5 => Roles.GameMaster, 4 => Roles.Moderador, _ => Roles.Jugador };
        public string Nom(long compte) => $"compte{compte}";
        public bool EstFondateur(long compte) => compte == 1;
        public bool A(long compte, string droit) => compte == 1 ? DroitsStaff.Connu(droit) : DroitsStaff.A(Role(compte), droit);
        public IReadOnlyList<string> Droits(long compte) => compte == 1 ? DroitsStaff.Tous : DroitsStaff.De(Role(compte));
        public string NomRole(long compte) => EstFondateur(compte) ? "Fondateur" : MatriceDepart.DuNiveau(Role(compte))?.Nom ?? "Joueur";
        public int Rang(long compte) => compte == 1 ? int.MaxValue : MatriceDepart.DuNiveau(Role(compte))?.Rang ?? 0;
        public bool PeutAgirSur(long acteur, long cible) => cible != 1 && (acteur == 1 || Rang(acteur) > Rang(cible));
        public bool SansValidation(long compte) => compte == 1;
        public bool Lies(long a, long b) => (a == 2 && b == 6) || (a == 6 && b == 2);
        public long CompteDuPersonnage(long personnage) => personnage == 100 ? 3 : 0;
        public long CompteDuLogin(string login) => 0;
        public int MinutesInactivite => 30;
    }

    [Collection("Réglages du serveur")]
    public sealed class DoubleValidationTests : IDisposable
    {
        private const string Cle = "cle";

        private readonly Banc _b = new();
        private readonly JournalJetable _journal = new();
        private readonly ActionsFausses _actions = new();
        private readonly MagasinDroits _magasin;
        private readonly DoubleValidation _validation;
        private readonly ApiAdmin _api;

        public DoubleValidationTests()
        {
            JournalStaff.Brancher(_journal.Magasin);
            _magasin = new MagasinDroits(_b.Magasin.Conexion);
            _magasin.Semer();
            Autorisations.Brancher(_magasin);
            _validation = new DoubleValidation(_magasin, () => _b.Maintenant);
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), _actions, null, () => _validation);
        }

        public void Dispose()
        {
            Autorisations.Brancher(null);
            JournalStaff.Brancher(null);
            _journal.Dispose();
            _b.Dispose();
        }

        private Task<ReponseAdmin> Appel(string methode, string route, string? jeton, object? corps = null)
            => _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, "", Cle, jeton, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement.Clone();

        private List<LigneStaff> Lignes() => _journal.Magasin.Dernieres(100).OrderBy(l => l.N).ToList();

        [Fact]
        public async Task Un_geste_coche_attend_un_deuxieme_et_rien_n_est_fait()
        {
            var r = await Appel("POST", "redemarrer", "admin", new { minutes = 5, motif = "essai" });
            Assert.Equal(202, r.Code);
            Assert.Equal("double-validation", Json(r).GetProperty("code").GetString());
            Assert.Empty(_actions.Faits);
            Assert.Contains(Lignes(), l => l.Action == "validation.demande" && l.Compte == 2);
            Assert.DoesNotContain(Lignes(), l => l.Action == "redemarrage");
        }

        [Fact]
        public async Task Le_fondateur_passe_tout_de_suite()
        {
            var r = await Appel("POST", "redemarrer", "fondateur", new { minutes = 5, motif = "essai" });
            Assert.Equal(200, r.Code);
            Assert.Single(_actions.Faits);
            Assert.Empty(_magasin.Demandes(EtatDemande.EnAttente));
        }

        [Fact]
        public async Task Le_deuxieme_valide_le_geste_part_et_les_deux_noms_vont_au_journal()
        {
            long id = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 5, motif = "essai" })).GetProperty("demande").GetInt64();

            var r = await Appel("POST", $"validations/{id}/valider", "admin2");
            Assert.Equal(200, r.Code);
            Assert.Equal(new[] { "redemarrage:5:essai" }, _actions.Faits);
            Assert.Equal(EtatDemande.Faite, _magasin.Demande(id)!.Etat);

            Assert.Contains(Lignes(), l => l.Action == "validation.validee" && l.Compte == 3);
            var geste = Lignes().Single(l => l.Action == "redemarrage");
            Assert.Equal(2, geste.Compte);
            Assert.Contains("compte3", geste.Details);
        }

        [Fact]
        public async Task On_ne_se_valide_pas_soi_meme_ni_par_son_compte_lie_ni_sans_le_droit()
        {
            long id = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 5, motif = "essai" })).GetProperty("demande").GetInt64();

            Assert.Equal("soi-meme", Json(await Appel("POST", $"validations/{id}/valider", "admin")).GetProperty("code").GetString());
            Assert.Equal("compte-lie", Json(await Appel("POST", $"validations/{id}/valider", "lie")).GetProperty("code").GetString());
            Assert.Equal("droit", Json(await Appel("POST", $"validations/{id}/valider", "modo")).GetProperty("code").GetString());
            Assert.Empty(_actions.Faits);
            Assert.Equal(EtatDemande.EnAttente, _magasin.Demande(id)!.Etat);
        }

        [Fact]
        public async Task Une_demande_ne_se_valide_qu_une_fois()
        {
            long id = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 5, motif = "essai" })).GetProperty("demande").GetInt64();
            Assert.Equal(200, (await Appel("POST", $"validations/{id}/valider", "admin2")).Code);
            Assert.Equal(409, (await Appel("POST", $"validations/{id}/valider", "fondateur")).Code);
            Assert.Single(_actions.Faits);
        }

        [Fact]
        public async Task Le_meme_geste_redemande_ne_double_pas_la_file()
        {
            var a = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 5, motif = "essai" })).GetProperty("demande").GetInt64();
            var b = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 5, motif = "essai" })).GetProperty("demande").GetInt64();
            Assert.Equal(a, b);
            Assert.Single(_magasin.Demandes(EtatDemande.EnAttente));
        }

        [Fact]
        public async Task Refusee_ou_annulee_ou_expiree_elle_ne_part_jamais()
        {
            long refusee = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 1, motif = "a" })).GetProperty("demande").GetInt64();
            Assert.Equal(200, (await Appel("POST", $"validations/{refusee}/refuser", "admin2", new { motif = "non" })).Code);
            Assert.Equal(409, (await Appel("POST", $"validations/{refusee}/valider", "admin2")).Code);

            long annulee = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 2, motif = "b" })).GetProperty("demande").GetInt64();
            Assert.Equal(403, (await Appel("POST", $"validations/{annulee}/annuler", "admin2")).Code);
            Assert.Equal(200, (await Appel("POST", $"validations/{annulee}/annuler", "admin")).Code);

            long expiree = Json(await Appel("POST", "redemarrer", "admin", new { minutes = 3, motif = "c" })).GetProperty("demande").GetInt64();
            _b.Maintenant = _b.Maintenant.AddHours(25);
            Assert.Equal("expiree", Json(await Appel("POST", $"validations/{expiree}/valider", "admin2")).GetProperty("code").GetString());

            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task Un_demandeur_qui_a_perdu_son_droit_ne_part_pas_a_la_validation()
        {
            var comptes = new ComptesAvecDroits();
            var api = new ApiAdmin(() => Cle, new ComptesQuiPerdent(comptes), _actions, null, () => _validation);
            var r = await api.RepondreAsync(new DemandeAdmin("POST", "/admin/v1/redemarrer", "", Cle, "admin", JsonSerializer.Serialize(new { minutes = 5, motif = "x" })));
            long id = Json(r).GetProperty("demande").GetInt64();
            ComptesQuiPerdent.Perdu = true;
            try
            {
                var v = await api.RepondreAsync(new DemandeAdmin("POST", $"/admin/v1/validations/{id}/valider", "", Cle, "admin2", ""));
                Assert.Equal(403, v.Code);
                Assert.Empty(_actions.Faits);
                Assert.Equal(EtatDemande.Echec, _magasin.Demande(id)!.Etat);
            }
            finally { ComptesQuiPerdent.Perdu = false; }
        }

        private sealed class ComptesQuiPerdent(ComptesAvecDroits c) : IComptesAdmin
        {
            public static bool Perdu;
            public long Resoudre(string? jeton) => c.Resoudre(jeton);
            public int Role(long compte) => c.Role(compte);
            public string Nom(long compte) => c.Nom(compte);
            public bool EstFondateur(long compte) => c.EstFondateur(compte);
            public bool A(long compte, string droit) => !(Perdu && compte == 2) && c.A(compte, droit);
            public IReadOnlyList<string> Droits(long compte) => c.Droits(compte);
            public string NomRole(long compte) => c.NomRole(compte);
            public int Rang(long compte) => c.Rang(compte);
            public bool PeutAgirSur(long acteur, long cible) => c.PeutAgirSur(acteur, cible);
            public bool SansValidation(long compte) => c.SansValidation(compte);
            public bool Lies(long a, long b) => c.Lies(a, b);
            public long CompteDuPersonnage(long personnage) => c.CompteDuPersonnage(personnage);
            public long CompteDuLogin(string login) => c.CompteDuLogin(login);
            public int MinutesInactivite => c.MinutesInactivite;
        }

        [Fact]
        public async Task La_page_choisit_quels_gestes_demandent_un_deuxieme()
        {
            Assert.Equal(202, (await Appel("POST", "redemarrer", "admin", new { minutes = 5, motif = "a" })).Code);

            var r = await Appel("PUT", "validations/regles", "fondateur", new { regles = new[] { new { droit = "serveur.piloter", doubleValidation = false, tresGrave = false } } });
            Assert.Equal(200, r.Code);
            Assert.Contains(Lignes(), l => l.Action == "validation.regles" && l.Compte == 1);

            Assert.Equal(200, (await Appel("POST", "redemarrer", "admin", new { minutes = 6, motif = "b" })).Code);
            Assert.Equal(403, (await Appel("PUT", "validations/regles", "admin", new { regles = new[] { new { droit = "serveur.piloter", doubleValidation = true, tresGrave = false } } })).Code);
        }

        [Fact]
        public async Task Annuler_un_redemarrage_n_attend_personne()
        {
            Assert.Equal(200, (await Appel("POST", "redemarrer", "admin", new { annuler = true })).Code);
            Assert.Equal(new[] { "redemarrage-annule" }, _actions.Faits);
        }

        [Fact]
        public async Task Sur_le_rang_personne_n_agit_sur_egal_ni_plus_haut()
        {
            // Le personnage 100 est au compte 3, administrateur : le chef modo ne l'expulse pas, un autre admin non plus.
            var chef = await Appel("POST", "joueurs/100/expulser", "chef", new { motif = "x" });
            Assert.Equal(403, chef.Code);
            Assert.Equal("rang", Json(chef).GetProperty("code").GetString());
            Assert.Equal(403, (await Appel("POST", "joueurs/100/expulser", "admin", new { motif = "x" })).Code);
            Assert.Empty(_actions.Faits);
            Assert.Contains(Lignes(), l => l.Action == "refus.expulsion" && l.Compte == 5);

            Assert.Equal(200, (await Appel("POST", "joueurs/100/expulser", "fondateur", new { motif = "x" })).Code);
        }

        [Fact]
        public async Task Moi_donne_le_nom_du_role_et_ses_droits()
        {
            var moi = Json(await Appel("GET", "moi", "chef"));
            Assert.Equal("Chef modo", moi.GetProperty("roleNom").GetString());
            Assert.Equal(33, moi.GetProperty("droits").GetArrayLength());
        }

        [Fact]
        public void Au_redemarrage_les_gestes_du_panel_sont_a_refaire_mais_pas_les_commandes_du_jeu()
        {
            long panel = _validation.Demander("serveur.piloter", "redemarrage", "", "", 2, "a", JournalStaff.OriginePanel).Id;
            long jeu = _validation.PourCommande("objets.donner_rare", 2, "a", ".item", ".item 5").Demande;
            Assert.Equal(1, _validation.ExpirerAuDemarrage());
            Assert.Equal(EtatDemande.Expiree, _magasin.Demande(panel)!.Etat);
            Assert.Equal(EtatDemande.EnAttente, _magasin.Demande(jeu)!.Etat);
        }

        [Fact]
        public void Une_commande_du_jeu_validee_passe_une_seule_fois_quand_on_la_retape()
        {
            var premiere = _validation.PourCommande("objets.donner_rare", 2, "a", ".item", ".item 5");
            Assert.False(premiere.Passe);
            var demande = _magasin.Demande(premiere.Demande)!;
            Assert.True(_validation.Prendre(demande, 3, "b", EtatDemande.Validee));

            var autreCommande = _validation.PourCommande("objets.donner_rare", 2, "a", ".item", ".item 6");
            Assert.False(autreCommande.Passe);

            var retapee = _validation.PourCommande("objets.donner_rare", 2, "a", ".item", ".item 5");
            Assert.True(retapee.Passe);
            Assert.Equal("b", retapee.NomValideur);
            Assert.False(_validation.PourCommande("objets.donner_rare", 2, "a", ".item", ".item 5").Passe);
        }

        [Fact]
        public void Une_commande_validee_trop_tard_redemande()
        {
            var premiere = _validation.PourCommande("objets.donner_rare", 2, "a", ".item", ".item 5");
            Assert.True(_validation.Prendre(_magasin.Demande(premiere.Demande)!, 3, "b", EtatDemande.Validee));
            _b.Maintenant = _b.Maintenant.AddMinutes(11);
            Assert.False(_validation.PourCommande("objets.donner_rare", 2, "a", ".item", ".item 5").Passe);
        }
    }

    /// <summary>Les rôles dans la base : créer, copier, cocher, et ce qu'on n'a pas le droit de faire.</summary>
    [Collection("Réglages du serveur")]
    public sealed class RolesEtEquipeTests : IDisposable
    {
        private const string Cle = "cle";

        private readonly Banc _b = new();
        private readonly JournalJetable _journal = new();
        private readonly MagasinDroits _magasin;
        private readonly ApiAdmin _api;

        public RolesEtEquipeTests()
        {
            JournalStaff.Brancher(_journal.Magasin);
            _magasin = new MagasinDroits(_b.Magasin.Conexion);
            _magasin.Semer();
            Autorisations.Brancher(_magasin);
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), new ActionsFausses(), () => _b.Service, null);

            // Pour les faux comptes, le numéro 1 est le fondateur et le 2 à 6 du staff : les comptes des tests viennent après.
            for (int i = 0; i < 6; i++) _b.Actif($"reserve{i}", $"reserve{i}@example.com");
        }

        public void Dispose()
        {
            Autorisations.Brancher(null);
            JournalStaff.Brancher(null);
            _journal.Dispose();
            _b.Dispose();
        }

        private Task<ReponseAdmin> Appel(string methode, string route, string? jeton, object? corps = null)
            => _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, "", Cle, jeton, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement.Clone();

        [Fact]
        public void Semer_une_seule_fois_ne_defait_pas_ce_que_la_page_a_change()
        {
            var modo = _magasin.RoleParCle("modo")!;
            Assert.Equal(16, modo.Droits.Count);
            _magasin.ChangerCases(modo.Id, new[] { "panel.acceder" });
            _magasin.Semer();
            Assert.Single(_magasin.RoleParCle("modo")!.Droits);
            Assert.Equal(7, _magasin.Roles().Count);
            Assert.Equal(68, _magasin.Regles().Count);
            Assert.Equal(20, _magasin.Regles().Count(r => r.Double));
        }

        [Fact]
        public async Task Copier_un_role_puis_cocher_journalise()
        {
            var modo = _magasin.RoleParCle("modo")!;
            var cree = await Appel("POST", "roles", "fondateur", new { nom = "Modo de nuit", copieDe = modo.Id });
            Assert.Equal(200, cree.Code);
            long id = Json(cree).GetProperty("id").GetInt64();
            var copie = _magasin.Role(id)!;
            Assert.Equal(16, copie.Droits.Count);
            Assert.Equal(modo.Niveau, copie.Niveau);

            var droits = copie.Droits.Append("journaux.lire").ToList();
            Assert.Equal(200, (await Appel("PUT", $"roles/{id}", "fondateur", new { droits })).Code);
            Assert.Contains("journaux.lire", _magasin.Role(id)!.Droits);
            var ligne = _journal.Magasin.Dernieres(10).First(l => l.Action == "role.change");
            Assert.Contains("journaux.lire", ligne.Details);
        }

        [Fact]
        public async Task Seul_le_droit_de_gerer_les_roles_ouvre_ces_routes()
        {
            Assert.Equal(403, (await Appel("POST", "roles", "admin", new { nom = "Essai" })).Code);
            long modo = _magasin.RoleParCle("modo")!.Id;
            Assert.Equal(403, (await Appel("PUT", $"roles/{modo}", "admin", new { droits = new[] { "panel.acceder" } })).Code);
        }

        [Fact]
        public async Task Le_fondateur_ne_se_change_pas_et_un_role_de_depart_ne_se_retire_pas()
        {
            long fondateur = _magasin.RoleParCle(MatriceDepart.Fondateur)!.Id;
            Assert.Equal("fondateur", Json(await Appel("PUT", $"roles/{fondateur}", "fondateur", new { droits = new[] { "panel.acceder" } })).GetProperty("code").GetString());
            Assert.Equal(68, _magasin.Role(fondateur)!.Droits.Count);
            Assert.Equal(400, (await Appel("DELETE", $"roles/{_magasin.RoleParCle("modo")!.Id}", "fondateur")).Code);
        }

        [Fact]
        public async Task Un_droit_inconnu_est_refuse()
            => Assert.Equal(400, (await Appel("PUT", $"roles/{_magasin.RoleParCle("modo")!.Id}", "fondateur", new { droits = new[] { "droit.invente" } })).Code);

        [Fact]
        public async Task Donner_un_role_pose_aussi_le_niveau_que_lit_le_launcher()
        {
            long compte = _b.Actif();
            long chef = _magasin.RoleParCle("chef_modo")!.Id;
            Assert.Equal(200, (await Appel("POST", $"comptes/{compte}/role", "fondateur", new { role = chef })).Code);
            Assert.Equal(Roles.GameMaster, _b.Magasin.ParId(compte)!.Role);

            long beta = _magasin.RoleParCle("beta_testeur")!.Id;
            Assert.Equal(200, (await Appel("POST", $"comptes/{compte}/role", "fondateur", new { role = beta })).Code);
            Assert.Equal(Roles.Jugador, _b.Magasin.ParId(compte)!.Role);
            Assert.True(_magasin.LireCompte(compte, out _, out long? role) && role == beta);
        }

        [Fact]
        public async Task On_ne_donne_qu_un_role_plus_bas_que_le_sien_et_pas_celui_de_fondateur()
        {
            long compte = _b.Actif();
            long admin = _magasin.RoleParCle("admin")!.Id;
            Assert.Equal("rang", Json(await Appel("POST", $"comptes/{compte}/role", "admin", new { role = admin })).GetProperty("code").GetString());
            long fondateur = _magasin.RoleParCle(MatriceDepart.Fondateur)!.Id;
            Assert.Equal("fondateur", Json(await Appel("POST", $"comptes/{compte}/role", "fondateur", new { role = fondateur })).GetProperty("code").GetString());
        }

        [Fact]
        public async Task Une_exception_demande_un_motif_et_se_voit()
        {
            long compte = _b.Actif();
            Assert.Equal("motif", Json(await Appel("POST", $"comptes/{compte}/droit", "fondateur", new { droit = "journaux.lire", accorde = true })).GetProperty("code").GetString());
            Assert.Equal(200, (await Appel("POST", $"comptes/{compte}/droit", "fondateur", new { droit = "journaux.lire", accorde = true, motif = "remplacement" })).Code);
            Assert.True(_magasin.Exceptions(compte).Single().Accorde);
            Assert.Contains(_journal.Magasin.Dernieres(10), l => l.Action == "droit.exception");
            Assert.Equal(200, (await Appel("POST", $"comptes/{compte}/droit", "fondateur", new { droit = "journaux.lire", retirer = true })).Code);
            Assert.Empty(_magasin.Exceptions(compte));
        }

        [Fact]
        public async Task Le_depart_coupe_tout_d_un_coup()
        {
            long joueur = _b.Actif();
            Assert.True(_b.Service.CreerCompteStaff(joueur, "lina-staff", "autre mot de passe", "staff@example.com", "LinaStaff", Roles.Moderador).Ok);
            long staff = _b.Magasin.ParLogin("lina-staff")!.Id;
            _magasin.PoserRole(staff, _magasin.RoleParCle("modo")!.Id, Roles.Moderador);
            _magasin.PoserException(staff, "journaux.lire", true, "essai", "moi", _b.Maintenant);

            var r = await Appel("POST", $"comptes/{staff}/depart", "fondateur", new { motif = "il part" });
            Assert.Equal(200, r.Code);
            Assert.True(Json(r).GetProperty("aFaireALaMain").GetArrayLength() > 0);

            var apres = _b.Magasin.ParId(staff)!;
            Assert.Equal(Roles.Jugador, apres.Role);
            Assert.Equal(EtatCompte.Verrouille, apres.Etat);
            Assert.Empty(_magasin.Exceptions(staff));
            Assert.Contains(staff, _b.Deconnectes);
            Assert.Contains(_b.AlertesStaff, a => a.Contains("Départ du staff"));
            Assert.Contains(_journal.Magasin.Dernieres(10), l => l.Action == "staff.depart");
            Assert.Equal(EtatCompte.Actif, _b.Magasin.ParId(joueur)!.Etat);
        }

        [Fact]
        public async Task Le_depart_demande_un_motif_et_le_rang()
        {
            long compte = _b.Actif();
            Assert.Equal(400, (await Appel("POST", $"comptes/{compte}/depart", "fondateur", new { motif = " " })).Code);
            Assert.Equal(403, (await Appel("POST", "comptes/1/depart", "admin", new { motif = "non" })).Code);
        }
    }

    /// <summary>Les garde-fous du fondateur et les comptes liés, sur le vrai service des comptes.</summary>
    [Collection("Réglages du serveur")]
    public sealed class GardeFousFondateurTests : IDisposable
    {
        private readonly Banc _b = new();

        public void Dispose() => _b.Dispose();

        private void Connecter(ClientCompte client, string login, bool attendu)
        {
            var r = _b.Service.Connecter(new DemandeConnexion(login, "mot de passe sur", client));
            Assert.Equal(attendu, r.Motif != "identifiants");
        }

        [Fact]
        public void Le_fondateur_seulement_depuis_ses_adresses_ou_appareils()
        {
            long f = _b.Actif();
            _b.Regles = _b.Regles with { CompteFondateur = f, IpsFondateur = new[] { "203.0.113.9" } };

            Connecter(new ClientCompte("198.51.100.7", "pc-inconnu", "PC inconnu"), "lina", false);
            Assert.Contains(_b.AlertesStaff, a => a.Contains("fondateur"));

            Connecter(new ClientCompte("203.0.113.9", "pc-inconnu", "PC inconnu"), "lina", true);
            Connecter(new ClientCompte("127.0.0.1", "pc-autre", "Ce PC"), "lina", true);
        }

        [Fact]
        public void Un_autre_compte_ne_change_pas()
        {
            long f = _b.Actif();
            long autre = _b.Actif("zoe", "zoe@example.com");
            Assert.NotEqual(f, autre);
            _b.Regles = _b.Regles with { CompteFondateur = f, IpsFondateur = new[] { "203.0.113.9" } };
            Connecter(new ClientCompte("198.51.100.7", "pc-zoe", "PC"), "zoe", true);
        }

        [Fact]
        public void La_2fa_se_redemande_apres_le_delai_et_le_code_la_remet_a_jour()
        {
            long id = _b.Actif();
            _b.Magasin.Mettre(id, ("Role", Roles.Moderador));
            var (secret, _) = _b.DeuxFa(id);
            var connexion = _b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", _b.Pc(), false, "", EspaceSession.Panel));
            Assert.True(connexion.Ok, connexion.Motif);
            string jeton = EntrerAvecCode(connexion.Corps!, id, secret);
            Assert.True(_b.Service.DeuxFaAJour(jeton));

            // La session reste vivante tant qu'elle sert, mais la 2FA vieillit.
            _b.Maintenant = _b.Maintenant.AddMinutes(20);
            Assert.NotNull(_b.Service.Session(jeton, EspaceSession.Panel));
            _b.Maintenant = _b.Maintenant.AddMinutes(11);
            Assert.False(_b.Service.DeuxFaAJour(jeton));

            Assert.False(_b.Service.ConfirmerDeuxFa(jeton, "000000").Ok);
            Assert.False(_b.Service.DeuxFaAJour(jeton));

            Assert.True(_b.Service.ConfirmerDeuxFa(jeton, _b.CodeTotp(id, secret)).Ok);
            Assert.True(_b.Service.DeuxFaAJour(jeton));

            _b.Maintenant = _b.Maintenant.AddMinutes(29);
            Assert.True(_b.Service.DeuxFaAJour(jeton));
        }

        private string EntrerAvecCode(object corps, long id, string secret)
        {
            var doc = Banc.Json(corps);
            _b.Maintenant = _b.Maintenant.AddSeconds(31);
            var r = _b.Service.ValiderDefi(doc.GetProperty("defi").GetString()!, _b.CodeTotp(id, secret));
            Assert.True(r.Ok, r.Motif);
            return Banc.Json(r.Corps!).GetProperty("jeton").GetString()!;
        }

        [Fact]
        public void Une_action_tres_grave_d_un_appareil_inhabituel_envoie_un_email_au_fondateur()
        {
            long f = _b.Actif();
            _b.Magasin.Mettre(f, ("Role", Roles.Administrador));
            _b.Regles = _b.Regles with { CompteFondateur = f, IpsFondateur = new[] { "203.0.113.9" }, DeuxFaStaff = false };
            string jeton = Session(f, new ClientCompte("203.0.113.9", "pc-1", "Windows · pc-1"));
            _b.Service.AlerterGesteGrave(jeton, "role.change");
            Assert.DoesNotContain(_b.Magasin.Emails(500, 0, f), e => e.Genre == TextesEmails.ActionGrave);

            _b.Regles = _b.Regles with { IpsFondateur = new[] { "203.0.113.10" } };
            string ailleurs = Session(f, new ClientCompte("203.0.113.10", "pc-1", "Windows · pc-1"));
            _b.Regles = _b.Regles with { IpsFondateur = Array.Empty<string>() };
            _b.Service.AlerterGesteGrave(ailleurs, "role.change");
            Assert.Contains(_b.Magasin.Emails(500, 0, f), e => e.Genre == TextesEmails.ActionGrave && e.Texte.Contains("role.change"));
        }

        private string Session(long compte, ClientCompte client)
        {
            var r = _b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", client, false, "", EspaceSession.Panel));
            Assert.True(r.Ok, r.Motif);
            var doc = Banc.Json(r.Corps!);
            if (doc.GetProperty("etat").GetString() == "code-email")
            {
                r = _b.Service.ValiderDefi(doc.GetProperty("defi").GetString()!, Banc.CodeDe(_b.Email(compte, TextesEmails.CodeConnexion)));
                Assert.True(r.Ok, r.Motif);
                doc = Banc.Json(r.Corps!);
            }
            return doc.GetProperty("jeton").GetString()!;
        }

        [Fact]
        public void Comptes_lies_par_ip_foyer_ou_compte_joueur()
        {
            long a = _b.Actif();
            long b = _b.Actif("zoe", "zoe@example.com");
            Assert.False(_b.Magasin.ComptesLies(a, b));

            _b.Magasin.NoterConnexion(a, DateTime.UtcNow, "site", true, "", "x", "203.0.113.50", "", "", "");
            _b.Magasin.NoterConnexion(b, DateTime.UtcNow, "site", true, "", "y", "203.0.113.51", "", "", "");
            Assert.False(_b.Magasin.ComptesLies(a, b));

            _b.Magasin.NoterConnexion(b, DateTime.UtcNow, "site", true, "", "y", "203.0.113.50", "", "", "");
            Assert.True(_b.Magasin.ComptesLies(a, b));
        }

        [Fact]
        public void Une_ip_locale_ancienne_ou_ratee_ne_lie_personne()
        {
            long a = _b.Actif();
            long b = _b.Actif("zoe", "zoe@example.com");
            _b.Magasin.NoterConnexion(a, DateTime.UtcNow, "site", true, "", "x", "127.0.0.1", "", "", "");
            _b.Magasin.NoterConnexion(b, DateTime.UtcNow, "site", true, "", "y", "127.0.0.1", "", "", "");
            _b.Magasin.NoterConnexion(a, DateTime.UtcNow.AddDays(-40), "site", true, "", "x", "203.0.113.60", "", "", "");
            _b.Magasin.NoterConnexion(b, DateTime.UtcNow, "site", true, "", "y", "203.0.113.60", "", "", "");
            _b.Magasin.NoterConnexion(a, DateTime.UtcNow, "site", false, "", "x", "203.0.113.61", "", "", "");
            _b.Magasin.NoterConnexion(b, DateTime.UtcNow, "site", true, "", "y", "203.0.113.61", "", "", "");
            Assert.False(_b.Magasin.ComptesLies(a, b));
        }

        [Fact]
        public void Le_compte_staff_est_lie_a_son_compte_joueur()
        {
            long joueur = _b.Actif();
            Assert.True(_b.Service.CreerCompteStaff(joueur, "lina-staff", "autre mot de passe", "staff@example.com", "LinaStaff", Roles.Moderador).Ok);
            Assert.True(_b.Magasin.ComptesLies(joueur, _b.Magasin.ParLogin("lina-staff")!.Id));
        }
    }
}
