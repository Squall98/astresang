using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Server.Admin;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Pin;
using Astresang.Server.Securite.ListesIp;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes.Pin
{
    /// <summary>
    /// Le code PIN côté compte (étape DP-29, cahier 3.4, RF.14, RF.15, S1.5) : stockage, 3 essais et gel,
    /// mémorisation de 30 jours, chaque cas où il est redemandé, emails, alerte du staff, routes du site.
    /// </summary>
    [Collection("Secrets")]
    public sealed class PinTests
    {
        private const string Pin = "2580", Autre = "7395";
        private const string Lyon = "90.84.0.1", LyonBis = "90.84.0.2", Free = "81.0.0.1", Bruxelles = "8.8.4.4";

        private static Banc NouveauBanc()
        {
            var b = new Banc();
            b.Ips[Lyon] = new InfosIp { Ip = Lyon, Pays = "France", Ville = "Lyon", Operateur = "Orange" };
            b.Ips[LyonBis] = new InfosIp { Ip = LyonBis, Pays = "France", Ville = "Lyon", Operateur = "Orange" };
            b.Ips[Free] = new InfosIp { Ip = Free, Pays = "France", Ville = "Paris", Operateur = "Free" };
            b.Ips[Bruxelles] = new InfosIp { Ip = Bruxelles, Pays = "Belgique", Ville = "Bruxelles", Operateur = "Orange" };
            return b;
        }

        private static ContextePin Ici(long compte, string pc = "pc-a", string ip = Lyon, string session = "jeu-1")
            => new(compte, pc, ip, session);

        /// <summary>Un compte actif avec son PIN, déjà mémorisé sur le PC « pc-a » à Lyon (la création mémorise).</summary>
        private static long AvecPin(Banc b, string login = "lina")
        {
            long id = b.Actif(login, login + "@example.com");
            Assert.True(b.Service.CreerPin(Ici(id), Pin, Pin).Ok);
            return id;
        }

        private static ReponseAdmin Route(Banc b, string methode, string chemin, object? corps = null, string? session = null, string ip = Lyon)
        {
            string route = "/site/v1/" + chemin;
            return b.Routes.Repondre(new DemandeAdmin(methode, route, "", "cle", null, corps == null ? "" : JsonSerializer.Serialize(corps), "127.0.0.1", session, ip), route);
        }

        private static JsonElement Corps(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        // ─── Stockage ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Sans_PIN_une_action_protegee_le_fait_creer_et_se_balader_ne_demande_rien()
        {
            using var b = NouveauBanc();
            long id = b.Actif();
            Assert.Equal(EtatPin.ACreer, b.Service.PinRequis(Ici(id), ActionControlee.Echanger).Etat);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id), ActionControlee.Parler).Etat);
            foreach (var a in ServiceComptes.ActionsProtegees)
                Assert.NotEqual(EtatPin.Libre, b.Service.PinRequis(Ici(id), a).Etat);
        }

        [Fact]
        public void Le_PIN_coupe_par_le_reglage_ne_demande_rien()
        {
            using var b = NouveauBanc();
            long id = b.Actif();
            b.Service.ReglesDuPin = () => new ReglesPin { Actif = false };
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
        }

        [Theory]
        [InlineData("12", "pin-forme")]
        [InlineData("1234567", "pin-forme")]
        [InlineData("12a4", "pin-forme")]
        [InlineData("0000", "pin-forme")]
        [InlineData("1234", "pin-forme")]
        [InlineData("98765", "pin-forme")]
        public void Un_PIN_trop_court_trop_long_ou_trop_simple_est_refuse(string pin, string motif)
        {
            using var b = NouveauBanc();
            long id = b.Actif();
            var r = b.Service.CreerPin(Ici(id), pin, pin);
            Assert.False(r.Ok);
            Assert.Equal(motif, r.Motif);
            Assert.Equal(EtatPin.ACreer, b.Service.PinRequis(Ici(id), ActionControlee.Echanger).Etat);
        }

        [Fact]
        public void La_confirmation_doit_etre_la_meme_et_un_seul_PIN_par_compte()
        {
            using var b = NouveauBanc();
            long id = b.Actif();
            Assert.Equal("pin-confirmation", b.Service.CreerPin(Ici(id), Pin, Autre).Motif);
            Assert.True(b.Service.CreerPin(Ici(id), Pin, Pin).Ok);
            Assert.Equal("pin-existe", b.Service.CreerPin(Ici(id), Autre, Autre).Motif);
            Assert.Contains(b.Magasin.Evenements(id, 20), e => e.Evenement == "pin_cree");
        }

        [Fact]
        public void Le_PIN_n_est_garde_que_hache_avec_un_sel_et_jamais_en_clair()
        {
            using var b = NouveauBanc();
            long un = AvecPin(b, "lina"), deux = AvecPin(b, "remi");
            var a = b.Service.Pins.Lire(un)!;
            var c = b.Service.Pins.Lire(deux)!;
            Assert.Equal(64, a.Empreinte!.Length);
            Assert.DoesNotContain(Pin, a.Empreinte);
            Assert.NotEqual(a.Empreinte, c.Empreinte); // même PIN, autre compte et autre sel : autre empreinte
            Assert.NotEqual(a.Sel, c.Sel);

            using var cx = new SqliteConnection(b.Magasin.Conexion);
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM PinsComptes WHERE Empreinte LIKE '%2580%' OR Sel LIKE '%2580%';";
            Assert.Equal(0L, (long)q.ExecuteScalar()!);
            q.CommandText = "SELECT COUNT(*) FROM AstresangMigrations WHERE Name = 'pin-1';";
            Assert.Equal(1L, (long)q.ExecuteScalar()!);
        }

        // ─── La mémorisation de 30 jours ────────────────────────────────────────────────────

        [Fact]
        public void Apres_le_bon_PIN_il_est_memorise_30_jours_sur_ce_PC_puis_redemande()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Service.Pins.Oublier(id);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
            Assert.True(b.Service.VerifierPin(Ici(id), Pin).Ok);

            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
            b.Maintenant = b.Maintenant.AddDays(29);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id, session: "jeu-9"), ActionControlee.Echanger).Etat);
            b.Maintenant = b.Maintenant.AddDays(1).AddMinutes(1);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, session: "jeu-10"), ActionControlee.Echanger).Etat);
        }

        [Fact]
        public void La_memorisation_suit_le_reglage_de_jours()
        {
            using var b = NouveauBanc();
            b.Service.ReglesDuPin = () => new ReglesPin { MemorisationJours = 7 };
            long id = AvecPin(b);
            b.Maintenant = b.Maintenant.AddDays(8);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Une_autre_IP_du_meme_operateur_et_du_meme_pays_ne_redemande_pas()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id, ip: LyonBis, session: "jeu-2"), ActionControlee.Hdv).Etat);
        }

        // ─── Quand il est redemandé ─────────────────────────────────────────────────────────

        [Fact]
        public void Redemande_sur_un_autre_PC()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, pc: "pc-b"), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Redemande_si_l_operateur_change()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, ip: Free), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Redemande_si_le_pays_change()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, ip: Bruxelles), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Redemande_apres_un_changement_de_mot_de_passe()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Maintenant = b.Maintenant.AddMinutes(1);
            Assert.True(b.Service.ChangerMotDePasse(id, 0, "mot de passe sur", "un autre mot de passe", "", Lyon).Ok);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Redemande_apres_un_changement_d_email()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Maintenant = b.Maintenant.AddMinutes(1);
            Assert.True(b.Service.DemanderChangementEmail(id, "mot de passe sur", "lina.nouvelle@example.com", "", Lyon).Ok);
            string jeton = Banc.JetonDe(b.Email(id, TextesEmails.NouvelleAdresse));
            Assert.True(b.Service.ConfirmerChangementEmail(jeton, Lyon).Ok);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Redemande_apres_deconnecter_partout()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Maintenant = b.Maintenant.AddMinutes(1);
            b.Service.DeconnecterPartout(id);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Ce_n_est_pas_moi_retire_le_PIN_qui_sera_a_choisir_de_nouveau()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Maintenant = b.Maintenant.AddMinutes(1);
            b.Service.ChangerMotDePasse(id, 0, "mot de passe sur", "un autre mot de passe", "", Lyon);
            string pasMoi = Banc.JetonDe(b.Email(id, TextesEmails.MotDePasseChange));
            Assert.True(b.Service.PasMoi(pasMoi, Lyon).Ok);
            Assert.Equal(EtatPin.ACreer, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
            Assert.Contains(b.Magasin.Evenements(id, 20), e => e.Evenement == "pin_retire");
            Assert.Equal(0, b.Service.Pins.NombreMemorises(id, b.Maintenant));
        }

        [Fact]
        public void Supprimer_un_personnage_demande_toujours_le_PIN_meme_memorise()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id), ActionControlee.Echanger).Etat);
            var d = b.Service.PinRequis(Ici(id), ActionControlee.SupprimerPersonnage);
            Assert.Equal(EtatPin.ADemander, d.Etat);
            Assert.Equal("toujours", d.Motif);
            Assert.True(b.Service.VerifierPin(Ici(id), Pin).Ok);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.SupprimerPersonnage).Etat);
        }

        [Fact]
        public void Toujours_me_demander_le_PIN_le_garde_le_temps_d_une_connexion_seulement()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.True(b.Service.ChangerToujoursDemander(id, true, Lyon).Ok);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
            Assert.True(b.Service.VerifierPin(Ici(id), Pin).Ok);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, session: "jeu-2"), ActionControlee.Hdv).Etat);

            b.Service.ChangerToujoursDemander(id, false, Lyon);
            Assert.True(b.Service.VerifierPin(Ici(id, session: "jeu-3"), Pin).Ok);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id, session: "jeu-4"), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Sans_empreinte_du_PC_le_PIN_ne_vaut_que_pour_cette_connexion()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.True(b.Service.VerifierPin(Ici(id, pc: "", session: "jeu-5"), Pin).Ok);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id, pc: "", session: "jeu-5"), ActionControlee.Hdv).Etat);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, pc: "", session: "jeu-6"), ActionControlee.Hdv).Etat);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, pc: "", session: ""), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void Un_PIN_change_oublie_les_PC_memorises()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Maintenant = b.Maintenant.AddMinutes(1);
            Assert.True(b.Service.ChangerPin(id, Pin, Autre, Autre, Lyon).Ok);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, session: "jeu-2"), ActionControlee.Hdv).Etat);
            Assert.False(b.Service.VerifierPin(Ici(id), Pin).Ok);
            Assert.True(b.Service.VerifierPin(Ici(id), Autre).Ok);
            var mail = b.Email(id, TextesPin.Change);
            Assert.Contains("compte/pas-moi?jeton=", mail.Texte);
            Assert.DoesNotContain(Autre, mail.Texte);
        }

        // ─── 3 essais, gel 1 h ──────────────────────────────────────────────────────────────

        [Fact]
        public void Trois_PIN_faux_gelent_les_actions_a_risque_une_heure_avec_email_et_alerte_du_staff()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            var ici = Ici(id, pc: "pc-b", ip: Lyon);

            var un = b.Service.VerifierPin(ici, "1111");
            Assert.Equal("pin-faux", un.Motif);
            Assert.Equal(2, un.EssaisRestants);
            Assert.Equal("Code PIN faux. Encore 2 essais.", un.Message);
            Assert.Equal("Code PIN faux. Encore 1 essai.", b.Service.VerifierPin(ici, "1112").Message);
            var trois = b.Service.VerifierPin(ici, "1113");
            Assert.Equal("gele", trois.Motif);
            Assert.Equal(b.Maintenant.AddMinutes(60), trois.GeleJusque);

            // Le gel est celui de Restrictions : le jeu le lit déjà ; parler et combattre restent permis.
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
            Assert.False(b.Restrictions.Controler(id, ActionControlee.SupprimerPersonnage).Permis);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
            Assert.Equal(EtatPin.Gele, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);

            // Pendant le gel, même le bon PIN ne passe pas, et rien n'est compté.
            Assert.Equal("gele", b.Service.VerifierPin(ici, Pin).Motif);

            var mail = b.Email(id, TextesPin.Gele);
            Assert.Contains("compte/pin-debloquer?jeton=", mail.Texte);
            Assert.Contains("compte/pas-moi?jeton=", mail.Texte);
            Assert.Contains("Lyon, France", mail.Texte);
            Assert.DoesNotContain(Lyon, mail.Texte); // jamais l'IP complète dans un email [S1.15]

            string alerte = Assert.Single(b.AlertesStaff, a => a.Contains("PIN gelé"));
            Assert.Contains($"compte {id}", alerte);
            Assert.Contains(Lyon, alerte);
            Assert.Contains("France", alerte);
            Assert.Contains(b.Maintenant.ToString("dd/MM/yyyy"), alerte);
            Assert.Contains(b.Magasin.Evenements(id, 20), e => e.Evenement == "pin_gele");

            // Une heure après, il peut réessayer, et les essais sont repartis de zéro.
            b.Maintenant = b.Maintenant.AddMinutes(61);
            Assert.Equal(2, b.Service.VerifierPin(ici, "1114").EssaisRestants);
            Assert.True(b.Service.VerifierPin(ici, Pin).Ok);
            Assert.Equal(3, b.Service.VerifierPin(Ici(id, pc: "pc-c"), "1115").EssaisRestants + 1);
        }

        [Fact]
        public void Les_essais_faux_s_oublient_apres_24_h_sans_erreur()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Service.VerifierPin(Ici(id), "1111");
            b.Service.VerifierPin(Ici(id), "1112");
            b.Maintenant = b.Maintenant.AddHours(25);
            Assert.Equal(2, b.Service.VerifierPin(Ici(id), "1113").EssaisRestants);
        }

        [Fact]
        public void Le_bon_PIN_remet_les_essais_a_zero()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Service.VerifierPin(Ici(id), "1111");
            b.Service.VerifierPin(Ici(id), "1112");
            Assert.True(b.Service.VerifierPin(Ici(id), Pin).Ok);
            Assert.Equal(2, b.Service.VerifierPin(Ici(id), "1113").EssaisRestants);
        }

        [Fact]
        public void Un_ancien_PIN_faux_sur_le_site_compte_aussi()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Service.ChangerPin(id, "1111", Autre, Autre, Lyon);
            b.Service.ChangerPin(id, "1112", Autre, Autre, Lyon);
            Assert.Equal("gele", b.Service.ChangerPin(id, "1113", Autre, Autre, Lyon).Motif);
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Hdv).Permis);
        }

        [Fact]
        public void C_est_moi_debloquer_leve_le_gel_et_fait_choisir_un_nouveau_PIN()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            for (int i = 0; i < 3; i++) b.Service.VerifierPin(Ici(id), "111" + i);
            string jeton = Banc.JetonDe(b.Email(id, TextesPin.Gele));

            Assert.Equal("pin-forme", b.Service.ReinitialiserPin(jeton, "0000", "0000", Lyon).Motif); // le lien ne sert pas pour rien
            var r = b.Service.ReinitialiserPin(jeton, Autre, Autre, Lyon);
            Assert.True(r.Ok, r.Motif);
            Assert.True(Banc.Json(r).GetProperty("debloque").GetBoolean());

            Assert.True(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Etat);
            Assert.False(b.Service.VerifierPin(Ici(id), Pin).Ok);
            Assert.True(b.Service.VerifierPin(Ici(id), Autre).Ok);
            Assert.Contains(b.Magasin.Evenements(id, 20), e => e.Evenement == "pin_debloque");
            Assert.Equal("lien", b.Service.ReinitialiserPin(jeton, "8642", "8642", Lyon).Motif); // une seule fois
        }

        [Fact]
        public void PIN_oublie_envoie_un_lien_qui_fait_choisir_un_nouveau_PIN_sans_lever_un_gel()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            Assert.True(b.Service.PinOublie(id).Ok);
            var mail = b.Email(id, TextesPin.Oublie);
            Assert.Contains("compte/nouveau-pin?jeton=", mail.Texte);
            string jeton = Banc.JetonDe(mail);

            for (int i = 0; i < 3; i++) b.Service.VerifierPin(Ici(id), "111" + i);
            var r = b.Service.ReinitialiserPin(jeton, Autre, Autre, Lyon);
            Assert.True(r.Ok, r.Motif);
            Assert.False(Banc.Json(r).GetProperty("debloque").GetBoolean());
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
            b.Maintenant = b.Maintenant.AddMinutes(61);
            Assert.True(b.Service.VerifierPin(Ici(id), Autre).Ok);
        }

        [Fact]
        public void Le_lien_PIN_oublie_expire()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Service.PinOublie(id);
            string jeton = Banc.JetonDe(b.Email(id, TextesPin.Oublie));
            b.Maintenant = b.Maintenant.AddMinutes(31);
            Assert.Equal("lien", b.Service.ReinitialiserPin(jeton, Autre, Autre, Lyon).Motif);
            Assert.Equal("lien", b.Service.ReinitialiserPin("n-importe-quoi", Autre, Autre, Lyon).Motif);
        }

        [Fact]
        public void Le_raccourci_du_jeu_sans_service_ne_demande_rien()
        {
            var avant = ServiceComptes.Actuel;
            try
            {
                ServiceComptes.Actuel = null;
                Assert.Equal(EtatPin.Libre, CodePin.Requis(new ContextePin(1), ActionControlee.Hdv).Etat);
                Assert.True(CodePin.Verifier(new ContextePin(1), "x").Ok);
            }
            finally { ServiceComptes.Actuel = avant; }
        }

        // ─── Les routes du site ─────────────────────────────────────────────────────────────

        [Fact]
        public void Les_routes_du_site_creent_changent_et_reglent_le_PIN()
        {
            using var b = NouveauBanc();
            long id = b.Actif();
            string session = b.Entrer(id, client: b.Pc("pc-a", Lyon));

            Assert.Equal(401, Route(b, "GET", "pin").Code);
            var etat = Corps(Route(b, "GET", "pin", session: session));
            Assert.False(etat.GetProperty("defini").GetBoolean());
            Assert.Equal(4, etat.GetProperty("longueurMin").GetInt32());

            Assert.Equal(400, Route(b, "POST", "pin/creer", new { pin = Pin, confirmation = Pin, motDePasse = "faux" }, session).Code);
            Assert.Equal(200, Route(b, "POST", "pin/creer", new { pin = Pin, confirmation = Pin, motDePasse = "mot de passe sur" }, session).Code);
            Assert.Equal(409, Route(b, "POST", "pin/creer", new { pin = Autre, confirmation = Autre, motDePasse = "mot de passe sur" }, session).Code);
            etat = Corps(Route(b, "GET", "pin", session: session));
            Assert.True(etat.GetProperty("defini").GetBoolean());

            Assert.Equal(200, Route(b, "POST", "pin/toujours", new { valeur = true }, session).Code);
            Assert.True(Corps(Route(b, "GET", "pin", session: session)).GetProperty("toujoursDemander").GetBoolean());

            var faux = Route(b, "POST", "pin/changer", new { actuel = "1111", pin = Autre, confirmation = Autre }, session);
            Assert.Equal(400, faux.Code);
            Assert.Equal("pin-faux", Corps(faux).GetProperty("code").GetString());
            Assert.Equal(200, Route(b, "POST", "pin/changer", new { actuel = Pin, pin = Autre, confirmation = Autre }, session).Code);

            Assert.Equal(200, Route(b, "POST", "pin/oublie", new { }, session).Code);
            string jeton = Banc.JetonDe(b.Email(id, TextesPin.Oublie));
            Assert.Equal(200, Route(b, "POST", "pin/reinitialiser", new { jeton, pin = "8642", confirmation = "8642" }).Code);
            Assert.Equal(410, Route(b, "POST", "pin/reinitialiser", new { jeton, pin = "8642", confirmation = "8642" }).Code);
            Assert.True(b.Service.VerifierPin(Ici(id), "8642").Ok);
        }

        [Fact]
        public void La_route_du_site_dit_le_gel()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            string session = b.Entrer(id, client: b.Pc("pc-a", Lyon));
            for (int i = 0; i < 3; i++) b.Service.VerifierPin(Ici(id), "111" + i);
            var etat = Corps(Route(b, "GET", "pin", session: session));
            Assert.True(etat.GetProperty("gele").GetBoolean());
            Assert.Contains("bloquées", etat.GetProperty("messageGel").GetString());
            Assert.Equal(403, Route(b, "POST", "pin/changer", new { actuel = Pin, pin = Autre, confirmation = Autre }, session).Code);
        }
    }
}
