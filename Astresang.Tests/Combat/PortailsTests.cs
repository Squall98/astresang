using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Astresang.Protocol;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat;

[Collection("Réglages du serveur")]
public sealed class PortailsTests
{
    private const int PortailDeClasse = 14574;
    private const int Neutral = 14582;
    private const int Errance = 14604;
    private const int Interruption = 14607;
    private const int Exil = 14609;

    private static int Case(int x, int y = 0) => MapGeometry.PointToCell(x, y);

    private static (FightInstance Combat, Fighter Lanceur, Fighter Cible) Combat(int niveau = 200)
    {
        var combat = new FightInstance(168001, 1) { Dado = new DadoDeCombate(168) };
        var lanceur = new Fighter
        {
            Id = 1, CellId = Case(20), Initiative = 100, Level = niveau, MaxHP = 3000, CurrentHP = 3000,
            MaxAP = 12, CurrentAP = 12, MaxMP = 6, CurrentMP = 6, Range = 6,
        };
        var cible = new Fighter { Id = 2, CellId = Case(26), MaxHP = 3000, CurrentHP = 3000 };
        combat.AddPlayer(lanceur);
        combat.AddOpponent(cible);
        combat.StartFight();
        return (combat, lanceur, cible);
    }

    private static async Task JouerAsync(FightInstance combat, Fighter joueur, Func<Task> geste)
    {
        var session = GameSession.SinSocket();
        using var contexte = SessionContext.Push(session);
        session.State.CharacterId = joueur.Id;
        session.State.IsInFight = true;
        FightHandler.RejeuInstaller(combat);
        try { await geste(); }
        finally { FightHandler.RejeuRetirer(combat); }
    }

    private static Task LancerAsync(FightInstance combat, Fighter joueur, int sort, int cellule)
        => JouerAsync(combat, joueur, () => FightHandler.CastAsync(null!, BancRejeu.TrameDeSort(cellule, sort)));

    private static readonly SpellEffect Pose = new()
    {
        EffectId = EffectSupport.PlacePortal, DiceNum = 2, Value = 5, Duration = -1,
    };

    private static List<Outcome> Appliquer(FightInstance combat, Fighter caster, int cellule, SpellEffect effet,
                                           Fighter? cible = null)
        => EffectEngine.ResolveEffects(combat, caster, PortailDeClasse, 1, cible,
            EffectEngine.AlLanzar, combat.RoundNumber, [effet], aimedCell: cellule);

    private static Portail Poser(FightInstance combat, Fighter caster, int cellule)
        => Assert.Single(Appliquer(combat, caster, cellule, Pose)).PortailPose;

    [Theory]
    [InlineData(PortailDeClasse, 154, 24955, 3737)]
    [InlineData(Errance, 154, 24956, 3738)]
    public async Task Au_depart_le_passif_pose_les_etats_de_portail_sans_lancer_annonce_par_le_poutch(
        int sortAppris, int niveau, int sortInitial, int etat)
    {
        const int eliotrope = 16, passif = 14631, sortDesEtats = 32780, etatDePassage = 7021;
        var (combat, lanceur, cible) = Combat(niveau);
        cible.IsMonster = true;
        cible.MonsterId = 494;
        foreach (var (sort, grade) in ClassPassives.ForFight(eliotrope, [(sortAppris, 1)]))
            lanceur.Buffs.PonerActitud(sort, grade);
        Assert.Contains(sortInitial, lanceur.Buffs.Actitudes);

        using var ecoute = new TcpListener(IPAddress.Loopback, 0);
        ecoute.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
        using var serveur = await ecoute.AcceptTcpClientAsync();
        var session = new GameSession(serveur.GetStream());
        session.BindAccount(991_191, 1);
        session.State.CharacterId = lanceur.Id;
        session.EnterWorld();
        Assert.True(SessionRegistry.Register(session));
        try
        {
            using var contexte = SessionContext.Push(session);
            var cascade = typeof(FightHandler).GetMethod("CascadaDePasivosAsync",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            await (Task)cascade.Invoke(null, [session.Stream, combat])!;
            serveur.Client.Shutdown(SocketShutdown.Send);

            var annonces = new List<(long Lanceur, long Sort)>();
            var flux = client.GetStream();
            while (await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux).WaitAsync(TimeSpan.FromSeconds(5))
                   is { } trame)
            {
                if (ConnectionProtocol.ReadPayload(trame, Op.Jwe) is not { } action) continue;
                var champs = ProtoMessage.Parse(action).Fields;
                if (champs.Single(c => c.FieldNumber == 14).VarIntValue != FightProtocol.Cast) continue;
                var detail = ProtoMessage.Parse(champs.Single(c => c.FieldNumber == FightProtocol.CastDetail).BytesValue);
                var sort = ProtoMessage.Parse(detail.Fields.Single(c => c.FieldNumber == 7).BytesValue);
                annonces.Add(((long)champs.Single(c => c.FieldNumber == 3).VarIntValue,
                    (long)sort.Fields.Single(c => c.FieldNumber == 2).VarIntValue));
            }

            Assert.True(lanceur.Buffs.TieneEstado(etat));
            Assert.False(cible.Buffs.TieneEstado(etat));
            Assert.True(cible.Buffs.TieneEstado(etatDePassage));
            Assert.Empty(combat.Portails);
            Assert.DoesNotContain(annonces, annonce => annonce.Sort == sortDesEtats);
            Assert.Contains((lanceur.Id, (long)sortInitial), annonces);
            Assert.Contains((lanceur.Id, (long)passif), annonces);
        }
        finally
        {
            SessionRegistry.Unregister(session);
        }
    }

