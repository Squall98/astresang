using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.CombatsGroupe;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-216 (DV.166) : les niveaux Oméga ouverts, comme l'officiel Dofus 3. Au-delà du 200 : XP selon la
/// table du client, aucun capital ni vie en plus, +5 pods et +1 place à l'HDV par niveau Oméga ; pour les règles
/// qui se lisent sur le niveau (partage d'XP, écart de guilde, tranches de taux), un Oméga compte comme un 200.
/// </summary>
[Collection("Réglages du serveur")]
public sealed class NiveauxOmegaTests : System.IDisposable
{
    public NiveauxOmegaTests()
        => ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));

    public void Dispose() => ReglagesServeur.Remplacer(null);

    // ─── Le niveau maximum ───

    [Fact]
    public void Le_reglage_part_au_dernier_niveau_de_la_table_du_client()
    {
        Assert.Equal("1889", ReglagesServeur.Valeur("niveau.maximum"));
        Assert.True(ExperienceTable.IsLoaded, "table d'expérience du client introuvable");
        Assert.Equal(1889, ExperienceTable.MaxLevel);
        Assert.Equal(1889, Experiencia.NiveauMaximum);
    }

    [Fact]
    public void Level_300_est_accepte_avec_le_capital_du_200()
    {
        // .level et le panel refusent seulement au-delà de Experiencia.NiveauMaximum.
        Assert.True(300 <= Experiencia.NiveauMaximum);
        Assert.Equal(995, CapitalCaracteristiques.DuNiveau(300));
        Assert.Equal(995, CapitalCaracteristiques.DuNiveau(200));
        Assert.Equal(0, CapitalCaracteristiques.Gagne(200, 300));
    }

    [Fact]
    public void L_xp_omega_suit_la_table_officielle()
    {
        // Officiel : Oméga 1 à 50 000 000 d'XP au-delà du 200, puis +1 % par niveau.
        Assert.Equal(50_000_000L, ExperienceTable.LevelFloor(201) - ExperienceTable.LevelFloor(200));
        Assert.Equal(50_500_000L, ExperienceTable.LevelFloor(202) - ExperienceTable.LevelFloor(201));
    }

    [Fact]
    public void L_xp_de_combat_fait_passer_de_200_a_201_sans_capital()
    {
        var etat = new SessionState
        {
            CharacterLevel = 200,
            Experience = ExperienceTable.LevelFloor(200),
            CharacterRemainingPoints = 3,
        };
        var gain = Experiencia.Calculer(etat, 50_000_000);
        Assert.Equal(50_000_000L, gain.Quantite);
        Assert.Equal(201, gain.Niveau);
        Assert.Equal(3, gain.Points);          // pas de capital au-delà du 200
        Assert.Equal(0, gain.VieManquante);    // un niveau gagné : vie pleine, comme avant

        Experiencia.Appliquer(etat, gain);
        var suite = Experiencia.Calculer(etat, 1_000_000_000);
        Assert.True(suite.Niveau > 201);
        Assert.Equal(3, suite.Points);
    }

    [Fact]
    public void Au_reglage_200_l_xp_s_arrete_toujours_au_200()
    {
        Assert.True(ReglagesServeur.Actuel.Changer("niveau.maximum", "200", "test").Ok);
        var etat = new SessionState { CharacterLevel = 200, Experience = ExperienceTable.LevelFloor(200) };
        var gain = Experiencia.Calculer(etat, 50_000_000);
        Assert.Equal(0L, gain.Quantite);
        Assert.Equal(200, gain.Niveau);
    }

    // ─── Ce que donne un niveau Oméga ───

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(200, 0, 200)]
    [InlineData(201, 1, 200)]
    [InlineData(300, 100, 200)]
    [InlineData(1889, 1689, 200)]
    public void Le_niveau_omega_et_le_niveau_de_jeu(int niveau, int omega, int deJeu)
    {
        Assert.Equal(omega, NiveauxOmega.Omega(niveau));
        Assert.Equal(deJeu, NiveauxOmega.NiveauDeJeu(niveau));
    }

    [Fact]
    public void Omega_100_donne_500_pods_le_plus_500_de_la_fenetre()
    {
        Assert.Equal(500, NiveauxOmega.Pods(300));
        Assert.Equal(0, NiveauxOmega.Pods(200));
        Assert.Equal(PodsPersonnage.Max(40, 0) + 500, PodsPersonnage.Max(40, 0, niveau: 300));
        Assert.Equal(PodsPersonnage.Max(40, 0), PodsPersonnage.Max(40, 0, niveau: 200));

        var etat = new SessionState { CharacterLevel = 300, StatStrength = 40 };
        var etat200 = new SessionState { CharacterLevel = 200, StatStrength = 40 };
        Assert.Equal(PodsPersonnage.Max(etat200) + 500, PodsPersonnage.Max(etat));
        Assert.Equal(PodsPersonnage.MaxSansEquipement(etat200) + 500, PodsPersonnage.MaxSansEquipement(etat));
    }

    [Fact]
    public void Les_pods_omega_se_reglent()
    {
        Assert.True(ReglagesServeur.Actuel.Changer(NiveauxOmega.ReglagePods, "0", "test").Ok);
        Assert.Equal(0, NiveauxOmega.Pods(300));
        Assert.True(ReglagesServeur.Actuel.Changer(NiveauxOmega.ReglagePods, "10", "test").Ok);
        Assert.Equal(1000, NiveauxOmega.Pods(300));
    }

    [Fact]
    public void Un_niveau_omega_ne_donne_pas_de_vie()
    {
        Assert.Equal(StatsHandler.VieDeBase(200), StatsHandler.VieDeBase(300));
        Assert.Equal(StatsHandler.VieDeBase(200), StatsHandler.VieDeBase(1889));
        Assert.Equal(50 + 5 * 199, StatsHandler.VieDeBase(199));
        var copie = Astresang.Server.Network.FightProtocol.IllusionSheet(300).Single(c => c.Characteristic == 0);
        Assert.Equal(StatsHandler.VieDeBase(200), copie.Base);
    }

    [Fact]
    public void Une_place_d_hdv_par_niveau_omega()
    {
        Assert.Equal(400, ServiceHdv.Places(200));
        Assert.Equal(500, ServiceHdv.Places(300));   // avant : 600 (2 par niveau sans fin)
        Assert.Equal(20, ServiceHdv.Places(10));
    }

    // ─── Les règles qui se lisent sur le niveau ───

    [Fact]
    public void Les_tranches_de_taux_valent_pour_l_omega()
    {
        Assert.Equal(2m, ReglagesTaux.FacteurDe("1-49:3;50-200:2", 300));
        Assert.Equal(3m, ReglagesTaux.FacteurDe("1-49:3;50-200:2", 10));
        // Une tranche écrite pour l'Oméga passe avant.
        Assert.Equal(1.5m, ReglagesTaux.FacteurDe("1-49:3;50-200:2;201-1889:1.5", 300));
        // Hors de tout, comme avant.
        Assert.Equal(1m, ReglagesTaux.FacteurDe("1-49:3", 120));
        Assert.Equal(1m, ReglagesTaux.FacteurDe("1-49:3", 300));
    }

    [Fact]
    public void L_ecart_de_guilde_compte_un_omega_comme_un_200()
    {
        var r = new ReglesXpGuilde();
        Assert.Equal(r.PartRecue(1000, 200, 20), r.PartRecue(1000, 1200, 20));
        Assert.Equal(r.PartRecue(1000, 200, 1), r.PartRecue(1000, 300, 1));
    }

    [Fact]
    public void Le_partage_d_xp_compte_un_omega_comme_un_200()
    {
        Assert.Equal(CombatsGroupe.PartDeXp(200, new[] { 200, 200 }), CombatsGroupe.PartDeXp(1200, new[] { 1200, 200 }), 9);
        Assert.Equal(CombatsGroupe.PartDeXp(100, new[] { 200, 100 }), CombatsGroupe.PartDeXp(100, new[] { 1200, 100 }), 9);
        Assert.Equal(2, CombatsGroupe.Comptes(new[] { 1200, 100 }));
    }
}
