using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Server.Admin.Entree;
using Astresang.Server.Admin.OuvertureDuServeur;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>L'entrée en jeu (DP-32) : « Dernière connexion : …, ville » et la visite précédente du compte.</summary>
    public class AccueilTests
    {
        private static readonly TimeSpan Ete = TimeSpan.FromHours(2);
        private static readonly TimeSpan Hiver = TimeSpan.FromHours(1);

        [Fact]
        public void Hier_avec_la_ville_comme_dans_le_cahier()
        {
            var maintenant = new DateTimeOffset(2026, 11, 8, 10, 0, 0, Hiver);
            var quand = new DateTimeOffset(2026, 11, 7, 21, 4, 0, Hiver);
            Assert.Equal("Dernière connexion : hier à 21 h 04, Lyon.", Accueil.TexteDerniereConnexion(quand, "Lyon", maintenant));
        }

        [Fact]
        public void Aujourd_hui_sans_ville_connue()
        {
            var maintenant = new DateTimeOffset(2026, 11, 8, 10, 0, 0, Hiver);
            Assert.Equal("Dernière connexion : aujourd'hui à 8 h 30.",
                Accueil.TexteDerniereConnexion(new DateTimeOffset(2026, 11, 8, 8, 30, 0, Hiver), null, maintenant));
            Assert.Equal("Dernière connexion : aujourd'hui à 8 h 30.",
                Accueil.TexteDerniereConnexion(new DateTimeOffset(2026, 11, 8, 8, 30, 0, Hiver), "  ", maintenant));
        }

        [Fact]
        public void Plus_loin_la_date_et_l_annee_si_elle_change()
        {
            var maintenant = new DateTimeOffset(2026, 11, 8, 10, 0, 0, Hiver);
            Assert.Equal("Dernière connexion : le 02/11 à 14 h 00, Paris.",
                Accueil.TexteDerniereConnexion(new DateTimeOffset(2026, 11, 2, 14, 0, 0, Hiver), "Paris", maintenant));
            Assert.Equal("Dernière connexion : le 30/12/2025 à 9 h 05.",
                Accueil.TexteDerniereConnexion(new DateTimeOffset(2025, 12, 30, 9, 5, 0, Hiver), "", maintenant));
        }

        [Fact]
        public void L_heure_est_celle_de_Paris_meme_ecrite_en_UTC()
        {
            var maintenant = new DateTimeOffset(2026, 7, 8, 12, 0, 0, Ete);
            // 19:04 UTC en été = 21 h 04 à Paris.
            Assert.Equal("Dernière connexion : hier à 21 h 04, Lyon.",
                Accueil.TexteDerniereConnexion(new DateTimeOffset(2026, 7, 7, 19, 4, 0, TimeSpan.Zero), "Lyon", maintenant));
        }

        [Fact]
        public void La_visite_precedente_est_celle_du_compte_tous_personnages_confondus()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"dp32-{Guid.NewGuid():N}.db");
            string chaine = $"Data Source={fichier};Pooling=False";
            try
            {
                using (var c = new SqliteConnection(chaine))
                {
                    c.Open();
                    using var q = c.CreateCommand();
                    q.CommandText = "CREATE TABLE Characters (Id INTEGER, AccountId INTEGER, LastConnection TEXT, LastIp TEXT);" +
                                    "INSERT INTO Characters VALUES (1, 7, '2026-11-05T10:00:00.000+01:00', '1.1.1.1');" +
                                    "INSERT INTO Characters VALUES (2, 7, '2026-11-07T21:04:00.000+01:00', '90.84.0.1');" +
                                    "INSERT INTO Characters VALUES (3, 8, '2026-11-08T09:00:00.000+01:00', '2.2.2.2');" +
                                    "INSERT INTO Characters VALUES (4, 7, '', '3.3.3.3');";
                    q.ExecuteNonQuery();
                }
                var v = Accueil.VisitePrecedente(7, chaine);
                Assert.NotNull(v);
                Assert.Equal("90.84.0.1", v!.Ip);
                Assert.Equal(new DateTimeOffset(2026, 11, 7, 21, 4, 0, Hiver), v.When);
                Assert.Null(Accueil.VisitePrecedente(99, chaine));
                Assert.Null(Accueil.VisitePrecedente(0, chaine));

                // Une nouvelle entrée doit voir la dernière visite, même après une reconnexion immédiate.
                var maintenant = DateTimeOffset.Now;
                Assert.Equal("90.84.0.1", Accueil.VisitePrecedente(7, chaine)!.Ip);
                using (var c = new SqliteConnection(chaine))
                {
                    c.Open();
                    using var q = c.CreateCommand();
                    q.CommandText = "UPDATE Characters SET LastConnection = $n, LastIp = '127.0.0.1' WHERE Id = 2;";
                    q.Parameters.AddWithValue("$n", maintenant.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"));
                    q.ExecuteNonQuery();
                }
                Assert.Equal("127.0.0.1", Accueil.VisitePrecedente(7, chaine)!.Ip);
            }
            finally
            {
                try { File.Delete(fichier); } catch (IOException) { }
            }
        }

        [Fact]
        public void Les_reglages_de_l_accueil_sont_declares_et_le_message_se_change()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal(ReglagesEntree.MessageDeDepart, s.Valeur(ReglagesEntree.Message));
            Assert.Equal("true", s.Valeur(ReglagesEntree.DerniereConnexion));
            Assert.True(s.Changer(ReglagesEntree.Message, "  Bonne soirée ! Événement ×2 ce week-end.  ", "essai").Ok);
            Assert.Equal("Bonne soirée ! Événement ×2 ce week-end.", s.Valeur(ReglagesEntree.Message));
            Assert.False(s.Changer(ReglagesEntree.Message, new string('a', ReglagesEntree.TopeMessage + 1), "essai").Ok);
            Assert.Equal("true", s.Valeur(ReglagesOuverture.FileAttente));
            Assert.Equal("3", s.Valeur(ReglagesOuverture.FileGarde));
        }
    }

    /// <summary>La file d'attente (DP-32) : premier arrivé, premier servi, places gardées un moment.</summary>
    public class FileAttenteTests
    {
        private static readonly DateTime T0 = new(2026, 11, 8, 9, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Avec_un_plafond_de_1_le_suivant_attend_et_lit_sa_place()
        {
            var file = new FileAttente();
            var enJeu = new HashSet<long> { 1 };
            var b = file.Passer(2, enJeu, 1, T0);
            var c = file.Passer(3, enJeu, 1, T0.AddSeconds(5));
            Assert.Equal(FileAttente.MotifFile, b!.Motif);
            Assert.Contains("Vous êtes 1/1 dans la file d'attente", b.Message);
            Assert.Contains("Vous êtes 2/2 dans la file d'attente", c!.Message);
            Assert.Contains("complet (1 joueur)", c.Message);
            Assert.Contains("complet (3 joueurs)", FileAttente.Texte(1, 1, 3, 3));
            Assert.Equal(new long[] { 2, 3 }, file.Etat(enJeu, T0.AddSeconds(6)).File);
        }

        [Fact]
        public void La_place_libre_va_au_premier_pas_a_celui_qui_redemande_le_plus_vite()
        {
            var file = new FileAttente();
            var enJeu = new HashSet<long> { 1 };
            file.Passer(2, enJeu, 1, T0);
            file.Passer(3, enJeu, 1, T0.AddSeconds(1));
            enJeu.Clear(); // le joueur 1 sort
            Assert.Equal(FileAttente.MotifFile, file.Passer(3, enJeu, 1, T0.AddSeconds(30))!.Motif);
            Assert.Null(file.Passer(2, enJeu, 1, T0.AddSeconds(40)));
            // Sa place est réservée : le launcher redemande au lancement, il passe encore.
            Assert.Null(file.Passer(2, enJeu, 1, T0.AddSeconds(45)));
            // Et le 3 est maintenant premier, mais la place est prise par la réservation du 2.
            Assert.Contains("Vous êtes 1/1", file.Passer(3, enJeu, 1, T0.AddSeconds(50))!.Message);
            enJeu.Add(2); // le 2 est en jeu : la réservation tombe, la place reste prise
            Assert.Equal(0, file.Etat(enJeu, T0.AddSeconds(51)).Reservees);
            Assert.NotNull(file.Passer(3, enJeu, 1, T0.AddSeconds(55)));
        }

        [Fact]
        public void Qui_ne_redemande_plus_perd_sa_place()
        {
            var file = new FileAttente { Garde = TimeSpan.FromMinutes(3) };
            var enJeu = new HashSet<long> { 1 };
            file.Passer(2, enJeu, 1, T0);
            file.Passer(3, enJeu, 1, T0.AddMinutes(1));
            file.Passer(3, enJeu, 1, T0.AddMinutes(3.5)); // le 2 n'a rien redemandé depuis 3 min 30
            Assert.Equal(new long[] { 3 }, file.Etat(enJeu, T0.AddMinutes(3.6)).File);
            enJeu.Clear();
            Assert.Null(file.Passer(3, enJeu, 1, T0.AddMinutes(4)));
        }

        [Fact]
        public void Une_reservation_non_utilisee_se_libere_apres_la_garde()
        {
            var file = new FileAttente { Garde = TimeSpan.FromMinutes(3) };
            var enJeu = new HashSet<long>();
            Assert.Null(file.Passer(2, enJeu, 1, T0));
            Assert.NotNull(file.Passer(3, enJeu, 1, T0.AddMinutes(1)));
            Assert.Null(file.Passer(3, enJeu, 1, T0.AddMinutes(4)));
        }

        [Fact]
        public void Celui_qui_est_deja_en_jeu_revient_sans_attendre()
        {
            var file = new FileAttente();
            var enJeu = new HashSet<long> { 1, 2 };
            file.Passer(3, enJeu, 2, T0);
            Assert.Null(file.Passer(2, enJeu, 2, T0.AddSeconds(1)));
        }

        [Fact]
        public void Deux_places_libres_passent_les_deux_premiers()
        {
            var file = new FileAttente();
            var enJeu = new HashSet<long> { 1, 2 };
            file.Passer(3, enJeu, 2, T0);
            file.Passer(4, enJeu, 2, T0);
            file.Passer(5, enJeu, 2, T0);
            enJeu.Clear();
            Assert.Null(file.Passer(4, enJeu, 2, T0.AddSeconds(10)));
            Assert.Null(file.Passer(3, enJeu, 2, T0.AddSeconds(10)));
            Assert.Contains("Vous êtes 1/1", file.Passer(5, enJeu, 2, T0.AddSeconds(10))!.Message);
        }
    }

    /// <summary>La file branchée au contrôle de l'ouverture : plafond de 1, réglage allumé ou coupé.</summary>
    [Collection("Réglages du serveur")]
    public sealed class FileAttenteOuvertureTests : IDisposable
    {
        private readonly ServiceReglages _reglages;
        private readonly HashSet<long> _enJeu = new() { 1 };

        public FileAttenteOuvertureTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            Ouverture.SituationEssai = c => new SituationEntree(c == 100, false, _enJeu.Count, _enJeu.Contains(c), false, false);
            Ouverture.ComptesEnJeuEssai = () => _enJeu;
            FileAttente.Actuelle.Vider();
            Assert.True(_reglages.Changer(ReglagesOuverture.Plafond, "1", "essai").Ok);
        }

        public void Dispose()
        {
            Ouverture.SituationEssai = null;
            Ouverture.ComptesEnJeuEssai = null;
            FileAttente.Actuelle.Vider();
            ReglagesServeur.Remplacer(null);
        }

        [Fact]
        public void Plafond_de_1_file_allumee_le_deuxieme_attend()
        {
            var v = Ouverture.Verifier(2);
            Assert.Equal(FileAttente.MotifFile, v!.Motif);
            Assert.Contains("1/1", v.Message);
            Assert.Null(Ouverture.Verifier(100)); // le staff passe
            Assert.Null(Ouverture.Verifier(1));   // déjà en jeu
            _enJeu.Clear();
            Assert.Null(Ouverture.Verifier(2));
        }

        [Fact]
        public void File_coupee_le_refus_serveur_complet_d_avant()
        {
            Assert.True(_reglages.Changer(ReglagesOuverture.FileAttente, "false", "essai").Ok);
            Assert.Equal(Ouverture.MotifPlein, Ouverture.Verifier(2)!.Motif);
        }

        [Fact]
        public void La_file_ne_rattrape_pas_un_serveur_ferme()
        {
            Assert.True(_reglages.Changer(ReglagesOuverture.Etat, ReglagesOuverture.Ferme, "essai").Ok);
            Assert.Equal(Ouverture.MotifFerme, Ouverture.Verifier(2)!.Motif);
        }

        // ─── DP-46 ──────────────────────────────────────────────────────────

        [Fact]
        public void Se_connecter_ne_prend_pas_de_place_mais_ferme_reste_ferme()
        {
            using (EntreeLauncher.ConnexionSeulement())
            {
                Assert.True(EntreeLauncher.SansPlace);
                Assert.Null(Ouverture.Verifier(2));              // complet, mais la connexion passe
                Assert.Null(FileAttente.Actuelle.PlaceDe(2));    // et ne prend aucune place
            }
            Assert.False(EntreeLauncher.SansPlace);
            Assert.Equal(FileAttente.MotifFile, Ouverture.Verifier(2)!.Motif); // au moment de jouer, la file
            Assert.Equal((1, 1), FileAttente.Actuelle.PlaceDe(2));

            Assert.True(_reglages.Changer(ReglagesOuverture.Etat, ReglagesOuverture.Ferme, "essai").Ok);
            using (EntreeLauncher.ConnexionSeulement())
                Assert.Equal(Ouverture.MotifFerme, Ouverture.Verifier(3)!.Motif);
        }

        [Fact]
        public void La_relance_vient_du_reglage_et_reste_sous_la_moitie_de_la_garde()
        {
            Assert.Equal(ReglagesEntree.RelanceDeDepart, SuiviFile.ReessayerDans(TimeSpan.FromMinutes(3)));
            Assert.True(_reglages.Changer(ReglagesEntree.FileRelance, "45", "essai").Ok);
            Assert.Equal(45, SuiviFile.ReessayerDans(TimeSpan.FromMinutes(3)));
            Assert.Equal(30, SuiviFile.ReessayerDans(TimeSpan.FromMinutes(1)));    // jamais plus de la moitié de la garde
            Assert.False(_reglages.Changer(ReglagesEntree.FileRelance, "1", "essai").Ok);
        }

        [Fact]
        public void Le_refus_dit_la_place_quand_redemander_et_la_route_de_suivi()
        {
            var v = Ouverture.Verifier(2)!;
            Ouverture.Verifier(3);
            var r = SuiviFile.Refus(3, Ouverture.Verifier(3)!)!;
            Assert.Equal(429, r.Code);
            var j = JsonSerializer.SerializeToElement(r.Corps);
            Assert.Equal(FileAttente.MotifFile, j.GetProperty("code").GetString());
            Assert.Equal(2, j.GetProperty("place").GetInt32());
            Assert.Equal(2, j.GetProperty("total").GetInt32());
            Assert.Equal(20, j.GetProperty("reessayerDans").GetInt32());
            Assert.Equal(20, j.GetProperty("attenteSecondes").GetInt32());
            Assert.Equal(180, j.GetProperty("garde").GetInt32());
            Assert.Equal("v1/file", j.GetProperty("suivi").GetString());
            Assert.Contains("Vous êtes 2/2", j.GetProperty("message").GetString());
            Assert.Null(SuiviFile.Refus(2, VerdictEntree.Non(Ouverture.MotifFerme, "fermé")));   // un autre refus : pas la file
            Assert.Null(SuiviFile.Refus(2, new VerdictEntree(true)));
            Assert.Equal(FileAttente.MotifFile, v.Motif);
        }

        [Fact]
        public void Le_suivi_garde_la_place_puis_dit_a_vous_quand_une_place_se_libere()
        {
            Ouverture.Verifier(2);
            var j = JsonSerializer.SerializeToElement(SuiviFile.Suivre(2, Ouverture.Verifier(2)!)!.Corps);
            Assert.Equal(SuiviFile.EtatAttente, j.GetProperty("etat").GetString());
            Assert.Equal(1, j.GetProperty("place").GetInt32());

            _enJeu.Clear(); // le joueur en jeu sort
            var v = Ouverture.Verifier(2);
            Assert.Null(v);
            var a = SuiviFile.Suivre(2, new VerdictEntree(true))!;
            Assert.Equal(200, a.Code);
            Assert.Equal(SuiviFile.EtatAVous, JsonSerializer.SerializeToElement(a.Corps).GetProperty("etat").GetString());
            Assert.Null(FileAttente.Actuelle.PlaceDe(2));
            Assert.NotNull(Ouverture.Verifier(3));   // la place est réservée au 2 : le 3 attend
            Assert.Null(SuiviFile.Suivre(2, VerdictEntree.Non("banni", "banni")));
        }

        [Fact]
        public void Quitter_la_file_rend_la_place_au_suivant()
        {
            Ouverture.Verifier(2);
            Ouverture.Verifier(3);
            Assert.True(FileAttente.Actuelle.Quitter(2));
            Assert.False(FileAttente.Actuelle.Quitter(2));
            Assert.Equal((1, 1), FileAttente.Actuelle.PlaceDe(3));
        }

        [Fact]
        public void Les_phrases_de_la_file_viennent_du_fichier_avec_toutes_leurs_cles()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string chemin = Path.Combine(d!.FullName, "datos", TextesEntree.Fichier);
            using (var doc = JsonDocument.Parse(File.ReadAllText(chemin)))
                foreach (string langue in new[] { "fr", "es", "en" })
                    foreach (string cle in TextesEntree.Cles)
                        Assert.True(doc.RootElement.GetProperty(langue).TryGetProperty(cle, out var p) && p.GetString()!.Length > 0, $"{langue} : {cle}");
            try
            {
                TextesEntree.CheminForce = chemin;
                Assert.StartsWith("The server is full (3 players). You are 1/2", FileAttente.Texte(1, 2, 3, 3, "en"));
                Assert.Contains("complet (1 joueur)", FileAttente.Texte(1, 1, 1, 3));
                string essai = Path.Combine(Path.GetTempPath(), $"dp46-{Guid.NewGuid():N}.json");
                File.WriteAllText(essai, "{\"fr\": {\"file.attente\": \"Plein ({0}) : {1}/{2}, gardé {3} min.\"}}");
                TextesEntree.CheminForce = essai;
                Assert.Equal("Plein (2 joueurs) : 1/4, gardé 3 min.", FileAttente.Texte(1, 4, 2, 3));
                try { File.Delete(essai); } catch (IOException) { }
            }
            finally { TextesEntree.CheminForce = null; }
        }
    }

    /// <summary>
    /// La file de bout en bout par la porte du launcher (DP-46) : se connecter serveur complet, « Jouer » refusé avec sa place,
    /// la route de suivi qui garde la place puis dit « à vous », le ticket. Collection « Réglages du serveur » (jouée seule).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class FileAttenteLauncherTests : IDisposable
    {
        private readonly Astresang.Tests.Comptes.Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private readonly ServiceReglages _reglages;
        private readonly HashSet<long> _enJeu = new() { 999 };

        public FileAttenteLauncherTests()
        {
            ServiceComptes.Actuel = _b.Service;
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            Ouverture.SituationEssai = c => new SituationEntree(false, false, _enJeu.Count, _enJeu.Contains(c), false, false);
            Ouverture.ComptesEnJeuEssai = () => _enJeu;
            FileAttente.Actuelle.Vider();
            Assert.True(_reglages.Changer(ReglagesOuverture.Plafond, "1", "essai").Ok);
        }

        public void Dispose()
        {
            Ouverture.SituationEssai = null;
            Ouverture.ComptesEnJeuEssai = null;
            FileAttente.Actuelle.Vider();
            ReglagesServeur.Remplacer(null);
            ServiceComptes.Actuel = _avant;
            for (long id = 1; id <= 10; id++) Astresang.Server.Network.ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
        }

        private (int Code, JsonElement Corps) Api(string route, object corps)
        {
            var r = Astresang.Server.Network.ControlApi.Responder(Astresang.Server.Network.LauncherApi.Prefixe + route, "POST",
                                                                   JsonSerializer.Serialize(corps), null, _b.Ip);
            Assert.NotNull(r);
            return (r!.Value.Codigo, JsonDocument.Parse(r.Value.Json).RootElement.Clone());
        }

        [Fact]
        public void Serveur_complet_connexion_puis_file_suivie_jusqu_au_ticket()
        {
            long id = _b.Actif();
            // Se connecter : le serveur est complet, mais la connexion passe (aucune place prise).
            var (code, c) = Api("connexion", new { identifiant = "lina", motDePasse = "mot de passe sur", appareil = "pc-file", nomAppareil = "Essai" });
            Assert.Equal(200, code);
            (code, c) = Api("connexion/code", new { defi = c.GetProperty("defi").GetString(),
                                                    code = Astresang.Tests.Comptes.Banc.CodeDe(_b.Email(id, TextesEmails.CodeConnexion)) });
            Assert.Equal(200, code);
            string jeton = c.GetProperty("jeton").GetString()!;
            Assert.Null(FileAttente.Actuelle.PlaceDe(id));
            Assert.Equal(200, Api("reprendre", new { jeton, appareil = "pc-file" }).Code);
            Assert.Null(FileAttente.Actuelle.PlaceDe(id));
            Assert.Equal("v1/file", JsonDocument.Parse(Astresang.Server.Network.ControlApi.Responder(
                Astresang.Server.Network.LauncherApi.Prefixe + "etat", "GET", "", null, _b.Ip)!.Value.Json).RootElement.GetProperty("file").GetString());

            // « Jouer » : refusé avec sa place, quand redemander, la route de suivi.
            (code, c) = Api("ticket", new { jeton, appareil = "pc-file" });
            Assert.Equal(429, code);
            Assert.Equal(FileAttente.MotifFile, c.GetProperty("code").GetString());
            Assert.Equal(1, c.GetProperty("place").GetInt32());
            Assert.Equal("v1/file", c.GetProperty("suivi").GetString());

            // Le suivi garde la place.
            (code, c) = Api("v1/file", new { jeton, appareil = "pc-file" });
            Assert.Equal(200, code);
            Assert.Equal("attente", c.GetProperty("etat").GetString());
            Assert.Equal(1, c.GetProperty("total").GetInt32());

            // Le joueur en jeu sort : « à vous », puis le ticket passe tout de suite.
            _enJeu.Clear();
            (code, c) = Api("v1/file", new { jeton, appareil = "pc-file" });
            Assert.Equal(200, code);
            Assert.Equal("a-vous", c.GetProperty("etat").GetString());
            Assert.Equal(180, c.GetProperty("garde").GetInt32());
            Assert.Equal(200, Api("ticket", new { jeton, appareil = "pc-file" }).Code);

            // Sans jeton : rien.
            Assert.Equal(401, Api("v1/file", new { jeton = "faux", appareil = "pc-file" }).Code);
        }

        [Fact]
        public void Quitter_la_file_par_le_launcher()
        {
            long id = _b.Actif();
            string jeton;
            using (EntreeLauncher.ConnexionSeulement()) jeton = Astresang.Tests.Comptes.LauncherTests.EntrerLauncher(_b, id, appareil: "pc-file");
            Assert.Equal(429, Api("ticket", new { jeton, appareil = "pc-file" }).Code);
            Assert.NotNull(FileAttente.Actuelle.PlaceDe(id));
            var (code, c) = Api("v1/file/quitter", new { jeton, appareil = "pc-file" });
            Assert.Equal(200, code);
            Assert.True(c.GetProperty("etait").GetBoolean());
            Assert.Null(FileAttente.Actuelle.PlaceDe(id));
        }
    }
}
