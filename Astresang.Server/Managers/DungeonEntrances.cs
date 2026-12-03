using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les entrées de donjon que le monde n'avait pas (étape D1b-121), lues dans
    /// <c>datos/entrees_donjons.json</c> : le gardien et sa case, la case d'arrivée, la sortie.
    /// </summary>
    /// <remarks>
    /// Le fichier dit la source de chaque valeur. Les gardiens se posent une fois le monde et ses
    /// modèles chargés, sans doubler un PNJ déjà là ni remettre celui que le staff a retiré.
    /// </remarks>
    public static class DungeonEntrances
    {
        public const string Fichier = "entrees_donjons.json";

        public sealed record Pose(long Carte, int Pnj, int Case, int Orientation);

        public sealed record Sortie(int Donjon, Pose Gardien, long Reponse);

        public sealed class Fiche
        {
            public int Donjon { get; init; }
            public int Gardien { get; init; }
            public int CaseDuGardien { get; init; }
            public int Orientation { get; init; }
            public int CaseArrivee { get; init; }
            public int CaseDevant { get; init; }
            public long Sortie { get; init; }
            public List<long> Combats { get; init; } = new();
            public bool SiParcoursAbsent { get; init; }
            public List<int>? Boss { get; init; }
            public DungeonDoor.Options? Repliques { get; init; }
        }

        private static readonly object _verrou = new();
        private static bool _lu;
        private static readonly Dictionary<int, Fiche> _fiches = new();
        private static readonly List<Sortie> _sorties = new();
        private static long _debutExpeditions = DungeonDoor.Expedition;
        private static long _finExpeditions = DungeonDoor.ExpeditionEnd;

        public static IReadOnlyDictionary<int, Fiche> Fiches { get { Lire(); return _fiches; } }

        public static IReadOnlyList<Sortie> Sorties { get { Lire(); return _sorties; } }

        /// <summary>Cette réplique appartient-elle aux Expéditions plutôt qu'au donjon de base ?</summary>
        public static bool EstDUneExpedition(long replique)
        {
            Lire();
            return replique >= _debutExpeditions && replique < _finExpeditions;
        }

        /// <summary>Ce que le fichier change à un donjon du client. Rend vrai s'il l'a changé.</summary>
        internal static bool Appliquer(DungeonManager.Dungeon donjon)
        {
            if (!Fiches.TryGetValue(donjon.Id, out var fiche)) return false;

            if (fiche.Sortie != 0) donjon.ExitMapId = fiche.Sortie;
            if (fiche.Boss != null)
            {
                donjon.Bosses.Clear();
                donjon.Bosses.AddRange(fiche.Boss);
            }
            bool appliqueCombats = fiche.Combats.Count != 0
                && (!fiche.SiParcoursAbsent || !Parcours.Fiches.TryGetValue(donjon.Id, out var parcours)
                                            || parcours.Combats.Count == 0);
            if (appliqueCombats)
            {
                donjon.Rooms.Clear();
                donjon.Rooms.AddRange(fiche.Combats);
            }
            return fiche.Sortie != 0 || appliqueCombats || fiche.Boss != null;
        }

        /// <summary>La case du client où poser le joueur sur cette carte du donjon, ou 0 quand elle n'est pas connue.</summary>
        public static int CaseSur(DungeonManager.Dungeon donjon, long carte)
        {
            if (!Fiches.TryGetValue(donjon.Id, out var fiche)) return 0;
            if (carte == donjon.FirstRoom && fiche.CaseArrivee != 0) return fiche.CaseArrivee;
            if (carte == donjon.EntranceMapId && fiche.CaseDevant != 0) return fiche.CaseDevant;
            return 0;
        }

        /// <summary>
        /// Le gardien de cette entrée quand le fichier le nomme, ou 0. Un autre PNJ de la carte
        /// n'ouvre alors plus la porte « à n'importe quelle réponse ».
        /// </summary>
        public static int GardienDe(DungeonManager.Dungeon donjon)
            => Fiches.TryGetValue(donjon.Id, out var fiche) ? fiche.Gardien : 0;

        /// <summary>Les réponses de la porte, y compris les formulations propres à ce donjon.</summary>
        internal static DungeonDoor.Options RepliquesDe(DungeonManager.Dungeon donjon, int pnj)
        {
            var options = DungeonDoor.For(pnj);
            if (!Fiches.TryGetValue(donjon.Id, out var fiche) || fiche.Gardien != pnj || fiche.Repliques is not { } repliques)
                return options;

            return new DungeonDoor.Options
            {
                Key = repliques.Key,
                Keyring = repliques.Keyring,
                Resume = repliques.Resume,
                Group = options.Group,
            };
        }

        /// <summary>La sortie que garde ce PNJ sur cette carte, ou null.</summary>
        public static Sortie? SortieGardee(int pnj, long carte)
            => Sorties.FirstOrDefault(s => s.Gardien.Pnj == pnj && s.Gardien.Carte == carte);

        /// <summary>Les PNJ à poser : les gardiens des entrées, puis ceux des sorties.</summary>
        public static List<Pose> Poses(IReadOnlyDictionary<int, DungeonManager.Dungeon> donjons)
        {
            var poses = new List<Pose>();
            foreach (var fiche in Fiches.Values)
            {
                if (fiche.Gardien == 0 || !donjons.TryGetValue(fiche.Donjon, out var donjon)) continue;
                poses.Add(new Pose(donjon.EntranceMapId, fiche.Gardien, fiche.CaseDuGardien, fiche.Orientation));
            }

            poses.AddRange(Sorties.Select(s => s.Gardien));
            return poses;
        }

        /// <summary>Faut-il poser ce PNJ ? Pas s'il est déjà là, pas si le staff l'a retiré de là.</summary>
        internal static bool APoser(Pose pose, IEnumerable<int> dejaLa, IEnumerable<Npcs.PoseMj> staff)
            => !dejaLa.Contains(pose.Pnj)
               && !staff.Any(p => p.Retire && p.Carte == pose.Carte && p.Pnj == pose.Pnj);

        /// <summary>Pose les gardiens. Après les PNJ et leurs modèles.</summary>
        internal static void Poser()
        {
            int poses = 0;
            foreach (var pose in Poses(DungeonManager.All))
            {
                // Le serveur ne lit au démarrage que les modèles des PNJ déjà posés : celui d'un gardien
                // se charge ici, sans quoi il n'est ni posé ni reconnu comme porte.
                if (Npcs.ChargerPlantilla(pose.Pnj) == null)
                {
                    Console.WriteLine($"[Donjon] Gardien {pose.Pnj} inconnu de la base : pas posé sur {pose.Carte}.");
                    continue;
                }
                if (!APoser(pose, Npcs.Of(pose.Carte).Select(s => s.NpcId), Npcs.PosesMj)) continue;

                Npcs.PonerDelSueno(pose.Carte, pose.Pnj, pose.Case, pose.Orientation);
                Console.WriteLine($"[Donjon] Gardien {pose.Pnj} posé sur la carte {pose.Carte}, case {pose.Case}.");
                poses++;
            }

            if (poses > 0) Console.WriteLine($"[Donjon] {poses} gardien(s) posé(s) depuis {Fichier}.");
        }

        private static void Lire()
        {
            lock (_verrou)
            {
                if (_lu) return;
                _lu = true;

                string chemin = Astresang.Launcher.Paths.Resolve(Fichier);
                if (!File.Exists(chemin))
                {
                    Console.WriteLine($"[Donjon] {Fichier} est absent : aucun gardien de plus.");
                    return;
                }

                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                    var racine = doc.RootElement;
                    if (racine.TryGetProperty("repliques_des_expeditions", out var plage))
                    {
                        _debutExpeditions = Nombre(plage, "debut", DungeonDoor.Expedition);
                        _finExpeditions = Nombre(plage, "fin", DungeonDoor.ExpeditionEnd);
                    }

                    if (!racine.TryGetProperty("donjons", out var donjons)) return;

                    foreach (var entree in donjons.EnumerateObject())
                    {
                        int id = int.Parse(entree.Name);
                        var d = entree.Value;
                        bool garde = d.TryGetProperty("gardien", out var gardien);

                        _fiches[id] = new Fiche
                        {
                            Donjon = id,
                            Gardien = garde ? gardien.GetProperty("pnj").GetInt32() : 0,
                            CaseDuGardien = garde ? gardien.GetProperty("case").GetInt32() : 0,
                            Orientation = garde ? (int)Nombre(gardien, "orientation") : 0,
                            CaseArrivee = (int)Nombre(d, "case_arrivee"),
                            CaseDevant = (int)Nombre(d, "case_devant"),
                            Sortie = Nombre(d, "sortie"),
                            Combats = d.TryGetProperty("combats", out var combats)
                                ? combats.EnumerateArray().Select(c => c.GetInt64()).ToList()
                                : new List<long>(),
                            SiParcoursAbsent = d.TryGetProperty("si_parcours_absent", out var repli) && repli.GetBoolean(),
                            Boss = d.TryGetProperty("boss", out var boss)
                                ? boss.EnumerateArray().Select(b => b.GetInt32()).ToList()
                                : null,
                            Repliques = garde && gardien.TryGetProperty("repliques", out var repliques)
                                ? new DungeonDoor.Options
                                {
                                    Key = Nombre(repliques, "clef"),
                                    Keyring = Nombre(repliques, "trousseau"),
                                    Resume = Nombre(repliques, "reprise"),
                                }
                                : null,
                        };

                        if (d.TryGetProperty("gardien_de_sortie", out var s))
                        {
                            var pose = new Pose(s.GetProperty("carte").GetInt64(), s.GetProperty("pnj").GetInt32(),
                                                s.GetProperty("case").GetInt32(), (int)Nombre(s, "orientation"));
                            _sorties.Add(new Sortie(id, pose, s.GetProperty("reponse").GetInt64()));
                        }
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException or FormatException
                                              or InvalidOperationException or KeyNotFoundException)
                {
                    // Un fichier mal écrit ne doit pas empêcher le serveur de démarrer.
                    Console.WriteLine($"[Donjon] {Fichier} illisible : {ex.Message}");
                    _fiches.Clear();
                    _sorties.Clear();
                }
            }
        }

        private static long Nombre(JsonElement e, string nom, long repli = 0)
            => e.TryGetProperty(nom, out var v) ? v.GetInt64() : repli;
    }
}
