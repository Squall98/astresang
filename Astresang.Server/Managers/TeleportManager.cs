using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

using Astresang.World.Content;
using Astresang.World.Maps;

namespace Astresang.Server.Managers
{
    /// <summary>Un paso instantáneo de un mapa a otro, colgado de un elemento del mapa.</summary>
    public sealed class InteractiveTeleport
    {
        public long SourceMapId { get; init; }
        public int ElementId { get; init; }
        public int SourceCellId { get; init; }
        public int GfxId { get; init; }
        public int InteractiveType { get; init; }
        public int SkillId { get; init; }
        public long DestinationMapId { get; init; }
        public int DestinationCellId { get; init; }
        public string SourceVersion { get; init; } = "";
        public string Confidence { get; init; } = "";

        /// <summary>
        /// Étape D1b-256 : la condition du graphe du client qui garde ce passage (vide : aucune). Jugée à chaque passage
        /// par <see cref="TeleportManager.PassageOuvert"/> ; une condition pas toute lue ferme le passage.
        /// </summary>
        public string Criterion { get; init; } = "";

        /// <summary>Étape D1b-256 : un élément qui mène à une carte par compétence (ascenseur, salle des arènes).</summary>
        public bool ParCompetence { get; init; }
    }

    /// <summary>
    /// Importe, valide et indexe les passages extraits des clients 3.6 et 2.73.
    /// SQLite sert de cache. Les maisons suivent leur propre protocole dans <see cref="Houses"/>.
    /// </summary>
    public static partial class TeleportManager
    {
        public const int UseSkill = 114;
        public const int ExitSkill = 339;
        private const string RetiredSourceVersion = "Giny-2.68";
        /// <summary>Type de repli pour les routes dont la source ne fournit aucune mesure.</summary>
        public const int GenericTeleportType = 0;
        /// <summary>
        /// Le 3e catalogue (étape D1b-132, lot J08) : les passages sans condition du graphe du monde du client
        /// 3.6.10.11 (<c>world-graph.asset</c>), que les deux autres ne connaissent pas. Il passe en dernier : il ne
        /// remplace aucune route. Sa liste <c>floors</c> porte les cases au sol sans élément.
        /// </summary>
        internal const string ClientGraphFile = "interactive_teleports_worldgraph_3.6.10.11.json";
        private static IReadOnlyDictionary<(long MapId, int ElementId), InteractiveTeleport> _byElement =
            new Dictionary<(long, int), InteractiveTeleport>();
        private static IReadOnlyDictionary<long, IReadOnlyList<InteractiveTeleport>> _byMap =
            new Dictionary<long, IReadOnlyList<InteractiveTeleport>>();
        private static IReadOnlyDictionary<(long MapId, int CellId), InteractiveTeleport> _byCell =
            new Dictionary<(long, int), InteractiveTeleport>();

        public static int Count => _byElement.Count;
        public static IEnumerable<InteractiveTeleport> All => _byElement.Values;

        public static void Initialize()
        {
            ImportIfAvailable();
            LoadFromDatabase();
            // L'indice par case détecte les doublons et sert aussi aux passages au sol. Ceux-ci
            // sont déclenchés après la confirmation du dernier jrw, tout en répondant toujours au
            // jqi : les sorties normales par le bord conservent ainsi leur échange jsq/jqk.
            Console.WriteLine($"[Téléportation] {_byElement.Count} trajets chargés, sur " +
                              $"{_byMap.Count} cartes.");
        }

        public static bool TryGet(long mapId, int elementId, out InteractiveTeleport route)
            => _byElement.TryGetValue((mapId, elementId), out route!);

        public static bool TryGetCellTrigger(long mapId, int cellId, out InteractiveTeleport route)
            => _byCell.TryGetValue((mapId, cellId), out route!);

        public static IReadOnlyList<InteractiveTeleport> On(long mapId)
            => _byMap.TryGetValue(mapId, out var routes)
                ? routes
                : Array.Empty<InteractiveTeleport>();

