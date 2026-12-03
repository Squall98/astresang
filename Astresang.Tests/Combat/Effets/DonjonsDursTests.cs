using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Combat.Effets;

/// <summary>
/// D1b-314 : les boss des 10 donjons durs comparés au client (world.db). Chaque maillon que le client écrit
/// (un monstre sous un état lance le sort qui fait avancer la mécanique) doit être lancé par l'IA du serveur.
/// </summary>
[Collection("MapManager")]
public sealed class DonjonsDursTests
{
    private const int Centre = 300;
    private readonly ITestOutputHelper sortie;
    public DonjonsDursTests(ITestOutputHelper sortie) => this.sortie = sortie;

    private static int CellAt(int from, int distance)
        => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(from, c) == distance);

    /// <summary>Le monstre, sous les états donnés, collé à un joueur (ou à une invocation du joueur) : quel sort lance-t-il ?</summary>
    private System.Collections.Generic.List<int> Tour = new();

    private int? Choix(int monstre, int[] etats, bool cibleInvocation = false, int pa = 0, int allieInvoque = 0, int distanceAllie = 4, int attendu = 0)
    {
        MobSpawnManager.EnsureMonsterData();
        var groupe = MobSpawnManager.ComposeOffMap(new[] { (monstre, 5) })!;
        var m = FightHandler.BuildMonsterFighter(groupe.Members[0], -1, Centre);
        if (pa > 0) m.CurrentAP = pa;
        foreach (int e in etats) m.Buffs.PonerEstado(e);
        var cible = new Fighter { Id = 1, TeamId = 0, CellId = CellAt(Centre, 1), MaxHP = 5000, CurrentHP = 5000, CurrentAP = 6, CurrentMP = 3, Level = 200 };
        if (cibleInvocation) { cible.Id = -50; cible.IsMonster = true; cible.Invocador = 2; }
        var sorts = FightHandler.TacticsOf(m);
        var tous = new System.Collections.Generic.List<Fighter> { m, cible };
        if (allieInvoque != 0)
        {
            var g2 = MobSpawnManager.ComposeOffMap(new[] { (allieInvoque, 5) })!;
            var a = FightHandler.BuildMonsterFighter(g2.Members[0], -2, CellAt(Centre, distanceAllie));
            a.Invocador = m.Id;
            tous.Add(a);
        }
        // Comme MonsterAi : seuls les sorts que ses états permettent, plusieurs lancers dans le tour.
        var lances = new System.Collections.Generic.List<int>();
        var plateau = new MonsterTactics.Board { Fighters = tous.ToArray() };
        for (int pas = 0; pas < 8; pas++)
        {
            var usable = sorts.Where(s => SpellCriteria.Allows(m, s.Id, s.Grade)).ToList();
            var a = MonsterTactics.Next(plateau, m, usable);
            if (a == null) break;
            lances.Add(a.Spell.Id);
            m.CurrentAP -= a.Spell.Cost;
            m.LanzadosEsteTurno[a.Spell.Id] = m.LanzadosEsteTurno.TryGetValue(a.Spell.Id, out int n) ? n + 1 : 1;
            if (a.Spell.EndsTurn) break;
        }
        sortie.WriteLine($"{monstre} sous [{string.Join(",", etats)}] : sorts [{string.Join(",", sorts.Select(s => s.Id))}] -> {string.Join(",", lances)}");
        Tour = lances;
        return lances.FirstOrDefault(id => attendu == 0 || id == attendu) is int x && x != 0 ? x : null;
    }

    [Theory]
    [InlineData(423, 34, 1106)]   // Kralamoure : Vulnérabilité de la Tourbière (1077 de 900 sur lui)
    [InlineData(1090, 33, 1099)]
    [InlineData(1091, 32, 1098)]
    [InlineData(1092, 31, 1097)]
    public void Kralamoure_chaque_maillon_part(int monstre, int etat, int sort)
        => Assert.Equal(sort, Choix(monstre, new[] { etat }, attendu: sort));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Le_tentacule_primaire_gobe_ce_qui_est_colle(bool invocation)
        => Assert.Equal(1096, Choix(424, new int[0], cibleInvocation: invocation, pa: 6, attendu: 1096));

    [Theory]
    [InlineData(30, 1075)]
    [InlineData(29, 1076)]
    public void Kimbo_passe_son_etat_au_disciple(int etat, int sort)
        => Assert.Equal(sort, Choix(1045, new[] { etat }, allieInvoque: 1088, attendu: sort));

    [Theory]
    [InlineData(30, 1072)]
    [InlineData(29, 1073)]
    public void Le_disciple_pose_le_damier(int etat, int sort)
        => Assert.Equal(sort, Choix(1088, new[] { etat }, attendu: sort));

    /// <summary>Sonde (D1b-314) : chaque monstre des 10 donjons, sans état puis sous chaque état de ses critères.</summary>
    [Fact(Skip = "sonde manuelle (D1b-314) : la lancer seule, elle écrit les sorts jamais lancés")]
    public void Sonde_des_boss()
    {
        int[] monstres = { 1045, 1088, 423, 424, 5100, 107, 7219, 7906, 7785, 7781, 7782, 7783, 7784, 7778, 7802, 7804, 7805, 7806, 7807, 7896, 7897, 7863, 7860, 7861, 7862, 7869 };
        foreach (int mo in monstres)
        {
            MobSpawnManager.EnsureMonsterData();
            var g = MobSpawnManager.ComposeOffMap(new[] { (mo, 5) });
            if (g == null) { sortie.WriteLine($"{mo} : introuvable"); continue; }
            var m0 = FightHandler.BuildMonsterFighter(g.Members[0], -1, Centre);
            var sorts = FightHandler.TacticsOf(m0);
            var etats = new System.Collections.Generic.SortedSet<int>();
            foreach (var sp in sorts)
                foreach (System.Text.RegularExpressions.Match x in System.Text.RegularExpressions.Regex.Matches(SpellCriteria.Of(sp.Id, sp.Grade), @"HS[=!](\d+)"))
                    etats.Add(int.Parse(x.Groups[1].Value));
            var vus = new System.Collections.Generic.HashSet<int>();
            foreach (var e in new[] { 0 }.Concat(etats))
            {
                Choix(mo, e == 0 ? new int[0] : new[] { e });
                vus.UnionWith(Tour);
                Choix(mo, e == 0 ? new int[0] : new[] { e }, cibleInvocation: true);
                vus.UnionWith(Tour);
            }
            var jamais = sorts.Where(sp => !vus.Contains(sp.Id)).Select(sp => $"{sp.Id}({SpellCriteria.Of(sp.Id, sp.Grade)};c{sp.Cost};u{sp.Utility};b{sp.Buff};po{sp.MinRange}-{sp.MaxRange};allie{sp.OnlyAlly})");
            sortie.WriteLine($"== {mo} : jamais lancés : {string.Join(" ", jamais)}");
        }
    }
}
