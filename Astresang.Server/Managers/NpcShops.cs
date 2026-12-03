using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Qué vende cada NPC.
    ///
    /// No está inventado: sale de los cincuenta y seis catálogos que el servidor de torneos mandó
    /// en la captura, emparejando cada `kbd` con el `iov` que lo pidió y sacando la plantilla del
    /// NPC del `jss` de ese mapa. Son cincuenta y un vendedores y 5.508 objetos distintos, y el
    /// reparto es por tipo de objeto y tramo de nivel: "Armas 1 - 49", "Capas 200", "Escudos"...
    ///
    /// El precio también es el medido. El servidor de torneos pone casi todo a un kama, las
    /// monturas a cero y deja cuatro excepciones con su precio de catálogo. Lo que NO vale es el
    /// precio de la plantilla del objeto: de los 5.508, sólo 1.508 coinciden con él.
    ///
    /// Lo genera tools/extraer_tiendas.py.
    /// </summary>
    public static class NpcShops
    {
        /// <summary>Lo que cuesta un objeto si el catálogo medido no dice otra cosa.</summary>
        public const long DefaultPrice = 1;

        /// <summary>Los catálogos escritos a mano, relativo a la raíz de contenido.</summary>
        public const string AuthoredFile = "npcs/shops.json";

        private static readonly Dictionary<int, int[]> _byNpc = new();
        // Tres precios por objeto, y el réglage pnj.prix decide (D1a-11, DV.37):
        //   _authored  los de npcs/shops.json, escritos a mano: mandan siempre;
        //   _measured  los del catálogo medido, el del servidor de torneos (casi todo a 1 kama);
        //   _official  el «price» de la plantilla del objeto, el precio del juego.
        private static readonly Dictionary<int, long> _authored = new();
        private static readonly Dictionary<int, long> _measured = new();
        private static readonly Dictionary<int, long> _official = new();
        private static readonly Dictionary<int, string> _effects = new();

        public static int Count => _byNpc.Count;

        public static int Items { get; private set; }

        public static void Initialize()
        {
            _byNpc.Clear();
            _authored.Clear();
            _measured.Clear();
            _official.Clear();
            _soldForKamas = null;
            Items = 0;

            string path = Paths.NpcShopsJson;
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Boutiques] {Path.GetFileName(path)} manquant ; les PNJ ne vendront rien. " +
                                  "Le générer avec tools/extraer_tiendas.py.");
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;

                if (root.TryGetProperty("npcs", out var npcs))
                {
                    foreach (var entry in npcs.EnumerateObject())
                    {
                        if (!int.TryParse(entry.Name, out int npcId)) continue;

                        var gids = new List<int>();
                        foreach (var gid in entry.Value.EnumerateArray())
                        {
                            if (gid.ValueKind == JsonValueKind.Number) gids.Add(gid.GetInt32());
                        }
                        _byNpc[npcId] = gids.ToArray();
                    }
                }

                if (root.TryGetProperty("precios", out var prices))
                {
                    foreach (var entry in prices.EnumerateObject())
                    {
                        if (int.TryParse(entry.Name, out int gid) && entry.Value.ValueKind == JsonValueKind.Number)
                        {
                            _measured[gid] = entry.Value.GetInt64();
                        }
                    }
                }

                JuntarVendedores();
                ApplyAuthored(Paths.ContentFile(AuthoredFile));

                var distinct = new HashSet<int>();
                foreach (var gids in _byNpc.Values) distinct.UnionWith(gids);
                Items = distinct.Count;

                LoadEffects(distinct);

                Console.WriteLine($"[Boutiques] {_byNpc.Count} vendeurs, {Items} objets différents, " +
                                  $"{_effects.Count} avec effets.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Boutiques] Lecture impossible de {Path.GetFileName(path)} : {ex.Message}");
            }
        }

        /// <summary>
        /// Junta en uno solo los vendedores que Ankama parte por tramos de nivel.
        ///
        /// El catálogo del que se queda pasa a ser el suyo más el de todos los que absorbe, sin
        /// repetidos y conservando el orden: primero lo suyo y después lo de los otros en el orden
        /// en que estén escritos. El orden importa porque es el que ve el jugador en la lista.
        ///
        /// Y se avisa si algún catálogo pasa de 444 entradas, que es el mayor kbd que manda el
        /// servidor real —26.902 bytes— y por tanto lo único que sabemos que el cliente digiere.
        /// El mensaje no está paginado y no hay ni un caso en las capturas de dos kbd para una
        /// misma tienda, así que por encima de esa cifra estamos en terreno sin medir.
        /// </summary>
        private static void JuntarVendedores()
        {
            if (Managers.Vendors.Count == 0) return;

            foreach (var merge in Managers.Vendors.All)
            {
                var juntos = new List<int>();
                var vistos = new HashSet<int>();

                if (_byNpc.TryGetValue(merge.Keeps, out var suyos))
                    foreach (int gid in suyos) if (vistos.Add(gid)) juntos.Add(gid);

                foreach (int otro in merge.Absorbs)
                {
                    if (!_byNpc.TryGetValue(otro, out var deOtro)) continue;
                    foreach (int gid in deOtro) if (vistos.Add(gid)) juntos.Add(gid);
                    _byNpc.Remove(otro);
                }

                if (juntos.Count == 0) continue;
                _byNpc[merge.Keeps] = juntos.ToArray();

                string aviso = juntos.Count > CatalogoMedidoMayor
                    ? $"  <-- AU-DESSUS DES {CatalogoMedidoMayor} MESURÉS"
                    : "";
                Console.WriteLine($"[Vendeurs] « {merge.Name} » ({merge.Keeps}) : {juntos.Count} " +
                                  $"objets de {merge.Absorbs.Count + 1} vendeur(s).{aviso}");
            }
        }

        /// <summary>
        /// El catálogo más grande que manda el servidor real, en entradas: 444, y 26.902 bytes.
        /// Por encima de ahí no hay medida que lo respalde.
        /// </summary>
        private const int CatalogoMedidoMayor = 444;

        /// <summary>
        /// Los efectos de cada objeto que se vende, en la forma que entiende
        /// <see cref="Equipment.ParseEffects"/>.
        ///
        /// Se cargan todos de una vez y no objeto a objeto: un catálogo son hasta 444 entradas y
        /// cada una tiene sus efectos, así que ir a la base por cada una serían miles de consultas
        /// cada vez que alguien abre una tienda. Aquí son dos lecturas enteras y luego memoria.
        ///
        /// El valor de estreno es el tope del dado, igual que hace la creación de personaje con el
        /// conjunto del aventurero: un objeto recién comprado sale con lo mejor de su horquilla.
        /// </summary>
        private static void LoadEffects(HashSet<int> gids)
        {
            _effects.Clear();

            using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connection.Open();

            // Rid -> "[efecto,valor,0,0]", de una sola pasada por ItemEffects.
            var byRid = new Dictionary<long, string>();
            var effects = connection.CreateCommand();
            effects.CommandText = "SELECT Rid, EffectId, DiceNum, DiceSide, Value FROM ItemEffects;";
            using (var reader = effects.ExecuteReader())
            {
                while (reader.Read())
                {
                    int id = reader.GetInt32(1);
                    if (id == 0) continue;

                    int diceNum = reader.GetInt32(2);
                    int diceSide = reader.GetInt32(3);
                    int value = reader.GetInt32(4);
                    int fixed_ = value != 0 ? value : (diceSide != 0 ? diceSide : diceNum);

                    byRid[reader.GetInt64(0)] = $"[{id},{fixed_},0,0]";
                }
            }

            var templates = connection.CreateCommand();
            templates.CommandText = "SELECT Id, Data FROM ItemTemplates;";
            using var rows = templates.ExecuteReader();
            while (rows.Read())
            {
                int gid = rows.GetInt32(0);
                if (!gids.Contains(gid) || rows.IsDBNull(1)) continue;

                try
                {
                    using var doc = JsonDocument.Parse(rows.GetString(1));
                    if (doc.RootElement.TryGetProperty("price", out var oficial)
                        && oficial.ValueKind == JsonValueKind.Number && oficial.TryGetInt64(out long precio))
                    {
                        _official[gid] = precio;
                    }
                    if (!doc.RootElement.TryGetProperty("possibleEffects", out var possible)) continue;
                    if (!possible.TryGetProperty("Array", out var list)) continue;
                    if (list.ValueKind != JsonValueKind.Array) continue;

                    var pieces = new List<string>();
                    foreach (var entry in list.EnumerateArray())
                    {
                        if (!entry.TryGetProperty("rid", out var rid)) continue;
                        if (byRid.TryGetValue(rid.GetInt64(), out string? piece)) pieces.Add(piece);
                    }

                    if (pieces.Count > 0) _effects[gid] = "[" + string.Join(",", pieces) + "]";
                }
                catch { }
            }
        }

        /// <summary>
        /// Los vendedores escritos a mano, encima de los medidos.
        /// </summary>
        /// <remarks>
        /// datos/npc_shops.json lo rehace una herramienta, así que un vendedor añadido ahí se
        /// pierde en la siguiente pasada sin decir nada; lo nuestro vive en content/npcs/shops.json
        /// y se pone ENCIMA al arrancar. Un vendedor escrito sustituye su catálogo entero -es lo
        /// que se ha decidido que venda- y un precio escrito es el de ese objeto donde se venda.
        /// </remarks>
        internal static void ApplyAuthored(string path)
        {
            if (!File.Exists(path)) return;

            int vendors = 0;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("shops", out var shops)) return;

                foreach (var shop in shops.EnumerateArray())
                {
                    if (!shop.TryGetProperty("npc", out var npc) || !shop.TryGetProperty("items", out var items)) continue;

                    var gids = new List<int>();
                    foreach (var item in items.EnumerateArray())
                    {
                        if (!item.TryGetProperty("gid", out var gid)) continue;
                        int id = gid.GetInt32();
                        if (id <= 0 || gids.Contains(id)) continue;
                        gids.Add(id);
                        if (item.TryGetProperty("price", out var price)) _authored[id] = price.GetInt64();
                    }

                    if (gids.Count == 0) continue;
                    _byNpc[npc.GetInt32()] = gids.ToArray();
                    vendors++;
                }

                if (vendors > 0) Console.WriteLine($"[Boutiques] {vendors} vendeur(s) écrits à la main, depuis {AuthoredFile}.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Boutiques] Lecture impossible de {Path.GetFileName(path)} : {ex.Message}");
            }
        }

        /// <summary>Para las pruebas: un catálogo en memoria sin pasar por el fichero.</summary>
        internal static void Forget()
        {
            _byNpc.Clear();
            _authored.Clear();
            _measured.Clear();
            _official.Clear();
            _effects.Clear();
            _soldForKamas = null;
        }

        /// <summary>Los efectos de fábrica de un objeto que se vende, o "[]" si no tiene.</summary>
        public static string EffectsOf(int gid)
            => _effects.TryGetValue(gid, out string? json) ? json : "[]";

        /// <summary>Lo que tiene a la venta ese NPC, en el orden en que lo mandaba el servidor real.</summary>
        public static IReadOnlyList<int> CatalogueOf(int npcId)
            => _byNpc.TryGetValue(npcId, out var gids) ? gids : (IReadOnlyList<int>)Array.Empty<int>();

        public static bool Sells(int npcId) => _byNpc.ContainsKey(npcId);

        private static HashSet<int>? _soldForKamas;

        /// <summary>
        /// Si algún vendedor que cobra en kamas (no en fichas) tiene este objeto. Lo pregunta la
        /// venta a los PNJ (D1b-29): lo que se puede comprar en kamas no se recompra nunca por más
        /// de lo que cuesta, o comprar y revender daría kamas sin fin.
        /// </summary>
        public static bool SoldForKamas(int gid)
        {
            var set = _soldForKamas;
            if (set == null)
            {
                set = new HashSet<int>();
                foreach (var (npcId, gids) in _byNpc)
                {
                    if (TokenShops.Of(npcId) != null) continue;
                    set.UnionWith(gids);
                }
                _soldForKamas = set;
            }
            return set.Contains(gid);
        }

        /// <summary>Para las pruebas: un vendedor en memoria (sin objetos: se quita).</summary>
        internal static void SetCatalogueForTests(int npcId, params int[] gids)
        {
            if (gids.Length == 0) _byNpc.Remove(npcId); else _byNpc[npcId] = gids;
            _soldForKamas = null;
        }

        /// <summary>
        /// Lo que cuesta. El fichero sólo apunta los 317 precios que NO son un kama —313 de ellos
        /// a cero, que son las monturas, los arreos y un sombrero— porque los otros 5.191 valían
        /// todos lo mismo y no hacía falta repetirlo.
        /// </summary>
        /// <summary>
        /// Lo que cuesta un objeto. Primero el precio escrito a mano; luego, según el réglage
        /// pnj.prix: «officiel» (de salida) el de la plantilla del objeto si es mayor que cero, y si
        /// no el medido; «tournoi» el medido, que es lo que había antes. Y si no hay ninguno, un kama.
        /// </summary>
        public static long PriceOf(int gid)
            => PriceOf(gid, Reglages.ReglagesServeur.Valeur("pnj.prix") != "tournoi");

        internal static long PriceOf(int gid, bool official)
        {
            if (_authored.TryGetValue(gid, out long authored)) return authored;
            if (official && _official.TryGetValue(gid, out long fromTemplate) && fromTemplate > 0) return fromTemplate;
            return _measured.TryGetValue(gid, out long measured) ? measured : DefaultPrice;
        }

        /// <summary>Para las pruebas: un precio medido y uno de plantilla, sin leer ficheros.</summary>
        internal static void SetForTests(int gid, long? measured, long? official)
        {
            if (measured is long m) _measured[gid] = m; else _measured.Remove(gid);
            if (official is long o) _official[gid] = o; else _official.Remove(gid);
        }
    }
}
