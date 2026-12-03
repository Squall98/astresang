using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.World.Fights
{
    /// <summary>
    /// A qué afecta un embrujo que no toca una característica suelta.
    ///
    /// Los tres salen del catálogo de efectos del cliente y comparten forma: el hechizo afectado
    /// viaja en el <c>diceNum</c> y lo que se le suma, en el <c>value</c>.
    ///
    ///   293  "#1: +#3 de daños básicos"     280  "+#3 de alcance mínimo"
    ///   281  "#1: +#3 de alcance máximo"
    ///
    /// The rest of the family, read when the spell is cast (D1a-25, Kanigroula's Motivation captivante):
    ///
    ///   284  "+#3 de curas"              285  "-#3 PA"                    286  "-#3 de reactivación"
    ///   287  "+#3% de crítico"           288  "lanzamiento en línea desactivado"
    ///   289  "línea de visión desactivada"
    ///   290  "+#3 lanzamiento(s) por turno"   291  "+#3 lanzamiento(s) por objetivo"
    /// </summary>
    public enum SpellAspect
    {
        Nada = 0,
        DanoBase = 293,
        AlcanceMinimo = 280,
        AlcanceMaximo = 281,
        AlcanceModificable = Combat.EffectSupport.SpellRangeModifiable,
        ObjetivoVisible = Combat.EffectSupport.SpellVisibleTargetRequired,
        Curas = 284,
        CostePa = 285,
        Relance = 286,
        Critico = 287,
        SinLinea = 288,
        SinVista = 289,
        PorTurno = 290,
        PorObjetivo = 291,
    }

    /// <summary>
    /// Un embrujo: lo que un hechizo deja puesto sobre alguien, y hasta cuándo.
    ///
    /// No hay ninguna lista de hechizos escrita a mano detrás de esto. Cada embrujo sale de una
    /// entrada del <c>EffectsJson</c> del hechizo, y lo que significa el número de efecto lo dice
    /// la tabla <c>Effects</c> del cliente. Aquí sólo se guarda lo ya resuelto.
    /// </summary>
    public sealed class Buff
    {
        /// <summary>El número correlativo con el que viaja al cliente, empezando por uno.</summary>
        public int Numero { get; set; }

        public int EffectId { get; set; }
        public int EffectUid { get; set; }

        /// <summary>La característica que toca, o cero si lo suyo va por otro lado.</summary>
        public int Caracteristica { get; set; }

        /// <summary>Cuánto, ya con su signo.</summary>
        public int Cuanto { get; set; }

        /// <summary>Si afecta a un hechizo concreto, cuál y de qué manera.</summary>
        public SpellAspect Sobre { get; set; }
        public int HechizoAfectado { get; set; }

        /// <summary>El estado que pone o quita, si es de los que hacen eso.</summary>
        public int Estado { get; set; }

        /// <summary>La apariencia temporal impuesta por el efecto 335, o cero.</summary>
        public int Apariencia { get; set; }

        public int HechizoOrigen { get; set; }
        public int NivelOrigen { get; set; }
        public long Quien { get; set; }
        public string Disparador { get; set; } = "I";

        /// <summary>La ronda en la que se cae. Menos uno es "hasta que acabe el combate".</summary>
        public int CaducaEnRonda { get; set; }

        /// <summary>
        /// La ronda en la que EMPIEZA a valer. Para casi todos es la del lanzamiento; para los
        /// retardados, tantas rondas después como diga el retardo del efecto.
        ///
        /// Sin esto no había manera de expresar «esto empieza dentro de dos turnos», que es lo que
        /// hace la Flecha Castigadora, y el embrujo se aplicaba entero en el acto.
        /// </summary>
        public int EmpiezaEnRonda { get; set; }

        /// <summary>
        /// Si se suma al que ya hubiera igual en vez de sustituirlo. Lo llevan los que un hechizo
        /// va poniendo cada vez que pasa algo —cada paso, cada golpe recibido—, que se acumulan.
        /// </summary>
        public bool Apila { get; set; }

        /// <summary>
        /// How many equivalent rows may coexist on the bearer: the spell level's
        /// <c>maxStack</c>. Minus one is no limit, zero and one are "the new one replaces the
        /// old", and a larger number is the cap, the oldest giving way.
        /// </summary>
        /// <remarks>
        /// Measured on the Yopuka captures: Fervor (-1) cast twice in a turn keeps both
        /// shields, rows 10 and 11; Pugilato (-1) its two "+18 de daños básicos"; Tumulto (-1)
        /// puts one "+20" per enemy hit, rows 103 and 104 in one cast. Espada del Juicio (1)
        /// cast again drops its shield -- jya 9, jwe 514 -- and puts row 13; Sentencia (1) the
        /// same with its state. Presión and Espada Destructora are 2, which is what "erosiona"
        /// twice on one target adds up to.
        /// </remarks>
        public int MaxStacks { get; set; }

        /// <summary>
        /// An instantaneous heal waiting for <see cref="EmpiezaEnRonda"/>. The amount is resolved
        /// when the spell is cast, like every other delayed buff, but missing-life capping is done
        /// only when the heal becomes due.
        /// </summary>
        public int PendingHealPoints { get; set; }

        /// <summary>
        /// A row that is only WAITING: the effect has a delay and nothing of it applies until
        /// <see cref="EmpiezaEnRonda"/>. The real server registers it with trigger "Y", hidden
        /// from the panel, and drops it when the effect goes off: the kill of a beacon two
        /// rounds after its birth, the script marker and the +1 MP of Paso de Cacería on the
        /// next turn. What it will do is in <see cref="EffectId"/>, <see cref="Caracteristica"/>
        /// and <see cref="Cuanto"/>, and how long it will then last in <see cref="Duracion"/>.
        /// </summary>
        public bool Pendiente { get; set; }

        /// <summary>
        /// The catalogue numbers of the row, kept for the frames: the dice, the value, and how
        /// dispellable it is. A pending row announces them twice, once waiting and once live.
        /// </summary>
        public int Dado { get; set; }
        public int Cara { get; set; }
        public int Valor { get; set; }
        public int Dispellable { get; set; }

        /// <summary>How many rounds a pending row lasts once it goes off.</summary>
        public int Duracion { get; set; }

        /// <summary>
        /// Whether the row is a critical list's, for the f9 of its frames: a waiting row keeps
        /// it and hands it to the live row it turns into (Espada del Destino's "+40" waits
        /// flagged and goes off flagged, row 29 off row 28 in its capture).
        /// </summary>
        public bool Critico { get; set; }

        /// <summary>
        /// The pending row this one came out of, for the client to link the two: the activated
        /// +1 MP of Paso de Cacería carries the number of its "Y" row. Zero when it has none.
        /// </summary>
        public int Padre { get; set; }

        /// <summary>
        /// Whether the row counts right now: started, and still on the bearer. Expiry is the
        /// sweep's business, not this one's -- a row whose round has come stays in force until
        /// the sweep takes it at its caster's turn, which is when the real server drops it.
        /// </summary>
        public bool Vivo(int ronda) => ronda >= EmpiezaEnRonda && !Pendiente;
    }

    /// <summary>
    /// Los embrujos y los estados que uno lleva encima, y las actitudes que le dan sus objetos.
    ///
    /// Va aparte del <see cref="Fighter"/> para que se pueda mirar de un vistazo qué hay puesto y
    /// quién lo puso, que es justo lo que el cliente pinta en el panel de embrujos.
    /// </summary>
    public sealed class Buffs
    {
        private readonly List<Buff> _puestos = new List<Buff>();
        private readonly HashSet<int> _estados = new HashSet<int>();

        /// <summary>
        /// Los hechizos que los objetos regalan: las actitudes de los dofus y de los trofeos, que
        /// vienen del efecto 1175 de cada objeto. Se registran al empezar el combate y son las que
        /// se disparan al principio y al final de cada turno.
        /// </summary>
        public List<int> Actitudes { get; } = new List<int>();

        /// <summary>
        /// The grade an attitude is held at, for the few that have one: the initial spells of a
        /// character's own choices are cast at his grade of the choice -- 25200 "Explobomba" at
        /// grade 3 for the Tymador who has Explobomba at 3 -- while an item's attitude is always its
        /// grade one, and a class passive the grade the level opens (ClassPassives.PassiveGrade, D1b-247).
        /// </summary>
        private readonly Dictionary<int, int> _gradosDeActitud = new Dictionary<int, int>();

        public void PonerActitud(int hechizo, int grado = 1)
        {
            if (!Actitudes.Contains(hechizo)) Actitudes.Add(hechizo);
            if (grado > 1) _gradosDeActitud[hechizo] = grado;
        }

        public int GradoDeActitud(int hechizo)
            => _gradosDeActitud.TryGetValue(hechizo, out int grado) ? grado : 1;

        /// <summary>
        /// The round a summon's own spell was put on it, for its delayed rows: the Bonbombe of
        /// the Cour Sombre (spell 4690) carries "141 under TE, delay 1" -- it blows up at the end
        /// of its SECOND turn, once its summoner has a second bomb out, as the guide says. Held as
        /// an attitude with no round, the delay was never read and one bomb alone killed the
        /// player at the end of its first turn (D1b-58). -1 for an attitude with no such round
        /// (an item's, a class passive): its delayed rows behave as before.
        /// </summary>
        private readonly Dictionary<int, int> _rondasDeActitud = new Dictionary<int, int>();

        public void MarcarRondaDeActitud(int hechizo, int ronda) => _rondasDeActitud[hechizo] = ronda;

        public int RondaDeActitud(int hechizo)
            => _rondasDeActitud.TryGetValue(hechizo, out int ronda) ? ronda : -1;

        /// <summary>
        /// Los hechizos que uno lleva puestos y que TODAVÍA TIENEN ALGO QUE HACER más adelante.
        ///
        /// Un hechizo no se acaba al lanzarlo: sus efectos con disparador distinto de "I" quedan a
        /// la espera de que pase lo suyo. El Centinela del Ocra es el caso claro: al lanzarlo da
        /// diez de alcance y un veinte por ciento de daños a distancia, y luego, POR CADA PASO que
        /// se anda, se come uno de alcance y un dos por ciento. Ese "por cada paso" es el
        /// disparador CCMPARR, y para poder dispararlo hay que acordarse de que el hechizo sigue
        /// puesto.
        ///
        /// Es lo mismo que las actitudes de los objetos, pero con fecha de caducidad.
        /// </summary>
        public List<ActiveSpell> ActiveSpells { get; } = new List<ActiveSpell>();

        /// <summary>Un hechizo que sigue puesto y en qué grado, hasta que se caiga.</summary>
        public sealed class ActiveSpell
        {
            public int Hechizo { get; set; }
            public int Grado { get; set; }
            public int CaducaEnRonda { get; set; }

            /// <summary>
            /// Who cast it, and therefore who its later effects come from: Polvo's "explode if
            /// destroyed" is the Tymador's doing on his bomb, not the bomb's on itself. Zero
            /// means the bearer.
            /// </summary>
            public long Lanzador { get; set; }

            /// <summary>
            /// The round the hook was put in. A hooked row with a delay does not go off before
            /// this round plus its delay: Furor's decay is a "1160 under TE" with a delay of
            /// one, and it fires at the end of a turn of the round AFTER the cast.
            /// </summary>
            public int PuestoEnRonda { get; set; }

            /// <summary>
            /// Whether the cast that put it was critical: the hook fires with the critical
            /// lists. Pugilato's turn-end 406 goes out flagged, from the critical list's own
            /// entry (uid 371557), when the cast was.
            /// </summary>
            public bool Critico { get; set; }

            /// <summary>
            /// Whether the hook still holds: like a row, through its expiry round until the sweep
            /// takes it at its caster's turn (<see cref="Barrer"/>). Falling with the round, a
            /// one-round hook on somebody who plays before his caster was gone before his turn:
            /// Sentencia's blow never came (D1a-52). The round after, it is over whoever's turn
            /// did not come.
            /// </summary>
            public bool Vivo(int ronda) => CaducaEnRonda < 0 || ronda <= CaducaEnRonda;

            /// <summary>
            /// The rows of the spell this hook holds for its bearer, by effect uid -- a monster
            /// spell's triggered rows are armed one by one on the fighters their mask and zone
            /// named, and only those go off, on him. Null: every row of the spell, re-aimed each
            /// time, the class spells' way.
            /// </summary>
            public HashSet<int> Filas { get; set; }
        }

        /// <summary>
        /// Arms rows of a spell on this fighter, in their caster's name: added to the hook that
        /// caster already has here with that spell, or a new one. Lasts the longest of the two.
        /// </summary>
        /// <remarks>
        /// <paramref name="tope"/> is how many casts of the spell may live together on him, the
        /// spell level's <c>maxStack</c> (D1a-62): above one (or minus one, no limit) each cast
        /// arms its OWN hook, with its own end, and the oldest goes when the cap is reached --
        /// Picadura cast four times poisons four times a turn, as on the real server. Zero or one:
        /// the new cast refreshes the hook already there (what this server always did).
        /// </remarks>
        public void ArmarFilas(int hechizo, int grado, int caducaEnRonda, long lanzador, int puestoEnRonda,
                               IEnumerable<int> filas, bool critico = false, int tope = 0)
        {
            if (tope > 1 || tope < 0)
            {
                var suyos = ActiveSpells.FindAll(e => e.Filas != null && e.Hechizo == hechizo && e.Lanzador == lanzador);
                if (tope > 1)
                {
                    for (int i = 0; suyos.Count - i >= tope; i++) ActiveSpells.Remove(suyos[i]);
                }
                ActiveSpells.Add(new ActiveSpell
                {
                    Hechizo = hechizo, Grado = grado, CaducaEnRonda = caducaEnRonda, Lanzador = lanzador,
                    PuestoEnRonda = puestoEnRonda, Critico = critico, Filas = new HashSet<int>(filas),
                });
                return;
            }

            // One hook per RANK: a spell's ranks are lists of their own, and a hook reads the list of its
            // own one -- merged, the rows of the rank armed first waited for nothing (D1b-120).
            var ya = ActiveSpells.FirstOrDefault(e => e.Filas != null && e.Hechizo == hechizo && e.Lanzador == lanzador
                                                      && e.Grado == grado);
            if (ya != null)
            {
                foreach (int fila in filas) ya.Filas.Add(fila);
                ya.Grado = grado;
                if (ya.CaducaEnRonda >= 0) ya.CaducaEnRonda = caducaEnRonda < 0 ? -1 : Math.Max(ya.CaducaEnRonda, caducaEnRonda);
                ya.PuestoEnRonda = puestoEnRonda;
                return;
            }
            ActiveSpells.Add(new ActiveSpell
            {
                Hechizo = hechizo, Grado = grado, CaducaEnRonda = caducaEnRonda, Lanzador = lanzador,
                PuestoEnRonda = puestoEnRonda, Critico = critico, Filas = new HashSet<int>(filas),
            });
        }

        /// <summary>
        /// Everything a fighter put on this one goes: his rows, the states only they held, the
        /// rows he armed here. For a monster's death -- a Pépite's mark on Crunchidor, an Éclat's
        /// invulnerability on its escort did not outlive them, and here they did.
        /// </summary>
        public List<Buff> QuitarLoDe(long quien, (int UltimoEmbrujo, HashSet<ActiveSpell> Enganches)? antesDeMorir = null)
        {
            bool DeAntes(Buff e) => e.Quien == quien && !e.Pendiente
                                    && (antesDeMorir == null || e.Numero <= antesDeMorir.Value.UltimoEmbrujo);
            var quitados = _puestos.FindAll(DeAntes);
            _puestos.RemoveAll(DeAntes);
            ActiveSpells.RemoveAll(e => e.Lanzador == quien
                                        && (antesDeMorir == null || antesDeMorir.Value.Enganches.Contains(e)));
            foreach (var quitado in quitados)
            {
                if (quitado.Estado == 0 || quitado.EffectId == Astresang.World.Combat.EffectSupport.DisableState) continue;
                if (!SigueHabiendo(quitado.Estado)) _estados.Remove(quitado.Estado);
            }
            return quitados;
        }

        /// <summary>Deja apuntado que este hechizo sigue puesto, o alarga el que ya estaba.</summary>
        public void Enganchar(int hechizo, int grado, int caducaEnRonda, long lanzador = 0, int puestoEnRonda = 0,
                              bool critico = false)
        {
            var ya = _enganchesPorHechizo(hechizo);
            if (ya != null)
            {
                ya.Grado = grado;
                ya.CaducaEnRonda = caducaEnRonda;
                ya.Lanzador = lanzador;
                ya.PuestoEnRonda = puestoEnRonda;
                ya.Critico = critico;
                return;
            }
            ActiveSpells.Add(new ActiveSpell
            {
                Hechizo = hechizo, Grado = grado, CaducaEnRonda = caducaEnRonda, Lanzador = lanzador,
                PuestoEnRonda = puestoEnRonda, Critico = critico,
            });
        }

        private ActiveSpell _enganchesPorHechizo(int hechizo)
            => ActiveSpells.FirstOrDefault(e => e.Hechizo == hechizo && e.Filas == null);

        /// <summary>Quita los enganches cumplidos.</summary>
        public void BarrerEnganches(int ronda) => ActiveSpells.RemoveAll(e => !e.Vivo(ronda));

        public IReadOnlyList<Buff> Puestos => _puestos;
        /// <summary>
        /// The states that count: the ones put, less the ones a live 952 has switched off. The
        /// set itself when nothing is switched off, which is nearly always.
        /// </summary>
        public IReadOnlyCollection<int> Estados
        {
            get
            {
                if (!_puestos.Exists(e => e.EffectId == Astresang.World.Combat.EffectSupport.DisableState)) return _estados;
                var activos = new HashSet<int>(_estados);
                activos.RemoveWhere(Desactivado);
                return activos;
            }
        }

        public bool TieneEstado(int estado) => _estados.Contains(estado) && !Desactivado(estado);

        /// <summary>Whether a 952 row holds this state switched off right now.</summary>
        public bool Desactivado(int estado)
            => _puestos.Exists(e => e.EffectId == Astresang.World.Combat.EffectSupport.DisableState
                                 && e.Estado == estado && !e.Pendiente);

        public void PonerEstado(int estado) { if (estado != 0) _estados.Add(estado); }
        public void QuitarEstado(int estado) => _estados.Remove(estado);

        /// <summary>
        /// Quita un estado y los embrujos que lo representaban en el panel. Devolverlos permite
        /// que la capa de red mande un <c>jya</c> por cada uno.
        /// </summary>
        /// <summary>
        /// Le recorta rondas a todos los embrujos y devuelve cuántos se han caído del todo.
        /// </summary>
        /// <remarks>
        /// Es el efecto 1075, «Duración de los efectos: -N», que llevan 167 hechizos —el Grito
        /// Terrorífico del Ouginak con cuatro rondas, por ejemplo—.
        ///
        /// Los que NO caducan por ronda se quedan como están: un embrujo permanente no se acorta,
        /// porque no tiene nada que acortar, y restarle rondas a un cero lo dejaría caducado en la
        /// ronda pasada y se caería entero.
        ///
        /// Sólo los que se pueden desembrujar (dispellable 1), como el 132: lo que el catálogo
        /// marca indesembrujable no se toca. Y los que se caen se van del todo, con los estados
        /// que sólo ellos sostenían, y se devuelven para anunciarlos (D1a-22).
        /// </remarks>
        public List<Buff> Acortar(int rondas, int ahora)
        {
            var caidos = new List<Buff>();
            if (rondas <= 0) return caidos;

            foreach (var embrujo in _puestos)
            {
                if (embrujo.CaducaEnRonda <= 0 || embrujo.Dispellable != 1 || embrujo.Pendiente) continue;

                embrujo.CaducaEnRonda -= rondas;
                if (embrujo.CaducaEnRonda <= ahora) caidos.Add(embrujo);
            }

            foreach (var muerto in caidos) QuitarFila(muerto);
            return caidos;
        }

        public List<Buff> QuitarEstadoConEmbrujos(int estado)
        {
            _estados.Remove(estado);
            var quitados = _puestos.FindAll(e => e.Estado == estado);
            _puestos.RemoveAll(e => e.Estado == estado);
            return quitados;
        }

        /// <summary>
        /// Takes off every row that can be dispelled -- a dispellable of one, the catalogue's
        /// "dispellable" -- and the states only those rows held. For effect 132.
        /// </summary>
        public List<Buff> QuitarLosDesembrujables()
        {
            var quitados = _puestos.FindAll(e => e.Dispellable == 1 && !e.Pendiente);
            _puestos.RemoveAll(e => e.Dispellable == 1 && !e.Pendiente);
            foreach (var quitado in quitados)
            {
                if (quitado.Estado == 0 || quitado.EffectId == Astresang.World.Combat.EffectSupport.DisableState) continue;
                if (!SigueHabiendo(quitado.Estado)) _estados.Remove(quitado.Estado);
            }
            return quitados;
        }

        /// <summary>Whether an invisibility row (150) is on him: what the monsters' choice of target reads.</summary>
        public bool Invisible
            => _puestos.Exists(e => e.EffectId == Astresang.World.Combat.EffectSupport.Visibility && !e.Pendiente);

        /// <summary>
        /// Takes off the invisibility rows (150), dispellable or not: 202 "reveals the invisible
        /// entities" is not a dispel, and Giny's reading of it, Reveals(), takes every one (D1a-17).
        /// </summary>
        public List<Buff> QuitarLaInvisibilidad()
        {
            var quitados = _puestos.FindAll(e => e.EffectId == Astresang.World.Combat.EffectSupport.Visibility && !e.Pendiente);
            _puestos.RemoveAll(e => e.EffectId == Astresang.World.Combat.EffectSupport.Visibility && !e.Pendiente);
            return quitados;
        }

        /// <summary>Takes one row off, and the state only it held. False when it was not here.</summary>
        public bool QuitarFila(Buff fila)
        {
            if (!_puestos.Remove(fila)) return false;
            if (fila.Estado != 0 && fila.EffectId != Astresang.World.Combat.EffectSupport.DisableState
                && !SigueHabiendo(fila.Estado)) _estados.Remove(fila.Estado);
            return true;
        }

        /// <summary>Retira todo lo que dejó un hechizo, incluidos sus estados y sus enganches.</summary>
        /// <remarks>
        /// The hooks go with the rows: Furor's 406 on 28604 takes the hooked "1160 under TE"
        /// away with the state and the +N -- jya 36, 37 AND 38 in the capture -- and a hook
        /// left behind would fire the decay on the rows the recast has just put.
        /// </remarks>
        public List<Buff> QuitarDelHechizo(int hechizo)
            => Quitar(e => e.HechizoOrigen == hechizo, e => e.Hechizo == hechizo);

        /// <summary>
        /// "Retira los efectos del rango #1 del hechizo #2" (1406): the rows and the hooks of ONE rank
        /// of that spell, and the other ranks stay (D1b-120).
        /// </summary>
        public List<Buff> QuitarDelRango(int hechizo, int rango)
            => Quitar(e => e.HechizoOrigen == hechizo && e.NivelOrigen == rango,
                      e => e.Hechizo == hechizo && e.Grado == rango);

        private List<Buff> Quitar(Predicate<Buff> fila, Predicate<ActiveSpell> enganche)
        {
            var quitados = _puestos.FindAll(fila);
            _puestos.RemoveAll(fila);
            ActiveSpells.RemoveAll(enganche);

            foreach (var quitado in quitados)
            {
                if (quitado.Estado == 0 || quitado.EffectId == Astresang.World.Combat.EffectSupport.DisableState) continue;
                if (!SigueHabiendo(quitado.Estado))
                    _estados.Remove(quitado.Estado);
            }
            return quitados;
        }

        /// <summary>
        /// The rows the last <see cref="Poner"/> took off to make room for the new one: the
        /// refreshed row of a spell that does not stack, the oldest of one that stacks up to a
        /// cap. The real server announces each as gone -- jya and jwe 514 -- before the new
        /// row; the caller reads them right after the put.
        /// </summary>
        public List<Buff> Relevados { get; } = new List<Buff>();

        /// <summary>
        /// Añade un embrujo con el número que le toque. El número NO es de cada luchador: es
        /// correlativo del combate entero, y el que se usa luego para quitarlo con el jya. En la
        /// captura los del jugador van del 19 al 25 y los del monstruo siguen del 26 al 32, misma
        /// serie.
        /// </summary>
        /// <remarks>
        /// How many equivalent rows may live together is the spell level's <c>maxStack</c>, in
        /// <see cref="Buff.MaxStacks"/>: the new row replaces the old at zero and one, joins it
        /// without limit at minus one, and pushes the oldest out at a cap. Two rows are
        /// equivalent when they are the same catalogue entry of the same spell by the same
        /// caster -- the entry, not just the effect: Flecha Castigadora carries two 293 that
        /// only differ by their effectUid, and both stay. A replaced row is never refreshed in
        /// place: the real server never reuses a number (in "tymador-explobomba resiliente"
        /// the same bomb carries state 2484 as buff 19 and again as buff 23), it takes the old
        /// one off and puts a new one, and the ones taken off are left in
        /// <see cref="Relevados"/> for the caller to announce.
        ///
        /// <see cref="Buff.Apila"/> is the old "stack without limit" of the rows a spell puts
        /// each time something happens -- a combo rung, a hooked "-N de daños recibidos", a
        /// per-step malus -- and stays so unless the level writes a cap above one.
        /// </remarks>
        public Buff Poner(Buff embrujo, Func<int> siguienteNumero)
        {
            Relevados.Clear();

            int tope = embrujo.MaxStacks;
            if (embrujo.Apila && tope <= 1) tope = -1;

            if (tope >= 0)
            {
                int cabe = Math.Max(1, tope);
                // Étape D1b-236 : une ligne du même effet posée par un autre grade du même sort est aussi
                // équivalente (ses EffectUid diffèrent d'un grade à l'autre). Scararmure 28976 du Scarabosse
                // Doré : le grade pair (+1 %) remplace le grade impair (+51 %) comme le veut maxStack = 1 ;
                // avant, les deux s'ajoutaient et le boss restait à 100 % de résistance pour toujours.
                // Étape D1b-275e : et pour un état (950), le même état seulement. Le Penacho 12059 du Corbeau Noir
                // 5682 : son grade 2 (état 990, chaque début de tour) relevait les lignes 988 et 56 du grade 1
                // (Invulnérable 10 tours) ; les lignes parties, leurs états restaient sans rien pour les faire
                // tomber : invulnérable tout le combat.
                var equivalentes = _puestos.FindAll(e => e.EffectId == embrujo.EffectId
                                                      && (e.EffectUid == embrujo.EffectUid
                                                          || (e.NivelOrigen != embrujo.NivelOrigen && e.NivelOrigen != 0
                                                              && embrujo.NivelOrigen != 0 && e.Caracteristica == embrujo.Caracteristica
                                                              && e.Estado == embrujo.Estado))
                                                      && e.HechizoOrigen == embrujo.HechizoOrigen
                                                      && e.HechizoAfectado == embrujo.HechizoAfectado
                                                      && e.Quien == embrujo.Quien
                                                      && e.Pendiente == embrujo.Pendiente);
                while (equivalentes.Count >= cabe)
                {
                    var relevado = equivalentes[0];
                    equivalentes.RemoveAt(0);
                    _puestos.Remove(relevado);
                    Relevados.Add(relevado);
                }
            }

            embrujo.Numero = siguienteNumero();
            _puestos.Add(embrujo);
            return embrujo;
        }

        /// <summary>Whether a 1044 keeps this spell off the bearer. Spell zero is a weapon, never barred.</summary>
        public bool InmuneAlHechizo(int hechizo, int ronda)
        {
            if (hechizo == 0) return false;
            foreach (var e in _puestos)
            {
                if (e.EffectId == Astresang.World.Combat.EffectSupport.SpellImmunity
                    && e.Cuanto == hechizo && e.Vivo(ronda)) return true;
            }
            return false;
        }

        /// <summary>
        /// How the bearer's dice fall: below zero on their lowest face (781), above on their
        /// highest (782), zero as they like. With both on him, the lowest, as Giny has it.
        /// </summary>
        public int AzarAmanado(int ronda)
        {
            int hacia = 0;
            foreach (var e in _puestos)
            {
                if (!e.Vivo(ronda)) continue;
                if (e.EffectId == Astresang.World.Combat.EffectSupport.MinimizeRolls) return -1;
                if (e.EffectId == Astresang.World.Combat.EffectSupport.MaximizeRolls) hacia = 1;
            }
            return hacia;
        }

        /// <summary>Lo que suman los embrujos a una característica.</summary>
        public int De(int caracteristica, int ronda)
        {
            long total = 0;
            foreach (var e in _puestos)
            {
                if (e.Caracteristica == caracteristica && e.Vivo(ronda)) total += e.Cuanto;
            }
            return (int)Math.Clamp(total, int.MinValue, int.MaxValue);
        }

        /// <summary>
        /// Lo que MULTIPLICAN los embrujos de un número de efecto, en tanto por ciento.
        ///
        /// Hay una familia que no suma sino que multiplica: el 1163 es "daños sufridos x#1%" y el
        /// 1159 "curas recibidas x#1%". No tienen característica en el catálogo —el cliente los
        /// resuelve por su número—, así que no valen los mismos caminos que el resto.
        ///
        /// Devuelve cien cuando no hay ninguno, o sea "por uno". Varios se encadenan: dos del
        /// ciento diez dan un ciento veintiuno.
        /// </summary>
        /// <summary>
        /// The flat "-N de daños recibidos" (105, 265) the bearer holds against a blow of the
        /// given kinds: the rows put with no trigger at all, and the rows whose trigger names
        /// one of the kinds. Those letters are not triggers that fire but CONDITIONS on the
        /// blow -- "DR" ranged, "DM"/"DCAC" melee, "D" any, "DTB"/"DTE" the poisons of a turn
        /// -- and Remisión's on a bomb is "DR": a bomb shot from afar takes 20 less at grade 3,
        /// one hit from next door takes it all.
        /// </summary>
        public int ReduccionDeDanoRecibido(int ronda, IReadOnlyCollection<string> clasesDelGolpe)
        {
            int total = 0;
            foreach (var e in _puestos)
            {
                if (e.EffectId != DanoRecibidoMenos && e.EffectId != DanoRecibidoMenosFijo) continue;
                if (!e.Vivo(ronda) || e.Cuanto <= 0) continue;
                bool aplica = string.IsNullOrEmpty(e.Disparador) || e.Disparador == "I";
                if (!aplica)
                {
                    foreach (var d in e.Disparador.Split('|'))
                    {
                        if (clasesDelGolpe.Contains(d.Trim())) { aplica = true; break; }
                    }
                }
                if (aplica) total += e.Cuanto;
            }
            return total;
        }

        /// <summary>
        /// Who takes this bearer's blows instead of him: the caster of his newest live 765
        /// ("Intercepta los daños", the Sacrifice), himself excepted; 0 when nobody does.
        /// Splitch and the Mérulor's Vidange gardien put it on their allies, Nelween's Exhalation
        /// Toxique has the players take what the monsters around them get. D1a-22.
        /// </summary>
        public long Interceptor(int ronda, long portador)
        {
            for (int i = _puestos.Count - 1; i >= 0; i--)
            {
                var e = _puestos[i];
                if (e.EffectId != InterceptaLosDanos || !e.Vivo(ronda)) continue;
                if (e.Quien != 0 && e.Quien != portador) return e.Quien;
            }
            return 0;
        }

        /// <summary>
        /// What the bearer's rows return of a blow of these kinds: 107 and 220, "#1 de daños
        /// devueltos", at once or under the kind of blow they name -- Maître Corbac's under D,
        /// Torkélonia's under DBE. D1a-22.
        /// </summary>
        public int DanoDevuelto(int ronda, IReadOnlyCollection<string> clasesDelGolpe)
        {
            int total = 0;
            foreach (var e in _puestos)
            {
                if (e.EffectId != DanoDevueltoFila && e.EffectId != DanoDevueltoCaracteristica) continue;
                if (!e.Vivo(ronda) || e.Cuanto <= 0) continue;
                bool aplica = string.IsNullOrEmpty(e.Disparador) || e.Disparador == "I";
                if (!aplica)
                {
                    foreach (var d in e.Disparador.Split('|'))
                    {
                        if (clasesDelGolpe.Contains(d.Trim())) { aplica = true; break; }
                    }
                }
                if (aplica) total += e.Cuanto;
            }
            return total;
        }

        /// <summary>107 and 220, "#1 de daños devueltos", on characteristics 31 and 50.</summary>
        public const int DanoDevueltoFila = 107;
        public const int DanoDevueltoCaracteristica = 220;

        /// <summary>765, "Intercepta los daños".</summary>
        public const int InterceptaLosDanos = 765;

        /// <summary>The two "-N de daños recibidos" of the catalogue.</summary>
        public const int DanoRecibidoMenos = 265;
        public const int DanoRecibidoMenosFijo = 105;

        /// <summary>"Daños sufridos x#1%", the multiplier of Represalias, Tiro Penetrante and Salto.</summary>
        public const int DanoSufridoPorCiento = 1163;

        /// <param name="clasesDelGolpe">
        /// The kinds of the blow being read, for the rows registered under a damage kind
        /// (Salto's "1163 under D"): a row with a kind counts only for a blow of that kind.
        /// Without the list every live row counts.
        /// </param>
        public int Multiplicador(int efecto, int ronda, IReadOnlyCollection<string> clasesDelGolpe = null)
        {
            double total = 1.0;
            bool alguno = false;
            foreach (var e in _puestos)
            {
                if (e.EffectId != efecto || !e.Vivo(ronda)) continue;
                if (e.Cuanto == 0) continue;
                if (clasesDelGolpe != null && !string.IsNullOrEmpty(e.Disparador) && e.Disparador != "I")
                {
                    bool aplica = false;
                    foreach (var d in e.Disparador.Split('|'))
                    {
                        if (clasesDelGolpe.Contains(d.Trim())) { aplica = true; break; }
                    }
                    if (!aplica) continue;
                }
                total *= e.Cuanto / 100.0;
                alguno = true;
            }
            return alguno ? (int)Math.Round(total * 100) : 100;
        }

        /// <summary>Lo que suman los embrujos a un hechizo concreto: daño base o alcance.</summary>
        public int DelHechizo(int hechizo, SpellAspect que, int ronda)
        {
            int total = 0;
            foreach (var e in _puestos)
            {
                if (e.Sobre == que && e.HechizoAfectado == hechizo && e.Vivo(ronda)) total += e.Cuanto;
            }
            return total;
        }

        /// <summary>
        /// What the live rows of this effect add to this spell: the spell modifiers read by their effect's
        /// number (283, 296, 2935, 297, 299, 314). D1b-120.
        /// </summary>
        public int DelEfecto(int efecto, int hechizo, int ronda)
        {
            int total = 0;
            foreach (var e in _puestos)
                if (e.EffectId == efecto && e.HechizoAfectado == hechizo && e.Vivo(ronda)) total += e.Cuanto;
            return total;
        }

        /// <summary>What the newest live row of a "fijado en #3" modifier sets (2905, 2906), or null. D1b-120.</summary>
        public int? FijadoPor(int efecto, int hechizo, int ronda)
        {
            for (int i = _puestos.Count - 1; i >= 0; i--)
            {
                var e = _puestos[i];
                if (e.EffectId == efecto && e.HechizoAfectado == hechizo && e.Vivo(ronda)) return e.Cuanto;
            }
            return null;
        }

        /// <summary>
        /// The newest live row of this effect that reads a blow of one of these kinds: the dodge (9), the
        /// chance (79) and the conversion into heals (1164). D1b-120.
        /// </summary>
        public Buff LaQueLeeElGolpe(int efecto, int ronda, IReadOnlyCollection<string> clasesDelGolpe, int? caraMinima = null)
        {
            for (int i = _puestos.Count - 1; i >= 0; i--)
            {
                var e = _puestos[i];
                if (e.EffectId != efecto || !e.Vivo(ronda) || (caraMinima.HasValue && e.Cara < caraMinima.Value)) continue;
                if (string.IsNullOrEmpty(e.Disparador) || e.Disparador == "I") return e;
                foreach (var d in e.Disparador.Split('|'))
                    if (clasesDelGolpe.Contains(d.Trim())) return e;
            }
            return null;
        }

        /// <summary>La última apariencia temporal que siga activa, o cero.</summary>
        public int AparienciaEn(int ronda)
        {
            for (int i = _puestos.Count - 1; i >= 0; i--)
            {
                var e = _puestos[i];
                if (e.Apariencia != 0 && e.Vivo(ronda)) return e.Apariencia;
            }
            return 0;
        }

        /// <summary>Se lleva los que ya han caducado y devuelve cuáles eran.</summary>
        /// <param name="leTocaCaer">
        /// Which of the expired rows fall NOW. Without it, all of them. The turn start passes
        /// the rule the captures show: a row falls at the start of its caster's turn, not at
        /// the first turn of its round. Measured over the class captures on the rounds a
        /// monster opens -- the only ones that tell the two apart -- thirteen rows put by the
        /// player fall at his own turn and one at the monster's; and fifty-seven rows put by a
        /// summon fall at the summon's own turn.
        /// </param>
        public List<Buff> Barrer(int ronda, Func<Buff, bool> leTocaCaer = null)
        {
            // Se barre lo que ha CADUCADO, no lo que «no esta vivo».
            //
            // No es lo mismo desde que existen los embrujos retardados: uno que todavia no ha
            // empezado tampoco esta vivo, y con la condicion de antes lo barria la primera vez que
            // pasaba la escoba, o sea el turno siguiente a lanzarlo.
            //
            // Eso es justo lo que se veia con la Flecha Castigadora: sus dos bonos aparecian con
            // su cuenta atras -el 3 y el 2- y al turno siguiente desaparecian dejando la cadena
            // vacia, sin llegar a aplicarse nunca. Nacian y se los llevaba la escoba antes de que
            // les tocara empezar.
            bool cae(Buff e) => Caducado(e, ronda) && (leTocaCaer == null || leTocaCaer(e));
            var caidos = _puestos.FindAll(cae);
            _puestos.RemoveAll(cae);

            // The hooks go by the same rule as the rows: Sentencia's state and its turn-end blow
            // fall together, at the caster's turn.
            ActiveSpells.RemoveAll(e => e.CaducaEnRonda >= 0 && ronda >= e.CaducaEnRonda
                                     && (leTocaCaer == null || leTocaCaer(new Buff { Quien = e.Lanzador })));

            // Un estado temporal no puede sobrevivir al embrujo que lo puso. Se conserva si
            // todavía queda otro embrujo vivo que represente el mismo estado.
            // A 952 falling puts nothing back and takes nothing away: the state it switched off
            // simply counts again.
            foreach (var caido in caidos)
            {
                if (caido.Estado == 0 || caido.EffectId == Astresang.World.Combat.EffectSupport.DisableState) continue;
                if (!SigueHabiendo(caido.Estado)) _estados.Remove(caido.Estado);
            }
            return caidos;
        }

        /// <summary>Whether a row still puts this state -- a 952 switching it off does not count.</summary>
        private bool SigueHabiendo(int estado)
        {
            return _puestos.Any(e => e.Estado == estado
                                  && e.EffectId != Astresang.World.Combat.EffectSupport.DisableState);
        }

        /// <summary>
        /// Removes and returns delayed one-shot heals whose start round has arrived. They must be
        /// taken before the regular expiry sweep because a zero-duration effect expires one round
        /// after it starts.
        /// </summary>
        public List<Buff> TakeDueHealing(int round)
        {
            var due = _puestos.FindAll(e => e.PendingHealPoints > 0 && round >= e.EmpiezaEnRonda);
            _puestos.RemoveAll(e => e.PendingHealPoints > 0 && round >= e.EmpiezaEnRonda);
            return due;
        }

        /// <summary>
        /// Removes and returns the pending rows whose round has come, in the order they were
        /// put. Like the delayed heals, before the expiry sweep: a pending row's expiry is its
        /// activation round, and the sweep would take it as merely expired.
        /// </summary>
        public List<Buff> TakeDuePending(int round, Func<Buff, bool> leToca = null)
        {
            bool Vence(Buff e) => e.Pendiente && round >= e.EmpiezaEnRonda && (leToca == null || leToca(e));
            var due = _puestos.FindAll(Vence);
            _puestos.RemoveAll(Vence);
            return due;
        }

        /// <summary>Si a un embrujo se le ha pasado la hora. Uno que aun no ha empezado, NO.</summary>
        /// <remarks>A pending row never expires on its own: it goes when it goes off.</remarks>
        private static bool Caducado(Buff embrujo, int ronda)
            => !embrujo.Pendiente && embrujo.CaducaEnRonda >= 0 && ronda >= embrujo.CaducaEnRonda;

        public void Vaciar()
        {
            _puestos.Clear();
            _estados.Clear();
            Actitudes.Clear();
            _gradosDeActitud.Clear();
            _rondasDeActitud.Clear();
        }
    }
}
