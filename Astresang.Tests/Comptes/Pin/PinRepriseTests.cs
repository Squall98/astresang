using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    /// Les corrections de la reprise DP-45 (une par test) : réglage de mémorisation baissé, PC partagé, « PIN oublié »
    /// sans PIN, IP à l'historique, langue du jeu, textes sortis du code, état du site avec les règles.
    /// </summary>
    [Collection("Secrets")]
    public sealed class PinRepriseTests
    {
        private const string Pin = "2580";
        private const string Lyon = "90.84.0.1";

        private static Banc NouveauBanc()
        {
            var b = new Banc();
            b.Ips[Lyon] = new InfosIp { Ip = Lyon, Pays = "France", Ville = "Lyon", Operateur = "Orange" };
            return b;
        }

        private static ContextePin Ici(long compte, string pc = "pc-a", string session = "jeu-1", string langue = "fr")
            => new(compte, pc, Lyon, session, langue);

        private static long AvecPin(Banc b, string login = "lina")
        {
            long id = b.Actif(login, login + "@example.com");
            Assert.True(b.Service.CreerPin(Ici(id), Pin, Pin).Ok);
            return id;
        }

        private static ReponseAdmin Route(Banc b, string methode, string chemin, object? corps, string session)
        {
            string route = "/site/v1/" + chemin;
            return b.Routes.Repondre(new DemandeAdmin(methode, route, "", "cle", null, corps == null ? "" : JsonSerializer.Serialize(corps), "127.0.0.1", session, Lyon), route);
        }

        [Fact]
        public void S3_baisser_les_jours_de_memorisation_vaut_aussi_pour_les_PC_deja_memorises()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);                                     // mémorisé pour 30 jours
            b.Maintenant = b.Maintenant.AddDays(8);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id, session: "jeu-2"), ActionControlee.Hdv).Etat);

            b.Service.ReglesDuPin = () => new ReglesPin { MemorisationJours = 7 };   // le staff baisse le réglage
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, session: "jeu-3"), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void S4_PC_partage_la_memorisation_ne_dure_qu_un_jour_meme_si_la_case_est_decochee_ensuite()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            b.Service.ChangerToujoursDemander(id, true, Lyon);
            Assert.True(b.Service.VerifierPin(Ici(id, session: "jeu-2"), Pin).Ok);

            b.Service.ChangerToujoursDemander(id, false, Lyon);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id, session: "jeu-3"), ActionControlee.Hdv).Etat);
            b.Maintenant = b.Maintenant.AddHours(25);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, session: "jeu-4"), ActionControlee.Hdv).Etat);

            using var cx = new SqliteConnection(b.Magasin.Conexion);
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM PinsMemorises WHERE Compte = $c AND ExpireLe > $m;";
            q.Parameters.AddWithValue("$c", id);
            q.Parameters.AddWithValue("$m", Restrictions.Date(b.Maintenant));
            Assert.Equal(0L, (long)q.ExecuteScalar()!);
        }

        [Fact]
        public void S4_le_reglage_d_heures_pour_une_connexion_est_suivi()
        {
            using var b = NouveauBanc();
            b.Service.ReglesDuPin = () => new ReglesPin { MemorisationConnexionHeures = 2 };
            long id = AvecPin(b);
            Assert.True(b.Service.VerifierPin(Ici(id, pc: "", session: "jeu-5"), Pin).Ok);
            b.Maintenant = b.Maintenant.AddHours(1);
            Assert.Equal(EtatPin.Libre, b.Service.PinRequis(Ici(id, pc: "", session: "jeu-5"), ActionControlee.Hdv).Etat);
            b.Maintenant = b.Maintenant.AddHours(2);
            Assert.Equal(EtatPin.ADemander, b.Service.PinRequis(Ici(id, pc: "", session: "jeu-5"), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public void S5_PIN_oublie_est_refuse_sans_PIN_le_premier_se_choisit_avec_le_mot_de_passe()
        {
            using var b = NouveauBanc();
            long id = b.Actif();
            var r = b.Service.PinOublie(id, Lyon);
            Assert.False(r.Ok);
            Assert.Equal("pas-de-pin", r.Motif);
            Assert.DoesNotContain(b.Magasin.Evenements(id, 20), e => e.Evenement == "pin_oublie");
        }

        [Fact]
        public void S6_PIN_oublie_par_la_route_note_l_IP_masquee_a_l_historique()
        {
            using var b = NouveauBanc();
            long id = AvecPin(b);
            string session = b.Entrer(id, client: b.Pc("pc-a", Lyon));
            Assert.Equal(200, Route(b, "POST", "pin/oublie", new { }, session).Code);

            using var cx = new SqliteConnection(b.Magasin.Conexion);
            cx.Open();
            using var q = cx.CreateCommand();
            q.CommandText = "SELECT Ip FROM HistoriqueCompte WHERE Compte = $c AND Evenement = 'pin_oublie';";
            q.Parameters.AddWithValue("$c", id);
            Assert.Equal("***", (string)q.ExecuteScalar()!);
        }

        [Fact]
        public void S7_l_etat_du_site_donne_les_essais_le_gel_et_la_duree_du_lien()
        {
            using var b = NouveauBanc();
            b.Service.ReglesDuPin = () => new ReglesPin { Essais = 5, LienOubliMinutes = 45 };
            b.Regles = b.Regles with { GelMinutes = 90 };
            long id = AvecPin(b);
            string session = b.Entrer(id, client: b.Pc("pc-a", Lyon));
            var etat = JsonDocument.Parse(Route(b, "GET", "pin", null, session).Json).RootElement;
            Assert.Equal(5, etat.GetProperty("essais").GetInt32());
            Assert.Equal(90, etat.GetProperty("gelMinutes").GetInt32());
            Assert.Equal(45, etat.GetProperty("lienOubliMinutes").GetInt32());
            Assert.Equal(ReglagesPin.LongueurBorneMax, etat.GetProperty("longueurMaxPossible").GetInt32());
        }

        [Fact]
        public void S2_les_messages_rendus_au_jeu_suivent_la_langue_du_client()
        {
            using var b = NouveauBanc();
            long id = b.Actif();
            Assert.Equal("Choose your PIN code: it protects your trades, sales and items.",
                         b.Service.PinRequis(Ici(id, langue: "en"), ActionControlee.Echanger).Message);
            Assert.StartsWith("PIN code: 4 to 6", b.Service.CreerPin(Ici(id, langue: "en"), "12", "12").Message);
            Assert.True(b.Service.CreerPin(Ici(id), Pin, Pin).Ok);
            b.Service.Pins.Oublier(id);
            Assert.Equal("Código PIN erróneo. Quedan 2 intentos.", b.Service.VerifierPin(Ici(id, langue: "es"), "1111").Message);
            Assert.Equal("Code PIN faux. Encore 1 essai.", b.Service.VerifierPin(Ici(id), "1112").Message);
            var gel = b.Service.VerifierPin(Ici(id, langue: "en"), "1113");
            Assert.Equal("gele", gel.Motif);
            Assert.StartsWith("Risky actions are locked", gel.Message);
        }

        [Fact]
        public void S1_le_fichier_des_textes_a_toutes_les_cles_et_ses_phrases_passent_avant_le_code()
        {
            // Le vrai fichier du dépôt : toutes les clés du code en français, et un JSON qui se lit.
            string vrai = Path.Combine(TrouverRacine(), "datos", "comptes", TextesPin.Fichier);
            using (var doc = JsonDocument.Parse(File.ReadAllText(vrai)))
            {
                var fr = doc.RootElement.GetProperty("fr");
                foreach (string cle in TextesPin.Cles)
                    Assert.True(fr.TryGetProperty(cle, out _), $"clé absente du fichier : {cle}");
            }

            string essai = Path.Combine(Path.GetTempPath(), $"textes_pin_{Guid.NewGuid():N}.json");
            File.WriteAllText(essai, "{\"fr\":{\"email.oublie.sujet\":\"Sujet venu du fichier\",\"pin.entrer\":\"Votre PIN, s'il vous plaît.\"}}");
            try
            {
                TextesPin.CheminForce = essai;
                using var b = NouveauBanc();
                long id = AvecPin(b);
                b.Service.Pins.Oublier(id);
                Assert.Equal("Votre PIN, s'il vous plaît.", b.Service.PinRequis(Ici(id), ActionControlee.Hdv).Message);
                Assert.True(b.Service.PinOublie(id).Ok);
                Assert.Equal("Sujet venu du fichier", b.Email(id, TextesPin.Oublie).Sujet);
                Assert.Contains("une seule fois", b.Email(id, TextesPin.Oublie).Texte); // le reste : la phrase de repli
            }
            finally
            {
                TextesPin.CheminForce = null;
                File.Delete(essai);
            }
        }

        [Fact]
        public void S1_un_fichier_abime_ne_coupe_rien()
        {
            string essai = Path.Combine(Path.GetTempPath(), $"textes_pin_{Guid.NewGuid():N}.json");
            File.WriteAllText(essai, "{ pas du json");
            try
            {
                TextesPin.CheminForce = essai;
                Assert.Equal("Entrez votre code PIN.", TextesPin.Get("fr", TextesPin.Entrer));
                Assert.Equal("Wrong PIN code. 3 attempts left.", TextesPin.Get("en", TextesPin.FauxPlusieurs, 3));
                Assert.Equal("Choisir un nouveau code PIN", TextesPin.Get("de", TextesPin.OublieSujet)); // langue inconnue : le français
            }
            finally
            {
                TextesPin.CheminForce = null;
                File.Delete(essai);
            }
        }

        private static string TrouverRacine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "datos", "comptes"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }
    }
}
