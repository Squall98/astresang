using Astresang.Launcher;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Astresang.World.Content;
using Microsoft.Data.Sqlite;

namespace Astresang.Server
{
    public class MapInfo
    {
        public long MapId { get; set; }
        public int PosX { get; set; }
        public int PosY { get; set; }
        public int SubAreaId { get; set; }
        public bool Outdoor { get; set; }
        public string Name { get; set; }
        public long Flags { get; set; }
    }

    public class MapScrollAction
    {
        public long MapId { get; set; }
        public long RightMapId { get; set; }
        public long BottomMapId { get; set; }
        public long LeftMapId { get; set; }
        public long TopMapId { get; set; }
    }

    public static class MapManager
    {
        public static Dictionary<long, MapInfo> Maps = new Dictionary<long, MapInfo>();

        /// <summary>¿Se han cargado ya las cartas? (étape D1a-44: sin ellas nada se puede validar).</summary>
        public static bool HayMapas => Maps.Count > 0;
        public static Dictionary<long, MapScrollAction> ScrollActions = new Dictionary<long, MapScrollAction>();
        public static Dictionary<long, List<int>> WalkableCells = new Dictionary<long, List<int>>();

        /// <summary>Cells that can be walked on during a fight (mov=1 and nonWalkableDuringFight=0).</summary>
        public static Dictionary<long, HashSet<int>> FightWalkableCells = new Dictionary<long, HashSet<int>>();

        /// <summary>Opaque cells (los=0): they break the line of sight of spells.</summary>
        public static Dictionary<long, HashSet<int>> LosBlockingCells = new Dictionary<long, HashSet<int>>();

        /// <summary>
        /// Toda la carta hors combat (mov=1, nonWalkableDuringRP=0), bordes incluidos. WalkableCells
        /// sigue recortada para colocar monstruos; esta es la que dice por dónde anda un jugador.
        /// </summary>
        public static Dictionary<long, HashSet<int>> RoleplayCells = new Dictionary<long, HashSet<int>>();

        /// <summary>
        /// Los cambios de casilla que ha hecho una persona, encima de los tres ficheros generados.
        /// </summary>
        /// <remarks>
        /// Sin esto el editor de casillas escribe un fichero que nadie lee. Los tres ficheros de
        /// datos/ los rehace tools/ cuando le da la gana, asi que un arreglo hecho ahi desaparece
        /// sin decir nada; por eso lo nuestro vive en content/maps/cells.json y son DELTAS -las
        /// casillas cambiadas, no las 560- y se ponen encima al arrancar.
        ///
        /// La mezcla la hace CellContent.Apply, que es el mismo metodo que usa el editor para
        /// pintar la vista previa. Dos implementaciones de esto se pondrian de acuerdo hasta el dia
        /// que alguien arreglara una.
        /// </remarks>
        private static void AplicarLasCasillasNuestras()
        {
            try
            {
                var nuestras = CellContent.Load(Paths.ContentFile(CellContent.AuthoredFile),
                                                mensaje => Console.WriteLine("[Cartes] " + mensaje));
                if (nuestras.Count == 0) return;

                // WalkableCells guarda listas y las otras dos conjuntos, asi que se pasa por
                // conjunto y se devuelve a lista solo lo que cambia.
                var pisables = new Dictionary<long, HashSet<int>>();
                foreach (var par in WalkableCells) pisables[par.Key] = new HashSet<int>(par.Value);

                CellContent.Apply(nuestras.Values, pisables, FightWalkableCells, LosBlockingCells);

                foreach (var par in pisables) WalkableCells[par.Key] = par.Value.ToList();

                // Lo pisable hecho a mano vale también para la lista completa.
                CellContent.Apply(nuestras.Values, RoleplayCells,
                                  new Dictionary<long, HashSet<int>>(), new Dictionary<long, HashSet<int>>());

                int mapas = nuestras.Values.Select(p => p.MapId).Distinct().Count();
                Console.WriteLine($"[Cartes] {nuestras.Count} case(s) modifiée(s) à la main sur {mapas} carte(s), " +
                                  "depuis content/maps/cells.json.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Cartes] Impossible d'appliquer les cases de content/ : {ex.Message}");
            }
        }