        private sealed class ImportRow
        {
            public required InteractiveTeleport Route { get; init; }
            public bool RequestedEnabled { get; init; }
            public bool Enabled { get; set; }
            public string ValidationStatus { get; set; } = "pending";
        }

        /// <summary>
        /// Importe le client 3.6 en priorité, puis les passages valides du graphe 2.73.
        /// Les routes rejetées conservent leur motif dans ValidationStatus.
        /// </summary>
        private static void ImportIfAvailable()
        {
            // Sin las cartas cargadas, Validate da «missing-destination-map» a TODAS las rutas y la
            // tabla se reescribía entera con Enabled = 0 (étape D1a-44). Lo hacía cualquier llamada
            // sin el arranque completo -- las pruebas de los sueños, por ejemplo -- y, lanzadas en
            // la copia principal, en la base de verdad. Sin cartas no se valida nada: se deja SQLite.
            if (!MapManager.HayMapas)
            {
                Console.WriteLine("[Téléportation] Aucune carte chargée : pas de réimport, SQLite est conservé.");
                return;
            }

            var catalogos = new (string Ruta, string Nombre, bool ClienteActual)[]
            {
                (Paths.InteractiveTeleportsJson, "client 3.6.10.11", true),
                (Paths.WorldGraphTeleportsJson, "graphe 2.73", false),
                // Étape D1b-132 : les passages du graphe du client 3.6 complètent ce que le catalogue n'a pas.
                (Paths.Resolve(ClientGraphFile), "graphe du client 3.6", false),
            };

            var rows = new List<ImportRow>();
            int housesSkipped = 0;

            try
            {
                foreach (var (ruta, nombre, clienteActual) in catalogos)
                {
                    if (!File.Exists(ruta))
                    {
                        Console.WriteLine($"[Téléportation] Le catalogue de {nombre} manque ({ruta}).");
                        continue;
                    }

                    using var document = JsonDocument.Parse(File.ReadAllText(ruta));
                    JsonElement root = document.RootElement;
                    if (!root.TryGetProperty("schemaVersion", out var schema) || schema.GetInt32() != 1)
                        throw new InvalidOperationException($"{nombre}: schemaVersion distinto de 1.");
                    if (!root.TryGetProperty("routes", out var routes) || routes.ValueKind != JsonValueKind.Array)
                        throw new InvalidOperationException($"{nombre}: la propiedad routes no es una lista.");

                    int leidas = 0;
                    foreach (var entry in routes.EnumerateArray())
                    {
                        var route = Read(entry, clienteActual);
                        if (IsHouse(route.SourceMapId, route.ElementId))
                        {
                            housesSkipped++;
                            continue;
                        }
                        rows.Add(new ImportRow
                        {
                            Route = route,
                            RequestedEnabled = entry.TryGetProperty("enabled", out var enabled) && enabled.GetBoolean()
                        });
                        leidas++;
                    }
                    Console.WriteLine($"[Téléportation] Catalogue de {nombre} : {leidas} trajets lus.");
                }

                if (rows.Count == 0)
                {
                    Console.WriteLine("[Téléportation] Aucun catalogue ; celui de SQLite est conservé.");
                    return;
                }

                // Dos destinos para el mismo elemento dentro del MISMO catálogo: no se puede elegir
                // por nosotros, así que no se activa ninguno.
                var ambiguous = rows
                    .Where(x => x.RequestedEnabled)
                    .GroupBy(x => (x.Route.SourceMapId, x.Route.ElementId, x.Route.SourceVersion))
                    .Where(x => x.Count() > 1)
                    .Select(x => x.Key)
                    .ToHashSet();

                // Lo que ya se ha activado, para que el segundo catálogo no pise al primero. Se
                // vigilan las dos claves: el elemento, y la casilla —dos pasos en la misma casilla
                // dejarían el índice por casilla sin saber a cuál ir—.
                var elementoTomado = new HashSet<(long, int)>();
                var celdaTomada = new HashSet<(long, int)>();

                int enabledCount = 0;
                foreach (var row in rows)
                {
                    var errors = Validate(row.Route);

                    if (!row.RequestedEnabled &&
                        string.Equals(row.Route.Confidence, "ambiguous", StringComparison.OrdinalIgnoreCase))
                        errors.Add("ambiguous-source");
                    if (ambiguous.Contains((row.Route.SourceMapId, row.Route.ElementId, row.Route.SourceVersion)))
                        errors.Add("ambiguous-source");

                    var porElemento = (row.Route.SourceMapId, row.Route.ElementId);
                    var porCelda = (row.Route.SourceMapId, row.Route.SourceCellId);
                    if (row.RequestedEnabled && errors.Count == 0)
                    {
                        if (elementoTomado.Contains(porElemento)) errors.Add("already-covered");
                        else if (celdaTomada.Contains(porCelda)) errors.Add("duplicate-source-cell");
                    }

                    row.Enabled = row.RequestedEnabled && errors.Count == 0;
                    row.ValidationStatus = errors.Count == 0 ? "ok" : string.Join(",", errors);
                    if (row.Enabled)
                    {
                        elementoTomado.Add(porElemento);
                        celdaTomada.Add(porCelda);
                        enabledCount++;
                    }
                }

                // Les deux clients peuvent donner le même trajet et la même arrivée. SQLite
                // n'accepte qu'une ligne pour cette clé, indépendamment de la provenance.
                var distinct = rows.GroupBy(row => (row.Route.SourceMapId, row.Route.ElementId,
                                                    row.Route.DestinationMapId, row.Route.DestinationCellId))
                                   .Select(group => group.FirstOrDefault(row => row.Enabled) ?? group.First())
                                   .ToArray();
                ReplaceDatabase(distinct);
                Console.WriteLine($"[Téléportation] {distinct.Length} trajets importés, {enabledCount} actifs, " +
                                  $"{housesSkipped} maisons ignorées.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Téléportation] Import annulé ; SQLite est conservé : {ex.Message}");
            }
        }

