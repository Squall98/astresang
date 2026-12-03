using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Briques;
using Astresang.Server.Securite.ListesIp;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>Un serveur de comptes pour de faux : vraie base dans un fichier temporaire, horloge à la main, boîte de test.</summary>
    internal sealed class Banc : IDisposable, IJeuComptes
    {
        public readonly string Fichier = Path.Combine(Path.GetTempPath(), $"comptes-{Guid.NewGuid():N}.db");
        public DateTime Maintenant = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);
        public ReglesComptes Regles = new();
        public readonly Dictionary<string, InfosIp> Ips = new();
        public readonly List<string> AlertesStaff = new();
        public readonly List<long> Deconnectes = new();
        public readonly string Ip = $"203.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}";
        public readonly MagasinComptes Magasin;
        public readonly Restrictions Restrictions;
        public readonly ServiceComptes Service;
        public IVerificateurCaptcha? Captcha;
        public readonly RoutesSite Routes;

        public Banc(IVerificateurCaptcha? captcha = null)
        {
            Astresang.Tests.Securite.PoivreDeTest.Poser();
            string conexion = $"Data Source={Fichier.Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(conexion))
            {
                c.Open();
                using var creer = c.CreateCommand();
                // Une base « d'avant » : ce que le serveur avait avant cette étape.
                creer.CommandText = @"CREATE TABLE Accounts (Id INTEGER PRIMARY KEY AUTOINCREMENT, Login TEXT NOT NULL UNIQUE, Password TEXT NOT NULL,
                    Nickname TEXT NOT NULL, GameToken TEXT, Role INTEGER NOT NULL DEFAULT 1, LauncherToken TEXT, SubscriptionEnd TEXT, CompteTest INTEGER NOT NULL DEFAULT 0);";
                creer.ExecuteNonQuery();
                MigrationsComptes.Appliquer(c);
            }
            Magasin = new MagasinComptes(conexion);
            Restrictions = new Restrictions(conexion, () => Maintenant);
            Captcha = captcha;
            Service = new ServiceComptes(Magasin, Restrictions, RandomNumberGenerator.GetBytes(32), new BoiteDeTest(Magasin, () => Maintenant),
                () => Regles, () => Maintenant, ip => Ips.TryGetValue(ip, out var i) ? i : null, captcha, this, AlertesStaff.Add,
                EmailsJetables.Depuis(new[] { "jetable.example" }), prefixeEssais: Guid.NewGuid().ToString("N") + ":");
            // D1b-261a (DV.198) : pin.actif est coupé au départ ; le banc garde le PIN allumé (les valeurs de
            // ReglesPin, celles des réglages sauf pin.actif) pour que les essais du PIN le trouvent en service.
            Service.ReglesDuPin = () => new Astresang.Server.Comptes.Pin.ReglesPin();
            Routes = new RoutesSite(Service);
        }

        public void Deconnecter(long compte) => Deconnectes.Add(compte);

        public ClientCompte Pc(string appareil = "pc-1", string? ip = null) => new(ip ?? Ip, appareil, "Windows · " + appareil);

        /// <summary>Un compte d'avant : créé comme le faisait le launcher, sans email.</summary>
        public long CompteDAvant(string login, string motDePasse)
        {
            using var c = new SqliteConnection(Magasin.Conexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO Accounts (Login, Password, Nickname, SubscriptionEnd) VALUES ($login, $pass, $login, '2030'); SELECT last_insert_rowid();";
            q.Parameters.AddWithValue("$login", login);
            q.Parameters.AddWithValue("$pass", Astresang.Server.Managers.Claves.Cifrar(motDePasse));
            return (long)q.ExecuteScalar()!;
        }

        /// <summary>Le dernier email du compte de ce genre.</summary>
        public EmailLu Email(long compte, string genre)
            => Magasin.Emails(500, 0, compte).First(e => e.Genre == genre);

        public static string JetonDe(EmailLu e) => Regex.Match(e.Texte, @"jeton=([A-Za-z0-9_\-]+)").Groups[1].Value;
        // D1b-224 (S13) : le code n'est plus dans le sujet ; il se lit dans le texte (« Votre code : 123456 »).
        public static string CodeDe(EmailLu e) => Regex.Match(e.Texte, @"Votre code : (\d{6})").Groups[1].Value;

        /// <summary>Inscrit, vérifie : un compte actif avec son adresse.</summary>
        public long Actif(string login = "lina", string email = "lina@example.com", string motDePasse = "mot de passe sur")
        {
            Assert.True(Service.Inscrire(login, motDePasse, email, login + "-pseudo", "", Pc()).Ok);
            long id = Magasin.ParLogin(login)!.Id;
            Assert.True(Service.VerifierEmail(JetonDe(Email(id, TextesEmails.Verification))).Ok);
            return id;
        }

        /// <summary>Entre avec le code email s'il le faut. Le jeton de session.</summary>
        public string Entrer(long compte, string login = "lina", string motDePasse = "mot de passe sur", ClientCompte? client = null, bool reste = false)
        {
            var r = Service.Connecter(new DemandeConnexion(login, motDePasse, client ?? Pc(), reste));
            Assert.True(r.Ok, r.Motif);
            var doc = Json(r);
            if (doc.GetProperty("etat").GetString() == "code-email")
                doc = Json(Service.ValiderDefi(doc.GetProperty("defi").GetString()!, CodeDe(Email(compte, TextesEmails.CodeConnexion))));
            Assert.Equal("ok", doc.GetProperty("etat").GetString());
            return doc.GetProperty("jeton").GetString()!;
        }

        public static JsonElement Json(ResultatGeste r) => Json(r.Corps!);
        public static JsonElement Json(object corps)
            => JsonSerializer.SerializeToElement(corps, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        public string CodeTotp(long compte, string base32, int decalagePas = 0)
            => new Totp().Calculer(Base32.Decoder(base32), new DateTimeOffset(Maintenant).ToUnixTimeSeconds() / 30 + decalagePas);

        /// <summary>Active la 2FA. Le secret en base32 et le code de récupération.</summary>
        public (string Secret, string Recuperation) DeuxFa(long compte, string motDePasse = "mot de passe sur")
        {
            var debut = Json(Service.CommencerDeuxFa(compte, motDePasse));
            string secret = debut.GetProperty("secret").GetString()!;
            var fin = Service.ActiverDeuxFa(compte, CodeTotp(compte, secret), Ip);
            Assert.True(fin.Ok, fin.Motif);
            Maintenant = Maintenant.AddSeconds(30);
            return (secret, Json(fin).GetProperty("codeRecuperation").GetString()!);
        }

        public void Dispose()
        {
            foreach (string f in new[] { Fichier, Fichier + "-wal", Fichier + "-shm" })
                try { File.Delete(f); } catch (IOException) { }
        }
    }

    [Collection("Secrets")]
    public sealed class MigrationsTests
    {
        [Fact]
        public void Un_compte_d_avant_garde_tout_et_devient_actif_sans_email()
        {
            using var b = new Banc();
            long id = b.CompteDAvant("ancien", "ancien mot de passe");
            var c = b.Magasin.ParId(id)!;
            Assert.Equal(EtatCompte.Actif, c.Etat);
            Assert.Null(c.Email);
            Assert.False(c.CompteTest);
        }

        [Fact]
        public void Les_migrations_passent_une_fois_et_rejouer_ne_change_rien()
        {
            using var b = new Banc();
            long id = b.Actif();
            using var c = new SqliteConnection(b.Magasin.Conexion);
            c.Open();
            MigrationsComptes.Appliquer(c);
            MigrationsComptes.Appliquer(c);
            Assert.Equal(EtatCompte.Actif, b.Magasin.ParId(id)!.Etat);
        }

        [Fact]
        public void Deux_comptes_d_avant_au_meme_pseudo_ne_bloquent_pas_la_migration()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"comptes-{Guid.NewGuid():N}.db");
            string conexion = $"Data Source={fichier.Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(conexion))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = @"CREATE TABLE Accounts (Id INTEGER PRIMARY KEY AUTOINCREMENT, Login TEXT NOT NULL UNIQUE, Password TEXT NOT NULL, Nickname TEXT NOT NULL,
                        GameToken TEXT, Role INTEGER NOT NULL DEFAULT 1, LauncherToken TEXT, SubscriptionEnd TEXT, CompteTest INTEGER NOT NULL DEFAULT 0);
                    INSERT INTO Accounts (Login, Password, Nickname) VALUES ('a', 'x', 'Meme'), ('b', 'x', 'meme');";
                q.ExecuteNonQuery();
                MigrationsComptes.Appliquer(c);
            }
            var m = new MagasinComptes(conexion);
            Assert.True(m.PseudoPris("meme"));
            Assert.Equal("Meme", m.ParLogin("a")!.Pseudo);
            Assert.Equal("meme", m.ParLogin("b")!.Pseudo);
            foreach (string f in new[] { fichier, fichier + "-wal", fichier + "-shm" })
                try { File.Delete(f); } catch (IOException) { }
        }
    }

    [Collection("Secrets")]
    public sealed class InscriptionTests
    {
        [Fact]
        public void Le_compte_attend_la_verification_de_son_adresse_et_ne_peut_pas_entrer_avant()
        {
            using var b = new Banc();
            Assert.True(b.Service.Inscrire("lina", "mot de passe sur", "lina@example.com", "Lina", "", b.Pc()).Ok);
            var c = b.Magasin.ParLogin("lina")!;
            Assert.Equal(EtatCompte.AVerifier, c.Etat);
            Assert.Equal("email-a-verifier", b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc())).Motif);

            Assert.True(b.Service.VerifierEmail(Banc.JetonDe(b.Email(c.Id, TextesEmails.Verification))).Ok);
            Assert.Equal(EtatCompte.Actif, b.Magasin.ParId(c.Id)!.Etat);
        }

        [Fact]
        public void Le_lien_de_verification_ne_sert_qu_une_fois_et_expire()
        {
            using var b = new Banc();
            b.Service.Inscrire("lina", "mot de passe sur", "lina@example.com", "Lina", "", b.Pc());
            long id = b.Magasin.ParLogin("lina")!.Id;
            string jeton = Banc.JetonDe(b.Email(id, TextesEmails.Verification));
            Assert.True(b.Service.VerifierEmail(jeton).Ok);
            Assert.Equal("lien", b.Service.VerifierEmail(jeton).Motif);

            b.Service.Inscrire("marc", "mot de passe sur", "marc@example.com", "Marc", "", b.Pc());
            long autre = b.Magasin.ParLogin("marc")!.Id;
            string vieux = Banc.JetonDe(b.Email(autre, TextesEmails.Verification));
            b.Maintenant = b.Maintenant.AddHours(49);
            Assert.Equal("lien", b.Service.VerifierEmail(vieux).Motif);
        }

        [Theory]
        [InlineData("jean.dupont@gmail.com", "jeandupont@gmail.com")]
        [InlineData("jean.dupont+jeu@gmail.com", "jeandupont@googlemail.com")]
        [InlineData("marie+a@example.com", "MARIE@example.com")]
        public void Une_adresse_est_un_seul_compte_points_et_plus_compris_RF12(string premiere, string variante)
        {
            using var b = new Banc();
            Assert.True(b.Service.Inscrire("une", "mot de passe sur", premiere, "Premier", "", b.Pc()).Ok);
            long id = b.Magasin.ParLogin("une")!.Id;
            int emails = b.Magasin.Emails(100, 0, id).Count;

            // La même réponse qu'une inscription réussie : on ne dit pas que l'adresse existe [A5]…
            var r = b.Service.Inscrire("deux", "mot de passe sur", variante, "Second", "", b.Pc());
            Assert.True(r.Ok);
            // …mais aucun compte n'est créé, et le propriétaire reçoit un mot.
            Assert.Null(b.Magasin.ParLogin("deux"));
            Assert.Equal(emails + 1, b.Magasin.Emails(100, 0, id).Count);
            Assert.Equal(TextesEmails.DejaInscrit, b.Magasin.Emails(1, 0, id)[0].Genre);
        }

        [Fact]
        public void Chez_un_autre_fournisseur_les_points_comptent_mais_la_ressemblance_reste_signalable()
        {
            using var b = new Banc();
            Assert.True(b.Service.Inscrire("une", "mot de passe sur", "jean.dupont@example.com", "Premier", "", b.Pc()).Ok);
            Assert.True(b.Service.Inscrire("deux", "mot de passe sur", "jeandupont@example.com", "Second", "", b.Pc()).Ok);
            Assert.NotNull(b.Magasin.ParLogin("deux"));
        }

        [Fact]
        public void Le_staff_peut_faire_une_exception_a_la_main_RF12()
        {
            using var b = new Banc();
            long id = b.Actif("une", "partage@example.com");
            Assert.True(b.Service.ChangerCase(id, "exception_email", true).Ok);
            Assert.True(b.Service.Inscrire("deux", "mot de passe sur", "partage@example.com", "Second", "", b.Pc()).Ok);
            Assert.NotNull(b.Magasin.ParLogin("deux"));
        }

        [Fact]
        public void Adresses_jetables_refusees_A9()
            => Assert.Equal("email-jetable", Refus(b => b.Service.Inscrire("lina", "mot de passe sur", "x@jetable.example", "Lina", "", b.Pc())));

        [Fact]
        public void Mot_de_passe_de_moins_de_6_refuse_A1()
            => Assert.Equal("mot-de-passe", Refus(b => b.Service.Inscrire("lina", "court", "lina@example.com", "Lina", "", b.Pc())));

        [Fact]
        public void Un_mot_de_passe_courant_n_est_qu_un_conseil_A1()
        {
            using var b = new Banc();
            Assert.True(b.Service.Inscrire("lina", "azerty", "lina@example.com", "Lina", "", b.Pc()).Ok);
            Assert.Equal("TresFaible", Banc.Json(b.Service.EvaluerMotDePasse("azerty", "")).GetProperty("niveau").GetString());
        }

        [Fact]
        public void Pseudo_et_nom_de_compte_uniques_sans_majuscules()
        {
            using var b = new Banc();
            b.Actif("lina", "lina@example.com");
            Assert.Equal("login-pris", b.Service.Inscrire("LINA", "mot de passe sur", "x1@example.com", "Autre", "", b.Pc()).Motif);
            Assert.Equal("pseudo-pris", b.Service.Inscrire("marc", "mot de passe sur", "x2@example.com", "LINA-PSEUDO", "", b.Pc()).Motif);
        }

        [Fact]
        public void L_interrupteur_ferme_ou_reserve_les_inscriptions()
        {
            using var b = new Banc { Regles = new ReglesComptes { Inscriptions = "fermees" } };
            Assert.Equal("inscriptions", b.Service.Inscrire("lina", "mot de passe sur", "lina@example.com", "Lina", "", b.Pc()).Motif);

            b.Regles = new ReglesComptes { Inscriptions = "liste", ListeInscriptions = new[] { "ami@example.com" } };
            Assert.Equal("inscriptions", b.Service.Inscrire("lina", "mot de passe sur", "lina@example.com", "Lina", "", b.Pc()).Motif);
            Assert.True(b.Service.Inscrire("ami", "mot de passe sur", "ami+x@example.com", "Ami", "", b.Pc()).Ok);
        }

        [Fact]
        public void VPN_refuse_a_l_inscription_S817()
        {
            using var b = new Banc();
            b.Ips["198.51.100.1"] = new InfosIp { Ip = "198.51.100.1", Vpn = true };
            Assert.Equal("vpn", b.Service.Inscrire("lina", "mot de passe sur", "lina@example.com", "Lina", "", b.Pc(ip: "198.51.100.1")).Motif);
        }

        private static string Refus(Func<Banc, ResultatGeste> f)
        {
            using var b = new Banc();
            return f(b).Motif;
        }
    }

    [Collection("Secrets")]
    public sealed class ConnexionTests
    {
        [Fact]
        public void Messages_neutres_compte_inconnu_ou_mauvais_mot_de_passe_A5()
        {
            using var b = new Banc();
            b.Actif();
            var inconnu = b.Service.Connecter(new DemandeConnexion("personne", "peu importe", b.Pc()));
            var faux = b.Service.Connecter(new DemandeConnexion("lina", "peu importe", b.Pc()));
            Assert.Equal(inconnu.Motif, faux.Motif);
            Assert.Equal(inconnu.Message, faux.Message);
        }

        [Theory]
        [InlineData("lina")]
        [InlineData("LINA")]
        [InlineData("lina@example.com")]
        [InlineData("lina+jeu@EXAMPLE.com")]
        public void Connexion_par_email_ou_nom_de_compte_S12(string identifiant)
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Entrer(id);
            var r = b.Service.Connecter(new DemandeConnexion(identifiant, "mot de passe sur", b.Pc()));
            Assert.Equal("ok", Banc.Json(r).GetProperty("etat").GetString());
        }

        [Fact]
        public void Nouveau_PC_code_email_de_6_chiffres_puis_appareil_de_confiance_S113()
        {
            using var b = new Banc();
            long id = b.Actif();
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc("pc-a"))));
            Assert.Equal("code-email", r.GetProperty("etat").GetString());

            var email = b.Email(id, TextesEmails.CodeConnexion);
            Assert.Matches(@"^\d{6}$", Banc.CodeDe(email));
            Assert.True(b.Service.ValiderDefi(r.GetProperty("defi").GetString()!, Banc.CodeDe(email)).Ok);
            Assert.Single(b.Magasin.Appareils(id));

            // Le même PC ne redemande rien.
            var encore = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc("pc-a"))));
            Assert.Equal("ok", encore.GetProperty("etat").GetString());
            // Un autre, si.
            var autre = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc("pc-b"))));
            Assert.Equal("code-email", autre.GetProperty("etat").GetString());
        }

        [Fact]
        public void L_email_du_code_est_aussi_l_alerte_jamais_deux_et_jamais_l_IP_complete_S115()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Ips[b.Ip] = new InfosIp { Ip = b.Ip, Pays = "France", Ville = "Lyon", Operateur = "Orange" };
            b.Entrer(id);
            var emails = b.Magasin.Emails(50, 0, id);
            Assert.Empty(emails.Where(e => e.Genre == TextesEmails.AlerteNouveauPc));
            var code = emails.Single(e => e.Genre == TextesEmails.CodeConnexion);
            Assert.Contains("Lyon, France", code.Texte);
            Assert.Contains("Windows", code.Texte);
            Assert.Contains("pas-moi", code.Texte);
            Assert.DoesNotContain(b.Ip, code.Texte);
        }

        [Fact]
        public void Code_valable_15_minutes_S113()
        {
            using var b = new Banc();
            long id = b.Actif();
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc())));
            b.Maintenant = b.Maintenant.AddMinutes(16);
            Assert.Equal("defi", b.Service.ValiderDefi(r.GetProperty("defi").GetString()!, Banc.CodeDe(b.Email(id, TextesEmails.CodeConnexion))).Motif);
        }

        [Fact]
        public void Le_meme_code_ne_sert_pas_deux_fois()
        {
            using var b = new Banc();
            long id = b.Actif();
            string defi = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()))).GetProperty("defi").GetString()!;
            string code = Banc.CodeDe(b.Email(id, TextesEmails.CodeConnexion));
            Assert.True(b.Service.ValiderDefi(defi, code).Ok);
            Assert.False(b.Service.ValiderDefi(defi, code).Ok);
        }

        [Fact]
        public void Trois_codes_faux_gel_1_h_et_email_le_jeu_reste_jouable_RF15()
        {
            using var b = new Banc();
            long id = b.Actif();
            string defi = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()))).GetProperty("defi").GetString()!;

            Assert.Equal("code", b.Service.ValiderDefi(defi, "000000x").Motif);
            Assert.Equal("code", b.Service.ValiderDefi(defi, "000000x").Motif);
            Assert.Equal("code-epuise", b.Service.ValiderDefi(defi, "000000x").Motif);

            // Gel des actions à risque ; marcher et parler restent permis.
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
            Assert.False(b.Restrictions.Controler(id, ActionControlee.SupprimerPersonnage).Permis);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
            Assert.Contains("pas-moi", b.Email(id, TextesEmails.CodesFaux).Texte);

            // Un nouveau code se demande : le vrai joueur n'est pas enfermé dehors.
            Assert.Equal("code-email", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()))).GetProperty("etat").GetString());

            // Le gel s'arrête seul au bout d'une heure.
            b.Maintenant = b.Maintenant.AddMinutes(61);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
        }

        [Fact]
        public void Un_nouveau_code_annule_l_ancien()
        {
            using var b = new Banc();
            long id = b.Actif();
            string defi1 = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()))).GetProperty("defi").GetString()!;
            string code1 = Banc.CodeDe(b.Email(id, TextesEmails.CodeConnexion));
            b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()));
            Assert.Equal("defi", b.Service.ValiderDefi(defi1, code1).Motif);
        }

        [Fact]
        public void Trop_de_codes_demandes_plus_aucun_email_ne_part()
        {
            using var b = new Banc { Regles = new ReglesComptes { EmailsParHeure = 3 } };
            long id = b.Actif();
            var dernier = new ResultatGeste(true);
            for (int i = 0; i < 4; i++)
                dernier = b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()));
            Assert.Equal("trop-d-emails", dernier.Motif);
            Assert.Equal(3, b.Magasin.Emails(50, 0, id).Count);
        }

        [Fact]
        public void Les_alertes_passent_toujours_et_n_empechent_pas_de_se_retablir()
        {
            using var b = new Banc { Regles = new ReglesComptes { EmailsParHeure = 2 } };
            long id = b.Actif();
            b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()));
            Assert.Equal("trop-d-emails", b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc())).Motif);

            // La limite est atteinte : une alerte part quand même, sans se compter.
            Assert.True(b.Service.ChangerMotDePasse(id, 0, "mot de passe sur", "nouveau mot de passe", "", b.Ip).Ok);
            Assert.NotNull(b.Email(id, TextesEmails.MotDePasseChange));
            b.Maintenant = b.Maintenant.AddHours(2);
            Assert.True(b.Service.Connecter(new DemandeConnexion("lina", "nouveau mot de passe", b.Pc())).Ok);
        }

        [Fact]
        public void Nouvelle_IP_code_seulement_si_le_pays_ou_l_operateur_change_RF16()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Ips["90.84.0.1"] = new InfosIp { Pays = "France", Operateur = "Orange" };
            b.Ips["90.84.0.2"] = new InfosIp { Pays = "France", Operateur = "Orange" };
            b.Ips["81.0.0.1"] = new InfosIp { Pays = "France", Operateur = "Free" };
            b.Ips["8.8.4.4"] = new InfosIp { Pays = "Belgique", Operateur = "Orange" };
            b.Entrer(id, client: b.Pc(ip: "90.84.0.1"));

            string Etat(string ip) => Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc(ip: ip)))).GetProperty("etat").GetString()!;
            Assert.Equal("ok", Etat("90.84.0.2"));
            Assert.Equal("code-email", Etat("81.0.0.1"));
            Assert.Equal("code-email", Etat("8.8.4.4"));
        }

        [Fact]
        public void Interrupteur_code_a_chaque_nouvelle_IP_S112()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Ips["90.84.0.1"] = new InfosIp { Pays = "France", Operateur = "Orange" };
            b.Ips["90.84.0.2"] = new InfosIp { Pays = "France", Operateur = "Orange" };
            b.Entrer(id, client: b.Pc(ip: "90.84.0.1"));
            b.Regles = new ReglesComptes { CodeChaqueIp = true };
            Assert.Equal("code-email", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc(ip: "90.84.0.2")))).GetProperty("etat").GetString());
            // L'exception par compte fait pareil, interrupteur éteint.
            b.Regles = new ReglesComptes();
            b.Entrer(id, client: b.Pc(ip: "90.84.0.2"));
            b.Service.ChangerCase(id, "code_chaque_ip", true);
            Assert.Equal("code-email", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc(ip: "90.84.0.1")))).GetProperty("etat").GetString());
        }

        [Fact]
        public void Six_mois_sans_venir_code_meme_sur_un_PC_connu_A12()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Entrer(id);
            b.Maintenant = b.Maintenant.AddDays(184);
            Assert.Equal("code-email", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()))).GetProperty("etat").GetString());
        }

        [Fact]
        public void Le_code_se_coupe_en_developpement_S916_mais_l_alerte_part()
        {
            using var b = new Banc { Regles = new ReglesComptes { CodeEmailActif = false } };
            long id = b.Actif();
            Assert.Equal("ok", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()))).GetProperty("etat").GetString());
            Assert.NotNull(b.Email(id, TextesEmails.AlerteNouveauPc));
        }

        [Fact]
        public void Compte_d_avant_sans_email_entre_sans_code_et_on_lui_demande_son_adresse()
        {
            using var b = new Banc();
            b.CompteDAvant("ancien", "ancien mot de passe");
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("ancien", "ancien mot de passe", b.Pc())));
            Assert.Equal("ok", r.GetProperty("etat").GetString());
            Assert.True(r.GetProperty("emailManquant").GetBoolean());
        }

        [Fact]
        public void VPN_refuse_sauf_case_du_compte_S117()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Ips["198.51.100.1"] = new InfosIp { Vpn = true };
            Assert.Equal("vpn", b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc(ip: "198.51.100.1"))).Motif);
            b.Service.ChangerCase(id, "vpn", true);
            Assert.True(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc(ip: "198.51.100.1"))).Ok);
        }

        [Fact]
        public void Un_VPN_ne_dit_rien_a_celui_qui_n_a_pas_le_mot_de_passe()
        {
            using var b = new Banc();
            b.Actif();
            b.Ips["198.51.100.1"] = new InfosIp { Vpn = true };
            Assert.Equal("identifiants", b.Service.Connecter(new DemandeConnexion("lina", "faux mot de passe", b.Pc(ip: "198.51.100.1"))).Motif);
        }

        private sealed class CaptchaFaux : IVerificateurCaptcha
        {
            public System.Threading.Tasks.Task<bool> VerifierAsync(string jeton, string? ip, System.Threading.CancellationToken ct)
                => System.Threading.Tasks.Task.FromResult(jeton == "bon");
        }

        [Fact]
        public void Captcha_apres_3_echecs_A4()
        {
            using var b = new Banc(new CaptchaFaux());
            b.Service.Inscrire("lina", "mot de passe sur", "lina@example.com", "Lina", "bon", b.Pc());
            for (int i = 0; i < 3; i++)
                Assert.Equal("identifiants", b.Service.Connecter(new DemandeConnexion("lina", "faux mot de passe", b.Pc())).Motif);

            Assert.Equal("captcha", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "faux mot de passe", b.Pc()))).GetProperty("etat").GetString());
            Assert.Equal("identifiants", b.Service.Connecter(new DemandeConnexion("lina", "faux mot de passe", b.Pc(), Captcha: "bon")).Motif);
        }

        [Fact]
        public void Captcha_obligatoire_a_l_inscription_quand_il_est_branche()
        {
            using var b = new Banc(new CaptchaFaux());
            Assert.Equal("captcha", b.Service.Inscrire("lina", "mot de passe sur", "lina@example.com", "Lina", "", b.Pc()).Motif);
        }

        [Fact]
        public void Attente_qui_s_allonge_apres_trop_d_echecs_A3()
        {
            using var b = new Banc();
            b.Actif();
            string dernier = "";
            for (int i = 0; i < 25 && dernier != "attente"; i++)
                dernier = b.Service.Connecter(new DemandeConnexion("lina", "faux mot de passe", b.Pc())).Motif;
            Assert.Equal("attente", dernier);
        }

        [Fact]
        public void L_historique_note_date_appareil_pays_et_masque_l_IP_S113()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Ips[b.Ip] = new InfosIp { Pays = "France", Ville = "Lyon", Operateur = "Orange" };
            b.Entrer(id);
            b.Service.Connecter(new DemandeConnexion("lina", "faux mot de passe", b.Pc()));

            var h = Banc.Json(b.Service.Historique(id, 10));
            var lignes = h.GetProperty("connexions").EnumerateArray().ToList();
            Assert.Equal(2, lignes.Count);
            Assert.False(lignes[0].GetProperty("reussie").GetBoolean());
            Assert.True(lignes[1].GetProperty("reussie").GetBoolean());
            Assert.Equal("France", lignes[1].GetProperty("pays").GetString());
            Assert.Contains("Windows", lignes[1].GetProperty("appareil").GetString());
            Assert.EndsWith(".x.x", lignes[1].GetProperty("ip").GetString());
            Assert.DoesNotContain(b.Ip, h.ToString());
            // Le crédit de la liste est obligatoire là où on montre un pays.
            Assert.Contains("DB-IP", h.GetProperty("credit").GetString());
        }

        [Fact]
        public void Derniere_connexion_avec_la_ville_A13()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Ips[b.Ip] = new InfosIp { Pays = "France", Ville = "Lyon" };
            b.Entrer(id);
            b.Maintenant = b.Maintenant.AddHours(3);
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc())));
            Assert.Equal("Lyon", r.GetProperty("derniereConnexion").GetProperty("ville").GetString());
        }
    }

    [Collection("Secrets")]
    public sealed class SessionsTests
    {
        [Fact]
        public void Rester_connecte_30_jours_sinon_12_heures_S712()
        {
            using var b = new Banc();
            long id = b.Actif();
            string longue = b.Entrer(id, reste: true);
            string courte = b.Entrer(id);
            b.Maintenant = b.Maintenant.AddHours(13);
            Assert.Null(b.Service.Session(courte, EspaceSession.Site));
            Assert.NotNull(b.Service.Session(longue, EspaceSession.Site));
            b.Maintenant = b.Maintenant.AddDays(30);
            Assert.Null(b.Service.Session(longue, EspaceSession.Site));
        }

        [Fact]
        public void Le_jeton_n_est_pas_dans_la_base()
        {
            using var b = new Banc();
            long id = b.Actif();
            string jeton = b.Entrer(id);
            Assert.DoesNotContain(jeton, File.ReadAllText(b.Fichier, System.Text.Encoding.Latin1));
        }

        [Fact]
        public void Sessions_actives_et_deconnecter_partout_sauf_la_mienne_A8()
        {
            using var b = new Banc();
            long id = b.Actif();
            string moi = b.Entrer(id);
            string autre = b.Entrer(id, client: b.Pc("pc-2"));
            var session = b.Service.Session(moi, EspaceSession.Site)!;
            Assert.Equal(2, Banc.Json(b.Service.Sessions(id, session.Id)).GetProperty("sessions").GetArrayLength());

            b.Service.DeconnecterPartout(id, session.Id);
            Assert.NotNull(b.Service.Session(moi, EspaceSession.Site));
            Assert.Null(b.Service.Session(autre, EspaceSession.Site));
            Assert.Contains(id, b.Deconnectes);
        }

        [Fact]
        public void On_ne_coupe_pas_la_session_d_un_autre()
        {
            using var b = new Banc();
            long lina = b.Actif();
            long marc = b.Actif("marc", "marc@example.com");
            string jeton = b.Entrer(marc, "marc");
            var session = b.Service.Session(jeton, EspaceSession.Site)!;
            Assert.False(b.Service.CouperSession(lina, session.Id));
            Assert.NotNull(b.Service.Session(jeton, EspaceSession.Site));
        }

        [Fact]
        public void Appareils_de_confiance_en_retirer_un_ou_tous_S113()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Entrer(id, client: b.Pc("a"));
            b.Entrer(id, client: b.Pc("b"));
            var liste = b.Magasin.Appareils(id);
            Assert.Equal(2, liste.Count);
            Assert.Equal(1, b.Service.RetirerAppareils(id, liste[0].Id));
            Assert.Equal(1, b.Service.RetirerAppareils(id));
            Assert.Empty(b.Magasin.Appareils(id));
            Assert.Equal("code-email", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc("a")))).GetProperty("etat").GetString());
        }
    }

    [Collection("Secrets")]
    public sealed class MotDePasseTests
    {
        [Fact]
        public void Changer_deconnecte_partout_sauf_ici_et_delai_24_h_A7_A11()
        {
            using var b = new Banc();
            long id = b.Actif();
            string moi = b.Entrer(id);
            string autre = b.Entrer(id, client: b.Pc("pc-2"));
            var session = b.Service.Session(moi, EspaceSession.Site)!;

            Assert.True(b.Service.ChangerMotDePasse(id, session.Id, "mot de passe sur", "nouveau mot de passe", "", b.Ip).Ok);
            Assert.NotNull(b.Service.Session(moi, EspaceSession.Site));
            Assert.Null(b.Service.Session(autre, EspaceSession.Site));
            Assert.Contains(id, b.Deconnectes);

            Assert.False(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Hdv).Permis);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.JeterDetruire).Permis);
            b.Maintenant = b.Maintenant.AddHours(25);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);

            Assert.NotNull(b.Email(id, TextesEmails.MotDePasseChange));
            Assert.Equal("identifiants", b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc())).Motif);
        }

        [Fact]
        public void Confirme_par_la_2FA_pas_de_delai_A11()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (secret, _) = b.DeuxFa(id);
            Assert.True(b.Service.ChangerMotDePasse(id, 0, "mot de passe sur", "nouveau mot de passe", b.CodeTotp(id, secret), b.Ip).Ok);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
        }

        [Fact]
        public void Avec_la_2FA_le_code_est_obligatoire_S19()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.DeuxFa(id);
            Assert.Equal("code", b.Service.ChangerMotDePasse(id, 0, "mot de passe sur", "nouveau mot de passe", "", b.Ip).Motif);
            Assert.Equal("mot-de-passe-faux", b.Service.ChangerMotDePasse(id, 0, "faux", "nouveau mot de passe", "", b.Ip).Motif);
        }

        [Fact]
        public void Oublie_reponse_neutre_lien_unique_30_minutes_le_nouveau_annule_l_ancien_A6()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.Equal(b.Service.MotDePasseOublie("personne@example.com").Ok, b.Service.MotDePasseOublie("lina@example.com").Ok);
            string premier = Banc.JetonDe(b.Email(id, TextesEmails.MotDePasseOublie));
            b.Service.MotDePasseOublie("lina");
            string second = Banc.JetonDe(b.Email(id, TextesEmails.MotDePasseOublie));
            Assert.NotEqual(premier, second);

            Assert.Equal("lien", b.Service.ReinitialiserMotDePasse(premier, "nouveau mot de passe", "", b.Ip).Motif);
            Assert.True(b.Service.ReinitialiserMotDePasse(second, "nouveau mot de passe", "", b.Ip).Ok);
            Assert.Equal("lien", b.Service.ReinitialiserMotDePasse(second, "encore un autre", "", b.Ip).Motif);
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Hdv).Permis);

            b.Service.MotDePasseOublie("lina");
            string vieux = Banc.JetonDe(b.Email(id, TextesEmails.MotDePasseOublie));
            b.Maintenant = b.Maintenant.AddMinutes(31);
            Assert.Equal("lien", b.Service.ReinitialiserMotDePasse(vieux, "encore un autre", "", b.Ip).Motif);
        }

        [Fact]
        public void Un_mauvais_nouveau_mot_de_passe_ne_grille_pas_le_lien()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Service.MotDePasseOublie("lina");
            string lien = Banc.JetonDe(b.Email(id, TextesEmails.MotDePasseOublie));
            Assert.Equal("mot-de-passe", b.Service.ReinitialiserMotDePasse(lien, "court", "", b.Ip).Motif);
            Assert.True(b.Service.ReinitialiserMotDePasse(lien, "nouveau mot de passe", "", b.Ip).Ok);
        }
    }

    [Collection("Secrets")]
    public sealed class EmailChangeTests
    {
        [Fact]
        public void Le_changement_attend_la_confirmation_puis_previent_l_ancienne_avec_annuler_MA30()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.True(b.Service.DemanderChangementEmail(id, "mot de passe sur", "neuf@example.com", "", b.Ip).Ok);
            Assert.Equal("lina@example.com", b.Magasin.ParId(id)!.Email);

            var confirmer = b.Email(id, TextesEmails.NouvelleAdresse);
            Assert.Equal("neuf@example.com", confirmer.Destinataire);
            Assert.True(b.Service.ConfirmerChangementEmail(Banc.JetonDe(confirmer), b.Ip).Ok);
            Assert.Equal("neuf@example.com", b.Magasin.ParId(id)!.Email);

            // L'ancienne adresse reçoit le lien « annuler ».
            var alerte = b.Email(id, TextesEmails.AdresseChangee);
            Assert.Equal("lina@example.com", alerte.Destinataire);
            Assert.Contains("annuler-email", alerte.Texte);

            // 24 h sans échange ni HDV [A11].
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);

            // Annuler : l'ancienne revient, tout le monde dehors.
            string jeton = b.Entrer(id, client: b.Pc("pc-2"));
            Assert.True(b.Service.AnnulerChangementEmail(Banc.JetonDe(alerte), b.Ip).Ok);
            Assert.Equal("lina@example.com", b.Magasin.ParId(id)!.Email);
            Assert.Null(b.Service.Session(jeton, EspaceSession.Site));
            Assert.Single(b.AlertesStaff);
        }

        [Fact]
        public void Le_lien_annuler_expire_apres_7_jours()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Service.DemanderChangementEmail(id, "mot de passe sur", "neuf@example.com", "", b.Ip);
            b.Service.ConfirmerChangementEmail(Banc.JetonDe(b.Email(id, TextesEmails.NouvelleAdresse)), b.Ip);
            string annuler = Banc.JetonDe(b.Email(id, TextesEmails.AdresseChangee));
            b.Maintenant = b.Maintenant.AddDays(8);
            Assert.Equal("lien", b.Service.AnnulerChangementEmail(annuler, b.Ip).Motif);
        }

        [Fact]
        public void Confirme_par_la_2FA_pas_de_delai_A11()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (secret, _) = b.DeuxFa(id);
            b.Service.DemanderChangementEmail(id, "mot de passe sur", "neuf@example.com", b.CodeTotp(id, secret), b.Ip);
            b.Service.ConfirmerChangementEmail(Banc.JetonDe(b.Email(id, TextesEmails.NouvelleAdresse)), b.Ip);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
        }

        [Fact]
        public void Une_adresse_deja_prise_ne_le_dit_pas_et_ne_change_rien()
        {
            using var b = new Banc();
            long lina = b.Actif();
            string adresse = b.Magasin.ParId(lina)!.Email;
            b.Actif("marc", "marc@example.com");
            int avant = b.Magasin.Emails(100, 0, lina).Count;
            Assert.True(b.Service.DemanderChangementEmail(lina, "mot de passe sur", "marc@example.com", "", b.Ip).Ok);
            Assert.Equal(avant, b.Magasin.Emails(100, 0, lina).Count);
            // « En attente » comme une autre : la page du compte ne doit pas dire que cette adresse existe (DP-14).
            Assert.Equal("marc@example.com", b.Magasin.ParId(lina)!.EmailEnAttente);
            Assert.Equal(adresse, b.Magasin.ParId(lina)!.Email);
        }

        [Fact]
        public void Un_compte_d_avant_ajoute_sa_premiere_adresse_sans_delai()
        {
            using var b = new Banc();
            long id = b.CompteDAvant("ancien", "ancien mot de passe");
            b.Service.DemanderChangementEmail(id, "ancien mot de passe", "ancien@example.com", "", b.Ip);
            Assert.True(b.Service.ConfirmerChangementEmail(Banc.JetonDe(b.Email(id, TextesEmails.NouvelleAdresse)), b.Ip).Ok);
            Assert.Equal("ancien@example.com", b.Magasin.ParId(id)!.Email);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
        }
    }

    [Collection("Secrets")]
    public sealed class DeuxFaTests
    {
        private static string Etat(Banc b, ClientCompte c, out string defi)
        {
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", c)));
            defi = r.TryGetProperty("defi", out var d) ? d.GetString()! : "";
            return r.GetProperty("etat").GetString()!;
        }

        [Fact]
        public void Le_code_de_l_application_remplace_le_code_email_et_l_alerte_part_sans_code_S111_MA31()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (secret, _) = b.DeuxFa(id);
            int codes = b.Magasin.Emails(100, 0, id).Count(e => e.Genre == TextesEmails.CodeConnexion);

            Assert.Equal("2fa", Etat(b, b.Pc("neuf"), out string defi));
            Assert.Equal(codes, b.Magasin.Emails(100, 0, id).Count(e => e.Genre == TextesEmails.CodeConnexion));
            Assert.True(b.Service.ValiderDefi(defi, b.CodeTotp(id, secret)).Ok);

            var alerte = b.Email(id, TextesEmails.AlerteNouveauPc);
            Assert.DoesNotMatch(@"\b\d{6}\b", alerte.Sujet);
            Assert.Contains("pas-moi", alerte.Texte);
        }

        [Fact]
        public void Le_meme_code_ne_rouvre_pas_deux_fois_S18()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (secret, _) = b.DeuxFa(id);
            string code = b.CodeTotp(id, secret);
            Etat(b, b.Pc("a"), out string defi);
            Assert.True(b.Service.ValiderDefi(defi, code).Ok);
            Etat(b, b.Pc("b"), out defi);
            Assert.Equal("code", b.Service.ValiderDefi(defi, code).Motif);
        }

        [Fact]
        public void Le_secret_n_est_pas_lisible_dans_la_base()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (secret, recuperation) = b.DeuxFa(id);
            string contenu = File.ReadAllText(b.Fichier, System.Text.Encoding.Latin1);
            Assert.DoesNotContain(secret, contenu);
            Assert.DoesNotContain(recuperation, contenu);
        }

        [Fact]
        public void Code_de_recuperation_ouvre_une_fois_et_oblige_a_reconfigurer_S19()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (_, recuperation) = b.DeuxFa(id);
            Assert.Matches(@"^([a-z0-9]{10}-){5}[a-z0-9]{10}$", recuperation);

            Etat(b, b.Pc("neuf"), out string defi);
            var r = Banc.Json(b.Service.ValiderDefi(defi, recuperation));
            Assert.True(r.GetProperty("reconfigurer2fa").GetBoolean());
            Assert.False(b.Magasin.ParId(id)!.DeuxFa);
            Assert.True(b.Service.CommencerDeuxFa(id, "mot de passe sur").Ok);
        }

        [Fact]
        public void Desactiver_ou_regenerer_exige_mot_de_passe_et_code_S19()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (secret, ancien) = b.DeuxFa(id);
            Assert.Equal("code", b.Service.RegenererCodeRecuperation(id, "mot de passe sur", "", b.Ip).Motif);
            Assert.Equal("mot-de-passe-faux", b.Service.DesactiverDeuxFa(id, "faux", b.CodeTotp(id, secret), b.Ip).Motif);

            var nouveau = b.Service.RegenererCodeRecuperation(id, "mot de passe sur", b.CodeTotp(id, secret), b.Ip);
            Assert.True(nouveau.Ok);
            Assert.NotEqual(ancien, Banc.Json(nouveau).GetProperty("codeRecuperation").GetString());

            b.Maintenant = b.Maintenant.AddSeconds(30);
            Assert.True(b.Service.DesactiverDeuxFa(id, "mot de passe sur", b.CodeTotp(id, secret), b.Ip).Ok);
            Assert.False(b.Magasin.ParId(id)!.DeuxFa);
        }

        [Fact]
        public void Trop_de_codes_faux_retour_au_mot_de_passe_puis_attente()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.DeuxFa(id);
            Etat(b, b.Pc("neuf"), out string defi);
            for (int i = 0; i < 4; i++) Assert.Equal("code", b.Service.ValiderDefi(defi, "000000").Motif);
            Assert.Equal("code-epuise", b.Service.ValiderDefi(defi, "000000").Motif);
            Assert.Equal("defi", b.Service.ValiderDefi(defi, "000000").Motif);

            // Le mot de passe bon ne remet pas le compteur à zéro : on ne devine pas un code par rafales.
            Etat(b, b.Pc("neuf"), out defi);
            Assert.Equal("attente", b.Service.ValiderDefi(defi, "000000").Motif);
        }

        [Fact]
        public void Le_staff_retire_la_2FA_avec_un_motif_et_le_Discord_est_prevenu_S19()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.DeuxFa(id);
            Assert.Equal("motif", b.Service.RetirerDeuxFa(id, " ", "modo").Motif);
            Assert.True(b.Service.RetirerDeuxFa(id, "téléphone perdu, vérifié", "modo").Ok);
            Assert.False(b.Magasin.ParId(id)!.DeuxFa);
            Assert.Single(b.AlertesStaff);
        }
    }

    [Collection("Secrets")]
    public sealed class PasMoiTests
    {
        [Fact]
        public void Coupe_verrouille_vide_les_appareils_previent_et_se_debloque_par_le_mot_de_passe_S114()
        {
            using var b = new Banc();
            long id = b.Actif();
            string session = b.Entrer(id);
            Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc("pirate"))));
            string lien = Banc.JetonDe(new EmailLu(0, 0, default, "", "", "", Regex.Match(b.Email(id, TextesEmails.CodeConnexion).Texte, @"compte/pas-moi\?jeton=\S+").Value));

            Assert.True(b.Service.PasMoi(lien, b.Ip).Ok);
            Assert.Equal(EtatCompte.Verrouille, b.Magasin.ParId(id)!.Etat);
            Assert.Null(b.Service.Session(session, EspaceSession.Site));
            Assert.Empty(b.Magasin.Appareils(id));
            Assert.Contains(id, b.Deconnectes);
            Assert.Single(b.AlertesStaff);
            Assert.Equal("verrouille", b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc())).Motif);

            // Le lien du mail de déblocage.
            string reset = Banc.JetonDe(b.Email(id, TextesEmails.PasMoi));
            Assert.True(b.Service.ReinitialiserMotDePasse(reset, "nouveau mot de passe", "", b.Ip).Ok);
            Assert.Equal(EtatCompte.Actif, b.Magasin.ParId(id)!.Etat);
            Assert.Equal("code-email", Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "nouveau mot de passe", b.Pc()))).GetProperty("etat").GetString());
        }

        [Fact]
        public void Le_code_en_attente_est_annule_S114()
        {
            using var b = new Banc();
            long id = b.Actif();
            string defi = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc("pirate")))).GetProperty("defi").GetString()!;
            var email = b.Email(id, TextesEmails.CodeConnexion);
            string lien = Regex.Match(email.Texte, @"jeton=([A-Za-z0-9_\-]+)").Groups[1].Value;
            b.Service.PasMoi(lien, b.Ip);
            Assert.Equal("defi", b.Service.ValiderDefi(defi, Banc.CodeDe(email)).Motif);
        }

        [Fact]
        public void Le_lien_ne_sert_qu_une_fois()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc()));
            string lien = Banc.JetonDe(b.Email(id, TextesEmails.CodeConnexion));
            Assert.True(b.Service.PasMoi(lien, b.Ip).Ok);
            Assert.Equal("lien", b.Service.PasMoi(lien, b.Ip).Motif);
        }
    }

    [Collection("Secrets")]
    public sealed class RestrictionsTests
    {
        [Fact]
        public void Compte_gele_il_entre_et_lit_le_motif_mais_ni_parler_ni_echanger_ni_vendre_S735()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.True(b.Service.Geler(id, "insultes répétées", 0, "modo").Ok);

            foreach (var a in new[] { ActionControlee.Parler, ActionControlee.Echanger, ActionControlee.Hdv, ActionControlee.ModeMarchand })
                Assert.False(b.Restrictions.Controler(id, a).Permis);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.JeterDetruire).Permis);

            string jeton = b.Entrer(id);
            var session = b.Service.Session(jeton, EspaceSession.Site)!;
            var compte = Banc.Json(b.Service.Compte(id, session.Id));
            Assert.Contains("insultes répétées", compte.GetProperty("restrictions")[0].GetProperty("message").GetString());

            Assert.Equal(1, Banc.Json(b.Service.Degeler(id, "modo")).GetProperty("levees").GetInt32());
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
        }

        [Fact]
        public void Le_gel_exige_un_motif()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.Equal("motif", b.Service.Geler(id, "  ", 0, "modo").Motif);
        }

        [Fact]
        public void Un_gel_jusqu_a_une_date_s_arrete_seul()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Service.Geler(id, "motif", 60, "modo");
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
            b.Maintenant = b.Maintenant.AddMinutes(61);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
        }

        [Fact]
        public void Reposer_une_restriction_ne_la_raccourcit_jamais()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Restrictions.Poser(id, GenreRestriction.GelRisque, TimeSpan.FromHours(2), "un", "test");
            b.Restrictions.Poser(id, GenreRestriction.GelRisque, TimeSpan.FromMinutes(5), "deux", "test");
            Assert.Single(b.Restrictions.Actives(id));
            b.Maintenant = b.Maintenant.AddMinutes(30);
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);

            // Un gel sans fin le reste.
            b.Restrictions.Poser(id, GenreRestriction.CompteGele, null, "sans fin", "test");
            b.Restrictions.Poser(id, GenreRestriction.CompteGele, TimeSpan.FromMinutes(5), "court", "test");
            b.Maintenant = b.Maintenant.AddDays(30);
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
        }

        [Fact]
        public void Lever_garde_la_ligne_pour_l_historique()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Service.Geler(id, "motif", 0, "modo");
            b.Service.Degeler(id, "modo");
            Assert.Empty(b.Restrictions.Actives(id));
            Assert.Single(b.Restrictions.Toutes(id));
        }

        [Fact]
        public void Muet_empeche_seulement_de_parler()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Restrictions.Poser(id, GenreRestriction.Muet, TimeSpan.FromMinutes(5), "flood", "test");
            Assert.False(b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
            Assert.True(b.Restrictions.Controler(id, ActionControlee.Echanger).Permis);
        }

        [Fact]
        public void Base_en_panne_on_laisse_parler_mais_rien_ne_sort()
        {
            var r = new Restrictions("Data Source=Z:/nexiste/pas/du-tout.db;Mode=ReadOnly;Pooling=False");
            Assert.True(r.Controler(1, ActionControlee.Parler).Permis);
            Assert.False(r.Controler(1, ActionControlee.Echanger).Permis);
        }

        [Theory]
        [InlineData("fr", "Motif")]
        [InlineData("en", "Reason")]
        [InlineData("es", "Motivo")]
        public void Le_message_est_dans_la_langue_du_joueur(string langue, string attendu)
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Service.Geler(id, "x", 0, "modo");
            Assert.Contains(attendu, b.Restrictions.Controler(id, ActionControlee.Parler).Message(langue, b.Maintenant));
        }
    }

    [Collection("Secrets")]
    public sealed class StaffEtLiensTests
    {
        [Fact]
        public void Compte_staff_nom_mot_de_passe_et_adresse_differents_alias_refuses_RF13()
        {
            using var b = new Banc();
            long j = b.Actif("lina", "lina.dupont@gmail.com");
            int modo = Roles.Moderador;
            Assert.Equal("meme-login", b.Service.CreerCompteStaff(j, "lina", "autre mot de passe", "s@example.com", "Staff1", modo).Motif);
            Assert.Equal("meme-mot-de-passe", b.Service.CreerCompteStaff(j, "lina-staff", "mot de passe sur", "s@example.com", "Staff1", modo).Motif);
            Assert.Equal("meme-email", b.Service.CreerCompteStaff(j, "lina-staff", "autre mot de passe", "linadupont+staff@gmail.com", "Staff1", modo).Motif);
            Assert.Equal("role", b.Service.CreerCompteStaff(j, "lina-staff", "autre mot de passe", "s@example.com", "Staff1", Roles.Jugador).Motif);

            var r = b.Service.CreerCompteStaff(j, "lina-staff", "autre mot de passe", "s@example.com", "Staff1", modo);
            Assert.True(r.Ok, r.Motif);
            var staff = b.Magasin.ParLogin("lina-staff")!;
            Assert.Equal(j, staff.CompteJoueur);
            Assert.Equal(modo, staff.Role);
            Assert.Equal(EtatCompte.AVerifier, staff.Etat);
        }

        [Fact]
        public void Le_panel_refuse_un_joueur_avec_la_meme_reponse_qu_un_mauvais_mot_de_passe()
        {
            using var b = new Banc();
            b.Actif();
            var r = b.Service.Connecter(new DemandeConnexion("lina", "mot de passe sur", b.Pc(), Espace: EspaceSession.Panel));
            Assert.Equal("identifiants", r.Motif);
        }

        private static long Staff(Banc b)
        {
            long j = b.Actif("joueur", "joueur@example.com", "mot de passe joueur");
            b.Service.CreerCompteStaff(j, "modo", "mot de passe sur", "modo@example.com", "Modo", Roles.Moderador);
            long id = b.Magasin.ParLogin("modo")!.Id;
            b.Service.VerifierEmail(Banc.JetonDe(b.Email(id, TextesEmails.Verification)));
            return id;
        }

        [Fact]
        public void Le_staff_sans_2FA_doit_la_poser_avant_d_entrer_au_panel_S110()
        {
            using var b = new Banc();
            long id = Staff(b);
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("modo", "mot de passe sur", b.Pc(), Espace: EspaceSession.Panel)));
            Assert.Equal("2fa-a-configurer", r.GetProperty("etat").GetString());

            // Ce jeton sert au site pour poser la 2FA, et n'ouvre pas le panel.
            string jeton = r.GetProperty("jetonCompte").GetString()!;
            Assert.NotNull(b.Service.Session(jeton, EspaceSession.Site));
            Assert.Equal(0, b.Service.CompteDuPanel(jeton));
            b.Maintenant = b.Maintenant.AddMinutes(11);
            Assert.Null(b.Service.Session(jeton, EspaceSession.Site));
        }

        [Fact]
        public void Le_panel_demande_la_2FA_a_chaque_connexion_et_sa_session_meurt_apres_30_minutes_S110()
        {
            using var b = new Banc();
            long id = Staff(b);
            var (secret, _) = b.DeuxFa(id);

            for (int i = 0; i < 2; i++)
            {
                b.Maintenant = b.Maintenant.AddSeconds(30);
                var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("modo", "mot de passe sur", b.Pc("pc-1"), Espace: EspaceSession.Panel)));
                Assert.Equal("2fa", r.GetProperty("etat").GetString());
                string jeton = Banc.Json(b.Service.ValiderDefi(r.GetProperty("defi").GetString()!, b.CodeTotp(id, secret))).GetProperty("jeton").GetString()!;
                Assert.Equal(id, b.Service.CompteDuPanel(jeton));
                // Une session du panel n'ouvre pas l'espace joueur, et l'inverse non plus.
                Assert.Null(b.Service.Session(jeton, EspaceSession.Site));

                // Tant qu'elle sert, elle vit.
                b.Maintenant = b.Maintenant.AddMinutes(25);
                Assert.Equal(id, b.Service.CompteDuPanel(jeton));
                b.Maintenant = b.Maintenant.AddMinutes(25);
                Assert.Equal(id, b.Service.CompteDuPanel(jeton));
                b.Maintenant = b.Maintenant.AddMinutes(31);
                Assert.Equal(0, b.Service.CompteDuPanel(jeton));
            }
        }

        [Fact]
        public void Le_staff_ne_retire_pas_sa_propre_2FA_S110()
        {
            using var b = new Banc();
            long id = Staff(b);
            var (secret, _) = b.DeuxFa(id);
            Assert.Equal("2fa-staff", b.Service.DesactiverDeuxFa(id, "mot de passe sur", b.CodeTotp(id, secret), b.Ip).Motif);
        }

        [Fact]
        public void Comptes_lies_meme_PC_ou_meme_foyer()
        {
            using var b = new Banc();
            long a = b.Actif("aaa", "a@example.com");
            long c = b.Actif("ccc", "c@example.com");
            long d = b.Actif("ddd", "d@example.com");
            Assert.False(b.Magasin.ComptesLies(a, c));

            b.Entrer(a, "aaa", client: b.Pc("meme-pc"));
            b.Entrer(c, "ccc", client: b.Pc("meme-pc"));
            b.Entrer(d, "ddd", client: b.Pc("autre-pc", "198.51.100.77"));
            Assert.True(b.Magasin.ComptesLies(a, c));
            Assert.False(b.Magasin.ComptesLies(a, d));

            b.Service.ChangerFoyer(a, 7);
            b.Service.ChangerFoyer(d, 7);
            Assert.True(b.Magasin.ComptesLies(a, d));
        }

        [Fact]
        public void Case_inconnue_refusee_et_cases_ecrites()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.Equal("case", b.Service.ChangerCase(id, "Password", true).Motif);
            foreach (string nom in new[] { "multicompte", "vpn", "compte_test" }) Assert.True(b.Service.ChangerCase(id, nom, true).Ok);
            var c = b.Magasin.ParId(id)!;
            Assert.True(c.Multicompte && c.Vpn && c.CompteTest);
            Assert.True(Banc.Json(b.Service.Fiche(id)).GetProperty("badgeTest").GetBoolean());
        }

        [Fact]
        public void Le_magasin_refuse_une_colonne_hors_liste()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.Throws<ArgumentException>(() => b.Magasin.Mettre(id, ("Id; DROP TABLE Accounts", 1)));
        }
    }

    [Collection("Secrets")]
    public sealed class RoutesTests
    {
        private static readonly byte[] Rien = Array.Empty<byte>();

        private static ReponseAdmin Post(Banc b, string route, object corps, string? session = null, string? ip = null)
            => Appel(b, "POST", route, corps, session, ip);

        private static ReponseAdmin Appel(Banc b, string methode, string route, object? corps = null, string? session = null, string? ip = null)
            => b.Routes.Repondre(new DemandeAdmin(methode, route, "", "cle", null, corps == null ? "" : JsonSerializer.Serialize(corps), "127.0.0.1", session, ip), route);

        private static JsonElement J(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        [Fact]
        public void Le_parcours_complet_par_les_routes()
        {
            using var b = new Banc();
            Assert.Equal(200, Post(b, "/site/v1/inscription", new { login = "lina", motDePasse = "mot de passe sur", email = "lina@example.com", pseudo = "Lina" }, ip: b.Ip).Code);
            long id = b.Magasin.ParLogin("lina")!.Id;
            Assert.Equal(200, Post(b, "/site/v1/email/verifier", new { jeton = Banc.JetonDe(b.Email(id, TextesEmails.Verification)) }).Code);

            var r = Post(b, "/site/v1/connexion", new { identifiant = "lina@example.com", motDePasse = "mot de passe sur", appareil = "cookie-1", nomAppareil = "Chrome" }, ip: b.Ip);
            Assert.Equal("code-email", J(r).GetProperty("etat").GetString());
            r = Post(b, "/site/v1/connexion/code", new { defi = J(r).GetProperty("defi").GetString(), code = Banc.CodeDe(b.Email(id, TextesEmails.CodeConnexion)) });
            string jeton = J(r).GetProperty("jeton").GetString()!;

            Assert.Equal("Lina", J(Appel(b, "GET", "/site/v1/compte", session: jeton)).GetProperty("pseudo").GetString());
            Assert.Equal(1, J(Appel(b, "GET", "/site/v1/sessions", session: jeton)).GetProperty("sessions").GetArrayLength());
            Assert.Equal(1, J(Appel(b, "GET", "/site/v1/appareils", session: jeton)).GetProperty("appareils").GetArrayLength());
            Assert.Equal(1, J(Appel(b, "GET", "/site/v1/historique", session: jeton)).GetProperty("connexions").GetArrayLength());
            Assert.Equal(200, Post(b, "/site/v1/deconnexion", new { }, jeton).Code);
            Assert.Equal(401, Appel(b, "GET", "/site/v1/compte", session: jeton).Code);
        }

        [Fact]
        public void Sans_session_401_et_route_inconnue_404()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.Equal(401, Appel(b, "GET", "/site/v1/compte").Code);
            Assert.Equal(401, Appel(b, "GET", "/site/v1/compte", session: "faux").Code);
            string jeton = b.Entrer(id);
            Assert.Equal(404, Appel(b, "GET", "/site/v1/nimporte", session: jeton).Code);
        }

        [Fact]
        public void L_IP_vient_du_site_et_pas_de_la_connexion_locale()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Ips["90.84.0.1"] = new InfosIp { Pays = "France", Ville = "Paris", Operateur = "Orange" };
            b.Entrer(id, client: b.Pc("c", "90.84.0.1"));
            var r = Post(b, "/site/v1/connexion", new { identifiant = "lina", motDePasse = "mot de passe sur", appareil = "c" }, ip: "pas une ip");
            // Illisible : on retombe sur l'appelant, rien ne plante.
            Assert.Equal(200, r.Code);
            Assert.Equal("90.84.0.1", b.Magasin.Connexions(id, 5, true).Last().Ip);
        }

        [Theory]
        [InlineData("identifiants", 401)]
        [InlineData("attente", 429)]
        [InlineData("vpn", 403)]
        [InlineData("lien", 410)]
        [InlineData("login-pris", 409)]
        [InlineData("email", 400)]
        public void Chaque_motif_a_son_code(string motif, int code) => Assert.Equal(code, RoutesSite.CodeDe(motif));

        private static (ApiAdmin Api, string Cle) ApiAvec(Banc b)
        {
            const string cle = "cle-de-test";
            var comptes = new ComptesVrais(b);
            return (new ApiAdmin(() => cle, comptes, new Astresang.Tests.Admin.ActionsFausses(), () => b.Service), cle);
        }

        private sealed class ComptesVrais(Banc b) : IComptesAdmin
        {
            public bool A(long compte, string droit) => DroitsStaff.A(Role(compte), droit);
            public IReadOnlyList<string> Droits(long compte) => DroitsStaff.De(Role(compte));
            public string NomRole(long compte) => Roles.Nombre(Role(compte));
            public int Rang(long compte) => Role(compte);
            public bool PeutAgirSur(long acteur, long cible) => true;
            public bool SansValidation(long compte) => EstFondateur(compte);
            public bool Lies(long a, long b) => false;
            public long CompteDuPersonnage(long personnage) => 0;
            public long CompteDuLogin(string login) => 0;
            public long Resoudre(string? jeton) => b.Service.CompteDuPanel(jeton);
            public int Role(long compte) => b.Magasin.ParId(compte)?.Role ?? 0;
            public string Nom(long compte) => b.Magasin.ParId(compte)?.Pseudo ?? "";
            public bool EstFondateur(long compte) => false;
            public int MinutesInactivite => 30;
        }

        private static string PanelOuvert(Banc b, out long id)
        {
            long j = b.Actif("joueur", "joueur@example.com", "mot de passe joueur");
            b.Service.CreerCompteStaff(j, "admin", "mot de passe sur", "admin@example.com", "Admin", Roles.Administrador);
            id = b.Magasin.ParLogin("admin")!.Id;
            b.Service.VerifierEmail(Banc.JetonDe(b.Email(id, TextesEmails.Verification)));
            var (secret, _) = b.DeuxFa(id);
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("admin", "mot de passe sur", b.Pc(), Espace: EspaceSession.Panel)));
            return Banc.Json(b.Service.ValiderDefi(r.GetProperty("defi").GetString()!, b.CodeTotp(id, secret))).GetProperty("jeton").GetString()!;
        }

        [Fact]
        public async System.Threading.Tasks.Task L_API_du_staff_veut_la_session_du_panel_et_la_cle()
        {
            using var b = new Banc();
            var (api, cle) = ApiAvec(b);
            string jeton = PanelOuvert(b, out long admin);
            long joueur = b.Magasin.ParLogin("joueur")!.Id;

            // Sans clé, rien, même les routes du site.
            var sansCle = await api.RepondreAsync(new DemandeAdmin("POST", "/site/v1/inscription", "", null, null, "{}"));
            Assert.Equal(401, sansCle.Code);
            // La clé seule n'ouvre pas la fiche d'un compte.
            Assert.Equal(401, (await api.RepondreAsync(new DemandeAdmin("GET", $"/admin/v1/comptes/{joueur}", "", cle, null, ""))).Code);
            // Un jeton de joueur non plus.
            string jetonJoueur = b.Entrer(joueur, "joueur", "mot de passe joueur");
            Assert.Equal(401, (await api.RepondreAsync(new DemandeAdmin("GET", $"/admin/v1/comptes/{joueur}", "", cle, jetonJoueur, ""))).Code);

            var fiche = await api.RepondreAsync(new DemandeAdmin("GET", $"/admin/v1/comptes/{joueur}", "", cle, jeton, ""));
            Assert.Equal(200, fiche.Code);
            Assert.DoesNotContain("pbkdf2", fiche.Json);
            Assert.DoesNotContain("argon", fiche.Json, StringComparison.OrdinalIgnoreCase);

            var gel = await api.RepondreAsync(new DemandeAdmin("POST", $"/admin/v1/comptes/{joueur}/geler", "", cle, jeton, "{\"motif\":\"essai\"}"));
            Assert.Equal(200, gel.Code);
            Assert.False(b.Restrictions.Controler(joueur, ActionControlee.Parler).Permis);

            var emails = await api.RepondreAsync(new DemandeAdmin("GET", "/admin/v1/emails", "", cle, jeton, ""));
            Assert.Equal(200, emails.Code);
            Assert.Contains("joueur@example.com", emails.Json);

            var deconnexion = await api.RepondreAsync(new DemandeAdmin("DELETE", "/admin/v1/session", "", cle, jeton, ""));
            Assert.Equal(200, deconnexion.Code);
            Assert.Equal(401, (await api.RepondreAsync(new DemandeAdmin("GET", "/admin/v1/emails", "", cle, jeton, ""))).Code);
        }

        [Fact]
        public async System.Threading.Tasks.Task Sans_comptes_ouverts_les_routes_disent_503()
        {
            var api = new ApiAdmin(() => "c", new Astresang.Tests.Admin.ComptesFaux(), new Astresang.Tests.Admin.ActionsFausses());
            Assert.Equal(503, (await api.RepondreAsync(new DemandeAdmin("POST", "/site/v1/connexion", "", "c", null, "{}"))).Code);
            Assert.Equal(503, (await api.RepondreAsync(new DemandeAdmin("POST", "/admin/v1/session", "", "c", null, "{}"))).Code);
        }
    }

    public sealed class ReglagesTests
    {
        [Fact]
        public void Les_chiffres_de_depart_existent_et_sont_ceux_du_bilan_MA32()
        {
            var attendus = new Dictionary<string, string>
            {
                [ReglagesComptes.CodeMinutes] = "15",
                [ReglagesComptes.CodeEssais] = "3",
                [ReglagesComptes.DelaiSensibleHeures] = "24",
                [ReglagesComptes.GelMinutes] = "60",
                [ReglagesComptes.GrosTransfertKamas] = "5000000",
                [ReglagesComptes.GrosTransfertPourcent] = "25",
                [ReglagesComptes.SeuilOrange] = "30",
                [ReglagesComptes.SeuilRouge] = "60",
                [ReglagesComptes.PointsDeuxiemeCompte] = "30",
            };
            var declares = new ReglagesComptes().Declarer().ToDictionary(r => r.Cle, r => r.Defaut);
            foreach (var (cle, valeur) in attendus) Assert.Equal(valeur, declares[cle]);
        }

        [Fact]
        public void Couper_une_protection_est_dangereux_en_production()
        {
            var declares = new ReglagesComptes().Declarer().ToDictionary(r => r.Cle);
            Assert.True(declares[ReglagesComptes.CodeEmailActif].EstDangereux("false"));
            Assert.True(declares[ReglagesComptes.DeuxFaStaff].EstDangereux("false"));
            Assert.True(declares[ReglagesComptes.CaptchaActif].EstDangereux("false"));
        }

        // ─── Ce que le site lit sans session (DP-14) ─────────────────────────────────────

        [Fact]
        public void Le_site_lit_ses_interrupteurs_sans_session()
        {
            using var b = new Banc();
            b.Regles = b.Regles with { Inscriptions = "fermees", ModulesCoupes = new[] { "aide", "registre" } };
            var r = b.Routes.Repondre(new DemandeAdmin("GET", "/site/v1/public", "", "cle", null, ""), "/site/v1/public");
            Assert.Equal(200, r.Code);
            string json = r.Json;
            Assert.Contains("\"inscriptions\":\"fermees\"", json);
            Assert.Contains("\"modulesCoupes\":[\"aide\",\"registre\"]", json);
            Assert.Contains("\"discord\":\"\"", json); // pas d'invitation : le site cache le lien
        }

        [Fact]
        public void Le_site_lit_l_invitation_du_Discord_D1b311()
        {
            using var b = new Banc();
            b.Regles = b.Regles with { LienDiscord = "https://discord.gg/essai" };
            var r = b.Routes.Repondre(new DemandeAdmin("GET", "/site/v1/public", "", "cle", null, ""), "/site/v1/public");
            Assert.Contains("\"discord\":\"https://discord.gg/essai\"", r.Json);
        }
    }
}
