using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Protocol;
using Astresang.World.Fights;
using Astresang.World.Maps;
using static Astresang.Protocol.NetworkMessage;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Vigilar los retos durante el combate y decir si se cumplen o se rompen.
    ///
    /// ─── Cómo se avisa ──────────────────────────────────────────────────────────────────────
    ///
    /// Con un solo mensaje, el <c>kwl { f1: cuál, f2: cumplido }</c>, y con una regla de tiempo
    /// que está medida: el FALLO se manda en el instante en que ocurre, a mitad del combate, y el
    /// ÉXITO al final, a menos de once tramas del <c>jyg</c>. En una derrota llegan todos los
    /// fallos seguidos justo antes del final.
    ///
    /// No hay latido de «sigue vivo»: el cliente da el reto por vivo desde que se cierra la
    /// preparación hasta que le llega su kwl. Por eso hay que mandarlo siempre, aunque sea para
    /// decir que no: si no, el reto se queda girando en la pantalla del jugador para siempre.
    ///
    /// ─── De dónde sale cada regla ───────────────────────────────────────────────────────────
    ///
    /// De la DESCRIPCIÓN del reto, que el cliente trae traducida y dice en castellano llano lo que
    /// hay que hacer. El otro campo, <c>completionCriterion</c>, es un idioma corto sin glosario
    /// —«TD&lt;2,hc0,e1»— del que sólo se puede adivinar, así que se usa la descripción y el
    /// criterio queda al lado como comprobación.
    ///
    /// ─── Lo que aquí NO se vigila ───────────────────────────────────────────────────────────
    ///
    /// El reto 35, «Asesino a sueldo», que exige matar en un orden que el servidor va señalando
    /// sobre la marcha. Eso necesita mandar el objetivo por el <c>kwm</c> y volver a señalarlo
    /// cada vez que cae uno, y el objetivo señalado no se ha medido nunca en preparación —viaja
    /// con la casilla a menos uno—. Se queda fuera, y por eso ni se ofrece.
    /// </summary>
    public static partial class ChallengeWatcher
    {
        // Los que este vigilante sabe llevar. El resto no se ofrece.
        public const int Primero = 3;
        public const int Ultimo = 4;
        public const int LosPequenosAntes = 30;
        public const int Imprevisible = 34;
        public const int AsesinoASueldo = 35;
        public const int Duelo = 45;
        public const int SinCorazon = 962;
        public const int AsesinoAOjo = 967;
        public const int Conquistador = 973;
        public const int Dum = 974;
        public const int Zombi = 1;
        public const int Estatua = 2;
        public const int Ahorrador = 5;
        public const int Versatil = 6;
        public const int Nomada = 8;
        public const int Barbaro = 9;
        public const int Cruel = 10;
        public const int Intocable = 17;
        public const int Elemental = 20;
        public const int Ordenado = 25;
        public const int Focalizacion = 31;
        public const int Elitista = 32;
        public const int Superviviente = 33;
        public const int Audaz = 36;
        public const int Pegajoso = 37;
        public const int Blitzkrieg = 38;
        public const int Anacoreta = 39;
        public const int Prudente = 40;
        public const int Reparto = 44;
        public const int MismoLinaje = 964;
        public const int Diagonal = 965;
        public const int SiNoSeVe = 968;
        public const int LineaDeMira = 969;
        public const int MerecidoPin = 970;
        public const int EntreLasSombras = 971;

        // Étape D1a-60 : los cinco genéricos que faltaban.
        public const int ManosLimpias = 19;
        public const int DosPorUno = 42;
        public const int CadaUnoConSuMonstruo = 46;
        public const int Contaminacion = 47;
        public const int Espejo = 966;

        /// <summary>
        /// Las reglas de los retos que impone el sitio (D1a-60) y que no son las de un genérico:
        /// «{0} debe caer el primero» (<c>CK#monstruo,1</c>), «… el último» (<c>Ck#monstruo,1</c>), y
        /// «vencer en menos de N turnos» (<c>ST&lt;N</c>, Dúo, Trío, Cuarteto, Crono). No son números
        /// de reto: sólo nombran la regla.
        /// </summary>
        internal const int PrimeroDelSitio = -3;
        internal const int UltimoDelSitio = -4;
        internal const int Crono = -492;

        /// <summary>
        /// «No quites PA / PM / alcance a los adversarios» (<c>Ta=0,efecto,1&amp;…</c>, 15 retos de
        /// sitio: Libertad, ¡Circulando!, El tiempo pasa), D1a-62. Lo lee el bus del combate
        /// (<see cref="FightEvents.RetiraPuntos"/>): un efecto de la lista que llega a un enemigo.
        /// </summary>
        internal const int NoQuitarPuntos = -1079;

        /// <summary>
        /// Los que se saben vigilar. De ésos se ofrecen los que tengan su bonus en el ajuste
        /// <c>defis.bonus</c>: un reto que nadie comprueba nunca se ofrece, porque saldría siempre
        /// cumplido y pagaría.
        /// </summary>
        public static readonly HashSet<int> Watched = new HashSet<int>
        {
            Zombi, Estatua, Versatil, Barbaro, Cruel, Intocable, Focalizacion, Elitista, Audaz, Pegajoso,
            Prudente, MismoLinaje, LineaDeMira, MerecidoPin, EntreLasSombras, Ordenado, Anacoreta, SiNoSeVe,
            Diagonal, Ahorrador, Nomada, Superviviente, Reparto, Elemental, Blitzkrieg, AsesinoASueldo,
            Primero, Ultimo, Imprevisible, AsesinoAOjo, LosPequenosAntes, Duelo, Conquistador, Dum, SinCorazon,
            ManosLimpias, DosPorUno, CadaUnoConSuMonstruo, Contaminacion, Espejo,
        };

        /// <summary>
        /// Lo que el vigilante apunta de cada combate sin tocar <see cref="FightInstance"/> (D1a-60):
        /// los PM andados en el turno, quién juega, a cuántos ha rematado, y los aliados tocados para
        /// la Contaminación. Se va con el combate.
        /// </summary>
        private sealed class Estado
        {
            public int PmAndados;
            public long Turno;
            public int RematesDelTurno;
            public readonly Dictionary<long, int> Contaminados = new();
            /// <summary>Los «no quites puntos» rotos por el bus, a anunciar en el próximo juicio (D1a-62).</summary>
            public readonly Dictionary<int, string> PorRomper = new();
        }

        private static readonly ConditionalWeakTable<FightInstance, Estado> _estados = new();

        private static Estado De(FightInstance fight) => _estados.GetValue(fight, _ => new Estado());

        /// <summary>
        /// El Zombi cuenta lo ANDADO, por el bus del combate (D1a-60): antes restaba los PM del
        /// principio y del final del turno, y un hechizo que da o quita PM a mitad de turno lo
        /// rompía sin haber andado de más.
        /// </summary>
        static ChallengeWatcher()
        {
            FightEvents.Camina += AlCaminar;
            FightEvents.RetiraPuntos += AlRetirarPuntos;
            FightEvents.SaltaPor += AlSaltarPor;              // D1b-53 : desplazamientos y estados
            FightEvents.Resucita += AlResucitar;
            FightEvents.LlegaOleada += AlLlegarOleada;
            FightEvents.RetiraPuntos += SenalesAlRetirarPuntos;
            FightEvents.PierdeVida += PropiosAlPerderVida;    // D1b-59 : retos propios de un jefe
            FightEvents.Lanza += PropiosAlLanzar;
            FightEvents.SaltaPor += PropiosAlSaltarPor;
            FightEvents.Lanza += GuionesAlLanzar;             // D1b-124: the scripts of the client
            FightEvents.PierdeVida += GuionesAlPerderVida;
            FightEvents.SaltaPor += GuionesAlSaltarPor;
            FightEvents.Salta += GuionesAlSaltar;
            FightEvents.LlegaOleada += GuionesAlLlegarOleada;
            FightEvents.Abandona += AlAbandonar;              // D1b-124: el que se rinde cae
        }

        /// <summary>
        /// Alguien anda. Sólo cuenta si ha llegado: cuando el placaje le deja a cero, el bus avisa
        /// igual con el camino pedido, pero sigue en la casilla de salida.
        /// </summary>
        internal static void AlCaminar(FightInstance fight, Fighter quien, IReadOnlyList<int> camino)
        {
            if (camino == null || quien == null) return;
            JefesAlCaminar(fight, quien, camino);
            if (camino.Count < 2 || !Juzgado(quien)) return;
            if (quien.CellId != camino[camino.Count - 1]) return;
            De(fight).PmAndados += camino.Count - 1;
        }

        /// <summary>
        /// Alguien pierde PA, PM o alcance (D1a-62). Rompe los «no quites puntos» cuya lista lleve
        /// ese efecto, si quien los quita es del bando de los personajes (<c>Ta=0</c>: el bando,
        /// invocaciones incluidas) y quien los pierde es un adversario. Lo apunta: el bus no
        /// espera, y el reto se anuncia roto en el juicio siguiente (lanzamiento, fin de turno, fin).
        /// </summary>
        internal static void AlRetirarPuntos(FightInstance fight, RetiroDePuntos retiro)
        {
            if (fight == null || !Alguno(fight)) return;
            var autor = fight.Buscar(retiro.Autor);
            var victima = fight.Buscar(retiro.Quien);
            if (autor == null || victima == null || autor.TeamId != 0 || victima.TeamId == autor.TeamId) return;

            var estado = De(fight);
            foreach (int id in VivosDe(fight, NoQuitarPuntos))
            {
                if (!EfectosProhibidos(id).Contains(retiro.Efecto)) continue;
                estado.PorRomper.TryAdd(id, $"{autor.Name} a retiré {retiro.Cuanto} (effet {retiro.Efecto}) à {victima.Name}");
            }
        }

        /// <summary>Anuncia los «no quites puntos» que el bus ha dado por rotos.</summary>
        private static async Task RomperLosApuntadosAsync(NetworkStream stream, FightInstance fight)
        {
            var estado = De(fight);
            if (estado.PorRomper.Count == 0) return;
            var apuntados = new List<KeyValuePair<int, string>>(estado.PorRomper);
            estado.PorRomper.Clear();
            foreach (var (id, porque) in apuntados)
            {
                if (VivoExacto(fight, id)) await RomperUnoAsync(stream, fight, id, porque);
            }
        }

        /// <summary>Los efectos que prohíbe un <c>Ta=0,efecto,1&amp;…</c>.</summary>
        internal static HashSet<int> EfectosProhibidos(int id)
        {
            var salida = new HashSet<int>();
            foreach (Match m in Regex.Matches(Challenges.Get(id)?.Completion ?? "", @"Ta=0,(\d+),1"))
                salida.Add(int.Parse(m.Groups[1].Value));
            return salida;
        }

        /// <summary>
        /// A quién se le juzgan los retos: al personaje. Una invocación no: la lleva la IA, y el
        /// oficial tampoco la mira para la Estatua o el Superviviente. D2-40 añade los Altérés aquí
        /// (cahier 6.5: el dresseur y sus Altérés).
        /// </summary>
        private static bool Juzgado(Fighter quien)
            => quien.TeamId == 0 && !quien.EsInvocado && !quien.EsIlusion;

        /// <summary>El jugador en persona, que es de quien habla el Intocable (S10.55).</summary>
        private static bool EsDresseur(Fighter quien)
            => quien.TeamId == 0 && !quien.IsMonster && !quien.EsInvocado && !quien.EsIlusion;

        /// <summary>
        /// Los que necesitan un enemigo señalado, y cuándo se vuelve a señalar.
        ///
        ///   al empezar   Primero, Último, Elitista y Asesino a sueldo: uno para todo el combate, y
        ///                el Asesino a sueldo además señala otro cada vez que cae el suyo
        ///   cada ronda   Imprevisible: uno nuevo al principio de cada turno global
        ///   cada turno   Asesino a ojo: el más cercano al que va a jugar
        /// </summary>
        private static readonly int[] SenalanAlEmpezar = { Primero, Ultimo, Elitista, AsesinoASueldo };

        // ─── Los avisos que le manda el combate ─────────────────────────────────

        /// <summary>
        /// Arranca el combate: se señalan los objetivos que hagan falta.
        ///
        /// Va detrás del jyy, que es donde salen los tres kwm de las capturas. El enemigo se elige
        /// a suertes entre los que hay, que es lo único razonable: cuál escoge el servidor real no
        /// se puede saber con tres muestras.
        /// </summary>
        public static async Task FightStartedAsync(NetworkStream stream, FightInstance fight)
        {
            if (fight.ChallengesFixed.Count == 0) return;
            JefesAlEmpezar(fight);
            await GuionesAlEmpezarAsync(stream, fight);   // D1b-124

            foreach (int reto in SenalanAlEmpezar)
            {
                if (Vivo(fight, reto)) await SenalarAsync(stream, fight, reto, UnEnemigoVivo(fight));
            }

            if (Vivo(fight, Imprevisible))
                await SenalarAsync(stream, fight, Imprevisible, UnEnemigoVivo(fight));
        }

        /// <summary>Empieza el turno de alguien: se apunta de dónde sale y con cuántos PM.</summary>
        public static void TurnStarted(FightInstance fight, Fighter quien)
        {
            fight.TurnStartCell = quien.CellId;
            fight.TackledThisTurn = false;
            fight.KillCells.Clear();

            var estado = De(fight);
            estado.PmAndados = 0;
            estado.Turno = quien.Id;
            estado.RematesDelTurno = 0;
            JefesTurnStarted(fight, quien);
            PropiosTurnStarted(fight, quien);   // D1b-59
        }

        /// <summary>
        /// Empieza ronda nueva: el Imprevisible señala otro. Es literalmente lo que dice su
        /// descripción, «el enemigo indicado al principio de cada turno global».
        /// </summary>
        public static async Task RoundStartedAsync(NetworkStream stream, FightInstance fight)
        {
            await SenalesRondaAsync(stream, fight);   // D1b-53
            if (Vivo(fight, Imprevisible))
                await SenalarAsync(stream, fight, Imprevisible, UnEnemigoVivo(fight));
        }

        /// <summary>
        /// Le toca jugar a un aliado: el Asesino a ojo señala al enemigo que tenga más cerca, que
        /// es lo que pide su descripción, «el más cercano a él al principio de cada turno».
        /// </summary>
        public static async Task AllyTurnStartedAsync(NetworkStream stream, FightInstance fight,
                                                      Fighter quien)
        {
            if (quien.TeamId != 0 || !Alguno(fight)) return;
            await GuionesInicioTurnoAsync(stream, fight, quien);   // D1b-124
            await JefesInicioTurnoAliadoAsync(stream, fight, quien);

            // Contaminación: el aliado que ha perdido vida no puede seguir en pie al empezar su
            // tercer turno desde la pérdida (D1a-60).
            var contaminados = De(fight).Contaminados;
            if (Vivo(fight, Contaminacion) && contaminados.TryGetValue(quien.Id, out int turnos))
            {
                contaminados[quien.Id] = ++turnos;
                if (turnos >= TurnosDeContaminacion && quien.IsAlive)
                {
                    await BreakAsync(stream, fight, Contaminacion,
                                     $"{quien.Name} toujours debout {turnos} tours après avoir perdu de la vie");
                }
            }

            if (!Vivo(fight, AsesinoAOjo)) return;

            Fighter? masCerca = null;
            int mejor = int.MaxValue;
            foreach (var enemigo in fight.Rojo)
            {
                if (!enemigo.IsAlive) continue;
                int lejos = MapGeometry.Distance(quien.CellId, enemigo.CellId);
                if (lejos < mejor) { mejor = lejos; masCerca = enemigo; }
            }
            if (masCerca != null) await SenalarAsync(stream, fight, AsesinoAOjo, masCerca);
        }

        /// <summary>
        /// Acaba el turno de alguien. Aquí se juzgan los retos de posición, que son la mitad.
        /// </summary>
        public static async Task TurnEndedAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            // Whoever's turn it was: a boss's spell is what makes them fail.
            await BreakTheInvalidatedAsync(stream, fight);
            await RomperLosApuntadosAsync(stream, fight);
            if (Alguno(fight)) await GuionesFinDeTurnoAsync(stream, fight, quien);   // D1b-124
            if (Alguno(fight)) await JefesFinDeTurnoAsync(stream, fight, quien);
            if (Alguno(fight)) await PropiosFinDeTurnoAsync(stream, fight, quien);   // D1b-59
            if (!Alguno(fight) || !Juzgado(quien)) return;

            var estado = De(fight);

            // Zombi: exactamente un PM ANDADO por turno (D1a-60: lo cuenta el bus, AlCaminar). Los
            // PM que se pierden al zafarse de un placaje no cuentan, dice la descripción, ni los que
            // da o quita un hechizo.
            if (Vivo(fight, Zombi) && estado.PmAndados != 1)
            {
                await BreakAsync(stream, fight, Zombi, $"{quien.Name} a parcouru {estado.PmAndados} PM");
            }

            // El dos por uno: quien remata a uno remata a otro en su turno, y a nadie más.
            if (Vivo(fight, DosPorUno) && estado.Turno == quien.Id
                && (estado.RematesDelTurno == 1 || estado.RematesDelTurno > 2))
            {
                await BreakAsync(stream, fight, DosPorUno,
                                 $"{quien.Name} achève {estado.RematesDelTurno} ennemis pendant son tour");
            }

            // Estatua: acabar donde empezaste.
            if (Vivo(fight, Estatua) && quien.CellId != fight.TurnStartCell)
            {
                await BreakAsync(stream, fight, Estatua, $"{quien.Name} s'est déplacé");
            }

            // Nómada: al revés que el Zombi, hay que gastarlos TODOS. Y dejarse algo en un placaje
            // lo rompe, lo dice su descripción: «la huida parcial hace que el reto fracase».
            if (Vivo(fight, Nomada) && quien.CurrentMP > 0)
            {
                await BreakAsync(stream, fight, Nomada,
                                 $"{quien.Name} garde {quien.CurrentMP} PM en trop");
            }
            else if (Vivo(fight, Nomada) && fight.TackledThisTurn)
            {
                await BreakAsync(stream, fight, Nomada, $"{quien.Name} a été taclé");
            }

            bool pegadoAEnemigo = Adyacente(fight, quien, 1);
            bool pegadoAAliado = Adyacente(fight, quien, 0);

            if (Vivo(fight, Audaz) && !pegadoAEnemigo)
                await BreakAsync(stream, fight, Audaz, $"{quien.Name} finit loin de tout ennemi");

            if (Vivo(fight, Prudente) && pegadoAEnemigo)
                await BreakAsync(stream, fight, Prudente, $"{quien.Name} finit collé à un ennemi");

            if (Vivo(fight, Pegajoso) && !pegadoAAliado)
                await BreakAsync(stream, fight, Pegajoso, $"{quien.Name} finit sans aucun allié à côté");

            // Anacoreta: nunca pegado a otro JUGADOR (cahier 6.5); un invocado o un Altéré no cuenta.
            if (Vivo(fight, Anacoreta) && PegadoAOtroJugador(fight, quien))
                await BreakAsync(stream, fight, Anacoreta, $"{quien.Name} finit collé à un allié");

            if (Vivo(fight, MismoLinaje) && !AlineadoConUnAliado(fight, quien, diagonal: false))
                await BreakAsync(stream, fight, MismoLinaje, $"{quien.Name} finit sans s'aligner avec personne");

            if (Vivo(fight, Diagonal) && !AlineadoConUnAliado(fight, quien, diagonal: true))
                await BreakAsync(stream, fight, Diagonal, $"{quien.Name} finit sans aucun allié en diagonale");

            if (Vivo(fight, EntreLasSombras) && !JuntoAObstaculo(fight, quien.CellId))
                await BreakAsync(stream, fight, EntreLasSombras, $"{quien.Name} finit à découvert");

            bool leVen = LoVeAlgunEnemigo(fight, quien);

            if (Vivo(fight, LineaDeMira) && !leVen)
                await BreakAsync(stream, fight, LineaDeMira, $"aucun ennemi ne voit {quien.Name}");

            if (Vivo(fight, SiNoSeVe) && leVen)
                await BreakAsync(stream, fight, SiNoSeVe, $"un ennemi voit {quien.Name}");

            // Conquistador: si has rematado a alguien este turno, acabas en su casilla.
            if (Vivo(fight, Conquistador) && fight.KillCells.Count > 0
                && !fight.KillCells.Contains(quien.CellId))
            {
                await BreakAsync(stream, fight, Conquistador,
                                 $"{quien.Name} a achevé mais ne finit pas sur la case du mort");
            }
        }

        /// <summary>¿Es de los aliados de menor nivel? Puede haber varios empatados.</summary>
        private static bool EsDeLosMasBajos(FightInstance fight, Fighter quien)
        {
            int menor = int.MaxValue;
            foreach (var uno in fight.Azul) if (uno.IsAlive && uno.Level < menor) menor = uno.Level;
            return quien.Level <= menor;
        }

        /// <summary>
        /// Empieza el turno de un ENEMIGO. Sólo hace falta para el Blitzkrieg: al que le pegas,
        /// lo rematas antes de que le toque jugar.
        /// </summary>
        public static async Task EnemyTurnStartedAsync(NetworkStream stream, FightInstance fight,
                                                       Fighter enemigo)
        {
            if (!Alguno(fight) || enemigo.TeamId == 0) return;
            await JefesInicioTurnoEnemigoAsync(stream, fight, enemigo);
            await PropiosInicioTurnoEnemigoAsync(stream, fight, enemigo);   // D1b-59
            await GuionesInicioTurnoAsync(stream, fight, enemigo);   // D1b-124

            if (Vivo(fight, Blitzkrieg) && enemigo.IsAlive && fight.Wounded.Contains(enemigo.Id))
            {
                await BreakAsync(stream, fight, Blitzkrieg,
                                 $"{enemigo.Name} a eu son tour en étant encore en vie");
            }
        }

        /// <summary>
        /// Alguien pierde vida. De aquí salen el Intocable —si el que la pierde es aliado— y el
        /// Elemental, que mira con qué se pega.
        /// </summary>
        /// <param name="origen">
        /// De dónde viene el golpe (D1a-22): lo automático no rompe los retos de objetivo (S10.57).
        /// </param>
        /// <param name="interceptado">
        /// El golpe iba a otro y éste se ha metido en medio: el ataque ya se juzgó contra aquél.
        /// </param>
        public static async Task DamagedAsync(NetworkStream stream, FightInstance fight,
                                              Fighter quien, int cuanto, Fighter quienPega, int elemento,
                                              DamageSource origen, bool interceptado = false)
        {
            if (!Alguno(fight) || cuanto <= 0) return;
            await JefesDanoAsync(stream, fight, quien, quienPega, elemento, origen);
            await PropiosDanoAsync(stream, fight, quien, quienPega, elemento, origen);   // D1b-59
            await GuionesDanoAsync(stream, fight, quien, quienPega);   // D1b-124

            if (quien.TeamId == 0)
            {
                // Intocable: el dresseur no pierde vida, de nada (S10.55). Lo que le pase a los
                // demás no cuenta.
                if (Vivo(fight, Intocable) && EsDresseur(quien))
                    await BreakAsync(stream, fight, Intocable, $"{quien.Name} a perdu {cuanto} PV");

                // Contaminación: desde la primera pérdida se le cuentan los turnos (D1a-60).
                if (Vivo(fight, Contaminacion) && Juzgado(quien) && quien.IsAlive)
                    De(fight).Contaminados.TryAdd(quien.Id, 0);
                return;
            }

            if (!interceptado) await AttackedAsync(stream, fight, quienPega, quien, origen);

            // Manos limpias: ningún daño DIRECTO de un aliado. Trampas, glifos, venenos, empujes,
            // reenvíos y las invocaciones sí valen, lo dice su descripción (D1a-60).
            if (Vivo(fight, ManosLimpias) && origen == DamageSource.Direct && Juzgado(quienPega))
            {
                await BreakAsync(stream, fight, ManosLimpias,
                                 $"{quienPega.Name} inflige des dégâts directs à {quien.Name}");
            }

            // Elemental: el primer elemento con el que se pega manda para el resto del combate.
            if (Vivo(fight, Elemental) && quienPega.TeamId == 0 && elemento != 0)
            {
                if (fight.DamageElement == 0) fight.DamageElement = elemento;
                else if (fight.DamageElement != elemento)
                {
                    await BreakAsync(stream, fight, Elemental,
                                     $"{quienPega.Name} frappe avec l'élément {elemento} alors qu'avant c'était " +
                                     $"avec l'élément {fight.DamageElement}");
                }
            }
        }

        /// <summary>
        /// Un aliado le da a un enemigo: Focalización y Elitista. Se juzga por el golpe y no por el
        /// lanzamiento, porque lo que cuenta es a quién se toca: un hechizo de zona que coge a dos
        /// rompe la Focalización, y un hechizo sin daño no ataca a nadie.
        ///
        /// Sólo el golpe directo y el glifo son un ataque. Veneno, reacción, salpicadura, reparto y
        /// reenvío no rompen estos retos (S10.57), y el daño de un empujón tampoco, como en el
        /// oficial. Una invocación aliada sí los rompe, también como en el oficial.
        /// </summary>
        internal static async Task AttackedAsync(NetworkStream stream, FightInstance fight, Fighter atacante,
                                                 Fighter atacado, DamageSource origen)
        {
            if (!Alguno(fight) || atacante.TeamId != 0 || atacado.TeamId == 0) return;
            if (origen is not (DamageSource.Direct or DamageSource.Glyph)) return;

            // Focalización: al que empiezas a pegar, lo terminas.
            if (Vivo(fight, Focalizacion))
            {
                if (fight.ChallengeFocus == 0 || !SigueVivo(fight, fight.ChallengeFocus))
                {
                    fight.ChallengeFocus = atacado.Id;
                }
                else if (fight.ChallengeFocus != atacado.Id)
                {
                    await BreakAsync(stream, fight, Focalizacion,
                                     $"{atacante.Name} change de cible sans achever la précédente");
                }
            }

            // Elitista: todo al señalado, hasta que caiga.
            if (Vivo(fight, Elitista)
                && fight.ChallengeTargets.TryGetValue(Elitista, out long senalado)
                && senalado != atacado.Id && SigueVivo(fight, senalado))
            {
                await BreakAsync(stream, fight, Elitista,
                                 $"{atacante.Name} frappe {atacado.Name} au lieu de la cible désignée");
            }
        }

        /// <summary>
        /// Una curación. El Sin Corazón sólo deja curarse a uno mismo: si el que cura y el curado
        /// son aliados distintos, se rompe.
        /// </summary>
        public static async Task HealedAsync(NetworkStream stream, FightInstance fight,
                                             Fighter quienCura, Fighter curado)
        {
            if (!Alguno(fight)) return;
            await JefesCuraAsync(stream, fight, quienCura, curado);
            await GuionesCuraAsync(stream, fight, quienCura, curado);   // D1b-124
            if (!Vivo(fight, SinCorazon)) return;
            if (curado.TeamId != 0 || quienCura.TeamId != 0 || quienCura.Id == curado.Id) return;

            await BreakAsync(stream, fight, SinCorazon,
                             $"{quienCura.Name} a soigné {curado.Name}");
        }

        /// <summary>Muere un ALIADO. Sólo lo mira el Superviviente.</summary>
        public static async Task AllyDiedAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            if (!Alguno(fight) || !Juzgado(quien)) return;

            if (Vivo(fight, Superviviente))
                await BreakAsync(stream, fight, Superviviente, $"{quien.Name} est tombé");
        }

        /// <summary>
        /// Un aliado abandona (D1b-124). El servidor le pone la vida a cero y manda su muerte (jwe)
        /// dentro de la secuencia de rendición, como las capturas: para el cliente ha caído, así que
        /// el Superviviente se rompe igual que con <see cref="AllyDiedAsync"/>. Se apunta y se anuncia
        /// en el siguiente fin de turno o en el juicio final, que es lo primero que llega.
        /// </summary>
        internal static void AlAbandonar(FightInstance fight, Fighter quien, bool desdeFuera)
        {
            if (fight == null || quien == null || !Alguno(fight) || !Juzgado(quien)) return;
            if (Vivo(fight, Superviviente)) Apuntar(fight, Superviviente, $"{quien.Name} a abandonné");
        }

        /// <summary>
        /// Un aliado lanza algo. De aquí salen los retos de «no repitas» y los que miran a quién se
        /// apunta.
        /// </summary>
        public static async Task CastAsync(NetworkStream stream, FightInstance fight, Fighter quien,
                                           int hechizo, Fighter? victima, int vecesEsteTurno)
        {
            // Lo que quitó el lanzamiento anterior (D1a-62).
            await RomperLosApuntadosAsync(stream, fight);
            if (!Alguno(fight) || !Juzgado(quien)) return;

            // Versátil: la misma acción una sola vez por turno.
            if (Vivo(fight, Versatil) && vecesEsteTurno > 1)
                await BreakAsync(stream, fight, Versatil, $"{quien.Name} relance le sort {hechizo}");

            // Ahorrador: lo mismo, pero para TODO el combate y no sólo para el turno. Se lleva la
            // cuenta del combate entero, no de cada aliado por separado; con un solo personaje da
            // igual, y con varios es la lectura más dura de las dos.
            bool repetido = !fight.SpellsEverUsed.Add(hechizo);
            if (repetido && Vivo(fight, Ahorrador))
                await BreakAsync(stream, fight, Ahorrador, $"le sort {hechizo} avait déjà été utilisé");

            await JefesLanzaAsync(stream, fight, quien, victima);
            if (victima == null || victima.TeamId == 0) return;

            // Blitzkrieg: queda apuntado que a éste ya se le ha pegado.
            fight.Wounded.Add(victima.Id);

            // Duelo: al enemigo que empieza uno, no le toca nadie más. Cada uno con su monstruo
            // lleva la misma regla, y además la del Reparto al final (D1a-60).
            if (Vivo(fight, Duelo) || Vivo(fight, CadaUnoConSuMonstruo))
            {
                if (!fight.FirstAttacker.TryGetValue(victima.Id, out long primero))
                {
                    fight.FirstAttacker[victima.Id] = quien.Id;
                }
                else if (primero != quien.Id)
                {
                    foreach (int reto in new[] { Duelo, CadaUnoConSuMonstruo })
                    {
                        if (Vivo(fight, reto))
                            await BreakAsync(stream, fight, reto,
                                             $"{quien.Name} frappe {victima.Name}, qui revenait à un autre");
                    }
                }
            }

            // Imprevisible y Asesino a ojo: los ataques van al señalado y a nadie más.
            foreach (int reto in new[] { Imprevisible, AsesinoAOjo })
            {
                if (!Vivo(fight, reto)) continue;
                if (!fight.ChallengeTargets.TryGetValue(reto, out long senalado)) continue;
                if (senalado == victima.Id) continue;

                await BreakAsync(stream, fight, reto,
                                 $"{quien.Name} frappe {victima.Name} au lieu de la cible désignée");
            }
        }

        /// <summary>Cae un enemigo: orden de muertes, cuerpo a cuerpo, y junto a un obstáculo.</summary>
        /// <param name="origen">De dónde viene el golpe que lo remata (D1a-22).</param>
        public static async Task DiedAsync(NetworkStream stream, FightInstance fight, Fighter victima,
                                           Fighter? quienRemata = null,
                                           DamageSource origen = DamageSource.Direct)
        {
            if (!Alguno(fight)) return;
            await JefesMuerteAsync(stream, fight, victima, quienRemata);
            await GuionesMuerteAsync(stream, fight, victima, quienRemata, origen);   // D1b-124 (before the fallen are noted)
            await PropiosMuerteAsync(stream, fight, victima, quienRemata);   // D1b-59
            if (victima.TeamId == 0) return;

            fight.Wounded.Remove(victima.Id);

            // Una invocación enemiga no entra en el orden de muertes ni pide nada, como en el oficial.
            if (victima.EsInvocado || victima.EsIlusion) return;

            // Lo que no ha hecho el jugador no le hace fallar: lo automático (S10.57), ni un
            // monstruo que se mate solo.
            bool loHaHechoElJugador = !origen.IsAutomatic() && quienRemata != null && quienRemata.TeamId == 0;

            fight.KilledOnRound[victima.Id] = fight.RoundNumber;
            if (quienRemata != null && quienRemata.TeamId == 0)
            {
                fight.Killers.Add(quienRemata.Id);
                fight.KillCells.Add(victima.CellId);

                var estado = De(fight);
                if (estado.Turno == quienRemata.Id) estado.RematesDelTurno++;
            }

            // Espejo: al rematar, otro aliado tiene que estar al otro lado del muerto, a la misma
            // distancia (D1a-60).
            if (loHaHechoElJugador && Vivo(fight, Espejo) && !HayAliadoEnEspejo(fight, quienRemata!, victima))
            {
                await BreakAsync(stream, fight, Espejo,
                                 $"personne n'est en symétrie de {quienRemata!.Name} derrière {victima.Name}");
            }

            // Los «{0} debe caer el primero / el último» de un sitio (D1a-60).
            if (loHaHechoElJugador) await RetosDeUnMonstruoAsync(stream, fight, victima);

            bool quedanEnemigos = false;
            foreach (var uno in fight.Rojo)
            {
                if (uno.IsAlive && !uno.EsInvocado && !uno.EsIlusion) { quedanEnemigos = true; break; }
            }

            // Primero: el señalado tiene que caer el primero de todos. Caído él, los demás ya dan
            // igual: faltaba mirarlo, y el reto se rompía con la segunda muerte de cada combate.
            if (loHaHechoElJugador && Vivo(fight, Primero)
                && fight.ChallengeTargets.TryGetValue(Primero, out long primero)
                && primero != victima.Id && SigueVivo(fight, primero))
            {
                await BreakAsync(stream, fight, Primero,
                                 $"{victima.Name} est tombé avant la cible désignée");
            }

            // Último: el señalado tiene que caer el último, o sea con nadie más en pie.
            if (loHaHechoElJugador && Vivo(fight, Ultimo) && EsElSenalado(fight, Ultimo, victima.Id) && quedanEnemigos)
            {
                await BreakAsync(stream, fight, Ultimo,
                                 $"la cible désignée {victima.Name} tombe alors qu'il reste des ennemis");
            }

            // Asesino a sueldo: el señalado va cayendo por orden, y en cuanto cae se señala otro.
            if (Vivo(fight, AsesinoASueldo))
            {
                if (!EsElSenalado(fight, AsesinoASueldo, victima.Id))
                {
                    await BreakAsync(stream, fight, AsesinoASueldo,
                                     $"{victima.Name} est tombé, ce n'était pas la cible désignée");
                }
                else if (quedanEnemigos)
                {
                    await SenalarAsync(stream, fight, AsesinoASueldo, UnEnemigoVivo(fight));
                }
            }

            // Los pequeños antes: rematar es cosa del aliado de menor nivel.
            if (Vivo(fight, LosPequenosAntes) && quienRemata != null && !EsDeLosMasBajos(fight, quienRemata))
            {
                await BreakAsync(stream, fight, LosPequenosAntes,
                                 $"achevé par {quienRemata.Name}, qui n'est pas du plus bas niveau");
            }

            // Cruel: en orden creciente de nivel. Ordenado: al revés.
            if (Vivo(fight, Cruel) && fight.LastKilledLevel >= 0 && victima.Level < fight.LastKilledLevel)
            {
                await BreakAsync(stream, fight, Cruel,
                                 $"{victima.Name} (niveau {victima.Level}) tombe après un ennemi de niveau " +
                                 $"{fight.LastKilledLevel}");
            }
            if (Vivo(fight, Ordenado) && fight.LastKilledLevel >= 0 && victima.Level > fight.LastKilledLevel)
            {
                await BreakAsync(stream, fight, Ordenado,
                                 $"{victima.Name} (niveau {victima.Level}) tombe après un ennemi de niveau " +
                                 $"{fight.LastKilledLevel}");
            }
            fight.LastKilledLevel = victima.Level;

            // Bárbaro: rematar a cada enemigo cuerpo a cuerpo (S10.55), que el dresseur no lleva arma.
            // A distancia, con un veneno o por una invocación no vale; un monstruo que se mata solo
            // no es cosa del jugador.
            if (Vivo(fight, Barbaro) && (quienRemata == null || quienRemata.TeamId == 0)
                && !RematadoCuerpoACuerpo(victima, quienRemata, origen))
            {
                await BreakAsync(stream, fight, Barbaro, $"{victima.Name} ne tombe pas au corps à corps");
            }

            // Un merecido pin: cada enemigo tiene que caer pegado a un obstáculo.
            if (Vivo(fight, MerecidoPin) && !JuntoAObstaculo(fight, victima.CellId))
                await BreakAsync(stream, fight, MerecidoPin, $"{victima.Name} tombe à découvert");
        }

        private static bool RematadoCuerpoACuerpo(Fighter victima, Fighter? quienRemata, DamageSource origen)
            => quienRemata != null && Juzgado(quienRemata) && !origen.IsAutomatic()
               && MapGeometry.Distance(quienRemata.CellId, victima.CellId) == 1;

        /// <summary>
        /// Se acabó. Lo que no se haya roto, cumplido; y si se ha perdido, todo fallado, que es
        /// lo que manda el servidor real: una tanda de kwl de fallo pegada al final.
        ///
        /// Devuelve el EXTRA que han ganado los cumplidos, en tanto por ciento: experiencia y botín
        /// por separado, sumados o el mejor de cada uno según <c>taux.defis.additionner</c> (MA.15).
        /// Llega una vez por persona, y el bonus es de cada vencedor (S10.54): el segundo se lleva
        /// lo ya juzgado.
        ///
        /// Y aquí es donde se apuntan los logros. Los retos que impone el sitio llevan logro
        /// detrás y se hacen una vez: cumplido uno, queda escrito para ese personaje y no se le
        /// vuelve a poner. Hasta ahora esa tabla no la escribía nadie, porque no había forma de
        /// saber si un reto se había cumplido.
        /// </summary>
        public static async Task<Challenges.Bonus> FightEndedAsync(NetworkStream stream, FightInstance fight, bool won)
        {
            if (fight.ChallengesFixed.Count == 0) return default;
            if (fight.ChallengesJudged)
            {
                // A varios (étape D1b-07) el juicio es uno, y llega a todos; el logro de los retos
                // que impone el sitio es de cada uno que ganó.
                if (won) MarcarLogros(fight);
                return new Challenges.Bonus(fight.ChallengeBonusXp, fight.ChallengeBonusButin);
            }
            await BreakTheInvalidatedAsync(stream, fight);
            await RomperLosApuntadosAsync(stream, fight);

            // Estos dos sólo se pueden juzgar al final, porque hasta que no se acaba no se sabe.

            // Reparto: cada aliado tiene que haber rematado a alguien. Cada uno con su monstruo
            // también (D1a-60). Los aliados son los juzgados: una invocación no remata por nadie.
            foreach (int reto in new[] { Reparto, CadaUnoConSuMonstruo })
            {
                if (!won || !Vivo(fight, reto)) continue;
                foreach (var aliado in fight.Azul)
                {
                    if (!Juzgado(aliado) || fight.Killers.Contains(aliado.Id)) continue;
                    await BreakAsync(stream, fight, reto, $"{aliado.Name} n'a achevé personne");
                    break;
                }
            }

            // El dos por uno, en el último turno, que no llega a acabarse (D1a-60).
            var estado = De(fight);
            if (won && Vivo(fight, DosPorUno) && (estado.RematesDelTurno == 1 || estado.RematesDelTurno > 2))
            {
                await BreakAsync(stream, fight, DosPorUno,
                                 $"le dernier tour finit avec {estado.RematesDelTurno} achèvement(s)");
            }

            // Dúo, Trío, Cuarteto y Crono de un sitio: en menos de N turnos, con k personajes como
            // mucho (D1a-60).
            if (won) await RetosDeTiempoAsync(stream, fight);

            // Los retos de guion de jefe que se juzgan al final: Solo, en menos de N turnos (D1a-63).
            if (won) await JefesAlFinalAsync(stream, fight);
            if (won) await PropiosAlFinalAsync(stream, fight);   // D1b-59
            if (won) await GuionesAlFinalAsync(stream, fight);   // D1b-124

            // Dum: todos tienen que caer en la misma ronda.
            if (won && Vivo(fight, Dum))
            {
                int primera = -1;
                foreach (var ronda in fight.KilledOnRound.Values)
                {
                    if (primera < 0) primera = ronda;
                    else if (ronda != primera)
                    {
                        await BreakAsync(stream, fight, Dum,
                                         $"tombés à des rondes différentes ({primera} et {ronda})");
                        break;
                    }
                }
            }

            // Los rotos durante el combate, para dar el logro a los demás ganadores (D1b-07).
            fight.RetosFallidos = new HashSet<int>(fight.ChallengesBroken);

            var cumplidos = new List<Challenges.Bonus>();
            foreach (var (id, xp, butin) in fight.ChallengesFixed)
            {
                if (fight.ChallengesBroken.Contains(id)) continue;

                bool cumplido = won;
                fight.ChallengesBroken.Add(id);
                await FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Kwl,
                    Network.FightProtocol.BuildChallengeResult(id, cumplido)));

                var reto = Challenges.Get(id);
                Console.WriteLine($"[Défis] « {reto?.NomJournal ?? id.ToString()} » " +
                                  (cumplido ? $"RÉUSSI (+{xp} % d'expérience, +{butin} % de butin)."
                                            : "ÉCHOUÉ (combat perdu)."));

                if (!cumplido) continue;
                cumplidos.Add(new Challenges.Bonus(xp, butin));

                // Los que impone el sitio son los que llevan logro.
                if (reto != null && reto.NeedsMonster)
                {
                    DatabaseManager.MarkChallengeDone(GameState.CharacterId, id);
                    Console.WriteLine($"[Défis] Succès « {reto.NomJournal} » obtenu ; il ne ressortira plus.");
                }
            }

            var extra = Cumular(cumplidos, ReglagesServeur.Booleen("taux.defis.additionner"));
            fight.ChallengesJudged = true;
            fight.ChallengeBonusXp = extra.Xp;
            fight.ChallengeBonusButin = extra.Butin;
            return extra;
        }

        /// <summary>
        /// Los logros de los retos impuestos y cumplidos, para el personaje de esta sesión: lo que el
        /// primer juicio hizo para el primero, para cada uno de los demás ganadores (D1b-07).
        /// </summary>
        private static void MarcarLogros(FightInstance fight)
        {
            if (fight.RetosFallidos == null) return;
            foreach (var (id, _, _) in fight.ChallengesFixed)
            {
                if (fight.RetosFallidos.Contains(id)) continue;
                var reto = Challenges.Get(id);
                if (reto != null && reto.NeedsMonster) DatabaseManager.MarkChallengeDone(GameState.CharacterId, id);
            }
        }

        /// <summary>Lo que valen juntos varios cumplidos: sumados, o el mejor de cada gain.</summary>
        internal static Challenges.Bonus Cumular(IEnumerable<Challenges.Bonus> cumplidos, bool sumar)
        {
            int xp = 0, butin = 0;
            foreach (var uno in cumplidos)
            {
                xp = sumar ? xp + uno.Xp : Math.Max(xp, uno.Xp);
                butin = sumar ? butin + uno.Butin : Math.Max(butin, uno.Butin);
            }
            return new Challenges.Bonus(xp, butin);
        }

        // ─── Piezas ─────────────────────────────────────────────────────────────

        /// <summary>
        /// The challenges a spell made fail (2877, left on the fight by the engine), broken here
        /// with the usual kwl and message: the ones in play, once (D1a-17).
        /// </summary>
        private static async Task BreakTheInvalidatedAsync(NetworkStream stream, FightInstance fight)
        {
            if (fight.ChallengesInvalidated.Count == 0) return;
            OlvidarLoQueJuzgaSuRegla(fight);   // D1b-124
            var ids = new List<int>(fight.ChallengesInvalidated);
            fight.ChallengesInvalidated.Clear();
            foreach (int id in ids)
            {
                if (VivoExacto(fight, id))
                    await RomperUnoAsync(stream, fight, id, "un sort du boss l'a invalidé (2877)");
            }
        }

        /// <summary>¿Hay algo que vigilar en este combate?</summary>
        private static bool Alguno(FightInstance fight)
            => fight.ChallengesFixed.Count > fight.ChallengesBroken.Count;

        /// <summary>
        /// ¿Hay en juego, sin romper, algún reto que siga esa regla? La regla es el número del reto
        /// genérico; un reto que impone el sitio con el mismo criterio la comparte (D1a-60).
        /// </summary>
        private static bool Vivo(FightInstance fight, int regla)
        {
            foreach (var (suyo, _, _) in fight.ChallengesFixed)
            {
                if (!fight.ChallengesBroken.Contains(suyo) && Regla(suyo) == regla) return true;
            }
            return false;
        }

        /// <summary>¿Está ESE reto en juego y todavía sin romper?</summary>
        private static bool VivoExacto(FightInstance fight, int id)
        {
            if (fight.ChallengesBroken.Contains(id)) return false;
            foreach (var (suyo, _, _) in fight.ChallengesFixed) if (suyo == id) return true;
            return false;
        }

        /// <summary>Los retos en juego, sin romper, que siguen esa regla.</summary>
        private static List<int> VivosDe(FightInstance fight, int regla)
        {
            var salida = new List<int>();
            foreach (var (suyo, _, _) in fight.ChallengesFixed)
            {
                if (!fight.ChallengesBroken.Contains(suyo) && Regla(suyo) == regla) salida.Add(suyo);
            }
            return salida;
        }

        // ─── Las reglas de los retos que impone el sitio (D1a-60) ─────────────────

        private static readonly Dictionary<int, int> _reglas = new();
        private static Dictionary<string, int>? _porCriterio;
        private static readonly object _candadoReglas = new();

        /// <summary>Los turnos de la Contaminación: «antes del inicio de su tercer turno».</summary>
        private const int TurnosDeContaminacion = 3;

        /// <summary>
        /// La regla que sigue un reto: él mismo si es un genérico vigilado; si es de los que impone
        /// el sitio, el genérico con su MISMO criterio de cumplimiento (772 Duelo sigue al 45), o una
        /// de las reglas propias (<see cref="PrimeroDelSitio"/>, <see cref="UltimoDelSitio"/>,
        /// <see cref="Crono"/>). Cero si nadie lo sabe vigilar. Los criterios <c>Ma=</c> no se
        /// emparejan: en los del sitio son guiones propios de cada jefe, no el arma del Bárbaro.
        /// </summary>
        internal static int Regla(int id)
        {
            if (Watched.Contains(id)) return id;
            var reto = Challenges.Get(id);
            if (reto == null) return 0;

            lock (_candadoReglas)
            {
                if (_reglas.TryGetValue(id, out int ya)) return ya;
                int regla = Deducir(reto);
                _reglas[id] = regla;
                return regla;
            }
        }

        /// <summary>¿Lo sabe vigilar alguien? Lo que no, no se impone: saldría siempre cumplido.</summary>
        public static bool SabeVigilar(int id) => Regla(id) != 0;

        private static int Deducir(Challenges.Challenge reto)
        {
            if (!reto.NeedsMonster) return 0;
            string criterio = reto.Completion.Trim();
            if (criterio.Length == 0) return 0;

            if (_porCriterio == null)
            {
                var tabla = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (int generico in Watched)
                {
                    var suyo = Challenges.Get(generico);
                    if (suyo != null) tabla.TryAdd(Clave(suyo), generico);
                }
                _porCriterio = tabla;
            }
            if (_porCriterio.TryGetValue(Clave(reto), out int igual)) return igual;

            if (Regex.IsMatch(criterio, @"^CK#\d+,1$")) return PrimeroDelSitio;
            if (Regex.IsMatch(criterio, @"^Ck#\d+,1$")) return UltimoDelSitio;
            if (Regex.IsMatch(criterio, @"^ST<\d+$")) return Crono;
            if (Regex.IsMatch(criterio, @"^Ta=0,\d+,1(&Ta=0,\d+,1)*$")) return NoQuitarPuntos;

            // Los guiones de jefe que se juzgan con lo que ya se cuenta: datos/defis_boss.json (D1a-63).
            if (PartesDe(reto.Id).Count > 0) return GuionDeJefe;
            return MismaDescripcion(reto);
        }

        /// <summary>
        /// Étape D1b-233n : un reto del sitio cuyo criterio no es idéntico al de su genérico pero cuya
        /// DESCRIPCIÓN sí lo es, con el mismo código de criterio (lo de antes del «=»). Es la regla que
        /// lee el jugador, y la descripción manda sobre el criterio (ver arriba). El único hoy: 763
        /// Elemental de la anomalía del monstruo 5663, <c>SC=hc0,e,t</c> donde el genérico 20 lleva
        /// <c>SC=hc0,e,s</c>; antes no se vigilaba y por eso no se imponía. Se juzga como el 20, con un
        /// elemento para todo el bando. Los <c>Ma=</c> no entran: ésos ya se emparejan con descripción.
        /// </summary>
        private static int MismaDescripcion(Challenges.Challenge reto)
        {
            string criterio = reto.Completion.Trim();
            int igual = criterio.IndexOf('=');
            if (igual <= 0 || criterio.StartsWith("Ma=", StringComparison.Ordinal)) return 0;
            string codigo = criterio.Substring(0, igual + 1);
            string descripcion = reto.Description.Trim();
            if (descripcion.Length == 0) return 0;

            foreach (int generico in Watched)
            {
                var suyo = Challenges.Get(generico);
                if (suyo == null || suyo.NeedsMonster) continue;
                if (suyo.Completion.Trim().StartsWith(codigo, StringComparison.Ordinal)
                    && suyo.Description.Trim() == descripcion)
                    return generico;
            }
            return 0;
        }

        /// <summary>
        /// Con qué se empareja un reto con su genérico: el criterio; y si es un <c>Ma=</c>, que es un
        /// guion propio, además la misma descripción (los cinco Bárbaro de un sitio, y ningún otro).
        /// </summary>
        private static string Clave(Challenges.Challenge reto)
        {
            string criterio = reto.Completion.Trim();
            return criterio.StartsWith("Ma=", StringComparison.Ordinal)
                ? criterio + "\u0001" + reto.Description.Trim()
                : criterio;
        }

        /// <summary>El número que lleva el criterio: el monstruo de CK#/Ck#, los turnos de ST&lt;.</summary>
        private static int Parametro(int id)
        {
            var hallado = Regex.Match(Challenges.Get(id)?.Completion ?? "", @"^(?:CK#|Ck#|ST<)(\d+)");
            return hallado.Success ? int.Parse(hallado.Groups[1].Value) : 0;
        }

        /// <summary>«GN&lt;k,0» de la activación: menos de k personajes en el bando. Cero si no lo pide.</summary>
        private static int MenosDePersonajes(int id)
        {
            var hallado = Regex.Match(Challenges.Get(id)?.Activation ?? "", @"GN<(\d+),0(?!\d)");
            return hallado.Success ? int.Parse(hallado.Groups[1].Value) : 0;
        }

        /// <summary>«{0} debe ser eliminado el primero / el último»: un monstruo concreto del sitio.</summary>
        private static async Task RetosDeUnMonstruoAsync(NetworkStream stream, FightInstance fight, Fighter victima)
        {
            foreach (int id in VivosDe(fight, PrimeroDelSitio))
            {
                int monstruo = Parametro(id);
                if (victima.MonsterId == monstruo) continue;
                bool yaCayoUno = false, quedaUno = false;
                foreach (var uno in fight.Rojo)
                {
                    if (uno.EsInvocado || uno.EsIlusion || uno.MonsterId != monstruo) continue;
                    if (uno.IsAlive) quedaUno = true; else yaCayoUno = true;
                }
                if (quedaUno && !yaCayoUno)
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} est tombé avant le monstre {monstruo}");
            }

            foreach (int id in VivosDe(fight, UltimoDelSitio))
            {
                int monstruo = Parametro(id);
                if (victima.MonsterId != monstruo) continue;
                foreach (var uno in fight.Rojo)
                {
                    if (!uno.IsAlive || uno.EsInvocado || uno.EsIlusion || uno.MonsterId == monstruo) continue;
                    await RomperUnoAsync(stream, fight, id, $"le monstre {monstruo} tombe alors qu'il reste {uno.Name}");
                    break;
                }
            }
        }

        /// <summary>Dúo, Trío, Cuarteto, Crono: ganado en menos de N turnos, y con k personajes como mucho.</summary>
        private static async Task RetosDeTiempoAsync(NetworkStream stream, FightInstance fight)
        {
            foreach (int id in VivosDe(fight, Crono))
            {
                int turnos = Parametro(id);
                if (turnos > 0 && fight.RoundNumber >= turnos)
                {
                    await RomperUnoAsync(stream, fight, id, $"gagné au tour {fight.RoundNumber}, il fallait moins de {turnos}");
                    continue;
                }

                int menosDe = MenosDePersonajes(id);
                int personajes = 0;
                foreach (var uno in fight.Azul) if (EsDresseur(uno)) personajes++;
                if (menosDe > 0 && personajes >= menosDe)
                    await RomperUnoAsync(stream, fight, id, $"{personajes} personnages, il en fallait moins de {menosDe}");
            }
        }

        /// <summary>¿Hay otro aliado en el reflejo de quien remata, al otro lado del muerto?</summary>
        private static bool HayAliadoEnEspejo(FightInstance fight, Fighter quienRemata, Fighter victima)
        {
            int reflejo = MapGeometry.Reflejar(quienRemata.CellId, victima.CellId);
            if (reflejo < 0) return false;
            foreach (var otro in fight.Azul)
            {
                if (otro.IsAlive && otro.Id != quienRemata.Id && otro.CellId == reflejo) return true;
            }
            return false;
        }

        private static bool SigueVivo(FightInstance fight, long fighterId)
        {
            foreach (var uno in fight.Rojo) if (uno.Id == fighterId) return uno.IsAlive;
            return false;
        }

        /// <summary>
        /// Señalar a un enemigo para un reto, y decírselo al cliente con el kwm para que le ponga
        /// la marca encima.
        ///
        /// El objetivo viaja con su identificador y con SU CASILLA, pero la casilla es una foto
        /// del momento: el servidor NO la reemite cuando el señalado anda. Se comprobó siguiendo
        /// al bicho por la captura —se movió de la 262 a la 218 y no salió ningún mensaje de
        /// retos— y quien le sigue la pista es el cliente, por el identificador. Los dos mensajes
        /// que llevan casillas distintas son de dos reconexiones, y cada uno es la foto entera.
        ///
        /// Volver a señalar a mitad de combate NO ESTÁ MEDIDO: en las 305 capturas no hay ni una
        /// pareja de mensajes del mismo reto con distinto objetivo. Lo que sí dice la descripción
        /// del Asesino a sueldo es que «cada vez que se elimine al enemigo indicado,
        /// inmediatamente se indica un nuevo enemigo», así que se hace, y por este mismo mensaje,
        /// que es el único que puede llevarlo.
        /// </summary>
        private static async Task SenalarAsync(NetworkStream stream, FightInstance fight, int reto,
                                               Fighter? aQuien)
        {
            if (aQuien == null) return;

            fight.ChallengeTargets[reto] = aQuien.Id;

            int xp = 0, butin = 0;
            foreach (var (id, suXp, suButin) in fight.ChallengesFixed)
            {
                if (id == reto) { xp = suXp; butin = suButin; }
            }

            byte[] ldd = Network.FightProtocol.BuildChallenge(
                reto, xp, butin, new[] { (aQuien.CellId, aQuien.Id) });

            await FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Kwm,
                Network.FightProtocol.BuildChallengeObjective(ldd)));

            Console.WriteLine($"[Défis] « {Challenges.Get(reto)?.NomJournal ?? reto.ToString()} » désigne " +
                              $"{aQuien.Name}.");
        }

        /// <summary>
        /// Uno cualquiera de los que siguen en pie, sin invocaciones: no entran en el orden de
        /// muertes. A suertes, que es lo honrado, y con el dado del combate.
        /// </summary>
        private static Fighter? UnEnemigoVivo(FightInstance fight)
        {
            var vivos = new List<Fighter>();
            foreach (var uno in fight.Rojo)
            {
                if (uno.IsAlive && !uno.EsInvocado && !uno.EsIlusion) vivos.Add(uno);
            }
            return vivos.Count == 0 ? null : vivos[fight.Dado.Entre(0, vivos.Count)];
        }

        /// <summary>¿Está señalado ese luchador para ese reto?</summary>
        private static bool EsElSenalado(FightInstance fight, int reto, long quien)
            => fight.ChallengeTargets.TryGetValue(reto, out long suyo) && suyo == quien;

        /// <summary>«No se ha conseguido el reto $challenge{1} por culpa de <b>{0}</b>.»</summary>
        private const int ChallengeFailedMessage = 188;

        /// <summary>
        /// Romper un reto: se avisa una vez, en el momento, y no se vuelve a mirar.
        ///
        /// Y detrás del kwl va un aviso al chat diciendo POR CULPA DE QUIÉN, que es algo que sale
        /// en las capturas y no habíamos visto: en la mazmorra, cuando un hechizo de zona mató a
        /// tres de golpe y reventó el reto del orden, el servidor mandó
        ///
        ///   kwl 0823
        ///   lqn 10bc01 220c "Sacri-Master" 2202 "35"
        ///
        /// o sea el mensaje 188 con el nombre del culpable y el número del reto. Los dos en la
        /// misma milésima, y el kwl POR DELANTE de las tres muertes: el servidor da el reto por
        /// roto en el golpe, no en la muerte.
        /// </summary>
        private static async Task BreakAsync(NetworkStream stream, FightInstance fight, int regla,
                                             string porque, string culpable = "")
        {
            // Todos los que siguen la regla: el genérico y los del sitio con su mismo criterio (D1a-60).
            foreach (int id in VivosDe(fight, regla)) await RomperUnoAsync(stream, fight, id, porque, culpable);
        }

        private static async Task RomperUnoAsync(NetworkStream stream, FightInstance fight, int id,
                                                 string porque, string culpable = "")
        {
            if (!fight.ChallengesBroken.Add(id)) return;

            await FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Kwl,
                Network.FightProtocol.BuildChallengeResult(id, false)));

            if (culpable.Length == 0) culpable = GameState.CharacterName;
            await FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Lqn,
                ConnectionProtocol.BuildSystemMessage(ChallengeFailedMessage,
                                                      culpable, id.ToString())));

            Console.WriteLine($"[Défis] « {Challenges.Get(id)?.NomJournal ?? id.ToString()} » ÉCHOUÉ : {porque}.");
        }

        /// <summary>¿Tiene a alguien de ese bando pegado? Pegado es a una casilla, sin diagonales.</summary>
        private static bool Adyacente(FightInstance fight, Fighter quien, int bando)
        {
            var lista = bando == 0 ? fight.Azul : fight.Rojo;
            foreach (var otro in lista)
            {
                if (!otro.IsAlive || otro.Id == quien.Id) continue;
                if (MapGeometry.Distance(quien.CellId, otro.CellId) == 1) return true;
            }
            return false;
        }

        private static bool PegadoAOtroJugador(FightInstance fight, Fighter quien)
        {
            foreach (var otro in fight.Azul)
            {
                if (!otro.IsAlive || otro.Id == quien.Id || !EsDresseur(otro)) continue;
                if (MapGeometry.Distance(quien.CellId, otro.CellId) == 1) return true;
            }
            return false;
        }

        /// <summary>
        /// ¿Está alineado con algún aliado? En recto es compartir fila o columna; en diagonal, que
        /// se aparten lo mismo en las dos.
        /// </summary>
        private static bool AlineadoConUnAliado(FightInstance fight, Fighter quien, bool diagonal)
        {
            var (x, y) = MapGeometry.CellToPoint(quien.CellId);
            foreach (var otro in fight.Azul)
            {
                if (!otro.IsAlive || otro.Id == quien.Id) continue;
                var (ox, oy) = MapGeometry.CellToPoint(otro.CellId);

                if (diagonal)
                {
                    int dx = Math.Abs(ox - x), dy = Math.Abs(oy - y);
                    if (dx != 0 && dx == dy) return true;
                }
                else if (ox == x || oy == y) return true;
            }
            return false;
        }

        /// <summary>¿Le ve algún enemigo desde donde está?</summary>
        private static bool LoVeAlgunEnemigo(FightInstance fight, Fighter quien)
        {
            MapManager.LosBlockingCells.TryGetValue(fight.MapId, out var tapan);
            foreach (var enemigo in fight.Rojo)
            {
                if (!enemigo.IsAlive) continue;
                if (MapGeometry.HasLineOfSight(enemigo.CellId, quien.CellId, tapan)) return true;
            }
            return false;
        }

        /// <summary>
        /// ¿Está la casilla pegada a un obstáculo? Cuentan los agujeros y también los bordes del
        /// mapa, que es lo que dice la descripción del reto: una casilla del borde tiene menos de
        /// cuatro vecinas, y eso ya la deja pegada a algo.
        /// </summary>
        private static bool JuntoAObstaculo(FightInstance fight, int cell)
        {
            if (!MapManager.FightWalkableCells.TryGetValue(fight.MapId, out var pisables)) return false;

            int vecinas = 0;
            foreach (int vecina in MapGeometry.GetNeighbors(cell))
            {
                vecinas++;
                if (!pisables.Contains(vecina)) return true;
            }
            return vecinas < 4;
        }
    }
}
