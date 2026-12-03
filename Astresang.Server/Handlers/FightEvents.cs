using System;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Astresang.World.Fights;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// El bus de sucesos del combate: el ÚNICO sitio por donde lo de fuera se entera de lo que
    /// pasa en un combate, y el único por donde puede tocar lo que se reparte.
    /// </summary>
    /// <remarks>
    /// Los diarios de combate, los malus de las sanciones, la parte de experiencia del familiar,
    /// los contenidos propios... todos quieren meter la mano en el combate. Si cada uno pusiera su
    /// propia llamada dentro de FightHandler, el motor acabaría lleno de «y ahora avisa a esto»
    /// repartidos por nueve mil líneas. Aquí se suscriben, y el motor sólo avisa.
    ///
    /// Dos clases de cosas:
    ///
    ///   - los SUCESOS sólo avisan (<see cref="Empieza"/>, <see cref="EmpiezaTurno"/>,
    ///     <see cref="AcabaTurno"/>, <see cref="Acaba"/>): quien escucha mira, no cambia nada;
    ///   - los GANCHOS dejan cambiar algo (<see cref="AlRepartir"/>): quien escucha recibe un
    ///     objeto y le cambia lo que quiera. Sin nadie escuchando, todo sale exactamente igual.
    ///
    /// Quien escucha no puede romper el combate: si lanza una excepción, se apunta en el registro
    /// y se sigue con el siguiente. Un diario que falla no puede dejar a un jugador sin su final.
    ///
    /// Se avisa desde el hilo del combate, en orden, sin esperar a nadie: quien tenga algo lento
    /// que hacer (escribir en la base, por ejemplo) que lo encole y vuelva.
    ///
    /// Las etapas que vienen añaden aquí sus sucesos y sus ganchos (refusar un lanzamiento, daño
    /// antes y después de reducciones, cura, PV mínimos, fin forzado...). La regla es la misma
    /// para todos: se declaran AQUÍ y el motor llama al <c>Avisar…</c> o al gancho que toque. Lo
    /// vigila FightArchitectureTests: ningún otro fichero del combate declara un <c>event</c>.
    /// </remarks>
    public static class FightEvents
    {
        // ─── Sucesos: sólo avisan ───────────────────────────────────────────

        /// <summary>Se acabó la colocación y arranca el combate. Una vez por combate.</summary>
        public static event Action<FightInstance> Empieza;

        /// <summary>
        /// Le toca a alguien: el turno queda abierto (el cliente ya ha confirmado). Una vez por
        /// turno, aunque en un desafío confirmen los dos clientes.
        /// </summary>
        public static event Action<FightInstance, Fighter> EmpiezaTurno;

        /// <summary>
        /// Se acaba el turno de alguien, nada más anunciarlo y antes de lo que hacen las actitudes,
        /// los glifos y las esperas al final del turno.
        /// </summary>
        public static event Action<FightInstance, Fighter> AcabaTurno;

        /// <summary>
        /// El combate se ha acabado de verdad (ya no hay oleada que entre): el segundo argumento
        /// dice si ganó el bando azul. Una vez por combate, antes de los finales de cada uno.
        /// </summary>
        public static event Action<FightInstance, bool> Acaba;

        /// <summary>
        /// Alguien anda: ya ha pagado sus PM y ya está en la casilla de llegada, y todavía no ha
        /// pisado nada (glifos, trampas) ni ha arrastrado a quien lleve. El camino va entero,
        /// casilla a casilla, con la de salida delante. Jugadores y monstruos.
        /// </summary>
        public static event Action<FightInstance, Fighter, IReadOnlyList<int>> Camina;

        /// <summary>
        /// A trigger goes off on somebody, whether anything waits on it or not (D1a-26: the tests
        /// of the triggers listen here).
        /// </summary>
        public static event Action<FightInstance, Fighter, string> Salta;

        internal static void AvisarSalta(FightInstance fight, Fighter quien, string disparador)
            => Avisar(Salta, nameof(Salta), h => h(fight, quien, disparador));

        /// <summary>
        /// Alguien lanza un hechizo (o pega con el arma, hechizo 0): ya ha pagado sus PA y todavía
        /// no ha pasado nada. Jugadores y monstruos.
        /// </summary>
        public static event Action<FightInstance, Fighter, Lanzamiento> Lanza;

        /// <summary>
        /// Alguien abandona el combate, y todavía no ha caído. El tercer argumento dice si fue desde
        /// fuera, desde la pantalla de personajes, y no desde el botón del combate.
        /// </summary>
        public static event Action<FightInstance, Fighter, bool> Abandona;

        /// <summary>
        /// El staff hace ganar a un bando (<c>.gagner</c>), y los de enfrente todavía no han caído.
        /// El final llega luego por <see cref="Acaba"/>, como en cualquier otro combate.
        /// </summary>
        public static event Action<FightInstance, int> GanaElStaff;

        /// <summary>
        /// El staff anula el combate (<c>.annuler</c>): se acaba sin ganador y sin reparto, y por eso
        /// no pasa por <see cref="Acaba"/>, que dice quién ganó.
        /// </summary>
        public static event Action<FightInstance> Anula;

        /// <summary>
        /// Alguien pierde vida, ya descontada: golpe de hechizo o de arma, veneno, reacción,
        /// choque de un empujón, salpicadura, reparto. La <see cref="PerdidaDeVida.Origen"/> dice
        /// de dónde viene, y si fue automática (S10.57: no rompe los retos de objetivo). Lo que
        /// no es daño no pasa: dar la vida propia (transferencia) ni el escudo que se come el
        /// golpe. Étape D1a-22.
        /// </summary>
        public static event Action<FightInstance, PerdidaDeVida> PierdeVida;

        /// <summary>
        /// Alguien pierde PA, PM o alcance por un efecto que SÍ le llega: retirada (101, 127,
        /// 168, 169, 1079, 1080, 116), robo (84, 77, 320). Lo esquivado no pasa. Es lo que leen los
        /// retos «no quites PA / PM / alcance» (criterio <c>Ta=</c>, D1a-62).
        /// </summary>
        public static event Action<FightInstance, RetiroDePuntos> RetiraPuntos;

        /// <summary>
        /// Un disparador que sale de un LANZAMIENTO, con quien lo provoca (D1b-53): empujado o
        /// atraído (<c>P</c>), teletransportado (<c>TP</c>), cambiado de sitio (<c>MS</c>), un estado
        /// que se pone (<c>EON&lt;n&gt;</c>)… El tercer argumento es el disparador, el cuarto quien
        /// lanzó. Una vez por lanzamiento, combatiente y disparador. Lo leen los retos «no desplaces»,
        /// «nadie entra en el estado X».
        /// </summary>
        public static event Action<FightInstance, Fighter, string, Fighter> SaltaPor;

        /// <summary>Alguien vuelve a la vida en el combate (el segundo), por obra del tercero. D1b-53.</summary>
        public static event Action<FightInstance, Fighter, Fighter> Resucita;

        /// <summary>
        /// Va a entrar una oleada de un donjon (su número: la primera es la del principio, así que
        /// la que entra es la 2 o más), antes de que se una ningún monstruo suyo. D1b-53.
        /// </summary>
        public static event Action<FightInstance, int> LlegaOleada;

        internal static void AvisarSaltaPor(FightInstance fight, Fighter quien, string disparador, Fighter fuente)
            => Avisar(SaltaPor, nameof(SaltaPor), h => h(fight, quien, disparador, fuente));

        internal static void AvisarResucita(FightInstance fight, Fighter quien, Fighter porQuien)
            => Avisar(Resucita, nameof(Resucita), h => h(fight, quien, porQuien));

        internal static void AvisarLlegaOleada(FightInstance fight, int numero)
            => Avisar(LlegaOleada, nameof(LlegaOleada), h => h(fight, numero));

        // ─── Ganchos: dejan cambiar algo ────────────────────────────────────

        /// <summary>
        /// Lo que va a cobrar una persona al acabar el combate, ya con los retos y el koliseo
        /// dentro, justo antes de dárselo. Quien escucha puede cambiar la experiencia y los kamas
        /// del <see cref="Reparto"/>; el motor da lo que quede, y nunca menos de cero.
        /// </summary>
        public static event Action<Reparto> AlRepartir;

        /// <summary>Destination propre à un gagnant avant le rechargement de la carte de rôle.</summary>
        internal static event Action<SortieCombat> RetourApresVictoire;

        // ─── Lo que llama el motor ──────────────────────────────────────────

        internal static void AvisarEmpieza(FightInstance fight)
            => Avisar(Empieza, nameof(Empieza), h => h(fight));

        internal static void AvisarEmpiezaTurno(FightInstance fight, Fighter quien)
            => Avisar(EmpiezaTurno, nameof(EmpiezaTurno), h => h(fight, quien));

        internal static void AvisarAcabaTurno(FightInstance fight, Fighter quien)
            => Avisar(AcabaTurno, nameof(AcabaTurno), h => h(fight, quien));

        internal static void AvisarAcaba(FightInstance fight, bool azulGana)
            => Avisar(Acaba, nameof(Acaba), h => h(fight, azulGana));

        // Dos llamadas por suceso, una por cada sitio del motor (el jugador y el monstruo andan y
        // lanzan por caminos distintos): así cada una sale de un solo sitio, como las demás.

        internal static void AvisarCamina(FightInstance fight, Fighter quien, IReadOnlyList<int> camino)
            => Avisar(Camina, nameof(Camina), h => h(fight, quien, camino));

        internal static void AvisarCaminaMonstruo(FightInstance fight, Fighter quien, IReadOnlyList<int> camino)
            => Avisar(Camina, nameof(Camina), h => h(fight, quien, camino));

        internal static void AvisarLanza(FightInstance fight, Fighter quien, Lanzamiento lanzamiento)
            => Avisar(Lanza, nameof(Lanza), h => h(fight, quien, lanzamiento));

        internal static void AvisarLanzaMonstruo(FightInstance fight, Fighter quien, Lanzamiento lanzamiento)
            => Avisar(Lanza, nameof(Lanza), h => h(fight, quien, lanzamiento));

        // Lo que se lanza sin pasar por los caminos de arriba, con el mismo suceso (étape D1a-20): el
        // hechizo de comportamiento de un monstruo y una trampa o un glifo que salta. Lo dice su
        // Origen, y el lanzador es el dueño, a quien cae en el Objetivo. No cuesta PA.

        internal static void AvisarLanzaConducta(FightInstance fight, Fighter quien, Lanzamiento lanzamiento)
            => Avisar(Lanza, nameof(Lanza), h => h(fight, quien, lanzamiento));

        internal static void AvisarLanzaGlifo(FightInstance fight, Fighter quien, Lanzamiento lanzamiento)
            => Avisar(Lanza, nameof(Lanza), h => h(fight, quien, lanzamiento));

                internal static void AvisarAbandona(FightInstance fight, Fighter quien)
            => Avisar(Abandona, nameof(Abandona), h => h(fight, quien, false));

        internal static void AvisarAbandonaDesdeFuera(FightInstance fight, Fighter quien)
            => Avisar(Abandona, nameof(Abandona), h => h(fight, quien, true));

        internal static void AvisarGanaElStaff(FightInstance fight, int ganador)
            => Avisar(GanaElStaff, nameof(GanaElStaff), h => h(fight, ganador));

        // Dos llamadas, como las de andar: la anulación tiene dos salidas, con gente conectada y sin.

        internal static void AvisarAnula(FightInstance fight)
            => Avisar(Anula, nameof(Anula), h => h(fight));

        internal static void AvisarAnulaSinNadie(FightInstance fight)
            => Avisar(Anula, nameof(Anula), h => h(fight));

        internal static void AvisarPierdeVida(FightInstance fight, PerdidaDeVida perdida)
            => Avisar(PierdeVida, nameof(PierdeVida), h => h(fight, perdida));

        internal static void AvisarRetiraPuntos(FightInstance fight, RetiroDePuntos retiro)
            => Avisar(RetiraPuntos, nameof(RetiraPuntos), h => h(fight, retiro));

        /// <summary>
        /// Pasa el reparto de una persona por quien escuche y devuelve lo que queda. Sin nadie
        /// escuchando devuelve lo mismo que entró.
        /// </summary>
        internal static Reparto Repartir(FightInstance fight, long personaje, bool gano,
                                         long experiencia, long kamas)
        {
            var reparto = new Reparto(fight, personaje, gano, experiencia, kamas);
            Avisar(AlRepartir, nameof(AlRepartir), h => h(reparto));
            return reparto;
        }

        internal static RetourDefaite.Lieu DestinationApresVictoire(long personnage, long carte)
        {
            var sortie = new SortieCombat(personnage, carte);
            Avisar(RetourApresVictoire, nameof(RetourApresVictoire), h => h(sortie));
            return sortie.Destination;
        }

        /// <summary>
        /// Llama a cada uno de los que escuchan, por separado: el que falla se apunta y no le
        /// quita el aviso a los demás.
        /// </summary>
        private static void Avisar<T>(T manejadores, string suceso, Action<T> llamar) where T : Delegate
        {
            if (manejadores == null) return;

            foreach (var uno in manejadores.GetInvocationList())
            {
                try
                {
                    llamar((T)uno);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Événements de combat] Échec de l'abonné à « {suceso} » " +
                                     $"({uno.Method.DeclaringType?.Name}.{uno.Method.Name}) : {ex.Message}");
                }
            }
        }
    }

    /// <summary>Un lanzamiento, tal como lo cuenta <see cref="FightEvents.Lanza"/>.</summary>
    /// <param name="Hechizo">El hechizo; 0 es el arma.</param>
    /// <param name="Grado">Su grado (1 a 6...), no el identificador del nivel.</param>
    /// <param name="Casilla">La casilla apuntada.</param>
    /// <param name="Objetivo">Quien estaba en esa casilla, o 0.</param>
    /// <param name="Critico">Si salió crítico.</param>
    /// <param name="CostePa">Los PA que ha costado.</param>
    /// <param name="Origen">Vacío si lo ha lanzado alguien; si no, «conduite» o «piege».</param>
    public readonly record struct Lanzamiento(int Hechizo, int Grado, int Casilla, long Objetivo, bool Critico, int CostePa,
                                              string Origen = "")
    {
        /// <summary>La casilla que apuntó, si la confusión se la cambió: el banco de repetición la necesita.</summary>
        public int? Apuntada { get; init; }
    }

    /// <summary>PA, PM o alcance perdidos, tal como los cuenta <see cref="FightEvents.RetiraPuntos"/>.</summary>
    /// <param name="Quien">Quien los pierde.</param>
    /// <param name="Autor">Quien se los quita (el lanzador; el dueño del glifo o de la trampa).</param>
    /// <param name="Efecto">El número de efecto del catálogo (127 «-PM», 77 «roba PM»…).</param>
    /// <param name="Caracteristica">1 PA, 23 PM, 19 alcance.</param>
    /// <param name="Cuanto">Los que le llegan de verdad, en positivo.</param>
    /// <param name="Hechizo">El hechizo de donde sale.</param>
    public readonly record struct RetiroDePuntos(long Quien, long Autor, int Efecto, int Caracteristica, int Cuanto, int Hechizo);

    /// <summary>Una pérdida de vida, tal como la cuenta <see cref="FightEvents.PierdeVida"/>.</summary>
    /// <param name="Quien">Quien pierde la vida.</param>
    /// <param name="Autor">Quien la quita: el que lanza, el dueño del glifo, el que empuja; 0 si nadie.</param>
    /// <param name="Cuanto">Lo que se va de verdad, ya recortado por la vida que le quedaba.</param>
    /// <param name="Elemento">0 neutral, 1 tierra, 2 fuego, 3 agua, 4 aire; -1 sin elemento.</param>
    /// <param name="Hechizo">El hechizo de donde sale (0 el arma o nada).</param>
    /// <param name="Efecto">El número de efecto del golpe (0 un choque).</param>
    /// <param name="Origen">De dónde viene el golpe.</param>
    /// <param name="Interceptado">Iba para otro y éste se lo ha quedado (765).</param>
    public readonly record struct PerdidaDeVida(long Quien, long Autor, int Cuanto, int Elemento, int Hechizo, int Efecto,
                                                DamageSource Origen, bool Interceptado = false)
    {
        /// <summary>Si nadie lo eligió en ese momento: no rompe un reto de objetivo (S10.57).</summary>
        public bool Automatico => Origen.IsAutomatic();
    }

    /// <summary>Lo que cobra una persona al acabar un combate, mientras pasa por <see cref="FightEvents.AlRepartir"/>.</summary>
    public sealed class Reparto
    {
        internal Reparto(FightInstance combate, long personaje, bool gano, long experiencia, long kamas)
        {
            Combate = combate;
            Personaje = personaje;
            Gano = gano;
            Experiencia = experiencia;
            Kamas = kamas;
            ExperienciaDelMotor = experiencia;
            KamasDelMotor = kamas;
        }

        public FightInstance Combate { get; }

        /// <summary>El personaje que cobra.</summary>
        public long Personaje { get; }

        public bool Gano { get; }

        /// <summary>Lo que calculó el motor, por si quien escucha quiere partir de ahí.</summary>
        public long ExperienciaDelMotor { get; }

        public long KamasDelMotor { get; }

        private long _experiencia;
        private long _kamas;

        /// <summary>La experiencia que se le va a dar. Nunca baja de cero.</summary>
        public long Experiencia
        {
            get => _experiencia;
            set => _experiencia = Math.Max(0, value);
        }

        /// <summary>Los kamas que se le van a dar. Nunca bajan de cero.</summary>
        public long Kamas
        {
            get => _kamas;
            set => _kamas = Math.Max(0, value);
        }

        /// <summary>
        /// Objetos de más que se le dan (modelo → cantidad), además del botín del motor: lo que
        /// llevaba un recaudador vencido (étape D1b-19). El motor los mete en la mochila y en la
        /// pantalla del final como el resto del botín.
        /// </summary>
        public Dictionary<int, int> Objetos { get; } = new Dictionary<int, int>();
    }

    internal sealed class SortieCombat(long personnage, long carteDuCombat)
    {
        internal long Personnage => personnage;
        internal long CarteDuCombat => carteDuCombat;
        internal RetourDefaite.Lieu Destination { get; set; }
    }
}
