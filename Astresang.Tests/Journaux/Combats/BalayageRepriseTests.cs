using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;
using Banc = Astresang.Rejeu.Program;

namespace Astresang.Tests.Journaux.Combats;

public sealed class BalayageRepriseTests : IDisposable
{
    private readonly string _racine = Path.Combine(Path.GetTempPath(), "balayage-test-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string> _options;

    public BalayageRepriseTests()
    {
        Directory.CreateDirectory(Path.Combine(_racine, "content"));
        Directory.CreateDirectory(Path.Combine(_racine, "datos"));
        _options = new()
        {
            ["--cas"] = Path.Combine(_racine, "cas.json"),
            ["--sortie"] = Path.Combine(_racine, "resultats.jsonl"),
            ["--reglages"] = Path.Combine(_racine, "reglages.json"),
        };
        File.WriteAllText(_options["--cas"], """[{"id":"un"},{"id":"deux"}]""");
        File.WriteAllText(_options["--reglages"], """{"delaiParCasS":0}""");
    }

    [Fact]
    public async Task Un_delai_arrete_le_travailleur_et_range_seulement_les_copies_inactives()
    {
        string bases = Path.Combine(_racine, "bases");
        using var copieActive = PoserCopie(bases, active: true);
        PoserCopie(bases, active: false).Dispose();
        string temoin = Path.Combine(bases, "balayage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temoin);
        Process? observation = null;
        try
        {
            int code = await Banc.BalayerAsync("monstres", _options, _racine, (_, _) =>
            {
                var depart = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/d /q /c \"echo pret& set /p reglages= & set /p cas= & set /p attente=\"")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                };
                var processus = Process.Start(depart)!;
                observation = Process.GetProcessById(processus.Id);
                return processus;
            }).WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(3, code);
            Assert.True(observation?.HasExited);
            Assert.Equal(2, Directory.GetDirectories(bases).Length);
            Assert.True(Directory.Exists(temoin));
            Assert.True(File.Exists(copieActive.Name));
            using var resultat = JsonDocument.Parse(Assert.Single(File.ReadAllLines(_options["--sortie"])));
            Assert.Equal("un", resultat.RootElement.GetProperty("id").GetString());
            Assert.Contains("boucle-sans-fin", resultat.RootElement.GetProperty("causes").EnumerateArray().Select(c => c.GetString()));
            Assert.Empty(File.ReadAllText(_options["--sortie"] + ".en-cours"));
        }
        finally { observation?.Dispose(); }
    }

    [Fact]
    public async Task La_reprise_repare_la_fin_du_jsonl_et_refuse_une_ligne_invalide_au_milieu()
    {
        string sortie = _options["--sortie"];
        string premiere = "{\"id\":\"déjà joué\"}\r\n";
        string deuxieme = "{\"id\":\"un\"}\n";
        File.WriteAllText(sortie, premiere + deuxieme + "{\"id\":\"deux\"");
        File.WriteAllText(sortie + ".en-cours", "deux");

        Assert.Equal(0, await Banc.BalayerAsync("monstres", _options, _racine, SansTravailleur));
        string resultat = File.ReadAllText(sortie, Encoding.UTF8);
        Assert.StartsWith(premiere + deuxieme, resultat);
        using var repris = JsonDocument.Parse(resultat[(premiere.Length + deuxieme.Length)..]);
        Assert.Equal("deux", repris.RootElement.GetProperty("id").GetString());
        Assert.Equal("plante-le-serveur", Assert.Single(repris.RootElement.GetProperty("causes").EnumerateArray()).GetString());

        string invalide = premiere + "{tronquée\n" + deuxieme;
        File.WriteAllText(sortie, invalide);
        var erreur = await Assert.ThrowsAsync<InvalidDataException>(() =>
            Banc.BalayerAsync("monstres", _options, _racine, SansTravailleur));
        Assert.Contains("ligne 2", erreur.Message);
        Assert.Equal(invalide, File.ReadAllText(sortie));
    }

    [Fact]
    public async Task La_copie_gardee_survit_au_lancement_suivant_et_les_abandonnees_partent()
    {
        // Relecture D1b-197 (M3) : --garder-copie oui laissait une copie que le lancement suivant effaçait.
        string bases = Path.Combine(_racine, "bases");
        _options["--garder-copie"] = "oui";
        Assert.Equal(3, await Banc.BalayerAsync("monstres", _options, _racine,
            (_, _) => Cmd("echo pret& set /p reglages= & set /p cas= & set /p attente=")).WaitAsync(TimeSpan.FromSeconds(20)));
        string gardee = Assert.Single(Directory.GetDirectories(bases));
        PoserCopie(bases, active: false).Dispose();

        _options.Remove("--garder-copie");
        File.WriteAllText(_options["--cas"], """[{"id":"un"}]""");
        Assert.Equal(0, await Banc.BalayerAsync("monstres", _options, _racine, SansTravailleur));
        Assert.Equal(gardee, Assert.Single(Directory.GetDirectories(bases)));

        // Sans sa marque de conservation, la copie redevient une copie abandonnée ordinaire.
        File.Delete(Path.Combine(gardee, ".garder-copie"));
        Assert.Equal(0, await Banc.BalayerAsync("monstres", _options, _racine, SansTravailleur));
        Assert.Empty(Directory.GetDirectories(bases));
    }

    [Theory]
    [InlineData("monstres", "set /p reglages= & set /p attente=")]
    [InlineData("inventaire", "echo pret& set /p reglages= & set /p attente=")]
    public async Task Un_travailleur_muet_au_demarrage_ou_a_l_inventaire_est_arrete(string quoi, string script)
    {
        // Relecture D1b-197 (M4) : sans borne, la lecture de « pret » ou de l'inventaire attendait sans fin.
        File.WriteAllText(_options["--reglages"], """{"delaiParCasS":0,"delaiDemarrageS":1}""");
        Process? observation = null;
        int code = await Banc.BalayerAsync(quoi, _options, _racine, (_, _) =>
        {
            var p = Cmd(script);
            observation = Process.GetProcessById(p.Id);
            return p;
        }).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(4, code);
        Assert.True(observation?.HasExited);
        observation?.Dispose();
    }

    private static Process Cmd(string script) => Process.Start(new ProcessStartInfo(
        Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q /c \"" + script + "\"")
    {
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardInput = true, RedirectStandardOutput = true,
    })!;

    private static Process SansTravailleur(string genre, string dossier)
        => throw new InvalidOperationException("Tous les cas sont déjà consignés.");

    private static FileStream PoserCopie(string bases, bool active)
    {
        string nom = "balayage-" + Guid.NewGuid().ToString("N");
        string copie = Path.Combine(bases, nom);
        Directory.CreateDirectory(copie);
        string marqueur = Path.Combine(copie, ".proprietaire-balayage");
        File.WriteAllText(marqueur, nom + "\n" + Environment.ProcessId + "\n1");
        return new FileStream(marqueur, FileMode.Open, FileAccess.Read, active ? FileShare.Read : FileShare.None);
    }

    public void Dispose() => Directory.Delete(_racine, recursive: true);
}
