using System.Collections.Generic;
using System;
using System.Globalization;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Managers;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Las tramas de los Sueños Infinitos, con la forma que traen las capturas.
    /// </summary>
    /// <remarks>
    /// Dos mensajes llevan el peso, y los dos identifican las salas <b>por cadena</b> — «0», «1»,
    /// «2» — no por número. Eso no es un detalle de estilo: mandarlas como varint deja al cliente
    /// sin mapa y sin un solo error.
    /// </remarks>
    public static class DreamProtocol
    {
        /// <summary>
        /// El iyj: la ventana del sueño — cabecera, salas y grafo.
        /// </summary>
        /// <remarks>
        /// Toda la partida va DENTRO del f17. Ése es el detalle que importa y el que se tuvo mal:
        /// mandando las salas como f17 repetidos del padre y el grafo como f4 hermanos, el
        /// servidor contestaba, el cliente no se quejaba y no se abría nada.
        ///
        /// <code>
        ///   f1 {  the dream saved to continue -- none, zero bytes, when there is none
        ///     f1   arenas left       f2   dream points        f3   el nombre
        ///     f4   storms left       f7 (repeated)  the bonuses gained     f8   el nivel
        ///     f13  the difficulty    f14  1     f15  1     f16  the room it is in, as a string
        ///     f17 {
        ///       f1 (repetido)  una SALA:  f1 su número como cadena
        ///                                 f2 { f1 score, f3 dream points, f4 { the reward },
        ///                                      f5 1, f6 la fila, f7 señalada }
        ///       f2   the band, from 0, left out for the first
        ///       f3 (repeated)  the rooms behind, as strings
        ///       f4 (repetido)  una ARISTA: f1 el origen, f2 { f1 cada destino }
        ///     }
        ///   }
        /// </code>
        ///
        /// Las tres formas de sala, contadas sobre las 89 de las nueve capturas:
        ///
        ///   la entrada (9 de 9)    f2 { f7: 0 } y nada más
        ///   las de pelea (71)      f1 4..40, f3 5 ó 15, f4 el grupo, f5 1, f6 la fila, f7 0 ó 1
        ///   la última (9 de 9)     f2 { f5: 3, f6: 4, f7: 0 }
        ///
        /// Y las cinco filas siempre: una sala, luego dos a cuatro por fila, luego una.
        /// </remarks>
        public static byte[] BuildDreamMap(Dreams.Sueno? sueno)
        {
            if (sueno == null) return Array.Empty<byte>();

            var dentro = Pb.New()
                .VarIfNotZero(1, sueno.Arena)
                .VarIfNotZero(2, sueno.DreamPoints)
                .Str(3, sueno.Nombre)
                .VarIfNotZero(4, sueno.Tormentas);
            foreach (var bono in sueno.Ganados) dentro.Msg(7, BonusEntry(bono));
            dentro.Var(8, sueno.Nivel)
                  .Var(13, sueno.Dificultad)
                  .Var(14, 1)
                  .Var(15, 1)
                  .Str(16, Texto(sueno.Actual));

            return Pb.New().Msg(1, dentro.Msg(17, Graph(sueno, sueno.Franja))).Build();
        }

        /// <summary>
        /// One band of the dream: its rooms, the rooms behind and its edges.
        /// </summary>
        /// <remarks>
        /// Viaja DOS veces y con la misma forma: como f17 del iyj —la ventana que ofrece el
        /// sueño— y como f16 del izg —el estado de dentro—. Que se repita no es un descuido de
        /// Ankama: son dos momentos distintos y el segundo es el que alimenta el mapa del sueño y
        /// los paneles mientras se juega.
        ///
        /// ONE PER BAND, measured in the long capture once its first fountain is reached: two f16,
        /// the first with rooms 0 to 9 and the second with 9 to 24 and an f2 of 1. The fountain
        /// is in both, closing the one and opening the other, and its edges go with the band it
        /// opens. The f3 is not the room one stands in but the rooms behind -- "0" in the first
        /// fight room, "4", "2", "0" in the third -- the same list in every band.
        /// </remarks>
        private static Pb Graph(Dreams.Sueno sueno, int franja)
        {
            var rooms = new List<Dreams.Sala>();
            foreach (var sala in sueno.Salas)
            {
                bool opensThisBand = Dreams.Closes(sala) && sala.Franja == franja - 1;
                if (sala.Franja == franja || opensThisBand) rooms.Add(sala);
            }
            // The fountain that opens the band goes first, as in the capture.
            rooms.Sort((a, b) => a.Fila != b.Fila ? a.Fila.CompareTo(b.Fila) : a.Id.CompareTo(b.Id));

            var graph = Pb.New();
            foreach (var sala in rooms)
            {
                graph.Msg(1, Pb.New()
                    .Str(1, Texto(sala.Id))
                    .Msg(2, RoomBody(sala)));
            }

            graph.VarIfNotZero(2, franja - 1);
            foreach (int visited in sueno.Visited) graph.Str(3, Texto(visited));

            foreach (var sala in rooms)
            {
                // The fountain that closes the band leads into the next one: its edges are there.
                bool closesThisBand = Dreams.Closes(sala) && sala.Franja == franja;
                if (sala.Salidas.Count == 0 || closesThisBand) continue;

                var destinos = Pb.New();
                foreach (int destino in sala.Salidas) destinos.Str(1, Texto(destino));

                graph.Msg(4, Pb.New()
                    .Str(1, Texto(sala.Id))
                    .Msg(2, destinos));
            }

            return graph;
        }

        /// <summary>
        /// What a room is, in the three shapes of the captures, byte for byte:
        ///
        ///   the entrance   { f7: 0 }
        ///   a fountain     { f5: 3, f6: the row, f7: 0 }
        ///   a fight        { f1: score, f3: dream points, f4 { the group }, f5: 1, f6: the row,
        ///                    f7: marked }
        /// </summary>
        private static Pb RoomBody(Dreams.Sala sala)
        {
            if (sala.Fila == 0) return Pb.New().Var(7, 0);
            if (sala.EsFuente) return Pb.New().Var(5, TipoDeFuente).Var(6, sala.Fila).Var(7, 0);
            // The end of the dream: "64" of the invitation capture, { f1: 32, f5: 4, f6: 26, f7: 1 }.
            if (sala.EsFinal) return Pb.New().Var(1, sala.Score).Var(5, TipoDeFinal).Var(6, sala.Fila).Var(7, 1);

            return Pb.New()
                .Var(1, sala.Score)
                .Var(3, sala.DreamPoints)
                .Msg(4, Group(sala))
                .Var(5, TipoDeCombate)
                .Var(6, sala.Fila)
                .Var(7, sala.Senalada ? 1 : 0);
        }

        /// <summary>For tests: a room's body as it goes in the graph.</summary>
        internal static byte[] BuildRoom(Dreams.Sala sala) => RoomBody(sala).Build();

        /// <summary>
        /// What the room gives, the door's tooltip: its reward, in the shape of every reward.
        /// A fight room with none -- it cannot happen, the rooms are all given one -- goes empty.
        /// </summary>
        private static Pb Group(Dreams.Sala sala)
            => sala.Reward != null ? RewardEntry(sala.Reward) : Pb.New();

        /// <summary>
        /// A reward, room's or shop's: see <see cref="Dreams.Reward"/>. The zeros are written, the
        /// fields being optional ones, and the rarity is left out when there is none -- all of it
        /// as in the bytes of the captures.
        /// </summary>
        private static Pb RewardEntry(Dreams.Reward reward)
        {
            var entry = Pb.New().Var(1, reward.Kind).Var(2, 0);
            foreach (var bonus in reward.Bonuses) entry.Msg(3, BonusEntry(bonus));
            return entry.Var(4, 0)
                        .Var(5, reward.Points)
                        .VarIfNotZero(7, reward.Rarity)
                        .Var(8, reward.Price)
                        .Var(9, reward.Id)
                        .Var(10, reward.Tag)
                        .Var(11, 0);
        }

        /// <summary>For tests: a reward as it goes on the wire.</summary>
        internal static byte[] BuildReward(Dreams.Reward reward) => RewardEntry(reward).Build();

        /// <summary>
        /// A monster of the bestiary: the cell it will stand on when the fight is placed, what it
        /// is, its level, whether it is a boss, and its characteristics by id.
        /// </summary>
        public sealed record Beast(int Cell, int MonsterId, int Level, bool Boss,
                                   IReadOnlyList<(int Characteristic, int Value)> Stats);

        /// <summary>
        /// The ize of the izg, one per monster of the room while its fight is to be won:
        ///
        ///   { f1: cell, f2: monster, f3: level, f4: boss, f5 (repeated) { f1: characteristic, f2: value } }
        ///
        /// The f1 is the fight's placement cell -- the two of the long capture's room 2, 258 and
        /// 202, are the first two defender cells of the kba of the fight that follows -- which is
        /// what the bestiary's map view draws them on. The pairs are a map, key and value always
        /// written, the zero key of the life points included.
        /// </summary>
        private static Pb BeastEntry(Beast beast)
        {
            var entry = Pb.New()
                .Var(1, beast.Cell)
                .Var(2, beast.MonsterId)
                .Var(3, beast.Level)
                .VarIfNotZero(4, beast.Boss ? 1 : 0);
            foreach (var (characteristic, value) in beast.Stats)
                entry.Msg(5, Pb.New().Var(1, characteristic).Var(2, value));
            return entry;
        }

        /// <summary>For tests: a monster of the bestiary as it goes on the wire.</summary>
        internal static byte[] BuildBeast(Beast beast) => BeastEntry(beast).Build();

        /// <summary>
        /// A bonus: { f1 { f4: value, f11: effect }, f2: 1 }, or with the value inside an f6 for
        /// the effects whose text names a spell. The f15 of the izg and the f3 of a room's group.
        /// </summary>
        private static Pb BonusEntry(Dreams.Bono bono)
        {
            var dentro = Pb.New();
            if (bono.Anidado) dentro.Msg(6, Pb.New().VarIfNotZero(1, bono.Valor));
            else dentro.Var(4, bono.Valor);
            return Pb.New().Msg(1, dentro.Var(11, bono.Efecto)).Var(2, 1);
        }

        /// <summary>
        /// El tipo de sala: el f5. Censadas las 665 de las quince capturas, sólo hay dos.
        /// </summary>
        /// <remarks>
        ///   filas 1, 2 y 3   tipo 1   en las 529, sin una excepción   pelea
        ///   fila 4           tipo 3   en las 68, sin una excepción    Fuente Onírica
        ///
        /// El propio cliente lo dice al pasar el ratón por una del tipo 3: «Fuente onírica -
        /// TIENDA - te permite intercambiar tus puntos de sueño por bonus».
        ///
        /// Sala de jefe no sale ninguna: la guía lo confirma —el «Fin del rêve» es la sala 26 y
        /// nada más—, así que no está en ninguna franja intermedia y no hay nada que medir de él.
        /// </remarks>
        private const int TipoDeCombate = 1;
        private const int TipoDeFuente = 3;

        /// <summary>The Fin du rêve: type 4, the one room of row 26 in the invitation capture.</summary>
        private const int TipoDeFinal = 4;

        /// <summary>
        /// El izg: el estado del sueño en curso.
        /// </summary>
        /// <remarks>
        /// Measured over the 57 izg of the captures, field by field:
        ///
        /// <code>
        ///   f1 { f1 el nombre, f3 el id del personaje, f4 its breed }
        ///   f2   la dificultad
        ///   f4 (repetido)  una PUERTA:  f1 la sala a la que lleva, como cadena
        ///                               f2 el elemento interactivo que el cliente pulsara
        ///   f7   astral storms left          f8   the bonus to xp and loot, in percent
        ///   f11  the dream points            f12  the band, from 0
        ///   f13  la sala en la que se está, como cadena
        ///   f15 (repeated)  the bonuses gained      f16 (repeated)  one graph per band
        ///   f17  Draconiros arenas left      f18  1: the room's fight is still to be won
        ///   f19  1: the room is clear        f20  the level     f22  the difficulty's bonus
        /// </code>
        ///
        /// f11, f12, f18 and the breed were missing, the f17 went as the f19 and the f19 was
        /// always 1, and the f8 grew with every room won. The dream points, the score and the
        /// bonuses are what the dream's panel shows, and that panel is what did not appear.
        ///
        /// f3 is the bestiary, sent while the room's fight is to be won; f6 the fountain's shop,
        /// sent at a fountain. Not sent: f5 the party and f14.
        /// </remarks>
        public static byte[] BuildDreamState(Dreams.Sueno sueno, IReadOnlyList<Beast>? bestiary = null,
                                             IReadOnlyList<Dreamer>? dreamers = null)
        {
            var quien = Pb.New()
                .Str(1, sueno.Nombre)
                .Var(3, sueno.CharacterId)
                .VarIfNotZero(4, sueno.Breed);

            var izg = Pb.New()
                .Msg(1, quien)
                .Var(2, sueno.Dificultad);

            // D1b-285 : les rêveurs d'un rêve à plusieurs, le f5 (repeated CharacterInformation, ixj, comme le
            // f1 : nom, id, classe ; numéros lus dans le client 3.6.10.11). Seul, rien : c'est ce que montrent les
            // captures, où le f5 n'est jamais venu.
            if (dreamers != null && dreamers.Count > 1)
                foreach (var d in dreamers)
                    izg.Msg(5, Pb.New().Str(1, d.Name).Var(3, d.Id).VarIfNotZero(4, d.Breed));

            // The room one stands in: a fight still to win is f18, a clear room is f19 -- the
            // entrance, a room won, a fountain. Measured over the 57: f18 alone on entering a
            // fight room, f19 alone at the entrance and after the win, both at the fountain.
            var room = sueno.SalaActual;
            bool fightPending = room != null && room.Miembros.Count > 0 && !room.Hecha;
            bool fountain = room != null && room.EsFuente;

            // The bestiary goes while there is a fight to win, and not after: gone from the izg
            // that follows the win in the long capture.
            if (fightPending && bestiary != null)
                foreach (var beast in bestiary) izg.Msg(3, BeastEntry(beast));

            // LAS TRES PUERTAS, no sólo las que llevan a algún sitio. En la captura de Pesadilla
            // II la sala de entrada lista las tres y la de en medio va sin destino:
            //
            //   f4 { f1: "1", f2: 539509,          f5: 3 }
            //   f4 {          f2: 539510, f4: 1          }   ← ésta no lleva a ninguna parte
            //   f4 { f1: "2", f2: 539511, f4: 2,   f5: 3 }
            //
            // El f4 de dentro es el número de puerta, y el cero no se escribe. Mandando sólo las
            // que tienen destino, el cliente no sabe cuál de las tres está muerta y las pinta a
            // las tres igual: pulsas una y no pasa nada, sin saber por qué.
            var actual = sueno.SalaActual;
            if (actual != null)
            {
                for (int cual = 0; cual < Dreams.PuertasPorSala; cual++)
                {
                    int puerta = Dreams.PuertaDe(actual, cual);
                    if (puerta == 0) continue;

                    var entrada = Pb.New();
                    bool lleva = cual < actual.Salidas.Count;

                    if (lleva) entrada.Str(1, Texto(actual.Salidas[cual]));
                    entrada.Var(2, puerta);
                    if (cual != 0) entrada.Var(4, cual);
                    if (lleva) entrada.Var(5, TipoDePortal);

                    izg.Msg(4, entrada);
                }
            }

            // The shop, at a fountain: what is left of its offers, after the doors and before the
            // storms, as in the izg of the long capture's room 9.
            if (fountain && room!.Offers != null)
                foreach (var offer in room.Offers) izg.Msg(6, RewardEntry(offer));

            // El f7 es el número de TORMENTAS ASTRALES que quedan: en la captura larga va 1, luego
            // desaparece —cero no se escribe— y más tarde vuelve como 2, que es el número que el
            // cliente pinta en su botón. Sigue sin ganarse; se gasta al usarla.
            izg.VarIfNotZero(7, sueno.Tormentas)
               .Var(8, sueno.Bonus)
               .VarIfNotZero(11, sueno.DreamPoints)
               .VarIfNotZero(12, sueno.Franja - 1)
               .Str(13, Texto(sueno.Actual));

            // LOS POTENCIADORES ACUMULADOS, uno por f15. Medidos 196 en las capturas, con dos
            // formas y ninguna más -- see BonusEntry. Se acumulan los de las salas ya pisadas: el
            // bono se cobra AL ENTRAR en la sala, antes de pelear.
            foreach (var bono in sueno.Ganados) izg.Msg(15, BonusEntry(bono));

            for (int franja = 1; franja <= sueno.Franja; franja++) izg.Msg(16, Graph(sueno, franja));

            izg.VarIfNotZero(17, sueno.Arena)
               .VarIfNotZero(18, fightPending || fountain ? 1 : 0)
               .VarIfNotZero(19, fightPending ? 0 : 1)
               .Var(20, sueno.Nivel)
               .Var(22, sueno.BaseBonus);

            return izg.Build();
        }

        /// <summary>
        /// El f5 de una puerta que lleva a algún sitio. Medido en 3.
        /// </summary>
        /// <remarks>
        /// La guía del juego dice que el color del portal cambia según lo que haya al otro lado
        /// —naranja las de combate, azul la fuente, verde el favor—, así que esto es seguramente
        /// eso. En las capturas sólo se ha visto el 3, y todas las salas que salen en ellas son de
        /// combate, o sea que cuadra sin demostrarlo: es una suposición razonable con una sola
        /// clase medida, no una medición de las tres.
        /// </remarks>
        private const int TipoDePortal = 3;

        /// <summary>
        /// izo: the loot table of the room, one f2 per item. Measured on the 61 lines of the
        /// capture's: { f1: the criterion, left out when there is none, f2: the item, f3: how
        /// many, f5: the percent as a float }.
        /// </summary>
        public static byte[] BuildDropTable(IEnumerable<(string Criterion, int Item, int Quantity, double Percent)> drops)
        {
            var izo = Pb.New();
            foreach (var (criterion, item, quantity, percent) in drops)
                izo.Msg(2, Pb.New()
                    .StrIfNotEmpty(1, criterion)
                    .Var(2, item)
                    .Var(3, quantity)
                    .Fixed32(5, BitConverter.GetBytes((float)percent)));
            return izo.Build();
        }

        /// <summary>
        /// jxj: where a fight on a map would place everybody. { f1: the fight's map, f2: the map,
        /// f3 { f1: attackers' cells, f2: defenders' cells, packed } }, as in the capture.
        /// </summary>
        public static byte[] BuildPositions(long fightMap, long map, IEnumerable<int> attackers, IEnumerable<int> defenders)
            => Pb.New()
                .Var(1, fightMap)
                .Var(2, map)
                .Msg(3, Pb.New()
                    .Packed(1, attackers.Select(c => (long)c))
                    .Packed(2, defenders.Select(c => (long)c)))
                .Build();

        /// <summary>El izj que acompaña a la tormenta astral: «1001» de la captura.</summary>
        public static byte[] BuildStorm() => Pb.New().Var(2, 1).Build();

        /// <summary>El iyb de la salida: «0801» de la captura.</summary>
        public static byte[] BuildLeft() => Pb.New().Var(1, 1).Build();

        /// <summary>
        /// Los números de sala viajan como CADENA, y por eso pasan por aquí.
        /// </summary>
        /// <remarks>
        /// Con la cultura invariante a propósito: con una cultura que use otro separador, un
        /// número de sala saldría escrito de otra forma y el cliente no lo casaría con su grafo.
        /// </remarks>
        private static string Texto(int n) => n.ToString(CultureInfo.InvariantCulture);

        // ═══════════════════════════════════════════════════════════════════
        //  Rêves à plusieurs et classement (étape D1b-285)
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>Un rêveur d'un rêve à plusieurs : le CharacterInformation (ixj) du f5 de l'izg.</summary>
        public sealed record Dreamer(long Id, string Name, int Breed);

        /// <summary>
        /// iyd, S→C : l'invitation dans le songe d'un autre, { f1: le nom de qui invite, f2: le compte à rebours
        /// du popup }. Lu dans le client (ffl.bebx) : le service du groupe la reçoit, prévient (notification
        /// externe BREACH_INVITATION, texte 774367 « {0} vous invite à rejoindre son groupe de Songes Infinis »)
        /// et ouvre un popup à deux boutons, qui répondent par ixk. Le f2 va à fyo.olb : un délai, supposé en secondes.
        /// </summary>
        public static byte[] BuildInvitation(string inviter, int seconds)
            => Pb.New().Str(1, inviter).VarIfNotZero(2, seconds).Build();

        /// <summary>
        /// ixk, C→S : la réponse au popup, { f1: vrai = accepter }. Lu dans le client : un bouton envoie vrai
        /// (ffl.becn), l'autre et la croix faux (ffl.becm, ffl.beco). Faux n'est pas écrit (proto3).
        /// </summary>
        public static bool? ReadInvitationAnswer(byte[] ixk)
        {
            bool accept = false;
            try
            {
                foreach (var f in ProtoMessage.Parse(ixk).Fields)
                    if (f.FieldNumber == 1 && f.WireType == 0) accept = f.VarIntValue != 0;
            }
            catch { return null; }
            return accept;
        }

        /// <summary>Une ligne du classement des Songes, telle que le serveur la garde.</summary>
        public sealed record LadderLine(int Rank, long CharacterId, string Name, int Breed, int Sex, int Level,
                                        int Intensity, int Wave, int Turn, DateTime Date);

        /// <summary>
        /// iqn : une ligne du classement des Songes. Numéros et sens lus dans le client 3.6.10.11 (bo.mot, qui
        /// la change en ligne d'écran, et InfiniteDreamLadderTabUI.SetCommonInfos, qui l'affiche) :
        ///
        ///   f2 l'intensité (nom par InfiniteDreamIntensities)   f3 le rang
        ///   f4 le personnage (ipx) : f3 classe, f4 nom, f5 sexe, f6 niveau (plus de 200 : omega), f7 id
        ///   f5 le tour global      f6 la date, texte lu par DateTimeOffset.Parse     f7 la vague
        ///
        /// Le f1 (booléen) et le f2 de l'ipx ne sont pas lus par l'onglet : non écrits.
        /// </summary>
        internal static Pb LadderEntry(LadderLine l)
        {
            var who = Pb.New()
                .VarIfNotZero(3, l.Breed)
                .Str(4, l.Name)
                .VarIfNotZero(5, l.Sex)
                .Var(6, l.Level)
                .Var(7, l.CharacterId);
            return Pb.New()
                .Var(2, l.Intensity)
                .Var(3, l.Rank)
                .Msg(4, who)
                .Var(5, l.Turn)
                .Str(6, l.Date.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture))
                .Var(7, l.Wave);
        }

        /// <summary>For tests: a ladder line as it goes on the wire.</summary>
        internal static byte[] BuildLadderLine(LadderLine l) => LadderEntry(l).Build();

        /// <summary>iqj, S→C : les lignes du classement des Songes (egf.xln → cbv → OnViewedLadderListDetailsUpdated).</summary>
        public static byte[] BuildLadderList(IEnumerable<LadderLine> lines)
        {
            var iqj = Pb.New();
            foreach (var l in lines) iqj.Msg(1, LadderEntry(l));
            return iqj.Build();
        }

        /// <summary>iqm, S→C : le résultat d'une recherche par nom (egf.kqo → cbw → OnLadderSearchResultReceived).</summary>
        public static byte[] BuildLadderSearch(IEnumerable<LadderLine> lines) => BuildLadderList(lines);

        /// <summary>
        /// iqr, S→C : la ligne du joueur, épinglée en bas de l'onglet (egf.xlo lit le f2 → cbx →
        /// OnLadderPlayerRankReceived). Sans ligne : rien dans le f2, et le client cache le pied.
        /// </summary>
        public static byte[] BuildLadderPlayer(LadderLine? mine)
        {
            var iqr = Pb.New();
            if (mine != null) iqr.Msg(2, LadderEntry(mine));
            return iqr.Build();
        }

        /// <summary>
        /// Les demandes du classement, lues dans le client (egd.xkr) : iqk { f1: filtre de serveurs, f2: nom
        /// cherché } quand un nom est tapé, sinon iql { f1: filtre } ; puis toujours iqq { f3: filtre } (la
        /// ligne du joueur). Rend le nom cherché, ou null.
        /// </summary>
        public static string? ReadLadderSearch(byte[] iqk)
        {
            try
            {
                foreach (var f in ProtoMessage.Parse(iqk).Fields)
                    if (f.FieldNumber == 2 && f.WireType == 2 && f.BytesValue != null)
                        return System.Text.Encoding.UTF8.GetString(f.BytesValue);
            }
            catch { }
            return null;
        }

    }
}
