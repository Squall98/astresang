using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Journaux.Combats;

namespace Astresang.Rejeu
{
    /// <summary>
    /// Les bancs de balayage de D1a-90 :
    ///
    ///   Astresang Rejeu.exe --balayage sorts      --cas sorts.json    --sortie r.jsonl [--reglages r.json] [--bases x]
    ///   Astresang Rejeu.exe --balayage monstres   --cas monstres.json --sortie r.jsonl [--reglages r.json] [--bases x]
    ///   Astresang Rejeu.exe --balayage inventaire --sortie inventaire.json
    ///
    /// Une ligne JSON par cas, écrite aussitôt ; relancé, il saute ce qui est noté, et note « plante » le cas commencé
    /// et jamais fini. Code de sortie : 0 tout joué, 2 le banc n'a pas pu tourner, 3 un cas a dépassé son délai
    /// (le relancer : il reprend après).
    /// </summary>
    internal static partial class Program
    {
        private const string TravailleurBalayage = "--travailleur-balayage";
        private const string PrefixeCopieBalayage = "balayage-";
        private const string FichierProprietaire = ".proprietaire-balayage";
        // Relecture D1b-197 (M3) : une copie demandée en conservation ne se nettoie jamais toute seule.
        private const string FichierGarde = ".garder-copie";

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private static async Task<int> BalayageAsync(string[] args)
        {
            Environment.SetEnvironmentVariable(Astresang.Launcher.Instancia.VariableDeEntorno, null);
            var o = new Dictionary<string, string>();
            for (int i = 2; i + 1 < args.Length; i += 2) o[args[i]] = args[i + 1];
            string quoi = args.Length > 1 ? args[1] : "";
            if (quoi != "sorts" && quoi != "monstres" && quoi != "inventaire") return Erreur("--balayage sorts | monstres | inventaire");
            if (!o.ContainsKey("--sortie") || (quoi != "inventaire" && !o.ContainsKey("--cas")))
                return Erreur("--sortie et --cas sont nécessaires.");

            string? racine = TrouverLaRacine(AppContext.BaseDirectory);
            if (racine == null) return Erreur("Dossier du serveur introuvable.");
            Console.OutputEncoding = Encoding.UTF8;
            try
            {
                return await BalayerAsync(quoi, o, racine, LancerTravailleur);
            }
            catch (Exception ex)
            {
                return Erreur(ex.ToString());
            }
        }

