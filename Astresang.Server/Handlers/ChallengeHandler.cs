using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Protocol;
using Astresang.World.Fights;
using static Astresang.Protocol.NetworkMessage;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Los retos del combate, fase de preparación: ofrecerlos y dejar que el jugador elija.
    ///
    /// ─── El guión, medido sobre 305 capturas ────────────────────────────────────────────────
    ///
    /// Con la línea de tiempo de los DOS sentidos junta, que es lo que costó: las capturas se
    /// leen por conexión, y sin volver a mezclar los dos lados por hora no se ve quién contesta
    /// a quién y todo parece llegar suelto.
    ///
    ///   kxa   S→C  cuántos hay que elegir. Llega DOS VECES, con el mismo número: una al entrar
    ///              en la preparación y otra detrás de las casillas
    ///   kwo   C→S  ajuste del panel          →  kwn  S→C  con el mismo valor
    ///   kwr   C→S  abrir el selector (vacío) →  kwx  S→C  LA LISTA, siempre dos candidatos
    ///   kwv   C→S  marcar uno
    ///   kwi   C→S  pasar el ratón. Sin respuesta
    ///   kwj   C→S  validar                   →  kww  S→C  el reto queda FIJADO
    ///   kaq   C→S  listo                     →  kah, y ahí van los kww que falten
    ///   kai   S→C  se acabó la colocación
    ///   kwu   S→C  la lista definitiva, pegada al jyy
    ///
    /// ─── Dos trampas que costaron entender la traza ─────────────────────────────────────────
    ///
    /// La primera: el PRIMER <c>kwv</c> no es un clic. Llega solo, entre dos y treinta
    /// milisegundos detrás de la lista, y siempre con el id del primer candidato: es el cliente
    /// marcando uno por su cuenta. Nueve de nueve veces. Si se tomara por una elección del
    /// jugador, el reto quedaría fijado sin que nadie lo hubiera tocado.
    ///
    /// La segunda: los dos candidatos son ALTERNATIVAS, no una pareja compatible. En las capturas
    /// se ofrecieron juntos dos retos que la propia tabla del cliente marca como incompatibles.
    /// La incompatibilidad manda entre los ya FIJADOS, no entre los que están sobre la mesa.
    ///
    /// ─── Lo que aquí no está ────────────────────────────────────────────────────────────────
    ///
    /// Comprobar durante el combate si el reto se cumple, y aplicar el porcentaje al ganar. Esto
    /// es sólo la preparación: los retos se eligen, se fijan y viajan, pero todavía no vigilan
    /// nada. El mensaje del resultado es el <c>kwl</c> y está medido —{ f1: cuál, f2: cumplido },
    /// y sin el f2 está fallado—, pero nadie lo emite aún.
    /// </summary>
    public static class ChallengeHandler
    {
        /// <summary>Cuántos se eligen: uno fuera de una mazmorra y dos dentro (cahier 6.5, ajustable).</summary>
        internal static int HowMany(FightInstance fight)
            => (int)ReglagesServeur.Entier(DungeonManager.OfRoom(fight.RoleplayMapId) != null
                ? ReglagesDefis.EnDonjon
                : ReglagesDefis.HorsDonjon);

        private static int Aliados(FightInstance fight)
        {
            int total = 0;
            foreach (var uno in fight.Azul) if (!uno.EsInvocado) total++;
            return total;
        }

        private static int Enemigos(FightInstance fight)
        {
            int total = 0;
            foreach (var uno in fight.Rojo) if (!uno.EsInvocado) total++;
            return total;
        }

        private static IReadOnlyList<Challenges.Challenge> Pareja(FightInstance fight, IReadOnlyCollection<int> fijados)
            => Challenges.Pair(GroupLevel(fight), Aliados(fight), Enemigos(fight), fijados, fight.Dado.Derivado());

        /// <summary>Elige el jefe del grupo: quien abrió el combate (cahier 6.5).</summary>
        private static bool EsElJefe(FightInstance fight)
            => fight.ChallengerLeaderId == 0 || fight.ChallengerLeaderId == GameState.CharacterId;

        private static byte[] Ldd(int id)
        {
            var bonus = Challenges.BonusOf(id);
            return Network.FightProtocol.BuildChallenge(id, bonus.Xp, bonus.Butin);
        }

        /// <summary>
        /// El nivel del grupo, que es lo que decide si un reto se puede ofrecer: la suma de los
        /// niveles de los monstruos. Con eso se explica por qué contra un poutch no sale ninguno,
        /// que es lo que pasa en las cuatro capturas de poutch: ni un kxa, ni un kwx.
        /// </summary>
        private static int GroupLevel(FightInstance fight)
        {
            int total = 0;
            foreach (var bicho in fight.Rojo) total += bicho.Level;
            return total;
        }

        /// <summary>¿Hay retos que ofrecer en este combate?</summary>
        public static bool Any(FightInstance fight)
            => HowMany(fight) > 0 && Pareja(fight, NoneFixed).Count > 0;

        private static readonly int[] NoneFixed = Array.Empty<int>();

        /// <summary>
        /// Cuántos hay que elegir (kxa). El servidor real lo manda DOS veces con el mismo número,
        /// así que esto se llama dos veces desde la preparación.
        /// </summary>
        public static async Task SendCountAsync(NetworkStream stream, FightInstance fight,
                                                bool primeraVez = false)
        {
            fight.ChallengesToPick = HowMany(fight);
            if (!Any(fight)) return;

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kxa,
                Network.FightProtocol.BuildChallengeCount(fight.ChallengesToPick)));

            // Y pegado al PRIMER kxa, un kwk vacío. Sale seis veces en las capturas, siempre sin
            // carga y siempre en este mismo hueco, entre el primer kxa y el primer jxg. No se
            // sabe qué dice —va vacío, no hay nada que leer—, pero es lo único que el servidor
            // real manda ahí y que aquí faltaba.
            if (primeraVez) await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kwk));
        }

        /// <summary>
        /// Mandar la pareja de candidatos (kwx).
        ///
        /// La pareja se SORTEA UNA VEZ y se guarda. Antes se volvía a sortear en cada llamada, así
        /// que si el jugador abría el selector con dos retos ya en pantalla, se los cambiaba por
        /// otros dos delante de sus narices. El servidor real conserva el que no se ha elegido.
        /// </summary>
        public static async Task OpenAsync(NetworkStream stream, FightInstance fight)
        {
            if (!fight.ChallengesPending || !EsElJefe(fight)) return;

            // Si ya hay una pareja sobre la mesa, se vuelve a mandar la misma.
            var lista = new List<byte[]>();
            var nombres = new List<Challenges.Challenge>();
            int segundos = (int)ReglagesServeur.Entier(ReglagesDefis.DureeChoix);

            if (fight.ChallengesOffered.Count > 0)
            {
                foreach (int id in fight.ChallengesOffered)
                {
                    var reto = Challenges.Get(id);
                    if (reto == null) continue;
                    nombres.Add(reto);
                    lista.Add(Ldd(reto.Id));
                }
            }
            else
            {
                var pareja = Pareja(fight, FixedIds(fight));
                if (pareja.Count == 0) return;

                fight.ChallengeMarked = 0;
                foreach (var reto in pareja)
                {
                    fight.ChallengesOffered.Add(reto.Id);
                    nombres.Add(reto);
                    lista.Add(Ldd(reto.Id));
                }

                // Una pareja nueva, un plazo nuevo. Volver a mandar la misma no lo reinicia.
                fight.ChallengeProposal++;
                FightHandler.StartChallengeCountdown(stream, fight, fight.ChallengeProposal, segundos);
            }

            if (lista.Count == 0) return;

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kwx,
                Network.FightProtocol.BuildChallengeList(lista, segundos)));

            Console.WriteLine($"[Défis] Proposés : {Names(nombres)} dans le combat #{fight.FightId}.");
        }

        /// <summary>
        /// Se acabó el plazo de una pareja: va lo que el jugador tenga marcado y, si no, una de las
        /// dos a suertes. Si en este combate se eligen dos, sale la siguiente pareja con su plazo.
        /// </summary>
        internal static async Task ProposalExpiredAsync(NetworkStream stream, FightInstance fight, int propuesta)
        {
            if (propuesta != fight.ChallengeProposal || !fight.ChallengesPending) return;

            int elegido = LoQueVaAlVencer(fight, fight.Dado.Derivado());
            if (elegido == 0) return;

            Console.WriteLine($"[Défis] Fin du délai de choix : on garde « {Challenges.Get(elegido)?.NomJournal ?? elegido.ToString()} ».");
            await FixAsync(stream, fight, elegido);
            if (fight.ChallengesPending) await OpenAsync(stream, fight);
        }

        /// <summary>Cuál se queda al vencer el plazo; cero si no hay nada sobre la mesa.</summary>
        internal static int LoQueVaAlVencer(FightInstance fight, Random dado)
        {
            if (fight.ChallengeMarked != 0) return fight.ChallengeMarked;
            return fight.ChallengesOffered.Count == 0
                ? 0
                : fight.ChallengesOffered[dado.Next(fight.ChallengesOffered.Count)];
        }

        /// <summary>
        /// El jugador marca un candidato (kwv). No se contesta nada: en las capturas el servidor
        /// se queda callado. Sólo se apunta cuál, para saber qué fijar cuando valide.
        /// </summary>
        public static void Mark(FightInstance fight, byte[] payload)
        {
            byte[]? kwv = ConnectionProtocol.ReadPayload(payload, Op.Kwv);
            if (kwv == null || !EsElJefe(fight)) return;

            int id = (int)VarField(kwv, 1);
            if (id != 0 && fight.ChallengesOffered.Contains(id)) fight.ChallengeMarked = id;
        }

        /// <summary>
        /// El jugador valida (kwj): el reto queda fijado y se le contesta con el kww. Si todavía
        /// quedan retos por elegir, detrás va otra lista con la pareja siguiente, que es
        /// exactamente lo que hace el servidor real en la mazmorra.
        /// </summary>
        public static async Task ValidateAsync(NetworkStream stream, FightInstance fight, byte[] payload)
        {
            byte[]? kwj = ConnectionProtocol.ReadPayload(payload, Op.Kwj);
            if (kwj == null || !EsElJefe(fight)) return;

            int id = (int)VarField(kwj, 1);
            if (id == 0) id = fight.ChallengeMarked;
            if (id == 0 || !fight.ChallengesOffered.Contains(id)) return;

            await FixAsync(stream, fight, id);

            if (fight.ChallengesPending) await OpenAsync(stream, fight);
        }

        /// <summary>
        /// El ajuste del panel (kwo): se devuelve tal cual en un kwn, y DETRÁS va la lista.
        ///
        /// El orden importa y está medido: en las doce veces que el servidor real manda la lista
        /// de candidatos, las doce van DESPUÉS del kwo del cliente —incluidas las dos que llegan
        /// sin que nadie las pida, en la captura de entrada automática—. El emulador la mandaba
        /// al final de la preparación, antes de que el cliente hubiera dicho nada de su panel.
        /// </summary>
        public static async Task SettingsAsync(NetworkStream stream, FightInstance? fight, byte[] payload)
        {
            byte[]? kwo = ConnectionProtocol.ReadPayload(payload, Op.Kwo);
            if (kwo == null) return;

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kwn,
                Network.FightProtocol.BuildChallengeSettings(VarField(kwo, 1))));

            if (fight != null) await OpenAsync(stream, fight);
        }

        /// <summary>
        /// El jugador ha pulsado listo y quedan retos sin elegir: el servidor los rellena él
        /// solo. Está medido en la anomalía, donde el jugador eligió uno de los dos y el servidor
        /// mandó el que faltaba sin haberlo ofrecido nunca.
        ///
        /// Va ANTES del kai, que es el corte entre la colocación y el combate.
        /// </summary>
        public static async Task FillAsync(NetworkStream stream, FightInstance fight)
        {
            // Lo que estuviera marcado sin validar cuenta: el jugador lo eligió, sólo que no llegó
            // a pulsar el botón antes de declararse listo.
            if (fight.ChallengeMarked != 0 && fight.ChallengesPending)
            {
                await FixAsync(stream, fight, fight.ChallengeMarked);
            }

            // Y lo que hay sobre la mesa antes que otra pareja: lo ofrecido es lo que el jugador ha visto.
            while (fight.ChallengesPending)
            {
                int elegido = LoQueVaAlVencer(fight, fight.Dado.Derivado());
                if (elegido == 0)
                {
                    var pareja = Pareja(fight, FixedIds(fight));
                    if (pareja.Count == 0) break;
                    elegido = pareja[0].Id;
                }
                await FixAsync(stream, fight, elegido);
            }

            if (ReglagesServeur.Booleen(ReglagesDefis.Imposes)) await ImposeAsync(stream, fight);
        }

        /// <summary>
        /// Y detrás, los que PONE el contenido, que son otra cosa.
        ///
        /// En una mazmorra o una anomalía no salen sólo los dos retos normales: van además de uno
        /// a tres retos propios de ese sitio, los que llevan logro detrás. No se proponen ni se
        /// eligen —el jugador no los ve en el selector— y llegan con el extra a CERO.
        ///
        /// Está medido en la anomalía: detrás de los dos normales llegaron tres kww más, 772,
        /// 773 y 774, que no se habían ofrecido nunca, los tres sin porcentaje, y los tres
        /// exigiendo el monstruo 5781, que era el de esa anomalía.
        ///
        /// Como llevan logro, se hacen una vez: al personaje que ya los tenga cumplidos no se le
        /// vuelven a poner. Hoy esa lista está siempre vacía porque todavía nadie comprueba si un
        /// reto se cumple, así que a efectos prácticos salen siempre; el día que se implante la
        /// comprobación, esto ya está en su sitio.
        /// </summary>
        private static async Task ImposeAsync(NetworkStream stream, FightInstance fight)
        {
            long mapaDeLaSesion = SessionContext.State.MapId;
            long mapa = MapaDeRol(fight, mapaDeLaSesion);
            // D1b-273 : un lieu de boss hors donjon (Grozilla et Grasmera dans le Cratère Minus de
            // Vulkania) compte comme la salle du boss : ses défis « Gm=d » s'imposent.
            var lieuDeBoss = SallesDeBossHorsDonjon.LieuDe(mapa, BichosDe(fight));
            bool fueraDeMazmorra = mapa != 0 && !DungeonManager.IsRoom(mapa) && lieuDeBoss == null;
            if (lieuDeBoss != null && !fight.RetosImpuestos)
                Console.WriteLine($"[Défis] La carte {mapa} compte comme salle de boss ({lieuDeBoss}).");
            if (lieuDeBoss == null && !EnLaSalaDelJefe(fight, mapaDeLaSesion)
                && !(fueraDeMazmorra && ReglagesServeur.Booleen(ReglagesDefis.ImposesHorsDonjon))) return;

            // Una vez por combate: a varios, el arranque pasa por cada uno (étape D1b-07).
            if (fight.RetosImpuestos) return;
            fight.RetosImpuestos = true;

            var puestos = LosQueSeImponen(fight, DatabaseManager.LoadChallengesDone, fueraDeMazmorra);
            if (puestos.Count == 0) return;

            foreach (var reto in puestos)
            {
                fight.ChallengesFixed.Add((reto.Id, 0, 0));
                await FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Kww,
                    Network.FightProtocol.BuildChallengeChosen(
                        Network.FightProtocol.BuildChallenge(reto.Id, 0, 0))));
            }

            Console.WriteLine($"[Défis] Le lieu impose {puestos.Count} défi(s) de plus dans le " +
                              $"combat #{fight.FightId}.");
        }

        /// <summary>
        /// ¿Es la sala del jefe? La del MAPA DE ROL donde empezó el combate: en cuanto se entra en
        /// combate la sesión pasa al mapa táctico (152834048 -> 152834052 en la cripta de Chadalid),
        /// que no es sala de ninguna mazmorra, y por eso «Solo» no se imponía nunca (recette D1b-28,
        /// D1b-96). La de la sesión sólo si el combate no sabe de dónde viene.
        /// </summary>
        internal static bool EnLaSalaDelJefe(FightInstance fight, long mapaDeLaSesion)
            => DungeonHandler.IsBossRoom(MapaDeRol(fight, mapaDeLaSesion));

        private static long MapaDeRol(FightInstance fight, long mapaDeLaSesion)
            => fight.RoleplayMapId != 0 ? fight.RoleplayMapId : mapaDeLaSesion;

        private static List<int> BichosDe(FightInstance fight)
        {
            var bichos = new List<int>();
            foreach (var uno in fight.Rojo)
                if (uno != null && uno.IsMonster && uno.MonsterId != 0) bichos.Add(uno.MonsterId);
            return bichos;
        }

        /// <summary>
        /// Los personajes que pelean, que es lo que cuentan Solo, Dúo, Trío… (<c>GN&lt;k,0</c>):
        /// sin invocaciones, sin ilusiones y sin monstruos del bando azul (D1b-53).
        /// </summary>
        internal static int Personajes(FightInstance fight)
        {
            int total = 0;
            foreach (var uno in fight.Azul)
                if (uno != null && !uno.IsMonster && !uno.EsInvocado && !uno.EsIlusion) total++;
            return total;
        }

        /// <summary>
        /// Los retos del lugar para ESTE grupo (D1b-53, D1b-169): los de sus monstruos, sin los
        /// que piden menos personajes de los que hay (Solo a dos no se pone, D1a-63) y sin los que
        /// ya han hecho TODOS los personajes. Basta con que uno no lo tenga para que salga: el logro
        /// es de cada uno, y antes sólo se miraba al que pasaba primero por el arranque.
        /// </summary>
        internal static IReadOnlyList<Challenges.Challenge> LosQueSeImponen(FightInstance fight,
            Func<long, HashSet<int>> hechosDe, bool fueraDeMazmorra = false)
        {
            var bichos = new List<int>();
            foreach (var uno in fight.Rojo)
            {
                if (uno != null && uno.IsMonster && uno.MonsterId != 0) bichos.Add(uno.MonsterId);
            }
            if (bichos.Count == 0) return Array.Empty<Challenges.Challenge>();

            HashSet<int>? deTodos = null;
            foreach (var uno in fight.Azul)
            {
                if (uno == null || uno.IsMonster || uno.EsInvocado || uno.EsIlusion) continue;
                var suyos = hechosDe(uno.Id) ?? new HashSet<int>();
                if (deTodos == null) deTodos = new HashSet<int>(suyos);
                else deTodos.IntersectWith(suyos);
            }
            var hechos = deTodos ?? new HashSet<int>();
            int personajes = Personajes(fight);
            return fueraDeMazmorra
                ? Challenges.ImposedOutsideDungeon(bichos, hechos, personajes, hechizo => AliadosConHechizo(fight, hechizo))
                : Challenges.Imposed(bichos, hechos, personajes);
        }

        private static int AliadosConHechizo(FightInstance fight, int hechizo)
        {
            int total = 0;
            int clave = SpellTable.CleDeSortAppris(hechizo);
            foreach (var uno in fight.Azul)
            {
                if (uno == null || uno.IsMonster || uno.EsInvocado || uno.EsIlusion) continue;
                var sesion = SessionContext.Actual;
                if (sesion?.CharacterId != uno.Id) sesion = SessionRegistry.FindByCharacter(uno.Id);
                if (sesion?.State.ChosenSpells.ContainsKey(clave) == true) total++;
            }
            return total;
        }

        /// <summary>La lista definitiva (kwu). Va entre el kai y el jyy.</summary>
        public static async Task SendFinalListAsync(NetworkStream stream, FightInstance fight)
        {
            if (fight.ChallengesFixed.Count == 0) return;

            var lista = new List<byte[]>();
            foreach (var (id, xp, butin) in fight.ChallengesFixed)
            {
                lista.Add(Network.FightProtocol.BuildChallenge(id, xp, butin));
            }

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kwu,
                Network.FightProtocol.BuildChallengeFinalList(lista)));

            Console.WriteLine($"[Défis] Le combat #{fight.FightId} se joue avec " +
                              $"{Fixed(fight)}.");
        }

        // ─── Piezas ─────────────────────────────────────────────────────────────

        private static async Task FixAsync(NetworkStream stream, FightInstance fight, int id)
        {
            var reto = Challenges.Get(id);
            if (reto == null) return;

            var bonus = Challenges.BonusOf(id);
            fight.ChallengesFixed.Add((id, bonus.Xp, bonus.Butin));
            fight.ChallengesOffered.Clear();
            fight.ChallengeMarked = 0;

            // A todos los del combate (étape D1b-07): el reto lo elige el jefe, pero lo juegan todos.
            await FightHandler.RetosATodosAsync(fight, ConnectionProtocol.Push(Op.Kww,
                Network.FightProtocol.BuildChallengeChosen(Ldd(id))));

            // El panel del cliente sólo enseña la experiencia: lo que da de botín, por el chat, a
            // cada uno en su idioma.
            await FightHandler.RetosACadaUnoAsync(fight, sesion => ConnectionProtocol.Push(Op.Lqn,
                ConnectionProtocol.BuildNotice(TextesTaux.Get(sesion.State.Language, "defi.choisi",
                                                              bonus.Xp, bonus.Butin))));
            Console.WriteLine($"[Défis] Fixé « {reto.NomJournal} » (+{bonus.Xp} % d'expérience, +{bonus.Butin} % de butin) " +
                              $"dans le combat #{fight.FightId}.");
        }

        private static int[] FixedIds(FightInstance fight)
        {
            var ids = new int[fight.ChallengesFixed.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = fight.ChallengesFixed[i].Id;
            return ids;
        }

        private static string Names(IReadOnlyList<Challenges.Challenge> retos)
        {
            var trozos = new List<string>();
            foreach (var reto in retos)
            {
                var bonus = Challenges.BonusOf(reto.Id);
                trozos.Add($"« {reto.NomJournal} » (+{bonus.Xp} %/+{bonus.Butin} %)");
            }
            return string.Join(" ou ", trozos);
        }

        private static string Fixed(FightInstance fight)
        {
            var trozos = new List<string>();
            foreach (var (id, xp, butin) in fight.ChallengesFixed)
            {
                trozos.Add($"« {Challenges.Get(id)?.NomJournal ?? id.ToString()} » (+{xp} %/+{butin} %)");
            }
            return string.Join(" et ", trozos);
        }

        private static long VarField(byte[] payload, int number)
        {
            foreach (var field in ProtoMessage.Parse(payload).Fields)
            {
                if (field.FieldNumber == number && field.WireType == 0) return field.VarIntValue;
            }
            return 0;
        }
    }

    /// <summary>
    /// Les lieux de boss hors donjon (étape D1b-273) : des cartes où un combat contre certains
    /// monstres compte comme la salle du boss, pour que leurs défis « Gm=d » s'imposent.
    ///
    /// Mesuré dans le client 3.6.10.11 : les huit Grozilla et Grasmera (3142, 3143, 3293-3298,
    /// race 96 « Monstres de Vulkania ») n'existent que dans la sous-zone 771 « Cratère Minus »
    /// (monsters.subareas), qui n'est la carte d'aucun des 187 donjons (dungeons.mapIds) ; leurs
    /// 20 défis (272-287, 1100-1103) demandent pourtant « Gm=d ». Le fichier réglable
    /// <c>content/evenements/salles-de-boss.json</c> dit où : sous-zones et/ou cartes, et les
    /// monstres qui doivent être dans le combat (vide = n'importe lesquels).
    /// </summary>
    internal static class SallesDeBossHorsDonjon
    {
        public const string Fichier = "evenements/salles-de-boss.json";

        internal sealed record Lieu(string Nom, HashSet<int> SousZones, HashSet<long> Cartes, HashSet<int> Monstres);

        private static List<Lieu>? _lieux;
        private static readonly object _verrou = new();

        /// <summary>Pour les tests et le rechargement : la liste lue ailleurs, ou null pour relire le fichier.</summary>
        internal static void Remplacer(List<Lieu>? lieux) { lock (_verrou) _lieux = lieux; }

        internal static IReadOnlyList<Lieu> Lieux
        {
            get
            {
                lock (_verrou)
                {
                    return _lieux ??= Lire(Astresang.Launcher.Paths.ContentFile(Fichier));
                }
            }
        }

        /// <summary>Lit le fichier ; absent ou illisible = aucun lieu (comme avant), dit au journal.</summary>
        internal static List<Lieu> Lire(string chemin)
        {
            var salida = new List<Lieu>();
            if (!System.IO.File.Exists(chemin)) return salida;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                if (!doc.RootElement.TryGetProperty("lieux", out var lieux)) return salida;
                foreach (var l in lieux.EnumerateArray())
                {
                    var sz = new HashSet<int>();
                    var cartes = new HashSet<long>();
                    var monstres = new HashSet<int>();
                    if (l.TryGetProperty("sous_zones", out var a)) foreach (var x in a.EnumerateArray()) sz.Add(x.GetInt32());
                    if (l.TryGetProperty("cartes", out var b)) foreach (var x in b.EnumerateArray()) cartes.Add(x.GetInt64());
                    if (l.TryGetProperty("monstres", out var c)) foreach (var x in c.EnumerateArray()) monstres.Add(x.GetInt32());
                    string nom = l.TryGetProperty("nom", out var n) ? n.GetString() ?? "" : "";
                    if (sz.Count == 0 && cartes.Count == 0) continue;
                    salida.Add(new Lieu(nom, sz, cartes, monstres));
                }
                Console.WriteLine($"[Défis] {salida.Count} lieu(x) de boss hors donjon ({System.IO.Path.GetFileName(chemin)}).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Défis] Lieux de boss hors donjon illisibles : {ex.Message}");
            }
            return salida;
        }

        /// <summary>Le nom du lieu de boss où se tient ce combat, ou null.</summary>
        internal static string? LieuDe(long carte, IReadOnlyCollection<int> monstres, Func<long, int>? sousZoneDe = null)
        {
            if (carte == 0) return null;
            var lieux = Lieux;
            if (lieux.Count == 0) return null;
            int? sousZone = null;
            foreach (var lieu in lieux)
            {
                if (lieu.Monstres.Count > 0 && !monstres.Any(lieu.Monstres.Contains)) continue;
                if (lieu.Cartes.Contains(carte)) return lieu.Nom;
                if (lieu.SousZones.Count == 0) continue;
                sousZone ??= (sousZoneDe ?? DatabaseManager.SubAreaOfMap)(carte);
                if (lieu.SousZones.Contains(sousZone.Value)) return lieu.Nom;
            }
            return null;
        }
    }
}
