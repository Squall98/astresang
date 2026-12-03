using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Journaux.Combats;
using Microsoft.Data.Sqlite;

namespace Astresang.Rejeu
{
    /// <summary>
    /// Rejoue des combats notés, sans client, sur une copie des bases (étape D1a-16).
    ///
    ///   Astresang Rejeu.exe 12 13 14                  ces combats de bases\combats.db
    ///   Astresang Rejeu.exe 12 --combats x\combats.db un autre journal
    ///   Astresang Rejeu.exe 12 --bases x              une autre copie de world.db et auth.db
    ///   Astresang Rejeu.exe 12 --json                 le résultat en JSON
    ///   Astresang Rejeu.exe 12 --graine 7             une autre graine : ce que d'autres dés auraient donné
    ///   Astresang Rejeu.exe --autotest                le banc se contrôle lui-même, sans journal
    ///   Astresang Rejeu.exe --autotest-boss           pareil, un combat par boss de donjon
    ///   Astresang Rejeu.exe --autotest-quetes         pareil, un combat par combat à vagues de quête (D1a-35)
    ///   Astresang Rejeu.exe --autotest-quetes --au-bout [--donjon 2414]   chaque combat de quête joué jusqu'au bout (D1a-35b)
    ///   Astresang Rejeu.exe --bilan-ia boss --sortie x.json   le relevé des monstres qui jouent mal (D1a-29b)
    ///   Astresang Rejeu.exe --autotest-donjons        pareil, chaque donjon à vagues joué jusqu'au bout (D1a-33)
    ///   Astresang Rejeu.exe --autotest-donjons --donjon 81 --garder x\combats.db   un seul, et son journal gardé
    ///   Astresang Rejeu.exe --controle-racine         la racine et l'instance qu'aurait le moteur, sans le démarrer (D1b-120)
    ///   Astresang Rejeu.exe --autotest-salles [--donjon 72]   chaque salle des donjons à mécanique, sans vagues (D1a-38)
    ///
    /// Code de sortie : 0 si tout est identique, 1 si un combat s'écarte, 2 si le banc n'a pas pu
    /// tourner. Le mode d'emploi est dans docs/fight.md.
    /// </summary>
    internal static partial class Program
    {
        private const string Marqueur = ".astresang-root";

        private static async Task<int> Main(string[] args)
        {
            if (args.Length > 0 && args[0] == TravailleurBalayage) return await TravaillerAuBalayageAsync(args);
            if (args.Length > 0 && args[0] == "--balayage") return await BalayageAsync(args);
            var numeros = new List<long>();
            string? combats = null, bases = null;
            bool json = false, autotest = false, boss = false, quetes = false, donjons = false, auBout = false, salles = false;
            int? graine = null, seul = null;
            bool controle = false;
            string? journaux = null;
            // Le fichier d'instance d'un autre ne vaut pas pour le banc : il a le sien, nommé, dans sa copie.
            Environment.SetEnvironmentVariable(Astresang.Launcher.Instancia.VariableDeEntorno, null);
            string? bilanIa = null, sortie = null, sauf = null, garder = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--json") json = true;
                else if (args[i] == "--bilan-ia" && i + 1 < args.Length) { bilanIa = args[++i]; autotest = true; }
                else if (args[i] == "--sortie" && i + 1 < args.Length) sortie = args[++i];
                else if (args[i] == "--sauf" && i + 1 < args.Length) sauf = args[++i];
                else if (args[i] == "--journaux" && i + 1 < args.Length) journaux = args[++i];
                else if (args[i] == "--essai-zoeufs") { bilanIa = "zoeufs"; autotest = true; }
                else if (args[i] == "--autotest") autotest = true;
                else if (args[i] == "--autotest-boss") autotest = boss = true;
                else if (args[i] == "--autotest-quetes") autotest = quetes = true;
                else if (args[i] == "--autotest-donjons") autotest = donjons = true;
                else if (args[i] == "--etat-joueur" && i + 1 < args.Length && int.TryParse(args[i + 1], out int ej)) { EtatsDuJoueur.Add(ej); i++; }
                else if (args[i] == "--autotest-salles") autotest = salles = true;
                else if (args[i] == "--au-bout") auBout = true;
                else if (args[i] == "--controle-racine") controle = autotest = true;
                else if (args[i] == "--donjon" && i + 1 < args.Length && int.TryParse(args[i + 1], out int dj)) { seul = dj; i++; }
                else if (args[i] == "--garder" && i + 1 < args.Length) garder = args[++i];
                else if (args[i] == "--graine" && i + 1 < args.Length && int.TryParse(args[i + 1], out int g)) { graine = g; i++; }
                else if (args[i] == "--combats" && i + 1 < args.Length) combats = args[++i];
                else if (args[i] == "--bases" && i + 1 < args.Length) bases = args[++i];
                else if (long.TryParse(args[i].TrimStart('#'), out long n)) numeros.Add(n);
                else return Erreur($"Je ne comprends pas « {args[i]} ».");
            }
            if (numeros.Count == 0 && !autotest) return Erreur("Écrire : \"Astresang Rejeu.exe\" <n° de combat>… [--combats fichier] [--bases dossier] [--json], ou --autotest");

