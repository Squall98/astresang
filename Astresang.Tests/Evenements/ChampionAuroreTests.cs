using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Evenements;

/// <summary>Le Champion de l'Aurore Pourpre (étape D1b-274b) : plus jamais imbattable seul.</summary>
public sealed class ChampionAuroreTests
{
    private const long Salle = 196083714;

    private static (FightInstance Combat, Fighter Champion, Fighter[] Chronos) Combat(int chronomorphes)
    {
        var combat = new FightInstance(274, Salle);
        combat.AddPlayer(new Fighter { Id = 9_900_274, TeamId = 0, CellId = 300, MaxHP = 100, CurrentHP = 100, Initiative = 5000 });
        var champion = new Fighter { Id = -1, TeamId = 1, CellId = 200, IsMonster = true, MonsterId = ChampionAurore.Champion, MaxHP = 1000, CurrentHP = 1000 };
        combat.AddOpponent(champion);
        champion.Buffs.PonerEstado(ChampionAurore.Invulnerable);
        var chronos = Enumerable.Range(0, chronomorphes).Select(i =>
        {
            var c = new Fighter { Id = -2 - i, TeamId = 1, CellId = 210 + i, IsMonster = true, MonsterId = 5887, MaxHP = 500, CurrentHP = 500 };
            combat.AddOpponent(c);
            c.Buffs.PonerEstado(ChampionAurore.Invulnerable);
            return c;
        }).ToArray();
        return (combat, champion, chronos);
    }

    [Fact]
    public void Seul_il_perd_son_invulnerable()
    {
        var (combat, champion, _) = Combat(0);
        Assert.Single(ChampionAurore.Appliquer(combat));
        Assert.False(champion.Buffs.TieneEstado(ChampionAurore.Invulnerable));
        Assert.Empty(ChampionAurore.Appliquer(combat));
    }

    [Fact]
    public void Tant_qu_un_allie_est_invulnerable_il_le_reste()
    {
        var (combat, champion, chronos) = Combat(4);
        chronos[0].Buffs.QuitarEstado(ChampionAurore.Invulnerable);
        chronos[1].Buffs.QuitarEstado(ChampionAurore.Invulnerable);
        chronos[2].Buffs.QuitarEstado(ChampionAurore.Invulnerable);
        Assert.Empty(ChampionAurore.Appliquer(combat));
        Assert.True(champion.Buffs.TieneEstado(ChampionAurore.Invulnerable));

        chronos[3].Buffs.QuitarEstado(ChampionAurore.Invulnerable);
        Assert.Single(ChampionAurore.Appliquer(combat));
        Assert.False(champion.Buffs.TieneEstado(ChampionAurore.Invulnerable));
    }

    [Fact]
    public void Ses_allies_morts_ne_le_protegent_plus()
    {
        var (combat, champion, chronos) = Combat(2);
        chronos[0].CurrentHP = 0;
        Assert.Empty(ChampionAurore.Appliquer(combat));
        chronos[1].CurrentHP = 0;
        Assert.Single(ChampionAurore.Appliquer(combat));
        Assert.False(champion.Buffs.TieneEstado(ChampionAurore.Invulnerable));
    }

    [Fact]
    public void Un_autre_monstre_seul_garde_son_invulnerable()
    {
        var combat = new FightInstance(275, Salle);
        combat.AddPlayer(new Fighter { Id = 9_900_275, TeamId = 0, CellId = 300, MaxHP = 100, CurrentHP = 100 });
        var autre = new Fighter { Id = -1, TeamId = 1, CellId = 200, IsMonster = true, MonsterId = 5887, MaxHP = 500, CurrentHP = 500 };
        combat.AddOpponent(autre);
        autre.Buffs.PonerEstado(ChampionAurore.Invulnerable);
        Assert.Empty(ChampionAurore.Appliquer(combat));
        Assert.True(autre.Buffs.TieneEstado(ChampionAurore.Invulnerable));
    }

    [Fact]
    public void Le_reglage_pose_le_Champion_avec_ses_quatre_Chronomorphes()
    {
        var r = GardiensAnomalies.Lire(Paths.ContentFile(GardiensAnomalies.Fichier));
        Assert.Equal(ChampionAurore.Champion, r.GardienEnGroupe);
        var groupe = GardiensAnomalies.GroupesVoulus(r).Single(g => g.Carte == Salle);
        Assert.Equal(ChampionAurore.Champion, groupe.Membres[0].Monstre);
        Assert.Equal(5, groupe.Membres.Count);
        Assert.All(groupe.Membres.Skip(1), m => Assert.Contains(m.Monstre, new[] { 5887, 5888, 5889 }));
        // Les autres gardiens restent seuls, sauf Julith (D1b-275e).
        Assert.All(GardiensAnomalies.GroupesVoulus(r).Where(g => g.Quoi.StartsWith("gardien") && g.Carte != Salle
                                                                 && g.Membres[0].Monstre != Julith),
            g => Assert.Single(g.Membres));
    }

    private const int Julith = 5663;
    private const long SalleBrakmar = 196085760;

    [Fact]
    public void Le_reglage_pose_Julith_avec_ses_quatre_Chronomorphes()
    {
        var r = GardiensAnomalies.Lire(Paths.ContentFile(GardiensAnomalies.Fichier));
        var groupe = GardiensAnomalies.GroupesVoulus(r).Single(g => g.Carte == SalleBrakmar);
        Assert.Equal(Julith, groupe.Membres[0].Monstre);
        Assert.Equal(5, groupe.Membres.Count);
        Assert.All(groupe.Membres.Skip(1), m => Assert.Contains(m.Monstre, new[] { 5887, 5888, 5889 }));
    }

    [Fact]
    public void Groupe_de_Julith_eteint_elle_revient_seule()
    {
        string texte = File.ReadAllText(Paths.ContentFile(GardiensAnomalies.Fichier));
        int i = texte.IndexOf("\"groupes_gardiens\"");
        int j = texte.IndexOf("\"actif\": true", i);
        string eteint = texte.Substring(0, j) + "\"actif\": false" + texte.Substring(j + "\"actif\": true".Length);
        string chemin = Path.Combine(Path.GetTempPath(), "gardiens-275e-" + System.Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(chemin, eteint);
        try
        {
            var r = GardiensAnomalies.Lire(chemin);
            Assert.Single(GardiensAnomalies.GroupesVoulus(r).Single(g => g.Carte == SalleBrakmar).Membres);
            // Le Champion garde les siens.
            Assert.Equal(5, GardiensAnomalies.GroupesVoulus(r).Single(g => g.Carte == Salle).Membres.Count);
        }
        finally { File.Delete(chemin); }
    }

    [Fact]
    public void Reglage_eteint_le_Champion_revient_seul()
    {
        string texte = File.ReadAllText(Paths.ContentFile(GardiensAnomalies.Fichier));
        int i = texte.IndexOf("\"champion_groupe\"");
        int j = texte.IndexOf("\"actif\": true", i);
        string eteint = texte.Substring(0, j) + "\"actif\": false" + texte.Substring(j + "\"actif\": true".Length);
        string chemin = Path.Combine(Path.GetTempPath(), "gardiens-274b-" + System.Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(chemin, eteint);
        try
        {
            var r = GardiensAnomalies.Lire(chemin);
            Assert.Equal(0, r.GardienEnGroupe);
            Assert.Single(GardiensAnomalies.GroupesVoulus(r).Single(g => g.Carte == Salle).Membres);
        }
        finally { File.Delete(chemin); }
    }
}
