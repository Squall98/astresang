using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.JournalDuStaff
{
    /// <summary>
    /// Poster un message dans un salon du Discord fermé, par son adresse rangée dans le coffre.
    /// L'adresse n'est jamais écrite nulle part : ni journal, ni message d'erreur, ni réponse.
    /// </summary>
    public static class EnvoiDiscord
    {
        private static readonly Lazy<HttpClient> Client = new(() => SortiesDuServeur.Client(TimeSpan.FromSeconds(15))); // garde des sorties (D1b-145)

        // Étape D1b-254 : l'envoi et le journal sont remplaçables par les tests, pour essayer EnvoyerAsync tel quel contre un
        // faux Discord (aucun réseau). Le vrai serveur garde le client de la garde des sorties et la console.
        private static Func<string, HttpContent, Task<HttpResponseMessage>> _poster = (adresse, contenu) => Client.Value.PostAsync(adresse, contenu);
        private static Action<string> _journal = Console.WriteLine;

        /// <summary>Pour les tests : un faux envoi et un faux journal (null = revenir aux vrais).</summary>
        internal static void PourLesTests(Func<string, HttpContent, Task<HttpResponseMessage>>? poster, Action<string>? journal)
        {
            _poster = poster ?? ((adresse, contenu) => Client.Value.PostAsync(adresse, contenu));
            _journal = journal ?? Console.WriteLine;
        }

        /// <summary>Le serveur a-t-il le droit de contacter Discord ? Une copie d'essai, non, sauf si on le lui dit.</summary>
        public static bool Permis()
            => Permis(ReglagesServeur.Booleen(ReglagesJournalStaff.Discord), ReglagesServeur.Booleen(ReglagesJournalStaff.DiscordCopie),
                      Instancia.Actual.Nombre);

        /// <summary>La règle de <see cref="Permis()"/> : interrupteur allumé, et vrai serveur (sans nom de copie) ou copie autorisée.</summary>
        internal static bool Permis(bool discord, bool depuisUneCopie, string nomDeLaCopie)
            => discord && (nomDeLaCopie.Length == 0 || depuisUneCopie);

        /// <summary>Une adresse d'envoi acceptée : un webhook de Discord, en https, et rien d'autre.</summary>
        public static bool AdresseValide(string? adresse)
            => adresse != null
               && (adresse.StartsWith("https://discord.com/api/webhooks/", StringComparison.Ordinal)
                   || adresse.StartsWith("https://discordapp.com/api/webhooks/", StringComparison.Ordinal));

        /// <summary>Le corps envoyé. Personne n'est mentionné, quoi que dise le texte.</summary>
        public static string Corps(string texte) => JsonSerializer.Serialize(new
        {
            content = texte.Length > 1900 ? texte[..1900] : texte,
            allowed_mentions = new { parse = Array.Empty<string>() },
        });

        private static async Task<string> NumeroAsync(HttpResponseMessage reponse)
        {
            try
            {
                using var doc = JsonDocument.Parse(await reponse.Content.ReadAsStringAsync());
                return doc.RootElement.GetProperty("id").GetString() ?? "?";
            }
            catch (Exception) { return "?"; }
        }

        /// <summary>Envoie ; vrai si Discord a pris le message. N'échoue jamais par une exception.</summary>
        public static async Task<bool> EnvoyerAsync(string nomSecret, string texte)
        {
            string? adresse;
            try { adresse = Secrets.Lire(nomSecret); }
            catch (Exception ex)
            {
                _journal($"[Discord] Coffre illisible pour « {nomSecret} » ({ex.GetType().Name}).");
                return false;
            }
            if (!AdresseValide(adresse))
            {
                _journal($"[Discord] Pas d'adresse valable pour « {nomSecret} » : rien n'est parti.");
                return false;
            }

            try
            {
                using var contenu = new StringContent(Corps(texte), Encoding.UTF8, "application/json");
                // wait=true : Discord rend le message posté, et son numéro prouve qu'il a été reçu.
                using var reponse = await _poster(adresse + "?wait=true", contenu);
                if (reponse.IsSuccessStatusCode)
                {
                    _journal($"[Discord] « {nomSecret} » : message n° {await NumeroAsync(reponse)} posté.");
                    return true;
                }
                _journal($"[Discord] « {nomSecret} » : réponse {(int)reponse.StatusCode}, rien n'est parti.");
                return false;
            }
            catch (Exception ex)
            {
                // Le type seulement : le message d'une erreur réseau peut citer l'adresse.
                _journal($"[Discord] « {nomSecret} » : envoi raté ({ex.GetType().Name}).");
                return false;
            }
        }
    }
}
