using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.World.Achievements;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.Content
{
    /// <summary>
    /// Étape D1b-255 : chaque succès du catalogue, jugé par le vrai moteur (AchievementLog.Holds).
    /// Pour chacun, deux personnages : « rien » (niveau 1, rien fait) et « témoin » (exactement ce que
    /// ses critères demandent : niveau, quêtes finies, compteurs, objets, métiers, succès d'avant).
    /// </summary>
    /// <remarks>
    /// Le témoin ne pose que des faits que le serveur sait produire (pas d'alignement, pas de saison,
    /// serveur classique) : un succès qu'il n'obtient pas reste refusé par le moteur. Avec la variable
    /// <c>SUCCES_MESURE</c> (chemin d'un fichier), le résultat de chaque succès y est écrit (mesure de
    /// l'étape, lue par son script) ; sans elle, le test vérifie seulement les règles.
    /// </remarks>
    public class AchievementCatalogueProofTests
    {
        private static bool Available => File.Exists(Paths.AchievementsJson);

        /// <summary>Un personnage fait de contraintes : chaque fait vaut ce qu'un terme a demandé.</summary>
        private sealed class Temoin : IAchievementFacts
        {
            public int Level { get; set; } = 1;
            public long MapId { get; set; }
            public HashSet<int> Fini { get; } = new HashSet<int>();
            public HashSet<int> EnCours { get; } = new HashSet<int>();
            public HashSet<int> Objectifs { get; } = new HashSet<int>();
            public Dictionary<(string, int), long> Compteurs { get; } = new Dictionary<(string, int), long>();
            public Dictionary<int, long> Objets { get; } = new Dictionary<int, long>();
            public List<(int Job, int Level)> Metiers { get; } = new List<(int, int)>();
            public int Quetes { get; set; }
            public int? AlignmentSide { get; set; }
            public int? AlignmentLevel { get; set; }
            public int? AlignmentRank { get; set; }

            public bool Finished(int questId) => Fini.Contains(questId);
            public bool Active(int questId) => EnCours.Contains(questId);
            public bool ObjectiveDone(int objectiveId) => Objectifs.Contains(objectiveId);
            public long Count(string counter, int id) => Compteurs.TryGetValue((counter, id), out long n) ? n : 0;
            public long ItemCount(int itemId) => Objets.TryGetValue(itemId, out long n) ? n : 0;
            public IEnumerable<(int Job, int Level)> Jobs => Metiers;
            public int FinishedQuests => Math.Max(Quetes, Fini.Count);
            public int ServerType => 0;
            public bool EarnedByAnotherOfTheAccount(int achievementId) => false;
        }

        private static IEnumerable<Condition> Termes(string critere)
        {
            var liste = new List<Condition>();
            if (string.IsNullOrWhiteSpace(critere)) return liste;
            Criterion.Evaluate(critere, c => { liste.Add(c); return Answer.Unknown; });
            return liste;
        }

        private static bool Nombre(string s, out long v) => long.TryParse(s, out v);

        /// <summary>Le personnage qui remplit les termes positifs (et laisse vides les négatifs).</summary>
        private static (Temoin Qui, List<int> Avant, long Points) Construire(Achievement a)
        {
            var t = new Temoin();
            var avant = new List<int>();
            long points = 0, niveauBas = 1, niveauHaut = long.MaxValue;
            var termes = a.Objectives.SelectMany(o => Termes(o.Criterion)).ToList();
            foreach (var c in termes)
            {
                char op = c.Operator;
                var args = c.Args;
                bool n0 = Nombre(args[0], out long v0);
                long v1 = args.Count > 1 && Nombre(args[1], out long x) ? x : 0;
                bool positif = op is '=' or '>';
                long voulu = op == '>' ? (args.Count > 1 ? v1 : v0) + 1 : (args.Count > 1 ? v1 : v0);
                switch (c.Code)
                {
                    case "PL":
                        if (op == '>') niveauBas = Math.Max(niveauBas, v0 + 1);
                        else if (op == '=') niveauBas = Math.Max(niveauBas, v0);
                        else if (op == '<') niveauHaut = Math.Min(niveauHaut, v0 - 1);
                        break;
                    case "Pm": if (op == '=') t.MapId = v0; break;
                    case "Qf": case "Qc": if (op == '=') t.Fini.Add((int)v0); break;
                    case "Qa": if (op == '=') t.EnCours.Add((int)v0); break;
                    case "Qo": if (positif) t.Objectifs.Add((int)v0); break;
                    case "OA": if (op == '=') avant.Add((int)v0); break;
                    case "Oa": if (positif) points = Math.Max(points, v0 + 1); break;
                    case "QQ": if (positif) t.Quetes = Math.Max(t.Quetes, (int)voulu); break;
                    case "EA":
                    case "Ea":
                        if (positif) t.Compteurs[(c.Code == "EA" ? AchievementCounters.HardChallenge : AchievementCounters.HardDungeonChallenge, AchievementCounters.Any)] = voulu;
                        break;
                    case "EM" when args.Count == 3:
                        if (positif && Nombre(args[1], out long fois))
                            t.Compteurs[(AchievementCounters.BeatenInDungeon, (int)v0)] = op == '>' ? fois + 1 : Math.Max(fois, 1);
                        break;
                    case "EM": case "Ef": case "EH": case "ES": case "EC": case "BRISE": case "Eu":
                    case "QF": case "HD": case "Et": case "Ez": case "EI":
                    case "EB": case "NC": case "EJ": case "ET": case "EY": case "EW": case "EZ":   // D1b-297
                        if (positif && n0) t.Compteurs[(c.Code, (int)v0)] = Math.Max(voulu, 1);
                        break;
                    // D1b-297 : guildatons, ligue du Kolizéum, camp, niveau et rang d'alignement.
                    case "NT": if (positif && n0) t.Compteurs[(c.Code, AchievementCounters.Any)] = voulu; break;
                    case "lB": if (op == '=' && n0) t.Compteurs[(c.Code, (int)v0)] = 1; break;
                    case "Ps": if (op == '=' && n0) t.AlignmentSide = (int)v0; break;
                    case "Pa": if (positif && n0) t.AlignmentLevel = Math.Max(t.AlignmentLevel ?? 0, (int)voulu); break;
                    case "Pr": if (op == '=' && n0) t.AlignmentRank ??= (int)v0; break;
                    case "PO":
                        if (positif && n0) t.Objets[(int)v0] = Math.Max(args.Count > 1 ? voulu : 1, 1);
                        break;
                    case "PJ":
                        if (positif && args[0] == "a") t.Metiers.Add((1, (int)voulu));
                        else if (positif && n0) t.Metiers.Add(((int)v0, (int)voulu));
                        break;
                    case "METIERS":
                        if (positif) for (int i = 0; i < voulu; i++) t.Metiers.Add((100 + i, (int)v0 + 1));
                        break;
                }
            }

            t.Level = (int)Math.Min(200, niveauHaut < niveauBas ? niveauBas : niveauBas);
            return (t, avant, points);
        }

        [Fact]
        public void Un_objet_utilise_compte_pour_les_succes_EI()
        {
            var t = new Temoin();
            var who = new AchievementCriterion.Who(t, _ => false, () => 0);
            Assert.Equal(Answer.False, AchievementCriterion.Judge("(EI>27734,499)", who));
            t.Compteurs[(AchievementCounters.Used, 27734)] = 499;
            Assert.Equal(Answer.False, AchievementCriterion.Judge("(EI>27734,499)", who));
            t.Compteurs[(AchievementCounters.Used, 27734)] = 500;
            Assert.Equal(Answer.True, AchievementCriterion.Judge("(EI>27734,499)", who));
            Assert.Equal(Answer.False, AchievementCriterion.Judge("(EI>27980,0|EI>28280,0)", who));
            t.Compteurs[(AchievementCounters.Used, 28280)] = 1;
            Assert.Equal(Answer.True, AchievementCriterion.Judge("(EI>27980,0|EI>28280,0)", who));
            Assert.Contains(new AchievementSignal("EI", 27734), AchievementCriterion.WakesOn("(EI>27734,499)"));
        }

        private sealed record Ligne(int Id, string Nom, int Niveau, int Points, string Visibilite, string[] Types,
            string[] NonJuges, bool Rien, bool Temoin, string? Bloque, int[] Objets, long Xp, long Kamas);

        [Fact]
        public void Chaque_succes_du_catalogue_est_juge_par_le_moteur()
        {
            if (!Available) return;
            var book = new AchievementCatalogue();
            var juges = new HashSet<string>(AchievementCriterion.Judged, StringComparer.Ordinal);
            var lignes = new List<Ligne>();
            var parPoints = book.Every.OrderByDescending(x => x.Points).ToList();

            foreach (var a in book.Every.OrderBy(x => x.Id))
            {
                var types = a.Objectives.SelectMany(o => Termes(o.Criterion)).Select(c => c.Code)
                    .Concat(a.Objectives.Where(o => o.Criterion.Length == 0).Select(_ => "(absent)"))
                    .Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
                var nonJuges = types.Where(x => !juges.Contains(x)).ToArray();

                // Rien : un personnage neuf n'a aucun succès par ses seuls critères.
                bool rien = new AchievementLog(book, new Temoin()).Holds(a.Id);

                var (qui, avant, points) = Construire(a);
                var log = new AchievementLog(book, qui);
                foreach (int p in avant) log.Restore(p, false);
                foreach (var autre in parPoints)
                {
                    if (log.Points >= points) break;
                    if (autre.Id != a.Id && !avant.Contains(autre.Id)) log.Restore(autre.Id, false);
                }

                bool temoin = log.Holds(a.Id);
                string? bloque = null;
                if (!temoin)
                {
                    var who = new AchievementCriterion.Who(qui, log.Has, () => log.Points, book.Supplement.ItemsToObtain);
                    if (AchievementCriterion.Judge(a.Visibility, who) != Answer.True) bloque = "visibilite " + a.Visibility;
                    else bloque = a.Objectives.Select(o => o.Criterion)
                        .FirstOrDefault(c => c.Length == 0 || AchievementCriterion.Judge(c, who) != Answer.True) ?? "?";
                    if (bloque.Length == 0) bloque = "(objectif sans critère)";
                }

                // Récompense : les lignes que la fenêtre choisirait pour le témoin, au niveau du succès.
                var owed = a.Rewards.Where(r => log.JudgeReward(r) == Answer.True).ToList();
                var (xp, kamas) = Astresang.Server.Managers.Achievements.Amounts(a, owed, Math.Max(1, a.Level));
                var objets = owed.SelectMany(r => r.Items.Select(i => i.Item)).Distinct().ToArray();

                lignes.Add(new Ligne(a.Id, a.Name, a.Level, a.Points, a.Visibility, types, nonJuges, rien, temoin,
                                     bloque, objets, xp, kamas));
            }

            Assert.True(lignes.Count > 2_700);

            // Jamais un succès donné pour rien (sauf ceux qu'un critère négatif seul suffit à tenir, listés).
            var gratuits = lignes.Where(l => l.Rien).Select(l => l.Id).ToList();
            Assert.True(gratuits.Count < 20, "donnés à un personnage neuf : " + string.Join(", ", gratuits));

            // Un succès dont tous les termes sont jugés est obtenu par son témoin, sauf ceux que le jeu cache.
            var rates = lignes.Where(l => l.NonJuges.Length == 0 && !l.Temoin && l.Visibilite.Length == 0).ToList();
            string? sortie = Environment.GetEnvironmentVariable("SUCCES_MESURE");
            if (!string.IsNullOrEmpty(sortie))
                File.WriteAllText(sortie, JsonSerializer.Serialize(lignes, new JsonSerializerOptions { WriteIndented = false }));
            Assert.True(rates.Count < 60, "jugés mais jamais tenus : " + string.Join(", ", rates.Take(40).Select(l => $"{l.Id} [{l.Bloque}]")));
        }
    }
}
