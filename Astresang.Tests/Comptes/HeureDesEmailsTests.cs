using System;
using Astresang.Server.Comptes;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// Étape D1b-183 (parcours d'un ami) : l'email du code de connexion disait « 10h56 UTC » à un joueur de France à
    /// 11 h 56. L'heure des emails est maintenant celle du fuseau des joueurs (Paris par défaut), heure d'été comprise.
    /// </summary>
    public class HeureDesEmailsTests
    {
        [Fact]
        public void En_hiver_l_heure_de_l_email_est_celle_de_Paris()
        {
            string t = TextesEmails.Quand(new DateTime(2026, 11, 23, 10, 56, 0, DateTimeKind.Utc));
            Assert.Equal("23/11/2026 à 11h56 (heure de Paris)", t);
        }

        [Fact]
        public void En_ete_aussi_et_le_jour_peut_changer()
        {
            Assert.Equal("08/07/2026 à 01h30 (heure de Paris)",
                TextesEmails.Quand(new DateTime(2026, 7, 7, 23, 30, 0, DateTimeKind.Utc)));
        }

        [Fact]
        public void Le_texte_du_code_ne_dit_plus_UTC()
        {
            var (_, texte) = TextesEmails.PourCode("123456", 15, new DateTime(2026, 11, 23, 10, 56, 0, DateTimeKind.Utc),
                null, null, "Chrome sur Windows", "https://exemple/pas-moi");
            Assert.Contains("Date : 23/11/2026 à 11h56 (heure de Paris)", texte);
            Assert.DoesNotContain("UTC", texte);
        }
    }
}
