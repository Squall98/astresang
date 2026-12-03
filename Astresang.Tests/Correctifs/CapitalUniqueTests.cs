using System.Text.RegularExpressions;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-208, défaut n° 13 : « Points restants 503 » au lieu de 3 (Iop niveau 300, Force 398).
/// Le capital était compté sans plafond par la fiche (StatsHandler, CharacteristicsHandler) et avec
/// le plafond à 200 par <c>.level</c> : le serveur se contredisait au-delà du niveau 200.
/// </summary>
public sealed class CapitalUniqueTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 5)]
    [InlineData(50, 245)]
    [InlineData(200, 995)]
    [InlineData(201, 995)]
    [InlineData(300, 995)]
    public void Le_capital_de_la_fiche_se_fige_au_dernier_niveau_avec_points(int niveau, int attendu)
        => Assert.Equal(attendu, StatsHandler.TotalCapitalForLevel(niveau));

    [Fact]
    public void Iop_niveau_300_force_398_il_reste_3_points()
    {
        int cout = StatsHandler.ComputeDistributionCost(398, 0, 0, 0, 0, 0);
        Assert.Equal(992, cout);
        Assert.Equal(3, StatsHandler.TotalCapitalForLevel(300) - cout);
    }

    [Fact]
    public void Le_panel_et_la_fiche_comptent_pareil()
    {
        foreach (int n in new[] { 1, 2, 10, 199, 200, 201, 300, 1500 })
            Assert.Equal(StatsHandler.TotalCapitalForLevel(n), Server.Admin.FichesPersonnages.MagasinPersonnages.Points(0, 1, n));
    }

    [Fact]
    public void La_fonction_unique_donne_les_memes_chiffres()
    {
        Assert.Equal(995, CapitalCaracteristiques.DuNiveau(300));
        Assert.Equal(0, CapitalCaracteristiques.Gagne(200, 300));
        Assert.Equal(5, CapitalCaracteristiques.Gagne(199, 250));
        Assert.Equal(-245, CapitalCaracteristiques.Gagne(50, 1));
    }

    private static string Racine()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    /// <summary>
    /// La famille : plus aucun fichier du serveur ne refait « 5 par niveau » (le 200 du dernier niveau avec points
    /// ne s’écrit plus que dans Experiencia).
    /// </summary>
    [Fact]
    public void Plus_aucun_fichier_ne_refait_le_calcul_du_capital()
    {
        string serveur = Path.Combine(Racine(), "Astresang.Server");
        var motif = new Regex(@"5L?\s*\*\s*(Math\.Max\(0,\s*)?\(?\s*(\w+\.)*(CharacterLevel|level|newLevel|nivel|n|niveau)\s*-|\(\s*(level|niveau|n)\s*-\s*1\s*\)\s*\*\s*5",RegexOptions.IgnoreCase);
        var fautifs = new List<string>();
        foreach (var f in Directory.EnumerateFiles(serveur, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            if (f.EndsWith("CapitalCaracteristiques.cs") || f.EndsWith("Experiencia.cs")) continue;
            int i = 0;
            foreach (var ligne in File.ReadLines(f))
            {
                i++;
                if (motif.IsMatch(ligne) && (ligne.Contains("Level") || ligne.Contains("level") || ligne.Contains("niv") || ligne.Contains("Niv") || ligne.Contains("Capital")))
                    fautifs.Add($"{Path.GetFileName(f)}:{i}: {ligne.Trim()}");
            }
        }
        Assert.Empty(fautifs);
    }
}
