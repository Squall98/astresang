using Astresang.Launcher;
using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using System.Linq;

namespace Astresang.Server.Managers
{
    public static class MobSpawnManager
    {
        /// <summary>
        /// Los mapas donde NO se pone un monstruo, por mucho que la tabla los tenga.
        ///
        /// Se ven jugando: pios dentro de una casa, dentro de un banco, dentro de una tienda y
        /// plantados encima del zaap del pueblo. Medido sobre los 38.744 grupos colocados: 9.331
        /// —el 24,1 %— están en un mapa bajo techo.
        ///
        /// La regla son dos listas y una excepción, y la excepción es la importante:
        ///
        ///   BAJO TECHO      MapPositions.Outdoor = 0, que son 4.165 mapas
        ///   CON ZAAP        los 62 del catálogo de puntos de viaje; 53 tenían monstruos encima
        ///   SALVO MAZMORRA  753 de las 763 salas de mazmorra están marcadas «bajo techo»
        ///
        /// Sin esa excepción, prohibir el interior VACIARÍA LAS MAZMORRAS ENTERAS: son 2.290
        /// grupos, y una mazmorra sin bichos no es una mazmorra. Con ella, se retiran 7.214 grupos
        /// (el 18,6 %) repartidos por 2.393 mapas, y las 763 salas se quedan como están.
        ///
        /// Se filtra AL CARGAR y no borrando filas de la base a propósito: world.db se regenera y
        /// se distribuye comprimida, así que un borrado se perdería en la próxima regeneración y
        /// habría que acordarse de repetirlo. Esto no hay que acordarse de nada.
        /// </summary>
        /// <summary>Los mapas vetados, guardados para que el repoblador también los respete.</summary>
        private static HashSet<long> _vetados = new HashSet<long>();