        private static InteractiveTeleport Read(JsonElement entry, bool currentClient)
        {
            long sourceMapId = entry.GetProperty("sourceMapId").GetInt64();
            long destinationMapId = entry.GetProperty("destinationMapId").GetInt64();
            int elementId = entry.GetProperty("elementId").GetInt32();
            int gfx = entry.GetProperty("gfxId").GetInt32();
            int sourceCell = entry.GetProperty("sourceCellId").GetInt32();
            int type = ReadInteractiveType(entry);
            if (currentClient)
            {
                // Le référentiel serveur replace certains éléments que Unity positionne sur 559.
                // Leur identité et leur dessin doivent toujours correspondre pour adopter cette case.
                if (sourceCell == MapGeometry.MaxCells - 1)
                {
                    var element = Interactives.ByElementId(sourceMapId, elementId);
                    if (element.Id != 0 && element.Gfx == gfx)
                        sourceCell = element.Cell;
                }
                // Le bundle donne un type de dessin Unity. Les types réseau sont mesurés par gfx.
                type = Interactives.TypeOfGfx(gfx);
            }

            return new InteractiveTeleport
            {
                SourceMapId = sourceMapId,
                ElementId = elementId,
                SourceCellId = sourceCell,
                GfxId = gfx,
                InteractiveType = type,
                SkillId = entry.GetProperty("skillId").GetInt32(),
                DestinationMapId = destinationMapId,
                DestinationCellId = entry.GetProperty("destinationCellId").GetInt32(),
                SourceVersion = entry.TryGetProperty("sourceVersion", out var source) ? source.GetString() ?? "" : "",
                Confidence = entry.TryGetProperty("confidence", out var confidence) ? confidence.GetString() ?? "" : ""
            };
        }

        internal static int ReadInteractiveType(JsonElement entry)
        {
            if (!entry.TryGetProperty("interactiveType", out var type) ||
                type.ValueKind != JsonValueKind.Number || !type.TryGetInt32(out int measured))
            {
                return GenericTeleportType;
            }
            return measured;
        }

