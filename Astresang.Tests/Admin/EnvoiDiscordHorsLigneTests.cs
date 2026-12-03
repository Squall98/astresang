using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Securite;
using Astresang.Tests.Securite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Étape D1b-254 : l'envoi Discord du serveur (<see cref="EnvoiDiscord.EnvoyerAsync"/>, le seul chemin des alertes du staff,
    /// de l'ancre du journal, de la copie du chat, des actualités et des événements) essayé tel quel contre un faux Discord.
    /// Aucun réseau : le faux envoi répond à la place de Discord. L'adresse (fictive) ne doit jamais sortir dans le journal.
    /// </summary>
    [Collection("Secrets")]
    public sealed class EnvoiDiscordHorsLigneTests : IDisposable
    {
        private const string Nom = "discord-essai-d1b254";
        // Adresse fictive : jamais appelée, seulement comparée.
        private const string Adresse = "https://discord.com/api/webhooks/1/jeton-fictif-d1b254";

        private readonly SecretsEnMemoire _coffre = new();
        private readonly List<string> _journal = new();
        private readonly List<(string Adresse, string Corps)> _envois = new();

        public EnvoiDiscordHorsLigneTests()
        {
            Secrets.Remplacer(_coffre);
        }

        public void Dispose()
        {
            EnvoiDiscord.PourLesTests(null, null);
            PoivreDeTest.Poser();
        }

        private void FauxDiscord(Func<HttpResponseMessage> reponse)
            => EnvoiDiscord.PourLesTests(async (adresse, contenu) =>
            {
                _envois.Add((adresse, await contenu.ReadAsStringAsync()));
                return reponse();
            }, ligne => _journal.Add(ligne));

        private static HttpResponseMessage Json(HttpStatusCode code, string json)
            => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [Fact]
        public async Task Un_message_pris_par_Discord_rend_vrai_et_le_journal_dit_son_numero_sans_l_adresse()
        {
            _coffre.Ecrire(Nom, Adresse);
            FauxDiscord(() => Json(HttpStatusCode.OK, "{\"id\":\"4242\",\"content\":\"x\"}"));

            Assert.True(await EnvoiDiscord.EnvoyerAsync(Nom, "@everyone [Alerte] essai hors ligne"));

            var (adresse, corps) = Assert.Single(_envois);
            Assert.Equal(Adresse + "?wait=true", adresse);   // wait=true : Discord rend le message, son numéro le prouve
            using var doc = JsonDocument.Parse(corps);
            Assert.Equal("@everyone [Alerte] essai hors ligne", doc.RootElement.GetProperty("content").GetString());
            Assert.Equal(0, doc.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength()); // personne n'est mentionné
            Assert.Contains(_journal, l => l.Contains("message n° 4242 posté"));
            Assert.DoesNotContain(_journal, l => l.Contains("jeton-fictif"));
        }

        [Fact]
        public async Task Sans_adresse_dans_le_coffre_rien_ne_part()
        {
            FauxDiscord(() => Json(HttpStatusCode.OK, "{\"id\":\"1\"}"));

            Assert.False(await EnvoiDiscord.EnvoyerAsync(Nom, "texte"));

            Assert.Empty(_envois);
            Assert.Contains(_journal, l => l.Contains("Pas d'adresse valable") && l.Contains(Nom));
        }

        [Theory]
        [InlineData("http://discord.com/api/webhooks/1/x")]
        [InlineData("https://discord.com.ailleurs.net/api/webhooks/1/x")]
        [InlineData("https://ailleurs.net/api/webhooks/1/x")]
        [InlineData("https://discord.com/channels/1/2")]
        public async Task Une_adresse_qui_n_est_pas_un_webhook_de_Discord_n_est_jamais_appelee(string adresse)
        {
            _coffre.Ecrire(Nom, adresse);
            FauxDiscord(() => Json(HttpStatusCode.OK, "{\"id\":\"1\"}"));

            Assert.False(await EnvoiDiscord.EnvoyerAsync(Nom, "texte"));

            Assert.Empty(_envois);
            Assert.DoesNotContain(_journal, l => l.Contains(adresse));
        }

        [Theory]
        [InlineData(HttpStatusCode.NotFound)]       // webhook effacé côté Discord
        [InlineData(HttpStatusCode.Unauthorized)]   // jeton du webhook changé
        [InlineData((HttpStatusCode)429)]           // trop de messages
        [InlineData(HttpStatusCode.InternalServerError)]
        public async Task Un_refus_de_Discord_rend_faux_et_dit_le_code(HttpStatusCode code)
        {
            _coffre.Ecrire(Nom, Adresse);
            FauxDiscord(() => Json(code, "{\"message\":\"refus\"}"));

            Assert.False(await EnvoiDiscord.EnvoyerAsync(Nom, "texte"));

            Assert.Single(_envois);
            Assert.Contains(_journal, l => l.Contains($"réponse {(int)code}, rien n'est parti"));
            Assert.DoesNotContain(_journal, l => l.Contains("jeton-fictif"));
        }

        [Fact]
        public async Task Une_panne_reseau_ne_leve_rien_et_ne_recopie_pas_le_message_d_erreur_qui_cite_l_adresse()
        {
            _coffre.Ecrire(Nom, Adresse);
            EnvoiDiscord.PourLesTests((adresse, _) => throw new HttpRequestException("connexion refusée vers " + adresse),
                                      ligne => _journal.Add(ligne));

            Assert.False(await EnvoiDiscord.EnvoyerAsync(Nom, "texte"));

            Assert.Contains(_journal, l => l.Contains("envoi raté (HttpRequestException)"));
            Assert.DoesNotContain(_journal, l => l.Contains("jeton-fictif"));
        }

        [Fact]
        public async Task Une_reponse_sans_numero_compte_quand_meme_comme_postee()
        {
            _coffre.Ecrire(Nom, Adresse);
            FauxDiscord(() => Json(HttpStatusCode.NoContent, ""));

            Assert.True(await EnvoiDiscord.EnvoyerAsync(Nom, "texte"));
            Assert.Contains(_journal, l => l.Contains("message n° ? posté"));
        }

        [Fact]
        public async Task Un_coffre_illisible_ne_leve_rien()
        {
            Secrets.Remplacer(new CoffreEnPanne());
            FauxDiscord(() => Json(HttpStatusCode.OK, "{\"id\":\"1\"}"));

            Assert.False(await EnvoiDiscord.EnvoyerAsync(Nom, "texte"));

            Assert.Empty(_envois);
            Assert.Contains(_journal, l => l.Contains("Coffre illisible") && l.Contains("InvalidOperationException"));
        }

        [Theory]
        [InlineData(true, false, "", true)]           // vrai serveur, interrupteur allumé
        [InlineData(false, true, "", false)]          // interrupteur journal_staff.discord éteint
        [InlineData(true, false, "D1b-254", false)]   // copie d'essai : coupé ici
        [InlineData(true, true, "D1b-254", true)]     // copie autorisée par journal_staff.discord_depuis_une_copie
        [InlineData(false, true, "D1b-254", false)]
        public void Discord_n_est_permis_que_sur_le_vrai_serveur_ou_une_copie_autorisee(bool discord, bool copie, string nom, bool attendu)
            => Assert.Equal(attendu, EnvoiDiscord.Permis(discord, copie, nom));

        private sealed class CoffreEnPanne : ISourceSecrets
        {
            public string Nom => "coffre en panne (essai)";
            public string? Lire(string nom) => throw new InvalidOperationException("coffre fermé");
            public void Ecrire(string nom, string valeur) => throw new InvalidOperationException("coffre fermé");
        }
    }
}
