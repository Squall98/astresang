using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Defis;

[Collection("Réglages du serveur")]
public sealed class DefisHorsDonjonTests
{
    private const long Akwadala = 204997120;
    private const long SalleAvantChadalid = 152829952;
    private const long SalleDeChadalid = 152834048;
    private const int Kuapa = 6203;
    private const int Chadalid = 4051;
    private const int DefiKuapa = 451;
    private const int MutinerieKuapa = 452;
    private const int Solo = 1921;

    public DefisHorsDonjonTests()
    {
        if (!DungeonManager.IsLoaded) DungeonManager.Initialize();
        Challenges.Initialize();
    }

    [Fact]
    public void Le_catalogue_delimite_les_89_defis()
    {
        using var catalogue = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("retos_3.6.10.10.json")));
        var defis = catalogue.RootElement.GetProperty("retos").EnumerateObject()
            .Select(entry => Challenges.Get(int.Parse(entry.Name))!).ToArray();
        var vises = defis.Where(defi => defi.ImponibleFueraDeMazmorra).ToArray();

        Assert.Equal(89, vises.Length);
        Assert.Equal(56, vises.Count(defi => defi.Category == 4));
        Assert.Equal(33, vises.Count(defi => defi.Category == 9));
        Assert.All(vises, defi => Assert.DoesNotContain("Gm=d", defi.Activation));
        // D1b-233n : 763 (Élémentaire de l'anomalie) suit le 20 ; les 89 sont surveillés.
        Assert.All(vises, defi => Assert.True(ChallengeWatcher.SabeVigilar(defi.Id), defi.Id.ToString()));
    }

    [Fact]
    public async Task A_Akwadala_le_defi_est_impose_une_fois_si_le_monstre_est_present()
    {
        Assert.True(ReglagesServeur.Booleen(ReglagesDefis.ImposesHorsDonjon));
        Assert.False(DungeonManager.IsRoom(Akwadala));
        var session = GameSession.SinSocket();
        // La carte de la session peut déjà être celle de l'arène.
        session.State.MapId = SalleDeChadalid;
        using var contexte = SessionContext.Push(session);
        var fight = Combat(Akwadala, Kuapa);

        await Remplir(fight);
        await Remplir(fight);

        Assert.Equal((DefiKuapa, 0, 0), Assert.Single(fight.ChallengesFixed, d => d.Item1 == DefiKuapa));
        var autre = Combat(Akwadala, Chadalid);
        await Remplir(autre);
        Assert.DoesNotContain(autre.ChallengesFixed, d => d.Item1 == DefiKuapa);
    }

    [Theory]
    [InlineData(Akwadala, false)]
    [InlineData(SalleAvantChadalid, false)]
    [InlineData(SalleDeChadalid, true)]
    public async Task Solo_reste_reserve_a_la_salle_du_boss(long carte, bool impose)
    {
        var fight = Combat(carte, Chadalid, Kuapa);
        await Remplir(fight);

        Assert.Equal(impose, fight.ChallengesFixed.Any(d => d.Item1 == Solo));
        if (carte == SalleAvantChadalid) Assert.Empty(fight.ChallengesFixed);
    }

    [Fact]
    public async Task Le_reglage_coupe_retablit_l_imposition_en_salle_de_boss_seulement()
    {
        var avant = ReglagesServeur.Actuel;
        var reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly),
            null, Profil.Developpement);
        ReglagesServeur.Remplacer(reglages);
        try
        {
            Assert.True(reglages.Changer(ReglagesDefis.ImposesHorsDonjon, "false", "test").Ok);
            var dehors = Combat(Akwadala, Kuapa);
            var boss = Combat(SalleDeChadalid, Chadalid);
            await Remplir(dehors);
            await Remplir(boss);

            Assert.Empty(dehors.ChallengesFixed);
            Assert.Contains(boss.ChallengesFixed, d => d.Item1 == Solo);
        }
        finally
        {
            ReglagesServeur.Remplacer(avant);
        }
    }

    [Theory]
    [InlineData(false, 2, false)]
    [InlineData(true, 1, false)]
    [InlineData(true, 2, true)]
    public async Task La_mutinerie_demande_un_allie_avec_Reverence_et_deux_ennemis(
        bool reverence, int ennemis, bool impose)
    {
        var fight = Combat(Akwadala, Enumerable.Repeat(Kuapa, ennemis).ToArray());
        var session = GameSession.SinSocket();
        session.State.CharacterId = fight.Azul.First().Id;
        if (reverence) session.State.ChosenSpells[SpellTable.CleDeSortAppris(16740)] = 16740;
        using var contexte = SessionContext.Push(session);

        await Remplir(fight);
        Assert.Equal(impose, fight.ChallengesFixed.Any(d => d.Item1 == MutinerieKuapa));
    }

    [Fact]
    public async Task Les_defis_de_Gorgouille_sont_imposes_dans_son_anomalie()
    {
        Assert.NotEqual(0L, Anomalies.ArrivalMap);
        var fight = Combat(Anomalies.ArrivalMap, 5781);
        await Remplir(fight);

        Assert.Equal(new[] { 772, 773, 774 }, fight.ChallengesFixed.Select(d => d.Item1).Order().ToArray());
    }

    [Fact]
    public async Task Le_defi_487_exclut_Founoroshi_et_le_488_demande_une_condition_encore_inconnue()
    {
        const long Feudala = 206045185;
        const int Firefoux = 6251;
        const int Founoroshi = 6249;
        var sansBoss = Combat(Feudala, Firefoux, Firefoux);
        var avecBoss = Combat(Feudala, Firefoux, Founoroshi);

        await Remplir(sansBoss);
        await Remplir(avecBoss);

        Assert.Contains(sansBoss.ChallengesFixed, d => d.Item1 == 487);
        Assert.DoesNotContain(avecBoss.ChallengesFixed, d => d.Item1 == 487);
        Assert.DoesNotContain(sansBoss.ChallengesFixed, d => d.Item1 == 488);
    }

    private static FightInstance Combat(long carte, params int[] monstres)
    {
        var fight = new FightInstance(1, carte);
        fight.AddPlayer(new Fighter { Id = 9_900_123, TeamId = 0, CellId = 300, MaxHP = 100, CurrentHP = 100 });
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

    // Aucun défi normal à choisir ni client destinataire dans ces combats de test.
    private static Task Remplir(FightInstance fight) => ChallengeHandler.FillAsync(null!, fight);
}
