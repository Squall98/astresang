using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Una entrada del EffectsJson de un hechizo, tal cual viene, sin interpretar.
    ///
    /// El emulador ya leía este JSON, pero se quedaba sólo con tres cosas —el daño, el empuje y las
    /// características— y tiraba el resto: el disparador, la máscara del objetivo y el
    /// identificador del efecto. Sin esas tres no se puede hacer nada de lo que hacen los dofus ni
    /// los boosts, así que aquí se conserva la entrada entera.
    /// </summary>
    public sealed class SpellEffect
    {
        public int EffectId { get; init; }

        /// <summary>A copy of the row, for changing what firing or arming it reads -- its delay, its mask.</summary>
        internal SpellEffect Copia() => (SpellEffect)MemberwiseClone();
        public int EffectUid { get; init; }
        public int Value { get; init; }
        public int DiceNum { get; init; }
        public int DiceSide { get; init; }
        public int Duration { get; set; }

        /// <summary>
        /// El RETARDO en turnos: el efecto no arranca al lanzarlo, sino tantas rondas después.
        ///
        /// Esta clave del catálogo no se leía en ninguna parte del emulador, y por eso la Flecha
        /// Castigadora estaba rota: sus efectos retardados se aplicaban en el acto y se caían a la
        /// ronda siguiente, así que como el hechizo sólo se puede lanzar una vez por turno, el
        /// bono nacía y moría dentro del mismo turno y no servía absolutamente de nada.
        ///
        /// Medido contra hechizos cuyo texto lo dice: Precipitación lleva delay 1 —«en el turno
        /// siguiente»— y Palabra Secreta delay 2 —«dentro de 2 turnos»—.
        /// </summary>
        public int Delay { get; set; }

        public int Element { get; init; }

        /// <summary>Si se puede disipar. Va al cliente restándole uno, que es como se midió.</summary>
        public int Dispellable { get; init; }

        /// <summary>Cuándo salta: "I" en el acto, "TB" al empezar el turno, "TE" al acabarlo,
        /// "DBE" cuando le pegan... Un efecto puede traer varios separados por barras.</summary>
        public string Triggers { get; init; } = "I";

        /// <summary>A quién va: "C" a quien lo lanza, "a"/"A" a los de enfrente, y con "e519" o
        /// "E519" pegado, sólo si NO tiene o SÍ tiene ese estado.</summary>
        public string TargetMask { get; set; } = "";

        /// <summary>
        /// La FORMA de la zona, que es una letra guardada como su código: 'P' un punto, 'C' un
        /// círculo, 'X' una cruz, 'L' una línea... y <see cref="Tamano"/> es su radio o su largo.
        ///
        /// Sin esto, un hechizo de zona sólo tocaba a quien estuviera justo en la casilla apuntada:
        /// el Ojo de Topo enseñaba la previsualización sobre los dos pious y luego no le hacía
        /// nada al segundo.
        /// </summary>
        /// <summary>The cells a ';' zone names, map cells; empty for every other shape.</summary>
        public IReadOnlyList<int> CeldasFijas { get; init; } = Array.Empty<int>();

        public int Forma { get; init; } = 'P';
        public int Tamano { get; init; } = 1;

        /// <summary>
        /// The zone's inner edge (<c>param2</c>): cells nearer than this to the centre are left
        /// out. Patada's three rings are X3/3, X2/2 and X1/1 -- the push grows as the ring
        /// shrinks -- and Imantación's X6/1 is a cross without its centre, which is where the
        /// bomb it is cast on stands and "no afecta al lanzador". See Zone.Casillas.
        /// </summary>
        public int TamanoMinimo { get; init; }

        /// <summary>Si la zona se corta al llegar al objetivo, para las líneas.</summary>
        public bool ParaEnElObjetivo { get; init; }

        /// <summary>
        /// D1b-233r: the zone's <c>forcedDirection</c>, as the direction its shape is drawn along
        /// whatever the cast (0 to 7, numbered as Zone.Direcciones), or -1 when it turns with the
        /// cast. The client keeps the field as a bool (SpellZoneFormat.WriteValue: "value != -1"),
        /// so the data says only THAT it is forced; see Zone.DireccionForzadaDelCliente.
        /// </summary>
        public int DireccionForzada { get; init; } = -1;

        /// <summary>
        /// Cuánto daño pierde por cada casilla que uno esté alejado del centro de la zona, en
        /// tanto por ciento, y cuántas casillas como mucho se cuentan.
        ///
        /// Sale del <c>zoneDescr</c> y va POR HECHIZO: dieciséis de los efectos de zona del Ocra
        /// llevan un diez por ciento con tope de cuatro pasos, y otros siete lo llevan a cero, o
        /// sea que pegan lo mismo en todo su alcance —Diamantes Destructores es de ésos—.
        /// </summary>
        public int PasoDeCaida { get; init; }
        public int TopeDeCaida { get; init; }

        /// <summary>
        /// Maximum number of identical rows the spell level allows to coexist. Values at or below
        /// one use refresh semantics; a larger value is a real stack limit.
        /// </summary>
        public int MaxStack { get; init; }

        /// <summary>
        /// La probabilidad de que a este efecto le toque, en tanto por ciento, y el sorteo al que
        /// pertenece.
        ///
        /// Es lo que hace que Invocación de Arakna saque una Arakna corriente el ochenta por
        /// ciento de las veces y una Arakna mayor el veinte: son DOS efectos 181, uno con la
        /// plantilla 246 y un random de 80, y otro con la 2630 y un random de 20. Sin mirar esto
        /// salían las dos a la vez.
        /// </summary>
        public double Probabilidad { get; init; }
        public int Sorteo { get; init; }

        /// <summary>
        /// The client's <c>EffectInstanceFlags</c> of the row: 1 visible in the tooltip, 2 in
        /// the buff panel, 4 in the fight log, 8 on the terrain, 16 for the client only.
        /// </summary>
        public int Flags { get; init; }

        /// <summary>
        /// The catalogue's <c>effectTriggerDuration</c>: how many times a row under a trigger goes
        /// off. A poison's <c>duration</c> is zero on all 53 rows of the class spells; this is the
        /// number the sheet shows, 1 to 3 (D1a-50).
        /// </summary>
        public int DuracionDelDisparo { get; init; }

        /// <summary>The <see cref="DuracionDelDisparo"/> of a row that goes off for the whole fight.</summary>
        public const int DisparoSinFin = 63;

        /// <summary>
        /// On an armed copy of the row: the round its hook takes more than the row says, for a
        /// bearer whose turn does not come in the first one or the last (EffectEngine.ConSuVida).
        /// </summary>
        public int RondasDeMas { get; set; }

        /// <summary>The bit of <see cref="Flags"/> that marks a row the server never runs.</summary>
        public const int ForClientOnlyFlag = 16;

        /// <summary>
        /// A row that is the SHEET'S COPY of something the spell really does elsewhere, and
        /// that the server never runs.
        /// </summary>
        /// <remarks>
        /// The client's enum names the bit ForClientOnly, and the catalogue is written on it:
        /// Furor carries a "+20 de daños básicos" with the bit next to a 1160 that casts 28604,
        /// where the real +20 lives; Vitalidad its two "+N% vitalidad" next to the 1160s that
        /// cast 25215; Manticolmillo its "+15 huida" next to the 1160 that casts 24012 on each
        /// enemy; Virtud its shield and its "-50 potencia" next to 29723. In the Furor capture
        /// the rows that go out are 28604's alone -- the state, the +20, the hooked 1160 --
        /// and never 13156's; in the Vitalidad capture only 25215's +230; in the Virtud
        /// capture only 29723's. Run, the copy doubled every one of them: Furor gave +60.
        /// Remisión's push "under DM" is the same thing, which is what the engine had already
        /// read off its capture case by case.
        /// </remarks>
        public bool ForClientOnly => (Flags & ForClientOnlyFlag) != 0;

        public IEnumerable<string> Disparadores()
        {
            if (string.IsNullOrEmpty(Triggers)) { yield return "I"; yield break; }
            foreach (var t in Triggers.Split('|'))
            {
                string limpio = t.Trim();
                if (limpio.Length == 0) continue;

                // « CDBE », le porteur inflige des dégâts à un ennemi (étape D1b-44) : la Nimpatience
                // des Marteaux-Aigris monte d'un cran par ligne de dégâts ainsi infligée. Le combat
                // tire déjà une ligne par élément (CDN CDE CDF CDW CDA) sur celui qui frappe : CDBE
                // les écoute toutes. Un coup sur un allié compte aussi, ce que les monstres de ces
                // sorts ne font pas.
                if (string.Equals(limpio, InfligeDanoAUnEnemigo, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var porElemento in DanoInfligidoPorElemento) yield return porElemento;
                    continue;
                }

                yield return limpio;
            }
        }

        /// <summary>« CDBE » : le porteur inflige des dégâts à un ennemi (étape D1b-44).</summary>
        public const string InfligeDanoAUnEnemigo = "CDBE";

        /// <summary>Ce que le combat tire sur celui qui frappe, un par élément.</summary>
        public static readonly string[] DanoInfligidoPorElemento = { "CDN", "CDE", "CDF", "CDW", "CDA" };
    }

    /// <summary>
    /// Los efectos de un hechizo, en un grado, leídos de SpellLevels.
    ///
    /// Se cachea por (hechizo, grado) porque durante un combate se piden muchas veces y la tabla no
    /// cambia mientras el servidor está levantado.
    /// </summary>
    public static class SpellEffects
    {
        private static readonly Dictionary<(int, int), List<SpellEffect>> _cache
            = new Dictionary<(int, int), List<SpellEffect>>();

        private static readonly Dictionary<(int, int), List<SpellEffect>> _criticos
            = new Dictionary<(int, int), List<SpellEffect>>();

        private static readonly object _candado = new object();

        /// <summary>The longest positive duration of a grade's client-only rows (D1b-233).</summary>
        private static readonly Dictionary<(int, int), int> _duracionDeLaFicha = new Dictionary<(int, int), int>();

        public static IReadOnlyList<SpellEffect> De(int hechizo, int grado)
            => Leer(hechizo, grado).Normales;

        /// <summary>
        /// How long the sheet says the spell lasts: the longest positive duration among the rows the
        /// server never runs, 0 when none has one. Maladresse d'Arme (24030) shows its "2 turns" on
        /// a client-only 2809, and its only read row, the 1017 under DCAC, carries no duration
        /// (D1b-233).
        /// </summary>
        public static int DuracionDeLaFicha(int hechizo, int grado)
        {
            Leer(hechizo, grado);
            lock (_candado)
            {
                return _duracionDeLaFicha.TryGetValue((hechizo, Math.Max(1, grado)), out int d) ? d : 0;
            }
        }

        public static IReadOnlyList<SpellEffect> Criticos(int hechizo, int grado)
            => Leer(hechizo, grado).Criticos;

        private static (List<SpellEffect> Normales, List<SpellEffect> Criticos)
            Leer(int hechizo, int grado)
        {
            var clave = (hechizo, Math.Max(1, grado));
            lock (_candado)
            {
                if (_cache.TryGetValue(clave, out var ya)) return (ya, _criticos[clave]);

                var normales = new List<SpellEffect>();
                var criticos = new List<SpellEffect>();
                int ficha = 0;
                try
                {
                    using var conexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
                    conexion.Open();

                    var orden = conexion.CreateCommand();
                    orden.CommandText =
                        "SELECT EffectsJson, CriticalEffectsJson, MaxStack FROM SpellLevels " +
                        "WHERE SpellId = $id AND Grade = $g LIMIT 1;";
                    orden.Parameters.AddWithValue("$id", hechizo);
                    orden.Parameters.AddWithValue("$g", clave.Item2);

                    using var lector = orden.ExecuteReader();
                    if (lector.Read())
                    {
                        int maxStack = lector.IsDBNull(2) ? -1 : lector.GetInt32(2);
                        Parsear(lector.IsDBNull(0) ? "" : lector.GetString(0), normales, maxStack, ref ficha);
                        Parsear(lector.IsDBNull(1) ? "" : lector.GetString(1), criticos, maxStack, ref ficha);
                    }
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Effets] Impossible de lire les effets du sort {hechizo} " +
                                     $"grade {grado} : {ex.Message}");
                }

                _cache[clave] = normales;
                _criticos[clave] = criticos;
                _duracionDeLaFicha[clave] = ficha;
                return (normales, criticos);
            }
        }

        private static void Parsear(string json, List<SpellEffect> donde, int maxStack, ref int ficha)
        {
            if (string.IsNullOrEmpty(json)) return;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    // The sheet's copies stay on the sheet: a row for the client only is not
                    // read into the list at all, so nothing downstream can run it by mistake.
                    int flags = Entero(e, "m_flags");
                    if ((flags & SpellEffect.ForClientOnlyFlag) != 0)
                    {
                        ficha = Math.Max(ficha, Entero(e, "duration"));
                        continue;
                    }

                    int forma = 'P', tamano = 1, minimo = 0, paso = 0, tope = 0, forzada = -1;
                    bool para = false;
                    var fijas = new List<int>();
                    if (e.TryGetProperty("zoneDescr", out var z) && z.ValueKind == JsonValueKind.Object)
                    {
                        // The ';' zone names its cells outright, map cells: the summons a boss
                        // puts on fixed cells, its runes, its fixed-cell blows.
                        if (z.TryGetProperty("cellIds", out var celdas))
                        {
                            var lista = celdas.ValueKind == JsonValueKind.Object && celdas.TryGetProperty("Array", out var dentro)
                                ? dentro : celdas;
                            if (lista.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var c in lista.EnumerateArray())
                                    if (c.ValueKind == JsonValueKind.Number) fijas.Add(c.GetInt32());
                            }
                        }
                        int f = Entero(z, "shape");
                        if (f > 0) forma = f;
                        tamano = Entero(z, "param1");
                        minimo = Entero(z, "param2");
                        para = Entero(z, "isStopAtTarget") != 0;
                        // D1b-233r: 244 rows in 80 levels (51 spells) carry it, all at 1, the
                        // client's bool: the shape then keeps the client's own direction.
                        if (Entero(z, "forcedDirection") != 0)
                            forzada = Astresang.World.Maps.Zone.DireccionForzadaDelCliente;
                        paso = Entero(z, "damageDecreaseStepPercent");
                        tope = Entero(z, "maxDamageDecreaseApplyCount");
                    }

                    donde.Add(new SpellEffect
                    {
                        EffectId = Entero(e, "effectId"),
                        EffectUid = Entero(e, "effectUid"),
                        Value = Entero(e, "value"),
                        DiceNum = Entero(e, "diceNum"),
                        DiceSide = Entero(e, "diceSide"),
                        Duration = Entero(e, "duration"),
                        Delay = Entero(e, "delay"),
                        Dispellable = Entero(e, "dispellable"),
                        Element = e.TryGetProperty("effectElement", out var el) && el.TryGetInt32(out int v) ? v : -1,
                        Triggers = Texto(e, "triggers", "I"),
                        TargetMask = Texto(e, "targetMask", ""),
                        CeldasFijas = fijas,
                        Forma = forma,
                        Tamano = tamano,
                        TamanoMinimo = minimo,
                        ParaEnElObjetivo = para,
                        DireccionForzada = forzada,
                        PasoDeCaida = paso,
                        TopeDeCaida = tope,
                        MaxStack = maxStack,
                        Probabilidad = e.TryGetProperty("random", out var rnd) &&
                                       rnd.TryGetDouble(out double p) ? p : 0,
                        Sorteo = Entero(e, "group"),
                        Flags = flags,
                        DuracionDelDisparo = Entero(e, "effectTriggerDuration"),
                    });
                }
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Effets] JSON des effets illisible : {ex.Message}");
            }
        }

        private static int Entero(JsonElement e, string nombre)
            => e.TryGetProperty(nombre, out var v) && v.TryGetInt32(out int n) ? n : 0;

        private static string Texto(JsonElement e, string nombre, string porDefecto)
            => e.TryGetProperty(nombre, out var v) && v.ValueKind == JsonValueKind.String
                ? (v.GetString() ?? porDefecto)
                : porDefecto;

        /// <summary>
        /// El grado que un personaje tiene abierto de un hechizo, y el identificador de esa fila.
        /// Sale de SpellLevels por MinPlayerLevel, que es de donde lo saca el propio cliente.
        /// </summary>
        public static (int Grado, int NivelId, int Coste) GradoDe(int hechizo, int nivelDelPersonaje)
        {
            try
            {
                using var conexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
                conexion.Open();
                var orden = conexion.CreateCommand();
                orden.CommandText = "SELECT Grade, Id, APCost FROM SpellLevels WHERE SpellId = $id " +
                                    "AND MinPlayerLevel <= $lvl ORDER BY Grade DESC LIMIT 1;";
                orden.Parameters.AddWithValue("$id", hechizo);
                orden.Parameters.AddWithValue("$lvl", Math.Max(1, nivelDelPersonaje));
                using var lector = orden.ExecuteReader();
                if (lector.Read())
                {
                    return ((int)lector.GetInt64(0), (int)lector.GetInt64(1), (int)lector.GetInt64(2));
                }
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Effets] Impossible de voir le grade du sort {hechizo} : {ex.Message}");
            }
            return (1, 0, 0);
        }

        /// <summary>
        /// Las actitudes que regalan los objetos equipados: el efecto 1175 de cada uno lleva en su
        /// <c>diceNum</c> el hechizo que da. De ahí salen las de los seis dofus y las de los
        /// trofeos, y con ellas la regla del Ocre —"al principio de cada turno, un PA si no te han
        /// pegado"— sin escribir ni una línea sobre el Ocre.
        /// </summary>
        public const int EfectoQueRegalaHechizo = 1175;

        /// <summary>Las casillas que son equipo de verdad; de la 63 en adelante es la bolsa.</summary>
        private const int UltimaCasillaDeEquipo = 62;

        public static List<int> ActitudesDelEquipo(long personaje)
        {
            var fuera = new List<int>();
            try
            {
                using var conexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
                conexion.Open();
                var orden = conexion.CreateCommand();
                orden.CommandText = "SELECT Effects FROM CharacterItems WHERE CharacterId = $id " +
                                    "AND Position >= 0 AND Position <= $ultima;";
                orden.Parameters.AddWithValue("$id", personaje);
                orden.Parameters.AddWithValue("$ultima", UltimaCasillaDeEquipo);

                using var lector = orden.ExecuteReader();
                while (lector.Read())
                {
                    // Hace falta el efecto crudo y no el resumen del inventario: el hechizo que
                    // regala el objeto viaja en el DADO, no en el valor.
                    foreach (var efecto in Equipment.ParseEffects(lector.IsDBNull(0) ? "" : lector.GetString(0)))
                    {
                        if (efecto.Effect != EfectoQueRegalaHechizo) continue;
                        int hechizo = (int)efecto.DiceNum;
                        if (hechizo > 0 && !fuera.Contains(hechizo)) fuera.Add(hechizo);
                    }
                }
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Effets] Impossible de voir les attitudes de l'équipement : {ex.Message}");
            }
            return fuera;
        }
    }
}
