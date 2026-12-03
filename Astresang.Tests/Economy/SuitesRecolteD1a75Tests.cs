using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Economy;

/// <summary>
/// Étape D1a-75 : les suites serveur de la campagne de récolte (D1a-73).
/// 1) Le métier 1 (« Base ») ne reçoit pas d'expérience : le jeu ne le connaît pas et lève
///    KeyNotFoundException sur l'irq. 2) La sous-zone envoyée dans le jss est une sous-zone du client.
/// </summary>
[Collection("Réglages du serveur")]
public sealed class SuitesRecolteD1a75Tests : System.IDisposable
{
    private readonly ServiceReglages _reglages;

    public SuitesRecolteD1a75Tests()
    {
        _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
        ReglagesServeur.Remplacer(_reglages);
    }

    public void Dispose() => ReglagesServeur.Remplacer(null);

    [Fact]
    public void Par_defaut_le_metier_1_ne_gagne_pas_d_experience_et_les_autres_si()
    {
        Assert.True(ReglagesRecolte.SansExperience(1));
        foreach (int metier in new[] { 2, 24, 26, 28, 36 })
            Assert.False(ReglagesRecolte.SansExperience(metier));
    }

    [Fact]
    public void La_liste_des_metiers_sans_experience_se_regle()
    {
        Assert.True(_reglages.Changer(ReglagesRecolte.MetiersSansExperience, "", "test").Ok);
        Assert.False(ReglagesRecolte.SansExperience(1));
        Assert.True(_reglages.Changer(ReglagesRecolte.MetiersSansExperience, "1, 28", "test").Ok);
        Assert.True(ReglagesRecolte.SansExperience(28));
        Assert.True(ReglagesRecolte.SansExperience(1));
        Assert.False(ReglagesRecolte.SansExperience(2));
    }

    [Theory]
    [InlineData("1", 1, true)]
    [InlineData(" 1 ; 5 ", 5, true)]
    [InlineData("10,11", 1, false)]
    [InlineData("abc", 1, false)]
    [InlineData("", 1, false)]
    public void La_liste_se_lit_avec_virgules_points_virgules_et_espaces(string liste, int metier, bool attendu)
        => Assert.Equal(attendu, ReglagesRecolte.Contient(liste, metier));

    /// <summary>
    /// Les ressources du métier 1 de la campagne D1a-73 (objet 15351, eau 311, 12473, 13239) sont
    /// bien du métier 1 dans les données : c'est elles que le réglage vise.
    /// </summary>
    [Fact]
    public void Les_ressources_du_metier_1_existent_dans_les_donnees()
    {
        string ruta = Paths.Resolve("recursos_3.6.10.10.json");
        if (!File.Exists(ruta)) return;
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ruta));
        var objets = new HashSet<int>();
        foreach (var gfx in doc.RootElement.GetProperty("recursos").EnumerateObject())
            if (gfx.Value.GetProperty("oficio").GetInt32() == 1)
                objets.Add(gfx.Value.GetProperty("objeto").GetInt32());
        Assert.Contains(15351, objets);
        Assert.Contains(311, objets);
    }

    /// <summary>
    /// Case 559 : avant D1a-75, 4 862 éléments y étaient (valeur des données du client pour un élément
    /// dessiné au premier plan). Le script de l'étape leur donne la case la plus proche de leur dessin ;
    /// restent sur 559 ceux dessinés en bas à droite (955) et ceux absents des cartes du client (89).
    /// </summary>
    [Fact]
    public void Il_ne_reste_sur_la_case_559_que_les_elements_dessines_en_bas_a_droite_ou_absents_du_client()
    {
        string ruta = Paths.InteractiveElementsJson;
        if (!File.Exists(ruta)) return;
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ruta));
        int total = 0, en559 = 0;
        foreach (var carte in doc.RootElement.EnumerateObject())
            foreach (var e in carte.Value.EnumerateArray())
            {
                total++;
                if (e.GetProperty("c").GetInt32() == 559) en559++;
            }
        Assert.True(total > 40_000, $"{total} éléments seulement");
        Assert.True(en559 <= 955 + 89, $"{en559} éléments encore sur la case 559");
    }

    // ─── Sous-zones ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Une_sous_zone_inconnue_du_client_est_remplacee_par_celle_du_client()
    {
        var sz = new SousZonesDuClient();
        sz.Ajouter(444, "{\"id\":444,\"mapIds\":{\"Array\":[154010372,154010373]}}");
        sz.Ajouter(450, "{\"id\":450,\"mapIds\":[154010371]}");

        Assert.Equal(444, sz.Corriger(154010372, 20663, out bool corrigee));
        Assert.True(corrigee);
        Assert.Equal(450, sz.Corriger(154010371, 450, out corrigee));
        Assert.False(corrigee);
        // Le client connaît 444 : on ne touche pas, même si la carte est rangée ailleurs.
        Assert.Equal(444, sz.Corriger(154010371, 444, out corrigee));
        Assert.False(corrigee);
        // Carte que le client n'a pas : rien de mieux à envoyer.
        Assert.Equal(1037, sz.Corriger(234094592, 1037, out corrigee));
        Assert.False(corrigee);
    }

    [Fact]
    public void Sans_catalogue_du_client_rien_ne_change()
    {
        var sz = new SousZonesDuClient();
        Assert.Equal(20663, sz.Corriger(154010372, 20663, out bool corrigee));
        Assert.False(corrigee);
    }

    /// <summary>
    /// Sur la vraie base : après correction, toute carte que le client connaît (présente dans les
    /// mapIds d'une de ses sous-zones) part avec une sous-zone du client. Avant D1a-75, 21 cartes
    /// partaient avec 20663 (NullReferenceException dans MapInfoUI.SetInfoFromSubarea).
    /// </summary>
    [Fact]
    public void Dans_la_vraie_base_chaque_carte_du_client_part_avec_une_sous_zone_du_client()
    {
        string db = Paths.WorldDb;
        if (!File.Exists(db)) return;
        using var c = new SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        c.Open();
        var sz = SousZonesDuClient.Lire(c);
        if (sz.Count == 0) return;

        var cartesDuClient = new HashSet<long>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT Data FROM SubAreaTemplates;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r.IsDBNull(0)) continue;
                using var d = System.Text.Json.JsonDocument.Parse(r.GetString(0));
                if (!d.RootElement.TryGetProperty("mapIds", out var m)) continue;
                if (m.ValueKind == System.Text.Json.JsonValueKind.Object) m = m.GetProperty("Array");
                foreach (var x in m.EnumerateArray()) cartesDuClient.Add(x.GetInt64());
            }
        }

        int corrigees = 0, fausses = 0;
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT MapId, SubAreaId FROM MapPositions;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long carte = r.GetInt64(0);
                int envoyee = sz.Corriger(carte, r.GetInt32(1), out bool corrigee);
                if (corrigee) corrigees++;
                if (cartesDuClient.Contains(carte) && !sz.Connue(envoyee)) fausses++;
            }
        }
        Assert.Equal(0, fausses);
        Assert.True(corrigees >= 0);
        SqliteConnection.ClearAllPools();
    }
}
