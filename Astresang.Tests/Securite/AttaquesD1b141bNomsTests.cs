using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.StaffDuJeu;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Étape D1b-141b, faille 17 de <c>FAILLES.md</c> (validation du nom de personnage) : un jeu modifié envoie un
    /// nom avec des caractères de contrôle, du HTML, des espaces, des lettres d'un autre alphabet qui ressemblent aux
    /// nôtres, ou la casse d'un nom pris. Le juge des noms (<see cref="NomsInterdits.Juger(string,string,long,ListesNoms)"/>,
    /// appelé par la création de personnage et par le panel) refuse tout ce que le jeu honnête ne peut pas taper.
    /// </summary>
    /// <remarks>
    /// Trouvé ici : le juge retirait les espaces autour du nom avant de le juger, mais la création gardait le nom
    /// brut. « Bobby » suivi d'un espace, d'une tabulation ou d'un saut de ligne passait. Corrigé dans le juge.
    /// Les doublons de casse sont refusés par la base (<c>Name = $n COLLATE NOCASE</c>, noms ASCII seulement).
    /// </remarks>
    public sealed class AttaquesD1b141bNomsTests
    {
        private static ListesNoms Listes()
            => new(new List<string> { "admin", "modo" }, new List<PasseDroitNom>(), new List<string>(),
                   new List<(string, long)> { ("Kaelis", 7L) });

        private static string? Motif(string nom) => NomsInterdits.Juger(nom, "joueur", 1, Listes())?.Motif;

        [Theory]
        [InlineData("Bobby")]
        [InlineData("Jean-Pierre")]
        [InlineData("Ana-Lou-Mi")]
        public void Temoin_un_nom_que_le_jeu_peut_taper_passe(string nom) => Assert.Null(Motif(nom));

        [Theory]
        [InlineData("Bobby ")]
        [InlineData(" Bobby")]
        [InlineData("Bobby\n")]
        [InlineData("Bobby\r\n")]
        [InlineData("Bobby\t")]
        [InlineData(" Bobby")]       // espace insécable
        [InlineData("Bobby ")]       // espace cadratin
        public void Espaces_ou_saut_de_ligne_autour_du_nom_refuses(string nom)
            => Assert.Equal(NomsInterdits.MotifForme, Motif(nom));

        [Theory]
        [InlineData("Bo\u0000bby")]       // nul
        [InlineData("Bob\u001Bby")]       // échappement
        [InlineData("Bob​by")]       // espace sans largeur
        [InlineData("Bob‮by")]       // inversion de sens d'écriture
        [InlineData("Bobbу")]        // u cyrillique, qui ressemble à y
        [InlineData("Вobby")]        // B cyrillique
        [InlineData("Bοbby")]        // omicron grec
        [InlineData("Ｂobby")]            // B pleine chasse
        public void Caracteres_invisibles_ou_d_un_autre_alphabet_refuses(string nom)
            => Assert.Equal(NomsInterdits.MotifForme, Motif(nom));

        [Theory]
        [InlineData("<img src=x onerror=alert(1)>")]
        [InlineData("Bob<script>")]
        [InlineData("Bob'--")]
        [InlineData("Bob\";DROP")]
        [InlineData("[MJ]Bob")]
        [InlineData("bobby")]             // la majuscule du jeu
        [InlineData("BOBBY")]
        [InlineData("B")]
        [InlineData("Abcdefghijklmnopqrstu")]   // 21 lettres
        public void Html_sql_ou_forme_hors_du_jeu_refuses(string nom)
            => Assert.Equal(NomsInterdits.MotifForme, Motif(nom));

        [Fact]
        public void Le_pseudo_du_site_garde_ses_regles_sans_la_forme_du_jeu()
        {
            // Le refus de forme n'empêche pas un pseudo (D1b-130) : il n'est pas jugé sur la forme du jeu.
            var reserves = new List<Astresang.Server.Admin.OuvertureDuServeur.PseudoReserve>();
            Assert.Null(NomsInterdits.RefusPseudo("Bob 42", "joueur", Listes(), reserves));
            Assert.NotNull(NomsInterdits.RefusPseudo("Modo", "joueur", Listes(), reserves));
        }
    }
}