        /// <summary>map_marche_cells.json: carta -> 70 bytes en hexadecimal, un bit por casilla (560).</summary>
        private static void CargarCasillasDeMarcha()
        {
            string ruta = Paths.Resolve("map_marche_cells.json");
            if (!File.Exists(ruta))
            {
                Console.WriteLine($"[Cartes] {ruta} manque ; la marche est jugée avec les deux autres listes.");
                return;
            }
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ruta));
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (long.TryParse(prop.Name, out long mapa))
                        RoleplayCells[mapa] = DecodificarCasillas(prop.Value.GetString() ?? "");
                }
                Console.WriteLine($"[Cartes] Cases de marche complètes chargées pour {RoleplayCells.Count} cartes.");
            }
            catch (Exception ex)
            {
                RoleplayCells.Clear();
                Console.WriteLine($"[Cartes] Erreur de chargement de map_marche_cells.json : {ex.Message}");
            }
        }

        internal static HashSet<int> DecodificarCasillas(string hexa)
        {
            var casillas = new HashSet<int>();
            byte[] bits = Convert.FromHexString(hexa);
            for (int c = 0; c < bits.Length * 8; c++)
            {
                if ((bits[c >> 3] >> (c & 7) & 1) == 1) casillas.Add(c);
            }
            return casillas;
        }

        public static void Initialize()
        {
            try
            {
                Maps.Clear();
                ScrollActions.Clear();
                WalkableCells.Clear();
                RoleplayCells.Clear();
                FightWalkableCells.Clear();
                LosBlockingCells.Clear();

                // Fight data. map_walkable_cells.json is no use here: it trims the map borders on
                // purpose so that mobs can be placed in roleplay, and on top of that it says
                // nothing about which cells block sight. This other file comes from the same place
                // (the client bundles) but keeps the whole map and carries the `los` field.
                string fightJsonPath = Paths.FightCellsJson;
                if (File.Exists(fightJsonPath))
                {
                    try
                    {
                        using var fDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fightJsonPath));
                        foreach (var prop in fDoc.RootElement.EnumerateObject())
                        {
                            if (!long.TryParse(prop.Name, out long mId)) continue;

                            if (prop.Value.TryGetProperty("f", out var fArr))
                            {
                                var set = new HashSet<int>();
                                foreach (var e in fArr.EnumerateArray()) set.Add(e.GetInt32());
                                if (set.Count > 0) FightWalkableCells[mId] = set;
                            }
                            if (prop.Value.TryGetProperty("b", out var bArr))
                            {
                                var set = new HashSet<int>();
                                foreach (var e in bArr.EnumerateArray()) set.Add(e.GetInt32());
                                if (set.Count > 0) LosBlockingCells[mId] = set;
                            }
                        }
                        Console.WriteLine($"[Cartes] Données de combat chargées pour {FightWalkableCells.Count} cartes ({LosBlockingCells.Count} avec des cases opaques).");
                    }
                    catch (Exception fex)
                    {
                        Console.WriteLine($"[Cartes] Erreur de chargement de map_fight_cells.json : {fex.Message}");
                    }
                }
                else
                {
                    Console.WriteLine($"[Cartes] ATTENTION : {fightJsonPath} n'existe pas. Ni ligne de vue ni cases de marche en combat.");
                }

                string walkableJsonPath = Paths.WalkableCellsJson;
                if (File.Exists(walkableJsonPath))
                {
                    try
                    {
                        string json = File.ReadAllText(walkableJsonPath);
                        using var doc = System.Text.Json.JsonDocument.Parse(json);
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (long.TryParse(prop.Name, out long mId))
                            {
                                var cellList = new List<int>();
                                foreach (var elem in prop.Value.EnumerateArray())
                                {
                                    cellList.Add(elem.GetInt32());
                                }
                                if (cellList.Count > 0)
                                {
                                    WalkableCells[mId] = cellList;
                                }
                            }
                        }
                        Console.WriteLine($"[Cartes] Cases de marche chargées pour {WalkableCells.Count} cartes depuis map_walkable_cells.json.");
                    }
                    catch (Exception wex)
                    {
                        Console.WriteLine($"[Cartes] Erreur de chargement de map_walkable_cells.json : {wex.Message}");
                    }
                }

                CargarCasillasDeMarcha();
                AplicarLasCasillasNuestras();

                using (var connection = new SqliteConnection(DatabaseManager.WorldConnectionString))
                {
                    connection.Open();

                    // 1. Load Positions & Flags
                    var infoCommand = connection.CreateCommand();
                    infoCommand.CommandText = "SELECT p.MapId, p.PosX, p.PosY, p.SubAreaId, p.Outdoor, p.Name, t.Data FROM MapPositions p LEFT JOIN MapTemplates t ON p.MapId = t.Id;";
                    int infoCount = 0;
                    var sousZones = SousZonesDuClient.Lire(connection);
                    int sousZonesCorrigees = 0;
                    using (var reader = infoCommand.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            long mapId = reader.GetInt64(0);
                            // Étape D1a-75 : la sous-zone envoyée dans le jss doit exister dans le
                            // client, sinon MapInfoUI.SetInfoFromSubarea lève une NullReferenceException.
                            // (L'ancien « 444 -> 20663 » du dépôt d'origine visait un autre client :
                            // le 3.6.10.11 a 444 et pas 20663.)
                            int subAreaId = sousZones.Corriger(mapId, reader.GetInt32(3), out bool corrigee);
                            if (corrigee) sousZonesCorrigees++;

                            long flags = 0;
                            if (!reader.IsDBNull(6))
                            {
                                try
                                {
                                    using var tDoc = System.Text.Json.JsonDocument.Parse(reader.GetString(6));
                                    if (tDoc.RootElement.TryGetProperty("m_flags", out var fElem))
                                    {
                                        flags = fElem.GetInt64();
                                    }
                                }
                                catch { }
                            }

                            var info = new MapInfo
                            {
                                MapId = mapId,
                                PosX = reader.GetInt32(1),
                                PosY = reader.GetInt32(2),
                                SubAreaId = subAreaId,
                                Outdoor = reader.GetInt32(4) == 1,
                                Name = reader.IsDBNull(5) ? "" : reader.GetString(5),
                                Flags = flags
                            };
                            Maps[mapId] = info;
                            infoCount++;
                        }
                    }
                    Console.WriteLine($"[Cartes] {infoCount} fiches de carte (avec drapeaux) chargées depuis la base.");
                    if (sousZonesCorrigees > 0)
                        Console.WriteLine($"[Cartes] {sousZonesCorrigees} cartes avaient une sous-zone inconnue du client : " +
                                          "on envoie celle que le client leur donne (SubAreaTemplates).");

                    // 2. Load Scrolls
                    var scrollCommand = connection.CreateCommand();
                    scrollCommand.CommandText = "SELECT MapId, RightMapId, BottomMapId, LeftMapId, TopMapId FROM MapScrolls;";
                    int scrollCount = 0;
                    using (var reader = scrollCommand.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            long mapId = reader.GetInt64(0);
                            var action = new MapScrollAction
                            {
                                MapId = mapId,
                                RightMapId = reader.GetInt64(1),
                                BottomMapId = reader.GetInt64(2),
                                LeftMapId = reader.GetInt64(3),
                                TopMapId = reader.GetInt64(4)
                            };
                            ScrollActions[mapId] = action;
                            scrollCount++;
                        }
                    }
                    Console.WriteLine($"[Cartes] {scrollCount} fiches de passage de carte chargées depuis la base.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Cartes] Erreur de chargement des cartes depuis la base : {ex.Message}");
            }
        }

        public static MapInfo GetMapInfo(long mapId)
        {
            if (Maps.TryGetValue(mapId, out var info))
            {
                return info;
            }
            return null;
        }

        public static long ResolveArenaMapId(long roleplayMapId)
        {
            // Lo medido manda sobre la regla. Los kanojedos pelean en un mapa a 131.072 ids del
            // suyo, que ninguna diferencia pequeña encuentra, y la regla caía en «cualquiera de la
            // subárea» elegido por hash. Ver content/fights/arenas.json.
            long medida = Managers.MeasuredArenas.Of(roleplayMapId);
            if (medida != 0 && Maps.ContainsKey(medida)) return medida;

            if (!Maps.TryGetValue(roleplayMapId, out var info)) return roleplayMapId;

            // Do NOT return the roleplay map here for outdoor maps: the reference capture proves
            // the opposite. The Incarnam fight at (-2,-3) -- an OUTDOOR map with real coordinates,
            // 154010883 -- was fought in arena 153891076. Proof: 6 out of 6 fighter positions are
            // walkable in the arena and 0 out of 6 in the roleplay map. With the early return,
            // every open-air fight stayed on the roleplay map: no arena and therefore no scene
            // change and no music.

            var arenas = Maps.Values
                .Where(m => m.SubAreaId == info.SubAreaId
                         && m.PosX == 0 && m.PosY == 0
                         && m.Outdoor == true
                         && string.IsNullOrEmpty(m.Name)
                         && m.Flags == 69262589)
                .Select(m => m.MapId)
                .Where(id => WalkableCells.TryGetValue(id, out var c) && c.Count >= 40)
                .OrderBy(id => id)
                .ToList();

            if (arenas.Count == 0)
            {
                arenas = Maps.Values
                    .Where(m => m.SubAreaId == info.SubAreaId
                             && m.PosX == 0 && m.PosY == 0
                             && m.Flags == 69262589)
                    .Select(m => m.MapId)
                    .Where(id => WalkableCells.TryGetValue(id, out var c) && c.Count >= 40)
                    .OrderBy(id => id)
                    .ToList();
            }

            if (arenas.Count == 0) return roleplayMapId;

            // Pairing by a fixed id offset. There is no single rule for the whole game, but within
            // a given zone the arena id is the roleplay map id plus a small, constant offset.
            // Verified against real data:
            //   Astrub City (y=-18): 191102978 -> 191102984, 191104002 -> 191104008,
            //                        191105026 -> 191105032, 191106050 -> 191106056   (+6)
            //   Tutorial maps                                                          (+4)
            // We try the small offsets in order and keep the first one that lands on a valid arena
            // in the same subarea.
            foreach (int delta in new[] { 4, 6, 2, 8, 10, 12, 14, 16 })
            {
                if (arenas.Contains(roleplayMapId + delta))
                {
                    return roleplayMapId + delta;
                }
            }

            // No recognizable offset: deterministic assignment so that at least the same map
            // always ends up using the same arena.
            return arenas[(int)(Math.Abs(roleplayMapId) % arenas.Count)];
        }

        /// <summary>Cells walkable during a fight; falls back to the roleplay ones when there is no data.</summary>
        public static HashSet<int> GetFightWalkable(long mapId)
        {
            if (FightWalkableCells.TryGetValue(mapId, out var set)) return set;
            if (WalkableCells.TryGetValue(mapId, out var list)) return new HashSet<int>(list);
            return null;
        }

        /// <summary>Cells that break the line of sight; empty if the map has none.</summary>
        public static HashSet<int> GetLosBlockers(long mapId)
            => LosBlockingCells.TryGetValue(mapId, out var set) ? set : null;

        /// <summary>
        /// Whether you can walk from one map straight into the other.
        /// </summary>
        /// <remarks>
        /// Nobody asked this before, and that was the hole: the map-change request carries the
        /// destination the CLIENT wants, and the server wrote it into the session and saved it to
        /// the database without ever asking whether the two maps touch. One edited packet put a
        /// character on any of the 15,360 maps in the game -- past a zaap they had not unlocked,
        /// inside a dungeon, on top of somebody else -- and the world had no way to notice, because
        /// from that point on the session genuinely believed it was there.
        ///
        /// The four neighbours come from MapScrolls, which is the game's own answer to this
        /// question. Measured before trusting it: 15,360 maps with a position, 17,353 scroll rows,
        /// and <b>zero</b> maps without one, so refusing what is not a neighbour cannot strand
        /// anybody on a map the data forgot about.
        ///
        /// This is only about walking off an edge. Zaaps, doors and teleports arrive by other
        /// routes and answer to their own rules.
        /// </remarks>
        public static bool IsNeighbour(long fromMapId, long toMapId)
        {
            if (toMapId <= 0 || fromMapId == toMapId) return false;
            if (!ScrollActions.TryGetValue(fromMapId, out var scroll) || scroll == null) return false;

            return scroll.RightMapId == toMapId
                || scroll.BottomMapId == toMapId
                || scroll.LeftMapId == toMapId
                || scroll.TopMapId == toMapId;
        }

        /// <summary>
        /// La case où se pose un joueur qui arrive sur <paramref name="mapId"/> par un bord : la case
        /// d'en face (<paramref name="arrival"/>, calculée par WorldMoveHandler) si l'on peut s'y tenir
        /// hors combat, sinon la plus proche qui le permet. -1 si la carte n'a pas sa liste complète.
        /// </summary>
        /// <remarks>
        /// Étape D1b-52. Avant, la case d'en face était jugée sur les cases DE COMBAT, puis remplacée
        /// par la plus proche de la liste rognée des bords (WalkableCells) : sur 138762, la case 195
        /// (bord droit, marchable hors combat, pas en combat) devenait 193, dans une autre partie de
        /// la carte, et la porte 437328 (case 138), dans la petite partie collée au bord, n'était
        /// joignable par personne. Mesuré sur les 3 716 portes actives : seule celle-ci change, de
        /// injoignable à joignable ; aucune ne devient injoignable.
        /// </remarks>
        public static int LandingCell(long mapId, int arrival)
        {
            if (!RoleplayCells.TryGetValue(mapId, out var full) || full.Count == 0) return -1;
            if (full.Contains(arrival)) return arrival;
            return NearestOf(full, arrival);
        }

        /// <summary>
        /// La case enregistrée d'un personnage, vérifiée au chargement : gardée si l'on peut s'y tenir hors combat, sinon
        /// la plus proche qui le permet.
        /// </summary>
        /// <remarks>
        /// Étape D1b-199 : le contrôle ne lisait que la liste rognée des bords (WalkableCells, faite pour placer les
        /// monstres). Entré par le bord bas sur 153881601, case 22 (marchable hors combat), le joueur était déplacé à
        /// la 92 en revenant, et le journal disait la 22 non marchable. Même juge que la marche (ControleMarche) et
        /// que l'arrivée par un bord (LandingCell) ; sans liste complète pour la carte, comme avant.
        /// </remarks>
        public static int CaseAuChargement(long mapId, int cellId)
        {
            if (RoleplayCells.TryGetValue(mapId, out var full) && full.Count > 0)
                return full.Contains(cellId) ? cellId : LandingCell(mapId, cellId);
            if (WalkableCells.Count == 0 || IsCellWalkable(mapId, cellId)) return cellId;
            return GetNearestWalkableCell(mapId, cellId);
        }

        private const int MapWidth = 14;
        private const int MapCells = 560;

        private static int NearestOf(IEnumerable<int> cells, int target)
        {
            int best = -1;
            double bestDistance = double.MaxValue;
            int tr = target / MapWidth, tc = target % MapWidth;
            foreach (int c in cells.OrderBy(c => c))
            {
                if (c == target) return c;
                double d = Math.Pow(c / MapWidth - tr, 2) + Math.Pow(c % MapWidth - tc, 2);
                if (d < bestDistance) { bestDistance = d; best = c; }
            }
            return best < 0 ? target : best;
        }

        public static MapScrollAction GetScrollAction(long mapId)
        {
            if (ScrollActions.TryGetValue(mapId, out var action))
            {
                return action;
            }
            return null;
        }

        public static bool IsCellWalkable(long mapId, int cellId)
        {
            if (WalkableCells.TryGetValue(mapId, out var cells))
            {
                return cells.Contains(cellId);
            }
            return true;
        }

        public static int GetNearestWalkableCell(long mapId, int targetCellId)
        {
            if (!WalkableCells.TryGetValue(mapId, out var cells) || cells.Count == 0)
            {
                int roleplayCell = LandingCell(mapId, targetCellId);
                return roleplayCell >= 0 ? roleplayCell : targetCellId;
            }
            if (cells.Contains(targetCellId))
            {
                return targetCellId;
            }

            int targetRow = targetCellId / 14;
            int targetCol = targetCellId % 14;

            int bestCell = cells[0];
            double minDistance = double.MaxValue;

            foreach (var cell in cells)
            {
                int r = cell / 14;
                int c = cell % 14;
                double dist = Math.Pow(r - targetRow, 2) + Math.Pow(c - targetCol, 2);
                if (dist < minDistance)
                {
                    minDistance = dist;
                    bestCell = cell;
                }
            }
            return bestCell;
        }

        /// <summary>
        /// La case de marche libre la plus proche de la cible, ou 0 quand toutes sont prises
        /// (étape D1b-110). Même choix que <see cref="GetNearestWalkableCell"/> tant que celle-là est
        /// libre ; sinon la suivante, au lieu de rendre une case occupée.
        /// </summary>
        /// <remarks>
        /// Sur la carte 234751496 (Une petite démangeaison) les 52 cases de marche sont toutes en bas :
        /// chaque case visée autour du centre tombait sur 366, celle où .teleport pose le joueur, et le
        /// PNJ du combat n'était jamais posé.
        /// </remarks>
        public static int GetNearestFreeWalkableCell(long mapId, int targetCellId, ICollection<int> taken)
        {
            if (!WalkableCells.TryGetValue(mapId, out var cells) || cells.Count == 0)
            {
                return taken.Contains(targetCellId) ? 0 : targetCellId;
            }

            int targetRow = targetCellId / 14;
            int targetCol = targetCellId % 14;
            int bestCell = 0;
            double minDistance = double.MaxValue;
            foreach (var cell in cells)
            {
                if (cell == 0 || taken.Contains(cell)) continue;
                if (cell == targetCellId) return cell;
                double dist = Math.Pow(cell / 14 - targetRow, 2) + Math.Pow(cell % 14 - targetCol, 2);
                if (dist < minDistance)
                {
                    minDistance = dist;
                    bestCell = cell;
                }
            }
            return bestCell;
        }
    }
}
