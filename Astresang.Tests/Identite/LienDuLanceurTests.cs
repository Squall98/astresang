using System;
using System.IO;
using System.Text.Json.Nodes;
using AstresangJournal.Noyau;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Identite;
using Xunit;

namespace Astresang.Tests.Identite
{
    /// <summary>
    /// Étape D1b-201 : après un redémarrage du serveur, le jeu revient à l'écran de connexion et son JOUER ne fait
    /// rien. Le service Zaap (Thrift) qui donne au jeu son jeton vit dans le processus du serveur : sa connexion meurt
    /// avec lui, le jeu ne la rouvre jamais, et le serveur neuf ne connaît plus le lancement (ClientLaunchRegistry en
    /// mémoire). Le jeu ne peut donc plus entrer ; seul un lancement par le launcher le peut. Le serveur dit
    /// maintenant au mod qui il est (« demarrage » dans sujets.json) ; le mod voit qu'il a changé et le dit au joueur.
    /// </summary>
    public sealed class LienDuLanceurTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 23, 17, 0, 0, DateTimeKind.Utc);

        private static string Sujets(string demarrage) => "{\"version\":1,\"sujets\":[],\"demarrage\":\"" + demarrage + "\"}";

        private static ReglagesClient Lu()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return ReglagesClient.Lire(ClientServi.Json(Path.Combine(d!, "datos", "identite", ClientServi.Fichier)));
        }

        [Fact]
        public void Le_serveur_dit_qui_il_est_et_ne_change_pas_tant_qu_il_tourne()
        {
            var a = JsonNode.Parse(CanalMod.Lire(CanalMod.Prefixe + "sujets.json")!)!;
            var b = JsonNode.Parse(CanalMod.Lire(CanalMod.Prefixe + "sujets.json")!)!;
            string? demarrage = a["demarrage"]?.GetValue<string>();
            Assert.False(string.IsNullOrEmpty(demarrage));
            Assert.Equal(demarrage, b["demarrage"]?.GetValue<string>());
        }

        [Fact]
        public void Meme_serveur_rien_a_dire()
        {
            var lien = new LienDuLanceur(rappelSecondes: 30);
            Assert.False(lien.Observer(Sujets("a"), T0));
            Assert.False(lien.Observer(Sujets("a"), T0.AddSeconds(10)));
            Assert.False(lien.Perdu);
        }

        [Fact]
        public void Serveur_muet_n_est_pas_un_redemarrage()
        {
            var lien = new LienDuLanceur(rappelSecondes: 30);
            Assert.False(lien.Observer(Sujets("a"), T0));
            Assert.False(lien.Observer(null, T0.AddSeconds(10)));
            Assert.False(lien.Observer("pas du json", T0.AddSeconds(20)));
            Assert.False(lien.Perdu);
        }

        [Fact]
        public void Serveur_redemarre_le_lien_est_perdu_et_on_le_redit()
        {
            var lien = new LienDuLanceur(rappelSecondes: 30);
            Assert.False(lien.Observer(Sujets("a"), T0));
            Assert.False(lien.Observer(null, T0.AddSeconds(5)));        // coupé
            Assert.True(lien.Observer(Sujets("b"), T0.AddSeconds(10)));  // revenu : autre serveur
            Assert.True(lien.Perdu);
            Assert.False(lien.Observer(Sujets("b"), T0.AddSeconds(20))); // pas avant le rappel
            Assert.True(lien.Observer(Sujets("b"), T0.AddSeconds(41)));  // rappel
            Assert.True(lien.Observer(null, T0.AddSeconds(80)));         // perdu pour de bon, même serveur muet
        }

        [Fact]
        public void Un_ancien_serveur_sans_demarrage_ne_declenche_rien()
        {
            var lien = new LienDuLanceur(rappelSecondes: 30);
            Assert.False(lien.Observer("{\"version\":1,\"sujets\":[]}", T0));
            Assert.False(lien.Observer(Sujets("b"), T0.AddSeconds(10)));
            Assert.False(lien.Perdu);
        }

        [Fact]
        public void La_phrase_et_les_delais_viennent_du_fichier_du_serveur()
        {
            var r = Lu();
            Assert.Equal(10, r.SecondesLien);
            Assert.Equal(30, r.RappelLienSecondes);
            Assert.Contains("launcher", r.Texte("lanceur.relancer", "fr"));
            Assert.NotEqual(r.Texte("lanceur.relancer", "fr"), r.Texte("lanceur.relancer", "es"));
            Assert.Contains("launcher", new ReglagesClient().Texte("lanceur.relancer", "fr")); // repli, serveur muet
        }
    }
}
