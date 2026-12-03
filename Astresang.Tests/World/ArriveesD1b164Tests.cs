using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Handlers;
using Xunit;

namespace Astresang.Tests.World;

[Collection("MapManager")]
public sealed class ArriveesD1b164Tests
{
    [Theory]
    [InlineData(54161720L, 70)]
    [InlineData(54163762L, 154)]
    [InlineData(234753281L, 491)]
    [InlineData(237774876L, 28)]
    public void Une_carte_sans_liste_courte_utilise_les_cases_du_client(long carte, int attendue)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("map_marche_cells.json")));
        var cases = MapManager.DecodificarCasillas(doc.RootElement.GetProperty(carte.ToString()).GetString()!);
        var courte = MapManager.WalkableCells;
        var complete = MapManager.RoleplayCells;
        try
        {
            MapManager.WalkableCells = new();
            MapManager.RoleplayCells = new Dictionary<long, HashSet<int>> { [carte] = cases };
            Assert.DoesNotContain(TeleportHandler.MapCentre, cases);
            Assert.Equal(attendue, MapManager.GetNearestWalkableCell(carte, TeleportHandler.MapCentre));
            Assert.Contains(attendue, cases);
        }
        finally
        {
            MapManager.WalkableCells = courte;
            MapManager.RoleplayCells = complete;
        }
    }
}
