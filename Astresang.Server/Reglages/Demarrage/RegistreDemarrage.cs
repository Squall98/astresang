using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace Astresang.Server.Reglages.Demarrage
{
    /// <summary>
    /// Un module que le serveur démarre : son nom, ce qu'il attend, et ce qu'il fait.
    /// </summary>
    /// <param name="Nom">Unique ; donne aussi son interrupteur « module.&lt;nom&gt;.actif ».</param>
    /// <param name="Role">Ce qu'il fait, en mots simples (liste des modules, panel).</param>
    /// <param name="Demarrer">Ce qu'il lance.</param>
    public sealed record ModuleDemarrage(string Nom, string Role, Action Demarrer)
    {
        /// <summary>Les modules qui doivent avoir démarré avant lui.</summary>
        public IReadOnlyList<string> Apres { get; init; } = Array.Empty<string>();

        /// <summary>Les modules qui doivent démarrer après lui (pour s'insérer avant un module existant).</summary>
        public IReadOnlyList<string> Avant { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Vrai si le jeu ne tient pas debout sans lui : pas d'interrupteur. Un module qu'on peut
        /// couper a « module.&lt;nom&gt;.actif », qui prend effet au redémarrage.
        /// </summary>
        public bool Essentiel { get; init; }

        /// <summary>La clé de son interrupteur.</summary>
        public string CleInterrupteur => $"module.{Nom.ToLowerInvariant()}.actif";
    }

    /// <summary>
    /// Ce qui fournit des modules au registre. Pour ajouter un module au démarrage, on écrit une
    /// classe qui implémente cette interface, dans son propre fichier : le registre la trouve tout
    /// seul. Plus personne ne touche à <c>Program.cs</c> ni à une liste commune.
    /// </summary>
    public interface IFournitModules
    {
        IEnumerable<ModuleDemarrage> Modules();
    }

    /// <summary>Ce qu'a fait un module au démarrage.</summary>
    public sealed record DemarrageModule(string Nom, bool Lance, string Raison, TimeSpan Duree);

    /// <summary>
    /// Le registre de démarrage : trouve les modules, les met dans l'ordre (chacun après ce qu'il
    /// attend, sinon dans l'ordre où ils sont déclarés), saute ceux qui sont coupés, et les lance
    /// en notant le temps de chacun.
    /// </summary>
    public static class RegistreDemarrage
    {
        /// <summary>Les modules déclarés dans un assemblage, dans l'ordre de déclaration.</summary>
        /// <remarks>
        /// <see cref="ModulesExistants"/> d'abord (ce sont ceux de toujours, dans leur ordre de
        /// toujours), puis les autres fournisseurs par nom de classe : un nouveau module se range
        /// derrière, sauf s'il dit <c>Avant</c>.
        /// </remarks>
        public static List<ModuleDemarrage> Decouvrir(Assembly assemblage)
        {
            var fournisseurs = ReglagesServeur.TypesDe(assemblage)
                .Where(t => typeof(IFournitModules).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
                .Where(t => t.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                                             Type.EmptyTypes) != null)
                .OrderBy(t => t == typeof(ModulesExistants) ? 0 : 1)
                .ThenBy(t => t.FullName, StringComparer.Ordinal);

            var modules = new List<ModuleDemarrage>();
            foreach (var type in fournisseurs)
                modules.AddRange(((IFournitModules)Activator.CreateInstance(type, nonPublic: true)!).Modules());
            return modules;
        }

        /// <summary>
        /// L'ordre de démarrage : chacun après tout ce qu'il attend ; à égalité, l'ordre de
        /// déclaration, un module qui dit <c>Avant</c> prenant la place de celui qu'il précède (avec ce
        /// qu'il attend lui-même). Refuse les noms en double, les dépendances inconnues, les boucles, et un
        /// module essentiel qui attendrait un module qu'on peut couper.
        /// </summary>
        public static List<ModuleDemarrage> Ordonner(IReadOnlyList<ModuleDemarrage> modules)
        {
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < modules.Count; i++)
            {
                if (!index.TryAdd(modules[i].Nom, i))
                    throw new InvalidOperationException($"Le module « {modules[i].Nom} » est déclaré deux fois.");
            }

            // i doit passer avant j : arc i -> j.
            var suivants = modules.Select(_ => new List<int>()).ToArray();
            var attend = new int[modules.Count];
            void Arc(int avant, int apres)
            {
                suivants[avant].Add(apres);
                attend[apres]++;
            }

            for (int j = 0; j < modules.Count; j++)
            {
                foreach (string nom in modules[j].Apres)
                {
                    if (!index.TryGetValue(nom, out int i))
                        throw new InvalidOperationException($"Le module « {modules[j].Nom} » attend « {nom} », qui n'existe pas.");
                    if (modules[j].Essentiel && !modules[i].Essentiel)
                        throw new InvalidOperationException(
                            $"Le module essentiel « {modules[j].Nom} » attend « {nom} », qu'on peut couper.");
                    Arc(i, j);
                }
                foreach (string nom in modules[j].Avant)
                {
                    if (!index.TryGetValue(nom, out int k))
                        throw new InvalidOperationException($"Le module « {modules[j].Nom} » doit passer avant « {nom} », qui n'existe pas.");
                    Arc(j, k);
                }
            }

            // Le rang de chacun. Sans lui, la cible d'un « Avant » attendait un module déclaré bien plus
            // loin, et tous ceux d'entre les deux passaient devant elle (étape D1b-123).
            var rang = Enumerable.Range(0, modules.Count).ToArray();
            bool change = true;
            while (change)
            {
                change = false;
                void Avancer(int lequel, int a)
                {
                    if (rang[lequel] <= a) return;
                    rang[lequel] = a;
                    change = true;
                }
                for (int j = 0; j < modules.Count; j++)
                {
                    foreach (string nom in modules[j].Avant) Avancer(j, rang[index[nom]]);
                    if (rang[j] < j)
                        foreach (string nom in modules[j].Apres) Avancer(index[nom], rang[j]);
                }
            }

            var prets = new SortedSet<(int Rang, int Module)>(
                Enumerable.Range(0, modules.Count).Where(i => attend[i] == 0).Select(i => (rang[i], i)));
            var ordre = new List<ModuleDemarrage>(modules.Count);
            while (prets.Count > 0)
            {
                var premier = prets.Min;
                prets.Remove(premier);
                int i = premier.Module;
                ordre.Add(modules[i]);
                foreach (int j in suivants[i])
                {
                    if (--attend[j] == 0) prets.Add((rang[j], j));
                }
            }

            if (ordre.Count != modules.Count)
            {
                var bloques = modules.Where((m, i) => attend[i] > 0).Select(m => m.Nom);
                throw new InvalidOperationException("Les modules s'attendent en boucle : " + string.Join(", ", bloques) + ".");
            }
            return ordre;
        }

        /// <summary>
        /// Lance les modules dans l'ordre. Un module coupé (son interrupteur à « non ») ne démarre
        /// pas, ni ceux qui l'attendent. Une erreur dans un module arrête tout : le serveur ne
        /// démarre pas à moitié.
        /// </summary>
        public static List<DemarrageModule> ToutDemarrer(IReadOnlyList<ModuleDemarrage> modules,
                                                         ServiceReglages reglages,
                                                         Action<string>? journal = null)
        {
            journal ??= Console.WriteLine;
            var bilan = new List<DemarrageModule>();
            var sautes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var module in Ordonner(modules))
            {
                string? raison = null;
                if (!module.Essentiel && reglages.Existe(module.CleInterrupteur) && !reglages.Booleen(module.CleInterrupteur))
                    raison = "coupé (" + module.CleInterrupteur + ")";
                else
                {
                    string? manque = module.Apres.FirstOrDefault(sautes.Contains);
                    if (manque != null) raison = $"il attend « {manque} », qui ne démarre pas";
                }

                if (raison != null)
                {
                    sautes.Add(module.Nom);
                    journal($"[Démarrage] {module.Nom} : pas lancé, {raison}.");
                    bilan.Add(new DemarrageModule(module.Nom, false, raison, TimeSpan.Zero));
                    continue;
                }

                var chrono = Stopwatch.StartNew();
                try
                {
                    module.Demarrer();
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Le module « {module.Nom} » n'a pas pu démarrer : {ex.Message}", ex);
                }
                chrono.Stop();
                bilan.Add(new DemarrageModule(module.Nom, true, "", chrono.Elapsed));
            }

            int lances = bilan.Count(b => b.Lance);
            var lents = bilan.Where(b => b.Lance).OrderByDescending(b => b.Duree).Take(3)
                             .Select(b => $"{b.Nom} {b.Duree.TotalSeconds:0.0} s");
            journal($"[Démarrage] {lances} modules lancés sur {bilan.Count} " +
                    $"({bilan.Sum(b => b.Duree.TotalSeconds):0.0} s ; les plus longs : {string.Join(", ", lents)}).");
            return bilan;
        }
    }

    /// <summary>
    /// L'interrupteur de chaque module qu'on peut couper : « module.&lt;nom&gt;.actif », allumé au
    /// départ, pris en compte au redémarrage.
    /// </summary>
    internal sealed class ReglagesDesModules : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
            => RegistreDemarrage.Decouvrir(typeof(ReglagesDesModules).Assembly)
                .Where(m => !m.Essentiel)
                .Select(m => Reglage.OuiNon(m.CleInterrupteur, "Modules", $"Module « {m.Nom} » : {m.Role}", true)
                             with { PriseEffet = PriseEffet.AuRedemarrage });
    }
}