        internal static bool IsTeleportSkill(int skill)
            => skill is UseSkill or ExitSkill or TeleportContent.DefaultSkill;

        private static List<string> Validate(InteractiveTeleport route)
        {
            var errors = new List<string>();
            if (route.SourceMapId <= 0 || route.DestinationMapId <= 0) errors.Add("invalid-map");
            if (route.ElementId <= 0) errors.Add("invalid-element");
            if (route.DestinationCellId < 0 || route.DestinationCellId > 559) errors.Add("invalid-cell");
            // -1 est un type proto valide et mesuré : sur le fil il devient ulong.MaxValue.
            // Les valeurs positives viennent également des captures (portes, transports, etc.).
            if (route.InteractiveType < -1) errors.Add("invalid-type");
            if (!IsTeleportSkill(route.SkillId)) errors.Add("unexpected-skill");
            if (IsReservedInteractive(route.SourceMapId, route.ElementId))
                errors.Add("reserved-interactive");

            var element = Interactives.ByElementId(route.SourceMapId, route.ElementId);
            if (element.Id == 0) errors.Add("missing-source-element");
            else
            {
                if (element.Cell != route.SourceCellId) errors.Add("source-cell-mismatch");
                if (element.Gfx != route.GfxId) errors.Add("gfx-mismatch");
            }
            CheckMaps(route, errors);
            return errors;
        }

        /// <summary>
        /// Les compétences d'un passage : 114, 339 (sortie), et 184, celle que le graphe du client donne à ses
        /// portes et que portent les passages posés à la main (TeleportContent.DefaultSkill).
        /// </summary>
        internal static bool EstCompetenceDePassage(int skill) => IsTeleportSkill(skill);

        /// <summary>
        /// Les deux cartes d'un passage doivent exister dans le monde chargé.
        /// </summary>
        /// <remarks>
        /// Étape D1b-52 : seule l'arrivée était vérifiée. Trois passages partaient d'une carte sans
        /// position ni gabarit (78905344, 78909440, 125567489) : actifs dans la table, mais personne
        /// ne peut y être (toutes les portes qui y mènent sont refusées pour « missing-destination-map »,
        /// et .teleport ne la connaît pas). Le bot les trouvait en « téléportation impossible ».
        /// </remarks>
        internal static void CheckMaps(InteractiveTeleport route, List<string> errors)
        {
            if (MapManager.GetMapInfo(route.SourceMapId) == null) errors.Add("missing-source-map");
            if (MapManager.GetMapInfo(route.DestinationMapId) == null) errors.Add("missing-destination-map");
        }

        private static bool IsHouse(long mapId, int elementId)
        {
            if (Houses.TryGetDoor(mapId, elementId, out _)) return true;
            return Houses.TryGetExit(mapId, out var exit) && exit.ElementId == elementId;
        }

        /// <summary>
        /// Les interactifs avec leur propre protocole restent gérés par leur module.
        /// </summary>
        private static bool IsReservedInteractive(long mapId, int elementId)
        {
            if (IsHouse(mapId, elementId)) return true;
            if (Workshops.TryGetPlaced(mapId, elementId, out _)) return true;
            if (Resources.Is(mapId, elementId)) return true;
            foreach (var element in Interactives.ZaapElements(mapId))
                if (element.Id == elementId) return true;
            if (Merkasako.ChestOf(mapId).Id == elementId) return true;
            if (Lottery.Of(mapId).Id == elementId) return true;
            foreach (var element in Zaapis.ElementsOn(mapId))
                if (element.Id == elementId) return true;
            foreach (var element in Bins.On(mapId))
                if (element.Id == elementId) return true;
            return false;
        }

