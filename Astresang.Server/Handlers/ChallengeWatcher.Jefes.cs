using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Los retos con guion de jefe (criterio <c>Ma=</c> de la tabla) que se juzgan con lo que el
    /// combate ya cuenta (étape D1a-63): «Solo», «no cures a los enemigos», «acaba el turno en línea
    /// con un enemigo»… Las reglas y sus números NO están aquí: vienen de <c>datos/defis_boss.json</c>
    /// (<see cref="FicheroJefes"/>), una regla con sus ajustes y la lista de retos que la siguen. Sin
    /// el fichero no se vigila ninguno, y lo que no se vigila no se impone.
    /// </summary>
    public static partial class ChallengeWatcher
    {
        /// <summary>La regla de los retos de guion de jefe: el detalle va en sus partes.</summary>
        internal const int GuionDeJefe = -1000;

        /// <summary>El fichero de las reglas, en <c>datos/</c>.</summary>
        public const string FicheroJefes = "defis_boss.json";

        /// <summary>Para los tests: leer otro fichero (null: el de <c>datos</c>).</summary>
        internal static string? CheminJefesForce { get; set; }

        /// <summary>Una regla del fichero, con sus ajustes. Lo que no trae vale cero o vacío.</summary>
        internal sealed class ParteJefe
        {
            public string Regla = "";
            public int[] Monstruos = Array.Empty<int>();
            public int Turno, DesdeTurno, Max, Porcentaje;
            public bool Ignora2877;   // D1b-124
            public string Bando = "", Tipo = "";
            public string[] Debe = Array.Empty<string>(), Prohibido = Array.Empty<string>();
            public string[] AtacanteDebe = Array.Empty<string>(), AtacanteProhibido = Array.Empty<string>();
            public string[] VictimaDebe = Array.Empty<string>();
            public bool OAlEmpezar;
            public int[] Elementos = Array.Empty<int>();
            /// <summary>D1b-53 : estados, sortes de desplazamiento, quién lo hace, PA/PM/alcance, oleada.</summary>
            public int[] Estados = Array.Empty<int>(), Caracteristicas = Array.Empty<int>();
            public string[] Tipos = Array.Empty<string>();
            public string Autor = "";
            public int Oleada;
            /// <summary>D1b-59 : hechizos, otros monstruos (quien remata, quien juega), excepciones, estados que hacen
            /// valer la regla, «al menos una vez», un mínimo.</summary>
            public int[] Hechizos = Array.Empty<int>(), Otros = Array.Empty<int>(), Excepto = Array.Empty<int>();
            public int[] SiEstados = Array.Empty<int>(), Mientras = Array.Empty<int>();
            public bool AlMenos;
            public int Min;
            /// <summary>D1b-124: cells to start the fight on, and where each of them lets a turn end.</summary>
            public (int[] Inicio, int[] Fin)[] Zonas = Array.Empty<(int[], int[])>();

            public bool EsDeLosMonstruos(Fighter quien) => Monstruos.Length == 0 || Array.IndexOf(Monstruos, quien.MonsterId) >= 0;
        }

        private static Dictionary<int, List<ParteJefe>>? _partes;
        private static string? _rutaPartes;
        private static DateTime _fechaPartes;
        private static readonly object _candadoPartes = new();
        private static readonly List<ParteJefe> Ninguna = new();

        /// <summary>Las reglas que sigue un reto de guion de jefe. Vacío si no está en el fichero.</summary>
        internal static IReadOnlyList<ParteJefe> PartesDe(int id)
        {
            var todas = LeerPartes();
            return todas != null && todas.TryGetValue(id, out var suyas) ? suyas : Ninguna;
        }

        private static Dictionary<int, List<ParteJefe>>? LeerPartes()
        {
            // Las reglas deducidas se olvidan FUERA del candado del fichero: Regla() toma los dos
            // candados en el otro orden.
            bool cambiado = false;
            try
            {
                string ruta = CheminJefesForce ?? Astresang.Launcher.Paths.Resolve(FicheroJefes);
                lock (_candadoPartes)
                {
                    if (!File.Exists(ruta))
                    {
                        cambiado = _partes != null || _rutaPartes != ruta;
                        (_partes, _rutaPartes) = (null, ruta);
                        return null;
                    }
                    var fecha = File.GetLastWriteTimeUtc(ruta);
                    if (_partes != null && _rutaPartes == ruta && _fechaPartes == fecha) return _partes;

                    var leidas = new Dictionary<int, List<ParteJefe>>();
                    using var doc = JsonDocument.Parse(File.ReadAllText(ruta));
                    if (doc.RootElement.TryGetProperty("reglas", out var reglas) && reglas.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var r in reglas.EnumerateArray())
                        {
                            var parte = Parte(r);
                            if (parte.Regla.Length == 0 || !r.TryGetProperty("retos", out var retos)) continue;
                            foreach (var uno in retos.EnumerateArray())
                            {
                                if (uno.ValueKind != JsonValueKind.Number) continue;
                                int id = uno.GetInt32();
                                if (!leidas.TryGetValue(id, out var suyas)) leidas[id] = suyas = new List<ParteJefe>();
                                suyas.Add(parte);
                            }
                        }
                    }
                    cambiado = true;
                    (_partes, _rutaPartes, _fechaPartes) = (leidas, ruta, fecha);
                    Console.WriteLine($"[Défis] {leidas.Count} défis de script de boss surveillés ({FicheroJefes}).");
                    return leidas;
                }
            }
            catch (Exception ex)
            {
                // Un fichero roto no rompe el combate: no se vigila (ni se impone) ninguno.
                Console.WriteLine($"[Défis] Impossible de lire {FicheroJefes} : {ex.Message}");
                return null;
            }
            finally
            {
                if (cambiado) OlvidarReglas();
            }
        }

        /// <summary>Las reglas deducidas se vuelven a deducir: ha cambiado el fichero.</summary>
        private static void OlvidarReglas()
        {
            lock (_candadoReglas) _reglas.Clear();
        }

        private static ParteJefe Parte(JsonElement r)
        {
            static int Num(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            static string Txt(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            static bool Si(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
            static int[] Nums(JsonElement e, string k)
            {
                var salida = new List<int>();
                if (e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array)
                    foreach (var x in v.EnumerateArray()) if (x.ValueKind == JsonValueKind.Number) salida.Add(x.GetInt32());
                return salida.ToArray();
            }
            static string[] Txts(JsonElement e, string k)
            {
                var salida = new List<string>();
                if (e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array)
                    foreach (var x in v.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) salida.Add(x.GetString() ?? "");
                return salida.ToArray();
            }

            static (int[], int[])[] Zonas(JsonElement e)
            {
                var salida = new List<(int[], int[])>();
                if (e.TryGetProperty("zonas", out var v) && v.ValueKind == JsonValueKind.Array)
                    foreach (var x in v.EnumerateArray()) salida.Add((Nums(x, "inicio"), Nums(x, "fin")));
                return salida.ToArray();
            }

            return new ParteJefe
            {
                Regla = Txt(r, "regla"), Monstruos = Nums(r, "monstruos"), Turno = Num(r, "turno"),
                DesdeTurno = Num(r, "desde_turno"), Max = Num(r, "max"), Porcentaje = Num(r, "porcentaje"),
                Bando = Txt(r, "bando"), Tipo = Txt(r, "tipo"), Debe = Txts(r, "debe"), Prohibido = Txts(r, "prohibido"),
                AtacanteDebe = Txts(r, "atacante_debe"), AtacanteProhibido = Txts(r, "atacante_prohibido"),
                VictimaDebe = Txts(r, "victima_debe"), OAlEmpezar = Si(r, "o_al_empezar"), Elementos = Nums(r, "elementos"),
                Estados = Nums(r, "estados"), Caracteristicas = Nums(r, "caracteristicas"), Tipos = Txts(r, "tipos"),
                Autor = Txt(r, "autor"), Oleada = Num(r, "oleada"),
                Hechizos = Nums(r, "hechizos"), Otros = Nums(r, "otros"), Excepto = Nums(r, "excepto"),
                SiEstados = Nums(r, "si_estados"), Mientras = Nums(r, "mientras"), AlMenos = Si(r, "al_menos"), Min = Num(r, "min"),
                Zonas = Zonas(r),
                Ignora2877 = Si(r, "ignora_2877"),
            };
        }

        // ─── Lo que se apunta del combate para estas reglas ─────────────────────

        private sealed class EstadoJefes
        {
            public readonly Dictionary<long, int> CasillaInicial = new();
            public readonly Dictionary<(long, long), int> AtaquesDelTurno = new();
            public readonly HashSet<long> TurnoSinAndar = new();
            public readonly HashSet<long> YaJugaron = new();
            public readonly HashSet<long> TocadosDesdeSuTurno = new();
            public readonly Dictionary<long, HashSet<int>> Elementos = new();
            public bool AndoElDelTurno;
            /// <summary>Por reto: ¿cumplía ya lo que pide «al empezar o al acabar»?</summary>
            public readonly HashSet<int> CumplioAlEmpezar = new();
            public readonly Senales Senales = new();
        }

        private static readonly ConditionalWeakTable<FightInstance, EstadoJefes> _estadosJefes = new();

        private static EstadoJefes DeJefes(FightInstance fight) => _estadosJefes.GetValue(fight, _ => new EstadoJefes());

        /// <summary>Los retos de guion de jefe en juego, sin romper, con cada una de sus reglas de ese tipo.</summary>
        private static List<(int Id, ParteJefe Parte)> Partes(FightInstance fight, string regla)
        {
            var salida = new List<(int, ParteJefe)>();
            foreach (int id in VivosDe(fight, GuionDeJefe))
                foreach (var parte in PartesDe(id))
                    if (parte.Regla == regla) salida.Add((id, parte));
            return salida;
        }

        private static bool HayPartes(FightInstance fight) => VivosDe(fight, GuionDeJefe).Count > 0;

        // ─── Los avisos ─────────────────────────────────────────────────────────

        private static void JefesAlEmpezar(FightInstance fight)
        {
            var estado = DeJefes(fight);
            foreach (var uno in fight.Azul) if (uno != null) estado.CasillaInicial.TryAdd(uno.Id, uno.CellId);
        }

        private static void JefesAlCaminar(FightInstance fight, Fighter quien, IReadOnlyList<int> camino)
        {
            if (camino.Count < 2 || quien.CellId != camino[camino.Count - 1]) return;
            if (De(fight).Turno == quien.Id) DeJefes(fight).AndoElDelTurno = true;
        }

        private static void JefesTurnStarted(FightInstance fight, Fighter quien)
        {
            var estado = DeJefes(fight);
            estado.AndoElDelTurno = false;
            estado.AtaquesDelTurno.Clear();
            estado.CasillaInicial.TryAdd(quien.Id, quien.CellId);   // sin FightStartedAsync (tests): su primera casilla
            estado.CumplioAlEmpezar.Clear();
            estado.Senales.DesplazadosEsteTurno.Clear();
            if (!Alguno(fight) || !Juzgado(quien)) return;
            foreach (var (id, parte) in Partes(fight, "fin_de_turno"))
            {
                if (parte.OAlEmpezar && Todas(fight, quien, parte.Debe, null, parte)) estado.CumplioAlEmpezar.Add(id);
            }
        }

        /// <summary>Empieza el turno de un enemigo: posiciones al empezar, ilusiones, golpes entre sus turnos.</summary>
        private static async Task JefesInicioTurnoEnemigoAsync(NetworkStream stream, FightInstance fight, Fighter enemigo)
        {
            if (!HayPartes(fight)) return;
            var estado = DeJefes(fight);

            foreach (var (id, parte) in Partes(fight, "inicio_turno_enemigo"))
            {
                if (!enemigo.IsAlive || enemigo.EsInvocado || enemigo.EsIlusion || !parte.EsDeLosMonstruos(enemigo)) continue;
                if (fight.RoundNumber < parte.DesdeTurno) continue;
                if (!Todas(fight, enemigo, parte.Debe, null, parte) || Alguna(fight, enemigo, parte.Prohibido, null, parte))
                    await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} commence son tour là où il ne faut pas");
            }

            foreach (var (id, parte) in Partes(fight, "sin_ilusiones_al_empezar"))
            {
                if (!parte.EsDeLosMonstruos(enemigo) || enemigo.EsInvocado) continue;
                foreach (var otro in fight.Rojo)
                {
                    if (otro == null || !otro.IsAlive || !otro.EsIlusion) continue;
                    await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} commence son tour avec une illusion debout");
                    break;
                }
            }

            await SenalesInicioTurnoEnemigoAsync(stream, fight, enemigo);

            if (!enemigo.EsInvocado && !enemigo.EsIlusion)
            {
                foreach (var (id, _) in Partes(fight, "danado_entre_sus_turnos"))
                {
                    if (estado.YaJugaron.Contains(enemigo.Id) && !estado.TocadosDesdeSuTurno.Contains(enemigo.Id))
                        await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} rejoue sans avoir perdu de vie");
                }
                estado.YaJugaron.Add(enemigo.Id);
                estado.TocadosDesdeSuTurno.Remove(enemigo.Id);
            }
        }

        /// <summary>Empieza el turno de un personaje: dónde tiene que empezarlo.</summary>
        private static async Task JefesInicioTurnoAliadoAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            if (!Juzgado(quien) || !HayPartes(fight)) return;
            foreach (var (id, parte) in Partes(fight, "inicio_turno_aliado"))
            {
                if (fight.RoundNumber < parte.DesdeTurno || !HayMonstruoVivo(fight, parte.Monstruos)) continue;
                if (!Todas(fight, quien, parte.Debe, null, parte) || Alguna(fight, quien, parte.Prohibido, null, parte))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} commence son tour là où il ne faut pas");
            }
        }

        /// <summary>Acaba el turno de alguien: dónde acaba un personaje; si un enemigo ha andado.</summary>
        private static async Task JefesFinDeTurnoAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            if (!HayPartes(fight)) return;
            var estado = DeJefes(fight);

            if (quien.TeamId != 0 && !quien.EsInvocado && !quien.EsIlusion && !estado.AndoElDelTurno)
                estado.TurnoSinAndar.Add(quien.Id);

            if (!Juzgado(quien)) return;
            foreach (var (id, parte) in Partes(fight, "fin_de_turno"))
            {
                if (fight.RoundNumber < parte.DesdeTurno) continue;   // D1b-124 (487)
                bool bien = Todas(fight, quien, parte.Debe, null, parte) || estado.CumplioAlEmpezar.Contains(id);
                if (!bien || Alguna(fight, quien, parte.Prohibido, null, parte))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} finit son tour là où il ne faut pas");
            }
        }

        /// <summary>Alguien pierde vida: quién, de quién, desde dónde y con qué.</summary>
        private static async Task JefesDanoAsync(NetworkStream stream, FightInstance fight, Fighter quien, Fighter? quienPega,
                                                 int elemento, DamageSource origen)
        {
            if (!HayPartes(fight)) return;
            var estado = DeJefes(fight);
            bool enemigo = quien.TeamId != 0;
            bool loHaceElBandoAzul = quienPega != null && quienPega.TeamId == 0;

            if (enemigo)
            {
                estado.TocadosDesdeSuTurno.Add(quien.Id);
                if (elemento > 0)
                {
                    if (!estado.Elementos.TryGetValue(quien.Id, out var suyos)) estado.Elementos[quien.Id] = suyos = new HashSet<int>();
                    suyos.Add(elemento);
                }
            }

            foreach (var (id, parte) in Partes(fight, "invocaciones_enemigas_intactas"))
                if (enemigo && quien.EsInvocado && loHaceElBandoAzul)
                    await RomperUnoAsync(stream, fight, id, $"{quienPega!.Name} inflige des dégâts à l'invocation {quien.Name}");

            foreach (var (id, parte) in Partes(fight, "sin_danar_con_invocaciones"))
                if (enemigo && !quien.EsInvocado && loHaceElBandoAzul && HayInvocacionEnemiga(fight))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} perd de la vie avec des invocations ennemies debout");

            foreach (var (id, parte) in Partes(fight, "sin_dano_de_empuje"))
            {
                if (origen != DamageSource.Collision) continue;
                bool cuenta = parte.Bando == "aliados" ? Juzgado(quien) : enemigo && loHaceElBandoAzul;
                if (cuenta) await RomperUnoAsync(stream, fight, id, $"{quien.Name} perd de la vie à cause d'une poussée");
            }

            foreach (var (id, parte) in Partes(fight, "enemigos_no_se_danan"))
                if (enemigo && quienPega != null && quienPega.TeamId != 0 && quienPega.Id != quien.Id)
                    await RomperUnoAsync(stream, fight, id, $"{quienPega.Name} inflige des dégâts à {quien.Name}, de son camp");

            foreach (var (id, parte) in Partes(fight, "jefe_sin_dano_antes"))
                if (enemigo && loHaceElBandoAzul && parte.Monstruos.Length > 0 && parte.EsDeLosMonstruos(quien) && QuedaOtroEnemigo(fight, parte.Monstruos))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} perd de la vie avant que les autres tombent");

            if (enemigo && loHaceElBandoAzul) await SenalesDanoAsync(stream, fight, quien, quienPega!);

            if (!enemigo || !loHaceElBandoAzul || origen != DamageSource.Direct) return;
            int lejos = MapGeometry.Distance(quienPega!.CellId, quien.CellId);

            foreach (var (id, parte) in Partes(fight, "dano_prohibido"))
            {
                if (!parte.EsDeLosMonstruos(quien)) continue;
                if (parte.Estados.Length > 0 && !TieneAlgunEstado(quien, parte.Estados)) continue;   // D1b-59 (1041)
                bool cac = lejos <= 1;
                if ((parte.Tipo == "cuerpo_a_cuerpo" && cac) || (parte.Tipo == "distancia" && !cac))
                    await RomperUnoAsync(stream, fight, id, $"{quienPega.Name} frappe {quien.Name} " + (cac ? "au corps à corps" : "à distance"));
            }

            if (!Juzgado(quienPega)) return;
            foreach (var (id, parte) in Partes(fight, "al_danar"))
            {
                if (!Todas(fight, quienPega, parte.AtacanteDebe, quien, parte) || Alguna(fight, quienPega, parte.AtacanteProhibido, quien, parte)
                    || !Todas(fight, quien, parte.VictimaDebe, null, parte))
                    await RomperUnoAsync(stream, fight, id, $"{quienPega.Name} frappe {quien.Name} depuis là où il ne faut pas");
            }
        }

        private static async Task JefesCuraAsync(NetworkStream stream, FightInstance fight, Fighter quienCura, Fighter curado)
        {
            if (!HayPartes(fight)) return;
            foreach (var (id, parte) in Partes(fight, "sin_curas"))
            {
                bool cuenta = parte.Bando == "aliados" ? curado.TeamId == 0 : curado.TeamId != 0;
                if (cuenta) await RomperUnoAsync(stream, fight, id, $"{quienCura.Name} soigne {curado.Name}");
            }
        }

        private static async Task JefesLanzaAsync(NetworkStream stream, FightInstance fight, Fighter quien, Fighter? victima)
        {
            if (victima == null || victima.TeamId == 0 || !HayPartes(fight)) return;
            var estado = DeJefes(fight);
            var clave = (quien.Id, victima.Id);
            estado.AtaquesDelTurno[clave] = estado.AtaquesDelTurno.TryGetValue(clave, out int n) ? n + 1 : 1;
            foreach (var (id, parte) in Partes(fight, "ataques_por_turno"))
            {
                if (estado.AtaquesDelTurno[clave] > Math.Max(1, parte.Max))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} attaque {estado.AtaquesDelTurno[clave]} fois {victima.Name} pendant son tour");
            }
        }

        /// <summary>Cae alguien, de cualquier bando.</summary>
        private static async Task JefesMuerteAsync(NetworkStream stream, FightInstance fight, Fighter victima, Fighter? quienRemata)
        {
            if (!HayPartes(fight)) return;
            var estado = DeJefes(fight);
            bool enemigo = victima.TeamId != 0;
            bool invocado = victima.EsInvocado || victima.EsIlusion;
            bool loHaceElBandoAzul = quienRemata != null && quienRemata.TeamId == 0;

            foreach (var (id, parte) in Partes(fight, "invocaciones_aliadas_vivas"))
                if (!enemigo && victima.EsInvocado && quienRemata != null && quienRemata.TeamId != 0)
                    await RomperUnoAsync(stream, fight, id, $"{quienRemata.Name} achève l'invocation {victima.Name}");

            foreach (var (id, parte) in Partes(fight, "invocaciones_enemigas_no_rematadas"))
                if (enemigo && victima.EsInvocado && loHaceElBandoAzul)
                    await RomperUnoAsync(stream, fight, id, $"{quienRemata!.Name} achève l'invocation {victima.Name}");

            if (invocado) return;
            SenalesMuerte(fight, victima);

            foreach (var (id, parte) in Partes(fight, "nadie_cae_antes_del_turno"))
            {
                if (parte.Bando != "todos" && !enemigo) continue;
                if (fight.RoundNumber < parte.Turno)
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe au tour {fight.RoundNumber}");
            }

            if (!enemigo) return;

            foreach (var (id, parte) in Partes(fight, "monstruo_el_ultimo"))
                if (parte.EsDeLosMonstruos(victima) && parte.Monstruos.Length > 0 && QuedaOtroEnemigo(fight, parte.Monstruos))
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe alors qu'il reste d'autres ennemis");

            foreach (var (id, parte) in Partes(fight, "matar_con_jefe_bajo"))
            {
                if (parte.Monstruos.Length == 0 || parte.EsDeLosMonstruos(victima)) continue;
                foreach (var jefe in fight.Rojo)
                {
                    if (jefe == null || !jefe.IsAlive || jefe.EsInvocado || !parte.EsDeLosMonstruos(jefe)) continue;
                    if ((long)jefe.CurrentHP * 100 < (long)jefe.MaxHP * parte.Porcentaje) continue;
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avec {jefe.Name} à plus de {parte.Porcentaje} % de vie");
                    break;
                }
            }

            foreach (var (id, _) in Partes(fight, "turno_sin_pm_antes_de_caer"))
                if (!estado.TurnoSinAndar.Contains(victima.Id))
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe sans avoir joué un tour sans se déplacer");

            foreach (var (id, parte) in Partes(fight, "elementos_antes_de_caer"))
            {
                estado.Elementos.TryGetValue(victima.Id, out var sufridos);
                foreach (int elemento in parte.Elementos)
                {
                    if (sufridos != null && sufridos.Contains(elemento)) continue;
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe sans avoir subi l'élément {elemento}");
                    break;
                }
            }
        }

        /// <summary>Al final, ganado: cuántos personajes y en cuántos turnos.</summary>
        private static async Task JefesAlFinalAsync(NetworkStream stream, FightInstance fight)
        {
            if (!HayPartes(fight)) return;
            foreach (var (id, parte) in Partes(fight, "personajes_max"))
            {
                int personajes = 0;
                foreach (var uno in fight.Azul) if (uno != null && EsDresseur(uno)) personajes++;
                if (personajes > parte.Max)
                    await RomperUnoAsync(stream, fight, id, $"{personajes} personnages, il en fallait {parte.Max} au plus");
            }
            await SenalesAlFinalAsync(stream, fight);
            foreach (var (id, parte) in Partes(fight, "ganar_antes_del_turno"))
            {
                if (parte.Turno > 0 && fight.RoundNumber >= parte.Turno)
                    await RomperUnoAsync(stream, fight, id, $"gagné au tour {fight.RoundNumber}, il fallait gagner avant le tour {parte.Turno}");
            }
        }

        // ─── Las condiciones de posición ────────────────────────────────────────

        private static bool Todas(FightInstance fight, Fighter quien, string[] conds, Fighter? otro, ParteJefe parte)
        {
            foreach (string c in conds) if (!Cumple(fight, quien, c, otro, parte)) return false;
            return true;
        }

        private static bool Alguna(FightInstance fight, Fighter quien, string[] conds, Fighter? otro, ParteJefe parte)
        {
            foreach (string c in conds) if (Cumple(fight, quien, c, otro, parte)) return true;
            return false;
        }

        /// <summary>
        /// Una condición del fichero sobre <paramref name="quien"/>: «contrario» es del otro bando y
        /// «compañero» del suyo (sin él); <paramref name="otro"/> es la víctima de un golpe. Una
        /// condición que no se entiende no se cumple (y se apunta en el registro).
        /// </summary>
        internal static bool Cumple(FightInstance fight, Fighter quien, string cond, Fighter? otro, ParteJefe parte)
        {
            string[] trozos = cond.Split(':');
            switch (trozos[0])
            {
                case "linea_contrario": return AlgunoDe(fight, quien, contrarios: true, o => EnLinea(quien, o));
                case "linea_companero": return AlgunoDe(fight, quien, contrarios: false, o => EnLinea(quien, o));
                case "diagonal_contrario": return AlgunoDe(fight, quien, contrarios: true, o => EnDiagonal(quien, o));
                case "diagonal_companero": return AlgunoDe(fight, quien, contrarios: false, o => EnDiagonal(quien, o));
                case "contrario_entre" when trozos.Length == 3:
                    return AlgunoDe(fight, quien, contrarios: true, o => Entre(quien, o, trozos[1], trozos[2]));
                case "companero_entre" when trozos.Length == 3:
                    return AlgunoDe(fight, quien, contrarios: false, o => Entre(quien, o, trozos[1], trozos[2]));
                case "ve_contrario":
                    MapManager.LosBlockingCells.TryGetValue(fight.MapId, out var tapan);
                    return AlgunoDe(fight, quien, contrarios: true, o => MapGeometry.HasLineOfSight(o.CellId, quien.CellId, tapan));
                case "adyacente_alguien":
                    return AlgunoDe(fight, quien, contrarios: true, o => MapGeometry.Distance(quien.CellId, o.CellId) == 1)
                           || AlgunoDe(fight, quien, contrarios: false, o => MapGeometry.Distance(quien.CellId, o.CellId) == 1);
                case "adyacente_monstruo":
                    return AlgunoDe(fight, quien, contrarios: true,
                                    o => parte.EsDeLosMonstruos(o) && MapGeometry.Distance(quien.CellId, o.CellId) == 1);
                case "casilla_inicial":
                    return !DeJefes(fight).CasillaInicial.TryGetValue(quien.Id, out int celda) || celda == quien.CellId;
                // D1b-124: a state of the rule, a glyph of one of its spells, either.
                case "en_estado": return TieneAlgunEstado(quien, parte.Estados);
                case "en_glifo": return EnUnGlifo(fight, quien, parte.Hechizos);
                case "en_estado_o_glifo": return TieneAlgunEstado(quien, parte.Estados) || EnUnGlifo(fight, quien, parte.Hechizos);
                case "linea_victima": return otro != null && EnLinea(quien, otro);
                case "linea_o_diagonal_victima": return otro != null && (EnLinea(quien, otro) || EnDiagonal(quien, otro));
            }
            Console.WriteLine($"[Défis] Condition inconnue dans {FicheroJefes} : « {cond} ».");
            return false;
        }

        private static bool AlgunoDe(FightInstance fight, Fighter quien, bool contrarios, Func<Fighter, bool> que)
        {
            var lista = (quien.TeamId == 0) == contrarios ? fight.Rojo : fight.Azul;
            foreach (var o in lista)
            {
                if (o == null || !o.IsAlive || o.Id == quien.Id) continue;
                if (que(o)) return true;
            }
            return false;
        }

        private static bool EnLinea(Fighter a, Fighter b)
        {
            var (x, y) = MapGeometry.CellToPoint(a.CellId);
            var (ox, oy) = MapGeometry.CellToPoint(b.CellId);
            return (x == ox) != (y == oy);
        }

        private static bool EnDiagonal(Fighter a, Fighter b)
        {
            var (x, y) = MapGeometry.CellToPoint(a.CellId);
            var (ox, oy) = MapGeometry.CellToPoint(b.CellId);
            int dx = Math.Abs(ox - x), dy = Math.Abs(oy - y);
            return dx != 0 && dx == dy;
        }

        private static bool Entre(Fighter a, Fighter b, string desde, string hasta)
        {
            int d = MapGeometry.Distance(a.CellId, b.CellId);
            return int.TryParse(desde, out int min) && int.TryParse(hasta, out int max) && d >= min && d <= max;
        }

        private static bool HayInvocacionEnemiga(FightInstance fight)
        {
            foreach (var uno in fight.Rojo) if (uno != null && uno.IsAlive && uno.EsInvocado) return true;
            return false;
        }

        private static bool HayMonstruoVivo(FightInstance fight, int[] monstruos)
        {
            foreach (var uno in fight.Rojo)
                if (uno != null && uno.IsAlive && (monstruos.Length == 0 || Array.IndexOf(monstruos, uno.MonsterId) >= 0)) return true;
            return false;
        }

        /// <summary>¿Queda en pie algún enemigo (sin invocaciones) que no sea de esos monstruos?</summary>
        private static bool QuedaOtroEnemigo(FightInstance fight, int[] monstruos)
        {
            foreach (var uno in fight.Rojo)
            {
                if (uno == null || !uno.IsAlive || uno.EsInvocado || uno.EsIlusion) continue;
                if (Array.IndexOf(monstruos, uno.MonsterId) < 0) return true;
            }
            return false;
        }
    }
}
