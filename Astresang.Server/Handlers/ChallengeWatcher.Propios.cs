using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Los retos de guion de jefe «propios de un jefe» (étape D1b-59): los que nombran monstruos,
    /// hechizos o estados de un jefe concreto (los kuapas, el Farol de los Espiritasesinos, el
    /// Rinku…). Las reglas son genéricas y los ids vienen de <c>datos/defis_boss.json</c>: aquí no
    /// hay ni un número de monstruo, de hechizo ni de estado. Lo que llega por el bus
    /// (<see cref="FightEvents.PierdeVida"/>, <see cref="FightEvents.Lanza"/>,
    /// <see cref="FightEvents.SaltaPor"/>) se apunta y se anuncia en el juicio siguiente, como en
    /// D1b-53.
    /// </summary>
    public static partial class ChallengeWatcher
    {
        /// <summary>Lo que se apunta de un combate para estas reglas.</summary>
        internal sealed class Propios
        {
            /// <summary>El último golpe que ha recibido cada uno: quién y con qué hechizo.</summary>
            public readonly Dictionary<long, (long Autor, int Hechizo, int MonstruoAutor)> UltimoGolpe = new();
            /// <summary>Por víctima: los autores distintos de los golpes de «dano_de_monstruo».</summary>
            public readonly Dictionary<(int Reto, long Victima), HashSet<long>> AutoresDelDano = new();
            /// <summary>Los monstruos que han lanzado el hechizo pedido en su turno.</summary>
            public readonly HashSet<long> LanzoEnSuTurno = new();
            /// <summary>Los estados en los que ha entrado cada uno (por el bus).</summary>
            public readonly Dictionary<long, HashSet<int>> EstadosVistos = new();
            /// <summary>Cuántos estados ha cogido cada uno en una ronda.</summary>
            public readonly Dictionary<(long, int), int> CambiosEnRonda = new();
            /// <summary>Los combatientes vistos, en el orden en que aparecen (invocaciones incluidas).</summary>
            public readonly List<long> Aparicion = new();
            public readonly Dictionary<long, (int Monstruo, long Invocador, int MonstruoInvocador)> Fichas = new();
            /// <summary>Cuántos turnos ha empezado cada uno.</summary>
            public readonly Dictionary<long, int> TurnosEmpezados = new();
            /// <summary>Los monstruos (su id de monstruo) que han caído.</summary>
            public readonly HashSet<int> MonstruosCaidos = new();
            /// <summary>Los retos «al menos una vez» que ya se han cumplido.</summary>
            public readonly HashSet<int> Logrados = new();
            /// <summary>Cuántos ha rematado cada clave (ronda, turno, autor) para «matar_varios».</summary>
            public readonly Dictionary<(int, long, long), int> Remates = new();
            /// <summary>Memoria elemental: lo que un monstruo le ha hecho a cada personaje desde su turno, y lo que puede usar.</summary>
            public readonly Dictionary<long, HashSet<int>> Recibidos = new();
            public readonly Dictionary<long, HashSet<int>> Permitidos = new();
            /// <summary>Atacados a distancia desde su último turno, y los que ya han jugado.</summary>
            public readonly HashSet<long> TocadosADistancia = new();
            public readonly HashSet<long> YaJugaron = new();
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance, Propios> _propios = new();

        internal static Propios DePropios(FightInstance fight) => _propios.GetValue(fight, _ => new Propios());

        private static bool Esta(int[] lista, int valor) => Array.IndexOf(lista, valor) >= 0;

        /// <summary>¿Es de los que nombra la regla? Con <c>monstruos</c>: ésos (invocaciones incluidas); si no, los enemigos sin invocaciones.</summary>
        private static bool Nombrado(ParteJefe parte, Fighter quien)
        {
            if (quien.EsIlusion || Esta(parte.Excepto, quien.MonsterId)) return false;
            return parte.Monstruos.Length > 0 ? Esta(parte.Monstruos, quien.MonsterId) : quien.TeamId != 0 && !quien.EsInvocado;
        }

        private static bool HaEstadoEn(FightInstance fight, Fighter quien, int[] estados)
        {
            if (TieneAlgunEstado(quien, estados)) return true;
            if (!DePropios(fight).EstadosVistos.TryGetValue(quien.Id, out var vistos)) return false;
            foreach (int e in estados) if (vistos.Contains(e)) return true;
            return false;
        }

        /// <summary>Apunta los combatientes nuevos (invocaciones) en el orden en que aparecen.</summary>
        private static void VerAparecer(FightInstance fight)
        {
            if (!HayPartes(fight)) return;
            var p = DePropios(fight);
            foreach (var lista in new[] { fight.Rojo, fight.Azul })
            {
                foreach (var uno in lista)
                {
                    if (uno == null || p.Fichas.ContainsKey(uno.Id)) continue;
                    var invocador = uno.EsInvocado ? fight.Buscar(uno.Invocador) : null;
                    p.Fichas[uno.Id] = (uno.MonsterId, uno.Invocador, invocador?.MonsterId ?? 0);
                    p.Aparicion.Add(uno.Id);
                    if (!uno.EsInvocado) continue;
                    foreach (var (id, parte) in Partes(fight, "sin_invocar"))
                        if (Esta(parte.Monstruos, uno.MonsterId)) Apuntar(fight, id, $"apparition de l'invocation {uno.Name}");
                }
            }
        }

        // ─── Lo que llega por el bus ─────────────────────────────────────────────

        internal static void PropiosAlPerderVida(FightInstance fight, PerdidaDeVida perdida)
        {
            if (fight == null || !Alguno(fight) || !HayPartes(fight)) return;
            var quien = fight.Buscar(perdida.Quien);
            if (quien == null) return;
            var autor = perdida.Autor != 0 ? fight.Buscar(perdida.Autor) : null;
            var p = DePropios(fight);
            p.UltimoGolpe[quien.Id] = (perdida.Autor, perdida.Hechizo, autor?.MonsterId ?? 0);

            foreach (var (id, parte) in Partes(fight, "sin_efecto_de_hechizo"))
            {
                if (perdida.Hechizo == 0 || !Esta(parte.Hechizos, perdida.Hechizo)) continue;
                if (!EsDelBando(parte, quien) || Esta(parte.Excepto, quien.MonsterId) || !LoHace(parte, autor)) continue;
                Apuntar(fight, id, $"{quien.Name} subit le sort {perdida.Hechizo}");
            }

            foreach (var (id, parte) in Partes(fight, "dano_de_monstruo"))
            {
                if (autor == null || !Esta(parte.Otros, autor.MonsterId) || !EsDelBando(parte, quien)) continue;
                if (!p.AutoresDelDano.TryGetValue((id, quien.Id), out var autores)) p.AutoresDelDano[(id, quien.Id)] = autores = new HashSet<long>();
                autores.Add(autor.Id);
                if (autores.Count > Math.Max(0, parte.Max))
                    Apuntar(fight, id, $"{quien.Name} perd de la vie à cause de {autor.Name} ({autores.Count} fois)");
            }

            // Memoria elemental: lo que un monstruo le hace a un personaje.
            if (autor != null && autor.TeamId != 0 && Juzgado(quien) && perdida.Elemento >= 0)
            {
                if (!p.Recibidos.TryGetValue(quien.Id, out var rec)) p.Recibidos[quien.Id] = rec = new HashSet<int>();
                rec.Add(perdida.Elemento);
            }
        }

        internal static void PropiosAlLanzar(FightInstance fight, Fighter quien, Lanzamiento lanzamiento)
        {
            if (fight == null || quien == null || !Alguno(fight) || !HayPartes(fight)) return;
            var p = DePropios(fight);

            foreach (var (id, parte) in Partes(fight, "hechizo_prohibido"))
                if (quien.TeamId == 0 && string.IsNullOrEmpty(lanzamiento.Origen) && Esta(parte.Hechizos, lanzamiento.Hechizo))
                    Apuntar(fight, id, $"{quien.Name} lance le sort {lanzamiento.Hechizo}");

            foreach (var (id, parte) in Partes(fight, "trampa_prohibida"))
                if (!string.IsNullOrEmpty(lanzamiento.Origen) && Esta(parte.Hechizos, lanzamiento.Hechizo))
                    Apuntar(fight, id, $"déclenchement du piège ou du glyphe {lanzamiento.Hechizo}");

            foreach (var (_, parte) in Partes(fight, "lanza_cada_turno"))
                if (Esta(parte.Monstruos, quien.MonsterId) && Esta(parte.Hechizos, lanzamiento.Hechizo))
                    p.LanzoEnSuTurno.Add(quien.Id);

            // El hechizo cae sobre alguien aunque no le quite vida (un estado, una transformación).
            var objetivo = lanzamiento.Objetivo != 0 ? fight.Buscar(lanzamiento.Objetivo) : null;
            if (objetivo == null) return;
            foreach (var (id, parte) in Partes(fight, "sin_efecto_de_hechizo"))
            {
                if (!Esta(parte.Hechizos, lanzamiento.Hechizo)) continue;
                if (!EsDelBando(parte, objetivo) || Esta(parte.Excepto, objetivo.MonsterId) || !LoHace(parte, quien)) continue;
                Apuntar(fight, id, $"{objetivo.Name} subit le sort {lanzamiento.Hechizo} de {quien.Name}");
            }
        }

        internal static void PropiosAlSaltarPor(FightInstance fight, Fighter quien, string disparador, Fighter fuente)
        {
            if (fight == null || quien == null || string.IsNullOrEmpty(disparador) || !Alguno(fight) || !HayPartes(fight)) return;
            int estado = EstadoQueEntra(disparador);
            if (estado == 0) return;
            var p = DePropios(fight);
            if (!p.EstadosVistos.TryGetValue(quien.Id, out var vistos)) p.EstadosVistos[quien.Id] = vistos = new HashSet<int>();
            vistos.Add(estado);

            var clave = (quien.Id, fight.RoundNumber);
            int veces = p.CambiosEnRonda[clave] = p.CambiosEnRonda.TryGetValue(clave, out int n) ? n + 1 : 1;
            foreach (var (id, parte) in Partes(fight, "cambios_de_estado_max"))
                if (Esta(parte.Monstruos, quien.MonsterId) && veces > Math.Max(1, parte.Max))
                    Apuntar(fight, id, $"{quien.Name} change {veces} fois d'état à la ronde {fight.RoundNumber}");
        }

        // ─── Lo que se juzga en los avisos del combate ───────────────────────────

        private static void PropiosTurnStarted(FightInstance fight, Fighter quien)
        {
            if (!Alguno(fight) || !HayPartes(fight)) return;
            VerAparecer(fight);
            var p = DePropios(fight);
            p.TurnosEmpezados[quien.Id] = p.TurnosEmpezados.TryGetValue(quien.Id, out int n) ? n + 1 : 1;
            p.LanzoEnSuTurno.Remove(quien.Id);
            if (Juzgado(quien))
            {
                // Lo que le han hecho desde su turno anterior es lo que puede usar en éste.
                p.Permitidos[quien.Id] = p.Recibidos.TryGetValue(quien.Id, out var rec) ? rec : new HashSet<int>();
                p.Recibidos[quien.Id] = new HashSet<int>();
            }
        }

        private static async Task PropiosInicioTurnoEnemigoAsync(NetworkStream stream, FightInstance fight, Fighter enemigo)
        {
            if (!HayPartes(fight)) return;
            var p = DePropios(fight);
            await RomperLosApuntadosAsync(stream, fight);

            foreach (var (id, parte) in Partes(fight, "invocacion_antes_del_invocador"))
            {
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || !uno.EsInvocado || uno.Invocador != enemigo.Id || !Esta(parte.Monstruos, uno.MonsterId)) continue;
                    await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} rejoue avec {uno.Name} debout");
                    break;
                }
            }

            foreach (var (id, parte) in Partes(fight, "invocacion_max_turnos"))
            {
                if (!Esta(parte.Monstruos, enemigo.MonsterId) || (parte.Tipo != "todos" && !enemigo.EsInvocado)) continue;
                int turnos = p.TurnosEmpezados.TryGetValue(enemigo.Id, out int t) ? t : 1;
                if (turnos > Math.Max(0, parte.Max))
                    await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} commence son tour n° {turnos} toujours debout");
            }

            foreach (var (id, parte) in Partes(fight, "max_vivos"))
            {
                if (parte.Tipo == "fin" || !Esta(parte.Otros, enemigo.MonsterId)) continue;
                int vivos = CuantosVivos(fight, parte.Monstruos);
                if (vivos > parte.Max) await RomperUnoAsync(stream, fight, id, $"{vivos} debout au début du tour de {enemigo.Name}");
            }

            if (Esta(MonstruosDe(fight, "atacado_a_distancia_entre_sus_turnos"), enemigo.MonsterId))
            {
                foreach (var (id, parte) in Partes(fight, "atacado_a_distancia_entre_sus_turnos"))
                {
                    if (!Esta(parte.Monstruos, enemigo.MonsterId) || fight.RoundNumber < Math.Max(1, parte.DesdeTurno)) continue;
                    if (p.YaJugaron.Contains(enemigo.Id) && !p.TocadosADistancia.Contains(enemigo.Id))
                        await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} rejoue sans avoir été attaqué à distance");
                }
                p.YaJugaron.Add(enemigo.Id);
                p.TocadosADistancia.Remove(enemigo.Id);
            }
        }

        private static async Task PropiosFinDeTurnoAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            if (!HayPartes(fight)) return;
            VerAparecer(fight);
            var p = DePropios(fight);
            await RomperLosApuntadosAsync(stream, fight);

            foreach (var (id, parte) in Partes(fight, "lanza_cada_turno"))
                if (quien.IsAlive && Esta(parte.Monstruos, quien.MonsterId) && !p.LanzoEnSuTurno.Contains(quien.Id))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} finit son tour sans lancer le sort demandé");

            foreach (var (id, parte) in Partes(fight, "max_vivos"))
            {
                if (parte.Tipo != "fin" || !Esta(parte.Otros, quien.MonsterId)) continue;
                int vivos = CuantosVivos(fight, parte.Monstruos);
                if (vivos > parte.Max) await RomperUnoAsync(stream, fight, id, $"{vivos} debout à la fin du tour de {quien.Name}");
            }

            foreach (var (id, parte) in Partes(fight, "fin_turno_enemigo"))
                if (quien.TeamId != 0 && quien.IsAlive && Esta(parte.Monstruos, quien.MonsterId) && Alguna(fight, quien, parte.Prohibido, null, parte))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} finit son tour là où il ne faut pas");
        }

        private static async Task PropiosDanoAsync(NetworkStream stream, FightInstance fight, Fighter quien, Fighter? quienPega,
                                                   int elemento, DamageSource origen)
        {
            if (!HayPartes(fight)) return;
            var p = DePropios(fight);
            bool enemigo = quien.TeamId != 0;
            bool azul = quienPega != null && quienPega.TeamId == 0;

            foreach (var (id, parte) in Partes(fight, "dano_en_estado"))
            {
                if (!enemigo || !LoHace(parte, quienPega) || !Nombrado(parte, quien)) continue;
                bool mal = parte.Tipo switch
                {
                    "prohibido" => TieneAlgunEstado(quien, parte.Estados),
                    "tras_visto" => HaEstadoEn(fight, quien, parte.Estados),
                    _ => !TieneAlgunEstado(quien, parte.Estados),
                };
                if (mal) await RomperUnoAsync(stream, fight, id, $"{quien.Name} perd de la vie dans un état interdit");
            }

            foreach (var (id, parte) in Partes(fight, "dano_atacante_en_estado"))
            {
                if (!enemigo || !azul || !Nombrado(parte, quien)) continue;
                bool tiene = TieneAlgunEstado(quienPega!, parte.Estados);
                if (parte.Tipo == "prohibido" ? tiene : !tiene)
                    await RomperUnoAsync(stream, fight, id, $"{quienPega!.Name} frappe {quien.Name} dans un état interdit");
            }

            foreach (var (id, parte) in Partes(fight, "sin_dano_a"))
            {
                if (!enemigo || quien.EsIlusion || !LoHace(parte, quienPega)) continue;
                if (parte.Monstruos.Length > 0 ? !Esta(parte.Monstruos, quien.MonsterId) : Esta(parte.Excepto, quien.MonsterId)) continue;
                if (parte.Mientras.Length > 0 && !HayMonstruoVivo(fight, parte.Mientras)) continue;
                await RomperUnoAsync(stream, fight, id, $"{quien.Name} perd de la vie");
            }

            if (enemigo && azul && origen == DamageSource.Direct)
            {
                if (MapGeometry.Distance(quienPega!.CellId, quien.CellId) > 1) p.TocadosADistancia.Add(quien.Id);

                if (Juzgado(quienPega) && elemento >= 0)
                {
                    foreach (var (id, _) in Partes(fight, "memoria_elemental"))
                    {
                        p.Permitidos.TryGetValue(quienPega.Id, out var permitidos);
                        if (permitidos == null || !permitidos.Contains(elemento))
                            await RomperUnoAsync(stream, fight, id, $"{quienPega.Name} frappe avec l'élément {elemento} sans l'avoir subi");
                    }
                }
            }

            await RomperLosApuntadosAsync(stream, fight);
        }

        private static async Task PropiosMuerteAsync(NetworkStream stream, FightInstance fight, Fighter victima, Fighter? quienRemata)
        {
            if (!HayPartes(fight)) return;
            VerAparecer(fight);
            var p = DePropios(fight);
            bool enemigo = victima.TeamId != 0;
            bool azul = quienRemata != null && quienRemata.TeamId == 0;
            if (!enemigo || victima.EsIlusion) return;

            foreach (var (id, parte) in Partes(fight, "no_rematar"))
                if (Esta(parte.Monstruos, victima.MonsterId) && LoHace(parte, quienRemata))
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe" + (quienRemata != null ? $" par {quienRemata.Name}" : ""));

            foreach (var (id, parte) in Partes(fight, "matar_en_estado"))
            {
                if (!Nombrado(parte, victima) || !LoHace(parte, quienRemata)) continue;
                if (parte.SiEstados.Length > 0 && !TieneAlgunEstado(victima, parte.SiEstados)) continue;
                bool mal = parte.Tipo switch
                {
                    "prohibido" => TieneAlgunEstado(victima, parte.Estados),
                    "visto" => !HaEstadoEn(fight, victima, parte.Estados),
                    _ => !TieneAlgunEstado(victima, parte.Estados),
                };
                if (mal) await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe dans un état interdit");
            }

            foreach (var (id, parte) in Partes(fight, "matar_lejos_en_estado"))
            {
                if (!Nombrado(parte, victima) || !TieneAlgunEstado(victima, parte.Estados)) continue;
                if (HayAlguienCerca(fight, victima, Math.Max(0, parte.Max)))
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe à {parte.Max} cases ou moins de quelqu'un");
            }

            foreach (var (id, parte) in Partes(fight, "rematador_en_estado"))
                if (azul && Nombrado(parte, victima) && !TieneAlgunEstado(quienRemata!, parte.Estados))
                    await RomperUnoAsync(stream, fight, id, $"{quienRemata!.Name} achève {victima.Name} sans l'état demandé");

            foreach (var (id, parte) in Partes(fight, "monstruos_primero"))
            {
                if (victima.EsInvocado || EsDeLosPrimeros(parte, victima)) continue;
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || uno.Id == victima.Id || uno.EsInvocado || uno.EsIlusion || !EsDeLosPrimeros(parte, uno)) continue;
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avec {uno.Name} toujours debout");
                    break;
                }
            }

            foreach (var (id, parte) in Partes(fight, "uno_antes_de"))
            {
                if (!Esta(parte.Otros, victima.MonsterId)) continue;
                bool alguno = false;
                foreach (int m in parte.Monstruos) alguno |= p.MonstruosCaidos.Contains(m);
                if (!alguno) await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avant tous les autres");
            }

            foreach (var (id, parte) in Partes(fight, "rematado_por"))
            {
                // D1b-124: with no "monstruos", every enemy that is no summon (1096).
                if (!Nombrado(parte, victima)) continue;
                // Rematado por uno de los «otros» (un monstruo, o la invocación de un aliado), o con uno de los «hechizos».
                bool bien = (quienRemata != null && quienRemata.Id != victima.Id && quienRemata.MonsterId != 0 && Esta(parte.Otros, quienRemata.MonsterId))
                            || (parte.Hechizos.Length > 0 && p.UltimoGolpe.TryGetValue(victima.Id, out var golpe) && Esta(parte.Hechizos, golpe.Hechizo))
                            || (parte.Estados.Length > 0 && TieneAlgunEstado(victima, parte.Estados));   // D1b-124 (482)
                if (parte.AlMenos) { if (bien) p.Logrados.Add(id); }
                else if (!bien) await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe par {quienRemata?.Name ?? "personne"}, pas par qui il faut");
            }

            foreach (var (id, parte) in Partes(fight, "matar_varios"))
            {
                if (!Esta(parte.Monstruos, victima.MonsterId) || quienRemata == null) continue;
                bool mismoAutor = parte.Tipo == "mismo_autor";
                if (mismoAutor ? !Esta(parte.Otros, quienRemata.MonsterId) : !azul) continue;
                var clave = (fight.RoundNumber, De(fight).Turno, mismoAutor ? quienRemata.Id : 0L);
                int n = p.Remates[clave] = p.Remates.TryGetValue(clave, out int r) ? r + 1 : 1;
                if (n >= Math.Max(2, parte.Min)) p.Logrados.Add(id);
            }

            foreach (var (id, parte) in Partes(fight, "sin_vivos_al_matar"))
            {
                if (Esta(parte.Monstruos, victima.MonsterId) || !LoHace(parte, quienRemata)) continue;
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || uno.Id == victima.Id || !Esta(parte.Monstruos, uno.MonsterId)) continue;
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avec {uno.Name} sur le terrain");
                    break;
                }
            }

            foreach (var (id, parte) in Partes(fight, "orden_de_invocacion"))
            {
                if (!Esta(parte.Monstruos, victima.MonsterId)) continue;
                int suyo = p.Aparicion.IndexOf(victima.Id);
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || uno.Id == victima.Id || !Esta(parte.Monstruos, uno.MonsterId)) continue;
                    int otro = p.Aparicion.IndexOf(uno.Id);
                    if (otro < 0 || suyo < 0 || otro > suyo) continue;
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avant {uno.Name}, invoqué avant");
                    break;
                }
            }

            p.MonstruosCaidos.Add(victima.MonsterId);
        }

        /// <summary>Al final, ganado: lo que tenía que pasar al menos una vez.</summary>
        private static async Task PropiosAlFinalAsync(NetworkStream stream, FightInstance fight)
        {
            if (!HayPartes(fight)) return;
            var p = DePropios(fight);
            foreach (var regla in new[] { "rematado_por", "matar_varios" })
                foreach (var (id, parte) in Partes(fight, regla))
                    if ((regla == "matar_varios" || parte.AlMenos) && !p.Logrados.Contains(id))
                        await RomperUnoAsync(stream, fight, id, "ce que demande le défi n'est jamais arrivé");

            foreach (var (id, parte) in Partes(fight, "invocaciones_min"))
            {
                var porInvocador = new Dictionary<long, int>();
                foreach (var (_, ficha) in p.Fichas)
                {
                    if (ficha.Invocador == 0 || !Esta(parte.Monstruos, ficha.Monstruo)) continue;
                    if (parte.Otros.Length > 0 && !Esta(parte.Otros, ficha.MonstruoInvocador)) continue;
                    porInvocador[ficha.Invocador] = porInvocador.TryGetValue(ficha.Invocador, out int n) ? n + 1 : 1;
                }
                int mejor = 0;
                foreach (int n in porInvocador.Values) mejor = Math.Max(mejor, n);
                if (mejor < parte.Min) await RomperUnoAsync(stream, fight, id, $"{mejor} invocations, il en fallait {parte.Min}");
            }

            foreach (var (id, _) in Partes(fight, "todos_misma_ronda"))
            {
                int primera = -1;
                foreach (var ronda in fight.KilledOnRound.Values)
                {
                    if (primera < 0) primera = ronda;
                    else if (ronda != primera)
                    {
                        await RomperUnoAsync(stream, fight, id, $"tombés à des rondes différentes ({primera} et {ronda})");
                        break;
                    }
                }
            }
        }

        // ─── Ayudas ──────────────────────────────────────────────────────────────

        private static bool EsDeLosPrimeros(ParteJefe parte, Fighter quien)
            => (parte.Monstruos.Length > 0 && Esta(parte.Monstruos, quien.MonsterId))
               || (parte.Estados.Length > 0 && TieneAlgunEstado(quien, parte.Estados));

        private static int CuantosVivos(FightInstance fight, int[] monstruos)
        {
            int n = 0;
            foreach (var uno in fight.Rojo) if (uno != null && uno.IsAlive && Esta(monstruos, uno.MonsterId)) n++;
            return n;
        }

        private static int[] MonstruosDe(FightInstance fight, string regla)
        {
            var salida = new List<int>();
            foreach (var (_, parte) in Partes(fight, regla)) salida.AddRange(parte.Monstruos);
            return salida.ToArray();
        }

        private static bool HayAlguienCerca(FightInstance fight, Fighter victima, int max)
        {
            foreach (var lista in new[] { fight.Azul, fight.Rojo })
                foreach (var uno in lista)
                    if (uno != null && uno.IsAlive && uno.Id != victima.Id && !uno.EsIlusion
                        && MapGeometry.Distance(uno.CellId, victima.CellId) <= max) return true;
            return false;
        }
    }
}