        internal static async Task<int> BalayerAsync(string quoi, Dictionary<string, string> o, string racine,
            Func<string, string, Process> lancerTravailleur)
        {
            string dossierCopies = Path.Combine(racine, "bases");
            Directory.CreateDirectory(dossierCopies);
            foreach (string ancien in Directory.EnumerateDirectories(dossierCopies, PrefixeCopieBalayage + "*"))
                NettoyerCopieBalayage(ancien);

            string sortie = Path.GetFullPath(o["--sortie"]);
            Directory.CreateDirectory(Path.GetDirectoryName(sortie)!);
            var r = o.TryGetValue("--reglages", out string? fichierReglages)
                ? JsonSerializer.Deserialize<ReglagesBalayage>(File.ReadAllText(fichierReglages), Json)
                    ?? throw new InvalidDataException("Réglages du balayage absents.")
                : new ReglagesBalayage();
            if (r.DelaiParCasS < 0) throw new InvalidDataException("Le délai par cas doit être positif ou nul.");
            if (r.DelaiDemarrageS <= 0) throw new InvalidDataException("Le délai de démarrage doit être positif.");
            bool garder = o.GetValueOrDefault("--garder-copie") == "oui";

            var cas = new List<(string Id, string Requete)>();
            if (quoi != "inventaire")
            {
                string texte = File.ReadAllText(o["--cas"]);
                if (quoi == "sorts")
                    cas.AddRange(JsonSerializer.Deserialize<List<CasDeSort>>(texte, Json)!
                        .Select(c => (c.Id, JsonSerializer.Serialize(c, Json))));
                else
                    cas.AddRange(JsonSerializer.Deserialize<List<CasDeMonstre>>(texte, Json)!
                        .Select(c => (c.Id, JsonSerializer.Serialize(c, Json))));
            }

            using var journalSortie = quoi == "inventaire" ? null
                : new FileStream(sortie, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            var faits = journalSortie == null ? new HashSet<string>() : LireResultats(journalSortie);

            void Noter(ResultatBalayage res)
            {
                journalSortie!.Write(JsonSerializer.SerializeToUtf8Bytes(res, Json));
                journalSortie.WriteByte((byte)'\n');
                journalSortie.Flush(flushToDisk: true);
                faits.Add(res.Id);
            }

            string enCours = sortie + ".en-cours";
            if (quoi != "inventaire" && File.Exists(enCours))
            {
                string id = File.ReadAllText(enCours).Trim();
                if (id.Length > 0 && !faits.Contains(id))
                {
                    var mort = new ResultatBalayage { Id = id };
                    mort.Mauvais("plante-le-serveur");
                    Noter(mort);
                }
                File.WriteAllText(enCours, "");
            }

            if (quoi != "inventaire" && cas.All(c => faits.Contains(c.Id)))
            {
                Console.WriteLine($"fini : {faits.Count}/{cas.Count}, 0 joués");
                return 0;
            }

            string copie = Path.Combine(dossierCopies, PrefixeCopieBalayage + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(copie);
            try
            {
                using var bail = new FileStream(Path.Combine(copie, FichierProprietaire), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                using var superviseur = Process.GetCurrentProcess();
                var debut = superviseur.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
                bail.Write(Encoding.UTF8.GetBytes(Path.GetFileName(copie) + "\n" + Environment.ProcessId + "\n" + debut));
                bail.Flush(flushToDisk: true);
                if (garder) File.WriteAllText(Path.Combine(copie, FichierGarde), "--garder-copie oui" + Environment.NewLine);

                PreparerLaCopie(racine, o.GetValueOrDefault("--bases") ?? dossierCopies, copie);
                string content = Path.Combine(racine, "content");
                foreach (string f in Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories))
                {
                    string vers = Path.Combine(copie, "content", Path.GetRelativePath(content, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(vers)!);
                    File.Copy(f, vers);
                }
                using var travailleur = lancerTravailleur(quoi, Path.GetFileName(copie));
                try
                {
                    var demarrage = TimeSpan.FromSeconds(r.DelaiDemarrageS);
                    string? pret;
                    try
                    {
                        pret = await EchangerAsync(travailleur, JsonSerializer.Serialize(r, Json), demarrage);
                    }
                    catch (TimeoutException)
                    {
                        Console.WriteLine($"démarrage du travailleur dépassé ({r.DelaiDemarrageS} s), banc arrêté (à relancer).");
                        return 4;
                    }
                    if (pret != "pret")
                        return Erreur("Le travailleur du balayage n'a pas démarré.");

                    if (quoi == "inventaire")
                    {
                        string? lu;
                        try { lu = await travailleur.StandardOutput.ReadLineAsync().WaitAsync(demarrage); }
                        catch (TimeoutException)
                        {
                            Console.WriteLine($"inventaire du travailleur dépassé ({r.DelaiDemarrageS} s), banc arrêté (à relancer).");
                            return 4;
                        }
                        string inventaire = lu
                            ?? throw new IOException("Le travailleur a quitté avant de rendre l'inventaire.");
                        File.WriteAllText(sortie, JsonSerializer.Deserialize<string>(inventaire, Json)!);
                        Console.WriteLine($"inventaire : {sortie}");
                        return 0;
                    }

                    int joues = 0;
                    var chrono = Stopwatch.StartNew();
                    var delai = TimeSpan.FromSeconds(r.DelaiParCasS);
                    foreach (var (id, requete) in cas)
                    {
                        if (faits.Contains(id)) continue;
                        File.WriteAllText(enCours, id);
                        string? ligne;
                        // Un seul délai pour l'envoi et la lecture du cas (relecture D1b-197, M4).
                        try { ligne = await EchangerAsync(travailleur, requete, delai); }
                        catch (TimeoutException)
                        {
                            var bloque = new ResultatBalayage { Id = id, DureeMs = r.DelaiParCasS * 1000L };
                            bloque.Mauvais("boucle-sans-fin");
                            Noter(bloque);
                            File.WriteAllText(enCours, "");
                            Console.WriteLine($"{id} : délai dépassé, banc arrêté (à relancer).");
                            return 3;
                        }
                        if (ligne == null) return Erreur($"Le travailleur a quitté pendant le cas {id} (à relancer).");
                        var resultat = JsonSerializer.Deserialize<ResultatBalayage>(ligne, Json);
                        if (resultat?.Id != id) return Erreur($"Résultat absent ou inattendu pour le cas {id} (à relancer).");
                        Noter(resultat);
                        File.WriteAllText(enCours, "");
                        if (++joues % 25 == 0)
                            Console.WriteLine($"{faits.Count}/{cas.Count} ({chrono.Elapsed.TotalSeconds / joues:0.00} s par cas)");
                    }
                    Console.WriteLine($"fini : {faits.Count}/{cas.Count}, {joues} joués en {chrono.Elapsed.TotalSeconds:0} s");
                    return 0;
                }
                finally
                {
                    try { if (!travailleur.HasExited) travailleur.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (travailleur.HasExited) { }
                    await travailleur.WaitForExitAsync();
                }
            }
            finally
            {
                if (!garder) NettoyerCopieBalayage(copie);   // D1b-176 : --garder-copie oui garde la copie de travail
            }
        }

        private static Task<string?> EchangerAsync(Process travailleur, string requete, TimeSpan delai)
        {
            async Task<string?> Echange()
            {
                await travailleur.StandardInput.WriteLineAsync(requete);
                await travailleur.StandardInput.FlushAsync();
                return await travailleur.StandardOutput.ReadLineAsync();
            }
            return Echange().WaitAsync(delai);
        }

        private static HashSet<string> LireResultats(FileStream journal)
        {
            var faits = new HashSet<string>();
            using var tampon = new MemoryStream();
            int numero = 1;
            long debut = 0;
            while (true)
            {
                int octet = journal.ReadByte();
                if (octet >= 0 && octet != '\n')
                {
                    tampon.WriteByte((byte)octet);
                    continue;
                }

                var ligne = tampon.GetBuffer().AsSpan(0, (int)tampon.Length);
                if (numero == 1 && ligne.StartsWith(Encoding.UTF8.Preamble))
                    ligne = ligne[Encoding.UTF8.Preamble.Length..];
                if (!ligne.IsEmpty && ligne[^1] == '\r') ligne = ligne[..^1];
                if (!ligne.IsEmpty)
                {
                    try
                    {
                        var resultat = JsonSerializer.Deserialize<ResultatBalayage>(ligne, Json);
                        if (string.IsNullOrEmpty(resultat?.Id)) throw new JsonException("Identifiant de résultat absent.");
                        faits.Add(resultat.Id);
                    }
                    catch (JsonException ex)
                    {
                        if (octet >= 0 || !PrefixeJsonIncomplet(ligne))
                            throw new InvalidDataException($"Résultat JSONL invalide à la ligne {numero}.", ex);
                        // Seule la fin interrompue est retirée. Les lignes complètes restent octet pour octet.
                        journal.SetLength(debut);
                        journal.Position = debut;
                        journal.Flush(flushToDisk: true);
                        return faits;
                    }
                }
                if (octet < 0)
                {
                    if (tampon.Length > 0) journal.WriteByte((byte)'\n');
                    return faits;
                }
                debut = journal.Position;
                numero++;
                tampon.SetLength(0);
            }
        }

        private static bool PrefixeJsonIncomplet(ReadOnlySpan<byte> ligne)
        {
            try
            {
                var lecteur = new Utf8JsonReader(ligne, isFinalBlock: false, state: default);
                bool objet = lecteur.Read() && lecteur.TokenType == JsonTokenType.StartObject;
                while (lecteur.Read())
                    if (lecteur.CurrentDepth == 0 && lecteur.TokenType == JsonTokenType.EndObject) return false;
                return objet;
            }
            catch (JsonException) { return false; }
        }

        private static Process LancerTravailleur(string quoi, string nomCopie)
        {
            var depart = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            };
            if (Path.GetFileNameWithoutExtension(depart.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                depart.ArgumentList.Add(typeof(Program).Assembly.Location);
            depart.ArgumentList.Add(TravailleurBalayage);
            depart.ArgumentList.Add(quoi);
            depart.ArgumentList.Add(nomCopie);
            return Process.Start(depart) ?? throw new IOException("Impossible de démarrer le travailleur du balayage.");
        }

        private static async Task<int> TravaillerAuBalayageAsync(string[] args)
        {
            try
            {
                string? racine = TrouverLaRacine(AppContext.BaseDirectory);
                if (racine == null || args.Length != 3 || !NomCopieValide(args[2]))
                    return Erreur("Copie du balayage invalide.");
                string copie = Path.Combine(racine, "bases", args[2]);
                string marqueur = Path.Combine(copie, FichierProprietaire);
                if (!EstOrdinaire(copie) || !EstOrdinaire(marqueur)) return Erreur("Copie du balayage non vérifiable.");
                using var bail = new FileStream(marqueur, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var lecteur = new StreamReader(bail);
                if (lecteur.ReadLine() != args[2] || !int.TryParse(lecteur.ReadLine(), out int pid)
                    || !long.TryParse(lecteur.ReadLine(), NumberStyles.None, CultureInfo.InvariantCulture, out long debut))
                    return Erreur("Propriétaire du balayage inconnu.");
                var superviseur = Process.GetProcessById(pid);
                if (superviseur.StartTime.ToUniversalTime().Ticks != debut)
                {
                    superviseur.Dispose();
                    return Erreur("Superviseur du balayage arrêté.");
                }
                new Thread(() =>
                {
                    using (superviseur) superviseur.WaitForExit();
                    Environment.Exit(2);
                }) { IsBackground = true }.Start();

                Console.InputEncoding = Console.OutputEncoding = Encoding.UTF8;
                var dire = Console.Out;
                Console.SetOut(TextWriter.Null);
                Environment.SetEnvironmentVariable(Astresang.Launcher.Instancia.VariableDeEntorno, null);
                AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", copie + Path.DirectorySeparatorChar);
                // D1b-309 : ASTRESANG_BANC_TRACES=<dossier> écrit la trace de chaque combat du banc (<boss>-victoire.txt).
                string? traces = Environment.GetEnvironmentVariable("ASTRESANG_BANC_TRACES");
                EntrerDansLaCopie(copie, string.IsNullOrEmpty(traces) || !Directory.Exists(traces) ? null : traces);
                return await JouerDansLaCopieAsync(args[1], Path.Combine(copie, "journal"), dire);
            }
            catch (Exception ex) { return Erreur(ex.ToString()); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task<int> JouerDansLaCopieAsync(string quoi, string journal, TextWriter dire)
        {
            string? reglages = await Console.In.ReadLineAsync();
            if (reglages == null) return 2;
            var r = JsonSerializer.Deserialize<ReglagesBalayage>(reglages, Json)!;
            Directory.CreateDirectory(journal);
            // D1b-178 : le banc des monstres charge les données du combat sans les services du serveur.
            using var journalDesMonstres = quoi == "monstres" ? BancRejeu.DemarrerLeBancDesMonstres(journal) : null;
            if (journalDesMonstres != null) { }
            else if (quoi == "sorts") BancRejeu.DemarrerLeBancDesSorts(journal);   // D1b-174 : le banc des sorts démarre avec ses données
            else BancRejeu.DemarrerLeMoteur(journal);
            await dire.WriteLineAsync("pret");

            if (quoi == "inventaire")
            {
                await dire.WriteLineAsync(JsonSerializer.Serialize(await BancRejeu.InventaireAsync(), Json));
                return 0;
            }
            while (await Console.In.ReadLineAsync() is { } requete)
            {
                ResultatBalayage resultat;
                if (quoi == "sorts")
                {
                    var cas = JsonSerializer.Deserialize<CasDeSort>(requete, Json)!;
                    resultat = await BancRejeu.EntourerAsync(cas.Id, r, () => BancRejeu.BalayerUnSortAsync(cas, r));
                }
                else
                {
                    var cas = JsonSerializer.Deserialize<CasDeMonstre>(requete, Json)!;
                    resultat = await BancRejeu.EntourerAsync(cas.Id, r, () => BancRejeu.BalayerUnMonstreAsync(cas, r));
                }
                await dire.WriteLineAsync(JsonSerializer.Serialize(resultat, Json));
            }
            return 0;
        }

        private static bool NomCopieValide(string nom) => nom.StartsWith(PrefixeCopieBalayage, StringComparison.Ordinal)
            && Guid.TryParseExact(nom[PrefixeCopieBalayage.Length..], "N", out _);

        private static bool EstOrdinaire(string chemin) => (File.GetAttributes(chemin) & FileAttributes.ReparsePoint) == 0;

        private static void NettoyerCopieBalayage(string copie)
        {
            string nom = Path.GetFileName(copie);
            if (!NomCopieValide(nom)) return;
            string marqueur = Path.Combine(copie, FichierProprietaire);
            try
            {
                if (!EstOrdinaire(copie) || !EstOrdinaire(marqueur)) return;
                if (File.Exists(Path.Combine(copie, FichierGarde))) return;
                using (var bail = new FileStream(marqueur, FileMode.Open, FileAccess.Read, FileShare.None))
                using (var lecteur = new StreamReader(bail))
                {
                    if (lecteur.ReadLine() != nom || !int.TryParse(lecteur.ReadLine(), out int pid) || pid <= 0
                        || !long.TryParse(lecteur.ReadLine(), NumberStyles.None, CultureInfo.InvariantCulture, out long debut) || debut <= 0)
                        return;
                    foreach (string entree in Directory.EnumerateFileSystemEntries(copie).Where(c => c != marqueur))
                    {
                        FileAttributes a = File.GetAttributes(entree);
                        if ((a & FileAttributes.Directory) != 0)
                            Directory.Delete(entree, recursive: (a & FileAttributes.ReparsePoint) == 0);
                        else File.Delete(entree);
                    }
                }
                File.Delete(marqueur);
                Directory.Delete(copie);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* actif ou à reprendre */ }
        }
    }
}
