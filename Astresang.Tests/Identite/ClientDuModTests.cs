using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using AstresangJournal.Noyau;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Identite;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Xunit;

namespace Astresang.Tests.Identite
{
    /// <summary>
    /// Ce que le serveur sert au mod du jeu (étape DL-21, lot C01) : phrases des refus, libellé du PIN, délais, choix
    /// du serveur de l'entrée directe, et l'icône du malus telle que le client la lit. Le jeu n'est pas lancé.
    /// </summary>
    public sealed class ClientDuModTests
    {
        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static string FichierDuDepot() => Path.Combine(Depot(), "datos", "identite", ClientServi.Fichier);

        private static string Servi() => ClientServi.Json(FichierDuDepot());

        private static ReglagesClient Lu() => ReglagesClient.Lire(Servi());

        private static KeyValuePair<int, int> Serveur(int id, int personnages) => new(id, personnages);

        private static Sanction Malus(int restants, int gardes = 50, DateTime? levee = null)
            => new() { CombatsRestants = restants, CombatsTotal = 20, GainsGardes = gardes, LeveeLe = levee };

        [Fact]
        public void Le_mod_lit_ce_que_le_serveur_sert()
        {
            var r = Lu();
            Assert.True(r.DuServeur);
            Assert.Equal(15, r.SecondesEnvoi);
            Assert.Equal(15, r.MinutesClic);
            Assert.Equal(8, r.SecondesMessage);
            Assert.Null(JsonNode.Parse(Servi())!["_lisez_moi"]);
        }

        [Fact]
        public void Chaque_phrase_du_mod_existe_en_trois_langues_et_le_repli_est_le_francais_du_fichier()
        {
            var textes = JsonNode.Parse(Servi())!["textes"]!.AsObject();
            var vide = new ReglagesClient();
            Assert.Equal(ReglagesClient.Cles.OrderBy(c => c), textes.Select(t => t.Key).OrderBy(c => c));
            foreach (string cle in ReglagesClient.Cles)
            {
                foreach (string langue in new[] { "fr", "es", "en" })
                    Assert.False(string.IsNullOrWhiteSpace((string?)textes[cle]![langue]), cle + " " + langue);
                Assert.Equal((string?)textes[cle]!["fr"], vide.Texte(cle, "fr"));
            }
        }

