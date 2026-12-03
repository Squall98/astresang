using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang.Commun
{
    /// <summary>
    /// Astresang (étape D1b-02) : le registre des patchs du mod. Ce que le mod change dans le jeu,
    /// sujet par sujet (un fichier de <c>AstresangFix\Astresang\</c> = un sujet, règle 23), relevé dans
    /// Harmony au démarrage, plus les patchs posés à la main (<see cref="Noter"/>), réussis ou ratés.
    /// Sert à savoir en un coup d'œil ce que fait le mod d'une copie (D1b-04 : un seul mod selon le
    /// serveur ; DP-30 : mods autorisés).
    /// </summary>
    /// <remarks>
    /// Journal : « [Astresang] Patchs : N méthodes du jeu touchées, M sujets » puis une ligne par sujet
    /// « [Astresang] Patchs › Sujet : k méthode(s) (Classe.Méthode, …) », et une ligne par patch raté.
    /// </remarks>
    public static class RegistrePatchs
    {
        /// <summary>Un patch : son sujet, la méthode du jeu visée, s'il est posé.</summary>
        public sealed class Patch
        {
            public string Sujet = "";
            public string Cible = "";
            public bool Pose;
            public string Erreur;
        }

        private static readonly List<Patch> Manuels = new List<Patch>();
        private static readonly List<Patch> Releves = new List<Patch>();
        private static readonly object Verrou = new object();

        /// <summary>Tous les patchs connus (relevés et notés à la main).</summary>
        public static IReadOnlyList<Patch> Tous
        {
            get { lock (Verrou) return Releves.Concat(Manuels).ToList(); }
        }

        /// <summary>Note un patch posé à la main (dans un <c>try</c>) : réussi, ou raté avec son erreur.</summary>
        public static void Noter(string sujet, string cible, bool pose, string erreur = null)
        {
            lock (Verrou) Manuels.Add(new Patch { Sujet = sujet ?? "", Cible = cible ?? "", Pose = pose, Erreur = erreur });
        }

        /// <summary>
        /// Relève dans Harmony ce que ce mod a patché et l'écrit au journal. Appelé une fois, à la fin
        /// du démarrage du mod (une ligne dans <c>Class1.cs</c>).
        /// </summary>
        public static void Relever(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            JournalSansSecrets.Brancher(harmony);
            try
            {
                var trouves = new List<Patch>();
                foreach (MethodBase cible in harmony.GetPatchedMethods())
                {
                    var info = HarmonyLib.Harmony.GetPatchInfo(cible);
                    if (info == null) continue;
                    var miens = info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)
                                    .Where(p => p.owner == harmony.Id);
                    foreach (var p in miens)
                    {
                        trouves.Add(new Patch
                        {
                            Sujet = Sujet(p.PatchMethod?.DeclaringType),
                            Cible = $"{cible.DeclaringType?.Name}.{cible.Name}",
                            Pose = true,
                        });
                    }
                }
                lock (Verrou)
                {
                    Releves.Clear();
                    Releves.AddRange(trouves.GroupBy(p => p.Sujet + "|" + p.Cible).Select(g => g.First()));
                }
                Ecrire(log);
            }
            catch (Exception ex)
            {
                log.Warning($"Patchs : relevé impossible ({ex.Message}).");
            }
        }

        /// <summary>
        /// Le sujet d'une classe de patch : le dossier ou le fichier sous <c>AstresangFix.Astresang</c>
        /// (« ZeroAnkama », « Identite »), ou « AstresangFix (origine) » pour le code de Keka Bron.
        /// </summary>
        internal static string Sujet(Type type)
        {
            if (type == null) return "?";
            while (type.DeclaringType != null) type = type.DeclaringType;
            string ns = type.Namespace ?? "";
            const string racine = "AstresangFix.Astresang";
            if (ns == racine)
            {
                // Les classes de patch d'un fichier portent son nom en tête (ZeroAnkamaSocket, TextesDefisIntPatch) :
                // le sujet est la plus courte classe du même dossier dont le nom commence le leur.
                string nom = type.Name;
                string sujet = Sujets(type.Assembly).Where(n => n != nom && nom.StartsWith(n, StringComparison.Ordinal))
                                                    .OrderBy(n => n.Length).FirstOrDefault();
                return sujet ?? nom;
            }
            if (ns.StartsWith(racine + ".", StringComparison.Ordinal)) return ns.Substring(racine.Length + 1).Split('.')[0];
            return "AstresangFix (origine)";
        }

        private static List<string> _sujets;

        private static List<string> Sujets(Assembly assemblage)
        {
            if (_sujets != null) return _sujets;
            Type[] types;
            try { types = assemblage.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            return _sujets = types.Where(t => t.Namespace == "AstresangFix.Astresang" && t.DeclaringType == null)
                                  .Select(t => t.Name).Distinct().ToList();
        }

        private static void Ecrire(MelonLogger.Instance log)
        {
            var tous = Tous;
            var poses = tous.Where(p => p.Pose).ToList();
            var parSujet = poses.GroupBy(p => p.Sujet).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            log.Msg($"Patchs : {poses.Select(p => p.Cible).Distinct().Count()} méthodes du jeu touchées, {parSujet.Count} sujets.");
            foreach (var g in parSujet)
            {
                var cibles = g.Select(p => p.Cible).Distinct().ToList();
                string liste = string.Join(", ", cibles.Take(6)) + (cibles.Count > 6 ? $", … (+{cibles.Count - 6})" : "");
                log.Msg($"Patchs › {g.Key} : {cibles.Count} méthode(s) ({liste})");
            }
            foreach (var p in tous.Where(p => !p.Pose))
                log.Warning($"Patchs › {p.Sujet} : {p.Cible} NON posé ({p.Erreur}).");
        }
    }
}
