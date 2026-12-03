using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Ajouts.Succes;
using Astresang.World.Achievements;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Evenements;

/// <summary>
/// Étape D1b-273 : les lieux de boss de Vulkania (Grozilla, Grasmera) et les gardiens des anomalies.
/// </summary>
[Collection("Réglages du serveur")]
public sealed class VulkaniaEtAnomaliesTests
{
    private const long CratereMinus = 74973185;      // sous-zone 771
    private const long HorsDuCratere = 204997120;    // Akwadala, ni donjon ni Vulkania
    private const int GrozillaSomnambule = 3295;

    private static readonly int[] DefisVulkania =
        { 272, 273, 274, 275, 276, 277, 278, 279, 280, 281, 282, 283, 284, 285, 286, 287, 1100, 1101, 1102, 1103 };

    public VulkaniaEtAnomaliesTests()
    {
        if (!DungeonManager.IsLoaded) DungeonManager.Initialize();
        Challenges.Initialize();
        SallesDeBossHorsDonjon.Remplacer(null);
        GardiensAnomalies.Remplacer(null);
    }

    [Fact]
    public void Le_fichier_dit_que_le_cratere_minus_est_un_lieu_de_boss()
    {
        var lieux = SallesDeBossHorsDonjon.Lire(Paths.ContentFile(SallesDeBossHorsDonjon.Fichier));
        var lieu = Assert.Single(lieux);
        Assert.Contains(771, lieu.SousZones);
        Assert.Contains(GrozillaSomnambule, lieu.Monstres);

        Assert.NotNull(SallesDeBossHorsDonjon.LieuDe(CratereMinus, new[] { GrozillaSomnambule }, _ => 771));
        // Un autre monstre dans le cratère, ou Grozilla ailleurs : pas de salle de boss.
        Assert.Null(SallesDeBossHorsDonjon.LieuDe(CratereMinus, new[] { 3150 }, _ => 771));
        Assert.Null(SallesDeBossHorsDonjon.LieuDe(HorsDuCratere, new[] { GrozillaSomnambule }, _ => 43));
    }

    [Fact]
    public void Les_20_defis_de_vulkania_demandent_la_salle_du_boss_et_sont_surveilles()
    {
        foreach (int id in DefisVulkania)
        {
            var defi = Challenges.Get(id);
            Assert.NotNull(defi);
            Assert.Contains("Gm=d", defi!.Activation);
            Assert.True(ChallengeWatcher.SabeVigilar(id), $"défi {id} pas surveillé");
        }
    }

    [Fact]
    public async Task Contre_Grozilla_Somnambule_dans_le_cratere_le_defi_272_s_impose()
    {
        Assert.Equal(771, DatabaseManager.SubAreaOfMap(CratereMinus));
        var fight = Combat(CratereMinus, GrozillaSomnambule);
        await Remplir(fight);

        var imposes = fight.ChallengesFixed.Select(d => d.Item1).ToHashSet();
        Assert.Contains(272, imposes);
        Assert.Subset(new HashSet<int> { 272, 273, 274, 275, 1102 }, imposes);
    }

    [Fact]
    public async Task Grozilla_hors_du_cratere_n_impose_rien()
    {
        var fight = Combat(HorsDuCratere, GrozillaSomnambule);
        await Remplir(fight);
        Assert.DoesNotContain(fight.ChallengesFixed, d => d.Item1 == 272);
    }

    [Fact]
    public void Les_11_gardiens_et_les_16_anomalies_sont_relies()
    {
        var r = GardiensAnomalies.Lire(Paths.ContentFile(GardiensAnomalies.Fichier));
        Assert.True(r.Actif);
        Assert.Equal(11, r.Lieux.Count);
        Assert.Equal(new[] { 5662, 5663, 5673, 5682, 5683, 5684, 5687, 5688, 5755, 5781, 8131 },
            r.Lieux.Values.Select(l => l.Gardien).Order().ToArray());
        Assert.Equal(Anomalies.Count, r.Anomalies.Count);
        Assert.All(Anomalies.All, a => Assert.True(r.Anomalies.ContainsKey(a.SubAreaId), a.SubAreaId.ToString()));

        // Mesuré : l'anomalie 609 mène à 196085762, l'atelier de Noximilien.
        var noximilien = GardiensAnomalies.LieuDe(609);
        Assert.NotNull(noximilien);
        Assert.Equal(Anomalies.ArrivalMap, noximilien!.Entree);
        Assert.Equal(5781, noximilien.Gardien);
        Assert.Equal(196086786, noximilien.Salle);
        // Toutes les cartes des lieux sont de la sous-zone 916.
        Assert.All(r.Lieux.Values, l =>
        {
            Assert.Equal(916, DatabaseManager.SubAreaOfMap(l.Entree));
            Assert.Equal(916, DatabaseManager.SubAreaOfMap(l.Salle));
        });
    }

