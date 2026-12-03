using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>
    /// Les recrues des Justiciers (étape D1b-313, succès 1030 « Bizutage ») : une quête « Formation des … année » finie
    /// entraîne la recrue suivante pas encore entraînée (supposée ; <c>datos\recrues_justiciers.json</c>).
    /// </summary>
    internal sealed class RecruesJusticiers
    {
        public const string Fichier = "recrues_justiciers.json";

        public HashSet<int> Quetes { get; } = new();
        public List<int> Recrues { get; } = new();

        private static readonly Lazy<RecruesJusticiers?> _actuelles = new(Charger);

        /// <summary>Pour les tests : d'autres données (null : le fichier de <c>datos</c>).</summary>
        internal static RecruesJusticiers? Forcees { get; set; }

        internal static RecruesJusticiers? Actuelles => Forcees ?? _actuelles.Value;

        internal static RecruesJusticiers Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = new RecruesJusticiers();
            foreach (var q in doc.RootElement.GetProperty("quetes").EnumerateArray()) r.Quetes.Add(q.GetInt32());
            foreach (var m in doc.RootElement.GetProperty("recrues").EnumerateArray()) r.Recrues.Add(m.GetInt32());
            return r;
        }

        /// <summary>La recrue que cette quête finie entraîne, ou null (autre quête, ou toutes déjà entraînées).</summary>
        internal int? Entrainee(int quete, Func<int, bool> dejaEntrainee)
            => Quetes.Contains(quete) ? Recrues.Cast<int?>().FirstOrDefault(m => !dejaEntrainee(m!.Value)) : null;

        private static RecruesJusticiers? Charger()
        {
            string chemin = Paths.Resolve(Fichier);
            try
            {
                if (!File.Exists(chemin)) return null;
                return Lire(File.ReadAllText(chemin));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                Console.WriteLine($"[Succès] {Fichier} illisible : {e.Message}");
                return null;
            }
        }
    }
}