        [Fact]
        public void Les_reglages_du_fichier_passent_avant_les_replis_et_les_valeurs_folles_sont_refusees()
        {
            var r = ReglagesClient.Lire("{\"signaler\":{\"secondes_envoi\":30,\"minutes_clic\":5},\"textes\":{\"bug.refus\":{\"fr\":\"Non.\"}}}");
            Assert.Equal(30, r.SecondesEnvoi);
            Assert.Equal(5, r.MinutesClic);
            Assert.Equal("Non.", r.Texte("bug.refus", "de"));
            Assert.Equal(15, ReglagesClient.Lire("{\"signaler\":{\"secondes_envoi\":0}}").SecondesEnvoi);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{}")]
        [InlineData("pas du json")]
        [InlineData("[]")]
        public void Serveur_muet_ou_illisible_le_mod_garde_ses_replis(string json)
        {
            var r = ReglagesClient.Lire(json);
            Assert.False(r.DuServeur);
            Assert.Equal("ASTRESANG_ENTREE_DIRECTE", r.Variable);
            Assert.NotEqual("bug.envoi_impossible", r.Texte("bug.envoi_impossible", "fr"));
        }

        [Fact]
        public void La_suppression_d_un_personnage_parle_du_code_PIN_et_plus_de_la_question_secrete()
        {
            var r = Lu();
            foreach (string cle in new[] { "ui.charSel.secretQuestion", "ui.charSel.deletionErrorWrongAnswer" })
                foreach (string langue in new[] { "fr-FR", "es", "en" })
                {
                    string texte = r.TexteDuJeu(cle, langue);
                    Assert.Contains("PIN", texte);
                    Assert.DoesNotContain("secr", texte, StringComparison.OrdinalIgnoreCase);
                }
            Assert.Null(r.TexteDuJeu("ui.charSel.secretQuestion", "de")); // pas de traduction : le texte du jeu reste
            Assert.False(r.Remplace("ui.common.cancel"));
        }

        [Fact]
        public void L_icone_du_malus_a_son_nom_et_sa_description()
        {
            var r = Lu();
            Assert.Equal(IconeMalus.AlterationDefaut, ClientServi.Entier(Servi(), "icone_malus", "alteration", 0, 1, 100000));
            Assert.Equal("Malus de gains", r.TexteDuJeu(1147964, "fr"));
            Assert.Contains(".taux", r.TexteDuJeu(1147965, "fr"));
        }

        [Fact]
        public void La_variable_lue_par_le_mod_est_celle_que_le_launcher_donne()
        {
            var launcher = JsonNode.Parse(File.ReadAllText(
                Path.Combine(Depot(), "Astresang.Launcher", "Donnees", "reglages-lanceur.json")), null,
                new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
            Assert.Equal((string?)launcher["options"]!["variable_entree_directe"], Lu().Variable);
        }

        [Theory]
        [InlineData("1234567890123", 1234567890123L)]
        [InlineData("", 0L)]
        [InlineData(null, 0L)]
        [InlineData("-4", 0L)]
        [InlineData("abc", 0L)]
        public void Le_personnage_demande_par_le_launcher(string valeur, long attendu)
            => Assert.Equal(attendu, ReglagesClient.Personnage(valeur));

        [Fact]
        public void Entree_directe_le_seul_serveur_avec_des_personnages()
            => Assert.Equal(290, ReglagesClient.ServeurAChoisir(new[] { Serveur(290, 2), Serveur(291, 0) }, 291));

        [Fact]
        public void Entree_directe_plusieurs_serveurs_celui_que_le_jeu_preselectionne()
            => Assert.Equal(291, ReglagesClient.ServeurAChoisir(new[] { Serveur(290, 2), Serveur(291, 1) }, 291));

        [Fact]
        public void Entree_directe_dans_le_doute_le_joueur_choisit()
        {
            Assert.Equal(0, ReglagesClient.ServeurAChoisir(new[] { Serveur(290, 2), Serveur(291, 1) }, 0));
            Assert.Equal(0, ReglagesClient.ServeurAChoisir(new[] { Serveur(290, 0) }, 290));
            Assert.Equal(0, ReglagesClient.ServeurAChoisir(Array.Empty<KeyValuePair<int, int>>(), 290));
        }

        [Fact]
        public void Le_malus_part_en_alteration_comptee_en_victoires_restantes()
        {
            var m = IconeMalus.Changement(0, 10, 94, 1788304392333)!.Value;
            Assert.Equal("lzs", m.Op);
            byte[] attendu = Pb.New().Msg(1, Pb.New().Var(1, 1788304392333).Var(2, 94).Var(4, 4).Var(5, 10)).Build();
            Assert.Equal(attendu, m.Corps);
        }

        [Fact]
        public void Le_malus_se_met_a_jour_puis_se_retire_et_ne_renvoie_rien_sans_changement()
        {
            Assert.Equal("lzs", IconeMalus.Changement(10, 9, 94, 5)!.Value.Op);
            var fin = IconeMalus.Changement(1, 0, 94, 5)!.Value;
            Assert.Equal("lzo", fin.Op);
            Assert.Equal(Pb.New().Msg(1, Pb.New().Var(2, 94)).Build(), fin.Corps);
            Assert.Null(IconeMalus.Changement(9, 9, 94, 5));
            Assert.Null(IconeMalus.Changement(0, 0, 94, 5));
        }

        [Fact]
        public void L_icone_montre_le_malus_le_plus_long_et_ignore_les_leves()
        {
            Assert.Equal(20, IconeMalus.Restants(new[] { Malus(5), Malus(20, 75), Malus(40, levee: DateTime.UtcNow) }));
            Assert.Equal(0, IconeMalus.Restants(new[] { Malus(5, 100), Malus(0) }));
            Assert.Equal(0, IconeMalus.Restants(Array.Empty<Sanction>()));
        }

        [Theory]
        [InlineData(true, false, false, "chat")]
        [InlineData(true, true, false, "chat")]
        [InlineData(false, true, false, "combat")]
        [InlineData(false, false, true, "combat")]
        [InlineData(false, false, false, "monde")]
        public void Signaler_le_lieu_vient_de_ce_que_porte_le_menu(bool lien, bool combattant, bool fin, string attendu)
            => Assert.Equal(attendu, AstresangFix.Astresang.PaquetSignaler.Lieu(lien, combattant, fin));

        [Fact]
        public void Les_deux_modules_demarrent_et_le_reglage_est_declare()
        {
            var modules = RegistreDemarrage.Ordonner(RegistreDemarrage.Decouvrir(typeof(ReglagesServeur).Assembly))
                .Select(m => m.Nom).ToList();
            Assert.Contains("ClientServi", modules);
            Assert.True(modules.IndexOf("IconeMalus") > modules.IndexOf("Sanctions"));
            Assert.Contains(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly),
                r => r.Cle == ReglagesIdentite.IconeMalusActive);
        }
    }
}
