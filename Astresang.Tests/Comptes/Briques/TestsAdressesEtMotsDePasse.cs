using Astresang.Server.Comptes.Briques;
using Xunit;

namespace Astresang.Tests.Comptes.Briques;

public sealed class TestsAdressesEtMotsDePasse
{
    [Theory]
    [InlineData("Jean.Dupont+test@Gmail.com", "jeandupont@gmail.com")]
    [InlineData("Jean.Dupont@googlemail.com", "jeandupont@gmail.com")]
    [InlineData("jean.dupont@orange.fr", "jean.dupont@orange.fr")]
    [InlineData("jeandupont@orange.fr", "jeandupont@orange.fr")]
    [InlineData("Utilisateur+test@orange.fr", "utilisateur@orange.fr")]
    [InlineData("josé@exemple.fr", "josé@exemple.fr")]
    [InlineData("user@bücher.de", "user@xn--bcher-kva.de")]
    public void EmailCanonique(string adresse, string attendu)
    {
        var resultat = new NormalisationEmail().Analyser(adresse);
        Assert.True(resultat.Valide, resultat.Raison);
        Assert.Equal(attendu, resultat.Canonique);
        Assert.Equal(attendu.Split('@')[1], resultat.Domaine);
    }

    [Fact]
    public void EmailAffichageEtRessemblance()
    {
        var normalisation = new NormalisationEmail();
        Assert.Equal("Jean.Dupont+test@gmail.com", normalisation.Analyser("  Jean.Dupont+test@Gmail.COM  ").Affichage);
        string premier = normalisation.Analyser("jean.dupont@orange.fr").Canonique!;
        string second = normalisation.Analyser("jeandupont@orange.fr").Canonique!;
        Assert.NotEqual(premier, second);
        Assert.Equal(normalisation.CleRessemblance(premier), normalisation.CleRessemblance(second));
        Assert.Equal("jeandupont42@orange.fr", normalisation.CleRessemblance("jean.dupont42@orange.fr"));
    }

    [Theory]
    [InlineData("a@@exemple.fr")][InlineData("a b@exemple.fr")][InlineData("a@localhost")]
    [InlineData("a@-exemple.fr")][InlineData("a@exemple-.fr")][InlineData("a@[1.2.3.4]")]
    [InlineData("")][InlineData("a@exemple.123")][InlineData("\"a\"@exemple.fr")]
    [InlineData("a\t@exemple.fr")][InlineData("a@exemple..fr")][InlineData("@exemple.fr")]
    [InlineData("+suffixe@gmail.com")][InlineData("a@exemple.fr.")][InlineData("a@exa_mple.fr")]
    public void EmailInvalide(string adresse)
    {
        var resultat = new NormalisationEmail().Analyser(adresse);
        Assert.False(resultat.Valide);
        Assert.NotEmpty(resultat.Raison!);
        Assert.Null(resultat.Canonique);
    }

    [Fact]
    public void EmailBornesLongueurs()
    {
        var normalisation = new NormalisationEmail();
        Assert.True(normalisation.Analyser(new string('a', 64) + "@exemple.fr").Valide);
        Assert.False(normalisation.Analyser(new string('a', 65) + "@exemple.fr").Valide);
        Assert.False(normalisation.Analyser("a@" + new string('b', 64) + ".fr").Valide);
        string domaine = string.Join('.', new string('b', 63), new string('b', 63), new string('b', 61), "fr");
        Assert.True(normalisation.Analyser(new string('a', 61) + "@" + domaine).Valide); // 254 caractères
        Assert.False(normalisation.Analyser(new string('a', 62) + "@" + domaine).Valide);
    }

    [Fact]
    public void EmailReglagesPersonnalises()
    {
        var normalisation = new NormalisationEmail(new() { RetirerSuffixePlus = false, DomainesSansPoints = [], AliasDomaines = new Dictionary<string, string>() });
        Assert.Equal("a.b+c@googlemail.com", normalisation.Analyser("A.B+c@googlemail.com").Canonique);
        var autre = new NormalisationEmail(new() { SeparateursSuffixe = "+-", DomainesSansPoints = new[] { "exemple.fr" },
            AliasDomaines = new Dictionary<string, string> { ["alias.fr"] = "exemple.fr" } });
        Assert.Equal("ab@exemple.fr", autre.Analyser("a.b-suite@alias.fr").Canonique);
    }

    [Fact]
    public void EmailCycleAliasRefuse() => Assert.Throws<ArgumentException>(() => new NormalisationEmail(new()
    { AliasDomaines = new Dictionary<string, string> { ["a.fr"] = "b.fr", ["b.fr"] = "a.fr" } }));

