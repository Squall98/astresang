using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.Server.Securite.Controles;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Petits correctifs du monde (D1a-44) : récompenses de quête, réapparition des groupes et des
/// archimonstres, bonus des Songes, contrôles (porte, achat, vitesse), import des passages.
/// </summary>
public sealed class CorrectifsMondeTests
{
    private static string Source(string fichier)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
        return File.ReadAllText(Path.Combine(d!.FullName, "Astresang.Server", fichier));
    }

    // ─── Quêtes : la formule du jeu (lg.nza / lg.nzd) ───────────────────────────────

    [Theory]
    [InlineData(70, 70, 201600)]   // (2·70+100)² · 70 / 20
    [InlineData(10, 70, 7200)]     // en dessous : au niveau du joueur
    [InlineData(100, 70, 375480)]  // au-dessus : 30 % au niveau de l'étape + 70 % au niveau plafonné (≤ 1,5 × 70)
    public void L_experience_de_quete_suit_la_formule_du_jeu(int joueur, int etape, long attendu)
    {
        Assert.Equal(attendu, QuestRewardFormula.Experience(joueur, etape, 1, 1));
    }

    [Fact]
    public void L_experience_compte_le_ratio_la_duree_et_le_plafond_de_200()
    {
        Assert.Equal(201600 / 2, QuestRewardFormula.Experience(70, 70, 1, 0.5));
        Assert.Equal(QuestRewardFormula.Experience(200, 200, 2, 1), QuestRewardFormula.Experience(230, 200, 2, 1));
    }

    [Fact]
    public void Les_kamas_de_quete_suivent_la_formule_du_jeu()
    {
        Assert.Equal(6280, QuestRewardFormula.Kamas(10, 70, 1, 1, scalesWithPlayer: false));   // 70² + 20·70 − 20
        Assert.Equal(280, QuestRewardFormula.Kamas(10, 70, 1, 1, scalesWithPlayer: true));     // 10² + 20·10 − 20
    }

    [Fact]
    public void Une_seule_recompense_celle_de_la_tranche_du_niveau()
    {
        var etape = new QuestStep
        {
            Rewards = new[]
            {
                new QuestReward { Id = 1, LevelMin = 1, LevelMax = 50 },
                new QuestReward { Id = 2, LevelMin = 51, LevelMax = 100 },
                new QuestReward { Id = 3 },
            },
        };
        Assert.Equal(1, Astresang.Server.Managers.Quests.RewardFor(etape, 20)!.Id);
        Assert.Equal(2, Astresang.Server.Managers.Quests.RewardFor(etape, 70)!.Id);
        Assert.Equal(3, Astresang.Server.Managers.Quests.RewardFor(etape, 150)!.Id);
    }

    [Fact]
    public void Le_catalogue_lit_tranches_duree_et_kamas_au_niveau_du_joueur()
    {
        var livre = new QuestCatalogue();
        var etapes = livre.All().SelectMany(q => q.Steps).ToList();
        Assert.Contains(etapes, s => s.Duration > 0);
        Assert.Contains(etapes.SelectMany(s => s.Rewards), r => r.LevelMin > 0 && r.LevelMax > 0);
        Assert.Contains(etapes.SelectMany(s => s.Rewards), r => r.KamasScale);
    }

    // ─── Monstres ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Un_groupe_battu_revient_au_bout_de_3_heures_par_defaut()
    {
        Assert.Equal(180, ReglagesServeur.Actuel.Entier(ReglagesMonstres.Reaparicion));
        string code = Source("Handlers/FightRewards.cs");
        Assert.Contains("MobSpawnManager.GrupoVencido(fight.RoleplayMapId, grupoMuerto)", code);
        Assert.DoesNotContain(": MobSpawnManager.RespawnOneGroup(fight.RoleplayMapId)", code);
    }

    [Fact]
    public void La_reapparition_applique_les_regles_des_archimonstres_et_libere_la_place()
    {
        string code = Source("Managers/MobSpawnManager.cs");
        int i = code.IndexOf("public static MobGroup? RespawnOneGroup", StringComparison.Ordinal);
        Assert.Contains("AplicarArchimonstruos(mapId, group)", code.Substring(i, 1600));
        Assert.Contains("Archimonsters.Release(mapId)", code);
    }

    // ─── Songes ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Le_bonus_du_songe_s_ajoute_a_celui_des_defis()
    {
        // Sans appeler Dreams.IsDreamMap ici : il garde en cache la liste des cartes au premier
        // appel, et un appel avant le chargement des Songes faussait les tests des Songes.
        string code = Source("Handlers/FightRewards.cs");
        Assert.Contains("int extraDelSueno = ExtraDelSueno(fight.RoleplayMapId, GameState.CharacterId)", code);
        Assert.Contains("DefisXp = retos.Xp + extraDelSueno", code);
        Assert.Contains("DefisButin = retos.Butin + extraDelSueno", code);
        Assert.Contains("sueno.Bonus > 0 ? sueno.Bonus : Managers.Dreams.BonusOf(sueno.Dificultad)", code);
    }

    // ─── Contrôles ────────────────────────────────────────────────────────────────

    [Fact]
    public void Une_porte_de_donjon_demande_une_conversation_ouverte()
    {
        Assert.False(ControleDialogue.PorteDeDonjon(0, 12345).Accepte);
        Assert.True(ControleDialogue.PorteDeDonjon(800, 12345).Accepte);
        Assert.Contains("ControleDialogue.PorteDeDonjon(conQuienHabla, reply)", Source("Handlers/NpcHandler.cs"));
    }

    [Fact]
    public void Un_achat_par_dialogue_demande_la_phrase_du_PNJ()
    {
        Assert.False(ControleDialogue.Achat(0, true, 7).Accepte);
        Assert.False(ControleDialogue.Achat(800, false, 7).Accepte);
        Assert.True(ControleDialogue.Achat(800, true, 7).Accepte);
    }

    [Fact]
    public void Un_achat_qui_n_arrive_pas_est_rembourse()
    {
        string code = Source("Handlers/NpcHandler.cs");
        int i = code.IndexOf("private static async Task ComprarAsync", StringComparison.Ordinal);
        Assert.Contains("GameState.Kamas += choice.BuysPrice", code.Substring(i, 3000));
    }

    [Fact]
    public void La_marche_trop_rapide_est_refusee()
    {
        var t0 = new DateTime(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(ControleMarche.Vitesse(t0, 10, t0.AddMilliseconds(300), 60).Accepte);   // 10 cases en 0,3 s
        Assert.True(ControleMarche.Vitesse(t0, 10, t0.AddMilliseconds(1500), 60).Accepte);   // allure normale
        Assert.True(ControleMarche.Vitesse(t0, 10, t0.AddMilliseconds(1), 0).Accepte);       // contrôle coupé
        Assert.True(ControleMarche.Vitesse(null, 10, t0, 60).Accepte);                       // premier pas
    }

    [Fact]
    public void La_longueur_d_un_chemin_compte_les_cases_entre_points_cles()
    {
        // 300 → 302 : deux pas sur la même ligne de la grille (deux cases).
        Assert.Equal(2, ControleMarche.Longueur(new[] { 300, 302 }));
        Assert.Equal(0, ControleMarche.Longueur(new[] { 300 }));
    }

    // ─── Passages entre cartes ────────────────────────────────────────────────────

    [Fact]
    public void Sans_cartes_chargees_l_import_des_passages_ne_reecrit_rien()
    {
        string code = Source("Managers/TeleportManager.cs");
        int i = code.IndexOf("private static void ImportIfAvailable()", StringComparison.Ordinal);
        Assert.Contains("if (!MapManager.HayMapas)", code.Substring(i, 900));
    }
}
