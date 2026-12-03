using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;
using Xunit;

namespace Astresang.Tests.Securite;

/// <summary>
/// Refuser, noter, couper si ça insiste, épargner un compte de test : les seuils de départ (20 ordres
/// impossibles en une minute, 100 messages par seconde) et ce qu'il faut pour qu'un joueur honnête,
/// qui se trompe de temps en temps, ne soit jamais coupé.
/// </summary>
[Collection("PaquetsImpossibles")]
public sealed class PaquetsImpossiblesTests
{
    private static readonly DateTime T0 = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);

    // ─── Le compteur ────────────────────────────────────────────────────────

    [Fact]
    public void Dix_neuf_refus_ne_coupent_pas_le_vingtieme_si()
    {
        var c = new CompteurPaquets();
        for (int i = 0; i < 19; i++) c.Refus("Marche", T0.AddSeconds(i), 20);
        Assert.Null(c.Motif);

        c.Refus("Zaap", T0.AddSeconds(19), 20);
        Assert.Contains("20 ordres impossibles", c.Motif);
        Assert.Contains("Marche ×19", c.Motif);
        Assert.Contains("Zaap ×1", c.Motif);
    }

    [Fact]
    public void Un_refus_de_temps_en_temps_ne_coupe_jamais()
    {
        var c = new CompteurPaquets();
        // Un toutes les 4 s : jamais plus de 15 dans la minute, même au bout d'une heure.
        for (int i = 0; i < 900; i++) c.Refus("Marche", T0.AddSeconds(4 * i), 20);
        Assert.Null(c.Motif);
    }

    [Fact]
    public void Les_refus_d_il_y_a_plus_d_une_minute_ne_comptent_plus()
    {
        var c = new CompteurPaquets();
        for (int i = 0; i < 19; i++) c.Refus("Marche", T0, 20);
        c.Refus("Marche", T0.AddSeconds(60), 20);
        Assert.Null(c.Motif);
    }

    [Fact]
    public void Le_motif_regroupe_les_controles_sans_leur_numero()
    {
        var c = new CompteurPaquets();
        c.Refus("Sort 123", T0, 2);
        c.Refus("Sort 456", T0, 2);
        Assert.Contains("Sort ×2", c.Motif);

        var d = new CompteurPaquets();
        d.Refus("Changement de carte", T0, 2);
        d.Refus("Changement de carte", T0, 2);
        Assert.Contains("Changement de carte ×2", d.Motif);
    }

    [Fact]
    public void Cent_messages_en_une_seconde_coupent()
    {
        var c = new CompteurPaquets();
        for (int i = 0; i < 99; i++) c.Message(T0.AddMilliseconds(i), 100);
        Assert.Null(c.Motif);

        c.Message(T0.AddMilliseconds(99), 100);
        Assert.Contains("100 messages", c.Motif);
    }

    [Fact]
    public void Un_rythme_soutenu_sous_le_seuil_ne_coupe_pas()
    {
        var c = new CompteurPaquets();
        // 90 messages par seconde pendant une minute.
        for (int i = 0; i < 5400; i++) c.Message(T0.AddMilliseconds(i * 1000.0 / 90), 100);
        Assert.Null(c.Motif);
    }

    [Fact]
    public void Un_seuil_a_zero_ne_coupe_jamais()
    {
        var c = new CompteurPaquets();
        for (int i = 0; i < 5000; i++)
        {
            c.Refus("Marche", T0, 0);
            c.Message(T0, 0);
        }
        Assert.Null(c.Motif);
    }

    [Fact]
    public void Repartir_efface_tout()
    {
        var c = new CompteurPaquets();
        c.Refus("Marche", T0, 1);
        Assert.NotNull(c.Motif);

        c.Repartir();
        Assert.Null(c.Motif);
        c.Refus("Marche", T0, 2);
        Assert.Null(c.Motif);
    }

    // ─── La connexion, avec les valeurs de départ ───────────────────────────
    //
    // Sans passer par Triches, qui écrit dans le vrai journal d'activité : dans celui-ci, une ligne
    // « paquets.coupure » doit toujours être une vraie coupure. Le branchement de Triches est vérifié
    // plus bas, et l'ensemble en jeu.

    private sealed class SansJournal : IDisposable
    {
        public readonly List<string> Lignes = new();
        private readonly ActivityJournal avant = PaquetsImpossibles.Journal;
        private readonly Func<long, bool> avantTest = PaquetsImpossibles.EstCompteTest;

        public SansJournal(bool compteTest = false)
        {
            PaquetsImpossibles.Journal = new ActivityJournal(Lignes.Add);
            PaquetsImpossibles.EstCompteTest = _ => compteTest;
        }

        public void Dispose()
        {
            PaquetsImpossibles.Journal = avant;
            PaquetsImpossibles.EstCompteTest = avantTest;
        }
    }

    private static void Refuser(GameSession session, int fois)
    {
        for (int i = 0; i < fois; i++) PaquetsImpossibles.NoterRefus(session, "Marche");
    }

    [Fact]
    public void Vingt_refus_coupent_et_c_est_note_avec_l_alerte()
    {
        using var journal = new SansJournal();
        var session = GameSession.SinSocket();

        Refuser(session, 19);
        Assert.False(PaquetsImpossibles.ACouper(session));
        Assert.Empty(journal.Lignes);

        long avant = PaquetsImpossibles.Coupures;
        Refuser(session, 1);
        Assert.True(PaquetsImpossibles.ACouper(session));
        Assert.Equal(avant + 1, PaquetsImpossibles.Coupures);
        Assert.Contains(journal.Lignes, l => l.Contains("paquets.coupure"));
        Assert.Contains(journal.Lignes, l => l.Contains("alerte.staff"));
    }

    [Fact]
    public void Le_compte_de_test_est_epargne_sans_alerte()
    {
        using var journal = new SansJournal(compteTest: true);
        var session = GameSession.SinSocket();
        long avant = PaquetsImpossibles.Coupures;

        for (int tour = 0; tour < 3; tour++)
        {
            Refuser(session, 25);
            Assert.False(PaquetsImpossibles.ACouper(session));
        }

        Assert.Equal(avant, PaquetsImpossibles.Coupures);
        Assert.Contains(journal.Lignes, l => l.Contains("paquets.epargne"));
        Assert.DoesNotContain(journal.Lignes, l => l.Contains("alerte.staff"));
    }

    [Fact]
    public void Le_flot_de_messages_coupe_avant_le_traitement()
    {
        using var journal = new SansJournal();
        var session = GameSession.SinSocket();

        bool coupe = false;
        for (int i = 0; i < 100 && !coupe; i++) coupe = PaquetsImpossibles.MessageRecu(session);
        Assert.True(coupe);
    }

    [Fact]
    public void Une_autre_connexion_a_son_propre_compteur()
    {
        using var journal = new SansJournal();
        var tricheur = GameSession.SinSocket();
        var honnete = GameSession.SinSocket();

        Refuser(tricheur, 20);
        Assert.True(PaquetsImpossibles.ACouper(tricheur));
        Assert.False(PaquetsImpossibles.ACouper(honnete));
    }

    // ─── Les ordres sans personnage ─────────────────────────────────────────

    [Fact]
    public void Marcher_est_un_ordre_du_monde()
    {
        Assert.Equal("jrw", PaquetsImpossibles.OrdreDuMonde("x " + Op.Uri(Op.Jrw) + " y"));
    }

    [Fact]
    public void Ce_que_le_jeu_envoie_tout_seul_n_est_pas_un_ordre_du_monde()
    {
        Assert.Null(PaquetsImpossibles.OrdreDuMonde(Op.Uri(Op.Kqo)));
        Assert.Null(PaquetsImpossibles.OrdreDuMonde("type.ankama.com/jrh"));
        Assert.Null(PaquetsImpossibles.OrdreDuMonde(Op.Uri(Op.Kqz)));
    }

    // ─── Les réglages ───────────────────────────────────────────────────────

    [Fact]
    public void Les_valeurs_de_depart_sont_celles_de_la_decision()
    {
        var reglages = new ReglagesPaquetsImpossibles().Declarer().ToDictionary(r => r.Cle);

        Assert.Equal("20", reglages[PaquetsImpossibles.SeuilRefus].Defaut);
        Assert.Equal("100", reglages[PaquetsImpossibles.SeuilMessages].Defaut);
        Assert.True(reglages[PaquetsImpossibles.SeuilRefus].Dangereux!("0"));
        Assert.False(reglages[PaquetsImpossibles.SeuilRefus].Dangereux!("20"));
        Assert.True(reglages[PaquetsImpossibles.SeuilMessages].Dangereux!("0"));
    }

    [Fact]
    public void Les_alertes_ont_chacune_leur_interrupteur()
    {
        var reglages = new ReglagesPaquetsImpossibles().Declarer().ToDictionary(r => r.Cle);

        Assert.Equal("true", reglages[PaquetsImpossibles.AlertePanel].Defaut);
        Assert.True(reglages[PaquetsImpossibles.AlertePanel].Branche);
        Assert.Equal("true", reglages[PaquetsImpossibles.AlerteDiscord].Defaut);
        Assert.True(reglages[PaquetsImpossibles.AlerteDiscord].Branche);
    }

    // ─── Les branchements ───────────────────────────────────────────────────

    private static string Raiz()
    {
        var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
        while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "Astresang.sln")))
            carpeta = carpeta.Parent;
        Assert.True(carpeta != null, "No se encuentra la raíz de la solución desde " + AppContext.BaseDirectory);
        return carpeta!.FullName;
    }

    [Theory]
    [InlineData("Securite/Controles/Triches.cs", "PaquetsImpossibles.NoterRefus(")]
    [InlineData("Network/GameNodeProxy.cs", "PaquetsImpossibles.MessageRecu(session)")]
    [InlineData("Network/GameNodeProxy.cs", "PaquetsImpossibles.OrdreSansPersonnage(session, payloadStr)")]
    [InlineData("Network/GameNodeProxy.cs", "PaquetsImpossibles.ACouper(session)")]
    [InlineData("Managers/DatabaseManager.cs", "ADD COLUMN CompteTest")]
    public void Le_compteur_est_branche(string fichier, string appel)
    {
        string ruta = Path.Combine(Raiz(), "Astresang.Server", fichier);
        Assert.Contains(appel, File.ReadAllText(ruta));
    }
}

/// <summary><see cref="PaquetsImpossibles.EstCompteTest"/> et le journal sont partagés : ces tests passent un par un.</summary>
[CollectionDefinition("PaquetsImpossibles", DisableParallelization = true)]
public sealed class PaquetsImpossiblesCollection { }