    [Fact]
    public void Pose_unique_sur_case_libre_et_remplacement_du_plus_ancien_de_l_equipe()
    {
        var (combat, lanceur, cible) = Combat();
        var allie = new Fighter { Id = 3, CellId = Case(21, 2), MaxHP = 100, CurrentHP = 100 };
        combat.AddPlayer(allie);
        var premier = Poser(combat, lanceur, Case(19));
        var adverse = Poser(combat, cible, Case(24, 1));
        Assert.Empty(Appliquer(combat, allie, premier.Case, Pose));
        Assert.Empty(Appliquer(combat, allie, cible.CellId, Pose));
        Poser(combat, allie, Case(21));
        Poser(combat, lanceur, Case(22));
        Poser(combat, allie, Case(23));
        var cinquieme = Assert.Single(Appliquer(combat, lanceur, Case(24), Pose));
        Assert.Equal(premier, Assert.Single(cinquieme.PortailsRetires));
        Assert.Equal(4, combat.Portails.Count(p => p.Equipe == lanceur.TeamId));
        Assert.Contains(adverse, combat.Portails);
    }

    [Fact]
    public async Task Duree_et_fermeture_evoluent_au_bon_tour()
    {
        var (combat, lanceur, cible) = Combat();
        var court = Assert.Single(Appliquer(combat, lanceur, Case(21), new SpellEffect
        { EffectId = EffectSupport.PlacePortal, Duration = 1 })).PortailPose;
        var longVivant = Poser(combat, lanceur, Case(22));
        Appliquer(combat, lanceur, longVivant.Case, new SpellEffect
        { EffectId = EffectSupport.DisablePortal, Duration = 1 });
        Assert.False(longVivant.Ouvert);
        Assert.NotNull(court);
        combat.NextTurn();
        await FightHandler.ActualiserLesPortailsAsync(combat, cible);
        Assert.False(longVivant.Ouvert);
        Assert.Contains(court, combat.Portails);
        combat.NextTurn();
        await FightHandler.ActualiserLesPortailsAsync(combat, lanceur);
        Assert.True(longVivant.Ouvert);
        Assert.Equal(longVivant, Assert.Single(combat.Portails));
        lanceur.CurrentHP = 0;
        await FightHandler.ActualiserLesPortailsAsync(combat, cible);
        Assert.Empty(combat.Portails);
    }

    [Fact]
    public async Task Marcher_compte_les_pas_jusqu_a_l_entree_et_ferme_jusqu_au_tour_suivant()
    {
        var (combat, lanceur, cible) = Combat();
        var entree = Poser(combat, lanceur, Case(21));
        var sortie = Poser(combat, lanceur, Case(24));
        await JouerAsync(combat, lanceur, () => FightHandler.WalkAsync(null!,
            BancRejeu.TrameDeMarche(combat.MapId, new[] { lanceur.CellId, Case(22) })));
        Assert.Equal(sortie.Case, lanceur.CellId);
        Assert.Equal(5, lanceur.CurrentMP);
        Assert.False(entree.Ouvert);
        Assert.False(sortie.Ouvert);
        combat.NextTurn();
        await FightHandler.ActualiserLesPortailsAsync(combat, cible);
        Assert.True(entree.Ouvert);
        Assert.True(sortie.Ouvert);
        Assert.Equal(sortie.Case, lanceur.CellId);
    }