        private static void ReplaceDatabase(IReadOnlyList<ImportRow> rows)
        {
            using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using (var clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM InteractiveTeleports;";
                clear.ExecuteNonQuery();
            }

            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = @"
                INSERT INTO InteractiveTeleports
                    (SourceMapId,ElementId,SourceCellId,GfxId,InteractiveType,SkillId,
                     DestinationMapId,DestinationCellId,SourceVersion,Confidence,ValidationStatus,Enabled)
                VALUES
                    ($source,$element,$sourceCell,$gfx,$type,$skill,
                     $destination,$destinationCell,$version,$confidence,$status,$enabled);";
            foreach (string name in new[] { "$source", "$element", "$sourceCell", "$gfx", "$type", "$skill",
                                             "$destination", "$destinationCell", "$version", "$confidence",
                                             "$status", "$enabled" })
                insert.Parameters.Add(new SqliteParameter(name, null));

            foreach (var row in rows)
            {
                var route = row.Route;
                insert.Parameters["$source"].Value = route.SourceMapId;
                insert.Parameters["$element"].Value = route.ElementId;
                insert.Parameters["$sourceCell"].Value = route.SourceCellId;
                insert.Parameters["$gfx"].Value = route.GfxId;
                insert.Parameters["$type"].Value = route.InteractiveType;
                insert.Parameters["$skill"].Value = route.SkillId;
                insert.Parameters["$destination"].Value = route.DestinationMapId;
                insert.Parameters["$destinationCell"].Value = route.DestinationCellId;
                insert.Parameters["$version"].Value = route.SourceVersion;
                insert.Parameters["$confidence"].Value = route.Confidence;
                insert.Parameters["$status"].Value = row.ValidationStatus;
                insert.Parameters["$enabled"].Value = row.Enabled ? 1 : 0;
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        private static void LoadFromDatabase()
        {
            var byElement = new Dictionary<(long, int), InteractiveTeleport>();
            var byMap = new Dictionary<long, List<InteractiveTeleport>>();
            var byCell = new Dictionary<(long, int), InteractiveTeleport>();
            using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT SourceMapId,ElementId,SourceCellId,GfxId,InteractiveType,SkillId,
                       DestinationMapId,DestinationCellId,SourceVersion,Confidence
                FROM InteractiveTeleports WHERE Enabled=1 AND SourceVersion<>$retired
                ORDER BY SourceMapId,ElementId;";
            command.Parameters.AddWithValue("$retired", RetiredSourceVersion);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var route = new InteractiveTeleport
                {
                    SourceMapId = reader.GetInt64(0), ElementId = reader.GetInt32(1),
                    SourceCellId = reader.GetInt32(2), GfxId = reader.GetInt32(3),
                    InteractiveType = reader.GetInt32(4), SkillId = reader.GetInt32(5),
                    DestinationMapId = reader.GetInt64(6), DestinationCellId = reader.GetInt32(7),
                    SourceVersion = reader.GetString(8), Confidence = reader.GetString(9)
                };
                if (!byElement.TryAdd((route.SourceMapId, route.ElementId), route))
                    throw new InvalidOperationException(
                        $"Dos teletransportes activos para {route.SourceMapId}/{route.ElementId}.");
                if (!byMap.TryGetValue(route.SourceMapId, out var list))
                    byMap.Add(route.SourceMapId, list = new List<InteractiveTeleport>());
                list.Add(route);
                if (!byCell.TryAdd((route.SourceMapId, route.SourceCellId), route))
                    throw new InvalidOperationException(
                        $"Dos rutas Teleport para {route.SourceMapId}/{route.SourceCellId}.");
            }

            AplicarLosNuestros(byElement, byMap, byCell);
            AplicarLosParcours(byElement, byMap, byCell);
            AppliquerLesPassagesAuSol(byCell);
            // Étape D1b-256 : après tout le reste, sans rien prendre à personne (passages au sol de D1b-132 compris).
            var parCompetence = new Dictionary<(long, int, int), InteractiveTeleport>();
            AppliquerLesSupplements(byElement, byMap, byCell, parCompetence);
            _parCompetence = parCompetence;

            _byElement = byElement;
            _byMap = byMap.ToDictionary(x => x.Key, x => (IReadOnlyList<InteractiveTeleport>)x.Value);
            _byCell = byCell;
        }

        /// <summary>
        /// Les cases au sol du graphe du client qui n'ont pas d'élément (étape D1b-132) : rien à déclarer au jeu,
        /// elles n'entrent que dans l'index par case, et seulement là où rien n'est déjà posé.
        /// </summary>
        private static void AppliquerLesPassagesAuSol(Dictionary<(long, int), InteractiveTeleport> byCell)
        {
            string fichier = Paths.Resolve(ClientGraphFile);
            if (!MapManager.HayMapas || !File.Exists(fichier)) return;

            try
            {
                int poses = 0;
                using var document = JsonDocument.Parse(File.ReadAllText(fichier));
                foreach (var passage in LireLesPassagesAuSol(document.RootElement))
                {
                    var erreurs = new List<string>();
                    CheckMaps(passage, erreurs);
                    if (erreurs.Count == 0 && byCell.TryAdd((passage.SourceMapId, passage.SourceCellId), passage)) poses++;
                }
                Console.WriteLine($"[Téléportation] {poses} passages au sol du graphe du client.");
            }
            catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException or InvalidOperationException)
            {
                Console.WriteLine($"[Téléportation] Passages au sol ignorés ({fichier}) : {ex.Message}");
            }
        }

