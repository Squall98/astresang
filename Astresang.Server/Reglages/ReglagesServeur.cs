using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Le seul point d'entrée des réglages pour le reste du serveur.
    ///
    /// Le jeu lit : <c>ReglagesServeur.Entier("depart.kamas")</c>, <c>ReglagesServeur.Booleen(…)</c>.
    /// Tant que <see cref="Initialiser"/> n'a pas été appelé (les tests des autres modules, les
    /// outils), on lit les valeurs de départ et rien n'est gardé : un module n'a jamais à savoir si
    /// les réglages sont chargés.
    /// </summary>
    public static class ReglagesServeur
    {
        private static ServiceReglages? _actuel;
        private static readonly object Verrou = new();

        /// <summary>Le nom de la base des réglages, dans le dossier des bases de la copie.</summary>
        public const string NomDeLaBase = "reglages.db";

        /// <summary>Les réglages du serveur qui tourne.</summary>
        public static ServiceReglages Actuel
        {
            get
            {
                if (_actuel != null) return _actuel;
                lock (Verrou) return _actuel ??= new ServiceReglages(DeclaresDans(typeof(ReglagesServeur).Assembly),
                                                                     null, Profil.Developpement);
            }
        }

        /// <summary>
        /// Charge les réglages de cette copie : la base <c>bases\reglages.db</c> et le profil.
        /// Au démarrage, avant les modules (ils lisent leurs réglages en s'initialisant).
        /// </summary>
        public static ServiceReglages Initialiser(string dossierDesBases, Profil profil)
        {
            var service = new ServiceReglages(DeclaresDans(typeof(ReglagesServeur).Assembly),
                                              new MagasinReglages(Path.Combine(dossierDesBases, NomDeLaBase)),
                                              profil);
            lock (Verrou) _actuel = service;
            return service;
        }

        /// <summary>Pour les tests : met un service donné à la place (null = revenir aux valeurs de départ).</summary>
        internal static void Remplacer(ServiceReglages? service)
        {
            lock (Verrou) _actuel = service;
        }

        public static string Valeur(string cle) => Actuel.Valeur(cle);
        public static bool Booleen(string cle) => Actuel.Booleen(cle);
        public static long Entier(string cle) => Actuel.Entier(cle);

        /// <summary>
        /// Tous les réglages déclarés dans un assemblage : chaque classe <see cref="IDeclareReglages"/>
        /// (non abstraite, avec un constructeur sans paramètre) donne les siens.
        /// </summary>
        public static List<Reglage> DeclaresDans(Assembly assemblage)
        {
            var reglages = new List<Reglage>();
            foreach (var type in TypesDe(assemblage)
                         .Where(t => typeof(IDeclareReglages).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
                         .OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                if (type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                                        Type.EmptyTypes) == null) continue;
                var declarant = (IDeclareReglages)Activator.CreateInstance(type, nonPublic: true)!;
                reglages.AddRange(declarant.Declarer());
            }
            return reglages;
        }

        internal static IEnumerable<Type> TypesDe(Assembly assemblage)
        {
            try { return assemblage.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null)!; }
        }
    }
}
