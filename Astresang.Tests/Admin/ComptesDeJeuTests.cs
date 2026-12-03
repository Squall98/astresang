using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Tests.Comptes;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Des personnages pour de faux : la fiche et l'effacement ne touchent pas à world.db.</summary>
    internal sealed class PersonnagesFaux : IPersonnagesComptes
    {
        public readonly Dictionary<long, List<PersonnageVu>> Par = new();
        public readonly List<long> Supprimes = new();

        public void Donner(long compte, params string[] noms)
        {
            if (!Par.TryGetValue(compte, out var l)) Par[compte] = l = new List<PersonnageVu>();
            foreach (string n in noms) l.Add(new PersonnageVu(compte * 100 + l.Count, n, 8, 12, ""));
        }

        public IReadOnlyList<PersonnageVu> De(long compte) => Par.TryGetValue(compte, out var l) ? l.ToList() : new List<PersonnageVu>();

        public IReadOnlyList<long> ComptesDuNom(string nom)
            => Par.Where(kv => kv.Value.Any(p => p.Nom.Contains(nom, StringComparison.OrdinalIgnoreCase))).Select(kv => kv.Key).ToList();

        public bool Supprimer(long personnage, long compte)
        {
            if (!Par.TryGetValue(compte, out var l) || l.RemoveAll(p => p.Id == personnage) == 0) return false;
            Supprimes.Add(personnage);
            return true;
        }
    }

    /// <summary>La fiche du compte (DP-11) par la vraie API, sur une vraie base des comptes.</summary>
    [Collection("Réglages du serveur")]
    public sealed class FicheDuCompteTests : IDisposable
    {
        private const string Cle = "cle";

        private readonly Banc _b = new();
        private readonly JournalJetable _journal = new();
        private readonly PersonnagesFaux _persos = new();
        private readonly List<string> _alertes = new();
        private readonly ApiAdmin _api;
        private readonly FichesComptes _fiches;

        public FicheDuCompteTests()
        {
            JournalStaff.Brancher(_journal.Magasin);
            _fiches = new FichesComptes(new MagasinFiches(_b.Magasin.Conexion), _b.Magasin, _b.Restrictions, _persos,
                new BoiteDeTest(_b.Magasin, () => _b.Maintenant), () => _b.Maintenant,
                deconnecter: c => _b.Service.DeconnecterPartout(c), alerteStaff: _alertes.Add);
            FichesComptes.Actuel = _fiches;
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), new ActionsFausses(), () => _b.Service, null);

            // Les faux comptes 1 à 6 sont le staff : les comptes des essais viennent après.
            for (int i = 0; i < 6; i++) _b.Actif($"reserve{i}", $"reserve{i}@example.com");
        }

        public void Dispose()
        {
            FichesComptes.Actuel = null;
            JournalStaff.Brancher(null);
            _journal.Dispose();
            _b.Dispose();
        }

        private Task<ReponseAdmin> Appel(string methode, string route, string? jeton, object? corps = null, string requete = "")
            => _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, requete, Cle, jeton, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement.Clone();

        private List<string> Actions() => _journal.Magasin.Dernieres(200, 0).Select(l => l.Action).ToList();

        // ─── La liste et la recherche ───────────────────────────────────────────────────────

        [Fact]
        public async Task La_liste_cherche_par_numero_nom_pseudo_adresse_et_nom_de_personnage()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            long bob = _b.Actif("bob", "robert@exemple.org");
            _persos.Donner(bob, "Tymaviejas");

            async Task<List<long>> Chercher(string q)
            {
                var r = await Appel("GET", "comptes", "admin", requete: "q=" + Uri.EscapeDataString(q));
                Assert.Equal(200, r.Code);
                return Json(r).GetProperty("comptes").EnumerateArray().Select(c => c.GetProperty("id").GetInt64()).ToList();
            }

            Assert.Equal(new[] { lina }, await Chercher("lina"));
            Assert.Equal(new[] { bob }, await Chercher("exemple.org"));
            Assert.Equal(new[] { bob }, await Chercher("maviej"));
            Assert.Contains(lina, await Chercher(lina.ToString()));
            Assert.Equal(new[] { lina }, await Chercher("LINA-PSEUDO"));
            Assert.Empty(await Chercher("100%_"));
        }

        [Fact]
        public async Task La_liste_donne_le_badge_TEST_les_personnages_la_limite_et_se_lit_par_pages()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            _b.Service.ChangerCase(lina, "compte_test", true);
            _persos.Donner(lina, "Aaa", "Bbb");

            var tout = Json(await Appel("GET", "comptes", "admin", requete: "filtre=test"));
            var seul = Assert.Single(tout.GetProperty("comptes").EnumerateArray());
            Assert.True(seul.GetProperty("badgeTest").GetBoolean());
            Assert.Equal(2, seul.GetProperty("personnages").GetArrayLength());
            Assert.Equal(ReglagesFiches.MaxPersonnagesDepart, tout.GetProperty("limitePersonnages").GetInt32());

            var page = Json(await Appel("GET", "comptes", "admin", requete: "n=3"));
            Assert.Equal(3, page.GetProperty("comptes").GetArrayLength());
            long suivant = page.GetProperty("suivant").GetInt64();
            var page2 = Json(await Appel("GET", "comptes", "admin", requete: $"n=3&avant={suivant}"));
            Assert.All(page2.GetProperty("comptes").EnumerateArray(), c => Assert.True(c.GetProperty("id").GetInt64() < suivant));
        }

        [Fact]
        public async Task Sans_le_droit_de_consulter_rien_ne_se_lit()
        {
            var r = await Appel("GET", "comptes", null);
            Assert.Equal(401, r.Code);
            var fiche = await Appel("GET", "comptes/7", "inconnu");
            Assert.Equal(401, fiche.Code);
        }

        // ─── La fiche et ses notes ──────────────────────────────────────────────────────────

        [Fact]
        public async Task La_fiche_rassemble_cases_historique_notes_personnages_et_limite()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            _persos.Donner(lina, "Aaa");
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/notes", "admin", new { texte = "Ticket 12 : a perdu son téléphone." })).Code);

            var fiche = Json(await Appel("GET", $"comptes/{lina}", "modo"));
            Assert.Equal("lina", fiche.GetProperty("login").GetString());
            Assert.False(fiche.GetProperty("cases").GetProperty("multicompte").GetBoolean());
            Assert.Contains(fiche.GetProperty("evenements").EnumerateArray(), e => e.GetProperty("evenement").GetString() == "creation");
            Assert.Equal("Ticket 12 : a perdu son téléphone.", fiche.GetProperty("notes")[0].GetProperty("texte").GetString());
            Assert.Equal("Aaa", fiche.GetProperty("personnages")[0].GetProperty("nom").GetString());
            Assert.Equal(ReglagesFiches.MaxPersonnagesDepart, fiche.GetProperty("limitePersonnages").GetInt32());
            Assert.Equal(404, (await Appel("GET", "comptes/99999", "admin")).Code);
        }

        [Fact]
        public async Task Une_note_demande_le_droit_de_gerer_les_comptes_et_son_texte_ne_va_pas_au_journal()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            Assert.Equal(403, (await Appel("POST", $"comptes/{lina}/notes", "modo", new { texte = "secret" })).Code);
            Assert.Equal(400, (await Appel("POST", $"comptes/{lina}/notes", "admin", new { texte = "   " })).Code);
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/notes", "admin", new { texte = "Mot doux" })).Code);
            Assert.Contains("compte.note", Actions());
            Assert.DoesNotContain(_journal.Magasin.Dernieres(200, 0), l => l.Details.Contains("Mot doux"));
        }

        // ─── Les cases, une et en masse ─────────────────────────────────────────────────────

        [Fact]
        public async Task Une_case_prend_le_droit_de_sa_matrice_et_le_multicompte_veut_un_motif_S116()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            Assert.Equal(400, (await Appel("POST", $"comptes/{lina}/cases", "admin", new { @case = "multicompte", valeur = true })).Code);
            // Un modo n'a pas « Autoriser le multicompte » (fondateur, admin, chef modo).
            Assert.Equal(403, (await Appel("POST", $"comptes/{lina}/cases", "modo", new { @case = "multicompte", valeur = true, motif = "tests" })).Code);
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/cases", "chef", new { @case = "multicompte", valeur = true, motif = "tests du staff" })).Code);
            Assert.True(_b.Magasin.ParId(lina)!.Multicompte);
            Assert.Equal("exceptions.vpn", ApiAdmin.DroitDeLaCase("vpn"));
            Assert.Equal(DroitsStaff.ComptesModifier, ApiAdmin.DroitDeLaCase("compte_test"));
        }

        [Fact]
        public async Task Les_cases_en_masse_un_seul_geste_au_journal_et_ce_qu_on_ne_peut_pas_toucher_a_part_S116()
        {
            long a = _b.Actif("aaa", "aaa@example.com"), b = _b.Actif("bbb", "bbb@example.com");
            var r = await Appel("POST", "comptes/cases", "admin", new { comptes = new[] { a, b, 1L, 99999L }, @case = "multicompte", valeur = true, motif = "comptes de test du staff" });
            Assert.Equal(200, r.Code);
            var json = Json(r);
            Assert.Equal(new[] { a, b }, json.GetProperty("faits").EnumerateArray().Select(x => x.GetInt64()).OrderBy(x => x));
            var refus = json.GetProperty("refuses").EnumerateArray().ToDictionary(x => x.GetProperty("compte").GetInt64(), x => x.GetProperty("motif").GetString());
            Assert.Equal("rang", refus[1]);
            Assert.Equal("inconnu", refus[99999]);
            Assert.True(_b.Magasin.ParId(a)!.Multicompte && _b.Magasin.ParId(b)!.Multicompte);
            Assert.Single(Actions(), x => x == "compte.case.masse");

            Assert.Equal(400, (await Appel("POST", "comptes/cases", "admin", new { comptes = new[] { a }, @case = "vpn", valeur = true })).Code);
            Assert.Equal(400, (await Appel("POST", "comptes/cases", "admin", new { comptes = Array.Empty<long>(), @case = "vpn", valeur = false })).Code);
            Assert.Equal(400, (await Appel("POST", "comptes/cases", "admin", new { comptes = new[] { a }, @case = "inventee", valeur = true })).Code);
            Assert.Equal(403, (await Appel("POST", "comptes/cases", "modo", new { comptes = new[] { a }, @case = "vpn", valeur = true, motif = "x" })).Code);
            // Décocher n'a pas besoin de motif.
            Assert.Equal(200, (await Appel("POST", "comptes/cases", "admin", new { comptes = new[] { a, b }, @case = "multicompte", valeur = false })).Code);
            Assert.False(_b.Magasin.ParId(a)!.Multicompte);
        }

        // ─── L'adresse changée par le staff ─────────────────────────────────────────────────

        [Fact]
        public async Task Email_change_par_le_staff_les_deux_adresses_prevenues_connexions_coupees_delai_24_h()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            _b.Entrer(lina);
            Assert.NotEmpty(_b.Magasin.SessionsVivantes(lina, _b.Maintenant));

            Assert.Equal(400, (await Appel("POST", $"comptes/{lina}/email", "admin", new { email = "lina.neuve@example.org" })).Code);
            Assert.Equal(403, (await Appel("POST", $"comptes/{lina}/email", "modo", new { email = "lina.neuve@example.org", motif = "ticket 4" })).Code);
            var r = await Appel("POST", $"comptes/{lina}/email", "admin", new { email = "lina.neuve@example.org", motif = "ticket 4, Discord lié vérifié" });
            Assert.Equal(200, r.Code);
            Assert.Equal(new[] { "ancienne", "nouvelle" }, Json(r).GetProperty("prevenues").EnumerateArray().Select(x => x.GetString()));

            var c = _b.Magasin.ParId(lina)!;
            Assert.Equal("lina.neuve@example.org", c.Email);
            Assert.NotNull(c.EmailVerifieLe);
            var ancienne = _b.Email(lina, TextesEmailsStaff.AncienneAdresse);
            var nouvelle = _b.Email(lina, TextesEmailsStaff.NouvelleAdresse);
            Assert.Equal("lina@example.com", ancienne.Destinataire);
            Assert.Equal("lina.neuve@example.org", nouvelle.Destinataire);
            Assert.DoesNotContain("lina.neuve", ancienne.Texte);
            Assert.Contains("l***", ancienne.Texte);
            Assert.Empty(_b.Magasin.SessionsVivantes(lina, _b.Maintenant));
            Assert.False(_b.Restrictions.Controler(lina, ActionControlee.Echanger).Permis);
            Assert.Contains(_b.Magasin.Evenements(lina, 50), e => e.Evenement == "email_change_staff");
            Assert.Contains("compte.email", Actions());

            // La nouvelle adresse sert à se connecter.
            Assert.True(_b.Service.Connecter(new DemandeConnexion("lina.neuve@example.org", "mot de passe sur", _b.Pc())).Ok);
        }

        [Fact]
        public async Task Email_du_staff_une_adresse_un_seul_compte_RF12()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            _b.Actif("bob", "bob@gmail.com");
            var r = await Appel("POST", $"comptes/{lina}/email", "admin", new { email = "b.o.b+jeu@gmail.com", motif = "ticket" });
            Assert.Equal(409, r.Code);
            Assert.Equal("email-pris", Json(r).GetProperty("code").GetString());
            Assert.Equal(400, (await Appel("POST", $"comptes/{lina}/email", "admin", new { email = "pas une adresse", motif = "ticket" })).Code);
            Assert.Equal("lina@example.com", _b.Magasin.ParId(lina)!.Email);
        }

        // ─── La suppression à 30 jours ──────────────────────────────────────────────────────

        [Fact]
        public async Task Suppression_30_jours_pour_changer_d_avis_puis_effacee_sans_rien_garder()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            _persos.Donner(lina, "Aaa", "Bbb");
            _b.Entrer(lina);
            Assert.Equal(403, (await Appel("POST", $"comptes/{lina}/suppression", "modo", new { motif = "ticket 7" })).Code);
            Assert.Equal(400, (await Appel("POST", $"comptes/{lina}/suppression", "admin", new { motif = "" })).Code);
            var r = await Appel("POST", $"comptes/{lina}/suppression", "admin", new { motif = "ticket 7" });
            Assert.Equal(200, r.Code);
            Assert.Equal(30, Json(r).GetProperty("jours").GetInt32());
            Assert.Equal(400, (await Appel("POST", $"comptes/{lina}/suppression", "admin", new { motif = "encore" })).Code);

            // Il change d'avis : annulée. Puis redemandée.
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/suppression/annuler", "admin", new { motif = "il reste" })).Code);
            Assert.Equal(0, _fiches.Purger());
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/suppression", "admin", new { motif = "ticket 8" })).Code);

            _b.Maintenant = _b.Maintenant.AddDays(29);
            Assert.Equal(0, _fiches.Purger());
            Assert.Equal("lina", _b.Magasin.ParId(lina)!.Login);

            _b.Maintenant = _b.Maintenant.AddDays(2);
            Assert.Equal(1, _fiches.Purger());
            var c = _b.Magasin.ParId(lina)!;
            Assert.Equal($"supprime-{lina}", c.Login);
            Assert.Null(c.Email);
            Assert.Null(c.EmailCanonique);
            Assert.Equal(EtatCompte.Verrouille, c.Etat);
            Assert.Equal(2, _persos.Supprimes.Count);
            Assert.Empty(_b.Magasin.Appareils(lina));
            Assert.Empty(_b.Magasin.Connexions(lina, 50));
            Assert.Empty(_b.Magasin.Emails(500, 0, lina));
            Assert.False(_b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", _b.Pc())).Ok);
            // L'adresse est libre : elle peut refaire un compte.
            Assert.True(_b.Service.Inscrire("lina2", "mot de passe sur", "lina@example.com", "lina-deux", "", _b.Pc()).Ok);
            Assert.False(_b.Magasin.ParLogin("lina2")!.Etat == EtatCompte.Verrouille);
            Assert.Equal(0, _fiches.Purger());
            Assert.Contains(_alertes, a => a.Contains("supprimé"));
        }

        [Fact]
        public async Task Un_compte_banni_supprime_garde_ce_qui_maintient_le_bannissement_S716()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            _b.Entrer(lina);
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/geler", "admin", new { motif = "triche", minutes = 0 })).Code);
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/notes", "admin", new { texte = "Bot prouvé." })).Code);
            Assert.Equal(200, (await Appel("POST", $"comptes/{lina}/suppression", "admin", new { motif = "demande RGPD" })).Code);
            _b.Maintenant = _b.Maintenant.AddDays(31);
            Assert.Equal(1, _fiches.Purger());

            var c = _b.Magasin.ParId(lina)!;
            Assert.Null(c.Email);
            Assert.Equal($"supprime-{lina}", c.Login);
            Assert.NotNull(c.EmailCanonique);
            Assert.NotEmpty(_b.Magasin.Appareils(lina));
            Assert.NotEmpty(_b.Magasin.Connexions(lina, 50));
            Assert.NotEmpty(_b.Restrictions.Actives(lina));
            Assert.Single(_fiches.Magasin.Notes(lina));
            // La même adresse ne refait pas de compte.
            _b.Service.Inscrire("lina2", "mot de passe sur", "lina@example.com", "lina-deux", "", _b.Pc());
            Assert.Null(_b.Magasin.ParLogin("lina2"));
        }

        [Fact]
        public async Task La_fiche_montre_la_suppression_prevue()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            await Appel("POST", $"comptes/{lina}/suppression", "admin", new { motif = "ticket 9" });
            var fiche = Json(await Appel("GET", $"comptes/{lina}", "admin"));
            Assert.Equal(EtatSuppression.EnAttente, fiche.GetProperty("suppression").GetProperty("etat").GetString());
            var liste = Json(await Appel("GET", "comptes", "admin", requete: "filtre=suppression"));
            Assert.Equal(lina, Assert.Single(liste.GetProperty("comptes").EnumerateArray()).GetProperty("id").GetInt64());
        }
    }

    /// <summary>La limite de personnages par compte [VJ.10] : un réglage, lu par la création et par la trame.</summary>
    [Collection("Réglages du serveur")]
    public sealed class LimitePersonnagesTests
    {
        [Fact]
        public void Cinq_au_depart_comme_l_officiel_reglable_de_1_a_20()
        {
            // D1b-261a (DV.200) : cinq, comme l'officiel (huit avant, MA.24).
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal(5, s.Entier(ReglagesFiches.MaxPersonnages));
            Assert.False(s.Changer(ReglagesFiches.MaxPersonnages, "0", "test").Ok);
            Assert.False(s.Changer(ReglagesFiches.MaxPersonnages, "21", "test").Ok);
            Assert.True(s.Changer(ReglagesFiches.MaxPersonnages, "8", "test").Ok);
        }

        [Fact]
        public void Le_sixieme_refuse_a_5_accepte_a_6()
        {
            Assert.True(LimitePersonnages.Atteinte(5, 5));
            Assert.False(LimitePersonnages.Atteinte(5, 6));
            Assert.False(LimitePersonnages.Atteinte(0, 1));
            Assert.Equal(3, LimitePersonnages.MotifTropDePersonnages);
        }

        [Fact]
        public void La_trame_annonce_au_jeu_la_limite_du_reglage()
        {
            Assert.Equal(5, ConnectionProtocol.MaxCharactersPerServer);
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            s.Changer(ReglagesFiches.MaxPersonnages, "6", "test");
            ReglagesServeur.Remplacer(s);
            try
            {
                Assert.Equal(6, LimitePersonnages.Max);
                Assert.Equal(6, ConnectionProtocol.MaxCharactersPerServer);
            }
            finally { ReglagesServeur.Remplacer(null); }
        }
    }
}