    [Fact]
    public void Reseaux_par_equipe_actifs_et_sortie_libre()
    {
        var (combat, lanceur, cible) = Combat();
        var entree = Poser(combat, lanceur, Case(21));
        var proche = Poser(combat, lanceur, Case(22));
        var fin = Poser(combat, lanceur, Case(24));
        Poser(combat, cible, Case(21, 1));
        Assert.Null(Portails.Chercher(combat, cible, entree.Case));
        var trajet = Assert.IsType<Portails.Trajet>(Portails.Chercher(combat, lanceur, entree.Case));
        Assert.Equal(new[] { entree, proche, fin }, trajet.Marques);
        Assert.Equal(Case(25), Portails.Projeter(lanceur.CellId, trajet));
        cible.CellId = fin.Case;
        Assert.Null(Portails.Chercher(combat, lanceur, entree.Case));
    }

    [Theory]
    [InlineData(EffectSupport.PushWithoutDamage, 18, 19, 23, 24)]
    [InlineData(EffectSupport.Pull, 22, 21, 25, 24)]
    public void Le_deplacement_force_conserve_sa_direction_et_ses_pas_restants(int effet, int depart,
                                                                               int entree, int sortie, int arrivee)
    {
        var (combat, lanceur, cible) = Combat();
        lanceur.CellId = Case(effet == EffectSupport.Pull ? 19 : 17);
        cible.CellId = Case(depart);
        Poser(combat, lanceur, Case(entree));
        Poser(combat, lanceur, Case(sortie));
        var pousse = new SpellEffect { EffectId = effet, DiceNum = 2, TargetMask = "A" };
        combat.NextTurn();
        combat.NextTurn();
        Assert.Single(Appliquer(combat, lanceur, cible.CellId, pousse, cible).Single().TraverseesDePortails);
        Assert.Equal(Case(arrivee), cible.CellId);
        Assert.All(combat.Portails, p => Assert.False(p.Ouvert));
    }

    [Fact]
    public async Task Un_sort_projete_atteint_la_case_translatee_et_active_le_passif()
    {
        const int poingFulgurant = 14576;
        var (combat, lanceur, cible) = Combat();
        lanceur.Buffs.PonerEstado(3737);
        lanceur.Buffs.PonerActitud(14631);
        cible.CellId = Case(23);
        Poser(combat, lanceur, Case(21));
        Poser(combat, lanceur, Case(22));
        await LancerAsync(combat, lanceur, poingFulgurant, Case(21));
        Assert.True(cible.CurrentHP < cible.MaxHP);
        Assert.Equal(Case(27), cible.CellId);
        Assert.All(combat.Portails, p => Assert.True(p.Ouvert));
        Assert.Equal(2, lanceur.Buffs.DelEfecto(EffectSupport.FinalHealingBoost, 0, combat.RoundNumber));
    }

    [Fact]
    public async Task Les_dommages_du_meme_sort_sont_majores_par_la_distance()
    {
        const int sort = 14576;
        var (direct, lanceurDirect, cibleDirecte) = Combat();
        lanceurDirect.CellId = Case(22);
        cibleDirecte.CellId = Case(23);
        await LancerAsync(direct, lanceurDirect, sort, cibleDirecte.CellId);

        var (projete, lanceur, cible) = Combat();
        cible.CellId = Case(23);
        lanceur.Buffs.PonerEstado(3737);
        Poser(projete, lanceur, Case(21));
        Poser(projete, lanceur, Case(22));
        await LancerAsync(projete, lanceur, sort, Case(21));

        Assert.True(cibleDirecte.CurrentHP < cibleDirecte.MaxHP);
        Assert.Equal((cibleDirecte.MaxHP - cibleDirecte.CurrentHP) * 107 / 100, cible.MaxHP - cible.CurrentHP);
    }

    [Fact]
    public void Le_soin_projete_lit_le_bonus_de_distance_et_la_masque_R()
    {
        var (combat, lanceur, _) = Combat();
        lanceur.Buffs.PonerEstado(3737);
        var allie = new Fighter { Id = 3, CellId = Case(25), MaxHP = 1000, CurrentHP = 200 };
        combat.AddPlayer(allie);
        Poser(combat, lanceur, Case(21));
        Poser(combat, lanceur, Case(24));
        var soin = new SpellEffect { EffectId = EffectSupport.FireHeal, DiceNum = 100, DiceSide = 100, TargetMask = "a,R" };
        Assert.Empty(Appliquer(combat, lanceur, allie.CellId, soin, allie));
        using var projection = Portails.DansLaProjection(combat, lanceur, Portails.Chercher(combat, lanceur, Case(21)));
        Assert.Equal(111, Assert.Single(Appliquer(combat, lanceur, allie.CellId, soin, allie)).Cura);
    }

