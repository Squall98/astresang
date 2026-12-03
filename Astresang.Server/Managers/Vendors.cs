using Astresang.Launcher;
using Astresang.Server.Reglages;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Los vendedores que Astresang junta en uno solo.
    ///
    /// El catálogo de tiendas está medido del servidor de torneos de Ankama, y allí cada categoría
    /// va partida por tramos de nivel: «Sombreros 1 - 49», «Sombreros 50 - 99», «Sombreros 100 -
    /// 149»... cinco vendedores para lo mismo, en fila y todos en el mapa del zaap de Amakna. Ocho
    /// categorías están así, y suman 38 NPCs que aquí se convierten en 9.
    ///
    /// Lo que se junta y cómo se llama sale de datos/vendedores_astresang.json, que lee también el mod
    /// del cliente: el nombre y el catálogo salen del mismo sitio y no se pueden descuadrar.
    ///
    /// EL LÍMITE que manda en todo esto: el mensaje que lleva el catálogo —el kbd— no está
    /// paginado, y no hay ni un caso en las capturas de dos kbd para una misma tienda, así que no
    /// hay prueba de que el cliente sepa juntarlos. El mayor que Ankama manda son 444 entradas y
    /// 26.902 bytes. Siete de las ocho categorías caben de sobra; las armas juntas serían 683
    /// objetos, un 54 % por encima de nada medido, y por eso van en dos vendedores de 355 y 333.
    ///
    /// CORTADAS hasta la sesión de la tienda [MA.13]: con el interruptor apagado, las tiendas que
    /// cobran en la moneda no se siembran. El interruptor se lee al arrancar.
    ///
    /// LA SALA DE LA BETA: estos vendedores y los otros 9 del torneo viven en un mapa sin vecinos,
    /// al que solo se llega con .shop. El staff entra siempre; los jugadores, solo con el réglage
    /// beta.marchands.ouverts encendido, que se apaga al abrir el servidor.
    /// </summary>
    public static class Vendors
    {
        /// <summary>Un vendedor que se queda, con lo que se le echa encima.</summary>
        public sealed class Merge
        {
            /// <summary>El que sobrevive: conserva su casilla y su tienda.</summary>
            public int Keeps;

            /// <summary>Cómo se llamará en la pantalla del jugador.</summary>
            public string Name = "";

            /// <summary>Su clave de texto, la que sustituye el mod del cliente.</summary>
            public int NameId;

            /// <summary>Los que desaparecen.</summary>
            public List<int> Absorbs = new List<int>();
        }

        /// <summary>Dónde se planta un vendedor: su casilla y hacia dónde mira.</summary>
        public readonly struct Placement
        {
            public Placement(int cell, int orientation, long map = 0)
            {
                Cell = cell; Orientation = orientation; Map = map;
            }
            public int Cell { get; }
            public int Orientation { get; }

            /// <summary>El mapa donde vive, si no es el de su fila en NpcSpawns; si no, cero.</summary>
            public long Map { get; }
        }

        private static readonly List<Merge> _merges = new List<Merge>();
        private static readonly HashSet<int> _absorbed = new HashSet<int>();
        private static readonly HashSet<int> _cortados = new HashSet<int>();
        private static readonly Dictionary<int, Placement> _placements =
            new Dictionary<int, Placement>();

        /// <summary>Los que ya no se siembran porque otro se ha quedado con su catálogo.</summary>
        public static IReadOnlyCollection<int> Absorbed => _absorbed;

        public static IReadOnlyList<Merge> All => _merges;

        public static int Count => _merges.Count;

        /// <summary>El réglage que abre la sala de la beta a los jugadores.</summary>
        public const string ClaveSalaAbierta = "beta.marchands.ouverts";

        /// <summary>El mapa de la sala de la beta, o cero si el fichero no trae ninguna.</summary>
        public static long MapaSala { get; private set; }

        /// <summary>Adónde lleva .shop al salir de la sala.</summary>
        public static long MapaVuelta { get; private set; }

        /// <summary>
        /// Si un jugador sin rol puede usar .shop: con la sala abierta, o para salir de ella. Salir
        /// se puede siempre: si no, quien estuviera dentro al apagarla se quedaría encerrado.
        /// </summary>
        public static bool ShopLibre(long mapaActual)
            => MapaSala > 0 && (mapaActual == MapaSala || ReglagesServeur.Booleen(ClaveSalaAbierta));

        /// <summary>El interruptor de la moneda de la casa y de sus tiendas.</summary>
        public const string ClaveMonnaie = "identite.monnaie_maison.active";

        /// <summary>Si la moneda de la casa corre: los monstruos la sueltan y sus tiendas están.</summary>
        public static bool MonnaieActive => ReglagesServeur.Booleen(ClaveMonnaie);

        public static void Initialize()
        {
            _merges.Clear();
            _absorbed.Clear();
            _cortados.Clear();
            _placements.Clear();
            MapaSala = 0;
            MapaVuelta = 0;

            string path = Paths.AstresangVendorsJson;
            if (!File.Exists(path))
            {
                Console.WriteLine("[Vendeurs] Aucun regroupement : pas de " +
                                  $"{Path.GetFileName(path)}.");
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("vendedores", out var vendedores))
                {
                    Console.WriteLine("[Vendeurs] Le fichier n'a pas de « vendedores ».");
                    return;
                }

                foreach (var entrada in vendedores.EnumerateObject())
                {
                    if (!int.TryParse(entrada.Name, out int keeps)) continue;

                    var merge = new Merge { Keeps = keeps };
                    if (entrada.Value.TryGetProperty("nombre", out var nombre))
                        merge.Name = nombre.GetString() ?? "";
                    if (entrada.Value.TryGetProperty("nameId", out var nameId))
                        merge.NameId = nameId.GetInt32();

                    if (entrada.Value.TryGetProperty("absorbe", out var absorbe))
                    {
                        foreach (var otro in absorbe.EnumerateArray())
                        {
                            int id = otro.GetInt32();

                            // Un vendedor no puede absorberse a sí mismo ni ser absorbido dos
                            // veces: lo primero borraría su propia tienda al quitarlo del mapa, y
                            // lo segundo dejaría su catálogo repetido en dos sitios.
                            if (id == keeps)
                            {
                                Console.WriteLine($"[Vendeurs] Le {keeps} s'absorbe lui-même ; " +
                                                  "ligne ignorée.");
                                continue;
                            }
                            if (!_absorbed.Add(id))
                            {
                                Console.WriteLine($"[Vendeurs] Le {id} est absorbé par deux vendeurs ; " +
                                                  "le premier le garde.");
                                continue;
                            }
                            merge.Absorbs.Add(id);
                        }
                    }

                    _merges.Add(merge);
                }

                // Y ninguno de los que se quedan puede estar en la lista de los que desaparecen.
                foreach (var merge in _merges)
                {
                    if (!_absorbed.Contains(merge.Keeps)) continue;
                    Console.WriteLine($"[Vendeurs] Le {merge.Keeps} reste ET disparaît à la " +
                                      "fois. Il reste.");
                    _absorbed.Remove(merge.Keeps);
                }

                // Y dónde se planta cada uno.
                //
                // Va aquí y no en la tabla NpcSpawns a propósito: bases/ no se versiona, así que
                // una colocación escrita en world.db se pierde en cuanto alguien vuelve a
                // descomprimir world.zip. Esto sí viaja con el repositorio.
                if (doc.RootElement.TryGetProperty("colocacion", out var colocacion))
                {
                    foreach (var entrada in colocacion.EnumerateObject())
                    {
                        if (!int.TryParse(entrada.Name, out int npcId)) continue;
                        int casilla = entrada.Value.TryGetProperty("casilla", out var c) ? c.GetInt32() : 0;
                        int orientacion = entrada.Value.TryGetProperty("orientacion", out var o)
                            ? o.GetInt32() : 1;
                        long mapa = entrada.Value.TryGetProperty("mapa", out var m) ? m.GetInt64() : 0;
                        if (casilla > 0) _placements[npcId] = new Placement(casilla, orientacion, mapa);
                    }
                }

                if (doc.RootElement.TryGetProperty("sala_beta", out var sala))
                {
                    MapaSala = sala.GetProperty("mapa").GetInt64();
                    MapaVuelta = sala.GetProperty("vuelta").GetInt64();
                }

                Console.WriteLine($"[Vendeurs] {_merges.Count} vendeur(s) reprennent ce que vendent " +
                                  $"{_absorbed.Count} autres ; {_placements.Count} placé(s) à la main.");

                if (!MonnaieActive) Cortar();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Vendeurs] Lecture impossible de {Path.GetFileName(path)} : {ex.Message}");
            }
        }

        /// <summary>Quita de la siembra a las tiendas que cobran en la moneda.</summary>
        private static void Cortar()
        {
            string path = Paths.TokenShopsJson;
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("tiendas", out var tiendas))
                    _cortados.UnionWith(PayeesEnMonnaieMaison(tiendas));
            }
            Console.WriteLine($"[Vendeurs] La monnaie est coupée ({ClaveMonnaie}) : " +
                              $"{_cortados.Count} boutique(s) non semée(s).");
        }

        /// <summary>
        /// Les boutiques du fichier qui se paient en monnaie maison, les seules que l'interrupteur coupe.
        /// </summary>
        /// <remarks>
        /// D1b-140 : le fichier porte aussi les boutiques du jeu qui se paient en objet (Orichor,
        /// Avitons, Kolizétons contrefaits…). Les couper avec la monnaie maison retirait ces PNJ du
        /// monde : seule la monnaie maison est coupée.
        /// </remarks>
        internal static IEnumerable<int> PayeesEnMonnaieMaison(JsonElement tiendas)
        {
            foreach (var tienda in tiendas.EnumerateObject())
            {
                if (!int.TryParse(tienda.Name, out int npcId)) continue;
                if (tienda.Value.TryGetProperty("moneda", out var moneda) && moneda.ValueKind == JsonValueKind.Number
                    && moneda.GetInt32() == AstresangCoin.TemplateId)
                    yield return npcId;
            }
        }

        /// <summary>Si ese vendedor ya no se siembra: lo ha absorbido otro, o la moneda está cortada.</summary>
        public static bool IsAbsorbed(int npcTemplateId)
            => _absorbed.Contains(npcTemplateId) || _cortados.Contains(npcTemplateId);

        /// <summary>Dónde va ese vendedor, si Astresang lo coloca a mano.</summary>
        public static Placement? PlacementOf(int npcTemplateId)
            => _placements.TryGetValue(npcTemplateId, out var sitio) ? sitio : null;
    }

    /// <summary>Le réglage de la salle des marchands de la bêta.</summary>
    internal sealed class ReglagesSalleBeta : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Vendors.ClaveSalaAbierta, "Marchands",
                "Salle des marchands de la bêta : les joueurs y entrent par .shop. Le staff y entre toujours. À couper à l'ouverture du serveur.",
                false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "elle vend le jeu presque gratuitement et donne 50 millions de kamas par clic",
            };
        }
    }
}
