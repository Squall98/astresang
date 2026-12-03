using System.Text.RegularExpressions;
using Astresang.Server;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-211. Défaut n° 12 : <c>.level 300</c> passait (la commande, le panel et l'admin en direct bornaient sur la
/// table du client, 1 889) alors que le réglage <c>niveau.maximum</c> vaut 200. Souhait S7 : <c>.carac</c> et <c>.capital</c>.
/// </summary>
[Collection("Réglages du serveur")]
public sealed class NiveauMaximumEtCaracsTests : IDisposable
{
    public NiveauMaximumEtCaracsTests()
        => ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));

    public void Dispose() => ReglagesServeur.Remplacer(null);

    // ─── N° 12 : le niveau maximum, le seul ───

    [Theory]
    [InlineData(1889, 200, 200)]
    [InlineData(1889, 300, 300)]
    [InlineData(200, 300, 200)]
    [InlineData(1889, 0, 1)]
    public void Le_plafond_est_le_plus_petit_du_reglage_et_de_la_table(int table, int reglage, int attendu)
        => Assert.Equal(attendu, Experiencia.Plafond(table, reglage));

    [Fact]
    public void Le_niveau_maximum_suit_le_reglage()
    {
        // D1b-216 : au départ, le dernier niveau de la table du client (Oméga ouvert).
        Assert.Equal(Experiencia.Plafond(ExperienceTable.MaxLevel, 1889), Experiencia.NiveauMaximum);
        Assert.True(ReglagesServeur.Actuel.Changer("niveau.maximum", "150", "test").Ok);
        Assert.Equal(150, Experiencia.NiveauMaximum);
    }

    [Fact]
    public void Le_refus_au_staff_dit_le_maximum_et_le_reglage()
    {
        string texte = TextesCommandesStaff.Get(TextesCommandesStaff.NiveauTropHaut, 300, 200);
        Assert.Contains("300", texte);
        Assert.Contains("200", texte);
        Assert.Contains("niveau.maximum", texte);
    }

    private static string Racine()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    /// <summary>La famille : plus personne ne borne un niveau de personnage sur la table du client seule.</summary>
    [Fact]
    public void Plus_aucun_fichier_ne_borne_le_niveau_sur_la_table_seule()
    {
        string serveur = Path.Combine(Racine(), "Astresang.Server");
        var fautifs = new List<string>();
        foreach (var f in Directory.EnumerateFiles(serveur, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            if (f.EndsWith("Experiencia.cs") || f.EndsWith("ExperienceTable.cs")) continue;
            int i = 0;
            foreach (var ligne in File.ReadLines(f))
            {
                i++;
                if (ligne.Contains("ExperienceTable.MaxLevel", StringComparison.Ordinal)) fautifs.Add($"{Path.GetFileName(f)}:{i}: {ligne.Trim()}");
            }
        }
        Assert.Empty(fautifs);
    }

    // ─── S7 : .carac ───

    [Theory]
    [InlineData("vitalité 500", "vitalite")]
    [InlineData("Vitalite 500", "vitalite")]
    [InlineData("vitality 500", "vitalite")]
    [InlineData("vita 500", "vitalite")]
    [InlineData("fuerza 500", "force")]
    [InlineData("AGILITÉ 500", "agilite")]
    [InlineData("500 sagesse", "sagesse")]
    public void Carac_comprend_les_noms_francais_et_d_origine(string arguments, string id)
    {
        var e = new SessionState { CharacterRemainingPoints = 7 };
        var (change, texte) = CommandesCaracteristiques.Carac(e, arguments);
        Assert.True(change, texte);
        var carac = CommandesCaracteristiques.Caracs.Single(c => c.Id == id);
        Assert.Equal(500, carac.Lire(e));
        Assert.Equal(7, e.CharacterRemainingPoints);   // le capital ne bouge pas
        foreach (var autre in CommandesCaracteristiques.Caracs.Where(c => c.Id != id)) Assert.Equal(0, autre.Lire(e));
    }

    [Theory]
    [InlineData("bidule 5")]
    [InlineData("vitalité -1")]
    [InlineData("vitalité 99999999999")]
    [InlineData("vitalité")]
    [InlineData("vitalité beaucoup")]
    public void Carac_mal_ecrite_ne_change_rien(string arguments)
    {
        var e = new SessionState { StatVitality = 12 };
        var (change, texte) = CommandesCaracteristiques.Carac(e, arguments);
        Assert.False(change);
        Assert.False(string.IsNullOrWhiteSpace(texte));
        Assert.Equal(12, e.StatVitality);
    }

    [Fact]
    public void Carac_sans_rien_donne_la_liste()
    {
        var e = new SessionState { StatStrength = 398, CharacterRemainingPoints = 3 };
        var (change, texte) = CommandesCaracteristiques.Carac(e, "");
        Assert.False(change);
        Assert.Contains("force 398", texte);
        Assert.Contains("vitalité 0", texte);
    }

    // ─── S7 : .capital ───

    [Fact]
    public void Capital_sans_nombre_reprend_le_calcul_unique()
    {
        // Le cas du n° 13 : Iop niveau 300, Force 398 (992 points) → 995 - 992 = 3.
        var e = new SessionState { CharacterLevel = 300, CharacterRemainingPoints = 503 };
        var (change, texte) = CommandesCaracteristiques.Capital(e, "", _ => 992);
        Assert.True(change);
        Assert.Equal(3, e.CharacterRemainingPoints);
        Assert.Contains("995", texte);
    }

    [Fact]
    public void Capital_sans_nombre_ne_passe_jamais_sous_zero()
    {
        var e = new SessionState { CharacterLevel = 10, CharacterRemainingPoints = 20 };
        CommandesCaracteristiques.Capital(e, "", _ => 1000);
        Assert.Equal(0, e.CharacterRemainingPoints);
    }

    [Theory]
    [InlineData(10, "25", 35)]
    [InlineData(10, "-4", 6)]
    [InlineData(10, "-1000", 0)]
    [InlineData(10, "99999999999", 10_000_000)]
    public void Capital_avec_un_nombre_donne_ou_retire(int avant, string arguments, int apres)
    {
        var e = new SessionState { CharacterRemainingPoints = avant };
        var (change, _) = CommandesCaracteristiques.Capital(e, arguments, _ => 0);
        Assert.True(change);
        Assert.Equal(apres, e.CharacterRemainingPoints);
    }

    [Fact]
    public void Capital_mal_ecrit_ne_change_rien()
    {
        var e = new SessionState { CharacterRemainingPoints = 10 };
        var (change, _) = CommandesCaracteristiques.Capital(e, "beaucoup", _ => 0);
        Assert.False(change);
        Assert.Equal(10, e.CharacterRemainingPoints);
    }

    // ─── S7 : inscription, droit, catalogue ───

    [Theory]
    [InlineData(".carac")]
    [InlineData(".stat")]
    [InlineData(".caracteristique")]
    [InlineData(".capital")]
    [InlineData(".points")]
    public void Les_commandes_sont_inscrites_avec_le_droit_de_level(string nom)
    {
        var c = RegistreCommandesJeu.Trouver(nom);
        Assert.NotNull(c);
        Assert.Equal("progression.modifier", c!.Droit);
        Assert.Equal(Server.Admin.Droits.RegistreCommandes.Droit(".level", "50"), c.Droit);
        Assert.True(c.Fiche.Console);
    }

    [Fact]
    public void Chaque_caracteristique_a_son_nom_et_ses_alias_dans_le_fichier()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Racine(), "datos", TextesCommandesStaff.Fichier)));
        var fr = doc.RootElement.GetProperty("fr");
        foreach (var (id, _, _) in CommandesCaracteristiques.Caracs)
        {
            Assert.False(string.IsNullOrWhiteSpace(fr.GetProperty(TextesCommandesStaff.CaracNom + id).GetString()), id);
            Assert.False(string.IsNullOrWhiteSpace(fr.GetProperty(TextesCommandesStaff.CaracAlias + id).GetString()), id);
        }
    }
}