    [Fact]
    public void Teleportail_1182_teleporte_une_cible_puis_refuse_la_sortie_occupee()
    {
        var (combat, lanceur, cible) = Combat();
        var entree = Poser(combat, lanceur, Case(21));
        var sortie = Poser(combat, lanceur, Case(24));
        var effet = Assert.Single(SpellEffects.De(14573, 1));
        lanceur.CellId = entree.Case;
        cible.CellId = sortie.Case;
        Assert.Empty(Appliquer(combat, lanceur, entree.Case, effet, lanceur));
        cible.CellId = Case(26);
        Assert.Single(Appliquer(combat, lanceur, entree.Case, effet, lanceur));
        Assert.Equal(sortie.Case, lanceur.CellId);
        Assert.All(combat.Portails, p => Assert.False(p.Ouvert));
    }

    [Fact]
    public void La_photo_restitue_l_etat_du_reseau_et_les_numeros_de_marque()
    {
        var (combat, lanceur, _) = Combat();
        var entree = Poser(combat, lanceur, Case(21));
        Poser(combat, lanceur, Case(24));
        Appliquer(combat, lanceur, entree.Case, new SpellEffect { EffectId = EffectSupport.DisablePortal, Duration = 1 });
        var photo = PhotoCombat.Prendre(combat);
        var remis = PhotoCombat.Remettre(photo);
        Assert.Equal(photo.ToJsonString(), PhotoCombat.Prendre(remis).ToJsonString());
        Assert.False(remis.Portails[0].Ouvert);
        Assert.Equal(3, Poser(remis, remis.Buscar(lanceur.Id), Case(23)).Id);
    }

    [Fact]
    public void Le_sous_sort_de_Founoroshi_ne_ferme_que_les_cases_qu_il_nomme()
    {
        var (combat, lanceur, monstre) = Combat();
        monstre.IsMonster = true;
        monstre.MonsterId = 6249;
        var effet = Assert.Single(SpellEffects.De(17053, 1));
        int celluleVisee = effet.CeldasFijas.First();
        var ferme = Poser(combat, lanceur, celluleVisee);
        var ouvert = Poser(combat, lanceur, Case(24));
        Assert.Single(Appliquer(combat, monstre, monstre.CellId, effet));
        Assert.False(ferme.Ouvert);
        Assert.True(ouvert.Ouvert);
    }

    [Theory]
    [InlineData(Neutral, 1, 10)]
    [InlineData(Neutral, 2, 77)]
    [InlineData(Neutral, 3, 144)]
    [InlineData(Errance, 1, 115)]
    [InlineData(Errance, 2, 182)]
    [InlineData(Interruption, 1, 120)]
    [InlineData(Interruption, 2, 187)]
    [InlineData(Exil, 1, 180)]
    public async Task Les_huit_grades_du_banc_produisent_leur_effet(int sort, int grade, int niveau)
    {
        var (combat, lanceur, cible) = Combat(niveau);
        Assert.Equal(grade, SpellTable.GradeFor(sort, niveau));
        lanceur.SpellIds.Add(sort);
        int visee = Case(21);
        if (sort != Errance) Poser(combat, lanceur, Case(24));
        if (sort is Neutral or Interruption) Poser(combat, lanceur, visee);
        if (sort == Interruption) visee = lanceur.CellId;
        if (sort == Exil)
        {
            lanceur.Buffs.PonerEstado(3738);
            cible.CellId = visee;
            combat.NextTurn();
            combat.NextTurn();
        }
        int paAvant = lanceur.CurrentAP;
        await LancerAsync(combat, lanceur, sort, visee);
        Assert.Equal(1, lanceur.LanzadosEsteTurno[sort]);
        if (sort == Errance)
            Assert.Equal(visee, Assert.Single(combat.Portails).Case);
        else if (sort == Neutral)
        {
            Assert.False(combat.Portails.Single(p => p.Case == visee).Ouvert);
            Assert.True(combat.Portails.Single(p => p.Case != visee).Ouvert);
            Assert.Equal(paAvant, lanceur.CurrentAP);
        }
        else
        {
            Assert.Equal(2, combat.Portails.Count);
            Assert.All(combat.Portails, p => Assert.False(p.Ouvert));
            if (sort == Exil) Assert.Equal(Case(24), cible.CellId);
        }
    }
}