        /// <summary>La liste <c>floors</c> du catalogue, sans les cases hors de la carte.</summary>
        internal static List<InteractiveTeleport> LireLesPassagesAuSol(JsonElement racine)
        {
            var passages = new List<InteractiveTeleport>();
            if (!racine.TryGetProperty("floors", out var liste) || liste.ValueKind != JsonValueKind.Array) return passages;

            foreach (var ligne in liste.EnumerateArray())
            {
                var passage = new InteractiveTeleport
                {
                    SourceMapId = ligne.GetProperty("sourceMapId").GetInt64(),
                    SourceCellId = ligne.GetProperty("sourceCellId").GetInt32(),
                    DestinationMapId = ligne.GetProperty("destinationMapId").GetInt64(),
                    DestinationCellId = ligne.GetProperty("destinationCellId").GetInt32(),
                    SkillId = UseSkill,
                    SourceVersion = "graphe au sol",
                    Confidence = "reverse-element-approx",
                };
                if (!Astresang.World.Maps.MapGeometry.IsValid(passage.SourceCellId) ||
                    !Astresang.World.Maps.MapGeometry.IsValid(passage.DestinationCellId)) continue;
                passages.Add(passage);
            }
            return passages;
        }

        /// <summary>
        /// Les passages des donjons à mécanique (étape D1a-38, <see cref="Parcours"/>). Un passage au
        /// sol (un trou) n'a pas d'élément à déclarer au jeu : il n'entre que dans l'index par case.
        /// </summary>
        private static void AplicarLosParcours(Dictionary<(long, int), InteractiveTeleport> byElement,
                                               Dictionary<long, List<InteractiveTeleport>> byMap,
                                               Dictionary<(long, int), InteractiveTeleport> byCell)
        {
            foreach (var passage in Parcours.Passages)
            {
                var ruta = new InteractiveTeleport
                {
                    SourceMapId = passage.Carte,
                    ElementId = passage.Element,
                    SourceCellId = passage.Case,
                    GfxId = passage.Gfx,
                    InteractiveType = Astresang.World.Content.TeleportContent.DefaultType,
                    SkillId = Astresang.World.Content.TeleportContent.DefaultSkill,
                    DestinationMapId = passage.Vers,
                    DestinationCellId = passage.CaseVers,
                    SourceVersion = "parcours",
                    Confidence = "authored",
                };

                byCell[(ruta.SourceMapId, ruta.SourceCellId)] = ruta;
                if (passage.AuSol) continue;

                byElement[(ruta.SourceMapId, ruta.ElementId)] = ruta;
                if (!byMap.TryGetValue(ruta.SourceMapId, out var lista))
                    byMap.Add(ruta.SourceMapId, lista = new List<InteractiveTeleport>());
                lista.RemoveAll(r => r.ElementId == ruta.ElementId);
                lista.Add(ruta);
            }
        }

