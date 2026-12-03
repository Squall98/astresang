using System;
using System.Linq;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Argon2id + poivre [A2], et la conversion des mots de passe d'avant à la connexion.
    /// </summary>
    [Collection("Secrets")]
    public class Argon2idTests
    {
        public Argon2idTests() => PoivreDeTest.Poser();

        [Fact]
        public void Le_format_est_celui_d_argon2id_avec_les_parametres_d_owasp()
        {
            string h = Claves.Cifrar("perro verde");
            Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1,keyid=1$", h);
            Assert.True(Claves.EsDeHoy(h));
            Assert.True(Claves.Leer(h, out var p));
            Assert.Equal(16, p.Sal.Length);
            Assert.Equal(32, p.Resumen.Length);
        }

        [Fact]
        public void Sans_le_poivre_la_base_seule_ne_suffit_pas()
        {
            // Même mot de passe, même sel lu dans la base : avec un autre poivre, c'est faux.
            // C'est tout l'intérêt du poivre : une copie d'auth.db ne permet même pas d'essayer.
            string h = Claves.Cifrar("perro verde");
            var autre = new Astresang.Server.Securite.SecretsEnMemoire();
            autre.Ecrire("poivre-1", Convert.ToBase64String(new byte[32]));
            Astresang.Server.Securite.Secrets.Remplacer(autre);
            try
            {
                Assert.False(Claves.Comprueba("perro verde", h, out _));
            }
            finally
            {
                PoivreDeTest.Poser();
            }
            Assert.True(Claves.Comprueba("perro verde", h, out _));
        }

        [Fact]
        public void Un_mot_de_passe_pbkdf2_d_avant_entre_et_demande_a_etre_refait()
        {
            string ancien = Claves.CifrarComoAntes("perro verde", vueltas: 1000);
            Assert.True(Claves.EstaCifrada(ancien));
            Assert.True(Claves.Comprueba("perro verde", ancien, out bool refaire));
            Assert.True(refaire);
            Assert.False(Claves.Comprueba("perro rojo", ancien, out _));
        }

        [Fact]
        public void Un_mot_de_passe_en_clair_entre_une_fois_et_demande_a_etre_refait()
        {
            Assert.False(Claves.EstaCifrada("test"));
            Assert.True(Claves.Comprueba("test", "test", out bool refaire));
            Assert.True(refaire);
        }

        [Fact]
        public void Des_parametres_plus_faibles_demandent_a_etre_refaits()
        {
            string fort = Claves.Cifrar("perro verde");
            string faible = fort.Replace("m=19456,t=2", "m=1024,t=1");
            // Le résumé ne correspond plus (autres paramètres) : on vérifie seulement la lecture.
            Assert.True(Claves.Leer(faible, out var p));
            Assert.Equal(1024, p.Memoria);
            Assert.False(Claves.EsDeHoy(faible));
        }

        [Theory]
        [InlineData("$argon2id$v=19$m=4000000,t=2,p=1,keyid=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [InlineData("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [InlineData("$argon2id$v=16$m=19456,t=2,p=1,keyid=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [InlineData("$argon2id$v=19$m=19456,t=2,p=1,keyid=1$$")]
        [InlineData("$argon2id$v=19$m=19456,t=2,p=1,keyid=1,x=3$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [InlineData("$argon2id$")]
        public void Une_valeur_abimee_ou_demesuree_est_refusee_sans_rien_calculer(string abime)
        {
            // m=4000000 = 4 Go : écrit à la main dans la base, il ne doit pas faire tomber le serveur.
            Assert.False(Claves.Comprueba("x", abime, out _));
        }

        [Fact]
        public void Un_mot_de_passe_vide_est_refuse_sans_erreur()
        {
            Assert.False(Claves.Comprueba("", Claves.Cifrar("perro verde"), out _));
            Assert.False(Claves.Comprueba("", "", out _));
        }

        [Fact]
        public void Le_meme_mot_de_passe_donne_un_resume_different_a_chaque_fois()
        {
            Assert.NotEqual(Claves.Cifrar("perro verde"), Claves.Cifrar("perro verde"));
        }

        [Fact]
        public void Un_mot_de_passe_juste_au_format_de_hoy_ne_demande_rien()
        {
            string h = Claves.Cifrar("ñÁ€ 汉字");
            Assert.True(Claves.Comprueba("ñÁ€ 汉字", h, out bool refaire));
            Assert.False(refaire);
            Assert.False(Claves.Comprueba("ñÁ€ 汉", h, out _));
        }

        [Fact]
        public void Le_vecteur_officiel_de_la_rfc_9106_est_retrouve()
        {
            // RFC 9106 §5.3 (Argon2id) : mot de passe 32 × 0x01, sel 16 × 0x02, secret 8 × 0x03,
            // données 12 × 0x04, m=32, t=3, p=4. Prouve que la bibliothèque calcule le vrai Argon2id,
            // poivre (secret K) compris.
            using var argon = new Konscious.Security.Cryptography.Argon2id(Enumerable.Repeat((byte)1, 32).ToArray())
            {
                Salt = Enumerable.Repeat((byte)2, 16).ToArray(),
                KnownSecret = Enumerable.Repeat((byte)3, 8).ToArray(),
                AssociatedData = Enumerable.Repeat((byte)4, 12).ToArray(),
                MemorySize = 32,
                Iterations = 3,
                DegreeOfParallelism = 4,
            };
            string obtenu = Convert.ToHexString(argon.GetBytes(32)).ToLowerInvariant();
            Assert.Equal("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659", obtenu);
        }
    }
}
