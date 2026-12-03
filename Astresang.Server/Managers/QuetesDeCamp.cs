using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.World.Quests;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-235 : les quêtes de la compétition Kohrog / Lantamaï (Kilukru, Krokilles, Cristal Rasha,
    /// métiers vulkains), données par <c>datos/quetes_camps.json</c>.
    /// </summary>
    /// <remarks>
    /// Chaque étape y porte un objectif par clan et un objectif-repère « Engagez-vous auprès de l'équipe
    /// de Lantamaï ou Kohrog » (texte libre, sans carte). Le moteur ne passe une étape que tous ses
    /// objectifs faits (<see cref="QuestLog.Tick"/>) : l'objectif de l'autre clan et le repère ne se
    /// fermaient jamais. Source de la règle : la condition de ces quêtes,
    /// <c>(Qf=934&amp;Pm=76284416)|(Qf=935&amp;Pm=76286989)</c> (datos/quests_3.6.10.10.json) — on ne les
    /// prend qu'engagé, chez son propre chef — et les guides (« la quête se lance après avoir rejoint
    /// l'un des deux clans », on rend tout à son chef de clan). Le repère est donc déjà vrai au départ,
    /// et l'objectif de l'autre camp est hors de portée : les deux se ferment dès que la quête est en cours.
    /// </remarks>
    public static class QuetesDeCamp
    {
        /// <summary>Une quête de camp : son repère, et l'objectif propre à chaque camp (quête de camp → objectif).</summary>
        public sealed record Regle(int Quete, int Repere, IReadOnlyDictionary<int, int> ParCamp);

        /// <summary>Les règles lues, avec les quêtes qui donnent le camp (934 Kohrog, 935 Lantamaï).</summary>
        public sealed record Livre(IReadOnlyList<int> Camps, IReadOnlyList<Regle> Regles)
        {
            public static readonly Livre Vide = new(Array.Empty<int>(), Array.Empty<Regle>());
        }

        private static Livre? _livre;

        /// <summary>Le fichier du serveur, lu une fois. Absent ou illisible : aucune règle, comme avant.</summary>
        public static Livre Charge => _livre ??= Lire(Astresang.Launcher.Paths.Resolve("quetes_camps.json"));

        /// <summary>Lit <c>quetes_camps.json</c>. Pure, pour les tests.</summary>
        public static Livre Lire(string fichier)
        {
            try
            {
                if (!System.IO.File.Exists(fichier)) return Livre.Vide;
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(fichier));
                var camps = new List<int>();
                foreach (var c in doc.RootElement.GetProperty("camps").EnumerateArray())
                    camps.Add(c.GetProperty("quete").GetInt32());

                var regles = new List<Regle>();
                foreach (var q in doc.RootElement.GetProperty("quetes").EnumerateArray())
                {
                    var parCamp = new Dictionary<int, int>();
                    foreach (var p in q.GetProperty("parCamp").EnumerateObject())
                        parCamp[int.Parse(p.Name)] = p.Value.GetInt32();
                    regles.Add(new Regle(q.GetProperty("quete").GetInt32(), q.GetProperty("repere").GetInt32(), parCamp));
                }
                return new Livre(camps, regles);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or System.IO.IOException
                                           or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                Console.WriteLine($"[Quêtes] quetes_camps.json illisible : {ex.Message}");
                return Livre.Vide;
            }
        }

        /// <summary>
        /// Le camp du personnage : la quête de camp qu'il a finie (934 ou 935), ou 0 s'il n'en a fini
        /// aucune — ou les deux, ce que les conditions interdisent (Qf!935 / Qf!934) : on ne tranche pas.
        /// </summary>
        public static int CampDe(QuestLog log, Livre livre)
        {
            int camp = 0;
            foreach (int c in livre.Camps)
            {
                if (!log.Finished(c)) continue;
                if (camp != 0) return 0;
                camp = c;
            }
            return camp;
        }

        /// <summary>
        /// Les objectifs à fermer maintenant : pour chaque quête de camp en cours, le repère et l'objectif
        /// des autres camps, s'ils sont dans l'étape en cours et pas encore faits. Pure.
        /// </summary>
        public static List<(int Quete, int Objectif)> AFermer(QuestLog log, QuestCatalogue book, Livre livre)
        {
            var sortie = new List<(int, int)>();
            int camp = CampDe(log, livre);
            if (camp == 0) return sortie;

            foreach (var regle in livre.Regles)
            {
                var run = log.Run(regle.Quete);
                if (run == null || run.Finished) continue;
                var step = book.Step(run.StepId);
                if (step == null) continue;

                var voulus = new List<int> { regle.Repere };
                foreach (var (autreCamp, objectif) in regle.ParCamp)
                    if (autreCamp != camp) voulus.Add(objectif);

                foreach (var objective in step.Objectives)
                    if (voulus.Contains(objective.Id) && !run.Done.Contains(objective.Id))
                        sortie.Add((regle.Quete, objective.Id));
            }
            return sortie;
        }

        private static readonly System.Threading.AsyncLocal<bool> _dedans = new();

        /// <summary>
        /// Ferme ce que <see cref="AFermer"/> trouve, par <see cref="Quests.TickAsync"/> (mêmes trames que
        /// tout autre objectif). Appelé au début d'une quête et en arrivant sur une carte (les quêtes déjà
        /// en cours avant cette règle).
        /// </summary>
        internal static async Task FermerAsync(NetworkStream stream)
        {
            var log = Quests.Log;
            var book = Quests.Book;
            if (log == null || book == null || _dedans.Value) return;
            _dedans.Value = true;
            try
            {
                foreach (var (quete, objectif) in AFermer(log, book, Charge))
                {
                    Console.WriteLine($"[Quêtes] Objectif {objectif} de la quête {quete} fermé par le camp (quetes_camps.json).");
                    await Quests.TickAsync(stream, quete, objectif);
                }
            }
            finally { _dedans.Value = false; }
        }
    }
}
