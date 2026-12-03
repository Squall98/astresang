using System.Text.Json;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Securite.Controles;
using Astresang.World.Maps;
using Xunit;
using Ressource = Astresang.Server.Managers.Resources.Resource;

namespace Astresang.Tests.Securite.Controles;

/// <summary>
/// Étape D1b-81 : la distance de récolte. Un test par cas : la récolte de trop loin est refusée
/// (« [Triche] Récolte »), et chaque récolte honnête passe toujours : case voisine, ressource sans
/// case marchable à côté (depuis la plus proche), pêche depuis la rive (portée 10), contrôle éteint.
/// </summary>
[Collection("Réglages du serveur")]
public sealed class DistanceRecolteTests : IDisposable
{
    private static readonly (int X, int Y) Centre = MapGeometry.CellToPoint(300);
    private const long CarteSansDonnees = 990000001;   // aucune liste de marche : tout est marchable

    private readonly ServiceReglages _reglages;

    public DistanceRecolteTests()
    {
        _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
        ReglagesServeur.Remplacer(_reglages);
    }

    public void Dispose() => ReglagesServeur.Remplacer(null);

    private static int C(int dx, int dy)
    {
        int cell = MapGeometry.PointToCell(Centre.X + dx, Centre.Y + dy);
        Assert.True(cell >= 0, $"Pas de case en ({dx},{dy}) autour de 300.");
        return cell;
    }

    private static Func<int, bool> Tout => c => MapGeometry.IsValid(c);

    /// <summary>Marchable seulement à <paramref name="loin"/> cases ou plus de la ressource.</summary>
    private static Func<int, bool> RienAMoinsDe(int ressource, int loin)
        => c => MapGeometry.IsValid(c) && ControleInteractifs.Ecart(c, ressource) >= loin;

    private static Ressource R(int cell, long carte = CarteSansDonnees)
        => new() { MapId = carte, ElementId = 424242, Cell = cell, SkillId = 0, JobId = 28, ItemId = 289, LevelMin = 1 };

    [Fact]
    public void Ressource_sur_une_case_voisine_acceptee()
    {
        Assert.True(ControleRecolte.APortee(C(0, 0), C(1, 0), Tout, 1).Accepte);
        Assert.True(ControleRecolte.APortee(C(0, 0), C(1, 1), Tout, 1).Accepte);
    }

    [Fact]
    public void Recolte_a_six_cases_avec_une_case_marchable_a_cote_refusee()
    {
        // Le cas trouvé par D1b-52, quand la ressource a une case marchable collée : refusé.
        var v = ControleRecolte.APortee(C(0, 0), C(6, 0), Tout, 1);
        Assert.False(v.Accepte);
        Assert.Contains("6 cases", v.Motif);
        // La marge d'un pas reste acceptée (case du serveur et case du clic peuvent différer d'une).
        Assert.True(ControleRecolte.APortee(C(0, 0), C(2, 0), Tout, 1).Accepte);
        Assert.False(ControleRecolte.APortee(C(0, 0), C(3, 0), Tout, 1).Accepte);
    }

    [Fact]
    public void Ressource_sans_case_marchable_a_cote_acceptee_depuis_la_plus_proche()
    {
        // Comme l'élément 490233 (carte 153879813) : la case marchable la plus proche est à 6 cases.
        int ressource = C(6, 0);
        var marchable = RienAMoinsDe(ressource, 6);
        Assert.True(ControleRecolte.APortee(C(0, 0), ressource, marchable, 1).Accepte);    // 6 : la plus proche
        Assert.True(ControleRecolte.APortee(C(-1, 0), ressource, marchable, 1).Accepte);   // 7 : la marge
        Assert.False(ControleRecolte.APortee(C(-2, 0), ressource, marchable, 1).Accepte);  // 8 : trop loin
    }

    [Fact]
    public void Peche_depuis_la_rive_acceptee_jusqu_a_la_portee_de_la_competence()
    {
        Assert.True(ControleRecolte.APortee(C(0, 0), C(8, 0), Tout, 10).Accepte);
        Assert.True(ControleRecolte.APortee(C(0, 0), C(5, 5), Tout, 10).Accepte);
        Assert.False(ControleRecolte.APortee(C(-3, 0), C(8, 0), Tout, 10).Accepte);        // 11 cases
    }

    [Fact]
    public void Poisson_loin_de_toute_rive_accepte_depuis_la_rive_la_plus_proche()
    {
        // Plus loin que la portée : la case marchable la plus proche (+ marge) décide.
        int poisson = C(8, 0);
        var rive = RienAMoinsDe(poisson, 11);
        Assert.True(ControleRecolte.APortee(C(-3, 0), poisson, rive, 10).Accepte);        // 11
        Assert.True(ControleRecolte.APortee(C(-4, 0), poisson, rive, 10).Accepte);        // 12
        Assert.False(ControleRecolte.APortee(C(-5, 0), poisson, rive, 10).Accepte);       // 13
    }

    [Fact]
    public void La_marge_se_regle()
    {
        int ressource = C(6, 0);
        var marchable = RienAMoinsDe(ressource, 6);
        Assert.False(ControleRecolte.APortee(C(-1, 0), ressource, marchable, 1, marge: 0).Accepte);
        Assert.True(ControleRecolte.APortee(C(-3, 0), ressource, marchable, 1, marge: 3).Accepte);
        Assert.Equal(1, ControleRecolte.Marge);
        Assert.True(_reglages.Changer(ReglagesControles.MargeRecolte, "0", "test").Ok);
        Assert.Equal(0, ControleRecolte.Marge);
    }