    [Fact]
    public void Poser_met_chaque_gardien_dans_sa_salle_une_seule_fois()
    {
        var r = GardiensAnomalies.Lire(Paths.ContentFile(GardiensAnomalies.Fichier));
        var poses = new List<(long Carte, int Premier)>();
        bool Present(long c, int m) => poses.Contains((c, m));
        bool Poser(long c, List<(int Monstre, int Grade)> membres) { poses.Add((c, membres[0].Monstre)); return true; }

        int premiere = GardiensAnomalies.PoserCeQuiManque(r, Present, Poser);
        int seconde = GardiensAnomalies.PoserCeQuiManque(r, Present, Poser);

        int avecSalle = r.Lieux.Values.Count(l => l.Salle != l.Entree);
        Assert.Equal(11 + avecSalle, premiere);
        Assert.Equal(0, seconde);
        Assert.Contains((196086786L, 5781), poses);
        Assert.Contains((196085762L, 5887), poses);
    }

    [Fact]
    public async Task Contre_un_gardien_dans_sa_salle_ses_trois_defis_s_imposent()
    {
        var r = GardiensAnomalies.Lire(Paths.ContentFile(GardiensAnomalies.Fichier));
        foreach (var lieu in r.Lieux.Values)
        {
            var fight = Combat(lieu.Salle, lieu.Gardien);
            await Remplir(fight);
            Assert.Equal(3, fight.ChallengesFixed.Count(d => Challenges.Get(d.Item1)?.Monsters.Contains(lieu.Gardien) == true));
        }
    }

    private static FightInstance Combat(long carte, params int[] monstres)
    {
        var fight = new FightInstance(1, carte);
        fight.AddPlayer(new Fighter { Id = 9_900_273, TeamId = 0, CellId = 300, MaxHP = 100, CurrentHP = 100 });
        for (int i = 0; i < monstres.Length; i++)
        {
            fight.AddOpponent(new Fighter
            {
                Id = -1 - i, TeamId = 1, CellId = 200 + i, MaxHP = 100, CurrentHP = 100,
                IsMonster = true, MonsterId = monstres[i],
            });
        }
        return fight;
    }

    private static Task Remplir(FightInstance fight) => ChallengeHandler.FillAsync(null!, fight);

    // D1b-302 : « Vaincre Grozilla Somnambule » (EM>3295,0,d, succès 945) se compte dans le Cratère Minus.
    [Fact]
    public void Grozilla_battu_dans_le_cratere_compte_comme_battu_en_donjon()
    {
        Assert.Equal(771, DatabaseManager.SubAreaOfMap(CratereMinus));
        VictoireSucces Battre(long carte, int monstre)
        {
            var combat = new FightInstance(302, carte) { RoleplayMapId = carte };
            combat.Rojo.Add(new Fighter { Id = -1, IsMonster = true, MonsterId = monstre, Level = 150 });
            return ServiceSucces.Victoire(combat, 1, 100);
        }

        var dansLeCratere = Battre(CratereMinus, GrozillaSomnambule);
        Assert.True(dansLeCratere.EnDonjon);
        Assert.Equal(1, ComptageCombat.Compter(dansLeCratere)[(AchievementCounters.BeatenInDungeon, GrozillaSomnambule)]);

        Assert.False(Battre(CratereMinus, 3150).EnDonjon);              // un autre monstre du cratère
        Assert.False(Battre(HorsDuCratere, GrozillaSomnambule).EnDonjon);
    }
}
