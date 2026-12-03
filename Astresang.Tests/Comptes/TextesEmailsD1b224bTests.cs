using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Comptes;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// Lot D1b-224b : les textes des emails sortent du code vers <c>datos/textes_emails.json</c> (« rien en dur »).
    /// Le fichier dit mot pour mot ce que disait le code ; ce qui manque prend le repli.
    /// </summary>
    public class TextesEmailsD1b224bTests
    {
        [Fact]
        public void Le_fichier_a_toutes_les_cles_du_repli_mot_pour_mot()
        {
            string chemin = Paths.Resolve(TextesEmails.Fichier);
            Assert.True(File.Exists(chemin), chemin);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (string cle in TextesEmails.ClesDuRepli)
                Assert.Equal(TextesEmails.ModeleDuRepli(cle), fr.GetProperty(cle).GetString());
        }

        [Fact]
        public void Les_emails_rendus_sont_ceux_d_avant()
        {
            var (sujet, texte) = TextesEmails.PourVerification("Pseudo", "https://x/v", 24);
            Assert.Equal("Vérifiez votre adresse", sujet);
            Assert.Equal("Bonjour Pseudo,\n\nPour activer votre compte, ouvrez ce lien (valable 24 h) :\nhttps://x/v\n\n" +
                         "Si vous n'avez rien demandé, ignorez cet email : le compte restera inactif." +
                         "\n\nL'équipe ne vous demandera jamais votre mot de passe, votre PIN ni un code.\nAstresang", texte);

            var avec = TextesEmails.PourMotDePasseChange(new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc), true, 48, "L").Texte;
            Assert.Contains("coupées.\nPar sécurité, ni échange ni HDV pendant 48 h.\n\nCe n'est pas vous", avec);
            var sans = TextesEmails.PourMotDePasseChange(new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc), false, 48, "L").Texte;
            Assert.Contains("coupées.\n\nCe n'est pas vous", sans);

            Assert.Contains("Lieu approximatif : lieu inconnu\nAppareil : appareil inconnu",
                TextesEmails.PourCode("123456", 10, DateTime.UtcNow, null, null, null, "L").Texte);
        }

        [Fact]
        public void Un_nom_inconnu_reste_tel_quel_et_une_cle_absente_rend_la_cle()
        {
            Assert.Equal("a 1 {autre}", TextesEmails.Remplir("a {un} {autre}", ("un", 1)));
            Assert.Equal("cle.absente", TextesEmails.Modele("cle.absente"));
        }
    }
}