        /// <summary>
        /// Los pasajes que ha decidido una persona, encima de los 3.815 extraidos.
        /// </summary>
        /// <remarks>
        /// Sin esto el editor escribe un fichero que nadie lee. La tabla InteractiveTeleports se
        /// reconstruye cada vez que se rehace world.db, asi que un pasaje anadido ahi desaparece
        /// en la siguiente regeneracion sin decir nada; por eso lo nuestro vive en
        /// content/interactives/teleports.json y se pone ENCIMA al arrancar.
        ///
        /// Se sustituye por elemento, no se suma: un elemento es una puerta y una puerta lleva a un
        /// sitio. Y si nuestra version cambia la casilla de origen, hay que quitar la entrada vieja
        /// del indice por casilla o quedan dos rutas para la misma casilla y el arranque revienta,
        /// que es justo lo que comprueba la excepcion de arriba.
        /// </remarks>
        private static void AplicarLosNuestros(Dictionary<(long, int), InteractiveTeleport> byElement,
                                               Dictionary<long, List<InteractiveTeleport>> byMap,
                                               Dictionary<(long, int), InteractiveTeleport> byCell)
        {
            var nuestros = TeleportContent.Load(Paths.ContentFile(TeleportContent.AuthoredFile),
                                                mensaje => Console.WriteLine("[Téléportations] " + mensaje));

            int puestos = 0;
            int quitados = 0;

            void Descolgar(long mapa, int elemento)
            {
                if (!byElement.TryGetValue((mapa, elemento), out var vieja)) return;

                byElement.Remove((mapa, elemento));
                if (byMap.TryGetValue(mapa, out var lista)) lista.RemoveAll(r => r.ElementId == elemento);

                // Solo si la casilla sigue apuntando a ESTA ruta: dos elementos pueden compartir
                // casilla y borrar a ciegas se llevaria por delante la del otro.
                if (byCell.TryGetValue((mapa, vieja.SourceCellId), out var enLaCasilla) &&
                    ReferenceEquals(enLaCasilla, vieja))
                {
                    byCell.Remove((mapa, vieja.SourceCellId));
                }
            }

            foreach (var key in nuestros.ErasedKeys)
            {
                Descolgar(key.SourceMapId, (int)key.ElementId);
                quitados++;
            }

            foreach (var fila in nuestros.Rows)
            {
                var passage = fila.Value.Value;
                int elemento = (int)passage.ElementId;

                Descolgar(passage.SourceMapId, elemento);

                var ruta = new InteractiveTeleport
                {
                    SourceMapId = passage.SourceMapId,
                    ElementId = elemento,
                    SourceCellId = passage.SourceCell,
                    GfxId = passage.GfxId,
                    InteractiveType = passage.InteractiveType,
                    SkillId = passage.SkillId,
                    DestinationMapId = passage.DestinationMapId,
                    DestinationCellId = passage.DestinationCell,
                    SourceVersion = "Astresang Studio",
                    Confidence = "authored",
                };

                byElement[(ruta.SourceMapId, ruta.ElementId)] = ruta;

                if (!byMap.TryGetValue(ruta.SourceMapId, out var lista))
                {
                    byMap.Add(ruta.SourceMapId, lista = new List<InteractiveTeleport>());
                }

                lista.Add(ruta);

                // Otro elemento en la misma casilla se queda sin su atajo por casilla, y es lo
                // correcto: el que manda es el que se ha decidido a mano.
                byCell[(ruta.SourceMapId, ruta.SourceCellId)] = ruta;
                puestos++;
            }

            if (puestos > 0 || quitados > 0)
            {
                Console.WriteLine($"[Téléportations] {puestos} passage(s) ajouté(s) à la main et {quitados} retiré(s), " +
                                  "depuis content/interactives/teleports.json.");
            }
        }
    }
}
