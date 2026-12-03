using System.Text.RegularExpressions;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Correctifs;

/// <summary>
/// Petits correctifs de la connexion et du monde (D1a-44) : langue, barre d'objets, dé du nom,
/// chat de carte, groupe fantôme, nettoyage de déconnexion, poubelle.
/// </summary>
public sealed class CorrectifsReseauTests
{
    private static string Source(string fichier)
    {
        var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
        while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "Astresang.sln")))
            carpeta = carpeta.Parent;
        Assert.NotNull(carpeta);
        return File.ReadAllText(Path.Combine(carpeta!.FullName, "Astresang.Server", fichier));
    }

    [Theory]
    [InlineData("fr", "fr")]
    [InlineData("EN", "en")]
    [InlineData("de", null)]
    public void La_langue_vient_du_jeu_quand_il_la_donne(string code, string? attendu)
    {
        byte[] kqz = Pb.New().Str(2, "ticket").Str(3, code).Build();
        Assert.Equal(attendu, GameNodeProxy.IdiomaDelCliente(kqz));
    }

    [Fact]
    public void Sans_langue_dans_le_kqz_on_garde_celle_du_lancement()
    {
        Assert.Null(GameNodeProxy.IdiomaDelCliente(Pb.New().Str(2, "ticket").Build()));
    }

    [Fact]
    public void La_barre_d_objets_revient_telle_qu_elle_a_ete_posee()
    {
        string? avant = BarraDeObjetos.Base;
        BarraDeObjetos.Base = "Data Source=" + Path.Combine(Path.GetTempPath(), $"barre-{Guid.NewGuid():N}.db");
        try
        {
            byte[] hueco3 = Pb.New().Var(2, 3).Msg(5, Pb.New().Var(1, 123456).Var(2, 289)).Build();
            byte[] hueco0 = Pb.New().Msg(5, Pb.New().Var(1, 777).Var(2, 16)).Build();
            BarraDeObjetos.Guardar(44, hueco3);
            BarraDeObjetos.Guardar(44, hueco0);
            Assert.Equal(new[] { hueco0, hueco3 }, BarraDeObjetos.Leer(44));

            // Un hueco vaciado (seulement le numéro) disparaît ; l'itg n'a pas de f2 (barre 0).
            BarraDeObjetos.Guardar(44, Pb.New().Var(2, 3).Build());
            Assert.Equal(new[] { hueco0 }, BarraDeObjetos.Leer(44));
            Assert.Equal(Pb.New().Bytes(1, hueco0).Build(), BarraDeObjetos.Construir(44));
        }
        finally { BarraDeObjetos.Base = avant; }
    }

    [Theory]
    // Le dé du nom : le jeu envoie kwd, pas kvk.
    [InlineData("Network/GameNodeProxy.cs", "Op.Uri(PideNombre)")]
    // La barre d'objets (barre 0) est gardée.
    [InlineData("Network/GameNodeProxy.cs", "BarraDeObjetos.Guardar(")]
    [InlineData("Network/WorldEntry.cs", "BarraDeObjetos.Construir(")]
    // Retour à la liste : on sort aussi du groupe.
    [InlineData("Network/GameNodeProxy.cs", "PartyHandler.DisconnectedAsync(SessionContext.State.CharacterId)")]
    // Un seul nettoyage pour les deux ports.
    [InlineData("Network/GameServerProxy.cs", "GameNodeProxy.CerrarSesionAsync(session")]
    [InlineData("Network/GameNodeProxy.cs", "await CerrarSesionAsync(sesion")]
    // La croix de la poubelle ferme le stockage.
    [InlineData("Network/GameNodeProxy.cs", "BinHandler.IsOpen) await BinHandler.CloseAsync(")]
    public void Le_correctif_est_branche(string fichier, string appel)
    {
        Assert.Contains(appel, Source(fichier));
    }

    [Fact]
    public void Le_chat_de_carte_reste_dans_son_combat()
    {
        // L'appel du canal général passe le combat de celui qui parle.
        Assert.Matches(new Regex(@"BroadcastToMapAsync\(\s*SessionContext\.State\.MapId,\s*linea,\s*SessionContext\.Current\.Id,\s*SessionContext\.State\.FightId(,\s*pourTous:\s*true)?\)"),
                       Source("Handlers/ChatHandler.cs"));
        // Et un joueur d'un autre combat (ou hors combat) ne l'entend pas.
        Assert.False(SessionRegistry.Hears(targetFightId: 2, senderFightId: 1));
        Assert.False(SessionRegistry.Hears(targetFightId: 0, senderFightId: 1));
        Assert.True(SessionRegistry.Hears(targetFightId: 1, senderFightId: 1));
    }

    [Fact]
    public void Le_nettoyage_ne_conditionne_plus_le_groupe_a_la_presence_dans_le_monde()
    {
        string code = Source("Network/GameNodeProxy.cs");
        int debut = code.IndexOf("internal static async Task CerrarSesionAsync", StringComparison.Ordinal);
        Assert.True(debut > 0);
        string corps = code.Substring(debut, 2500);
        Assert.Contains("FightHandler.BackToRoleplayMap()", corps);
        Assert.Contains("ArtisanHandler.LeftAsync(sesion)", corps);
        int groupe = corps.IndexOf("PartyHandler.DisconnectedAsync", StringComparison.Ordinal);
        int monde = corps.IndexOf("sesion.LeaveWorld()", StringComparison.Ordinal);
        Assert.True(groupe > monde, "la sortie du groupe doit venir après (et hors de) la sortie du monde");
    }
}
