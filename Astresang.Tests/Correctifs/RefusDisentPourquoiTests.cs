using System.Text.Json;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-208, suggestion n° 6 (la famille hors Homer) : les refus des PNJ, des zaaps et des
/// éléments interactifs qui ne partaient qu'à la console disent maintenant leur raison au chat,
/// avec une phrase de <c>datos\textes_refus.json</c>.
/// </summary>
public sealed class RefusDisentPourquoiTests
{
    private static string Racine()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    /// <summary>Le refus (sa ligne de console) et la clé qui doit le suivre au chat.</summary>
    public static IEnumerable<object[]> Refus() => new[]
    {
        new object[] { @"Handlers\NpcHandler.cs", "kamas rendus.\");", "pnj.echange.remise_impossible" },
        new object[] { @"Handlers\NpcHandler.cs", "ne vend pas l'objet {gid}.\");", "pnj.achat.non_vendu" },
        new object[] { @"Handlers\NpcHandler.cs", "et il n'y en a que {tokenLeft}.\");", "pnj.achat.pas_assez_jetons" },
        new object[] { @"Handlers\NpcHandler.cs", "et il n'y a que {GameState.Kamas}.\");", "pnj.achat.pas_assez_kamas" },
        new object[] { @"Handlers\InteractiveActionHandler.cs", "encore fermé.\");", "interactif.passage_ferme" },
        new object[] { @"Handlers\ZaapTravelHandler.cs", "qui n'a pas de zaap.\");", "zaap.indisponible" },
        new object[] { @"Handlers\ZaapTravelHandler.cs", "pas découvert par ce personnage. No se viaja.\");", "zaap.non_decouvert" },
        new object[] { @"Handlers\ZaapTravelHandler.cs", "dans les données du monde. Pas de voyage.\");", "zaap.indisponible" },
        new object[] { @"Handlers\ZaapTravelHandler.cs", "\"dans la liste. Pas de voyage.\");", "zaap.indisponible" },
        new object[] { @"Handlers\ZaapTravelHandler.cs", "$\"{Astresang.Server.Network.SessionContext.State.Kamas}.\");", "zaap.pas_assez_kamas" },
        new object[] { @"Handlers\ZaapiTravelHandler.cs", "aucun réseau chargé pour elle.\");", "zaap.indisponible" },
    };

    [Theory]
    [MemberData(nameof(Refus))]
    public void Le_refus_dit_sa_raison_au_chat(string fichier, string console, string cle)
    {
        var lignes = File.ReadAllLines(Path.Combine(Racine(), "Astresang.Server", fichier));
        int i = Array.FindIndex(lignes, l => l.Contains(console));
        Assert.True(i >= 0, $"ligne introuvable : {console}");
        Assert.Contains($"TextesRefus.DireAsync(stream, \"{cle}\"", lignes[i + 1]);
        Assert.Contains("return;", lignes[i + 2]);
    }

    [Fact]
    public void Chaque_cle_a_sa_phrase_dans_les_trois_langues()
    {
        string chemin = Path.Combine(Racine(), "datos", "textes_refus.json");
        Assert.True(File.Exists(chemin));
        using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
        foreach (var cle in Refus().Select(r => (string)r[2]).Distinct())
            foreach (var langue in new[] { "fr", "es", "en" })
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty(langue).GetProperty(cle).GetString()));
    }

    [Fact]
    public void Le_code_et_le_fichier_ont_les_memes_cles_et_le_prix_s_ecrit()
    {
        Assert.Equal(Refus().Select(r => (string)r[2]).Distinct().OrderBy(c => c),
                     Server.Handlers.TextesRefus.Cles.OrderBy(c => c));
        Assert.Contains("1200", Server.Handlers.TextesRefus.Get("fr", "zaap.pas_assez_kamas", 1200));
        Assert.Equal("cle.inconnue", Server.Handlers.TextesRefus.Get("fr", "cle.inconnue"));
    }
}