    [Theory]
    [InlineData("mailinator.com", true)][InlineData("x.y.mailinator.com", true)]
    [InlineData("MAILINATOR.COM", true)][InlineData("fauxmailinator.com", false)]
    [InlineData("autorise.mailinator.com", false)][InlineData("sous.autorise.mailinator.com", false)]
    [InlineData("exemple.fr", false)]
    public void JetablesParentsEtExceptions(string domaine, bool attendu)
    {
        var jetables = EmailsJetables.Depuis(new[] { "", " # commentaire", " Mailinator.COM ", "mailinator.com" }, new[] { "autorise.mailinator.com" });
        Assert.Equal(1, jetables.Nombre);
        Assert.Equal(attendu, jetables.EstJetable(domaine));
    }

    [Fact]
    public void JetablesParentAutorisePrioritaire() => Assert.False(
        EmailsJetables.Depuis(new[] { "x.exemple.fr" }, new[] { "exemple.fr" }).EstJetable("x.exemple.fr"));

    [Fact]
    public void JetablesFichierAbsent()
    {
        var liste = EmailsJetables.Charger(Path.Combine(AppContext.BaseDirectory, "liste-inexistante.txt"));
        Assert.Equal(0, liste.Nombre);
        Assert.Contains("absente", liste.Etat);
        Assert.False(liste.EstJetable("exemple.fr"));
    }

    [Theory]
    [InlineData("abcde", false)][InlineData("abcdef", true)]
    [InlineData("😀😀😀😀😀", false)][InlineData("😀😀😀😀😀😀", true)]
    [InlineData("a\u0301a\u0301a\u0301a\u0301a\u0301", false)]
    public void MotDePasseLongueurElementsTexte(string mot, bool acceptable) => Assert.Equal(acceptable, new ForceMotDePasse().Evaluer(mot).Acceptable);

    [Theory]
    [InlineData("password")][InlineData("azerty")][InlineData("Password123!")]
    public void MotDePasseCourantTresFaible(string mot)
    {
        var resultat = new ForceMotDePasse().Evaluer(mot);
        Assert.Equal(NiveauForce.TresFaible, resultat.Niveau);
        Assert.True(resultat.Acceptable);
        Assert.Contains(resultat.Conseils, c => c.Contains("listes courantes"));
    }

    [Fact]
    public void MotDePasseInfoPersonnelle()
    {
        var force = new ForceMotDePasse();
        var sans = force.Evaluer("JoueurSecret!42");
        var avec = force.Evaluer("JoueurSecret!42", "joueur", "ab");
        Assert.True(avec.Score < sans.Score);
        Assert.Contains(avec.Conseils, c => c.Contains("informations personnelles"));
    }

    [Theory]
    [InlineData("nuages lanternes rivages tranquilles")][InlineData("extraordinaire constellation")]
    public void PhraseLongueAuMoinsBonne(string mot) => Assert.True(new ForceMotDePasse().Evaluer(mot).Niveau >= NiveauForce.Bon);

    [Theory]
    [InlineData("aaaaaaaa")][InlineData("abcabc")]
    public void RepetitionsPenalisees(string mot) => Assert.Contains(new ForceMotDePasse().Evaluer(mot).Conseils, c => c.Contains("répéter"));

    [Theory]
    [InlineData("abcd!42")][InlineData("1234!xy")][InlineData("qwerty!42")]
    public void SuitesPenalisees(string mot) => Assert.Contains(new ForceMotDePasse().Evaluer(mot).Conseils, c => c.Contains("suites"));

    [Theory]
    [InlineData(256, true)][InlineData(257, false)]
    public void MotDePasseMaximum(int longueur, bool attendu) => Assert.Equal(attendu, new ForceMotDePasse().Evaluer(new string('a', longueur)).Acceptable);
}

/// <summary>Découverte conditionnelle : aucune lecture ni copie des listes hors du dossier fourni.</summary>
public sealed class DonneesDisponiblesAttribute : FactAttribute
{
    public DonneesDisponiblesAttribute()
    {
        if (!File.Exists(TestsDonnees.Chemin("jetables.txt")) || !File.Exists(TestsDonnees.Chemin("mots-de-passe-courants.txt")))
            Skip = "Listes optionnelles absentes.";
    }
}

public sealed class TestsDonnees
{
    /// <summary>Les listes du dépôt, <c>datos\comptes</c>, en remontant depuis le dossier des tests.</summary>
    internal static string Chemin(string fichier)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string essai = Path.Combine(d.FullName, "datos", "comptes", fichier);
            if (File.Exists(essai)) return essai;
        }
        return fichier;
    }

    [DonneesDisponibles, Trait("Categorie", "Donnees")]
    public void ListeReelleJetables() => Assert.True(EmailsJetables.Charger(Chemin("jetables.txt")).EstJetable("mailinator.com"));

    [DonneesDisponibles, Trait("Categorie", "Donnees")]
    public void ListeReelleMotsCourants() => Assert.Equal(NiveauForce.TresFaible,
        ForceMotDePasse.ChargerCourants(Chemin("mots-de-passe-courants.txt")).Evaluer("azerty").Niveau);
}
