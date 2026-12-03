using System.Collections;
using System.Reflection;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Étape D1b-116 : défauts ouverts du jeu de base, laissés dans les bilans des 21 et 22/11.
/// </summary>
[Collection("MapManager")]
public sealed class DefautsOuvertsTests
{
    private static void Vider(string champ)
        => typeof(Dreams).GetField(champ, BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);

    /// <summary>
    /// Bilan D1b-108 : <c>Dreams.IsDreamMap</c> appelé avant le chargement des éléments interactifs
    /// gardait une liste sans les salles (seulement l'entrée) pour toute la session.
    /// </summary>
    [Fact]
    public void IsDreamMap_ne_garde_pas_une_liste_lue_sans_les_elements()
    {
        Interactives.Initialize();
        long salle = Dreams.TodosLosMapasDeSala().First(m => m != Dreams.MapaDeEntrada);

        foreach (var champ in new[] { "_mapasDelSueno", "_mapasDeSala", "_mapasDeFuente", "_mapasDeFinal" }) Vider(champ);
        var parCarte = (IDictionary)typeof(Interactives)
            .GetField("_byMap", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        parCarte.Clear();
        try
        {
            Assert.False(Dreams.IsDreamMap(salle));         // éléments pas encore chargés
            Assert.True(Dreams.IsDreamMap(Dreams.MapaDeEntrada));
        }
        finally
        {
            Interactives.Initialize();
        }
        Assert.True(Dreams.IsDreamMap(salle));              // la liste incomplète n'a pas été gardée
    }
}

/// <summary>
/// Bilan D1b-114 : la fiche hors combat (kub) envoyait une initiative de base 0 alors que le combat
/// et le kri comptent les quatre caractéristiques ; le bot a lu « Initiative 0 » à l'écran avec
/// 60 000 d'agilité : le jeu ne l'ajoute pas lui-même.
/// </summary>
public sealed class InitiativeDeLaFicheTests
{
    private static (long Base, long Equipement) SurLaFiche(int stat)
    {
        var kub = Astresang.Server.Network.ProtoMessage.Parse(Astresang.Server.Network.ConnectionProtocol.BuildCharacteristics());
        var corps = Astresang.Server.Network.ProtoMessage.Parse(kub.Fields.Single(x => x.FieldNumber == 2).BytesValue);
        foreach (var champ in corps.Fields.Where(x => x.FieldNumber == 11 && x.WireType == 2))
        {
            var entree = Astresang.Server.Network.ProtoMessage.Parse(champ.BytesValue);
            long id = entree.Fields.FirstOrDefault(x => x.FieldNumber == 1 && x.WireType == 0)?.VarIntValue ?? 0;
            if (id != stat) continue;
            var dedans = Astresang.Server.Network.ProtoMessage.Parse(entree.Fields.First(x => x.WireType == 2).BytesValue);
            return (dedans.Fields.FirstOrDefault(x => x.FieldNumber == 2 && x.WireType == 0)?.VarIntValue ?? 0,
                    dedans.Fields.FirstOrDefault(x => x.FieldNumber == 7 && x.WireType == 0)?.VarIntValue ?? 0);
        }
        throw new InvalidOperationException($"La caractéristique {stat} n'est pas dans la fiche.");
    }

    [Fact]
    public void L_initiative_de_la_fiche_est_celle_du_combat()
    {
        var session = Astresang.Server.Network.GameSession.SinSocket();
        using (Astresang.Server.Network.SessionContext.Push(session))
        {
            session.State.CharacterLevel = 100;
            session.State.StatStrength = 50;
            session.State.StatAgility = 120;
            session.State.StatChance = 7;
            session.State.StatIntelligence = 3;
            session.State.StatWisdom = 400;   // la sagesse ne compte pas
            var (b, e) = SurLaFiche(Astresang.Server.Network.ConnectionProtocol.Stat.Initiative);
            Assert.Equal(180, b);
            Assert.Equal(Astresang.Server.Handlers.StatsHandler.GetPlayerInitiative(), b + e);
        }
    }
}

/// <summary>
/// Bilan D1b-109 : le journal hors combat écrivait encore des noms internes anglais ou espagnols
/// (résultat d'une rune « Failure », puits « (Same) », changement de carte « Right », trame « Ping »)
/// et les refus de la transcendance en anglais.
/// </summary>
public sealed class JournalHorsCombatTests
{
    private static void Toutes(Type enumType, string table)
    {
        foreach (string nom in Enum.GetNames(enumType))
        {
            Assert.True(Astresang.Server.Ajouts.Commun.MotsDuJournal.Connus[table].ContainsKey(nom), $"{table} : pas de mot pour {nom}");
            Assert.NotEqual(nom, Astresang.Server.Ajouts.Commun.MotsDuJournal.Mot(table, nom));
        }
    }

    [Fact]
    public void Chaque_nom_interne_du_journal_hors_combat_a_son_mot_francais()
    {
        Toutes(typeof(Forgemagic.Outcome), Astresang.Server.Ajouts.Commun.MotsDuJournal.ResultatRune);
        Toutes(typeof(Forgemagic.PoolChange), Astresang.Server.Ajouts.Commun.MotsDuJournal.PuitsForge);
        Toutes(typeof(Astresang.Server.Network.ChatServer.TipoTrama), Astresang.Server.Ajouts.Commun.MotsDuJournal.TrameChat);
        var way = typeof(Astresang.Server.Handlers.WorldMoveHandler).GetNestedType("Way", BindingFlags.NonPublic)!;
        Toutes(way, Astresang.Server.Ajouts.Commun.MotsDuJournal.SensCarte);
        Assert.Equal("échec", Astresang.Server.Ajouts.Commun.MotsDuJournal.Mot(Astresang.Server.Ajouts.Commun.MotsDuJournal.ResultatRune, Forgemagic.Outcome.Failure));
    }

    [Fact]
    public void Le_journal_de_la_forge_et_des_deplacements_n_ecrit_plus_les_noms_internes()
    {
        string Source(string f)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return File.ReadAllText(Path.Combine(d!.FullName, "Astresang.Server", f));
        }
        Assert.DoesNotContain(": {result.Outcome}, puits", Source("Handlers/WorkshopHandler.cs"));
        Assert.DoesNotContain("{way}", Source("Handlers/WorldMoveHandler.cs"));
        Assert.DoesNotContain("Trame {tipo}", Source("Network/ChatServer.cs"));
        string forge = Source("Managers/Forgemagic.cs");
        Assert.DoesNotContain("smithmagic any more\"", forge);
        Assert.DoesNotContain("the line weighs", forge);
    }
}
