using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;
using Astresang.Launcher.Lancement;

namespace Astresang.Launcher.Controle
{
    /// <summary>Ce qui lit les modules (DLL) chargés dans le jeu : le vrai processus, ou un faux dans les tests.</summary>
    public interface ILecteurModules
    {
        /// <summary>Les chemins complets des modules chargés ; null si le jeu est fermé, illisible, ou si ce numéro n'est
        /// plus celui du jeu (<paramref name="exe"/>).</summary>
        IReadOnlyList<string>? Lire(int pid, string exe);
    }

    /// <summary>Les modules du processus du jeu par Windows (sans droits particuliers : le jeu est lancé par le launcher).</summary>
    public sealed class LecteurModulesWindows : ILecteurModules
    {
        public IReadOnlyList<string>? Lire(int pid, string exe)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) return null;
                // Seulement le jeu lancé par ce launcher : un numéro repris par un autre programme n'est jamais lu.
                if (p.MainModule?.FileName is not string principal
                    || !string.Equals(Path.GetFullPath(principal), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) return null;
                var r = new List<string>();
                foreach (ProcessModule m in p.Modules)
                    using (m)
                        if (!string.IsNullOrEmpty(m.FileName)) r.Add(m.FileName);
                return r;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
            {
                return null;
            }
        }
    }

    /// <summary>Le jugement d'un relevé des modules : ceux qui méritent un signal « outil détecté », et rien d'autre.</summary>
    public static class JugeModules
    {
        /// <summary>
        /// Un module dont le nom est dans la liste des fichiers interdits (où qu'il soit : c'est un programme greffé sur le
        /// jeu) ; et, si le réglage est allumé et qu'une liste signée existe, une DLL chargée depuis le dossier du jeu qui
        /// n'est ni listée, ni dans un dossier de mods, ni dans un dossier ignoré. Les autres modules (Windows, pilotes,
        /// incrustations) ne sont ni jugés ni envoyés.
        /// </summary>
        public static List<FichierSignale> Juger(IEnumerable<string> modules, string racine, ListesRecues listes, ReglagesControle r,
            ISet<string>? listesDuJeu, CacheEmpreintes cache)
        {
            var sortie = new List<FichierSignale>();
            var vus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string racineComplete = Path.GetFullPath(racine).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            foreach (string m in modules)
            {
                if (!vus.Add(m)) continue;
                string nom = Path.GetFileName(m);
                bool demande = listes.DemandeEmpreinte(nom, r.ExtensionsEmpreinte);
                string empreinte = "";
                var ligne = listes.Interdit(nom, () => demande ? empreinte = cache.De(m) : "");
                if (ligne != null) { sortie.Add(new FichierSignale(nom, empreinte)); continue; }

                if (!r.SignalerInconnusDuDossier || listesDuJeu == null) continue;
                string complet;
                try { complet = Path.GetFullPath(m); } catch (Exception) { continue; }
                if (!complet.StartsWith(racineComplete, StringComparison.OrdinalIgnoreCase)) continue;
                string relatif = complet[racineComplete.Length..].Replace('\\', '/');
                if (r.DossiersMods.Concat(r.DossiersIgnores).Any(d => DansLeDossier(relatif, d))) continue;
                if (listesDuJeu.Contains(CheminSur.Cle(relatif))) continue;
                sortie.Add(new FichierSignale(nom, cache.De(m)));
            }
            return sortie;
        }

        private static bool DansLeDossier(string relatif, string dossier)
        {
            string d = dossier.Replace('\\', '/').Trim('/');
            return d.Length > 0 && relatif.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// L'étape « modules » (DL-12) : branchée après « demarrage », elle ne retient pas le lancement. En fond, quelques
    /// relevés des modules chargés dans le jeu (le premier après <see cref="ReglagesControle.PremierReleve"/>, quand le
    /// chargeur de mods a fini) ; un module de la liste des interdits = signal discret « outil détecté » (une fois par nom
    /// et par partie). Rien n'est dit au joueur, rien n'est envoyé des autres modules.
    /// </summary>
    public sealed class EtapeModules : IEtapeLancement
    {
        public const string NomEtape = "modules";
        public const string CleReleve = "modules";

        private readonly ClientControle _client;
        private readonly ReglagesControle _r;
        private readonly ILecteurModules _lecteur;
        private readonly Func<TimeSpan, CancellationToken, Task> _attendre;

        public EtapeModules(ClientControle client, ReglagesControle? reglages = null, ILecteurModules? lecteur = null,
            Func<TimeSpan, CancellationToken, Task>? attendre = null)
        {
            _client = client;
            _r = reglages ?? ReglagesControle.Actuels;
            _lecteur = lecteur ?? new LecteurModulesWindows();
            _attendre = attendre ?? ((d, a) => Task.Delay(d, a));
        }

        public string Nom => NomEtape;

        /// <summary>Le dernier relevé lancé (pour les tests).</summary>
        public Task<ReleveModules>? Dernier { get; private set; }

        public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            if (!_r.Actif || !_r.ModulesActif || c.Processus == null || _r.Releves == 0) return Task.FromResult(ResultatEtape.Suite());
            string racine = Path.GetDirectoryName(c.CheminClient) ?? "";
            var listes = ListesRecues.Charger(_r.DossierEtat);
            var processus = c.Processus;
            // Le relevé suit la partie, pas le lancement : il s'arrête quand le jeu se ferme.
            var fin = new CancellationTokenSource();
            _ = processus.Fin.ContinueWith(_ => fin.Cancel(), TaskScheduler.Default);
            var tache = Task.Run(() => Relever(c, processus.Id, racine, listes, fin.Token));
            Dernier = tache;
            c.Extra[CleReleve] = tache;
            return Task.FromResult(ResultatEtape.Suite());
        }

        private async Task<ReleveModules> Relever(ContexteLancement c, int pid, string racine, ListesRecues listes, CancellationToken fin)
        {
            var releve = new ReleveModules();
            var dejaSignales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cache = CacheEmpreintes.EnMemoire();
            try
            {
                for (int i = 0; i < _r.Releves; i++)
                {
                    await _attendre(i == 0 ? _r.PremierReleve : _r.EntreReleves, fin).ConfigureAwait(false);
                    var modules = _lecteur.Lire(pid, c.CheminClient);
                    if (modules == null) break;
                    releve.Releves++;
                    releve.Modules = modules.Count;
                    var listesDuJeu = c.Extra.TryGetValue(EtapeControle.CleListeDuJeu, out var l) ? l as ISet<string> : null;
                    var aSignaler = JugeModules.Juger(modules, racine, listes, _r, listesDuJeu, cache).Where(f => dejaSignales.Add(f.Nom)).ToList();
                    releve.Signales.AddRange(aSignaler.Select(f => f.Nom));
                    if (aSignaler.Count > 0)
                        releve.SignauxEnvoyes += await _client.Signaler(c.Jeton, c.Appareil, SortesSignal.OutilDetecte, aSignaler, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[Launcher] Relevé des modules arrêté : {ex.Message}"); }
            Console.WriteLine($"[Launcher] Modules du jeu : {releve.Releves} relevé(s), {releve.Modules} module(s), {releve.Signales.Count} signalé(s).");
            return releve;
        }
    }

    /// <summary>Ce que les relevés des modules ont vu (aucun chemin ni nom de module n'en sort, sauf ceux signalés).</summary>
    public sealed class ReleveModules
    {
        public int Releves { get; set; }
        public int Modules { get; set; }
        public List<string> Signales { get; } = new();
        public int SignauxEnvoyes { get; set; }
    }
}