            string? racine = TrouverLaRacine(AppContext.BaseDirectory);
            if (racine == null) return Erreur("Dossier du serveur introuvable.");

            string basesReelles = bases ?? Path.Combine(racine, "bases");
            combats ??= Path.Combine(basesReelles, "combats.db");
            if (!autotest && !File.Exists(combats)) return Erreur($"Journal introuvable : {combats}");

            Console.OutputEncoding = System.Text.Encoding.UTF8;

            string copie = Path.Combine(racine, "bases", "rejeu-" + Environment.ProcessId);
            try
            {
                foreach (string vieille in Directory.GetDirectories(Path.Combine(racine, "bases"), "rejeu-*")) Nettoyer(vieille);
                var chrono = Stopwatch.StartNew();
                PreparerLaCopie(racine, basesReelles, copie);

                // Le serveur prend sa racine, et donc ses bases, du dossier de son programme. Ici,
                // c'est la copie : sinon le moteur écrirait dans les vraies bases. À faire avant la
                // moindre lecture de Paths, d'où la méthode à part, jamais mise en ligne. Rien du serveur n'est
                // nommé dans Main : la seule mention d'un de ses champs lance ses initialiseurs de module, qui
                // lisent Paths (D1b-120 : le banc prenait la racine du serveur et téléchargeait comme lui).
                AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", copie + Path.DirectorySeparatorChar);
                EntrerDansLaCopie(copie, journaux);
                if (controle) return ControlerLaRacine();
                if (bilanIa != null) return await BilanIaAsync(bilanIa, sauf, sortie, Path.Combine(copie, "journal"), chrono);
                return await RejouerAsync(autotest ? null : numeros, boss, quetes, donjons, salles, auBout, seul, garder, graine, combats, Path.Combine(copie, "journal"), json, chrono);
            }
            catch (Exception ex)
            {
                return Erreur(ex.ToString());
            }
            finally
            {
                Nettoyer(copie);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task<int> RejouerAsync(List<long>? numeros, bool boss, bool quetes, bool donjons, bool salles, bool auBout, int? seul, string? garder, int? graine, string combats, string journal, bool json, Stopwatch chrono)
        {
            var sortie = Console.Out;
            Directory.CreateDirectory(journal);

            // Le serveur parle beaucoup en démarrant, et le résultat doit se lire.
            Console.SetOut(BancRejeu.DossierDesJournaux != null
                ? new StreamWriter(Path.Combine(BancRejeu.DossierDesJournaux, "moteur.log")) { AutoFlush = true }
                : TextWriter.Null);
            BancRejeu.DemarrerLeMoteur(journal);
            long demarrage = chrono.ElapsedMilliseconds;

            var resultats = new List<ResultatRejeu>();
            if (numeros == null)
            {
                resultats = salles ? await BancRejeu.AutotestSallesAsync(seul)
                          : donjons ? await BancRejeu.AutotestDonjonsAsync(seul)
                          : quetes ? await BancRejeu.AutotestQuetesAsync(auBout, seul)
                          : boss ? await BancRejeu.AutotestBossAsync() : await BancRejeu.AutotestAsync();
            }
            else
            {
                var source = new MagasinCombats(combats, Path.Combine(Path.GetDirectoryName(combats) ?? "", "archives", "combats"));
                foreach (long n in numeros) resultats.Add(await BancRejeu.RejouerAsync(source, n, graine));
            }
            Console.SetOut(sortie);

            if (garder != null)
            {
                using var d = new SqliteConnection($"Data Source={Path.GetFullPath(garder).Replace('\\', '/')};Pooling=False");
                using var j = new SqliteConnection($"Data Source={Path.Combine(journal, "combats.db").Replace('\\', '/')};Mode=ReadOnly;Pooling=False");
                d.Open();
                j.Open();
                j.BackupDatabase(d);
            }

            if (json)
            {
                Console.WriteLine(JsonSerializer.Serialize(resultats, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
            }
            else
            {
                foreach (var r in resultats)
                {
                    Console.WriteLine(r.Identique
                        ? $"Combat n°{r.Combat} ({r.Genre}) : {r.Verdict}, {r.Lignes} lignes, {r.Actions} gestes rejoués, gagnant : {Gagnant(r.Gagnant)}."
                        : $"Combat n°{r.Combat} ({r.Genre}) : ÉCART. {r.Ecart}");
                    if (!r.Identique && r.Attendu.Length > 0)
                    {
                        Console.WriteLine($"  attendu : {r.Attendu}");
                        Console.WriteLine($"  obtenu  : {r.Obtenu}");
                    }
                }
                Console.WriteLine($"({demarrage / 1000.0:0.0} s pour démarrer, {(chrono.ElapsedMilliseconds - demarrage) / 1000.0:0.0} s pour rejouer.)");
            }
            return resultats.All(r => r.Identique) ? 0 : 1;
        }

        /// <summary>Le relevé des monstres qui jouent mal (D1a-29b) : « boss », « tous », ou des numéros « 58,85 ».</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task<int> BilanIaAsync(string qui, string? sauf, string? fichier, string journal, Stopwatch chrono)
        {
            var sortie = Console.Out;
            Directory.CreateDirectory(journal);
            // Avec --journaux, ce que le moteur raconte va à côté des journaux.
            Console.SetOut(BancRejeu.DossierDesJournaux != null
                ? new StreamWriter(Path.Combine(BancRejeu.DossierDesJournaux, "moteur.log")) { AutoFlush = true }
                : TextWriter.Null);
            BancRejeu.DemarrerLeMoteur(journal);

            if (qui == "zoeufs")
            {
                var recit = await BancRejeu.EssaiZoeufsAsync();
                Console.SetOut(sortie);
                foreach (var ligne in recit) Console.WriteLine(ligne);
                return 0;
            }
            var monstres = qui == "boss" ? BancRejeu.LesBoss()
                         : qui == "tous" ? BancRejeu.TousLesMonstres()
                         : qui.Split(',').Select(int.Parse).ToList();
            if (sauf != null) monstres = monstres.Except(sauf.Split(',').Select(int.Parse)).ToList();
            var bilans = await BancRejeu.BilanIaAsync(monstres);
            Console.SetOut(sortie);

            string texte = JsonSerializer.Serialize(bilans, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            if (fichier != null) File.WriteAllText(fichier, texte);
            else Console.WriteLine(texte);
            Console.Error.WriteLine($"{monstres.Count} monstres, {bilans.Count} bilans, {chrono.ElapsedMilliseconds / 1000.0:0.0} s.");
            return 0;
        }

        private static string Gagnant(string g) => g switch
        {
            "bleu" => "les bleus",
            "rouge" => "les rouges",
            JournalCombats.Annule => "personne (annulé)",
            _ => "pas fini",
        };

        private static string? TrouverLaRacine(string depart)
        {
            var d = new DirectoryInfo(depart);
            for (int i = 0; i < 6 && d != null; i++, d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, Marqueur))) return d.FullName;
            }
            return null;
        }

        /// <summary>
        /// Un dossier de serveur jetable : son marqueur, ses bases copiées par l'API de sauvegarde de
        /// SQLite (sûre même serveur allumé), et datos\ qui pointe sur le vrai (le moteur le lit).
        /// </summary>
        private static void PreparerLaCopie(string racine, string bases, string copie)
        {
            Directory.CreateDirectory(Path.Combine(copie, "bases"));
            File.WriteAllText(Path.Combine(copie, Marqueur), "");
            File.WriteAllText(Path.Combine(copie, "instancia.json"), "{ \"nombre\": \"rejeu\", \"desfase\": 900 }");

            foreach (string nom in new[] { "world.db", "auth.db", "reglages.db" })
            {
                string de = Path.Combine(bases, nom);
                if (!File.Exists(de)) continue;
                using var s = new SqliteConnection($"Data Source={de.Replace('\\', '/')};Mode=ReadOnly;Pooling=False");
                using var d = new SqliteConnection($"Data Source={Path.Combine(copie, "bases", nom).Replace('\\', '/')};Pooling=False");
                s.Open();
                d.Open();
                s.BackupDatabase(d);
            }

            var jonction = Process.Start(new ProcessStartInfo("cmd.exe",
                $"/c mklink /J \"{Path.Combine(copie, "datos")}\" \"{Path.Combine(racine, "datos")}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            jonction!.WaitForExit();
            if (jonction.ExitCode != 0) throw new IOException("Impossible de relier datos\\ à la copie.");
        }

        /// <summary>
        /// Ôte une copie. Le lien vers datos\ d'abord, et seul : c'est le vrai dossier qui est
        /// derrière. Le journal du serveur reste ouvert jusqu'à la fin du programme : ce qui ne part
        /// pas part au lancement suivant, sans rien dire.
        /// </summary>
        private static void Nettoyer(string copie)
        {
            try
            {
                string datos = Path.Combine(copie, "datos");
                if (Directory.Exists(datos))
                {
                    if ((File.GetAttributes(datos) & FileAttributes.ReparsePoint) == 0) return;
                    Directory.Delete(datos);
                }
                SqliteConnection.ClearAllPools();
                foreach (string f in Directory.EnumerateFiles(copie, "*", SearchOption.AllDirectories).ToList())
                {
                    try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                if (Directory.Exists(copie)) Directory.Delete(copie, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>La dernière porte avant le moteur : sa racine est la copie et l'instance a un nom, ou il ne part pas.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EntrerDansLaCopie(string copie, string? journaux)
        {
            string racine = Astresang.Launcher.Paths.Root;
            if (!string.Equals(Path.GetFullPath(racine).TrimEnd(Path.DirectorySeparatorChar),
                               Path.GetFullPath(copie).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                || Astresang.Launcher.Instancia.Actual.Nombre.Length == 0)
                throw new InvalidOperationException($"Le banc n'est pas isolé (racine {racine}) : il ne démarre pas.");
            BancRejeu.DossierDesJournaux = journaux;
            BancRejeu.EtatsDuJoueur.AddRange(EtatsDuJoueur);
        }

        /// <summary>
        /// <c>--etat-joueur n</c> (D1b-159) : gardé ici et passé au banc seulement une fois dans la copie
        /// (nommer le banc plus tôt lance ses initialiseurs sur les vraies bases).
        /// </summary>
        private static readonly System.Collections.Generic.List<int> EtatsDuJoueur = new();

        /// <summary>Ce que le moteur prendrait pour racine et pour instance. Il ne démarre pas : rien ne peut sortir.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ControlerLaRacine()
        {
            Console.WriteLine($"racine={Astresang.Launcher.Paths.Root}");
            Console.WriteLine($"instance={Astresang.Launcher.Instancia.Actual.Nombre}");
            return 0;
        }

        private static int Erreur(string texte)
        {
            Console.Error.WriteLine(texte);
            return 2;
        }
    }
}
