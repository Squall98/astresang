using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Launcher.Network;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.JournalDesActions;
using Astresang.Server.Admin.OuvertureDuServeur;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Admin.StaffDuJeu;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Briques;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Securite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// Lot R01 (étape D1b-130), la connexion : qui rate exprès le mot de passe d'un autre ne l'enferme plus dehors,
    /// et personne n'y gagne un essai de plus (INV-270).
    /// </summary>
    [Collection("Secrets")]
    public sealed class ConnexionAuPosteTests : IDisposable
    {
        private const string Bon = "mot de passe sur";
        private const string Attaquant = "198.51.100.66";
        private readonly Banc _b = new();

        public void Dispose() => _b.Dispose();

        private ResultatGeste Essai(string identifiant, string mdp, ClientCompte client, string espace = EspaceSession.Launcher)
            => _b.Service.Connecter(new DemandeConnexion(identifiant, mdp, client, Espace: espace));

        /// <summary>Cinq échecs, de cinq adresses : seul le compteur du compte se remplit.</summary>
        private void EchecsVolontaires(string identifiant = "lina")
        {
            for (int i = 0; i < 5; i++)
                Assert.Equal("identifiants", Essai(identifiant, "faux", _b.Pc("pc-attaquant", $"198.51.100.{10 + i}")).Motif);
        }

        [Fact]
        public void Le_joueur_a_son_poste_entre_malgre_des_echecs_volontaires()
        {
            long id = _b.Actif();
            _b.Entrer(id);
            EchecsVolontaires();

            Assert.Equal("attente", Essai("lina", Bon, _b.Pc("pc-attaquant", Attaquant)).Motif);
            var r = Essai("lina", Bon, _b.Pc());
            Assert.True(r.Ok, r.Motif);
            Assert.Equal("ok", Banc.Json(r).GetProperty("etat").GetString());
        }

        [Fact]
        public void Son_entree_ne_rouvre_rien_a_qui_devine()
        {
            long id = _b.Actif();
            _b.Entrer(id);
            EchecsVolontaires();
            Assert.True(Essai("lina", Bon, _b.Pc()).Ok);

            Assert.Equal("attente", Essai("lina", "encore faux", _b.Pc("pc-attaquant", Attaquant)).Motif);
        }

        [Fact]
        public void Son_poste_a_le_meme_seuil_de_cinq_essais()
        {
            long id = _b.Actif();
            _b.Entrer(id);
            for (int i = 0; i < 5; i++) Assert.Equal("identifiants", Essai("lina", "faux", _b.Pc()).Motif);
            Assert.Equal("attente", Essai("lina", Bon, _b.Pc()).Motif);
        }

        [Fact]
        public void Le_PC_seul_ou_l_adresse_seule_ne_suffisent_pas()
        {
            long id = _b.Actif();
            _b.Entrer(id);
            EchecsVolontaires();

            Assert.Equal("attente", Essai("lina", Bon, _b.Pc("pc-1", "198.51.100.77")).Motif);
            Assert.Equal("attente", Essai("lina", Bon, _b.Pc("pc-inconnu")).Motif);
            Assert.Equal("attente", Essai("lina", Bon, _b.Pc("")).Motif);
        }

        [Fact]
        public void Le_poste_d_un_joueur_ne_vaut_pas_pour_le_compte_d_un_autre()
        {
            long lina = _b.Actif();
            _b.Entrer(lina);
            _b.Actif("marc", "marc@example.com");
            EchecsVolontaires("marc");

            Assert.Equal("attente", Essai("marc", Bon, _b.Pc()).Motif);
        }

        [Fact]
        public void Le_staff_et_le_panel_gardent_le_compteur_commun()
        {
            long id = _b.Actif();
            _b.Entrer(id);
            EchecsVolontaires();
            Assert.Equal("attente", Essai("lina", Bon, _b.Pc(), EspaceSession.Panel).Motif);

            _b.Magasin.Mettre(id, ("Role", Roles.Moderador));
            Assert.Equal("attente", Essai("lina", Bon, _b.Pc()).Motif);
        }

        [Fact]
        public void Les_variantes_d_une_adresse_partagent_leurs_cinq_essais()
        {
            _b.Actif("jean", "jean@example.com");
            for (int i = 0; i < 5; i++)
                Assert.Equal("identifiants", Essai($"jean+{i}@example.com", "faux", _b.Pc("x", $"198.51.100.{30 + i}")).Motif);
            Assert.Equal("attente", Essai("jean+9@example.com", "faux", _b.Pc("x", "198.51.100.40")).Motif);
        }

        [Fact]
        public void L_ancien_lien_compte_aussi_les_variantes_ensemble()
        {
            _b.Actif("jean", "jean.paul@gmail.com");
            string vu = _b.Service.IdentifiantDesEssais(" Jean.Paul+1@gmail.com ");
            Assert.Equal("jeanpaul@gmail.com", vu);
            Assert.Equal("jean", _b.Service.LoginDeLAdresse(vu)); // il entre toujours
            Assert.Equal("inconnu@example.com", _b.Service.IdentifiantDesEssais("inconnu+7@example.com"));

            _b.CompteDAvant("vieux+nom@example.com", "ancien mot de passe");
            Assert.Equal("vieux+nom@example.com", _b.Service.IdentifiantDesEssais("vieux+nom@example.com"));
            Assert.Equal("lina", _b.Service.IdentifiantDesEssais("Lina"));
        }

        [Fact]
        public void Un_compte_inconnu_est_freine_pareil()
        {
            EchecsVolontaires("personne");
            Assert.Equal("attente", Essai("personne", Bon, _b.Pc()).Motif);
        }

        [Fact]
        public void L_adresse_qui_martele_reste_bloquee_meme_a_son_poste()
        {
            long id = _b.Actif();
            _b.Entrer(id);
            for (int i = 0; i < 5; i++) Essai("compte" + i, "faux", _b.Pc("autre"));
            Assert.Equal("attente", Essai("lina", Bon, _b.Pc()).Motif);
        }

        [Fact]
        public void Une_ip_bloquee_est_refusee_avant_de_lire_le_compte()
        {
            _b.Actif();
            for (int i = 0; i < LoginThrottle.MaxAttempts; i++)
                Assert.Equal("identifiants", Essai("adresse" + i, "faux", _b.Pc()).Motif);
            using (var c = new SqliteConnection(_b.Magasin.Conexion))
            {
                c.Open();
                using var sql = c.CreateCommand();
                sql.CommandText = "ALTER TABLE Accounts RENAME TO ComptesHorsService;";
                sql.ExecuteNonQuery();
            }
            Assert.Equal("attente", Essai("lina@example.com", Bon, _b.Pc()).Motif);
        }

        [Fact]
        public void Les_lettres_cyrilliques_se_signalent_sans_fusionner_les_adresses()
        {
            var n = new NormalisationEmail();
            string vrai = n.Analyser("paco@example.com").Canonique!;
            string faux = n.Analyser("расо@example.com").Canonique!;

            Assert.NotEqual(vrai, faux);
            Assert.Equal(n.CleRessemblance(vrai), n.CleRessemblance(faux));
        }

        [Fact]
        public void Le_pseudo_refuse_l_est_a_l_inscription()
        {
            _b.Service.RefusDuPseudo = (pseudo, _) => pseudo == "Admin" ? "refusé" : null;
            Assert.Equal("pseudo-interdit", _b.Service.Inscrire("lina", Bon, "lina@example.com", "Admin", "", _b.Pc()).Motif);
            Assert.Null(_b.Magasin.ParLogin("lina"));
            Assert.True(_b.Service.Inscrire("lina", Bon, "lina@example.com", "Lina", "", _b.Pc()).Ok);
        }

        [Fact]
        public void Le_message_de_gel_suit_la_langue_du_launcher()
        {
            long id = _b.Actif();
            var gel = _b.Restrictions.Poser(id, GenreRestriction.CompteGele, null, "triche", "staff");

            string fr = _b.Service.ControlerEntree(id, _b.Ip).MessageGel;
            string en = _b.Service.ControlerEntree(id, _b.Ip, langue: "en").MessageGel;
            Assert.Equal(Restrictions.Texte(gel, "en", _b.Maintenant), en);
            Assert.NotEqual(fr, en);
        }

        [Fact]
        public void Lever_l_attente_de_l_IA_laisse_le_muet_en_cours()
        {
            long id = _b.Actif();
            _b.Restrictions.Poser(id, GenreRestriction.Muet, TimeSpan.FromMinutes(5), "flood", "antiflood");
            _b.Restrictions.Poser(id, GenreRestriction.Muet, null, "attente", "mjia:7");

            var v = _b.Restrictions.Controler(id, ActionControlee.Parler);
            Assert.Null(v.Cause!.Fin); // celle qui tient le plus longtemps
            Assert.Equal(1, _b.Restrictions.Lever(id, GenreRestriction.Muet, "staff", "mjia:7"));
            Assert.Equal("antiflood", Assert.Single(_b.Restrictions.Actives(id)).Source);
            Assert.False(_b.Restrictions.Controler(id, ActionControlee.Parler).Permis);
        }

        [Fact]
        public void Un_muet_pendant_l_attente_ne_se_fond_pas_dedans()
        {
            long id = _b.Actif();
            _b.Restrictions.Poser(id, GenreRestriction.Muet, null, "attente", "mjia:8");
            _b.Restrictions.Poser(id, GenreRestriction.Muet, TimeSpan.FromMinutes(5), "flood", "antiflood");
            _b.Restrictions.Poser(id, GenreRestriction.Muet, TimeSpan.FromMinutes(9), "sanction", "sanction:3");
            Assert.Equal(2, _b.Restrictions.Actives(id).Count); // deux muets du staff se prolongent comme avant, l'attente reste à part

            // Lever une sanction ne touche pas à l'attente de l'IA.
            Assert.Equal(1, _b.Restrictions.Lever(id, GenreRestriction.Muet, "staff", saufIA: true));
            Assert.Equal("mjia:8", Assert.Single(_b.Restrictions.Actives(id)).Source);
            Assert.Equal(1, _b.Restrictions.Lever(id, GenreRestriction.Muet, "staff")); // « tout lever » lève toujours tout
        }

        [Theory]
        [InlineData("ferme")]
        [InlineData("liste-blanche")]
        [InlineData("plein")]
        [InlineData("maintenance")]
        [InlineData("file-attente")]
        public void La_porte_fermee_n_est_pas_une_demande_mal_faite(string motif) => Assert.Equal(403, RoutesSite.CodeDe(motif));

        [Fact]
        public void Un_banni_efface_garde_de_quoi_tenir_son_bannissement()
        {
            long id = _b.Actif();
            _b.Entrer(id);
            var bans = new MagasinBannissements(_b.Magasin.Conexion);
            using (var c = new SqliteConnection(_b.Magasin.Conexion))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = @"INSERT INTO Bannissements (Genre, Cible, Compte, Debut, Motif)
                                  VALUES ('compte', $cible, $id, $debut, 'triche');";
                q.Parameters.AddWithValue("$cible", id.ToString());
                q.Parameters.AddWithValue("$id", id);
                q.Parameters.AddWithValue("$debut", Restrictions.Date(_b.Maintenant));
                q.ExecuteNonQuery();
            }
            var alertes = new List<string>();
            var fiches = new FichesComptes(new MagasinFiches(_b.Magasin.Conexion), _b.Magasin, _b.Restrictions, new SansPersonnages(),
                new BoiteDeTest(_b.Magasin, () => _b.Maintenant), () => _b.Maintenant, alerteStaff: alertes.Add, bannissements: () => bans);

            Assert.True(fiches.DemanderSuppression(id, "ticket", "staff").Ok);
            _b.Maintenant = _b.Maintenant.AddDays(31);
            Assert.Equal(1, fiches.Purger());
            Assert.Contains(alertes, a => a.Contains("de quoi tenir le bannissement"));
            Assert.NotEmpty(_b.Magasin.Appareils(id));
        }

        private sealed class SansPersonnages : IPersonnagesComptes
        {
            public IReadOnlyList<PersonnageVu> De(long compte) => Array.Empty<PersonnageVu>();
            public IReadOnlyList<long> ComptesDuNom(string nom) => Array.Empty<long>();
            public bool Supprimer(long personnage, long compte) => true;
        }
    }

    /// <summary>Lot R01, les noms et les pseudos (INV-174, INV-376) : le staff reste protégé, un prénom ordinaire passe.</summary>
    public sealed class NomsOrdinairesTests
    {
        private static ListesNoms Listes(bool avecInnocents = true) => new(
            NomsInterdits.LireMots(ReglagesStaffEnJeu.InterditsDeDepart),
            Array.Empty<PasseDroitNom>(),
            Astresang.Server.Admin.ChatDuJeu.ReglagesChat.Liste(Astresang.Server.Admin.ChatDuJeu.ReglagesChat.MotsDeDepart),
            new List<(string, long)> { ("Gardienne", 1) },
            Innocents: avecInnocents ? NomsInterdits.LireInnocents(Paths.Resolve(Path.Combine("comptes", "noms-innocents.txt"))) : null);

        [Theory]
        [InlineData("Veronique")]
        [InlineData("Monique")]
        [InlineData("Dominique")]
        [InlineData("Jean-Dominique")]
        [InlineData("Unique")]
        [InlineData("Volcanique")]
        [InlineData("Dispute")]
        [InlineData("Salopette")]
        public void Un_nom_ordinaire_passe(string nom)
        {
            Assert.NotNull(NomsInterdits.Juger(nom, "joueur", 9, Listes(avecInnocents: false))); // le défaut reproduit
            Assert.Null(NomsInterdits.Juger(nom, "joueur", 9, Listes()));
        }

        [Theory]
        [InlineData("Nique")]
        [InlineData("Niquedominique")]
        [InlineData("Nique-Dominique")]
        [InlineData("Ni-Que-Monique")]
        [InlineData("Connard-Veronique")]
        [InlineData("Admin-Dominique")]
        [InlineData("Modo-Monique")]
        [InlineData("Salope")]
        [InlineData("M0d0")]
        [InlineData("Аdmin")]
        [InlineData("Gardiene")]
        public void Aucune_protection_ne_tombe(string nom) => Assert.NotNull(NomsInterdits.Juger(nom, "joueur", 9, Listes()));

        [Theory]
        [InlineData("Lina")]
        [InlineData("lina_75")]
        [InlineData("Le Petit Prince")]
        [InlineData("Dominique75")]
        [InlineData("essai-recolte-4f2a")]
        [InlineData("Novice3")]
        public void Un_pseudo_ordinaire_passe(string pseudo)
            => Assert.Null(NomsInterdits.RefusPseudo(pseudo, "joueur", Listes(), Array.Empty<PseudoReserve>()));

        [Theory]
        [InlineData("Admin")]
        [InlineData("Le Modo")]
        [InlineData("MJ Bob")]
        [InlineData("Аdmin 2")]
        [InlineData("Connard")]
        [InlineData("Reserve")]
        public void Un_pseudo_de_staff_reserve_ou_injurieux_est_refuse(string pseudo)
            => Assert.NotNull(NomsInterdits.RefusPseudo(pseudo, "joueur", Listes(), new[] { new PseudoReserve("Reserve", "autre") }));

        [Fact]
        public void Un_nom_reserve_reste_a_qui_il_est_reserve()
            => Assert.Null(NomsInterdits.RefusPseudo("Reserve", "autre", Listes(), new[] { new PseudoReserve("Reserve", "autre") }));
    }

    /// <summary>Lot R01, les kamas sans provenance (INV-058).</summary>
    public sealed class KamasSansProvenanceTests : IDisposable
    {
        private const long A = 11, B = 12, Seuil = 5_000_000;
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "r01-kamas-" + Guid.NewGuid().ToString("N"));
        private readonly string _monde;
        private readonly MagasinActions _frise;
        private KamasSansProvenance _releves;

        public KamasSansProvenanceTests()
        {
            Directory.CreateDirectory(_dossier);
            _monde = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            Sql(@"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER NOT NULL);
                  CREATE TABLE BanqueKamas (Compte INTEGER PRIMARY KEY, Kamas INTEGER NOT NULL);
                  INSERT INTO Characters VALUES (1, 11, 20000000), (2, 12, 0);");
            _frise = new MagasinActions(Path.Combine(_dossier, "journaux.db"));
            _releves = new KamasSansProvenance(_monde, _frise.Connexion);
            _releves.Commencer();
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private void Sql(string sql)
        {
            using var c = new SqliteConnection(_monde);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.ExecuteNonQuery();
        }

        private void Transfert(long de, long vers, long kamas, string genre = GenresAction.Echange, string details = "{}")
            => _frise.Ajouter(new LigneAction(0, DateTime.UtcNow, genre, de, 0, "", "", vers, 0, "", "", 0, 0, 0, null, kamas, details));

        private List<EcartKamas> Relever() => _releves.Relever(Seuil);

        [Fact]
        public void Une_copie_est_signalee_une_fois()
        {
            Sql("UPDATE Characters SET Kamas = Kamas + 8000000 WHERE AccountId = 12;");
            Assert.Empty(Relever());
            Assert.Equal(new EcartKamas(B, 8_000_000), Assert.Single(Relever()));
            Assert.Empty(Relever());
        }

        [Fact]
        public void Un_echange_de_kamas_ne_signale_personne()
        {
            Sql("UPDATE Characters SET Kamas = Kamas - 9000000 WHERE AccountId = 11; UPDATE Characters SET Kamas = Kamas + 9000000 WHERE AccountId = 12;");
            Transfert(A, B, 9_000_000);
            Assert.Empty(Relever());
            Assert.Empty(Relever());
        }

        [Fact]
        public void Une_vente_hdv_est_rapprochee_avant_l_ecriture_de_la_frise()
        {
            Sql(@"CREATE TABLE hdv_ventes (Id INTEGER PRIMARY KEY, Acheteur INTEGER, Vendeur INTEGER, Prix INTEGER);
                  BEGIN;
                  UPDATE Characters SET Kamas = Kamas - 9000000 WHERE AccountId = 11;
                  INSERT INTO BanqueKamas VALUES (12, 9000000);
                  INSERT INTO hdv_ventes VALUES (1, 11, 12, 9000000);
                  COMMIT;");
            Assert.Empty(Relever());
            Assert.Empty(Relever());
            Transfert(A, B, 9_000_000, GenresAction.Hdv, """{"venteHdv":1}""");
            Assert.Empty(Relever());
            Assert.Empty(Relever());
        }

        [Fact]
        public void Les_releves_ont_une_cadence_quand_le_balayage_des_doublons_est_coupe()
        {
            var reglages = new ReglagesJournalActions().Declarer().ToList();
            Assert.Contains(reglages, r => r.Cle == "securite.kamas_releve_minutes");
            var (kamas, doublons) = ModuleJournalActions.Cadences(new ReglesJournalActions
            {
                DoublonsMinutes = 0,
                KamasReleveMinutes = 7,
            });
            Assert.Equal(TimeSpan.FromMinutes(7), kamas);
            Assert.Null(doublons);
        }

        [Fact]
        public void La_banque_ne_compte_pas_comme_un_gain()
        {
            Sql("UPDATE Characters SET Kamas = Kamas - 7000000 WHERE AccountId = 11; INSERT INTO BanqueKamas VALUES (11, 7000000);");
            Transfert(A, A, 7_000_000, GenresAction.Banque);
            Assert.Empty(Relever());
            Assert.Empty(Relever());
        }

        [Fact]
        public void Une_sauvegarde_en_retard_s_annule_d_elle_meme()
        {
            Transfert(A, B, 9_000_000);
            Sql("UPDATE Characters SET Kamas = Kamas + 9000000 WHERE AccountId = 12;");
            Assert.Empty(Relever()); // celui qui donne n'est pas encore écrit
            Sql("UPDATE Characters SET Kamas = Kamas - 9000000 WHERE AccountId = 11;");
            Assert.Empty(Relever());
            Assert.Empty(Relever());
        }

        [Fact]
        public void Donner_sans_perdre_est_signale_chez_qui_donne()
        {
            Transfert(A, B, 9_000_000);
            Sql("UPDATE Characters SET Kamas = Kamas + 9000000 WHERE AccountId = 12;");
            Assert.Empty(Relever());
            Assert.Equal(new EcartKamas(A, 9_000_000), Assert.Single(Relever()));
        }

        [Fact]
        public void Depenser_aussitot_n_efface_pas_la_copie()
        {
            Sql("UPDATE Characters SET Kamas = Kamas + 8000000 WHERE AccountId = 12;");
            Assert.Empty(Relever());
            Sql("UPDATE Characters SET Kamas = 0 WHERE AccountId = 12;");
            Assert.Equal(B, Assert.Single(Relever()).Compte);
        }

        [Fact]
        public void Un_redemarrage_ne_repart_pas_de_zero()
        {
            Sql("UPDATE Characters SET Kamas = Kamas + 8000000 WHERE AccountId = 12;");
            Assert.Empty(Relever());
            _releves = new KamasSansProvenance(_monde, _frise.Connexion);
            _releves.Commencer();
            Assert.Equal(B, Assert.Single(Relever()).Compte);
        }

        [Fact]
        public void Un_petit_gain_de_jeu_ne_derange_personne()
        {
            Sql("UPDATE Characters SET Kamas = Kamas + 250000 WHERE AccountId = 12;");
            Assert.Empty(Relever());
            Assert.Empty(Relever());
        }
    }

    /// <summary>Lot R01, le second monde par le terminal TLS (INV-052) et la version des rapports (INV-149).</summary>
    public sealed class LiaisonsR01Tests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Le_monde_de_test_passe_par_le_relais_seulement_allume(bool allume)
        {
            using var service = new TcpListener(IPAddress.Loopback, 0);
            service.Start();
            var certificat = CertificatServeur.DepuisCle(CertificatServeur.NouvelleCle());
            var terminal = new TerminalTls(IPAddress.Loopback, 0, certificat,
                new Dictionary<string, int> { [LienTls.JeuTest] = ((IPEndPoint)service.LocalEndpoint).Port }, _ => allume);
            terminal.Lancer();
            try
            {
                using var delai = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, terminal.Port, delai.Token);
                using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsClientAsync(
                    RemoteRelay.Options("127.0.0.1", LienTls.JeuTest, new[] { LienTls.EmpreinteDe(certificat) }), delai.Token);

                var tampon = new byte[16];
                if (allume)
                {
                    await tls.WriteAsync(Encoding.UTF8.GetBytes("bonjour"), delai.Token);
                    using var arrive = await service.AcceptTcpClientAsync(delai.Token);
                    int n = await arrive.GetStream().ReadAsync(tampon, delai.Token);
                    Assert.Equal("bonjour", Encoding.UTF8.GetString(tampon, 0, n));
                }
                else
                {
                    int lus;
                    try { lus = await tls.ReadAsync(tampon, delai.Token); }
                    catch (IOException) { lus = 0; }
                    Assert.Equal(0, lus);
                    Assert.False(service.Pending());
                }
            }
            finally { terminal.Fermer(); }
        }

        [Fact]
        public void Le_terminal_connait_le_service_que_le_relais_demande()
        {
            Assert.True(TerminalTls.ServicesDeCetteCopie().ContainsKey(LienTls.JeuTest));
            Assert.Equal("jeu-test/1", LienTls.JeuTest);
        }

        [Fact]
        public void La_version_en_place_est_lue_et_seulement_si_elle_en_a_la_forme()
        {
            string f = Path.Combine(Path.GetTempPath(), $"r01-version-{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(f, "{\"en_place\":\"V270\"}");
                Assert.Equal("V270", VersionDuProjet.Lire(f));
                File.WriteAllText(f, "{\"en_place\":\"n'importe quoi\"}");
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(1));
                Assert.Equal("", VersionDuProjet.Lire(f));
            }
            finally { File.Delete(f); }
        }

        [Fact]
        public void La_phrase_de_version_est_dans_les_trois_langues()
        {
            string fr = TextesConnexion.Get("fr", VersionLanceur.ClePhrase);
            Assert.NotEqual(VersionLanceur.ClePhrase, fr);
            Assert.NotEqual(fr, TextesConnexion.Get("es", VersionLanceur.ClePhrase));
            Assert.NotEqual(fr, TextesConnexion.Get("en", VersionLanceur.ClePhrase));
        }
    }
}