        /// <summary>
        /// Étape D1b-236 : les salles annexes des donjons (variantes, « bis », seconde série : 22 cartes de 11
        /// donjons, datos\salles_annexes.json) sont des cartes « intérieures » hors du parcours linéaire
        /// (DungeonRooms) : elles perdaient leurs groupes au veto des maisons et boutiques. Pas toutes les
        /// salles du client : les couloirs « sans combat » des parcours à mécanique restent sans monstres.
        /// </summary>
        internal static void SallesDuClient(HashSet<long> salas)
        {
            try
            {
                string ruta = Paths.Resolve("salles_annexes.json");
                if (!File.Exists(ruta)) return;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ruta));
                if (!doc.RootElement.TryGetProperty("salles", out var liste)) return;
                foreach (var salle in liste.EnumerateArray())
                    if (salle.TryGetProperty("carte", out var c) && c.TryGetInt64(out long carte)) salas.Add(carte);
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Apparition des monstres] Salles annexes illisibles : {ex.Message}");
            }
        }

        private static HashSet<long> MapasSinMonstruos(Microsoft.Data.Sqlite.SqliteConnection connection)
        {
            var vetados = new HashSet<long>();
            var salas = new HashSet<long>();

            void Recoger(string sql, HashSet<long> donde)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) donde.Add(reader.GetInt64(0));
            }

            try
            {
                Recoger("SELECT MapId FROM DungeonRooms;", salas);
                Recoger("SELECT MapId FROM MapPositions WHERE Outdoor = 0;", vetados);
                SallesDuClient(salas);
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Apparition des monstres] Impossible de lire où les monstres sont interdits : {ex.Message}");
                return new HashSet<long>();
            }

            // Étape D1b-261b (DV.194) : une sous-zone sans aucune carte extérieure garde ses groupes sur ses
            // cartes intérieures (Porcos souterrains, Chalœil, salles d'expédition). Avant les zaaps : un zaap
            // reste toujours interdit.
            if (Reglages.ReglagesServeur.Booleen(InterieursPeuples.Cle))
            {
                try
                {
                    var cartes = new List<InterieursPeuples.Carte>();
                    using (var cmd = connection.CreateCommand())
                    {
                        cmd.CommandText = "SELECT MapId, SubAreaId, Outdoor FROM MapPositions;";
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                            cartes.Add(new InterieursPeuples.Carte(reader.GetInt64(0),
                                reader.IsDBNull(1) ? null : reader.GetInt32(1),
                                !reader.IsDBNull(2) && reader.GetInt32(2) == 1));
                    }
                    var avecGroupes = new HashSet<long>();
                    Recoger("SELECT DISTINCT MapId FROM MapMobs;", avecGroupes);
                    var rouvertes = InterieursPeuples.ARouvrir(cartes, avecGroupes);
                    rouvertes.IntersectWith(vetados);
                    rouvertes.ExceptWith(salas);   // les salles de donjon le sont déjà
                    vetados.ExceptWith(rouvertes);
                    Console.WriteLine($"[Apparition des monstres] {rouvertes.Count} cartes intérieures gardent leurs " +
                                      "monstres : leur sous-zone n'a aucune carte extérieure.");
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Apparition des monstres] Sous-zones sans extérieur illisibles : {ex.Message}");
                }
            }

            // Los zaaps salen del catálogo de puntos de viaje. Se lee aquí el fichero en vez de
            // preguntarle a Interactives porque ése se inicializa DESPUÉS que el spawner, y
            // preguntárselo ahora devolvería una lista vacía sin dar ningún error.
            try
            {
                string ruta = Paths.WaypointsJson;
                if (File.Exists(ruta))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ruta));
                    foreach (var entrada in doc.RootElement.EnumerateArray())
                    {
                        if (entrada.TryGetProperty("mapId", out var m) && m.TryGetInt64(out long mapa))
                        {
                            vetados.Add(mapa);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Apparition des monstres] Impossible de lire les zaaps : {ex.Message}");
            }

            // Y la mazmorra manda sobre todo lo demás.
            vetados.ExceptWith(salas);
            return vetados;
        }

        public class MonsterGrade
        {
            public int Level { get; set; }
        }

        public class MonsterData
        {
            public int Id { get; set; }
            public int NameId { get; set; }
            public string Look { get; set; }
            public List<MonsterGrade> Grades { get; set; } = new List<MonsterGrade>();
        }

        public class MobMember
        {
            public MonsterData Monster { get; set; }
            public int GradeIndex { get; set; }

            /// <summary>Cuántos grados se reparten a los grupos generados: del 1 al 5, ni uno más.</summary>
            public const int MaxGradesPerMonster = 5;

            /// <summary>
            /// Y hasta el sexto para un grupo escrito o compuesto a mano, si el monstruo lo tiene.
            /// </summary>
            /// <remarks>
            /// Medido: el Puch Ingball de nivel 200 del kanojedo viaja como <c>f2=200 f4=6</c> en
            /// dos capturas y el cliente lo dibuja y lo deja mirar. El tope de cinco se midió en
            /// grupos silvestres, que nunca pasaban de ahí; no es que el sexto no exista, es que
            /// no se había visto.
            /// </remarks>
            public const int MaxWrittenGrades = 6;
            public int Level { get; set; }
        }

        public class MobGroup
        {
            public long MobId { get; set; }
            public int CellId { get; set; }

            /// <summary>Hacia dónde mira, de 1 a 7. Los generados miran al sureste.</summary>
            public int Orientation { get; set; } = 1;

            public List<MobMember> Members { get; set; } = new List<MobMember>();

            /// <summary>
            /// A dungeon room's group: its eight in a fixed order, of which a fight takes the first
            /// clamp(fighters, 4, 8) -- see <see cref="MembersFor"/>. Drawn with its alternatives.
            /// </summary>
            public bool Modular { get; set; }

            /// <summary>
            /// Cuándo salió el grupo (UTC): de ahí salen sus estrellas, +2 % por hora sin que nadie
            /// lo venza (étape D1b-35, <see cref="Astresang.Etoiles.EtoilesGroupes"/>). Un grupo
            /// repuesto es un objeto nuevo, así que la reaparición lo deja a cero sola.
            /// </summary>
            public DateTime NeLe { get; set; } = DateTime.UtcNow;
        }

        private static volatile Dictionary<int, MonsterData> _monsters = new Dictionary<int, MonsterData>();
        private static readonly object _monsterLoadLock = new();
        private static Dictionary<long, List<MobGroup>> _mapMobs = new Dictionary<long, List<MobGroup>>();

        /// <summary>
        /// El candado de los grupos por mapa.
        ///
        /// <see cref="_mapMobs"/> es un Dictionary pelado y se toca desde el hilo de cada jugador:
        /// dos entrando a la vez a mapas sin grupos escritos hacían los dos un <c>_mapMobs[id] =</c>
        /// sobre la misma tabla, que es como se rompe un Dictionary de verdad —bucle infinito
        /// dentro del propio .NET, no una excepción—. Con un jugador no se notaba nunca.
        ///
        /// Esto NO es la fase de monstruos compartidos: sigue faltando marcar un grupo como
        /// ocupado cuando ya está en un combate. Es sólo que el reparto de ids toca este mismo
        /// diccionario y dejarlo sin candado sería empeorarlo.
        /// </summary>
        private static readonly object _candado = new object();

        /// <summary>
        /// Whether this is one of the maps where no monster may be planted.
        /// </summary>
        /// <remarks>
        /// Indoors, and on top of a zaap. 3,472 maps, and 7,214 groups from the database are
        /// dropped for them at boot. Public because the answer is worth being able to ask: the bug
        /// this exposes was that two different places had to agree about it and only one did.
        /// </remarks>
        public static bool IsVetoed(long mapId) => _vetados.Contains(mapId);

        /// <summary>How many maps are vetoed. Zero before the world is loaded.</summary>
        public static int VetoedCount => _vetados.Count;

        /// <summary>
        /// Le plafond de taille des groupes par carte (étape D1b-182, DV.164) : seulement les cartes des
        /// sous-zones plafonnées. Vide = aucun plafond, l'ancien comportement.
        /// </summary>
        private static volatile Dictionary<long, int> _plafonds = new Dictionary<long, int>();

        /// <summary>La taille maximale d'un groupe sur cette carte ; 0 = aucun plafond.</summary>
        internal static int PlafondDe(long mapId) => _plafonds.TryGetValue(mapId, out var t) ? t : 0;

        /// <summary>Pour les tests : les monstres connus qui ont au moins un grade.</summary>
        internal static IEnumerable<int> IdsDeMonstres() => _monsters.Where(m => m.Value.Grades.Count > 0).Select(m => m.Key).OrderBy(i => i);

        /// <summary>Lit le fichier de plafonds puis cherche les cartes de chaque sous-zone plafonnée.</summary>
        private static Dictionary<long, int> LirePlafonds(SqliteConnection connection)
        {
            var parCarte = new Dictionary<long, int>();
            var plafond = PlafondGroupes.Lire(Paths.ContentFile(PlafondGroupes.AuthoredFile), Console.WriteLine);
            if (plafond.EstVide) return parCarte;
            try
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT MapId, SubAreaId FROM MapPositions;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.IsDBNull(1)) continue;
                    int taille = plafond.TailleMax(reader.GetInt32(1));
                    if (taille > 0) parCarte[reader.GetInt64(0)] = taille;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Apparition des monstres] Cartes des sous-zones plafonnées illisibles : {ex.Message} ; aucun plafond appliqué.");
                return new Dictionary<long, int>();
            }
            Console.WriteLine($"[Apparition des monstres] Plafond de taille des groupes : {parCarte.Count} cartes, " +
                              $"{plafond.SousZones.Count} sous-zones.");
            return parCarte;
        }

        /// <summary>
        /// Les membres d'un groupe écrit : les monstres absents de la base sont écartés, PUIS le plafond de la carte
        /// (0 = aucun) garde les premiers retenus (D1b-191).
        /// </summary>
        internal static List<MobMember> MembresEcrits(long groupe, IEnumerable<Astresang.World.Content.MobMemberSpec> membres,
                                                      int plafond, IReadOnlyDictionary<int, MonsterData> monstres)
        {
            var retenus = new List<MobMember>();
            foreach (var miembro in membres)
            {
                if (plafond > 0 && retenus.Count >= plafond) break;
                if (!monstres.TryGetValue(miembro.MonsterId, out var datos))
                {
                    Console.WriteLine($"[Apparition des monstres] Le groupe {groupe} demande le " +
                                      $"monstre {miembro.MonsterId}, absent de la base.");
                    continue;
                }

                // Hasta el sexto grado si el monstruo lo declara: el Puch Ingball de nivel
                // 200 viaja como grado 6 en las capturas del kanojedo y el cliente lo
                // pinta. El tope de cinco se queda para lo generado, que es donde se midió.
                int grado = Math.Clamp(miembro.Grade, 0, Math.Min(datos.Grades.Count, MobMember.MaxWrittenGrades) - 1);
                retenus.Add(new MobMember
                {
                    Monster = datos,
                    GradeIndex = grado,
                    Level = grado < datos.Grades.Count ? datos.Grades[grado].Level : 1,
                });
            }
            return retenus;
        }

        /// <summary>The monsters and their grades, from the Monsters table.</summary>
        private static void LoadMonsterData(SqliteConnection connection)
        {
            var monsters = new Dictionary<int, MonsterData>();
            using var cmdMonsters = connection.CreateCommand();
            cmdMonsters.CommandText = "SELECT Id, NameId, Look, Grades FROM Monsters;";
            using (var reader = cmdMonsters.ExecuteReader())
            {
                while (reader.Read())
                {
                    var id = reader.GetInt32(0);
                    var data = new MonsterData {
                        Id = id,
                        NameId = reader.GetInt32(1),
                        Look = reader.GetString(2)
                    };
                    string gradesJson = reader.GetString(3);
                    try {
                        using var doc = System.Text.Json.JsonDocument.Parse(gradesJson);
                        var root = doc.RootElement;
                        if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("Array", out var arrProp))
                        {
                            root = arrProp;
                        }
                        if (root.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            foreach(var g in root.EnumerateArray()) {
                                int lvl = g.TryGetProperty("level", out var l) ? l.GetInt32() : 1;
                                data.Grades.Add(new MonsterGrade { Level = lvl });
                            }
                        }
                    } catch {}
                    monsters[id] = data;
                }
            }
            // Publish a complete catalogue at once, even if another reader is already composing a group.
            _monsters = monsters;
        }

        /// <summary>
        /// For tests: the monsters without the world -- what composing a group needs, without
        /// reading and spawning 38,744 groups.
        /// </summary>
        internal static void EnsureMonsterData()
        {
            lock (_monsterLoadLock)
            {
                if (_monsters.Count > 0) return;
                var options = new SqliteConnectionStringBuilder(DatabaseManager.WorldConnectionString) { Pooling = false };
                using var connection = new SqliteConnection(options.ToString());
                connection.Open();
                LoadMonsterData(connection);
            }
        }

        public static void InitializeAndSpawnAll()
        {
            Console.WriteLine("[Apparition des monstres] Chargement des données depuis SQLite...");
            
            using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();

            DatabaseManager.EnsureMobsSeeded(connection);

            lock (_monsterLoadLock) LoadMonsterData(connection);

            _mapMobs.Clear();
            _plafonds = LirePlafonds(connection);

            // Load MapMobs from SQLite database
            // Who is an archmonster and where each one belongs. It has to be known before the
            // groups are read, because they are thinned as they come in.
            Archimonsters.Initialize(connection);

            // Who lives in each subarea, which is who a dungeon room is made of.
            _subareaRosters = LoadSubareaRosters(connection);

            // Y dónde NO se pone un monstruo por mucho que la tabla lo diga.
            _vetados = MapasSinMonstruos(connection);
            var vetados = _vetados;

            var cmdMapMobs = connection.CreateCommand();
            cmdMapMobs.CommandText = "SELECT MapId, MobId, CellId, MembersJson FROM MapMobs ORDER BY MapId, MobId;";
            int count = 0;
            int archmonsters = 0;
            int bajoTecho = 0;
            int replaces = 0;
            using (var reader = cmdMapMobs.ExecuteReader())
            {
                while (reader.Read())
                {
                    long mapId = reader.GetInt64(0);

                    // Ni en una casa, ni en un banco, ni en una tienda, ni encima de un zaap.
                    if (vetados.Contains(mapId)) { bajoTecho++; continue; }

                    long mobId = reader.GetInt64(1);
                    int cellId = reader.GetInt32(2);
                    string membersJson = reader.GetString(3);

                    var group = new MobGroup {
                        MobId = mobId,
                        CellId = cellId
                    };

                    try {
                        using var doc = System.Text.Json.JsonDocument.Parse(membersJson);
                        if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            var ids = new List<int>();
                            var grades = new List<int>();
                            var levels = new List<int>();
                            foreach(var m in doc.RootElement.EnumerateArray()) {
                                ids.Add(m.GetProperty("id").GetInt32());
                                grades.Add(m.GetProperty("grade").GetInt32());
                                levels.Add(m.GetProperty("level").GetInt32());
                            }

                            // Plafond de la sous-zone (D1b-182) : on coupe avant l'amincissement des
                            // archimonstres, pour que ses comptes portent sur ce qui reste.
                            int plafondCarte = PlafondDe(mapId);
                            if (plafondCarte > 0 && ids.Count > plafondCarte)
                            {
                                ids.RemoveRange(plafondCarte, ids.Count - plafondCarte);
                                grades.RemoveRange(plafondCarte, grades.Count - plafondCarte);
                                levels.RemoveRange(plafondCarte, levels.Count - plafondCarte);
                            }

                            // The database ships four groups in ten holding an archmonster, up to
                            // eight in one group. This thins them to the rules — one per group,
                            // one per map, one in ten, and one of each per zone — swapping the
                            // ones that do not stay for the ordinary monster they are the rare
                            // version of, so the group keeps its size.
                            if (Archimonsters.Thin(mapId, mobId, ids) != 0) archmonsters++;

                            for (int i = 0; i < ids.Count; i++) {
                                if (_monsters.TryGetValue(ids[i], out var mData)) {
                                    // Lo mismo que arriba: la base de datos guarda grados que el
                                    // cliente no acepta, y hay que recortarlos aquí también.
                                    int grade = Math.Clamp(grades[i], 0, MobMember.MaxGradesPerMonster - 1);
                                    group.Members.Add(new MobMember {
                                        Monster = mData,
                                        GradeIndex = grade,
                                        Level = grade == grades[i] || grade >= mData.Grades.Count
                                            ? levels[i]
                                            : mData.Grades[grade].Level
                                    });
                                }
                            }
                        }
                    } catch {}

                    if (!_mapMobs.ContainsKey(mapId))
                        _mapMobs[mapId] = new List<MobGroup>();

                    // D1b-204 (tests du responsable) : un tiers des groupes de la table tombait sur une case
                    // que le jeu ne marche pas (souvent 288 ou 350, des cases par défaut) : le groupe flottait
                    // hors de la carte, impossible à attaquer. On le pose sur une case marchable.
                    // D1b-209 : la table ne porte aucune vraie position (ses 38 744 groupes sont sur les 6 cases par défaut
                    // 288, 303, 312, 327, 344, 350) : chaque groupe prend une case intérieure libre de sa carte, comme à la
                    // réapparition après un combat (BuildRandomGroup), jamais au bord d'un portail ni dans le vide.
                    int posee = CaseInterieurePourGroupe(mapId, group.CellId, _mapMobs[mapId].Select(g => g.CellId));
                    if (posee != group.CellId) { group.CellId = posee; replaces++; }

                    _mapMobs[mapId].Add(group);
                    count++;
                }
            }
            if (replaces > 0)
                Console.WriteLine($"[Monstres] {replaces} groupe(s) de la table posé(s) sur une case intérieure libre de leur carte (la table n'a que des cases par défaut).");

            // Los jefes de mazmorra, antes de lo escrito a mano para que una persona pueda
            // cambiarlos de sitio o quitarlos.
            int jefes = ComposeDungeonRooms();

            // Y lo que haya decidido una persona, encima de todo lo anterior.
            var deLaMano = AplicarLosEscritos();

            // Los grupos escritos traen su id puesto desde la siembra. El repartidor tiene que
            // apartarse por debajo del más bajo de todos ellos antes de dar el primero suyo, o el
            // primer grupo generado al vuelo se llevaría un número que ya está ocupado en otro
            // mapa —y entonces GetMobGroupById devolvería el equivocado—. Los puestos a mano
            // cuentan igual: sus ids arrancan en el -2.000.000 y son los más bajos de todos.
            long menor = ActorIds.PrimerMonstruo;
            foreach (var lista in _mapMobs.Values)
            {
                foreach (var grupo in lista)
                {
                    if (grupo.MobId < menor) menor = grupo.MobId;
                }
            }
            ActorIds.ReservarMonstruosHasta(menor);

            // Un mundo que arranca no nace de cero: cada grupo con una edad al azar (étape D1b-35).
            Ajouts.Etoiles.EtoilesGroupes.VieillirAuDemarrage(_mapMobs.Values.SelectMany(l => l));

            Console.WriteLine($"[Apparition des monstres] {count} monstres persistants chargés sur {_mapMobs.Count} cartes depuis la base.");
            if (bajoTecho > 0)
            {
                Console.WriteLine($"[Apparition des monstres] {bajoTecho} groupes écartés car sous un " +
                                  $"toit ou sur un zaap ; {vetados.Count} cartes interdites.");
            }
            Console.WriteLine($"[Apparition des monstres] Ids de groupe attribués jusqu'à {menor} ; " +
                              "ceux créés à la volée continuent en dessous.");
            Console.WriteLine($"[Apparition des monstres] {archmonsters} groupes gardent un archimonstre " +
                              $"({100.0 * archmonsters / Math.Max(1, count):0.0} % d'entre eux), un par carte et un par zone.");
            // Los dos números por separado, no la resta. Con un grupo puesto y otro quitado la
            // resta da cero y la línea no sale, que es justo el arranque en el que más falta hace
            // ver que content/ ha tocado algo.
            if (deLaMano.Puestos != 0 || deLaMano.Quitados != 0)
            {
                Console.WriteLine($"[Apparition des monstres] Depuis content/ : {deLaMano.Puestos} groupe(s) " +
                                  $"posé(s) à la main et {deLaMano.Quitados} retiré(s).");
            }
        }

        /// <summary>Desde donde se numeran los grupos de jefe. Por debajo de los escritos a mano.</summary>
        private const long PrimerJefe = -3_000_000;

        /// <summary>
        /// Where the groups of the dungeon rooms that had none in the base are numbered from: past
        /// the bosses' stretch and above the missions', so no two ways of handing out ids meet.
        /// </summary>
        private const long FirstComposedRoom = -3_500_000;

        /// <summary>The members a dungeon room's group has: one leader and seven, as in the capture.</summary>
        public const int DungeonGroupSize = 8;

        /// <summary>The fewest monsters a dungeon room fights with: four, whoever comes in alone.</summary>
        public const int DungeonMinimum = 4;

        /// <summary>
        /// Every dungeon room with its group, composed once, the way the jalatós capture shows it.
        /// </summary>
        /// <remarks>
        /// Measured in <c>Mazmorras/mazmorra de los jalatós completa</c>, a Sacrier alone through
        /// the five rooms of dungeon 1:
        ///
        /// <list type="bullet">
        /// <item>each room has ONE group of eight -- a leader and seven -- and its jss carries the
        /// ones a team fights, by team size: 4 for 1 player (and up to 4), then 5, 6, 7 and 8,
        /// each the first N of the eight;</item>
        /// <item>the first four are four different monsters; in the boss room the boss leads and
        /// is there once;</item>
        /// <item>every monster of room k is at grade k: 1 to 5 over the five rooms, the boss at 5
        /// with the others;</item>
        /// <item>the solo player fought four in every room, the boss's included -- the player and
        /// fighters -1 to -4 in the jxg and the jzu.</item>
        /// </list>
        ///
        /// Who is in them is the dungeon's own: <c>Subareas.Monsters</c> of the room's subarea,
        /// the dungeon's bosses taken out, which for dungeon 1 is exactly the capture's
        /// {149, 134, 101, 148, 4822}. The base's MapMobs for these maps are the subarea's generic
        /// background -- two to four groups of one to eight, drawn at random -- and a room made of
        /// them was what left a solo player facing one monster in 574 of the 763 rooms.
        ///
        /// Runs BEFORE the layer written by hand, so a person can still move or remove a group
        /// from the editor without touching code.
        /// </remarks>
        private static int ComposeDungeonRooms()
        {
            if (!DungeonManager.IsLoaded) return 0;

            int composed = 0, bosses = 0, empty = 0;
            foreach (var dungeon in DungeonManager.All.Values)
            {
                if (dungeon.Rooms.Count == 0) continue;

                // What the base put in its rooms, for a room whose subarea lists nobody.
                var fallback = new List<int>();
                foreach (long room in dungeon.Rooms)
                {
                    if (!_mapMobs.TryGetValue(room, out var groups)) continue;
                    foreach (var member in groups.SelectMany(g => g.Members))
                        if (member.Monster != null && !fallback.Contains(member.Monster.Id)) fallback.Add(member.Monster.Id);
                }

                var dungeonBosses = BossesOf(dungeon, fallback);

                for (int index = 0; index < dungeon.Rooms.Count; index++)
                {
                    long room = dungeon.Rooms[index];
                    _mapMobs.TryGetValue(room, out var before);
                    bool bossRoom = room == dungeon.LastRoom && dungeonBosses.Count > 0;
                    long id = bossRoom ? PrimerJefe - bosses
                            : before?.FirstOrDefault()?.MobId ?? FirstComposedRoom - composed;

                    var group = ComposeDungeonRoom(dungeon, index, fallback, id, before?.FirstOrDefault()?.CellId);
                    if (group == null) { empty++; continue; }

                    _mapMobs[room] = new List<MobGroup> { group };
                    composed++;
                    if (bossRoom) bosses++;
                }
            }

            // Les couloirs et annexes d'un parcours ne gardent personne (étape D1a-38).
            foreach (long sansCombat in Parcours.CartesSansCombat) _mapMobs.Remove(sansCombat);

            Console.WriteLine($"[Donjon] {composed} salles composées à {DungeonGroupSize} ({bosses} avec leur boss) ; " +
                              $"{empty} sans personne à placer.");
            return bosses;
        }

        /// <summary>
        /// A dungeon room's group: its eight, from the dungeon's own monsters, the boss leading in
        /// the boss room. Null when there is nobody to put in it.
        /// </summary>
        private static MobGroup? ComposeDungeonRoom(DungeonManager.Dungeon dungeon, int index,
                                                    IReadOnlyList<int> fallback, long id, int? cell)
        {
            long room = dungeon.Rooms[index];
            var bosses = BossesOf(dungeon, fallback);
            bool lastRoom = room == dungeon.LastRoom;
            bool bossRoom = lastRoom && bosses.Count > 0;

            var roster = RosterOfRoom(RosterOf(room), bosses, lastRoom, Dreams.IsBoss);
            if (roster.Count == 0) roster = RosterOfRoom(fallback, bosses, lastRoom, Dreams.IsBoss);
            roster = roster.Except(Parcours.HorsSalles(dungeon.Id)).ToList();

            // Une salle aux monstres écrits : Gorgouille seule, Dramak seul (étape D1a-38).
            var ecrits = Parcours.GroupeDe(dungeon.Id, room);
            var members = ecrits != null
                ? ComposeRoom(Array.Empty<int>(), ecrits, index, dungeon.Rooms.Count, room)
                : ComposeRoom(roster, Parcours.ChefsDe(dungeon.Id, room) ?? (bossRoom ? bosses : Array.Empty<int>()),
                              index, dungeon.Rooms.Count, room);
            if (members.Count == 0) return null;

            // Leur grade, quand le parcours en écrit un : les cavaliers de l'Eliocalypse au 6 (D1a-40).
            int gradeEcrit = ecrits != null ? Parcours.GradeDuGroupe(dungeon.Id, room) : -1;
            if (gradeEcrit >= 0)
            {
                members = members.Select(m =>
                {
                    int g = Math.Clamp(gradeEcrit, 0, Math.Min(m.Monster!.Grades.Count, MobMember.MaxWrittenGrades) - 1);
                    return new MobMember { Monster = m.Monster, GradeIndex = g, Level = m.Monster.Grades[g].Level };
                }).ToList();
            }

            return new MobGroup
            {
                MobId = id,
                CellId = cell ?? CaseDeSecours(room, Handlers.TeleportHandler.MapCentre, Array.Empty<int>()),
                Members = members,
                Modular = !Parcours.GroupeEntier(dungeon.Id, room),
            };
        }

        /// <summary>
        /// A dungeon's bosses: the ones its entry names when it names some, otherwise every
        /// boss-flagged monster of its rooms, once each, in id order.
        /// </summary>
        /// <remarks>
        /// 61 of the 187 dungeons of dungeons.json name no boss, the Expeditions among them. Their
        /// rooms were composed from the whole subarea, boss included, so the Capitaine Meno (4460)
        /// led a group in both rooms of his two Expeditions instead of waiting in the last one.
        /// </remarks>
        private static List<int> BossesOf(DungeonManager.Dungeon dungeon, IReadOnlyList<int> fallback)
            => BossesOf(dungeon.Bosses, dungeon.Rooms.SelectMany(RosterOf).Concat(fallback), Dreams.IsBoss);

        internal static List<int> BossesOf(IReadOnlyList<int> named, IEnumerable<int> rosters, Func<int, bool> isBoss)
        {
            if (named.Count > 0) return named.Distinct().ToList();
            return rosters.Distinct().Where(isBoss).OrderBy(m => m).ToList();
        }

        /// <summary>
        /// Who a dungeon room may draw from: its roster without the dungeon's bosses, and, before
        /// the last room, without any boss at all -- a boss is only ever met in the last room.
        /// </summary>
        /// <remarks>
        /// The boss of another dungeon in the same subarea (Kontatrès lists Klime, Mizz Frizz and
        /// Sylargh; Minotoror's centre lists Minotot) stays possible in the last room, as before.
        /// </remarks>
        internal static List<int> RosterOfRoom(IEnumerable<int> roster, IReadOnlyList<int> bosses,
                                               bool lastRoom, Func<int, bool> isBoss)
        {
            var theirs = new HashSet<int>(bosses);
            return roster.Where(m => !theirs.Contains(m) && (lastRoom || !isBoss(m))).ToList();
        }

        /// <summary>
        /// The eight of a dungeon room, in their order: the bosses first, at their top grade and
        /// never twice; then every monster of the roster once, so the four a solo player fights are
        /// four different ones; then the roster again, drawn, up to eight. All but the bosses at
        /// the room's grade. Seeded by the map, so a room is the same each time it is composed.
        /// </summary>
        internal static List<MobMember> ComposeRoom(IReadOnlyList<int> roster, IReadOnlyList<int> bosses,
                                                    int room, int rooms, long seed)
        {
            var dice = new Random(unchecked((int)(seed ^ (seed >> 32))));
            var members = new List<MobMember>();

            foreach (int boss in bosses.Distinct())
            {
                if (members.Count >= DungeonGroupSize) break;
                if (!_monsters.TryGetValue(boss, out var data) || data.Grades.Count == 0)
                {
                    Console.WriteLine($"[Donjon] Le boss {boss} n'est pas dans la base.");
                    continue;
                }
                members.Add(MemberAt(data, int.MaxValue));
            }

            var species = roster.Distinct().Where(m => _monsters.TryGetValue(m, out var d) && d.Grades.Count > 0)
                                .OrderBy(m => m).ToList();
            var order = species.OrderBy(_ => dice.Next()).ToList();
            foreach (int monster in order)
            {
                if (members.Count >= DungeonGroupSize) break;
                members.Add(MemberAt(_monsters[monster], RoomGrade(room, rooms)));
            }
            while (members.Count < DungeonGroupSize && order.Count > 0)
                members.Add(MemberAt(_monsters[order[dice.Next(order.Count)]], RoomGrade(room, rooms)));

            return members;
        }

        /// <summary>
        /// The grade of a room's monsters, 0-based: the rooms spread over the five grades so the
        /// first is at the lowest and the last at the highest -- rooms 1 to 5 at grades 1 to 5 in
        /// the capture. A dungeon of one room is all top grade. How Ankama spreads the rooms of a
        /// dungeon with more or fewer than five is not measured; this is the linear reading.
        /// </summary>
        internal static int RoomGrade(int room, int rooms)
        {
            int top = MobMember.MaxGradesPerMonster - 1;
            if (rooms <= 1) return top;
            return (int)Math.Round((double)Math.Clamp(room, 0, rooms - 1) * top / (rooms - 1), MidpointRounding.AwayFromZero);
        }

        /// <summary>A monster at a grade, brought down to the ones it has; its level from that grade.</summary>
        private static MobMember MemberAt(MonsterData data, int grade)
        {
            int index = Math.Clamp(grade, 0, Math.Min(data.Grades.Count, MobMember.MaxGradesPerMonster) - 1);
            return new MobMember { Monster = data, GradeIndex = index, Level = data.Grades[index].Level };
        }

        /// <summary>The monsters of a map's subarea, as <c>Subareas.Monsters</c> lists them.</summary>
        private static IReadOnlyList<int> RosterOf(long mapId)
        {
            var info = MapManager.GetMapInfo(mapId);
            if (info == null) return Array.Empty<int>();
            return _subareaRosters.TryGetValue(info.SubAreaId, out var roster) ? roster : Array.Empty<int>();
        }

        private static Dictionary<int, List<int>> _subareaRosters = new Dictionary<int, List<int>>();

        /// <summary>Who lives in each subarea: <c>Subareas.Monsters</c>, a JSON <c>{"Array":[...]}</c>.</summary>
        private static Dictionary<int, List<int>> LoadSubareaRosters(SqliteConnection connection)
        {
            var rosters = new Dictionary<int, List<int>>();
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Id, Monsters FROM Subareas;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.IsDBNull(1)) continue;
                    using var doc = System.Text.Json.JsonDocument.Parse(reader.GetString(1));
                    var array = doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                                doc.RootElement.TryGetProperty("Array", out var inner) ? inner : doc.RootElement;
                    if (array.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                    rosters[reader.GetInt32(0)] = array.EnumerateArray()
                        .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Number)
                        .Select(e => e.GetInt32()).ToList();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Apparition des monstres] Lecture des monstres des sous-zones impossible : {ex.Message}");
            }
            return rosters;
        }

        /// <summary>
        /// A dungeon room's group again, after it was beaten: the same composition, under a new
        /// id. Null for a map that is not a dungeon room, or one with nobody to put in it.
        /// </summary>
        public static MobGroup? RecomposeDungeonRoom(long mapId)
        {
            var dungeon = DungeonManager.OfRoom(mapId);
            if (dungeon == null) return null;

            lock (_candado)
            {
                var group = ComposeDungeonRoom(dungeon, dungeon.Rooms.IndexOf(mapId), Array.Empty<int>(),
                                               ActorIds.NuevoMonstruo(), null);
                if (group == null) return null;
                _mapMobs[mapId] = new List<MobGroup> { group };
                return group;
            }
        }

        /// <summary>
        /// Who of a group comes into a fight: all of an ordinary group; of a dungeon room's, the
        /// first <c>clamp(fighters, 4, 8)</c> -- four for a player alone, one more each from the
        /// fifth, as the jss's alternatives say.
        /// </summary>
        public static List<MobMember> MembersFor(MobGroup group, int fighters)
            => !group.Modular
                ? group.Members
                : group.Members.Take(Math.Clamp(fighters, DungeonMinimum, DungeonGroupSize)).ToList();


        /// <summary>
        /// Pone los grupos que ha decidido una persona y quita los que ha decidido quitar.
        /// </summary>
        /// <remarks>
        /// Los 38.744 grupos de la base son la colocación de Ankama y se regeneran con ella, así
        /// que ni añadir ni quitar se puede hacer ahí: el trabajo desaparecería la próxima vez que
        /// alguien rehiciera la base, sin avisar. Por eso esto va en <c>content/</c>, en texto y
        /// versionado.
        ///
        /// Los quitados se borran DESPUÉS de haber cargado la base a propósito. Al revés habría que
        /// consultar la lista de lápidas dentro del bucle de lectura, y esa lista está vacía casi
        /// siempre: así se paga una vez por lápida en vez de 38.744 veces por nada.
        ///
        /// El nivel de cada miembro no viene escrito: sale del monstruo y del grado, que es de
        /// donde sale para los de la base. Guardarlo sería una segunda copia de un número derivado.
        ///
        /// Devuelve los dos números, para el registro.
        /// </remarks>
        private static (int Puestos, int Quitados) AplicarLosEscritos()
        {
            int puestos = 0, quitados = 0;

            try
            {
                var escritos = Astresang.World.Content.MobGroupContent.Load(
                    Paths.ContentFile(Astresang.World.Content.MobGroupContent.AuthoredFile),
                    Console.WriteLine);

                foreach (var clave in escritos.ErasedKeys)
                {
                    if (!_mapMobs.TryGetValue(clave.MapId, out var aqui)) continue;
                    quitados += aqui.RemoveAll(grupo => grupo.MobId == clave.GroupId);
                }

                foreach (var escrito in escritos.Values)
                {
                    var grupo = new MobGroup
                    {
                        MobId = escrito.GroupId,
                        CellId = escrito.Cell,
                        Orientation = escrito.Orientation,
                    };

                    // Le plafond (D1b-182) compte les membres RETENUS : un monstre absent de la base est écarté
                    // d'abord, sinon il prenait une place et le groupe sortait plus petit que son plafond (D1b-191).
                    grupo.Members.AddRange(MembresEcrits(escrito.GroupId, escrito.Members, PlafondDe(escrito.MapId), _monsters));

                    // Un grupo sin nadie dentro no se pone: el cliente pinta un grupo vacío y
                    // atacarlo abre un combate sin enemigos del que no se sale.
                    if (grupo.Members.Count == 0) continue;

                    if (!_mapMobs.TryGetValue(escrito.MapId, out var aqui))
                    {
                        aqui = new List<MobGroup>();
                        _mapMobs[escrito.MapId] = aqui;
                    }

                    // Uno escrito para un mapa vetado se pone igual, y a propósito: el veto es una
                    // regla sobre lo que Ankama colocó por su cuenta, no sobre lo que alguien pone
                    // aquí a sabiendas.
                    aqui.RemoveAll(otro => otro.MobId == escrito.GroupId);
                    grupo.CellId = CaseMarchablePourGroupe(escrito.MapId, grupo.CellId, aqui.Select(g => g.CellId));
                    aqui.Add(grupo);
                    _ecrits.Add(grupo.MobId);
                    puestos++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Apparition des monstres] Les groupes écrits n'ont pas pu être appliqués : {ex.Message}");
            }

            return (puestos, quitados);
        }

        private static Random _rand = new Random();

        /// <summary>
        /// Los grupos de un mapa, en una lista APARTE.
        ///
        /// Devolvía la lista de dentro tal cual, y quien la recibía la recorría ya fuera del
        /// candado: el jpv de una carga de mapa, el jss de una entrada, la búsqueda del grupo al
        /// atacar. Mientras tanto, otro jugador que ganase su combate en ese mismo mapa hacía un
        /// RemoveAll y un Add sobre esa misma lista, y el foreach del primero moría con un
        /// «Collection was modified» que el try/catch de MapLoadHandler se traga sin decir nada:
        /// el jpv no salía, y el jugador entraba a un mapa vacío —sin su personaje, sin NPCs y sin
        /// monstruos— sin ningún error por ninguna parte.
        ///
        /// Los MobGroup de dentro siguen siendo los mismos objetos; lo que se copia es la lista.
        /// </summary>
        public static List<MobGroup> GetMobsForMap(long mapId)
        {
            lock (_candado)
            {
                if (_mapMobs.TryGetValue(mapId, out var mobs) && mobs.Count > 0)
                    return new List<MobGroup>(mobs);

                // Vidée par le staff (DP-13b) : elle reste vide, sans se repeupler toute seule.
                if (_vaciadosPorStaff.Contains(mapId)) return new List<MobGroup>();

                mobs = GenerateDynamicMobsForMap(mapId);
                // Los de un mapa que nadie había pisado llevan ahí desde el arranque (étape D1b-35).
                Ajouts.Etoiles.EtoilesGroupes.VieillirAuDemarrage(mobs);
                _mapMobs[mapId] = mobs;
                return new List<MobGroup>(mobs);
            }
        }

        /// <summary>
        /// Qué monstruos pueden salir en un mapa que no tiene grupos escritos.
        ///
        /// Los de su zona, y nadie más. Antes esto devolvía una lista fija de pios —491, 492, 493,
        /// 463 y los 234x— para cualquier mapa del mundo, así que al pie de la torre de la clepsidra
        /// de Frigost, que no tiene grupos en la tabla, salían pios de Astrub. Y dentro del
        /// merkasako también.
        ///
        /// La zona se sabe por la subzona del mapa, y lo que vive en ella por los grupos que sí
        /// están escritos en los otros mapas de esa misma subzona: 12.907 mapas los tienen, así que
        /// casi siempre hay de dónde sacarlo. Si no lo hay, no sale nadie, que es mejor que sacar a
        /// quien no toca.
        /// </summary>
        private static List<int> GetSpawnableMonsterIds(long mapId)
        {
            var map = MapManager.GetMapInfo(mapId);
            if (map == null) return new List<int>();

            if (_bySubArea.TryGetValue(map.SubAreaId, out var vecinos)) return vecinos;

            var salida = new List<int>();
            foreach (var otro in _mapMobs)
            {
                var suyo = MapManager.GetMapInfo(otro.Key);
                if (suyo == null || suyo.SubAreaId != map.SubAreaId) continue;

                foreach (var grupo in otro.Value)
                {
                    foreach (var miembro in grupo.Members)
                    {
                        if (miembro.Monster != null && !salida.Contains(miembro.Monster.Id))
                        {
                            salida.Add(miembro.Monster.Id);
                        }
                    }
                }
            }

            _bySubArea[map.SubAreaId] = salida;
            return salida;
        }

        /// <summary>Los monstruos de cada subzona, que se calculan una vez y se guardan.</summary>
        private static readonly Dictionary<int, List<int>> _bySubArea = new Dictionary<int, List<int>>();

        /// <param name="plafondDe">Le plafond de la carte ; null : celui du monde (<see cref="PlafondDe"/>). Les tests
        /// passent le leur et ne touchent plus à l'état global (relecture D1b-189).</param>
        internal static MobGroup? BuildRandomGroup(long mapId, List<int> availableMonsters, List<int> validCells, HashSet<int> usedCells,
                                                   Func<long, int>? plafondDe = null)
        {
            if (availableMonsters.Count == 0 || validCells.Count == 0) return null;

            int cellId = validCells[_rand.Next(validCells.Count)];
            int attempts = 0;
            while (usedCells.Contains(cellId) && attempts++ < validCells.Count)
            {
                cellId = validCells[_rand.Next(validCells.Count)];
            }
            if (usedCells.Contains(cellId)) return null;
            usedCells.Add(cellId);

            var group = new MobGroup
            {
                MobId = ActorIds.NuevoMonstruo(),
                CellId = cellId
            };

            // 1 to 8 monsters, just like in Dofus -- or up to the zone's ceiling (D1b-182).
            int plafond = (plafondDe ?? PlafondDe)(mapId);
            int groupSize = _rand.Next(1, (plafond > 0 ? Math.Min(plafond, 8) : 8) + 1);
            for (int m = 0; m < groupSize; m++)
            {
                int monsterId = availableMonsters[_rand.Next(availableMonsters.Count)];
                var mData = _monsters[monsterId];
                int gradeIdx = 0;
                int lvl = 1;
                if (mData.Grades.Count > 0)
                {
                    // Solo los cinco primeros. El grado que viaja al cliente va de 1 a 5 y ningún
                    // monstruo de las capturas reales pasa de ahí, pero nuestros datos traen
                    // monstruos con seis, diez y hasta veinte grados. Elegir uno de los de más
                    // arriba mandaba un grado que el cliente no sabe resolver, y ese grupo se
                    // quedaba sin información al pasarle el ratón.
                    gradeIdx = _rand.Next(Math.Min(mData.Grades.Count, MobMember.MaxGradesPerMonster));
                    lvl = mData.Grades[gradeIdx].Level;
                }

                group.Members.Add(new MobMember
                {
                    Monster = mData,
                    GradeIndex = gradeIdx,
                    Level = lvl
                });
            }

            return group;
        }

        private static List<MobGroup> GenerateDynamicMobsForMap(long mapId)
        {
            var result = new List<MobGroup>();
            if (_monsters.Count == 0) return result;

            // BAJO TECHO Y ENCIMA DE UN ZAAP NO SE PONE A NADIE, lo mismo que al cargar. Sin esta
            // linea el veto se mordia la cola, y esa es toda la explicacion del bicho dentro del
            // taller de herreros y de los que salian encima del zaap de Astrub:
            //
            //   al arrancar se descartan los grupos de la base de los 3.472 mapas vetados
            //     -> esos mapas se quedan SIN CLAVE en _mapMobs
            //       -> GetMobsForMap no encuentra nada y los toma por mapas vacios
            //         -> los repuebla al vuelo con 2 a 4 grupos de la subzona
            //
            // O sea que quitar los grupos era exactamente lo que provocaba que aparecieran otros.
            // El primero que entrara en cualquiera de esos 3.472 mapas se los encontraba.
            //
            // Va AQUI dentro y no en GetMobsForMap a proposito: los grupos escritos a mano si
            // ignoran el veto -para eso estan- y viven ya en _mapMobs, asi que comprobarlo mas
            // arriba los escondiria. Con la comprobacion aqui, un grupo de mision bajo techo se
            // sigue sirviendo, y cuando el jugador lo mata el mapa se queda vacio en vez de
            // volver a llenarse de bichos de la zona.
            if (_vetados.Contains(mapId)) return result;

            // En el merkasako no se pelea con nadie: es la casa de uno.
            if (Merkasako.IsHavenBag(mapId)) return result;

            // A dungeon room is its own composition, not the subarea's background.
            if (DungeonManager.IsLoaded && DungeonManager.IsRoom(mapId))
            {
                var dungeon = DungeonManager.OfRoom(mapId)!;
                var room = ComposeDungeonRoom(dungeon, dungeon.Rooms.IndexOf(mapId), Array.Empty<int>(),
                                              ActorIds.NuevoMonstruo(), null);
                if (room != null) result.Add(room);
                return result;
            }

            var availableMonsters = GetSpawnableMonsterIds(mapId);
            var validCells = GetInnerWalkableCells(mapId);
            var usedCells = new HashSet<int>();

            int numMobs = _rand.Next(2, 5); // 2 to 4 groups per map
            for (int i = 0; i < numMobs; i++)
            {
                var g = BuildRandomGroup(mapId, availableMonsters, validCells, usedCells);
                if (g != null) result.Add(g);
            }

            return result;
        }

        /// <summary>
        /// Restocks one monster group on the map after the player has defeated another one. It
        /// leaves the existing groups untouched: it only adds a new one on a free cell, using the
        /// same generator that populates a map for the first time.
        /// Returns null if there was no room left.
        /// </summary>
        public static MobGroup? RespawnOneGroup(long mapId)
        {
            if (_monsters.Count == 0) return null;

            // La misma regla que al cargar. Hoy no debería llegar aquí un mapa vetado -si no se
            // pone un grupo, no hay pelea que reponer-, pero ésta es la otra puerta por la que
            // aparecen monstruos y más vale que las dos digan lo mismo.
            if (_vetados.Contains(mapId)) return null;

            lock (_candado)
            {
                if (_vaciadosPorStaff.Contains(mapId)) return null;
                if (!_mapMobs.TryGetValue(mapId, out var mobs))
                {
                    mobs = new List<MobGroup>();
                    _mapMobs[mapId] = mobs;
                }

                var usedCells = new HashSet<int>(mobs.Select(m => m.CellId));
                var group = BuildRandomGroup(mapId, GetSpawnableMonsterIds(mapId), GetInnerWalkableCells(mapId), usedCells);
                if (group == null) return null;

                // Las reglas de los archimonstres, las mismas que al cargar (étape D1a-44): uno por
                // mapa, uno de cada en todo el mundo, uno de cada diez. Antes la reposición tiraba
                // de la lista de la subzona sin ellas.
                AplicarArchimonstruos(mapId, group);

                mobs.Add(group);
                AnnoncerGroupe(mapId);
                return group;
            }
        }

        /// <summary>
        /// Un groupe vient d'être posé sur une carte déjà peuplée : repousse, staff (<c>.monstre</c>,
        /// <c>.repeupler</c>), quête, rêve (étape D1b-110). Le guet des monstres agressifs s'y abonne pour
        /// regarder de nouveau qui se tient là sans bouger.
        /// </summary>
        /// <remarks>Appelé sous le verrou des groupes : un abonné ne doit ni attendre ni bloquer.</remarks>
        public static event Action<long>? GroupePose;

        private static void AnnoncerGroupe(long mapId)
        {
            var abonnes = GroupePose;
            if (abonnes == null) return;
            try
            {
                abonnes(mapId);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Monstres] Annonce d'un groupe posé sur la carte {mapId} : {ex.Message}");
            }
        }

        internal static void AplicarArchimonstruos(long mapId, MobGroup group)
        {
            var ids = group.Members.Select(m => m.Monster.Id).ToList();
            Archimonsters.Thin(mapId, group.MobId, ids);
            for (int i = 0; i < ids.Count; i++)
            {
                if (ids[i] == group.Members[i].Monster.Id) continue;
                if (_monsters.TryGetValue(ids[i], out var normal)) group.Members[i].Monster = normal;
            }
        }

        /// <summary>
        /// Un grupo vencido fuera de mazmorra: se suelta su archimonstruo, si llevaba, y el nuevo
        /// grupo sale al cabo de «monstres.reapparition_minutes» (étape D1a-44; antes salía en el
        /// acto, con lo que siempre había un grupo delante). Si hay alguien en el mapa cuando sale,
        /// se le enseña con un jsn; si no, lo verá al entrar.
        /// </summary>
        public static void GrupoVencido(long mapId, MobGroup? muerto)
        {
            if (muerto != null && muerto.Members.Any(m => Archimonsters.Is(m.Monster.Id)))
                Archimonsters.Release(mapId);

            // Un groupe posé par le staff, ou une carte qu'il a vidée : rien ne revient (DP-13b).
            if ((muerto != null && EsDelStaff(muerto.MobId)) || VaciadoPorStaff(mapId)) return;

            long minutos = Reglages.ReglagesServeur.Entier(ReglagesMonstres.Reaparicion);
            if (minutos <= 0)
            {
                RespawnOneGroup(mapId);
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(minutos));
                    var nuevo = RespawnOneGroup(mapId);
                    if (nuevo == null) return;
                    Console.WriteLine($"[Monstres] Un groupe réapparaît (#{nuevo.MobId}) sur la carte {mapId}.");
                    await Network.SessionRegistry.BroadcastToMapAsync(mapId,
                        Network.ConnectionProtocol.Push(Astresang.Protocol.Op.Jsn,
                            Network.Pb.New().Msg(1, Network.ConnectionProtocol.MobGroupActor(nuevo)).Build()));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Monstres] La réapparition sur la carte {mapId} a échoué : {ex.Message}");
                }
            });
        }

        /// <summary>Desde donde se numeran los grupos que saca una misión.</summary>
        /// <remarks>
        /// Su propio tramo, por debajo del de los jefes, para que los tres repartos de ids -- los
        /// escritos a mano, los jefes y éstos -- no se pisen nunca.
        /// </remarks>
        private const long PrimerGrupoDeMision = -4_000_000;
        private static long _siguienteDeMision;

        /// <summary>
        /// Pone en el mapa un grupo de un monstruo concreto, el que pida una misión.
        /// </summary>
        /// <remarks>
        /// No pasa por el veto ni por el reparto de la subzona: aquí no se está poblando un mapa,
        /// se está sacando a un bicho de su escondite porque alguien ha pulsado algo. La Rata
        /// Nsiosa está en cero grupos del mundo justamente porque su sitio es éste y no el mapa.
        ///
        /// Devuelve null cuando el monstruo no está en la base o el mapa no tiene donde ponerlo,
        /// y quien llama tiene que contarlo: un objetivo que dice «hazla salir» y no la saca deja
        /// la misión encallada sin decir por qué.
        /// </remarks>
        public static MobGroup? SpawnNamed(long mapId, int monsterId, int howMany)
        {
            if (!_monsters.TryGetValue(monsterId, out var datos)) return null;

            lock (_candado)
            {
                if (!_mapMobs.TryGetValue(mapId, out var mobs))
                {
                    mobs = new List<MobGroup>();
                    _mapMobs[mapId] = mobs;
                }

                var ocupadas = new HashSet<int>(mobs.Select(m => m.CellId));
                int celda = 0;
                foreach (int libre in GetInnerWalkableCells(mapId))
                {
                    if (ocupadas.Contains(libre)) continue;
                    celda = libre;
                    break;
                }

                // D1b-214 : le repli évite aussi les PNJ, les interactifs et les passages.
                if (celda == 0) celda = CaseDeSecours(mapId, Handlers.TeleportHandler.MapCentre, ocupadas);
                if (celda == 0) return null;

                int grado = Math.Clamp(datos.Grades.Count - 1, 0, MobMember.MaxGradesPerMonster - 1);
                var miembros = new List<MobMember>();
                for (int i = 0; i < Math.Max(1, howMany); i++)
                {
                    miembros.Add(new MobMember
                    {
                        Monster = datos,
                        GradeIndex = grado,
                        Level = grado < datos.Grades.Count ? datos.Grades[grado].Level : 1,
                    });
                }

                var grupo = new MobGroup
                {
                    MobId = PrimerGrupoDeMision - _siguienteDeMision++,
                    CellId = celda,
                    Members = miembros,
                };

                mobs.Add(grupo);
                AnnoncerGroupe(mapId);
                return grupo;
            }
        }

        /// <summary>
        /// Planta un grupo con una composición dada, para las salas de los Sueños Infinitos.
        /// </summary>
        /// <remarks>
        /// <see cref="SpawnNamed"/> planta N copias de un mismo monstruo, que sirve para lo que
        /// se hizo —un objetivo de misión— y no para esto: la sala de un sueño reproduce un grupo
        /// del mundo, y esos grupos son mezclados. Plantar cinco copias del primero cambiaría la
        /// pelea sin decírselo a nadie.
        ///
        /// El grupo va con un identificador de los negativos, igual que los de misión, para que no
        /// choque con los del mundo ni sobreviva a un respawn.
        /// </remarks>
        public static MobGroup? SpawnComposed(long mapId, IEnumerable<(int Monstruo, int Grado)> miembros)
        {
            var quienes = Componer(miembros);
            if (quienes.Count == 0) return null;

            lock (_candado)
            {
                if (!_mapMobs.TryGetValue(mapId, out var mobs))
                {
                    mobs = new List<MobGroup>();
                    _mapMobs[mapId] = mobs;
                }

                var ocupadas = new HashSet<int>(mobs.Select(m => m.CellId));
                int celda = 0;
                foreach (int libre in GetInnerWalkableCells(mapId))
                {
                    if (ocupadas.Contains(libre)) continue;
                    celda = libre;
                    break;
                }

                // D1b-214 : le repli évite aussi les PNJ, les interactifs et les passages.
                if (celda == 0) celda = CaseDeSecours(mapId, Handlers.TeleportHandler.MapCentre, ocupadas);
                if (celda == 0) return null;

                var grupo = new MobGroup
                {
                    MobId = PrimerGrupoDeMision - _siguienteDeMision++,
                    CellId = celda,
                    Members = quienes,
                };

                mobs.Add(grupo);
                AnnoncerGroupe(mapId);
                return grupo;
            }
        }

        /// <summary>Los miembros de un grupo compuesto a mano, hasta el sexto grado.</summary>
        private static List<MobMember> Componer(IEnumerable<(int Monstruo, int Grado)> miembros)
        {
            var quienes = new List<MobMember>();
            foreach (var (monstruo, grado) in miembros)
            {
                if (!_monsters.TryGetValue(monstruo, out var datos)) continue;
                if (datos.Grades.Count == 0) continue;

                int cual = Math.Clamp(grado, 0, Math.Min(datos.Grades.Count,
                                                         MobMember.MaxWrittenGrades) - 1);
                quienes.Add(new MobMember
                {
                    Monster = datos,
                    GradeIndex = cual,
                    Level = datos.Grades[cual].Level,
                });
            }

            return quienes;
        }

        /// <summary>
        /// Un grupo compuesto a mano que NO se pone en ningún mapa: sólo existe para el combate
        /// que se va a abrir con él.
        /// </summary>
        /// <remarks>
        /// Es lo que hace el puch maestro del kanojedo: en la captura el combate empieza con un
        /// grupo de id nuevo -el kmu lleva un -23597 que no estaba en el jss- y ningún jsn lo
        /// pinta antes en el mapa. Ponerlo en el mapa como hace <see cref="SpawnComposed"/> lo
        /// dejaría a la vista y clicable para los demás mientras dura la pelea.
        /// </remarks>
        public static MobGroup? ComposeOffMap(IEnumerable<(int Monstruo, int Grado)> miembros)
        {
            var quienes = Componer(miembros);
            if (quienes.Count == 0) return null;

            lock (_candado)
            {
                return new MobGroup
                {
                    MobId = PrimerGrupoDeMision - _siguienteDeMision++,
                    CellId = 0,
                    Members = quienes,
                };
            }
        }

        /// <summary>
        /// La case d'un groupe lu dans la table (D1b-204) : la sienne si le jeu la marche ; sinon la case intérieure
        /// libre la plus proche, ou à défaut la case marchable la plus proche. Sans données de cases pour la carte,
        /// rien ne change.
        /// </summary>
        internal static int CaseMarchablePourGroupe(long mapId, int cellId, IEnumerable<int> prises)
        {
            if (!MapManager.WalkableCells.TryGetValue(mapId, out var cells) || cells.Count == 0) return cellId;
            // D1b-214 : une case marchable mais prise par un PNJ, un interactif ou un passage ne se garde pas.
            var interdites = CasesInterditesAuxGroupes(mapId);
            if (MapManager.IsCellWalkable(mapId, cellId) && !interdites.Contains(cellId)) return cellId;
            var occupees = new HashSet<int>(prises);
            int r0 = cellId / 14, c0 = cellId % 14, meilleure = -1, distance = int.MaxValue;
            foreach (int c in CasesLibresPourGroupes(mapId, GetInnerWalkableCells(mapId), occupees))
            {
                int d = (c / 14 - r0) * (c / 14 - r0) + (c % 14 - c0) * (c % 14 - c0);
                if (d < distance) { distance = d; meilleure = c; }
            }
            return meilleure >= 0 ? meilleure : CaseDeSecours(mapId, cellId, occupees);
        }

        /// <summary>
        /// La case d'un groupe lu dans la table (D1b-209) : une case intérieure libre de la carte, tirée au hasard ; sans
        /// case intérieure libre, la règle de <see cref="CaseMarchablePourGroupe"/>. Sans données de cases, rien ne change.
        /// </summary>
        private static readonly Dictionary<long, (List<int> Cases, List<int> Interieures)> _interieures = new();

        internal static int CaseInterieurePourGroupe(long mapId, int cellId, IEnumerable<int> prises, Random? hasard = null)
        {
            if (!MapManager.WalkableCells.TryGetValue(mapId, out var cells) || cells.Count == 0) return cellId;
            var occupees = new HashSet<int>(prises);
            // Une seule fois par carte au chargement (38 744 groupes) : la liste est gardée tant que les cases de la carte ne changent pas.
            if (!_interieures.TryGetValue(mapId, out var memo) || !ReferenceEquals(memo.Cases, cells))
                _interieures[mapId] = memo = (cells, GetInnerWalkableCells(mapId));
            // D1b-214 : la liste gardée date du chargement, avant les PNJ et les passages : on les retire ici, à chaque fois.
            var libres = CasesLibresPourGroupes(mapId, memo.Interieures, occupees);
            if (libres.Count == 0) return CaseMarchablePourGroupe(mapId, cellId, occupees);
            return libres[(hasard ?? _rand).Next(libres.Count)];
        }

        public static List<int> GetInnerWalkableCells(long mapId)
        {
            if (!MapManager.WalkableCells.TryGetValue(mapId, out var cells) || cells.Count == 0)
            {
                return new List<int> { 288, 303, 312, 327, 344, 350 };
            }

            var cellSet = new HashSet<int>(cells);
            var innerCells = new List<int>();

            // Offsets for radius 1 and radius 2 surrounding cells (12 neighbor cells total)
            int[] radiusOffsets = new int[]
            {
                -14, 14, -1, 1,          // Radius 1
                -28, 28, -2, 2,          // Radius 2 orthogonal
                -15, -13, 13, 15         // Radius 2 diagonal
            };

            foreach (var cell in cells)
            {
                int row = cell / 14;
                int col = cell % 14;

                // Exclude map borders
                if (row < 8 || row > 28 || col < 2 || col > 11) continue;

                // Verify all 12 cells in a radius of 2 steps are 100% walkable
                bool allWalkable = true;
                foreach (int offset in radiusOffsets)
                {
                    if (!cellSet.Contains(cell + offset))
                    {
                        allWalkable = false;
                        break;
                    }
                }

                if (allWalkable)
                {
                    innerCells.Add(cell);
                }
            }

            // Si no hay ninguna casilla suficientemente interior, se conserva el antiguo repli
            // sur les cases marchables. Il faut le choisir AVANT de retirer les interactifs :
            // sinon, lorsque toutes les cases intérieures sont occupées, le repli remet exactement
            // les cases cliquables que l'on vient d'écarter.
            // D1b-214 : sans case intérieure, le repli écarte aussi le tour de la carte (les cases du bord changent de carte).
            var candidatas = innerCells.Count > 0 ? innerCells : SansLeBord(cells);

            // Y fuera las casillas que tienen algo encima que se pueda clicar. Un grupo plantado
            // sobre el zaap lo tapa: el clic se lo lleva el monstruo y ya no hay forma de viajar.
            // El veto de mapas ya deja fuera los 62 mapas de zaap enteros, pero las puertas, los
            // talleres y los recursos estan en mapas que no estan vetados y valen igual.
            // D1b-214 : la même règle écarte les PNJ (et leurs abords si la carte le permet) et les passages.
            return CasesLibresPourGroupes(mapId, candidatas);
        }

        /// <summary>
        /// Les cases où un groupe ne se pose jamais (D1b-214) : celle de chaque PNJ de la carte (au Cimetière d'Incarnam,
        /// un groupe de Chafers cachait Klasmor en 384), celle de chaque élément interactif et le départ de chaque
        /// passage vers une autre carte (porte, escalier, case au sol).
        /// </summary>
        internal static HashSet<int> CasesInterditesAuxGroupes(long mapId)
        {
            var interdites = new HashSet<int>();
            foreach (var pnj in Npcs.OnMap(mapId)) interdites.Add(pnj.Cell);
            foreach (var elemento in Interactives.ElementsOf(mapId))
                if (elemento.Cell != 0) interdites.Add(elemento.Cell);
            foreach (var passage in TeleportManager.On(mapId))
                if (passage.SourceCellId != 0) interdites.Add(passage.SourceCellId);
            return interdites;
        }

        /// <summary>Les cases à <c>monstres.ecart_pnj</c> pas ou moins d'un PNJ de la carte, sa case comprise (D1b-214).</summary>
        internal static HashSet<int> AbordsDesPnj(long mapId, int? ecart = null)
        {
            int rayon = ecart ?? EcartAutourDesPnj();
            var abords = new HashSet<int>();
            var pnjs = Npcs.OnMap(mapId);
            if (pnjs.Count == 0) return abords;
            for (int c = 0; c < Astresang.World.Maps.MapGeometry.MaxCells; c++)
                foreach (var pnj in pnjs)
                    if (Astresang.World.Maps.MapGeometry.Distance(c, pnj.Cell) <= rayon) { abords.Add(c); break; }
            return abords;
        }

        private static int EcartAutourDesPnj()
        {
            try { return (int)Math.Clamp(Reglages.ReglagesServeur.Entier(ReglagesMonstres.EcartPnj), 0, 3); }
            catch { return ReglagesMonstres.EcartPnjDeRepli; }
        }

        /// <summary>
        /// Les cases de <paramref name="cases"/> où un groupe peut aller (D1b-214) : ni interdite, ni prise ; loin des PNJ
        /// s'il en reste au moins une, sinon on garde les abords plutôt que de vider la carte.
        /// </summary>
        internal static List<int> CasesLibresPourGroupes(long mapId, IEnumerable<int> cases, ICollection<int>? prises = null)
        {
            var interdites = CasesInterditesAuxGroupes(mapId);
            var sures = cases.Where(c => !interdites.Contains(c) && (prises == null || !prises.Contains(c))).ToList();
            var abords = AbordsDesPnj(mapId);
            if (abords.Count == 0) return sures;
            var loin = sures.Where(c => !abords.Contains(c)).ToList();
            return loin.Count > 0 ? loin : sures;
        }

        /// <summary>Le dernier recours : la case marchable libre la plus proche, hors cases interdites (D1b-214).</summary>
        private static int CaseDeSecours(long mapId, int cellId, ICollection<int> prises)
        {
            var exclues = CasesInterditesAuxGroupes(mapId);
            exclues.UnionWith(prises);
            int libre = MapManager.GetNearestFreeWalkableCell(mapId, cellId, exclues);
            return libre != 0 ? libre : MapManager.GetNearestWalkableCell(mapId, cellId);
        }

        /// <summary>Les cases sans le tour de la carte (deux rangées en haut et en bas, une colonne de chaque côté) ; toutes si rien ne reste.</summary>
        private static List<int> SansLeBord(List<int> cells)
        {
            var dedans = cells.Where(c => c / 14 >= 2 && c / 14 <= 37 && c % 14 >= 1 && c % 14 <= 12).ToList();
            return dedans.Count > 0 ? dedans : new List<int>(cells);
        }

        /// <summary>
        /// Après le chargement des PNJ et des passages (D1b-214) : les groupes posés au démarrage l'ont été avant eux.
        /// Un groupe sur une case interdite change de case ; un groupe de la table posé aux abords d'un PNJ aussi, s'il
        /// reste une case plus loin. Les groupes écrits à la main gardent leurs abords. Rend le nombre de déplacés.
        /// </summary>
        public static int EcarterDesPnj(IEnumerable<long>? cartes = null)
        {
            int deplaces = 0;
            var seulement = cartes?.ToHashSet();
            lock (_candado)
            {
                foreach (var (mapId, groupes) in _mapMobs)
                {
                    if (groupes.Count == 0 || (seulement != null && !seulement.Contains(mapId))) continue;
                    var interdites = CasesInterditesAuxGroupes(mapId);
                    var abords = AbordsDesPnj(mapId);
                    foreach (var groupe in groupes)
                    {
                        bool ecrit = _ecrits.Contains(groupe.MobId);
                        bool surInterdite = interdites.Contains(groupe.CellId);
                        bool auxAbords = !ecrit && abords.Contains(groupe.CellId);
                        if (!surInterdite && !auxAbords) continue;
                        var autres = groupes.Where(g => g != groupe).Select(g => g.CellId).ToList();
                        int vers = ecrit
                            ? CaseMarchablePourGroupe(mapId, groupe.CellId, autres)
                            : CaseInterieurePourGroupe(mapId, groupe.CellId, autres);
                        if (vers == groupe.CellId || interdites.Contains(vers)) continue;
                        if (!surInterdite && abords.Contains(vers)) continue;
                        groupe.CellId = vers;
                        deplaces++;
                    }
                }
            }
            Console.WriteLine($"[Monstres] {deplaces} groupe(s) écarté(s) d'un PNJ, d'un interactif ou d'un passage (D1b-214).");
            return deplaces;
        }

        /// <summary>Tous les groupes posés, carte par carte, copiés sous le verrou (contrôles et tests, D1b-214).</summary>
        internal static List<(long Carte, MobGroup Groupe)> TousLesGroupes()
        {
            lock (_candado) return _mapMobs.SelectMany(kv => kv.Value.Select(g => (kv.Key, g))).ToList();
        }

        /// <summary>Les groupes écrits à la main (<c>AplicarLosEscritos</c>) : leur case est voulue, abords compris.</summary>
        private static readonly HashSet<long> _ecrits = new();

        /// <summary>
        /// Returns the MobGroup occupying the specified cell on the given map, or null if no mob is there.
        /// Uses a proximity check (±1 cell) to account for pathfinding rounding.
        /// </summary>
        public static MobGroup? GetMobAtCell(long mapId, int cellId)
        {
            lock (_candado)
            {
                if (!_mapMobs.TryGetValue(mapId, out var mobs)) return null;
                // Exact match first
                var exact = mobs.FirstOrDefault(m => m.CellId == cellId);
                if (exact != null) return exact;
                // Proximity check: adjacent cells (±1, ±14)
                return mobs.FirstOrDefault(m =>
                    Math.Abs(m.CellId - cellId) == 1 ||
                    Math.Abs(m.CellId - cellId) == 14);
            }
        }

        /// <summary>
        /// Un groupe qui a marché (errance, étape D1b-132). Faux s'il n'est plus là, plus sur la case d'où son chemin
        /// part, ou si un autre groupe a pris l'arrivée entre-temps.
        /// </summary>
        /// <remarks>D1b-243 : <paramref name="encorePermis"/> se revérifie sous le verrou, juste avant de poser (groupe entré en
        /// combat, joueur arrivé sur la case entre-temps).</remarks>
        internal static bool DeplacerGroupe(long mapId, long mobId, int de, int vers, int orientation, Func<bool>? encorePermis = null)
        {
            lock (_candado)
            {
                if (!_mapMobs.TryGetValue(mapId, out var mobs)) return false;
                var groupe = mobs.FirstOrDefault(m => m.MobId == mobId);
                if (groupe == null || groupe.CellId != de || mobs.Any(m => m.CellId == vers)) return false;
                if (encorePermis != null && !encorePermis()) return false;
                groupe.CellId = vers;
                groupe.Orientation = orientation;
                return true;
            }
        }

        /// <summary>
        /// Removes a mob group from the map after it is defeated in combat.
        /// </summary>
        public static void RemoveMobGroup(long mapId, long mobId)
        {
            lock (_candado)
            {
                if (_mapMobs.TryGetValue(mapId, out var mobs))
                {
                    mobs.RemoveAll(m => m.MobId == mobId);
                }
            }
        }

        /// <summary>La carte où le groupe est posé, ou null s'il n'est nulle part.</summary>
        public static long? CarteDuGroupe(long mobId)
        {
            lock (_candado)
            {
                foreach (var (carte, list) in _mapMobs)
                    if (list.Any(m => m.MobId == mobId)) return carte;
                return null;
            }
        }

        public static MobGroup? GetMobGroupById(long mobId)
        {
            lock (_candado)
            {
                foreach (var list in _mapMobs.Values)
                {
                    var found = list.FirstOrDefault(m => m.MobId == mobId);
                    if (found != null) return found;
                }
                return null;
            }
        }

        /// <summary>Cuantos grupos de monstruos hay puestos en todo el mundo. Lo pinta el servidor.</summary>
        public static int TotalGrupos
        {
            get
            {
                lock (_candado)
                {
                    int total = 0;
                    foreach (var lista in _mapMobs.Values) total += lista.Count;
                    return total;
                }
            }
        }

        /// <summary>En cuantos mapas hay grupos puestos.</summary>
        public static int MapasConGrupos
        {
            get { lock (_candado) { return _mapMobs.Count; } }
        }

        public static MonsterData? GetMonsterData(int monsterId)
        {
            return _monsters.TryGetValue(monsterId, out var data) ? data : null;
        }

        /// <summary>Tous les monstres connus, pour chercher un nom (<c>.chercher monstre</c>, étape DP-13b).</summary>
        public static IReadOnlyList<MonsterData> Monstres
        {
            get { lock (_candado) return _monsters.Values.ToList(); }
        }

        // ─── Les gestes du staff sur place (étape DP-13b) ─────────────────────────────────
        //
        // Poser un groupe sur sa case, vider une carte, la repeupler (cahier 5.4, « agir sur place »).
        // Rien de tout ça n'est durable : un redémarrage remet le monde comme la base le dit, et c'est
        // voulu (un groupe posé pour un événement n'a rien à faire là le lendemain). Ce qui doit durer
        // s'écrit dans content/monsters, comme avant.

        /// <summary>Le tranche d'ids des groupes posés par le staff, sous celle des missions (-4 000 000).</summary>
        private const long PrimerGrupoDelStaff = -5_000_000;
        private static long _siguienteDelStaff;

        /// <summary>Les cartes vidées par le staff : elles restent vides jusqu'à « .repeupler » ou au redémarrage.</summary>
        private static readonly HashSet<long> _vaciadosPorStaff = new();

        /// <summary>Ce que portait une carte avant d'être vidée, pour la repeupler à l'identique.</summary>
        private static readonly Dictionary<long, List<MobGroup>> _antesDeVaciar = new();

        /// <summary>Si ce groupe a été posé par un membre du staff (il ne revient pas une fois battu).</summary>
        public static bool EsDelStaff(long mobId) => mobId <= PrimerGrupoDelStaff && mobId > PrimerGrupoDelStaff - 1_000_000;

        /// <summary>Si le staff a vidé cette carte (et ne l'a pas encore repeuplée).</summary>
        public static bool VaciadoPorStaff(long mapId)
        {
            lock (_candado) return _vaciadosPorStaff.Contains(mapId);
        }

        /// <summary>
        /// Pose un groupe composé à la main sur une case précise : celle du membre du staff, en
        /// général. Jusqu'au sixième grade si le monstre l'a. Null si aucun monstre n'existe.
        /// </summary>
        public static MobGroup? PoserDelStaff(long mapId, int cellId, IEnumerable<(int Monstruo, int Grado)> miembros)
        {
            var quienes = Componer(miembros);
            if (quienes.Count == 0) return null;

            lock (_candado)
            {
                if (!_mapMobs.TryGetValue(mapId, out var mobs))
                {
                    mobs = new List<MobGroup>();
                    _mapMobs[mapId] = mobs;
                }

                var grupo = new MobGroup
                {
                    MobId = PrimerGrupoDelStaff - _siguienteDelStaff++,
                    CellId = cellId,
                    Members = quienes,
                };
                mobs.Add(grupo);
                AnnoncerGroupe(mapId);
                return grupo;
            }
        }

        /// <summary>
        /// Retire tous les groupes de la carte et la garde vide (sans ça, la carte se repeuplerait
        /// toute seule à la prochaine entrée : une carte sans groupe est prise pour une carte jamais
        /// peuplée). Rend les groupes retirés, pour les effacer de l'écran de ceux qui sont là.
        /// </summary>
        public static List<MobGroup> ViderDelStaff(long mapId)
        {
            lock (_candado)
            {
                var retirados = _mapMobs.TryGetValue(mapId, out var mobs) ? new List<MobGroup>(mobs) : new List<MobGroup>();
                // La première fois seulement : vider deux fois de suite ne doit pas oublier l'original.
                if (!_vaciadosPorStaff.Contains(mapId))
                    _antesDeVaciar[mapId] = retirados.Where(g => !EsDelStaff(g.MobId)).ToList();
                _mapMobs[mapId] = new List<MobGroup>();
                _vaciadosPorStaff.Add(mapId);
                return retirados;
            }
        }

        /// <summary>
        /// Repeuple la carte : retire ce qui y est, puis remet les groupes d'avant le « .vider » s'il
        /// y en a eu un, sinon des groupes neufs comme au premier passage (ceux de la sous-zone, ou la
        /// salle du donjon). Rend les groupes retirés et ceux posés.
        /// </summary>
        public static (List<MobGroup> Retirados, List<MobGroup> Puestos) RepoblarDelStaff(long mapId)
        {
            lock (_candado)
            {
                var retirados = _mapMobs.TryGetValue(mapId, out var mobs) ? new List<MobGroup>(mobs) : new List<MobGroup>();
                _vaciadosPorStaff.Remove(mapId);

                List<MobGroup> puestos;
                if (_antesDeVaciar.Remove(mapId, out var antes) && antes.Count > 0)
                {
                    // De nouveaux ids : un client qui a vu partir l'ancien groupe ne doit pas le confondre.
                    foreach (var g in antes) g.MobId = ActorIds.NuevoMonstruo();
                    puestos = antes;
                }
                else
                {
                    puestos = GenerateDynamicMobsForMap(mapId);
                }

                _mapMobs[mapId] = new List<MobGroup>(puestos);
                if (puestos.Count > 0) AnnoncerGroupe(mapId);
                return (retirados, puestos);
            }
        }
    }
}

