using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Network;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Le vrai parcours des donjons à mécanique (étape D1a-38), lu dans
    /// <c>datos/meca-donjon/parcours.json</c>.
    /// </summary>
    /// <remarks>
    /// Le serveur avance par « combat gagné = salle suivante », sur la liste du client, qui mêle les
    /// salles de combat, les couloirs, les annexes et les cachots. Ce fichier dit, donjon par donjon :
    /// <list type="bullet">
    /// <item><c>combats</c> : les salles où l'on se bat, dans l'ordre ; elles remplacent la liste ;</item>
    /// <item><c>apres</c> : le couloir où mène une victoire, sans monstre, d'où l'on repart par un passage ;</item>
    /// <item><c>arrivee</c> : la carte où la porte du donjon pose le joueur, si ce n'est pas le premier combat ;</item>
    /// <item><c>groupes</c> : les monstres exacts d'une salle (Gorgouille seule, Dramak seul) ;</item>
    /// <item><c>groupes_entiers</c> : salle → vrai quand sa composition entière vaut aussi pour un joueur
    /// seul ; non par défaut, la règle générale étant 4 monstres jusqu'à 4 joueurs (D1b-121) ;</item>
    /// <item><c>boss</c>, <c>clef</c> et <c>entree</c> : quand les données du client se trompent ;</item>
    /// <item><c>sans_combat</c> : les cartes qui ne gardent aucun groupe ;</item>
    /// <item><c>passages</c> : les portes, échelles et trous, au clic ou au sol ;</item>
    /// <item><c>leviers</c> : les éléments qui demandent autre chose qu'un simple passage.</item>
    /// </list>
    /// Un donjon absent du fichier garde son fonctionnement d'avant. Sources : guides, graphe du monde
    /// du client et salles relevées par Altérya, lues en lecture seule ; le pourquoi de chaque ligne est
    /// dans <c>developpement\D1a-38-…\MANQUES.md</c>.
    /// </remarks>
    public static class Parcours
    {
        public sealed class Fiche
        {
            public List<long> Combats { get; } = new();
            public long Arrivee { get; set; }
            /// <summary>La carte du gardien, quand elle n'est pas celle que dit le client.</summary>
            public long Entree { get; set; }
            public Dictionary<long, long> Apres { get; } = new();
            public Dictionary<long, List<int>> Groupes { get; } = new();
            public List<int>? Boss { get; set; }
            public List<(int Objet, int Nombre)>? Clef { get; set; }
            /// <summary>Les monstres de la zone qui ne vont pas dans les groupes tirés au sort.</summary>
            public List<int> HorsSalles { get; } = new();
            /// <summary>Les monstres qui mènent une salle, le reste du groupe tiré comme d'habitude (Dramak).</summary>
            public Dictionary<long, List<int>> Chefs { get; } = new();
            /// <summary>Les salles dont le groupe ne se réduit pas au nombre de joueurs (étape D1b-121).</summary>
            public HashSet<long> GroupesEntiers { get; } = new();
            /// <summary>Le grade (1 à 6) des monstres écrits d'une salle, quand ce n'est pas le plus haut des cinq (Eliocalypse : le 6).</summary>
            public Dictionary<long, int> GradeDesGroupes { get; } = new();
        }

        public sealed class Passage
        {
            public long Carte { get; init; }
            public int Element { get; init; }
            public int Case { get; init; }
            public int Gfx { get; init; }
            public long Vers { get; init; }
            public int CaseVers { get; init; }
            /// <summary>Déclenché en marchant dessus : la case n'a aucun élément à déclarer au jeu.</summary>
            public bool AuSol => Element == 0;
            /// <summary>L'élément qui doit avoir été ouvert (suite de leviers) pour passer.</summary>
            public bool Ferme { get; init; }
        }

        public enum GenreDeLevier { Dalles, Suite, Porte }

        public sealed class Levier
        {
            public GenreDeLevier Genre { get; init; }
            public long Carte { get; init; }
            public int Element { get; init; }
            public int Case { get; init; }
            public int Gfx { get; init; }
            /// <summary>Genre Dalles : les cases qu'un personnage doit occuper.</summary>
            public List<int> Dalles { get; init; } = new();
            /// <summary>Genre Dalles : où mène le levier une fois la grille ouverte.</summary>
            public long Vers { get; init; }
            public int CaseVers { get; init; }
            /// <summary>Genre Suite : le rang du levier (0 = le premier à tirer) et l'élément qu'ouvre la suite.</summary>
            public int Rang { get; init; }
            public int Ouvre { get; init; }
            /// <summary>Genre Suite : combien de leviers compte la suite.</summary>
            public int Total { get; init; }
            /// <summary>Genre Porte : le donjon dont la clef est demandée.</summary>
            public int Donjon { get; init; }
        }

        private static readonly object _verrou = new();
        private static bool _lu;
        private static readonly Dictionary<int, Fiche> _fiches = new();
        private static readonly Dictionary<long, long> _apres = new();
        private static readonly HashSet<long> _sansCombat = new();
        private static readonly List<Passage> _passages = new();
        private static readonly List<Levier> _leviers = new();
        private static readonly Dictionary<int, int> _sortsVersAllie = new();
        private static readonly Dictionary<int, int> _controleParEtat = new();
        private static readonly Dictionary<int, HashSet<int>> _etatsTenus = new();

        internal static string Fichier => Path.Combine(Vagues.Dossier, "parcours.json");

        /// <summary>Les fiches par donjon.</summary>
        public static IReadOnlyDictionary<int, Fiche> Fiches { get { Lire(); return _fiches; } }

        public static IReadOnlyList<Passage> Passages { get { Lire(); return _passages; } }

        public static IReadOnlyList<Levier> Leviers { get { Lire(); return _leviers; } }

        /// <summary>Le couloir où mène une victoire dans cette salle, ou 0.</summary>
        public static long Apres(long salle)
        {
            Lire();
            return _apres.TryGetValue(salle, out long sas) ? sas : 0;
        }

        /// <summary>La carte où la porte de ce donjon pose le joueur.</summary>
        public static long Arrivee(DungeonManager.Dungeon donjon)
        {
            Lire();
            return _fiches.TryGetValue(donjon.Id, out var f) && f.Arrivee != 0 ? f.Arrivee : donjon.FirstRoom;
        }

        /// <summary>Les monstres exacts écrits pour cette salle, ou null.</summary>
        public static IReadOnlyList<int>? GroupeDe(int donjon, long salle)
        {
            Lire();
            return _fiches.TryGetValue(donjon, out var f) && f.Groupes.TryGetValue(salle, out var g) ? g : null;
        }

        /// <summary>Le monstre allié que ce sort vise, ou 0 (le Dénouement du Pantin vise Dramak).</summary>
        public static int AllieDuSort(int sort)
        {
            Lire();
            return _sortsVersAllie.TryGetValue(sort, out int allie) ? allie : 0;
        }

        /// <summary>L'état qui fait passer ce monstre invoqué au joueur le plus proche, ou 0 (le Pantin).</summary>
        public static int EtatDeControle(int monstre)
        {
            Lire();
            return _controleParEtat.TryGetValue(monstre, out int etat) ? etat : 0;
        }

        /// <summary>
        /// Cet état, posé sur ce monstre pendant le tour d'un autre, tient-il jusqu'à la fin de son propre
        /// tour ? Le Kralamoure joue le premier de la ronde : l'état « frappé dans tel élément » tombait au
        /// début de son tour, avant qu'il puisse invoquer le tentacule que cet état demande (D1a-39).
        /// </summary>
        public static bool EtatTenu(int monstre, int etat)
        {
            if (etat == 0) return false;
            Lire();
            return _etatsTenus.TryGetValue(monstre, out var etats) && etats.Contains(etat);
        }

        /// <summary>
        /// Le groupe de cette salle vient-il entier, même contre un joueur seul ? Non par défaut. Ne
        /// s'allume que si une source le dit : un guide qui liste un groupe de 8 ne le prouve pas (D1b-121).
        /// </summary>
        public static bool GroupeEntier(int donjon, long salle)
        {
            Lire();
            return _fiches.TryGetValue(donjon, out var f) && f.GroupesEntiers.Contains(salle);
        }

        /// <summary>Les salles allumées dans <c>groupes_entiers</c> d'un donjon.</summary>
        internal static IEnumerable<long> SallesEntieres(JsonElement donjon)
        {
            if (!donjon.TryGetProperty("groupes_entiers", out var salles)) yield break;
            foreach (var salle in salles.EnumerateObject())
            {
                if (salle.Value.ValueKind == JsonValueKind.True) yield return long.Parse(salle.Name);
            }
        }

        /// <summary>Les monstres qui mènent cette salle, ou null.</summary>
        public static IReadOnlyList<int>? ChefsDe(int donjon, long salle)
        {
            Lire();
            return _fiches.TryGetValue(donjon, out var f) && f.Chefs.TryGetValue(salle, out var c) ? c : null;
        }

        /// <summary>
        /// Le grade (index 0 à 5) des monstres écrits de cette salle, ou -1 : le plus haut des cinq. Les
        /// quatre cavaliers de l'Eliocalypse ont leur version du donjon final au grade 6 (Corruption y
        /// porte le Feu Primordial, sort 15753), étape D1a-40.
        /// </summary>
        public static int GradeDuGroupe(int donjon, long salle)
        {
            Lire();
            return _fiches.TryGetValue(donjon, out var f) && f.GradeDesGroupes.TryGetValue(salle, out var g) ? g - 1 : -1;
        }

        /// <summary>Les monstres de la zone que ce donjon ne tire jamais au sort (Dramak, Gorgouille).</summary>
        public static IReadOnlyCollection<int> HorsSalles(int donjon)
        {
            Lire();
            return _fiches.TryGetValue(donjon, out var f) ? f.HorsSalles : Array.Empty<int>();
        }

        /// <summary>Les cartes d'un parcours qui ne gardent aucun groupe de monstres.</summary>
        public static IReadOnlyCollection<long> CartesSansCombat { get { Lire(); return _sansCombat; } }

        /// <summary>Ce que le parcours change à un donjon lu dans les données du client. Rend vrai s'il l'a changé.</summary>
        internal static bool Appliquer(DungeonManager.Dungeon donjon)
        {
            Lire();
            if (!_fiches.TryGetValue(donjon.Id, out var f)) return false;

            if (f.Combats.Count > 0)
            {
                donjon.Rooms.Clear();
                donjon.Rooms.AddRange(f.Combats);
            }
            if (f.Entree != 0) donjon.EntranceMapId = f.Entree;
            if (f.Boss != null)
            {
                donjon.Bosses.Clear();
                donjon.Bosses.AddRange(f.Boss);
            }
            if (f.Clef != null)
            {
                donjon.Required.Clear();
                donjon.Required.AddRange(f.Clef);
            }
            return true;
        }

        /// <summary>Relit le fichier (tests).</summary>
        internal static void Relire()
        {
            lock (_verrou) { _lu = false; }
            Lire();
        }

        private static void Lire()
        {
            lock (_verrou)
            {
                if (_lu) return;
                _lu = true;
                _fiches.Clear();
                _apres.Clear();
                _sansCombat.Clear();
                _passages.Clear();
                _leviers.Clear();
                _sortsVersAllie.Clear();
                _controleParEtat.Clear();
                _etatsTenus.Clear();
                if (!File.Exists(Fichier)) return;

                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(Fichier),
                        new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    var racine = doc.RootElement;
                    if (racine.TryGetProperty("donjons", out var donjons))
                    {
                        foreach (var d in donjons.EnumerateObject()) LireDonjon(int.Parse(d.Name), d.Value);
                    }
                    if (racine.TryGetProperty("passages", out var passages))
                    {
                        foreach (var p in passages.EnumerateArray()) _passages.Add(LirePassage(p));
                    }
                    if (racine.TryGetProperty("leviers", out var leviers))
                    {
                        foreach (var l in leviers.EnumerateArray()) LireLevier(l);
                    }
                    if (racine.TryGetProperty("sorts_vers_allie", out var versAllie))
                    {
                        foreach (var v in versAllie.EnumerateObject()) _sortsVersAllie[int.Parse(v.Name)] = v.Value.GetInt32();
                    }
                    if (racine.TryGetProperty("controle_par_etat", out var controle))
                    {
                        foreach (var c in controle.EnumerateObject()) _controleParEtat[int.Parse(c.Name)] = c.Value.GetInt32();
                    }
                    if (racine.TryGetProperty("etats_tenus", out var tenus))
                    {
                        foreach (var t in tenus.EnumerateObject())
                            _etatsTenus[int.Parse(t.Name)] = t.Value.EnumerateArray().Select(e => e.GetInt32()).ToHashSet();
                    }
                    Console.WriteLine($"[Parcours] {_fiches.Count} donjons, {_passages.Count} passages, {_leviers.Count} leviers.");
                }
                catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
                {
                    // Un fichier mal écrit ne doit pas empêcher le serveur de démarrer : les donjons
                    // gardent alors leur fonctionnement d'avant, et la console dit pourquoi.
                    Console.WriteLine($"[Parcours] {Path.GetFileName(Fichier)} illisible : {ex.Message}");
                    _fiches.Clear();
                    _apres.Clear();
                    _sansCombat.Clear();
                    _passages.Clear();
                    _leviers.Clear();
                    _sortsVersAllie.Clear();
                    _controleParEtat.Clear();
                    _etatsTenus.Clear();
                }
            }
        }

        private static void LireDonjon(int id, JsonElement d)
        {
            var f = new Fiche();
            if (d.TryGetProperty("combats", out var combats))
            {
                foreach (var c in combats.EnumerateArray()) f.Combats.Add(c.GetInt64());
            }
            if (d.TryGetProperty("arrivee", out var arrivee)) f.Arrivee = arrivee.GetInt64();
            if (d.TryGetProperty("entree", out var entree)) f.Entree = entree.GetInt64();
            if (d.TryGetProperty("apres", out var apres))
            {
                foreach (var a in apres.EnumerateObject())
                {
                    long salle = long.Parse(a.Name), sas = a.Value.GetInt64();
                    f.Apres[salle] = sas;
                    _apres[salle] = sas;
                    _sansCombat.Add(sas);
                }
            }
            if (d.TryGetProperty("groupes", out var groupes))
            {
                foreach (var g in groupes.EnumerateObject())
                    f.Groupes[long.Parse(g.Name)] = g.Value.EnumerateArray().Select(m => m.GetInt32()).ToList();
            }
            if (d.TryGetProperty("grade_des_groupes", out var grades))
            {
                foreach (var g in grades.EnumerateObject()) f.GradeDesGroupes[long.Parse(g.Name)] = g.Value.GetInt32();
            }
            f.GroupesEntiers.UnionWith(SallesEntieres(d));
            if (d.TryGetProperty("chefs", out var chefs))
            {
                foreach (var c in chefs.EnumerateObject())
                    f.Chefs[long.Parse(c.Name)] = c.Value.EnumerateArray().Select(m => m.GetInt32()).ToList();
            }
            if (d.TryGetProperty("boss", out var boss)) f.Boss = boss.EnumerateArray().Select(b => b.GetInt32()).ToList();
            if (d.TryGetProperty("clef", out var clef))
            {
                f.Clef = clef.EnumerateArray()
                    .Select(c => (c.EnumerateArray().First().GetInt32(), c.EnumerateArray().Last().GetInt32())).ToList();
            }
            if (d.TryGetProperty("hors_salles", out var hors)) f.HorsSalles.AddRange(hors.EnumerateArray().Select(h => h.GetInt32()));
            if (d.TryGetProperty("sans_combat", out var sans))
            {
                foreach (var s in sans.EnumerateArray()) _sansCombat.Add(s.GetInt64());
            }
            if (f.Arrivee != 0 && !f.Combats.Contains(f.Arrivee)) _sansCombat.Add(f.Arrivee);
            _fiches[id] = f;
        }

        private static int Entier(JsonElement e, string nom, int defaut = 0)
            => e.TryGetProperty(nom, out var v) ? v.GetInt32() : defaut;

        private static Passage LirePassage(JsonElement p) => new()
        {
            Carte = p.GetProperty("carte").GetInt64(),
            Element = Entier(p, "element"),
            Case = p.GetProperty("case").GetInt32(),
            Gfx = Entier(p, "gfx"),
            Vers = p.GetProperty("vers").GetInt64(),
            CaseVers = Entier(p, "case_vers", Handlers.TeleportHandler.MapCentre),
            Ferme = p.TryGetProperty("ferme", out var f) && f.GetBoolean(),
        };

        private static void LireLevier(JsonElement l)
        {
            long carte = l.GetProperty("carte").GetInt64();
            string genre = l.GetProperty("genre").GetString() ?? "";
            int gfx = Entier(l, "gfx");
            switch (genre)
            {
                case "dalles":
                    _leviers.Add(new Levier
                    {
                        Genre = GenreDeLevier.Dalles, Carte = carte, Gfx = gfx,
                        Element = l.GetProperty("element").GetInt32(), Case = l.GetProperty("case").GetInt32(),
                        Dalles = l.GetProperty("dalles").EnumerateArray().Select(d => d.GetInt32()).ToList(),
                        Vers = l.GetProperty("vers").GetInt64(),
                        CaseVers = Entier(l, "case_vers", Handlers.TeleportHandler.MapCentre),
                    });
                    break;
                case "suite":
                    // Les leviers dans l'ordre où il faut les tirer : [[élément, case], …].
                    var suite = l.GetProperty("suite").EnumerateArray().ToList();
                    for (int i = 0; i < suite.Count; i++)
                    {
                        _leviers.Add(new Levier
                        {
                            Genre = GenreDeLevier.Suite, Carte = carte, Gfx = gfx, Rang = i, Total = suite.Count,
                            Element = suite[i][0].GetInt32(), Case = suite[i][1].GetInt32(),
                            Ouvre = l.GetProperty("ouvre").GetInt32(),
                        });
                    }
                    break;
                case "porte":
                    _leviers.Add(new Levier
                    {
                        Genre = GenreDeLevier.Porte, Carte = carte, Gfx = gfx,
                        Element = l.GetProperty("element").GetInt32(), Case = l.GetProperty("case").GetInt32(),
                        Donjon = l.GetProperty("donjon").GetInt32(),
                    });
                    break;
                default:
                    throw new FormatException($"genre de levier inconnu : {genre}");
            }
        }

        // ─── Pendant le jeu ─────────────────────────────────────────────────────

        /// <summary>
        /// Où en est chaque personnage dans une suite de leviers : (personnage, carte) → rang attendu.
        /// En mémoire, comme l'état d'une grille en jeu : une suite ne survit pas à un redémarrage.
        /// </summary>
        private static readonly Dictionary<(long, long), int> _rangs = new();

        /// <summary>Les passages ouverts par une suite : (personnage, carte, élément).</summary>
        private static readonly HashSet<(long, long, int)> _ouverts = new();

        /// <summary>Ce passage est-il encore fermé pour ce personnage ?</summary>
        public static bool EstFerme(long personnage, long carte, int element)
        {
            foreach (var p in Passages)
            {
                if (p.Carte == carte && p.Element == element && p.Ferme)
                {
                    lock (_rangs) return !_ouverts.Contains((personnage, carte, element));
                }
            }
            return false;
        }

        /// <summary>Tire un levier d'une suite. Rend vrai quand c'est le dernier de la bonne suite.</summary>
        /// <remarks>Un levier hors d'ordre remet la suite à zéro ; s'il est le premier, il la recommence.</remarks>
        internal static bool TirerDansLaSuite(long personnage, Levier levier)
        {
            lock (_rangs)
            {
                _rangs.TryGetValue((personnage, levier.Carte), out int attendu);
                if (levier.Rang != attendu)
                {
                    _rangs[(personnage, levier.Carte)] = levier.Rang == 0 ? 1 : 0;
                    return false;
                }
                if (levier.Rang + 1 < levier.Total)
                {
                    _rangs[(personnage, levier.Carte)] = levier.Rang + 1;
                    return false;
                }
                _rangs.Remove((personnage, levier.Carte));
                _ouverts.Add((personnage, levier.Carte, levier.Ouvre));
                return true;
            }
        }

        /// <summary>
        /// Les dalles sont-elles tenues ? Il faut un personnage sur chaque dalle, sauf celui qui tire le
        /// levier : à plusieurs sur la carte, autant de dalles occupées que de personnages en plus
        /// (une au moins) ; seul, le levier s'ouvre (voir <c>MANQUES.md</c>, le groupe n'existe pas encore).
        /// </summary>
        internal static bool DallesTenues(IReadOnlyList<int> dalles, IReadOnlyCollection<int> casesDesAutres)
        {
            if (casesDesAutres.Count == 0) return true;
            int tenues = dalles.Count(casesDesAutres.Contains);
            return tenues >= Math.Min(dalles.Count, casesDesAutres.Count);
        }

        /// <summary>Un clic sur un levier, une grille ou une porte à clef du parcours.</summary>
        public static async Task UtiliserAsync(NetworkStream stream, long carte, int element)
        {
            var levier = Leviers.FirstOrDefault(l => l.Carte == carte && l.Element == element);
            if (levier == null) return;
            var etat = SessionContext.State;

            switch (levier.Genre)
            {
                case GenreDeLevier.Dalles:
                    var autres = SessionRegistry.OnMap(carte)
                        .Where(s => s.State.CharacterId != etat.CharacterId)
                        .Select(s => s.State.CellId).ToList();
                    if (!DallesTenues(levier.Dalles, autres))
                    {
                        Console.WriteLine($"[Parcours] Levier {element} : les dalles ne sont pas tenues.");
                        await DireAsync(stream, "Il faut un personnage sur chaque dalle pour que ce levier ouvre la grille.");
                        return;
                    }
                    Console.WriteLine($"[Parcours] Levier {element} : la grille s'ouvre, vers {levier.Vers}.");
                    await Handlers.TeleportHandler.ToMapAsync(stream, levier.Vers, levier.CaseVers);
                    return;

                case GenreDeLevier.Suite:
                    bool ouvert = TirerDansLaSuite(etat.CharacterId, levier);
                    Console.WriteLine($"[Parcours] Levier {element} (rang {levier.Rang}) : {(ouvert ? "passage ouvert" : "suite en cours")}.");
                    if (ouvert) await DireAsync(stream, "Un passage secret vient de s'ouvrir.");
                    return;

                case GenreDeLevier.Porte:
                    await Handlers.DungeonHandler.AtTheDoorAsync(stream, DungeonManager.Get(levier.Donjon)?.EntranceMapId ?? carte);
                    return;
            }
        }

        internal static Task DireAsync(NetworkStream stream, string texte)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
    }
}
