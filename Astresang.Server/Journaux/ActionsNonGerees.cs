using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Journaux
{
    /// <summary>
    /// La lista ÚNICA de lo que el juego no sabe hacer: un objeto que se usa y no hace nada, un
    /// efecto de hechizo sin manejador, un PNJ que se queda mudo, un mensaje del cliente que nadie
    /// atiende.
    ///
    /// Hasta ahora cada uno de esos huecos acababa en una línea de consola distinta —«[NPC] … no
    /// tiene diálogo», «[Combate] El efecto … todavía no se sabe aplicar»— que se iba scroll arriba
    /// con el resto. Aquí se juntan en una sola tabla de paquetes.db, <c>ActionsNonGerees</c>,
    /// AGRUPADAS: la misma cosa que falla mil veces es una fila con un contador, no mil filas. Así
    /// la lista dice qué falta y qué falta MÁS, que es lo que sirve para decidir qué arreglar.
    ///
    /// La lee outils/lire_actions.py; el panel (DP-09) hará la pantalla con filtros, vista
    /// agrupada, «Copiar para Claude» y la pastilla del menú, que es lo que tenía Altérya.
    ///
    /// Nunca lanza: va colgado de los manejadores y un fallo aquí se pierde una anotación, no una
    /// partida.
    /// </summary>
    public static class ActionsNonGerees
    {
        /// <summary>Qué clase de hueco es. Se guarda como texto para que la tabla se lea sola.</summary>
        public static class Tipo
        {
            /// <summary>Un mensaje del cliente que ningún manejador reclama.</summary>
            public const string Paquete = "paquete";
            /// <summary>Un efecto de hechizo que el motor no sabe aplicar.</summary>
            public const string Efecto = "efecto";
            /// <summary>Un objeto que el jugador usa y no hace nada.</summary>
            public const string Objeto = "objeto";
            /// <summary>Un PNJ que no contesta: sin diálogo, sin tienda, acción sin hacer.</summary>
            public const string Pnj = "pnj";
        }

        /// <summary>Una fila agrupada: una cosa que falla, cuántas veces y la última vez dónde.</summary>
        public sealed class Fila
        {
            public string Tipo = "";
            public string Clave = "";
            public string Detalle = "";
            public string Ejemplos = "";
            public long Veces;
            public DateTimeOffset Primera;
            public DateTimeOffset Ultima;
            public long MapId;
            public long PersonajeId;
        }

        /// <summary>Cuántos ejemplos distintos se guardan por fila, separados por « · ».</summary>
        internal const int MaximoDeEjemplos = 5;

        /// <summary>Cuántas filas se aguantan en memoria antes de dejar de apuntar cosas nuevas.</summary>
        private const int TechoDeFilas = 2000;

        private static readonly ConcurrentDictionary<string, Fila> _filas =
            new ConcurrentDictionary<string, Fila>();

        private static readonly object _candado = new object();
        private static string? _basePreparada;

        /// <summary>
        /// La base donde se escribe. Por defecto paquetes.db; las pruebas la cambian por una
        /// temporal para no ensuciar la de verdad.
        /// </summary>
        internal static string Conexion { get; set; } = Astresang.Launcher.Paths.PacketTelemetryConnectionString;

        /// <summary>Cuántas filas distintas hay apuntadas en esta sesión del servidor.</summary>
        public static int Cuantas => _filas.Count;

        /// <summary>
        /// Apunta una vez lo que no se sabe hacer. <paramref name="clave"/> es lo que agrupa
        /// («efecto 1160», «pnj 2840 sin diálogo»); <paramref name="detalle"/> es lo que cambia de
        /// una vez a otra (qué hechizo, en qué mapa), y se guardan los primeros distintos como
        /// ejemplos.
        /// </summary>
        public static void Anotar(string tipo, string clave, string detalle = "", long mapId = -1)
            => Anotar(tipo, clave, detalle, mapId, vecesYaContadas: 0);

        /// <summary>
        /// Igual, pero con la cuenta ya hecha por quien llama: los paquetes sin atender se cuentan
        /// en <see cref="UnknownPackets"/> y sólo se escriben de cien en cien.
        /// </summary>
        internal static void Anotar(string tipo, string clave, string detalle, long mapId, long vecesYaContadas)
        {
            try
            {
                if (string.IsNullOrEmpty(tipo) || string.IsNullOrEmpty(clave)) return;
                detalle ??= "";

                string llave = tipo + "|" + clave;
                if (_filas.Count >= TechoDeFilas && !_filas.ContainsKey(llave)) return;

                long personaje = 0;
                long mapa = mapId;
                try
                {
                    personaje = SessionContext.State.CharacterId;
                    if (mapa < 0) mapa = SessionContext.State.MapId;
                }
                catch { }
                if (mapa < 0) mapa = 0;

                var ahora = DateTimeOffset.UtcNow;
                var fila = _filas.GetOrAdd(llave, _ => new Fila
                {
                    Tipo = tipo,
                    Clave = clave,
                    Primera = ahora,
                });

                Fila copia;
                lock (fila)
                {
                    fila.Veces = vecesYaContadas > 0 ? Math.Max(fila.Veces, vecesYaContadas) : fila.Veces + 1;
                    fila.Ultima = ahora;
                    fila.Detalle = detalle;
                    fila.MapId = mapa;
                    fila.PersonajeId = personaje;
                    fila.Ejemplos = ConEjemplo(fila.Ejemplos, detalle);
                    copia = new Fila
                    {
                        Tipo = fila.Tipo, Clave = fila.Clave, Detalle = fila.Detalle,
                        Ejemplos = fila.Ejemplos, Veces = fila.Veces, Primera = fila.Primera,
                        Ultima = fila.Ultima, MapId = fila.MapId, PersonajeId = fila.PersonajeId,
                    };
                }

                Guardar(copia);
            }
            catch
            {
                // A propósito: diagnóstico. Si falla, se pierde una anotación.
            }
        }

        /// <summary>
        /// Mete una fila ya contada de otra parte, con sus fechas, SÓLO si todavía no está: lo usa
        /// <see cref="UnknownPackets"/> para pasar aquí lo que apuntó antes de esta lista.
        /// </summary>
        internal static void Importar(string tipo, string clave, string detalle, long veces,
                                      DateTimeOffset primera, DateTimeOffset ultima, long mapId)
        {
            try
            {
                if (string.IsNullOrEmpty(tipo) || string.IsNullOrEmpty(clave) || veces <= 0) return;
                var fila = new Fila
                {
                    Tipo = tipo, Clave = clave, Detalle = detalle ?? "", Ejemplos = detalle ?? "",
                    Veces = veces, Primera = primera, Ultima = ultima, MapId = mapId,
                };
                if (_filas.TryAdd(tipo + "|" + clave, fila)) Guardar(fila);
            }
            catch
            {
                // Igual que Anotar.
            }
        }

        /// <summary>Añade un ejemplo a la lista si es nuevo y todavía cabe.</summary>
        internal static string ConEjemplo(string ejemplos, string nuevo)
        {
            if (string.IsNullOrEmpty(nuevo)) return ejemplos ?? "";
            if (string.IsNullOrEmpty(ejemplos)) return nuevo;

            var lista = ejemplos.Split(" · ");
            if (Array.IndexOf(lista, nuevo) >= 0 || lista.Length >= MaximoDeEjemplos) return ejemplos;
            return ejemplos + " · " + nuevo;
        }

        /// <summary>Lo apuntado en esta sesión, de lo que más pasa a lo que menos.</summary>
        public static List<Fila> Top(int cuantas)
        {
            var todas = new List<Fila>(_filas.Values);
            todas.Sort((a, b) => b.Veces.CompareTo(a.Veces));
            if (todas.Count > cuantas) todas.RemoveRange(cuantas, todas.Count - cuantas);
            return todas;
        }

        /// <summary>
        /// Vuelve a leer lo apuntado en arranques anteriores, para que las cuentas sigan sumando en
        /// vez de empezar de cero cada vez que se reinicia el servidor.
        /// </summary>
        public static void Initialize()
        {
            try
            {
                lock (_candado)
                {
                    using var connection = new SqliteConnection(Conexion);
                    connection.Open();
                    PrepararBase(connection);

                    var leer = connection.CreateCommand();
                    leer.CommandText = @"
                        SELECT Tipo, Clave, Detalle, Ejemplos, Veces, Primera, Ultima, MapId, PersonajeId
                        FROM ActionsNonGerees;";
                    using var reader = leer.ExecuteReader();
                    while (reader.Read())
                    {
                        var fila = new Fila
                        {
                            Tipo = reader.GetString(0),
                            Clave = reader.GetString(1),
                            Detalle = reader.GetString(2),
                            Ejemplos = reader.GetString(3),
                            Veces = reader.GetInt64(4),
                            Primera = DateTimeOffset.Parse(reader.GetString(5)),
                            Ultima = DateTimeOffset.Parse(reader.GetString(6)),
                            MapId = reader.GetInt64(7),
                            PersonajeId = reader.GetInt64(8),
                        };
                        _filas[fila.Tipo + "|" + fila.Clave] = fila;
                    }
                }

                Console.WriteLine(_filas.Count == 0
                    ? "[Actions] Aucune action non gérée notée pour l'instant."
                    : $"[Actions] {_filas.Count} action(s) non gérée(s) notée(s).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Actions] Lecture des notes impossible : {ex.Message}");
            }
        }

        /// <summary>Sólo para las pruebas: olvida lo de memoria, no lo de la base.</summary>
        internal static void OlvidarMemoria()
        {
            _filas.Clear();
            _basePreparada = null;
        }

        // ─── El panel (DP-09) ───────────────────────────────────────────────────

        /// <summary>Una fila tal como la enseña el panel, con lo que el panel le añade.</summary>
        public sealed record FilaPanel(long Id, string Tipo, string Clave, string Detalle, string Ejemplos, long Veces,
                                       string Primera, string Ultima, long MapId, long PersonajeId, string Estado, string Notas);

        /// <summary>Lo que se busca; lo vacío no filtra. También manda en «Borrar (filtrado)».</summary>
        public sealed record Filtro(string Tipo = "", string Estado = "", string Texto = "");

        private static string Donde(SqliteCommand cmd, Filtro f)
        {
            var donde = new List<string>();
            if (f.Tipo.Length > 0) { donde.Add("Tipo = $tipo"); cmd.Parameters.AddWithValue("$tipo", f.Tipo); }
            if (f.Estado.Length > 0) { donde.Add("Estado = $estado"); cmd.Parameters.AddWithValue("$estado", f.Estado); }
            if (f.Texto.Length > 0)
            {
                donde.Add("(Clave LIKE $texto OR Detalle LIKE $texto OR Ejemplos LIKE $texto OR IFNULL(Notas, '') LIKE $texto)");
                cmd.Parameters.AddWithValue("$texto", "%" + f.Texto + "%");
            }
            return donde.Count == 0 ? "" : " WHERE " + string.Join(" AND ", donde);
        }

        /// <summary>De lo que más pasa a lo que menos.</summary>
        public static List<FilaPanel> Listar(Filtro f, int cuantas)
        {
            lock (_candado)
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                PrepararBase(connection);
                var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT Id, Tipo, Clave, Detalle, Ejemplos, Veces, Primera, Ultima, MapId, PersonajeId, Estado, IFNULL(Notas, '') " +
                                  "FROM ActionsNonGerees" + Donde(cmd, f) + " ORDER BY Veces DESC, Id LIMIT $n;";
                cmd.Parameters.AddWithValue("$n", Math.Clamp(cuantas, 1, 2000));
                var filas = new List<FilaPanel>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    filas.Add(new FilaPanel(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5),
                                            r.GetString(6), r.GetString(7), r.GetInt64(8), r.GetInt64(9), r.GetString(10), r.GetString(11)));
                return filas;
            }
        }

        /// <summary>Cuántas filas están sin mirar: la pastilla del menú.</summary>
        public static long Nuevas()
        {
            lock (_candado)
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                PrepararBase(connection);
                var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM ActionsNonGerees WHERE Estado = 'nuevo';";
                return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Marca las filas del filtro, o una sola («nuevo», «vu», «corrige»). Una «corrige» que vuelve a pasar vuelve a «nuevo».</summary>
        public static int Marcar(Filtro f, string estado, long id = 0)
        {
            lock (_candado)
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                PrepararBase(connection);
                var cmd = connection.CreateCommand();
                string donde = id > 0 ? " WHERE Id = $id" : Donde(cmd, f);
                if (id > 0) cmd.Parameters.AddWithValue("$id", id);
                cmd.CommandText = "UPDATE ActionsNonGerees SET Estado = $nuevoEstado" + donde + ";";
                cmd.Parameters.AddWithValue("$nuevoEstado", estado);
                return cmd.ExecuteNonQuery();
            }
        }

        public static bool Comentar(long id, string notas)
        {
            lock (_candado)
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                PrepararBase(connection);
                var cmd = connection.CreateCommand();
                cmd.CommandText = "UPDATE ActionsNonGerees SET Notas = $notas WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$notas", notas);
                cmd.Parameters.AddWithValue("$id", id);
                return cmd.ExecuteNonQuery() > 0;
            }
        }

        /// <summary>
        /// «Borrar (filtrado)»: quita las filas de la base y de la memoria. Lo que siga fallando volverá
        /// a aparecer solo, con su cuenta desde cero.
        /// </summary>
        public static int Borrar(Filtro f)
        {
            lock (_candado)
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                PrepararBase(connection);

                var leer = connection.CreateCommand();
                leer.CommandText = "SELECT Tipo, Clave FROM ActionsNonGerees" + Donde(leer, f) + ";";
                using (var r = leer.ExecuteReader())
                {
                    while (r.Read()) _filas.TryRemove(r.GetString(0) + "|" + r.GetString(1), out _);
                }

                var borrar = connection.CreateCommand();
                borrar.CommandText = "DELETE FROM ActionsNonGerees" + Donde(borrar, f) + ";";
                return borrar.ExecuteNonQuery();
            }
        }

        // ─── La base ────────────────────────────────────────────────────────────

        private static void Guardar(Fila fila)
        {
            lock (_candado)
            {
                try
                {
                    using var connection = new SqliteConnection(Conexion);
                    connection.Open();
                    PrepararBase(connection);

                    var command = connection.CreateCommand();
                    command.CommandText = @"
                        INSERT INTO ActionsNonGerees
                            (Tipo, Clave, Detalle, Ejemplos, Veces, Primera, Ultima, MapId, PersonajeId)
                        VALUES ($tipo, $clave, $detalle, $ejemplos, $veces, $primera, $ultima, $mapa, $pj)
                        ON CONFLICT(Tipo, Clave) DO UPDATE SET
                            Detalle     = excluded.Detalle,
                            Ejemplos    = excluded.Ejemplos,
                            Veces       = excluded.Veces,
                            Ultima      = excluded.Ultima,
                            MapId       = excluded.MapId,
                            PersonajeId = excluded.PersonajeId,
                            Estado      = CASE WHEN Estado = 'corrige' THEN 'nuevo' ELSE Estado END;";
                    command.Parameters.AddWithValue("$tipo", fila.Tipo);
                    command.Parameters.AddWithValue("$clave", fila.Clave);
                    command.Parameters.AddWithValue("$detalle", fila.Detalle);
                    command.Parameters.AddWithValue("$ejemplos", fila.Ejemplos);
                    command.Parameters.AddWithValue("$veces", fila.Veces);
                    command.Parameters.AddWithValue("$primera", fila.Primera.ToString("O"));
                    command.Parameters.AddWithValue("$ultima", fila.Ultima.ToString("O"));
                    command.Parameters.AddWithValue("$mapa", fila.MapId);
                    command.Parameters.AddWithValue("$pj", fila.PersonajeId);
                    command.ExecuteNonQuery();
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Actions] Impossible de noter {fila.Tipo} {fila.Clave} : {ex.Message}");
                }
            }
        }

        private static void PrepararBase(SqliteConnection connection)
        {
            if (_basePreparada == Conexion) return;

            var crear = connection.CreateCommand();
            // Estado y Notas son de la pantalla del panel (DP-09), que marca lo visto para la pastilla
            // del menú y deja apuntado qué se ha mirado. El servidor sólo devuelve «corrige» a «nuevo».
            crear.CommandText = @"
                CREATE TABLE IF NOT EXISTS ActionsNonGerees (
                    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    Tipo        TEXT    NOT NULL,
                    Clave       TEXT    NOT NULL,
                    Detalle     TEXT    NOT NULL DEFAULT '',
                    Ejemplos    TEXT    NOT NULL DEFAULT '',
                    Veces       INTEGER NOT NULL,
                    Primera     TEXT    NOT NULL,
                    Ultima      TEXT    NOT NULL,
                    MapId       INTEGER NOT NULL DEFAULT 0,
                    PersonajeId INTEGER NOT NULL DEFAULT 0,
                    Estado      TEXT    NOT NULL DEFAULT 'nuevo',
                    Notas       TEXT
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_acciones_clave
                    ON ActionsNonGerees (Tipo, Clave);";
            crear.ExecuteNonQuery();
            _basePreparada = Conexion;
        }
    }
}
