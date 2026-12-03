using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using System.Threading;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Las anomalías temporales: la pestaña que sale al lado de la lista de zaaps.
    ///
    /// ─── No son zaaps sin activar ───────────────────────────────────────────────────────────
    ///
    /// Lo parecen: la tabla del cliente trae 62 zaaps y marca 15 como no activados, y esos 15 son
    /// justo los que llevan el dibujo 74685 en vez del 301199. Pero el dibujo no es «otro modelo de
    /// zaap», es el VESTIGIO, y el servidor real lo declara con tipo 359, no 16. Lo que hay en esos
    /// mapas no es un zaap apagado: es el sitio donde puede aparecer una anomalía.
    ///
    /// ─── Cómo viajan por el cable ───────────────────────────────────────────────────────────
    ///
    /// En el MISMO hjj que los zaaps y en el mismo campo repetido. Lo que las distingue son dos
    /// campos que el zaap normal no manda:
    ///
    ///   f3 = 4          la pestaña. 1 es el zaapi, 4 la anomalía, y el zaap no manda el campo.
    ///   f4 { f2, f3 }   el reloj: f2 minutos que le quedan, f3 los que dura.
    ///
    /// Y al elegirla el cliente contesta <c>hjc { f2: 4, f3: subzona }</c> — la SUBZONA, no el
    /// mapa, que es al revés que el zaap y el zaapi. Por eso se indexan por subzona.
    ///
    /// ─── Qué está medido y qué es nuestro ───────────────────────────────────────────────────
    ///
    /// Medido: los 120 minutos de duración (sale así en las 27 entradas), que el f2 baja de minuto
    /// en minuto —entre dos capturas separadas 70,9 segundos, cinco de las seis anomalías activas
    /// bajaron exactamente 1—, que el nivel es el de la subzona (16 de 16), que cuesta lo mismo que
    /// ir a ese mapa en zaap, y que se aterriza en el mapa 196085762, de la subzona 916,
    /// «Anomalías temporales».
    ///
    /// Nuestro: CUÁLES están activas. El servidor de Ankama rota unas seis cada dos horas y esa
    /// rotación no está en ningún dato del cliente. Aquí se ofrecen las dieciséis medidas, todas a
    /// la vez, cada una con su reloj. Es la decisión honesta: inventarse una rotación no la haría
    /// más real, sólo escondería la mitad de las anomalías la mitad del tiempo.
    /// </summary>
    public static class Anomalies
    {
        /// <summary>La pestaña donde el cliente las pone. 1 es el zaapi, 4 la anomalía.</summary>
        public const int Kind = 4;

        /// <summary>Una anomalía: dónde está su vestigio y de qué zona es.</summary>
        public readonly struct Anomaly
        {
            public Anomaly(long mapId, int subAreaId, int level, string name)
            {
                MapId = mapId; SubAreaId = subAreaId; Level = level; Name = name;
            }

            /// <summary>El mapa donde está el vestigio. Es lo que se cobra, como un zaap.</summary>
            public long MapId { get; }

            /// <summary>De qué zona es la anomalía. Es lo que el cliente manda en el hjc.</summary>
            public int SubAreaId { get; }

            public int Level { get; }
            public string Name { get; }
        }

        private static readonly List<Anomaly> _all = new();
        private static readonly Dictionary<int, Anomaly> _bySubArea = new();

        /// <summary>
        /// Whether the list is read in and safe to use. Volatile because the fast path in
        /// <see cref="Ensure"/> reads it outside the lock, and raised LAST so a reader never
        /// sees the tables half filled.
        /// </summary>
        private static volatile bool _loaded;
        private static readonly object _lock = new object();

        private static int _duration = 120;
        private static long _arrivalMap;

        /// <summary>Cuántos minutos vive una anomalía. Del f4.f3 del hjj.</summary>
        public static int Duration { get { Ensure(); return _duration; } }

        /// <summary>Dónde deja el servidor al viajar a una. Medido de la única captura que lo hace.</summary>
        /// <remarks>
        /// EVERY reader here goes through Ensure, this one above all: ZaapTravelHandler asks for
        /// the arrival map BEFORE it asks for the list, and bails out when GetMapInfo cannot find
        /// it. Answering zero because nothing had been read in yet would make the whole anomaly
        /// tab vanish, and it would not log a thing on the way out.
        /// </remarks>
        public static long ArrivalMap { get { Ensure(); return _arrivalMap; } }

        public static int Count { get { Ensure(); return _all.Count; } }
        public static IReadOnlyList<Anomaly> All { get { Ensure(); return _all; } }

        /// <summary>
        /// Reads the list, once per run. Kept as a separate call so the server pays for it at
        /// boot, with its log line, instead of on whoever first opens the travel window.
        /// </summary>
        /// <remarks>
        /// Calling it again does nothing, on purpose: the json is a measurement that does not
        /// change while the server is up, and clearing the tables to re-read it was what let a
        /// reader catch them empty.
        /// </remarks>
        public static void Initialize() => Ensure();

        private static void Ensure()
        {
            if (_loaded) return;
            lock (_lock)
            {
                if (_loaded) return;
                try
                {
                    Load();
                }
                finally
                {
                    // In a finally so a missing file counts as tried: the early returns below
                    // would otherwise send every travel request back to the disk.
                    _loaded = true;
                }
            }
        }

        private static void Load()
        {
            string path = Paths.Resolve("anomalias_3.6.10.10.json");
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Anomalies] {Path.GetFileName(path)} manquant ; sans lui, pas " +
                                  "d'onglet des anomalies. Le générer avec tools/extraer_anomalias.py.");
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;

                if (root.TryGetProperty("duracion", out var duration) && duration.GetInt32() > 0)
                    _duration = duration.GetInt32();
                if (root.TryGetProperty("mapaDestino", out var arrival))
                    _arrivalMap = arrival.GetInt64();

                if (root.TryGetProperty("anomalias", out var list))
                {
                    foreach (var entry in list.EnumerateArray())
                    {
                        var anomaly = new Anomaly(
                            entry.GetProperty("mapa").GetInt64(),
                            entry.GetProperty("subzona").GetInt32(),
                            entry.TryGetProperty("nivel", out var level) ? level.GetInt32() : 0,
                            entry.TryGetProperty("nombre", out var name) ? (name.GetString() ?? "") : "");

                        if (anomaly.SubAreaId == 0) continue;
                        _all.Add(anomaly);
                        _bySubArea[anomaly.SubAreaId] = anomaly;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Anomalies] Lecture impossible de la liste : {ex.Message}");
                return;
            }

            // Si no hay mapa de destino no se ofrece ninguna: una anomalía que no lleva a ningún
            // sitio es una entrada en la lista que al clicarla no hace nada, y eso es peor que no
            // enseñarla.
            if (_arrivalMap == 0 && _all.Count > 0)
            {
                Console.WriteLine("[Anomalies] La liste ne dit pas vers quelle carte on voyage ; elles ne sont pas proposées.");
                _all.Clear();
                _bySubArea.Clear();
                return;
            }

            Console.WriteLine($"[Anomalies] {_all.Count} actives, {_duration} minutes chacune, " +
                              $"entrée par la carte {_arrivalMap}.");
        }

        public static bool TryGet(int subAreaId, out Anomaly anomaly)
        {
            Ensure();
            return _bySubArea.TryGetValue(subAreaId, out anomaly);
        }

        /// <summary>
        /// Los minutos que le quedan a una anomalía.
        ///
        /// El reloj de verdad lo lleva el servidor de Ankama y no está en ningún dato del cliente,
        /// así que éste es nuestro: baja de minuto en minuto hasta uno y vuelve a empezar, igual
        /// que se ve en las capturas. El desfase por subzona es para que no caduquen todas a la vez
        /// —en las capturas cada una llevaba su cuenta— y sale de la propia subzona para que sea
        /// estable entre arranques sin tener que guardarlo en ningún sitio.
        /// </summary>
        public static int MinutesLeft(int subAreaId)
        {
            if (Duration <= 0) return 0;
            // D1b-274 : avec la rotation, le vrai reste de l'anomalie ouverte (0 si elle est fermée).
            if (RotationAnomalies.Active)
            {
                var o = RotationAnomalies.OuverteDe(subAreaId, RotationAnomalies.Maintenant);
                return o == null ? 0 : Math.Max(1, (int)Math.Ceiling((o.Fin - RotationAnomalies.Maintenant).TotalMinutes));
            }
            long minutes = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
            int offset = Math.Abs(subAreaId) % Duration;
            return Duration - (int)((minutes + offset) % Duration);
        }
    }

    /// <summary>
    /// Les gardiens des anomalies (étape D1b-273) : où mène chaque anomalie, quel gardien y
    /// attend, et les Chronomorphes. Tout vient de <c>content/anomalies/gardiens.json</c>.
    ///
    /// Mesuré dans le client 3.6.10.11 : les 11 lieux sont les cartes nommées de la sous-zone 916
    /// « Anomalies temporelles » ; le gardien de chacun vient des succès « &lt;lieu&gt; : Vaincre
    /// &lt;gardien&gt; » ; l'anomalie 609 mène à l'atelier de Noximilien (capture). Le reste
    /// (lien des autres anomalies, grade, Chronomorphes, délai de retour) est supposé et réglable.
    /// </summary>
    public static class GardiensAnomalies
    {
        public const string Fichier = "anomalies/gardiens.json";

        /// <summary>Un lieu d'anomalie : on arrive à l'entrée, le gardien attend dans la salle.</summary>
        public sealed record Lieu(string Cle, string Nom, int Gardien, long Entree, long Salle);

        public sealed record Reglage(bool Actif, int GradeGardien, int RetourSecondes, bool Chronomorphes,
            IReadOnlyList<int> MonstresChronomorphes, int GradeChronomorphes,
            IReadOnlyDictionary<string, Lieu> Lieux, IReadOnlyDictionary<int, string> Anomalies)
        {
            /// <summary>
            /// Le gardien qui ne se bat pas seul (étape D1b-274b) : 0 = aucun. Réglage « champion_groupe »
            /// de gardiens.json, SUPPOSÉ (web) : le Champion de l'Aurore Pourpre (5662) vient avec 4 Chronomorphes.
            /// </summary>
            public int GardienEnGroupe { get; init; }

            /// <summary>Ceux qui accompagnent <see cref="GardienEnGroupe"/> dans sa salle (vide = seul, comme avant).</summary>
            public IReadOnlyList<int> Accompagnants { get; init; } = Array.Empty<int>();

            /// <summary>Le grade des accompagnants.</summary>
            public int GradeAccompagnants { get; init; }

            /// <summary>
            /// Étape D1b-275e : les autres gardiens qui ne se battent pas seuls (réglage « groupes_gardiens » de
            /// gardiens.json, une entrée par gardien). Julith (5663) : sa Barrière quadramentaire (11966) donne
            /// ses quatre éléments par trois lignes 2792 au masque « m » (un monstre allié) ; seule, elle ne les
            /// donne jamais. SUPPOSÉ (web) : 4 Chronomorphes avec elle.
            /// </summary>
            public IReadOnlyDictionary<int, (IReadOnlyList<int> Monstres, int Grade)> AutresGroupes { get; init; }
                = new Dictionary<int, (IReadOnlyList<int>, int)>();

            /// <summary>Ceux qui accompagnent ce gardien (vide = seul).</summary>
            public (IReadOnlyList<int> Monstres, int Grade) AccompagnantsDe(int gardien)
            {
                if (GardienEnGroupe != 0 && gardien == GardienEnGroupe && Accompagnants.Count > 0)
                    return (Accompagnants, GradeAccompagnants);
                return AutresGroupes.TryGetValue(gardien, out var g) ? g : (Array.Empty<int>(), 0);
            }
        }

        private static Reglage? _reglage;
        private static readonly object _verrou = new();

        public static Reglage Actuel
        {
            get { lock (_verrou) return _reglage ??= Lire(Paths.ContentFile(Fichier)); }
        }

        /// <summary>Pour les tests : un réglage lu ailleurs, ou null pour relire le fichier.</summary>
        internal static void Remplacer(Reglage? reglage) { lock (_verrou) _reglage = reglage; }

        private static Reglage Vide() => new(false, 0, 60, false, Array.Empty<int>(), 0,
            new Dictionary<string, Lieu>(), new Dictionary<int, string>());

        public static Reglage Lire(string chemin)
        {
            if (!File.Exists(chemin))
            {
                Console.WriteLine($"[Anomalies] {Path.GetFileName(chemin)} manquant : pas de gardien, l'anomalie mène à la carte d'arrivée.");
                return Vide();
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                var r = doc.RootElement;
                bool actif = !r.TryGetProperty("actif", out var a) || a.ValueKind != JsonValueKind.False;
                int grade = r.TryGetProperty("grade_gardien", out var g) ? g.GetInt32() : 0;
                int retour = r.TryGetProperty("retour_s", out var rs) ? rs.GetInt32() : 60;
                bool chrono = false;
                int gradeChrono = 0;
                var monstres = new List<int>();
                if (r.TryGetProperty("chronomorphes", out var c))
                {
                    chrono = !c.TryGetProperty("actif", out var ca) || ca.ValueKind != JsonValueKind.False;
                    if (c.TryGetProperty("grade", out var cg)) gradeChrono = cg.GetInt32();
                    if (c.TryGetProperty("monstres", out var cm)) foreach (var m in cm.EnumerateArray()) monstres.Add(m.GetInt32());
                }
                var lieux = new Dictionary<string, Lieu>(StringComparer.Ordinal);
                if (r.TryGetProperty("lieux", out var ls))
                {
                    foreach (var l in ls.EnumerateArray())
                    {
                        long entree = l.GetProperty("entree").GetInt64();
                        var lieu = new Lieu(l.GetProperty("cle").GetString() ?? "",
                            l.TryGetProperty("nom", out var n) ? n.GetString() ?? "" : "",
                            l.GetProperty("gardien").GetInt32(), entree,
                            l.TryGetProperty("salle", out var s) ? s.GetInt64() : entree);
                        if (lieu.Cle.Length > 0 && lieu.Gardien != 0 && lieu.Entree != 0) lieux[lieu.Cle] = lieu;
                    }
                }
                var anomalies = new Dictionary<int, string>();
                if (r.TryGetProperty("anomalies", out var an))
                {
                    foreach (var p in an.EnumerateObject())
                    {
                        string cle = p.Value.GetString() ?? "";
                        if (int.TryParse(p.Name, out int sz) && lieux.ContainsKey(cle)) anomalies[sz] = cle;
                    }
                }
                int gardienEnGroupe = 0, gradeAcc = 0;
                var accompagnants = new List<int>();
                if (r.TryGetProperty("champion_groupe", out var cgr)
                    && (!cgr.TryGetProperty("actif", out var cga) || cga.ValueKind != JsonValueKind.False))
                {
                    if (cgr.TryGetProperty("gardien", out var cgg)) gardienEnGroupe = cgg.GetInt32();
                    if (cgr.TryGetProperty("grade", out var cgd)) gradeAcc = cgd.GetInt32();
                    if (cgr.TryGetProperty("monstres", out var cgm)) foreach (var m in cgm.EnumerateArray()) accompagnants.Add(m.GetInt32());
                    if (gardienEnGroupe == 0 || accompagnants.Count == 0) { gardienEnGroupe = 0; accompagnants.Clear(); }
                }
                var autres = new Dictionary<int, (IReadOnlyList<int>, int)>();
                if (r.TryGetProperty("groupes_gardiens", out var gg) && gg.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in gg.EnumerateObject())
                    {
                        if (!int.TryParse(p.Name, out int gardien) || gardien == 0 || p.Value.ValueKind != JsonValueKind.Object) continue;
                        if (p.Value.TryGetProperty("actif", out var ga) && ga.ValueKind == JsonValueKind.False) continue;
                        var ms = new List<int>();
                        if (p.Value.TryGetProperty("monstres", out var gm)) foreach (var m in gm.EnumerateArray()) ms.Add(m.GetInt32());
                        int gdg = p.Value.TryGetProperty("grade", out var gd) ? gd.GetInt32() : 0;
                        if (ms.Count > 0) autres[gardien] = (ms, gdg);
                    }
                }
                return new Reglage(actif, grade, Math.Max(0, retour), chrono, monstres, gradeChrono, lieux, anomalies)
                {
                    GardienEnGroupe = gardienEnGroupe,
                    Accompagnants = accompagnants,
                    GradeAccompagnants = gradeAcc,
                    AutresGroupes = autres,
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Anomalies] Gardiens illisibles : {ex.Message}");
                return Vide();
            }
        }

        /// <summary>Le lieu où mène l'anomalie de cette sous-zone, ou null (alors : la carte d'arrivée mesurée).</summary>
        public static Lieu? LieuDe(int sousZoneAnomalie)
        {
            var r = Actuel;
            if (!r.Actif) return null;
            return r.Anomalies.TryGetValue(sousZoneAnomalie, out var cle) && r.Lieux.TryGetValue(cle, out var lieu) ? lieu : null;
        }

        /// <summary>Le lieu dont cette carte est l'entrée ou la salle, ou null.</summary>
        public static Lieu? LieuDeLaCarte(long carte)
        {
            var r = Actuel;
            if (!r.Actif) return null;
            foreach (var lieu in r.Lieux.Values)
                if (lieu.Entree == carte || lieu.Salle == carte) return lieu;
            return null;
        }

        /// <summary>
        /// Les groupes qui doivent se tenir dans les anomalies : le gardien dans la salle de son lieu, les
        /// Chronomorphes à l'entrée d'un lieu qui a une salle à part.
        /// </summary>
        public static List<(long Carte, List<(int Monstre, int Grade)> Membres, string Quoi)> GroupesVoulus(Reglage r)
        {
            var salida = new List<(long, List<(int, int)>, string)>();
            if (!r.Actif) return salida;
            foreach (var lieu in r.Lieux.Values)
            {
                var membres = new List<(int, int)> { (lieu.Gardien, r.GradeGardien) };
                string quoi = $"gardien {lieu.Gardien} ({lieu.Nom})";
                // Le premier membre reste le gardien : c'est lui que PoserCeQuiManque cherche sur la carte.
                var (avec, gradeAvec) = r.AccompagnantsDe(lieu.Gardien);
                if (avec.Count > 0)
                {
                    membres.AddRange(avec.Select(m => (m, gradeAvec)));
                    quoi += $" et ses {avec.Count} accompagnants";
                }
                salida.Add((lieu.Salle, membres, quoi));
                if (r.Chronomorphes && r.MonstresChronomorphes.Count > 0 && lieu.Salle != lieu.Entree)
                {
                    salida.Add((lieu.Entree, r.MonstresChronomorphes.Select(m => (m, r.GradeChronomorphes)).ToList(),
                        $"Chronomorphes ({lieu.Nom})"));
                }
            }
            return salida;
        }

        /// <summary>
        /// Pose ce qui manque : un groupe voulu dont le premier monstre n'est dans aucun groupe de sa carte.
        /// Rend le nombre de groupes posés. <paramref name="present"/> et <paramref name="poser"/> sont ceux du
        /// serveur (MobSpawnManager) ; les tests en donnent d'autres.
        /// </summary>
        public static int PoserCeQuiManque(Reglage r, Func<long, int, bool> present,
            Func<long, List<(int Monstre, int Grade)>, bool> poser, Action<string>? dire = null)
        {
            int poses = 0;
            foreach (var (carte, membres, quoi) in GroupesVoulus(r))
            {
                if (present(carte, membres[0].Monstre)) continue;
                if (poser(carte, membres))
                {
                    poses++;
                    dire?.Invoke($"[Anomalies] Posé : {quoi} sur la carte {carte}.");
                }
                else dire?.Invoke($"[Anomalies] Impossible de poser {quoi} sur la carte {carte}.");
            }
            return poses;
        }

        internal static bool PresentSurLaCarte(long carte, int monstre)
            => MobSpawnManager.GetMobsForMap(carte).Any(g => g.Members.Any(m => m.Monster?.Id == monstre));

        internal static bool PoserSurLaCarte(long carte, List<(int Monstre, int Grade)> membres)
            => MobSpawnManager.SpawnComposed(carte, membres) != null;

        /// <summary>Au démarrage, après les groupes du monde : pose les gardiens et les Chronomorphes, puis écoute les fins de combat.</summary>
        internal static void Demarrer()
        {
            ChampionAurore.Brancher();
            var r = Actuel;
            if (!r.Actif)
            {
                Console.WriteLine("[Anomalies] Gardiens coupés (gardiens.json : actif = false).");
                return;
            }
            int poses = PoserCeQuiManque(r, PresentSurLaCarte, PoserSurLaCarte, Program.LogDebug);
            Console.WriteLine($"[Anomalies] {r.Lieux.Count} lieux, {poses} groupe(s) posé(s) (gardiens et Chronomorphes), " +
                              $"{r.Anomalies.Count} anomalies reliées à un lieu.");
            Handlers.FightEvents.Acaba += (fight, _) => ApresUnCombat(fight.RoleplayMapId);
        }

        private static void ApresUnCombat(long carte)
        {
            if (LieuDeLaCarte(carte) == null) return;
            int delai = Actuel.RetourSecondes;
            _ = Task.Run(async () =>
            {
                try
                {
                    // Le groupe battu disparaît à la fin du combat : on regarde après le délai.
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, delai)));
                    int poses = PoserCeQuiManque(Actuel, PresentSurLaCarte, PoserSurLaCarte, Console.WriteLine);
                    if (poses == 0) return;
                    var lieu = LieuDeLaCarte(carte);
                    if (lieu == null) return;
                    foreach (long c in new[] { lieu.Entree, lieu.Salle }.Distinct())
                    {
                        foreach (var g in MobSpawnManager.GetMobsForMap(c))
                        {
                            await Network.SessionRegistry.BroadcastToMapAsync(c,
                                Network.ConnectionProtocol.Push(Astresang.Protocol.Op.Jsn,
                                    Network.Pb.New().Msg(1, Network.ConnectionProtocol.MobGroupActor(g)).Build()));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Anomalies] Retour du gardien sur la carte {carte} : {ex.Message}");
                }
            });
        }
    }

    /// <summary>
    /// La rotation des anomalies par calendrier (étape D1b-274), au lieu des 16 toujours ouvertes.
    ///
    /// Mesuré : une anomalie vit 120 minutes (f4.f3 du hjj, 27 entrées) et chacune a son propre compte à rebours ;
    /// environ six sont ouvertes en même temps. Supposé, réglable : le temps est coupé en tranches de
    /// durée ÷ simultanées (120 ÷ 6 = 20 min) ; à chaque tranche s'ouvre l'anomalie suivante d'un ordre fixe (les 16
    /// mêlées une fois pour toutes, le même à chaque démarrage), et elle dure la durée entière : il y en a donc
    /// toujours « simultanées » d'ouvertes, chacune avec son reste, et la liste change à chaque fin de tranche.
    /// Après sa fermeture, le bonus de la sous-zone dure encore <c>anomalies.residuel_minutes</c> (60, le guide).
    /// Tout se calcule de l'heure : rien à garder en base, le même état après un redémarrage.
    /// </summary>
    public static class RotationAnomalies
    {
        /// <summary>Une anomalie ouverte (ou résiduelle) : de quand à quand.</summary>
        public sealed record Ouverture(Anomalies.Anomaly Anomalie, DateTimeOffset Debut, DateTimeOffset Fin);

        /// <summary>La rotation est-elle en marche (sinon : les 16 ouvertes, comme avant D1b-274) ?</summary>
        public static bool Active => Lire(() => ReglagesServeur.Booleen(ReglagesAnomalies.Rotation), true);

        public static int Simultanees => (int)Lire(() => ReglagesServeur.Entier(ReglagesAnomalies.Simultanees), 6);
        public static int ResiduelMinutes => (int)Lire(() => ReglagesServeur.Entier(ReglagesAnomalies.Residuel), 60);
        public static long DecalageMinutes => Lire(() => ReglagesServeur.Entier(ReglagesAnomalies.Decalage), 0L);

        /// <summary>L'heure des anomalies : celle du serveur, avancée de <c>anomalies.decalage_minutes</c> (essais).</summary>
        public static DateTimeOffset Maintenant => DateTimeOffset.UtcNow.AddMinutes(DecalageMinutes);

        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); } catch (Exception) { return defaut; }
        }

        /// <summary>L'ordre fixe des anomalies : mêlées par un brassage stable de leur sous-zone.</summary>
        public static List<Anomalies.Anomaly> Ordre(IReadOnlyList<Anomalies.Anomaly> toutes)
            => toutes.OrderBy(a => unchecked((uint)a.SubAreaId * 2654435761u)).ThenBy(a => a.SubAreaId).ToList();

        /// <summary>
        /// Les anomalies ouvertes à l'instant <paramref name="t"/> (pur : les tests donnent tout).
        /// <paramref name="residuel"/> &gt; 0 : celles fermées depuis moins de ce nombre de minutes, à la place.
        /// </summary>
        public static List<Ouverture> Calculer(IReadOnlyList<Anomalies.Anomaly> toutes, DateTimeOffset t, int dureeMinutes,
                                               int simultanees, int residuel = 0)
        {
            var salida = new List<Ouverture>();
            var ordre = Ordre(toutes);
            int n = ordre.Count;
            if (n == 0 || dureeMinutes <= 0) return salida;
            simultanees = Math.Clamp(simultanees, 1, n);
            long tranche = Math.Max(60L, dureeMinutes * 60L / simultanees);
            long secondes = t.ToUnixTimeSeconds();
            long k = FloorDiv(secondes, tranche);
            // Les tranches qui comptent : ouvertes (k-simultanees+1 .. k) ou résiduelles (celles d'avant).
            int combien = residuel > 0 ? simultanees + (int)Math.Ceiling(residuel * 60.0 / tranche) + 1 : simultanees;
            for (int j = 0; j < combien; j++)
            {
                long s = k - j;
                var debut = DateTimeOffset.FromUnixTimeSeconds(s * tranche);
                var fin = debut.AddMinutes(dureeMinutes);
                bool ouverte = t >= debut && t < fin;
                bool resid = residuel > 0 && t >= fin && t < fin.AddMinutes(residuel);
                if (residuel > 0 ? !resid : !ouverte) continue;
                var a = ordre[(int)(((s % n) + n) % n)];
                if (salida.Any(o => o.Anomalie.SubAreaId == a.SubAreaId)) continue;
                salida.Add(new Ouverture(a, debut, fin));
            }
            return salida.OrderBy(o => o.Fin).ToList();
        }

        private static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        /// <summary>Les anomalies ouvertes maintenant (toutes, si la rotation est coupée).</summary>
        public static List<Ouverture> Ouvertes(DateTimeOffset t)
        {
            if (!Active)
                return Anomalies.All.Select(a => new Ouverture(a, t, t.AddMinutes(Anomalies.MinutesLeft(a.SubAreaId)))).ToList();
            return Calculer(Anomalies.All, t, Anomalies.Duration, Simultanees);
        }

        /// <summary>Celles fermées depuis moins de <c>anomalies.residuel_minutes</c> : le bonus de leur sous-zone dure encore.</summary>
        public static List<Ouverture> Residuelles(DateTimeOffset t)
            => Active && ResiduelMinutes > 0
                ? Calculer(Anomalies.All, t, Anomalies.Duration, Simultanees, ResiduelMinutes)
                : new List<Ouverture>();

        public static Ouverture? OuverteDe(int sousZone, DateTimeOffset t)
            => Calculer(Anomalies.All, t, Anomalies.Duration, Simultanees).FirstOrDefault(o => o.Anomalie.SubAreaId == sousZone);

        public static bool EstOuverte(int sousZone) => !Active ? Anomalies.TryGet(sousZone, out _) : OuverteDe(sousZone, Maintenant) != null;

        /// <summary>Le bonus vaut-il dans cette sous-zone (anomalie ouverte, ou fermée depuis moins du résiduel) ?</summary>
        public static bool BonusDans(int sousZone)
        {
            if (sousZone <= 0 || !Anomalies.TryGet(sousZone, out _)) return false;
            if (EstOuverte(sousZone)) return true;
            return Residuelles(Maintenant).Any(o => o.Anomalie.SubAreaId == sousZone);
        }

        // ─── Le message du bonus (lzi, AnomalySubareaInformationEvent) ─────────────────────────────

        /// <summary>
        /// <c>lzi</c> (D1b-271, REA : ehl.xww → MapInfoUI.OnAnomalyState) : f1 la sous-zone, f2 ouverte oui/non,
        /// f3 un entier long — ici la fin de l'anomalie en millisecondes Unix (supposé : la REA dit « date »).
        /// </summary>
        public const string OpInformation = "lzi";

        public static byte[] Information(int sousZone, bool ouverte, DateTimeOffset fin)
            => Network.Pb.New().Var(1, sousZone).Var(2, ouverte ? 1 : 0).Var(3, fin.ToUnixTimeMilliseconds()).Build();

        // ─── La surveillance : un tour toutes les 30 s ──────────────────────────────────────────

        private static HashSet<int>? _vues;
        private static readonly SemaphoreSlim _tour = new(1, 1);
        private static Timer? _minuterie;

        /// <summary>Les anomalies vues ouvertes au dernier tour (pour les tests et la commande).</summary>
        public static IReadOnlyCollection<int> Vues => (IReadOnlyCollection<int>?)_vues ?? Array.Empty<int>();

        internal static void Demarrer()
        {
            Anomalies.Initialize();
            if (Anomalies.Count == 0) return;
            Ajouts.Commun.Accroches.EntreeDansLeMonde += s => _ = Task.Run(() => EnvoyerAAsync(s));
            ButinsAnomalies.Brancher();
            RegistreTaux.Actuel.Inscrire(new SourceTaux(ButinsAnomalies.SourceBonus, CoucheTaux.Monstre,
                ButinsAnomalies.Bonus));
            _ = SurveillerAsync();
            _minuterie = new Timer(_ => _ = SurveillerAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            var o = Ouvertes(Maintenant);
            Console.WriteLine($"[Anomalies] Rotation {(Active ? "en marche" : "coupée (les 16 ouvertes)")} : {o.Count} ouverte(s) : " +
                              string.Join(", ", o.Select(x => $"{x.Anomalie.SubAreaId} jusqu'à {x.Fin.ToLocalTime():HH:mm}")) + ".");
        }

        /// <summary>
        /// Un tour : compare les ouvertes à celles du tour d'avant ; à chaque changement, l'écrit au journal et envoie
        /// <c>lzi</c> à tous les joueurs du monde. Rend les (ouvertes, fermées) du tour.
        /// </summary>
        public static async Task<(List<Ouverture> Ouvertes, List<int> Fermees)> SurveillerAsync()
        {
            if (!await _tour.WaitAsync(0)) return (new(), new());
            try
            {
                var t = Maintenant;
                var ouvertes = Ouvertes(t);
                var maintenant = ouvertes.Select(o => o.Anomalie.SubAreaId).ToHashSet();
                var avant = _vues;
                _vues = maintenant;
                if (avant == null) return (ouvertes, new());   // premier tour : on note seulement
                var nouvelles = ouvertes.Where(o => !avant.Contains(o.Anomalie.SubAreaId)).ToList();
                var fermees = avant.Where(s => !maintenant.Contains(s)).ToList();
                if (nouvelles.Count == 0 && fermees.Count == 0) return (ouvertes, fermees);

                foreach (var o in nouvelles)
                    Console.WriteLine($"[Anomalies] Ouverte : « {o.Anomalie.Name} » (sous-zone {o.Anomalie.SubAreaId}) jusqu'à " +
                                      $"{o.Fin.ToLocalTime():dd/MM HH:mm} (heure des anomalies {t.ToLocalTime():dd/MM HH:mm}).");
                foreach (int s in fermees)
                    Console.WriteLine($"[Anomalies] Fermée : sous-zone {s} (heure des anomalies {t.ToLocalTime():dd/MM HH:mm}).");

                var paquets = nouvelles.Select(o => Network.ConnectionProtocol.Push(OpInformation, Information(o.Anomalie.SubAreaId, true, o.Fin)))
                    .Concat(fermees.Select(s => Network.ConnectionProtocol.Push(OpInformation, Information(s, false, t))))
                    .ToList();
                int joueurs = 0;
                foreach (var session in Network.SessionRegistry.InWorld())
                {
                    try
                    {
                        foreach (var p in paquets) await session.SendAsync(p);
                        joueurs++;
                    }
                    catch (Exception ex) { Program.LogDebug($"[Anomalies] lzi pas envoyé à {session.Id} : {ex.Message}"); }
                }
                Console.WriteLine($"[Anomalies] Rotation : {nouvelles.Count} ouverte(s), {fermees.Count} fermée(s) ; " +
                                  $"{paquets.Count} message(s) lzi envoyé(s) à {joueurs} joueur(s).");
                return (ouvertes, fermees);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Anomalies] Tour de rotation : {ex.Message}");
                return (new(), new());
            }
            finally { _tour.Release(); }
        }

        /// <summary>À l'entrée dans le monde : un <c>lzi</c> par anomalie ouverte.</summary>
        internal static async Task EnvoyerAAsync(Network.GameSession session)
        {
            try
            {
                var ouvertes = Ouvertes(Maintenant);
                foreach (var o in ouvertes)
                    await session.SendAsync(Network.ConnectionProtocol.Push(OpInformation, Information(o.Anomalie.SubAreaId, true, o.Fin)));
                Program.LogDebug($"[Anomalies] {ouvertes.Count} message(s) lzi à l'entrée de {session.State.CharacterId}.");
            }
            catch (Exception ex) { Program.LogDebug($"[Anomalies] lzi à l'entrée : {ex.Message}"); }
        }
    }

    /// <summary>
    /// Les butins des anomalies (étape D1b-274), d'après les tables du client 3.6.10.11 : les conditions
    /// <c>Az</c>, <c>HA</c> et <c>HS</c> des lignes de butin, et le bonus d'XP et de butin des sous-zones en anomalie.
    ///
    /// Mesuré dans le client : 5 045 monstres portent le Fragment d'anomalie (26870) en butin global, 1 à 20 %, sous
    /// <c>(HA=50|HS=3383)&amp;Az=1&amp;Pm!28049666</c> ; les 11 gardiens portent les Boucles temporelle (21012) et
    /// intemporelle (21013) et la Relique de Bébémoth (20961) sous <c>HA</c>/<c>HS</c>. Les altérations 50, 51, 52 sont les
    /// Élixirs uchroniques mineur, amélioré, majeur (catégorie « Anomalies Temporelles ») et les états 3383, 3384, 3385
    /// les mêmes élixirs. Lu ainsi :
    /// <list type="bullet">
    /// <item><c>Az=1</c> : le combat se joue sous l'effet d'une anomalie : dans une sous-zone dont l'anomalie est ouverte,
    /// ou dans les lieux des anomalies (sous-zone 916).</item>
    /// <item><c>HA=n</c> / <c>HS=s</c> : le personnage a bu cet élixir-là (palier 1, 2 ou 3).</item>
    /// </list>
    /// Le palier d'élixir se tient ici en attendant les altérations (lot des altérations) : <see cref="DefinirElixir"/>.
    /// </summary>
    public static class ButinsAnomalies
    {
        public const int SousZoneDesLieux = 916;
        public const int Fragment = 26870;
        public const string SourceBonus = "anomalie";

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, int> _elixirs = new();
        private static int _branche;

        /// <summary>Le palier d'élixir uchronique bu par ce personnage : 0 aucun, 1 mineur, 2 amélioré, 3 majeur.</summary>
        public static int PalierElixir(long personnage) => _elixirs.TryGetValue(personnage, out int p) ? p : 0;

        /// <summary>Pose (ou retire, 0) l'élixir d'un personnage : la commande <c>.anomalie elixir</c>, puis les altérations.</summary>
        public static void DefinirElixir(long personnage, int palier)
        {
            if (palier <= 0) _elixirs.TryRemove(personnage, out _);
            else _elixirs[personnage] = Math.Min(3, palier);
        }

        internal static void Brancher()
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            ConditionsDuButin.AjouterReponses(Repondre);
        }

        /// <summary>Les conditions des anomalies, pour le personnage qui tire le butin (celui de la session).</summary>
        public static Astresang.World.Content.Answer Repondre(Astresang.World.Content.Condition c, IFaitsDuButin f)
            => Repondre(c, f, Network.SessionContext.State.CharacterId, RotationAnomalies.EstOuverte);

        /// <summary>Le même, sans session (les tests donnent le personnage et l'état des anomalies).</summary>
        public static Astresang.World.Content.Answer Repondre(Astresang.World.Content.Condition c, IFaitsDuButin f,
            long personnage, Func<int, bool> ouverte)
        {
            if (c.Args.Count == 0 || !int.TryParse(c.Args[0], out int v)) return Astresang.World.Content.Answer.Unknown;
            switch (c.Code)
            {
                case "Az":
                    {
                        int sz = f.SousZone;
                        bool sous = sz == SousZoneDesLieux || (sz > 0 && ouverte(sz));
                        return Astresang.World.Content.Criterion.Compare(c.Operator, sous ? 1 : 0, v);
                    }
                case "HA" when v is >= 50 and <= 52:
                    return Oui(PalierElixir(personnage) == v - 49, c.Operator);
                case "HS" when v is >= 3383 and <= 3385:
                    return Oui(PalierElixir(personnage) == v - 3382, c.Operator);
                default:
                    return Astresang.World.Content.Answer.Unknown;
            }
        }

        private static Astresang.World.Content.Answer Oui(bool oui, char op) => op switch
        {
            '=' => oui ? Astresang.World.Content.Answer.True : Astresang.World.Content.Answer.False,
            '!' => oui ? Astresang.World.Content.Answer.False : Astresang.World.Content.Answer.True,
            _ => Astresang.World.Content.Answer.Unknown,
        };

        /// <summary>
        /// Le bonus de la sous-zone en anomalie (couche « monstre », en %) : XP et butin, pendant l'anomalie et le
        /// résiduel. 120 % d'après le guide public (réglable : <c>anomalies.bonus_pourcent</c>).
        /// </summary>
        public static decimal Bonus(GainTaux gain, ContexteTaux c)
        {
            if (gain is not (GainTaux.Xp or GainTaux.Butin) || c.EnAreneDAmes || c.Carte == 0) return 0m;
            long pourcent;
            try { pourcent = c.LesReglages.Entier(ReglagesAnomalies.Bonus); } catch (Exception) { return 0m; }
            if (pourcent <= 0) return 0m;
            return RotationAnomalies.BonusDans(DatabaseManager.SubAreaOfMap(c.Carte)) ? pourcent : 0m;
        }
    }

    /// <summary>Les réglages des anomalies (étape D1b-274).</summary>
    internal sealed class ReglagesAnomalies : IDeclareReglages
    {
        internal const string Module = "Anomalies";
        internal const string Rotation = "anomalies.rotation";
        internal const string Simultanees = "anomalies.simultanees";
        internal const string Residuel = "anomalies.residuel_minutes";
        internal const string Decalage = "anomalies.decalage_minutes";
        internal const string Bonus = "anomalies.bonus_pourcent";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Rotation, Module,
                "Les anomalies tournent par calendrier (éteint : les 16 toujours ouvertes, comme avant).", true);
            yield return Reglage.Nombre(Simultanees, Module,
                "Combien d'anomalies sont ouvertes en même temps (une nouvelle toutes les « durée ÷ ce nombre » minutes).", 6, 1, 16);
            yield return Reglage.Nombre(Residuel, Module,
                "Minutes pendant lesquelles le bonus de la sous-zone dure après la fermeture de son anomalie.", 60, 0, 600);
            yield return Reglage.Nombre(Decalage, Module,
                "Essais : avance (ou recule) l'heure des anomalies de ce nombre de minutes (.anomalie avancer).", 0, -1_000_000, 1_000_000);
            yield return Reglage.Nombre(Bonus, Module,
                "Bonus d'XP et de butin, en %, des monstres d'une sous-zone en anomalie (couche « monstre »).", 120, 0, 1000);
        }
    }

    /// <summary>Le module de la rotation des anomalies (étape D1b-274), après la liste des anomalies.</summary>
    internal sealed class ModuleRotationAnomalies : Reglages.Demarrage.IFournitModules
    {
        public IEnumerable<Reglages.Demarrage.ModuleDemarrage> Modules()
        {
            yield return new Reglages.Demarrage.ModuleDemarrage("RotationAnomalies",
                "la rotation des anomalies, le message lzi, le bonus et les butins d'anomalie", RotationAnomalies.Demarrer)
            { Apres = new[] { "Anomalies" } };
        }
    }

    /// <summary>
    /// <c>.anomalie [avancer &lt;minutes&gt;|auto|toutes|elixir &lt;0-3&gt;]</c> (étape D1b-274) : sans rien, les anomalies ouvertes et
    /// leur reste ; « avancer » décale l'heure des anomalies (essais) et fait tout de suite un tour de rotation ; « auto »
    /// la remet à l'heure (et remet la rotation) ; « toutes » ouvre les 16 (rotation coupée) ; « elixir » pose le palier d'élixir uchronique du personnage (en attendant les altérations).
    /// </summary>
    internal sealed class CommandeAnomalie : Ajouts.Commun.IDeclareCommandes
    {
        public IEnumerable<Ajouts.Commun.CommandeDeclaree> Commandes()
        {
            yield return new(new Handlers.CommandeCatalogue(".anomalie", ".anomalie", [".anomalies"], Handlers.CommandHandler.CategorieServeur,
                ".anomalie [avancer <minutes>|auto|toutes|elixir <0-3>]",
                "Anomalies ouvertes et leur reste ; avancer l'heure des anomalies (essais), la remettre, ou poser un élixir uchronique.",
                false, ""), "evenements.gerer", TraiterAsync);
        }

        internal static async Task TraiterAsync(Ajouts.Commun.ContexteCommande c)
        {
            var mots = c.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string geste = mots.Length > 0 ? mots[0].ToLowerInvariant() : "";
            string qui = $"compte {c.Compte}";
            if (geste == "avancer" && mots.Length == 2 && long.TryParse(mots[1], out long minutes))
            {
                var r = ReglagesServeur.Actuel.Changer(ReglagesAnomalies.Decalage,
                    (RotationAnomalies.DecalageMinutes + minutes).ToString(System.Globalization.CultureInfo.InvariantCulture), qui, $".anomalie avancer {minutes}");
                if (!r.Ok) { await c.Repondre(r.Erreur); return; }
                await RotationAnomalies.SurveillerAsync();
            }
            else if (geste == "auto")
            {
                // Remet l'heure et la rotation (après « toutes »).
                var r = ReglagesServeur.Actuel.Changer(ReglagesAnomalies.Decalage, "0", qui, ".anomalie auto");
                if (r.Ok) r = ReglagesServeur.Actuel.Changer(ReglagesAnomalies.Rotation, "true", qui, ".anomalie auto");
                if (!r.Ok) { await c.Repondre(r.Erreur); return; }
                await RotationAnomalies.SurveillerAsync();
            }
            else if (geste == "toutes")
            {
                // Les 16 ouvertes (rotation coupée), jusqu'à « .anomalie auto ».
                var r = ReglagesServeur.Actuel.Changer(ReglagesAnomalies.Rotation, "false", qui, ".anomalie toutes");
                if (!r.Ok) { await c.Repondre(r.Erreur); return; }
                await RotationAnomalies.SurveillerAsync();
            }
            else if (geste == "elixir" && mots.Length == 2 && int.TryParse(mots[1], out int palier) && palier is >= 0 and <= 3)
            {
                ButinsAnomalies.DefinirElixir(c.Personnage, palier);
                Console.WriteLine($"[Anomalies] Élixir uchronique du personnage {c.Personnage} : palier {palier}.");
                await c.Repondre($"Élixir uchronique : palier {palier} (0 aucun, 1 mineur, 2 amélioré, 3 majeur).");
                return;
            }
            else if (geste.Length > 0)
            {
                await c.Repondre(".anomalie [avancer <minutes>|auto|toutes|elixir <0-3>]");
                return;
            }
            var t = RotationAnomalies.Maintenant;
            var ouvertes = RotationAnomalies.Ouvertes(t);
            await c.Repondre($"Anomalies ({(RotationAnomalies.Active ? "rotation" : "toutes ouvertes")}, heure {t.ToLocalTime():dd/MM HH:mm}, " +
                             $"décalage {RotationAnomalies.DecalageMinutes} min) : " +
                             string.Join(", ", ouvertes.Select(o => $"{o.Anomalie.Name} ({o.Anomalie.SubAreaId}) {Math.Ceiling((o.Fin - t).TotalMinutes)} min")));
        }
    }

    /// <summary>Le module des gardiens d'anomalie (étape D1b-273), après les groupes du monde et la liste des anomalies.</summary>
    internal sealed class ModuleGardiensAnomalies : Reglages.Demarrage.IFournitModules
    {
        public IEnumerable<Reglages.Demarrage.ModuleDemarrage> Modules()
        {
            yield return new Reglages.Demarrage.ModuleDemarrage("GardiensAnomalies",
                "les gardiens des anomalies et leurs Chronomorphes (sous-zone 916)", GardiensAnomalies.Demarrer)
            { Apres = new[] { "MobSpawn", "Anomalies" } };
        }
    }
}
