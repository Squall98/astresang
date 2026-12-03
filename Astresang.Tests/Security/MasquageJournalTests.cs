using System.Text.Json;
using Astresang.Core.Securite;
using Astresang.Launcher.Rapports;
using Astresang.Server;
using Astresang.Server.Network;
using Astresang.Tests.Admin;
using Xunit;

namespace Astresang.Tests.Security;

[Collection("Masquage de la console")]
public class MasquageJournalTests
{
    [Theory]
    [InlineData("cleJeu")]
    [InlineData("refresh_token")]
    [InlineData("motDePasse")]
    [InlineData("PIN")]
    [InlineData("email")]
    [InlineData("client_ip")]
    [InlineData("Set-Cookie")]
    [InlineData("Authorization")]
    [InlineData("X-Astresang-Cle")]
    [InlineData("X-Astresang-Staff")]
    [InlineData("codes")]
    public void Le_journal_http_masque_les_champs_imbriques(string champ)
    {
        string corps = $$$"""{"cible":42,"details":[{"{{{champ}}}":{"a":"partie\"cachee","b":731390}}]}""";
        string trace = Censura.Cuerpo(corps);
        using var document = JsonDocument.Parse(trace);
        Assert.Equal(42, document.RootElement.GetProperty("cible").GetInt32());
        Assert.Equal("***", document.RootElement.GetProperty("details")[0].GetProperty(champ).GetString());
        Assert.DoesNotContain("cachee", trace);
        Assert.DoesNotContain("731390", trace);
    }

    [Fact]
    public void Un_signalement_et_un_json_incomplet_ne_revelent_pas_la_cle()
    {
        const string cle = "cle-fictive-signalement";
        string corps = $$"""{"cle\u004aeu":"{{cle}}","cible":42,"lieu":"chat"}""";
        Assert.DoesNotContain(cle, Censura.Cuerpo(corps));
        Assert.DoesNotContain(cle, Censura.Cuerpo(corps[..^1]));
        Assert.Equal("***", Censura.Valor("7313"));
    }

    [Fact]
    public void Le_journal_d_activite_et_sa_copie_panel_masquent_la_meme_adresse()
    {
        const string ip = "2001:db8::42";
        string ligne = "";
        string copie = "";
        var journal = new ActivityJournal(s => ligne = s) { Copie = l => copie = l.Details };
        journal.Write("launcher.ticket", 42, details: new { ip, gele = false });

        Assert.DoesNotContain(ip, ligne);
        Assert.DoesNotContain(ip, copie);
        using var document = JsonDocument.Parse(copie);
        Assert.False(document.RootElement.GetProperty("gele").GetBoolean());
    }

    [Fact]
    public void Le_journal_du_staff_masque_avant_de_calculer_son_empreinte()
    {
        const string email = "personnage@example.invalid";
        const string jeton = "jeton-fictif";
        using var journal = new JournalJetable();
        journal.Magasin.Ajouter(journal.Quand, "panel", 42, "Modo", "compte.staff", email,
            $$"""{"login":"{{email}}","token":"{{jeton}}","role":2}""");

        var ligne = Assert.Single(journal.Magasin.Dernieres(1));
        Assert.DoesNotContain(email, ligne.Cible + ligne.Details);
        Assert.DoesNotContain(jeton, ligne.Details);
        Assert.True(journal.Magasin.Controler().Ok);
    }

    [Fact]
    public void Le_launcher_masque_la_console_et_le_fichier()
    {
        const string cookie = "valeur-cookie-fictive";
        const string pin = "731390";
        using var dossier = new JournalJetable();
        var journal = new JournalLanceur(Path.Combine(dossier.Dossier, "launcher.journal"), 20);
        var ancienneSortie = Console.Out;
        var ancienneErreur = Console.Error;
        using var sortie = new StringWriter();
        using var erreur = new StringWriter();
        try
        {
            Console.SetOut(sortie);
            Console.SetError(erreur);
            journal.RecopierLaConsole();
            Console.Write("Cookie: sid=");
            Console.WriteLine(cookie);
            Console.Error.WriteLine($"PIN={pin}");
            journal.Noter("etape-suivante");
        }
        finally
        {
            Console.SetOut(ancienneSortie);
            Console.SetError(ancienneErreur);
        }
        string fichier = File.ReadAllText(journal.Chemin);
        Assert.DoesNotContain(cookie, sortie.ToString() + fichier);
        Assert.DoesNotContain(pin, erreur.ToString() + fichier);
        Assert.Contains("etape-suivante", fichier);
    }

    [Fact]
    public void La_console_du_serveur_et_son_tampon_masquent_avant_diffusion()
    {
        const string adresse = "192.0.2.17";
        var ancienneSortie = Console.Out;
        var ancienneErreur = Console.Error;
        using var sortie = new StringWriter();
        try
        {
            Console.SetOut(sortie);
            ConsoleLogBuffer.Initialize();
            Console.Write("connexion de ");
            Console.WriteLine(adresse);
        }
        finally
        {
            Console.SetOut(ancienneSortie);
            Console.SetError(ancienneErreur);
        }
        Assert.Contains("connexion de", sortie.ToString());
        Assert.DoesNotContain(adresse, sortie.ToString());
        Assert.DoesNotContain(adresse, ConsoleLogBuffer.GetLogsJson(0));
    }

    [Fact]
    public void Les_traces_de_texte_masquent_les_entetes_et_les_parametres_url()
    {
        string ligne = MasquageJournal.Texte(
            "https://example.invalid/route?param=jeton-fictif\nSet-Cookie: session=autre-valeur; autre=encore\n[2001:db8::42]:8888");
        Assert.DoesNotContain("jeton-fictif", ligne);
        Assert.DoesNotContain("autre-valeur", ligne);
        Assert.DoesNotContain("encore", ligne);
        Assert.DoesNotContain("2001:db8::42", ligne);
        Assert.Contains("/route", ligne);
    }
}

[CollectionDefinition("Masquage de la console", DisableParallelization = true)]
public class MasquageConsoleCollection;