    [Fact]
    public void Le_reglage_est_allume_et_l_eteindre_laisse_recolter_de_loin()
    {
        Assert.True(ControleRecolte.Actif);
        Assert.False(ControleRecolte.Juger(CarteSansDonnees, C(0, 0), R(C(6, 0))).Accepte);
        Assert.True(_reglages.Changer(ReglagesControles.DistanceRecolte, "false", "test").Ok);
        Assert.True(ControleRecolte.Juger(CarteSansDonnees, C(0, 0), R(C(6, 0))).Accepte);
        Assert.Contains(_reglages.Dangereux(), d => d.Reglage.Cle == ReglagesControles.DistanceRecolte);
    }

    private static GameSession Session(int cellule)
    {
        var s = GameSession.SinSocket();
        s.BindAccount(4243, 1);
        s.State.CharacterId = 777081;
        s.State.MapId = CarteSansDonnees;
        s.State.CellId = cellule;
        return s;
    }

    [Fact]
    public void Recolte_de_trop_loin_ecrit_la_ligne_Triche_Recolte()
    {
        var session = Session(C(0, 0));
        using (SessionContext.Push(session))
        {
            Assert.False(ControleRecolte.Accepte(CarteSansDonnees, C(0, 0), R(C(6, 0))));
            Assert.True(ControleRecolte.Accepte(CarteSansDonnees, C(0, 0), R(C(1, 0))));
        }
        Assert.Contains(Triches.Dernieres, l => l.StartsWith("[Triche] Récolte refusé") && l.Contains("777081")
                                                && l.Contains("ressource 424242"));
    }

    [Fact]
    public void Sans_position_connue_on_ne_juge_pas()
    {
        Assert.True(ControleRecolte.Accepte(CarteSansDonnees, 0, R(C(6, 0))));
        using (SessionContext.Push(Session(0)))
            Assert.True(ControleRecolte.ToujoursAPortee(R(C(6, 0))));
    }

    [Fact]
    public void S_eloigner_pendant_le_geste_annule_la_recolte()
    {
        var ressource = R(C(1, 0));
        var session = Session(C(0, 0));
        using (SessionContext.Push(session))
        {
            Assert.True(ControleRecolte.ToujoursAPortee(ressource));   // resté à côté
            session.State.CellId = C(-6, 0);                             // parti à 7 cases
            Assert.False(ControleRecolte.ToujoursAPortee(ressource));
            Assert.True(_reglages.Changer(ReglagesControles.DistanceRecolte, "false", "test").Ok);
            Assert.True(ControleRecolte.ToujoursAPortee(ressource));    // contrôle éteint
        }
    }

    [Fact]
    public void Pecher_en_bougeant_le_long_de_la_rive_n_annule_pas()
    {
        // Portée de 10 : bouger de quelques cases sans sortir de la portée garde la pêche.
        Assert.True(ControleRecolte.APortee(C(-2, 0), C(8, 0), Tout, 10).Accepte);
    }

    /// <summary>
    /// Les 6 ressources du Pré d'Incarnam rejouées par le bot (D1b-52), avec les vraies cases de marche
    /// du jeu : acceptées depuis leur case marchable la plus proche, refusées deux pas plus loin.
    /// </summary>
    [Theory]
    [InlineData(153879301L, 266)]
    [InlineData(153879301L, 294)]
    [InlineData(153879812L, 405)]
    [InlineData(153879813L, 279)]
    [InlineData(153880325L, 559)]
    [InlineData(153880836L, 84)]
    public void Les_six_ressources_du_bot_restent_recoltables(long carte, int caseRessource)
    {
        var dossier = new DirectoryInfo(AppContext.BaseDirectory);
        while (dossier != null && !File.Exists(Path.Combine(dossier.FullName, "Astresang.sln")))
            dossier = dossier.Parent;
        Assert.NotNull(dossier);
        string fichier = Path.Combine(dossier!.FullName, "datos", "map_marche_cells.json");
        Assert.True(File.Exists(fichier), "No está " + fichier);
        using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
        Assert.True(doc.RootElement.TryGetProperty(carte.ToString(), out var hex), $"carte {carte} absente");
        byte[] bits = Convert.FromHexString(hex.GetString()!);
        bool Marchable(int c) => c >= 0 && c < bits.Length * 8 && (bits[c >> 3] >> (c & 7) & 1) == 1;

        int plusProche = -1, d = int.MaxValue;
        for (int c = 0; c < MapGeometry.MaxCells; c++)
        {
            if (c == caseRessource || !Marchable(c)) continue;
            int e = ControleInteractifs.Ecart(c, caseRessource);
            if (e < d) { d = e; plusProche = c; }
        }
        Assert.True(d >= 3, $"la ressource a une case marchable à {d} cases");
        Assert.True(ControleRecolte.APortee(plusProche, caseRessource, Marchable, 1).Accepte);

        // Une case marchable à d + 2 ou plus : refusée.
        for (int c = 0; c < MapGeometry.MaxCells; c++)
        {
            if (Marchable(c) && ControleInteractifs.Ecart(c, caseRessource) >= d + 2)
            {
                Assert.False(ControleRecolte.APortee(c, caseRessource, Marchable, 1).Accepte);
                break;
            }
        }
    }
}
