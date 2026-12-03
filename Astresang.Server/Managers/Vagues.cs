using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Astresang (étape D1a-31) : le moteur de vagues des donjons, nourri par les fiches
    /// <c>datos/meca-donjon/*.json</c> (format <c>meca-donjon/0.1</c>, copiées de
    /// <c>missions\mecaniques-donjons\donjons\</c> par l'étape) [RF.3].
    /// </summary>
    /// <remarks>
    /// Ce fichier ne parle pas au jeu : il lit les fiches, dit quelle vague arrive à quelle ronde
    /// et tire ses monstres. Le plateau (arrivée des monstres, annonce au client) est dans
    /// <c>Handlers\FightWaves.cs</c>.
    /// <list type="bullet">
    /// <item>Une vague arrive à sa ronde (<c>vagues.liste[].tour</c>, ou <c>vagues.tours</c>), ou
    /// tout de suite quand la précédente est vidée si la fiche le dit (<c>avance_si_vague_videe</c>).
    /// « Vidée » = plus aucun monstre vivant, <b>boss compris</b> (décision du 29/10/2026, étape D1a-31) :
    /// tant que le boss ou l'Autel vit, les vagues gardent leurs rondes.</item>
    /// <item><c>datos/meca-donjon/saisies.json</c> passe avant la fiche : ce que les guides ne
    /// disaient pas, entré donjon par donjon (tours, PV des vagues suivantes, invulnérabilité,
    /// monstres exacts de chaque vague selon le nombre de joueurs). Sans tours nulle part : une
    /// vague tous les 5 tours, comme les autres dimensions.</item>
    /// <item>Taille : <c>clamp(joueurs, 4, 8)</c> monstres par vague, comme une salle de donjon
    /// (<see cref="MobSpawnManager.MembersFor"/>), le boss compris dans la sienne ; un nombre
    /// écrit dans la fiche (<c>monstres_par_vague</c>) passe avant.</item>
    /// <item>Monstres : ceux de la saisie (<c>base</c> de 1 à 4 joueurs, puis un de <c>plus</c> par
    /// joueur jusqu'à 8) ; à défaut, tirés au hasard dans le <c>pool</c> de la fiche (des
    /// candidats tirés des groupes de la salle, voir D1a-08).</item>
    /// </list>
    /// </remarks>
    public static class Vagues
    {
        /// <summary>Une vague par tant de rondes quand ni la fiche ni le calendrier ne disent rien.</summary>
        public const int IntervalleParDefaut = 5;

        /// <summary>L'état « Invulnérable » des fiches (BRE-V2 et les autres).</summary>
        public const int EtatInvulnerable = 56;

        public sealed class Vague
        {
            public int Numero { get; init; }
            public int Ronde { get; set; }
            public int PvPourcent { get; init; } = 100;
            public bool AvecBoss { get; init; }
            public List<int> Pool { get; init; } = new();
            /// <summary>Les monstres exacts de la vague de 1 à 4 joueurs (saisie), boss compris ; vide = tirage.</summary>
            public List<int> Base { get; init; } = new();
            /// <summary>Le monstre ajouté au 5e, 6e, 7e et 8e joueur (saisie).</summary>
            public List<int> Plus { get; init; } = new();
            /// <summary>Combien de monstres, quand la fiche le dit pour cette vague (quêtes : « 3, 2 puis 2 »).</summary>
            public int? Taille { get; init; }
            /// <summary>La <see cref="Base"/> n'est qu'une partie de la vague : le reste se tire du pool.</summary>
            public bool Partielle { get; init; }
        }

        /// <summary>Une ligne de <c>saisies.json</c> : ce qui passe avant la fiche d'un donjon.</summary>
        internal sealed class Saisie
        {
            public List<int>? Tours { get; init; }
            public int? PvPourcentDes2 { get; init; }
            public bool? Invulnerable { get; init; }
            public List<(List<int> Base, List<int> Plus)?> Vagues { get; init; } = new();
            /// <summary>Ce qui est sur le terrain dès le début, en plus de la vague 1 (l'Autel de 165, D1b-159).</summary>
            public List<Present> Presents { get; init; } = new();
            /// <summary>Les étapes du scénario du donjon : ce qu'un effet 2194 d'un sort fait lancer (D1b-159).</summary>
            public List<EtapeDeScenario> Scenario { get; init; } = new();
        }

        /// <summary>
        /// Un combattant posé dès le début du combat, hors des vagues (D1b-159 : l'Autel de la Chasse du
        /// donjon 165, « invoqué au début du combat » d'après le guide). Il joue son tour comme un monstre.
        /// <see cref="NeComptePas"/> : il n'est pas à battre ; il tombe quand toutes les vagues sont venues
        /// et que les autres monstres sont morts (« l'Autel ne disparaît que quand toutes les vagues ont
        /// été éliminées »).
        /// </summary>
        public sealed record Present(int Monstre, int Grade, int Case, bool NeComptePas);

        /// <summary>
        /// Ce que fait un effet 2194 (masque « Sce », le scénario du donjon, absent des données) quand il
        /// part du sort <see cref="Sort"/> grade <see cref="Grade"/> : son porteur lance <see cref="Lance"/>
        /// grade <see cref="LanceGrade"/> sur lui-même. Écrit donjon par donjon dans <c>saisies.json</c>.
        /// </summary>
        public sealed record EtapeDeScenario(int Sort, int Grade, int Lance, int LanceGrade);

        public sealed class Donjon
        {
            public int Id { get; init; }
            public string Nom { get; init; } = "";
            public HashSet<long> Cartes { get; init; } = new();
            public List<int> Boss { get; init; } = new();
            public List<Vague> Liste { get; init; } = new();
            public bool AvanceSiVidee { get; init; }
            public bool InvulnerableALArrivee { get; init; }
            public int? MonstresParVague { get; init; }
            /// <summary>D'où vient le calendrier : « fiche », « saisies.json » ou « défaut ».</summary>
            public string SourceCalendrier { get; set; } = "fiche";
            /// <summary>Tous les combien de tours, après la dernière vague dont on connaît la ronde.</summary>
            public int Intervalle { get; init; } = IntervalleParDefaut;
            /// <summary>Le combat de quête que ces vagues décrivent, ou rien pour un donjon (D1a-35).</summary>
            public CombatDeQuete? Quete { get; set; }

            // Ce qu'un combat de quête a de plus qu'un donjon (D1a-35b), lu de la fiche et de complements.json.

            /// <summary>Ceux qui se battent avec le joueur : dans son camp, joués par le serveur.</summary>
            public List<Allie> Allies { get; init; } = new();
            /// <summary>Les alliés dont la mort fait perdre le combat (Simple, Zangzang).</summary>
            public HashSet<int> MortDefaite { get; init; } = new();
            /// <summary>La ronde où le combat est gagné s'il dure encore (Simple élimine tout au tour 12) ; 0 = jamais.</summary>
            public int VictoireRonde { get; init; }
            /// <summary>Ceux qu'il n'y a pas à battre : toutes les vagues venues et les autres morts, le combat est gagné.</summary>
            public HashSet<int> NeComptentPas { get; init; } = new();
            /// <summary>Les PV du guide seul et à quatre (Avis de tempête) ; rien = ceux de la base, quel que soit le nombre.</summary>
            public (int Seul, int AQuatre)? PvParJoueurs { get; init; }
            /// <summary>Ceux qui sont sur le terrain dès le début, hors des vagues (D1b-159).</summary>
            public List<Present> Presents { get; init; } = new();
            /// <summary>Les étapes de son scénario (effet 2194), D1b-159.</summary>
            public List<EtapeDeScenario> Scenario { get; init; } = new();
        }

        /// <summary>Un allié d'un combat de quête : qui, combien, et avec quelle vague il arrive.</summary>
        public sealed record Allie(int Monstre, int Nombre, int Vague);

        /// <summary>
        /// Un combat à vagues d'une quête (étape D1a-35) : à quelle étape, quels objectifs il ferme,
        /// qui le lance et où, et ses vagues, lues comme celles d'un donjon.
        /// </summary>
        public sealed class CombatDeQuete
        {
            /// <summary>L'id du combat dans la fiche (« SOS-C1 »).</summary>
            public string Id { get; init; } = "";
            public int Quete { get; init; }
            public string Nom { get; init; } = "";
            public int Etape { get; init; }
            public List<int> Objectifs { get; init; } = new();
            /// <summary>« pnj », « element » (un clic sur la carte du combat) ou « agression » (dès l'arrivée sur la carte).</summary>
            public string Lancement { get; init; } = "pnj";
            public int Pnj { get; init; }
            /// <summary>La réponse qui le lance ; 0 = n'importe laquelle de ce PNJ (le guide ne la cite pas).</summary>
            public long Reponse { get; init; }
            /// <summary>La carte où se tient le PNJ ; 0 = inconnue.</summary>
            public long Carte { get; init; }
            /// <summary>
            /// La réponse est dans l'arbre écrit du PNJ, à sa phrase : elle ne se met pas en tête de la
            /// conversation (étape D1b-127, « Rester et se battre » d'Oskar Khas, à la fin de son récit).
            /// </summary>
            public bool DansLArbre { get; init; }
            /// <summary>Faux quand le guide demande encore quelque chose après la victoire.</summary>
            public bool FermeLObjectif { get; init; } = true;
            public Donjon LesVagues { get; init; } = null!;
            /// <summary>
            /// Qui du groupe peut y entrer avec celui qui le lance (D1b-84) : <see cref="RejoindreGroupe"/>
            /// (tout membre libre sur la carte, D1b-07) ou <see cref="RejoindreSiQuete"/> (seulement ceux
            /// qui ont la quête à cette étape, plus loin ou finie : Marteau-Aigri, derrière la cascade).
            /// </summary>
            public string Rejoindre { get; init; } = RejoindreGroupe;
            /// <summary>« 2414/SOS-C1 » : la clé de <c>complements.json</c> et de la photo d'un combat noté.</summary>
            public string Cle => $"{Quete}/{Id}";
        }

        /// <summary>Un combat à vagues en cours : la prochaine vague, et qui vient d'arriver.</summary>
        public sealed class EnCours
        {
            public Donjon Donjon { get; init; } = null!;
            public int Joueurs { get; init; }
            /// <summary>Le numéro de la prochaine vague à venir (la 1 est là dès le début).</summary>
            public int Prochaine { get; set; } = 2;
            /// <summary>Les monstres rendus invulnérables à leur arrivée, et la ronde de leur arrivée.</summary>
            public Dictionary<long, int> Proteges { get; } = new();
            /// <summary>
            /// Le numéro de la ligne « Invulnérable » que l'arrivée a posée sur chacun (D1b-57) : c'est
            /// elle seule qui part après son premier tour, pas l'état que sa propre mécanique lui a mis depuis.
            /// </summary>
            public Dictionary<long, int> FilesDeProtection { get; } = new();
            public bool Finie => Prochaine > Donjon.Liste.Count;
        }

        private static readonly object _verrou = new();
        private static Dictionary<long, Donjon>? _parCarte;
        private static List<CombatDeQuete>? _desQuetes;
        private static readonly ConcurrentDictionary<long, EnCours> _combats = new();
        private static readonly ConcurrentDictionary<long, Donjon> _prevus = new();
        private static readonly ConcurrentDictionary<long, (CombatDeQuete Combat, DateTime Quand)> _gagnes = new();

        // Un combat fini, gagné ou perdu, n'a plus de vagues à venir ; un combat de quête gagné
        // se garde un moment, le temps que chaque joueur passe par QuestWatcher.
        static Vagues() => Handlers.FightEvents.Acaba += AlAcabar;

        private static void AlAcabar(Astresang.World.Fights.FightInstance combat, bool azulGana)
        {
            if (azulGana && De(combat.FightId)?.Donjon.Quete is { } quete)
            {
                foreach (var vieux in _gagnes.Where(g => g.Value.Quand < DateTime.UtcNow.AddMinutes(-10)).ToList())
                    _gagnes.TryRemove(vieux.Key, out _);
                _gagnes[combat.FightId] = (quete, DateTime.UtcNow);
            }
            Oublier(combat.FightId);
        }

        internal static string Dossier => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "meca-donjon");

        /// <summary>Les donjons à vagues lus, par carte de leur salle.</summary>
        public static IReadOnlyDictionary<long, Donjon> ParCarte
        {
            get
            {
                lock (_verrou) return _parCarte ??= Charger(Dossier);
            }
        }

        /// <summary>
        /// L'étape de scénario d'un effet 2194 lancé par ce sort et ce grade (D1b-159), cherchée dans
        /// tous les donjons à vagues ; rien quand aucune fiche ne la dit (les 13 autres sorts qui
        /// portent un 2194 ne font toujours rien).
        /// </summary>
        public static EtapeDeScenario? EtapeDuScenario(int sort, int grade)
        {
            foreach (var donjon in ParCarte.Values)
                foreach (var etape in donjon.Scenario)
                    if (etape.Sort == sort && etape.Grade == grade) return etape;
            return null;
        }

        /// <summary>Le donjon à vagues de cette salle, ou rien.</summary>
        public static Donjon? DeLaCarte(long carte) => ParCarte.TryGetValue(carte, out var d) ? d : null;

        /// <summary>Pour les tests : lire un autre dossier de fiches.</summary>
        internal static void Recharger(string? dossier = null)
        {
            lock (_verrou) _parCarte = Charger(dossier ?? Dossier);
        }

        internal static Dictionary<long, Donjon> Charger(string dossier)
        {
            var parCarte = new Dictionary<long, Donjon>();
            if (!Directory.Exists(dossier)) return parCarte;

            var saisies = LireSaisies(Path.Combine(dossier, FichierSaisies));
            foreach (var fichier in Directory.GetFiles(dossier, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                if (Path.GetFileName(fichier).Equals(FichierSaisies, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var donjon = LireFiche(JsonNode.Parse(File.ReadAllText(fichier))!, saisies);
                    if (donjon == null) continue;
                    foreach (long carte in donjon.Cartes) parCarte[carte] = donjon;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Vagues] Fiche illisible, ignorée : {Path.GetFileName(fichier)} ({ex.Message})");
                }
            }
            Console.WriteLine($"[Vagues] {parCarte.Values.Distinct().Count()} donjon(s) à vagues lus dans {dossier}.");
            return parCarte;
        }

        internal const string FichierSaisies = "saisies.json";

        /// <summary>
        /// <c>saisies.json</c> : <c>{ "&lt;id du donjon&gt;": { "tours": [1, 6, …], "pv_pourcent_des_2": 75,
        /// "invulnerable": true, "vagues": [ { "base": [ids], "plus": [ids] } | null, … ] } }</c>.
        /// </summary>
        internal static Dictionary<int, Saisie> LireSaisies(string fichier)
        {
            var parDonjon = new Dictionary<int, Saisie>();
            if (!File.Exists(fichier)) return parDonjon;
            try
            {
                foreach (var (cle, valeur) in JsonNode.Parse(File.ReadAllText(fichier))!.AsObject())
                {
                    if (!int.TryParse(cle, out int id) || valeur is not JsonObject o) continue;
                    parDonjon[id] = LireSaisie(o);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Vagues] {FichierSaisies} illisible, ignoré ({ex.Message})");
            }
            return parDonjon;
        }

        internal static Saisie LireSaisie(JsonObject o)
        {
            static List<int> Ids(JsonNode? n) => n?.AsArray().Select(i => (int)i!).ToList() ?? new List<int>();
            return new Saisie
            {
                Tours = o["tours"] is JsonArray t && t.Count > 0 ? Ids(t) : null,
                PvPourcentDes2 = (int?)o["pv_pourcent_des_2"],
                Invulnerable = (bool?)o["invulnerable"],
                Vagues = o["vagues"]?.AsArray()
                    .Select(w => w is JsonObject v ? ((List<int>, List<int>)?)(Ids(v["base"]), Ids(v["plus"])) : null)
                    .ToList() ?? new(),
                Presents = o["presents"]?.AsArray().OfType<JsonObject>()
                    .Where(p => (int?)p["monstre"] is > 0)
                    .Select(p => new Present((int)p["monstre"]!, (int?)p["grade"] ?? 0, (int?)p["case"] ?? -1,
                                             (bool?)p["ne_compte_pas"] ?? true))
                    .ToList() ?? new(),
                Scenario = o["scenario"]?.AsArray().OfType<JsonObject>()
                    .Where(e => (int?)e["sort"] is > 0 && (int?)e["lance"] is > 0)
                    .Select(e => new EtapeDeScenario((int)e["sort"]!, (int?)e["grade"] ?? 1,
                                                     (int)e["lance"]!, (int?)e["lance_grade"] ?? 1))
                    .ToList() ?? new(),
            };
        }

        internal static Donjon? LireFiche(JsonNode fiche, IReadOnlyDictionary<int, Saisie>? saisies = null)
        {
            var vagues = fiche["vagues"];
            var don = fiche["donjon"];
            if (vagues == null || don == null) return null;
            int nombre = (int?)vagues["nombre"] ?? 0;
            if (nombre < 2) return null;

            int id = (int?)don["id_world_db"] ?? (int?)don["id_donjon"] ?? 0;
            var saisie = saisies != null && saisies.TryGetValue(id, out var si) ? si : null;
            var parametres = new Dictionary<string, JsonNode?>();
            foreach (var regle in vagues["regles"]?.AsArray() ?? new JsonArray())
                foreach (var (cle, valeur) in regle?["parametres"]?.AsObject() ?? new JsonObject())
                    parametres[cle] = valeur;

            var boss = don["boss"]?.AsArray().Select(b => (int)b!).ToList() ?? new List<int>();
            var liste = new List<Vague>();
            var ecrites = vagues["liste"]?.AsArray() ?? new JsonArray();
            int pvDes = int.MaxValue, pvPourcent = 100;
            if (saisie?.PvPourcentDes2 is int pvSaisi)
            {
                pvDes = 2;
                pvPourcent = pvSaisi;
            }
            else if (parametres.TryGetValue("pv_pourcent_des_vague", out var pv) && pv is JsonObject)
            {
                pvDes = (int?)pv["a_partir_de"] ?? int.MaxValue;
                pvPourcent = (int?)pv["pv_pourcent"] ?? 100;
            }
            int bossVague = parametres.TryGetValue("boss_vague", out var bv) && bv is JsonValue v
                            && v.TryGetValue(out int b) ? b : 1;

            for (int n = 1; n <= nombre; n++)
            {
                var ecrite = ecrites.FirstOrDefault(w => (int?)w?["numero"] == n);
                var exacte = saisie != null && n <= saisie.Vagues.Count ? saisie.Vagues[n - 1] : null;
                liste.Add(new Vague
                {
                    Numero = n,
                    Ronde = (int?)ecrite?["tour"] ?? 0,
                    PvPourcent = n >= pvDes ? pvPourcent : (int?)ecrite?["pv_pourcent"] ?? 100,
                    Base = exacte?.Base ?? new List<int>(),
                    Plus = exacte?.Plus ?? new List<int>(),
                    AvecBoss = (bool?)ecrite?["avec_boss"] ?? n == bossVague,
                    Pool = ecrite?["pool"]?.AsArray().Select(p => (int)p!).ToList() ?? new List<int>(),
                });
            }

            var donjon = new Donjon
            {
                Id = id,
                Nom = (string?)don["nom"] ?? id.ToString(),
                Cartes = SallesAVagues(don),
                Boss = boss,
                Liste = liste,
                AvanceSiVidee = Vrai(parametres, "avance_si_vague_videe"),
                InvulnerableALArrivee = saisie?.Invulnerable ?? Vrai(parametres, "invulnerable_a_l_arrivee"),
                MonstresParVague = parametres.TryGetValue("monstres_par_vague", out var mpv) && mpv is JsonValue m
                                   && m.TryGetValue(out int nb) ? nb : null,
                Presents = saisie?.Presents ?? new List<Present>(),
                Scenario = saisie?.Scenario ?? new List<EtapeDeScenario>(),
            };
            foreach (var present in donjon.Presents.Where(p => p.NeComptePas)) donjon.NeComptentPas.Add(present.Monstre);
            PoserLeCalendrier(donjon, vagues["tours"]?.AsArray().Select(t => (int)t!).ToList(),
                              saisie?.Tours);
            return donjon.Cartes.Count == 0 ? null : donjon;
        }

        /// <summary>
        /// La salle du combat à vagues : celle de la fiche ; s'il y en a plusieurs, la dernière
        /// (D1a-08 : DungeonRooms donne deux salles à Cour Sombre, Orukam et Imagiro, le guide une).
        /// </summary>
        private static HashSet<long> SallesAVagues(JsonNode don)
        {
            var salles = don["salles_world_db"]?.AsArray()
                .Select(s => ((int?)s?["position"] ?? 0, (long?)s?["map"] ?? 0))
                .Where(s => s.Item2 != 0).OrderBy(s => s.Item1).ToList();
            var cartes = new HashSet<long>();
            if (salles is { Count: > 0 }) cartes.Add(salles[^1].Item2);
            return cartes;
        }

        /// <summary>
        /// Les rondes d'arrivée : celles de la fiche, complétées par <c>saisies.json</c>, puis
        /// tous les <see cref="IntervalleParDefaut"/> tours après la dernière connue. La vague 1 est
        /// toujours là dès la ronde 1.
        /// </summary>
        internal static void PoserLeCalendrier(Donjon donjon, List<int>? toursDeLaFiche, List<int>? toursDuCalendrier)
        {
            var tours = toursDuCalendrier ?? toursDeLaFiche ?? new List<int>();
            if (toursDuCalendrier != null) donjon.SourceCalendrier = FichierSaisies;
            else if (donjon.Liste.Any(w => w.Ronde == 0 && w.Numero > tours.Count)) donjon.SourceCalendrier = "défaut";

            int derniere = 1;
            foreach (var vague in donjon.Liste)
            {
                if (toursDuCalendrier != null || vague.Ronde == 0)
                    vague.Ronde = vague.Numero <= tours.Count ? tours[vague.Numero - 1] : 0;
                if (vague.Numero == 1) vague.Ronde = 1;
                if (vague.Ronde <= derniere && vague.Numero > 1) vague.Ronde = derniere + donjon.Intervalle;
                derniere = vague.Ronde;
            }
        }

        private static bool Vrai(Dictionary<string, JsonNode?> p, string cle)
            => p.TryGetValue(cle, out var n) && n is JsonValue v && v.TryGetValue(out bool b) && b;

        /// <summary>Combien de monstres dans une vague, boss compris.</summary>
        public static int Taille(Donjon donjon, int joueurs)
            => donjon.MonstresParVague ?? Math.Clamp(joueurs, MobSpawnManager.DungeonMinimum, MobSpawnManager.DungeonGroupSize);

        /// <summary>
        /// Les monstres d'une vague : ceux de la saisie (la base, puis un de plus par joueur au-delà
        /// de la base), sinon le boss d'abord si c'est la sienne, puis des tirés du pool jusqu'à la
        /// taille. Les grades (de 0) au hasard, bornés par ceux du monstre à la composition. Une
        /// base partielle (le guide n'en nomme qu'une partie) se complète par le pool.
        /// </summary>
        public static List<(int Monstruo, int Grado)> Tirer(Donjon donjon, int numero, int joueurs, Random hasard)
        {
            var vague = donjon.Liste.FirstOrDefault(w => w.Numero == numero);
            var membres = new List<(int, int)>();
            if (vague == null) return membres;
            int taille = vague.Taille ?? Taille(donjon, joueurs);
            if (vague.Base.Count > 0)
            {
                foreach (int m in vague.Base.Concat(vague.Plus.Take(Math.Max(0, taille - vague.Base.Count))))
                    membres.Add((m, hasard.Next(MobSpawnManager.MobMember.MaxGradesPerMonster)));
                if (!vague.Partielle) return membres;
            }
            else if (vague.AvecBoss && donjon.Boss.Count > 0) membres.Add((donjon.Boss[0], hasard.Next(MobSpawnManager.MobMember.MaxGradesPerMonster)));
            var pool = vague.Pool.Where(p => !donjon.Boss.Contains(p)).ToList();
            if (pool.Count == 0) return membres;
            while (membres.Count < taille)
                membres.Add((pool[hasard.Next(pool.Count)], hasard.Next(MobSpawnManager.MobMember.MaxGradesPerMonster)));
            return membres;
        }

        // ── Les combats de quête (étape D1a-35) ───────────────────────────────────────────────

        internal static string DossierDesQuetes => Path.Combine(Dossier, "quetes");
        internal const string FichierComplements = "complements.json";

        /// <summary>Les combats à vagues des quêtes, lus dans <c>datos/meca-donjon/quetes/</c>.</summary>
        public static IReadOnlyList<CombatDeQuete> DesQuetes
        {
            get
            {
                lock (_verrou) return _desQuetes ??= ChargerQuetes(DossierDesQuetes)
                                                     .Concat(ChargerQuetes(DossierDesCombatsSimples)).ToList();
            }
        }

        /// <summary>
        /// Les combats d'une seule vague qu'une réponse à un PNJ lance (étape D1b-127 : Incarnam), même
        /// format de fiche : même lancement, même fin, même refus de la parole du jeu.
        /// </summary>
        internal static string DossierDesCombatsSimples
            => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "combats-quetes");

        /// <summary>
        /// Pour les tests : lire un autre dossier de fiches de quête, avec les combats simples comme
        /// <see cref="DesQuetes"/> (sans eux, un test lancé en même temps lisait 47 combats au lieu de 52).
        /// </summary>
        internal static void RechargerQuetes(string? dossier = null)
        {
            // Same list as DesQuetes: the one-wave fights of datos/combats-quetes stay next to the quest
            // fights (without them, a reload left QuetesIncarnamTests five fights short, by test order).
            lock (_verrou) _desQuetes = ChargerQuetes(dossier ?? DossierDesQuetes)
                                        .Concat(ChargerQuetes(DossierDesCombatsSimples)).ToList();
        }

        internal static List<CombatDeQuete> ChargerQuetes(string dossier)
        {
            var combats = new List<CombatDeQuete>();
            if (!Directory.Exists(dossier)) return combats;

            var complements = new Dictionary<string, JsonObject>();
            string fichier = Path.Combine(dossier, FichierComplements);
            if (File.Exists(fichier))
            {
                try
                {
                    foreach (var (cle, valeur) in JsonNode.Parse(File.ReadAllText(fichier))!["combats"]?.AsObject() ?? new JsonObject())
                        if (valeur is JsonObject o) complements[cle] = o;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Vagues] {FichierComplements} illisible, ignoré ({ex.Message})");
                }
            }

            foreach (var f in Directory.GetFiles(dossier, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                if (Path.GetFileName(f).Equals(FichierComplements, StringComparison.OrdinalIgnoreCase)) continue;
                if (Path.GetFileName(f).Equals(FichierPrise, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    combats.AddRange(LireFicheQuete(JsonNode.Parse(File.ReadAllText(f))!, complements));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Vagues] Fiche de quête illisible, ignorée : {Path.GetFileName(f)} ({ex.Message})");
                }
            }
            Console.WriteLine($"[Vagues] {combats.Count} combat(s) à vagues de {combats.Select(c => c.Quete).Distinct().Count()} quête(s) lus dans {dossier}.");
            return combats;
        }

        // ── Prendre ces quêtes chez leur donneur et les finir (étape D1b-43) ─────────────────

        internal const string FichierPrise = "prise.json";

        /// <summary>Le réglage : les quêtes d'avant qui ne se jouent pas sur ce serveur sont tenues pour faites.</summary>
        public const string ReglageQuetesDAvant = "quetes.vagues.quetes_d_avant";

        /// <summary>Qui donne une quête à vagues, où, ce qu'il dit et la réponse qui la donne.</summary>
        public sealed record Donneur(int Pnj, long Carte, long Phrase, long Reponse);

        /// <summary>
        /// Ce qu'il faut pour prendre une quête à vagues chez son donneur et la finir, lu de
        /// <c>datos/meca-donjon/quetes/prise.json</c> (fait par l'étape D1b-43, chaque ligne avec son pourquoi).
        /// </summary>
        public sealed class PriseDeQuete
        {
            public int Quete { get; init; }
            public List<Donneur> Donneurs { get; init; } = new();
            /// <summary>Les quêtes d'avant que la condition demande et qui ne se jouent pas ici.</summary>
            public HashSet<int> QuetesDAvantLevees { get; init; } = new();
            /// <summary>Les succès que la condition demande et dont les quêtes ne se jouent pas ici non plus.</summary>
            public HashSet<int> SuccesLeves { get; init; } = new();
            /// <summary>Les objectifs que le serveur ne voit pas : passés dès que tous ceux d'avant sont faits.</summary>
            public HashSet<int> APasser { get; init; } = new();
        }

        private static Dictionary<int, PriseDeQuete>? _prises;

        /// <summary>Les 43 quêtes à vagues qui se prennent chez leur donneur, par numéro de quête.</summary>
        public static IReadOnlyDictionary<int, PriseDeQuete> Prises
        {
            get
            {
                lock (_verrou) return _prises ??= ChargerPrises(Path.Combine(DossierDesQuetes, FichierPrise));
            }
        }

        /// <summary>Pour les tests : relire un autre fichier.</summary>
        internal static void RechargerPrises(string? fichier = null)
        {
            lock (_verrou) _prises = ChargerPrises(fichier ?? Path.Combine(DossierDesQuetes, FichierPrise));
        }

        internal static Dictionary<int, PriseDeQuete> ChargerPrises(string fichier)
        {
            var prises = new Dictionary<int, PriseDeQuete>();
            if (!File.Exists(fichier)) return prises;
            try
            {
                foreach (var (cle, valeur) in JsonNode.Parse(File.ReadAllText(fichier))!["quetes"]?.AsObject() ?? new JsonObject())
                {
                    if (!int.TryParse(cle, out int quete) || valeur is not JsonObject o) continue;
                    var prise = new PriseDeQuete { Quete = quete };
                    foreach (var d in o["donneurs"]?.AsArray() ?? new JsonArray())
                    {
                        if (d == null) continue;
                        int pnj = (int?)d["pnj"] ?? 0;
                        if (pnj == 0) continue;
                        prise.Donneurs.Add(new Donneur(pnj, (long?)d["carte"] ?? 0, (long?)d["phrase"] ?? 0, (long?)d["reponse"] ?? 0));
                    }
                    foreach (var q in o["quetes_d_avant_levees"]?.AsArray() ?? new JsonArray())
                        if (q != null) prise.QuetesDAvantLevees.Add((int)q);
                    foreach (var a in o["succes_leves"]?.AsArray() ?? new JsonArray())
                        if (a != null) prise.SuccesLeves.Add((int)a);
                    foreach (var (obj, _) in o["a_passer"]?.AsObject() ?? new JsonObject())
                        if (int.TryParse(obj, out int id)) prise.APasser.Add(id);
                    prises[quete] = prise;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Vagues] {FichierPrise} illisible, ignoré ({ex.Message})");
                return new Dictionary<int, PriseDeQuete>();
            }
            Console.WriteLine($"[Vagues] {prises.Count} quête(s) à vagues à prendre chez leur donneur, " +
                              $"{prises.Values.Sum(p => p.APasser.Count)} objectif(s) que le serveur passe.");
            return prises;
        }

        /// <summary>
        /// Les objectifs à passer maintenant : dans l'ordre de l'étape, ceux que le serveur ne voit pas
        /// et dont tous ceux d'avant sont faits. S'arrête au premier que le serveur sait fermer et qui
        /// ne l'est pas encore : le joueur a encore à le faire.
        /// </summary>
        public static List<int> APasserMaintenant(IReadOnlyList<int> objectifs, IReadOnlyCollection<int> faits, ISet<int> aPasser)
        {
            var liste = new List<int>();
            foreach (int id in objectifs)
            {
                if (faits.Contains(id)) continue;
                if (!aPasser.Contains(id)) break;
                liste.Add(id);
            }
            return liste;
        }

        /// <summary>
        /// Une fiche <c>meca-quete/0.1</c> : un combat par élément de <c>combats</c>. Ce qui manque à
        /// la fiche (carte, PNJ, monstres en image) vient de <c>complements.json</c>, clé
        /// « &lt;quête&gt;/&lt;combat&gt; ». Un combat sans vagues décrites en a une seule.
        /// </summary>
        internal static List<CombatDeQuete> LireFicheQuete(JsonNode fiche, IReadOnlyDictionary<string, JsonObject>? complements = null)
        {
            var combats = new List<CombatDeQuete>();
            if ((string?)fiche["format"] != "meca-quete/0.1") return combats;
            int quete = (int?)fiche["quete"]?["id"] ?? 0;
            string nomQuete = (string?)fiche["quete"]?["nom"] ?? quete.ToString();
            var roles = fiche["monstres"]?.AsArray().Where(m => m != null).ToList() ?? new List<JsonNode?>();
            var boss = roles.Where(m => (string?)m!["role"] == "boss").Select(m => (int)m!["id"]!).ToList();
            var ennemis = roles.Where(m => (string?)m!["role"] == "monstre").Select(m => (int)m!["id"]!).ToList();

            foreach (var c in fiche["combats"]?.AsArray() ?? new JsonArray())
            {
                if (c == null) continue;
                string id = (string?)c["id"] ?? "";
                var plus = complements != null && complements.TryGetValue($"{quete}/{id}", out var co) ? co : null;
                var lancement = c["lancement"];
                var vagues = c["vagues"];
                var parametres = new Dictionary<string, JsonNode?>();
                foreach (var regle in vagues?["regles"]?.AsArray() ?? new JsonArray())
                    foreach (var (cle, valeur) in regle?["parametres"]?.AsObject() ?? new JsonObject())
                        parametres[cle] = valeur;

                var ecrites = vagues?["liste"]?.AsArray() ?? new JsonArray();
                int nombre = Math.Max(1, (int?)vagues?["nombre"] ?? ecrites.Count);
                var tailles = parametres.TryGetValue("monstres_par_vague", out var mpv) ? mpv : null;
                var poolDuComplement = plus?["pool"]?.AsArray().Select(p => (int)p!).ToList() ?? new List<int>();
                int bossVague = parametres.TryGetValue("boss_vague", out var bv) && bv is JsonValue bvv
                                && bvv.TryGetValue(out int b) ? b : 1;
                int pvDes = int.MaxValue, pvPourcent = 100;
                if (parametres.TryGetValue("pv_pourcent_des_vague", out var pv) && pv is JsonObject)
                {
                    pvDes = (int?)pv["a_partir_de"] ?? int.MaxValue;
                    pvPourcent = (int?)pv["pv_pourcent"] ?? 100;
                }

                var liste = new List<Vague>();
                for (int n = 1; n <= nombre; n++)
                {
                    var ecrite = ecrites.FirstOrDefault(w => (int?)w?["numero"] == n);
                    var exacte = new List<int>();
                    foreach (var part in ecrite?["composition"]?.AsArray() ?? new JsonArray())
                        for (int i = 0; i < Math.Max(1, (int?)part?["nombre"] ?? 1); i++) exacte.Add((int)part!["monstre"]!);
                    bool partielle = ecrite?["composition_partielle"] is JsonValue cp && cp.TryGetValue(out bool vrai) && vrai;
                    // Ce qui complète la vague : son pool sans le boss (ni, si elle est partielle, ceux
                    // déjà nommés), sinon les monstres que le complément a trouvés, sinon ceux de la fiche.
                    var pool = (ecrite?["pool"]?.AsArray().Select(p => (int)p!) ?? Enumerable.Empty<int>())
                               .Where(p => !boss.Contains(p) && !(partielle && exacte.Contains(p))).ToList();
                    if (pool.Count == 0)
                        pool = poolDuComplement.Count > 0 ? poolDuComplement : ennemis.Where(e => !exacte.Contains(e)).ToList();
                    liste.Add(new Vague
                    {
                        Numero = n,
                        Ronde = (int?)ecrite?["tour"] ?? 0,
                        PvPourcent = n >= pvDes ? pvPourcent : 100,
                        Base = exacte,
                        Partielle = partielle,
                        AvecBoss = (bool?)ecrite?["avec_boss"] ?? n == bossVague,
                        Pool = pool,
                        Taille = tailles is JsonArray ta && n <= ta.Count ? (int?)ta[n - 1]
                               : tailles is JsonValue tv && tv.TryGetValue(out int t) ? t
                               : TailleEcrite(ecrite?["taille"]),
                    });
                }

                long carte = (long?)lancement?["carte"] ?? (long?)plus?["carte"] ?? 0;
                var donjon = new Donjon
                {
                    Id = quete,
                    Nom = $"{nomQuete} ({id})",
                    Cartes = carte != 0 ? new HashSet<long> { carte } : new HashSet<long>(),
                    Boss = boss,
                    Liste = liste,
                    AvanceSiVidee = Vrai(parametres, "avance_si_vague_videe"),
                    InvulnerableALArrivee = Vrai(parametres, "invulnerable_a_l_arrivee"),
                    Intervalle = parametres.TryGetValue("intervalle_tours", out var it) && it is JsonValue itv
                                 && itv.TryGetValue(out int pas) && pas > 0 ? pas : IntervalleParDefaut,
                    Allies = LireAllies(plus?["allies"] ?? c["allies"]),
                    MortDefaite = Ids(plus?["mort_defaite"]),
                    VictoireRonde = (int?)plus?["victoire_ronde"] ?? 0,
                    NeComptentPas = Ids(plus?["ne_comptent_pas"]),
                    PvParJoueurs = plus?["pv_par_joueurs"] is JsonObject pj
                                   ? ((int?)pj["seul"] ?? 0, (int?)pj["a_quatre"] ?? 0) : null,
                };
                var tours = vagues?["tours"]?.AsArray().Select(t => (int)t!).ToList();
                if (tours is not { Count: > 0 } && parametres.TryGetValue("tours", out var tp) && tp is JsonArray tpa)
                    tours = tpa.Select(t => (int)t!).ToList();
                var toursForces = plus?["tours"]?.AsArray().Select(t => (int)t!).ToList();
                PoserLeCalendrier(donjon, tours, toursForces);
                if (toursForces != null) donjon.SourceCalendrier = FichierComplements;

                var combat = new CombatDeQuete
                {
                    Id = id,
                    Quete = quete,
                    Nom = (string?)c["nom"] ?? (string?)c["objectif_texte"] ?? id,
                    Etape = (int?)c["etape"] ?? 0,
                    Objectifs = c["objectifs"]?.AsArray().Select(o => (int)o!).ToList() ?? new List<int>(),
                    Lancement = (string?)lancement?["type"] ?? "pnj",
                    Pnj = (int?)lancement?["pnj"] ?? (int?)plus?["pnj"] ?? 0,
                    Reponse = (long?)lancement?["reponse"] ?? 0,
                    Carte = carte,
                    DansLArbre = (bool?)lancement?["dans_l_arbre"] ?? false,
                    FermeLObjectif = (bool?)plus?["ferme_objectif"] ?? true,
                    Rejoindre = (string?)plus?["rejoindre"] ?? (string?)c["rejoindre"] ?? RejoindreGroupe,
                    LesVagues = donjon,
                };
                donjon.Quete = combat;
                combats.Add(combat);
            }
            return combats;
        }

        private static HashSet<int> Ids(JsonNode? liste)
            => liste?.AsArray().Select(i => (int)i!).ToHashSet() ?? new HashSet<int>();

        /// <summary>
        /// Les alliés de la fiche (ou de <c>complements.json</c>, qui passe avant). Sans numéro de monstre
        /// (« 3 Kanigs » sans leurs noms), rien ; une arrivée écrite « vague 3 » compte.
        /// </summary>
        internal static List<Allie> LireAllies(JsonNode? liste)
        {
            var allies = new List<Allie>();
            foreach (var a in liste?.AsArray() ?? new JsonArray())
            {
                int monstre = (int?)a?["monstre"] ?? 0;
                if (monstre == 0) continue;
                var arrivee = System.Text.RegularExpressions.Regex.Match((string?)a!["arrivee"] ?? "", @"\d+");
                allies.Add(new Allie(monstre, Math.Max(1, (int?)a["nombre"] ?? 1), arrivee.Success ? int.Parse(arrivee.Value) : 1));
            }
            return allies;
        }

        /// <summary>
        /// Par combien multiplier les PV de la base selon le nombre de joueurs : 1 seul, et la pente du
        /// guide au-delà (Avis de tempête : 1 500 PV seul, 7 000 à quatre).
        /// </summary>
        public static double FacteurDePv(Donjon donjon, int joueurs)
        {
            if (donjon.PvParJoueurs is not { Seul: > 0 } pv || joueurs <= 1) return 1;
            return (pv.Seul + (joueurs - 1) * (pv.AQuatre - pv.Seul) / 3.0) / pv.Seul;
        }

        /// <summary>
        /// La taille d'une vague écrite en toutes lettres par la fiche : « 5 monstres » = 5,
        /// « 1 Individu Encapuchonné + 6 monstres » = 7 ; rien quand elle n'a pas de nombre.
        /// </summary>
        internal static int? TailleEcrite(JsonNode? taille)
        {
            if (taille is not JsonValue v || !v.TryGetValue(out string? texte) || texte == null) return null;
            int somme = System.Text.RegularExpressions.Regex.Matches(texte, @"\d+").Sum(m => int.Parse(m.Value));
            return somme > 0 ? somme : null;
        }

        /// <summary>Le premier monstre de la vague 1, à son premier grade : de quoi composer le groupe qu'on « percute ».</summary>
        /// <remarks>
        /// Les vrais monstres sont tirés à la création du combat, avec le dé du combat
        /// (<see cref="PrendreLePrevu"/>) : ce groupe ne sert qu'à le lancer.
        /// </remarks>
        public static (int Monstruo, int Grado)? Porteur(Donjon donjon)
        {
            var v = donjon.Liste.FirstOrDefault();
            int m = v == null ? 0 : v.Base.Count > 0 ? v.Base[0] : v.Pool.FirstOrDefault();
            return m == 0 ? null : (m, 0);
        }

        /// <summary>Le prochain combat que lance ce personnage sera ces vagues-là (un combat de quête).</summary>
        public static void Prevoir(long personnage, Donjon donjon) => _prevus[personnage] = donjon;

        /// <summary>Les vagues prévues pour le combat que ce personnage est en train de monter, une seule fois.</summary>
        public static Donjon? PrendreLePrevu(long personnage) => _prevus.TryRemove(personnage, out var d) ? d : null;

        public static void OublierLePrevu(long personnage) => _prevus.TryRemove(personnage, out _);

        /// <summary>Les vagues prévues pour ce personnage, sans les prendre (qui du groupe peut entrer, D1b-84).</summary>
        public static Donjon? VoirLePrevu(long personnage) => _prevus.TryGetValue(personnage, out var d) ? d : null;

        /// <summary>Valeurs de <see cref="CombatDeQuete.Rejoindre"/> (clé « rejoindre » d'une fiche ou de <c>complements.json</c>).</summary>
        public const string RejoindreGroupe = "groupe", RejoindreSiQuete = "quete";

        /// <summary>Le combat de quête de cette clé (« 2414/SOS-C1 »), ou rien.</summary>
        public static CombatDeQuete? QueteDeCle(string cle) => DesQuetes.FirstOrDefault(c => c.Cle == cle);

        /// <summary>Le combat de quête que ce combat-là vient de gagner, ou rien.</summary>
        public static CombatDeQuete? GagneDeQuete(long combat) => _gagnes.TryGetValue(combat, out var g) ? g.Combat : null;

        // ── Le combat en cours ────────────────────────────────────────────────────────────────

        /// <summary>Un combat vient de se monter dans une salle à vagues : on compte ses vagues d'ici.</summary>
        public static EnCours Commencer(long combat, Donjon donjon, int joueurs)
        {
            var enCours = new EnCours { Donjon = donjon, Joueurs = joueurs };
            _combats[combat] = enCours;
            Console.WriteLine($"[Vagues] Combat #{combat} : {donjon.Nom}, {donjon.Liste.Count} vagues aux rondes " +
                              $"{string.Join(", ", donjon.Liste.Select(w => w.Ronde))} (calendrier : {donjon.SourceCalendrier}).");
            return enCours;
        }

        public static EnCours? De(long combat) => _combats.TryGetValue(combat, out var e) ? e : null;

        public static void Oublier(long combat) => _combats.TryRemove(combat, out _);

        /// <summary>
        /// La vague qui doit arriver maintenant, ou 0. <paramref name="videe"/> : il ne reste plus
        /// un monstre vivant, boss compris ; alors la suivante vient tout de suite, sinon le combat
        /// finirait gagné avant ses vagues (avec le boss compté, c'est aussi ce que veulent les
        /// fiches qui disent <c>avance_si_vague_videe</c>, et le Chalœil, avance interdite boss vivant).
        /// Une vague qui arrive en avance ne décale pas les suivantes.
        /// </summary>
        public static int QuiArrive(EnCours enCours, int ronde, bool videe)
        {
            if (enCours.Finie) return 0;
            var prochaine = enCours.Donjon.Liste[enCours.Prochaine - 1];
            if (videe || ronde >= prochaine.Ronde) return prochaine.Numero;
            return 0;
        }

        /// <summary>
        /// Les monstres arrivés invulnérables qui ont fini leur premier tour : arrivés à une ronde
        /// d'avant, ils ont joué. Rendus, et oubliés.
        /// </summary>
        public static List<long> FinDeProtection(EnCours enCours, int ronde)
        {
            var finis = enCours.Proteges.Where(p => p.Value < ronde).Select(p => p.Key).ToList();
            foreach (long id in finis) enCours.Proteges.Remove(id);
            return finis;
        }

        /// <summary>
        /// La protection d'arrivée retirée, elle seule (D1b-57) : la ligne que la vague a posée
        /// (<paramref name="numero"/>), pas un « Invulnérable » que le monstre a pris pendant sa
        /// ronde d'arrivée par sa propre mécanique (Lotus d'Orukam et d'Imagiro, résurrection du
        /// Vortex…). L'état ne part que si plus aucune ligne ne le tient. Rien si la ligne n'y est plus.
        /// </summary>
        public static Astresang.World.Fights.Buff? QuitarLaProteccion(Astresang.World.Fights.Buffs buffs, int numero)
        {
            var fila = buffs.Puestos.FirstOrDefault(b => b.Numero == numero && b.Estado == EtatInvulnerable);
            if (fila == null || !buffs.QuitarFila(fila)) return null;
            return fila;
        }
    }

    /// <summary>
    /// Étape D1b-43 : les quêtes à vagues prises chez leur donneur. Leurs quêtes d'avant ne se jouent
    /// pas sur ce serveur (donneurs absents, dialogues non écrits) : allumé, elles sont tenues pour
    /// faites pour ces 43 quêtes seulement ; éteint, la condition du jeu s'applique telle quelle.
    /// </summary>
    internal sealed class ReglagesQuetesAVagues : Reglages.IDeclareReglages
    {
        public IEnumerable<Reglages.Reglage> Declarer()
        {
            yield return Reglages.Reglage.OuiNon(Vagues.ReglageQuetesDAvant, "Quêtes",
                "Quêtes à vagues : tenir pour faites les quêtes d'avant qui ne se jouent pas encore sur ce serveur (sinon la plupart ne se prennent pas).",
                true);
        }
    }
}
