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
    /// The challenges whose script ships with the client (étape D1b-124, lot J06). A <c>Ma=</c> challenge
    /// is validated (2876) or invalidated (2877) by spells of the client's own data: "Validation /
    /// Invalidation Challenge", or a row in the boss's behaviour spell. Those rows name the states, the
    /// spells, the monsters and the cells, so each entry of <c>datos/defis_boss.json</c> that uses a rule
    /// of this file carries a <c>fuente</c> saying which spell and grade it was read from.
    /// </summary>
    /// <remarks>
    /// The scripts themselves are not run: most of them hang on no monster, and who the official server
    /// casts them on is not in the client. What they test is judged here, on what the fight already says
    /// (the bus, the watcher's calls, the fight's own state). There is no id in this file.
    ///
    /// The bus does not wait: what it breaks is noted (<c>Apuntar</c>) and told at the next judgement,
    /// as in D1b-53.
    /// </remarks>
    public static partial class ChallengeWatcher
    {
        /// <summary>What these rules note of one fight.</summary>
        internal sealed class NotasDeGuion
        {
            /// <summary>The casts told by the bus: the rows of one cast are one blow.</summary>
            public int Lanzamientos;
            /// <summary>The last thing each character cast himself (0: the weapon).</summary>
            public readonly Dictionary<long, int> UltimoLanzado = new();
            /// <summary>By challenge, the fighter it points at.</summary>
            public readonly Dictionary<int, long> Senalado = new();
            /// <summary>(challenge, fighter) pairs that still owe something before a turn comes.</summary>
            public readonly HashSet<(int, long)> Pendientes = new();
            /// <summary>(challenge, fighter) pairs that have done what was asked of them.</summary>
            public readonly HashSet<(int, long)> Hechos = new();
            /// <summary>(challenge, fighter) that has played a turn already.</summary>
            public readonly HashSet<(int, long)> HanJugado = new();
            /// <summary>The states some enemy, summons included, has entered.</summary>
            public readonly HashSet<int> EstadosDeEnemigos = new();
            /// <summary>The marks (an index of the rule's list) each character took since his last turn.</summary>
            public readonly Dictionary<(int, long), HashSet<int>> Marcas = new();
            /// <summary>The melee casts each monster took since the end of its last turn.</summary>
            public readonly Dictionary<(int, long), HashSet<int>> GolpesDeCerca = new();
            /// <summary>The element a character owes before his turn ends.</summary>
            public readonly Dictionary<(int, long), int> ElementoDebido = new();
            /// <summary>How many victims the allies have brought down, by challenge.</summary>
            public readonly Dictionary<int, int> Victimas = new();
            /// <summary>The summons an ally has to bring down, seen on the board.</summary>
            public readonly HashSet<(int, long)> PorRematar = new();
        }

        /// <summary>The rules that only ask that something happened once before the fight is won.</summary>
        private static readonly string[] ReglasDeUnaVez =
        {
            "fin_de_turno_una_vez", "inicio_turno_una_vez", "victimas_min", "estado_una_vez", "sobrevivir_al_estado",
        };

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance, NotasDeGuion> _notas = new();

        internal static NotasDeGuion DeGuion(FightInstance fight) => _notas.GetValue(fight, _ => new NotasDeGuion());

        private static bool Util(FightInstance? fight) => fight != null && Alguno(fight) && HayPartes(fight);

        /// <summary>An enemy of the characters that is neither a summon nor a copy.</summary>
        private static bool EnemigoPropio(Fighter quien) => quien.TeamId != 0 && !quien.EsInvocado && !quien.EsIlusion;

        // ─── What the bus says ───────────────────────────────────────────────────

        internal static void GuionesAlLanzar(FightInstance fight, Fighter quien, Lanzamiento lanzamiento)
        {
            if (quien == null || !Util(fight)) return;
            var n = DeGuion(fight);
            n.Lanzamientos++;
            if (!string.IsNullOrEmpty(lanzamiento.Origen)) return;
            if (Juzgado(quien)) n.UltimoLanzado[quien.Id] = lanzamiento.Hechizo;

            // 479: the shinibaru calls her images, she has to be hurt before she plays again.
            foreach (var (id, parte) in Partes(fight, "dano_tras_hechizo"))
                if (Esta(parte.Monstruos, quien.MonsterId) && Esta(parte.Hechizos, lanzamiento.Hechizo))
                    n.Pendientes.Add((id, quien.Id));
        }

        internal static void GuionesAlPerderVida(FightInstance fight, PerdidaDeVida perdida)
        {
            if (perdida.Hechizo != 0 || perdida.Origen != DamageSource.Direct || !Util(fight)) return;
            var autor = fight.Buscar(perdida.Autor);
            if (autor == null || !Juzgado(autor) || De(fight).Turno != autor.Id) return;

            // «Mystique» (Tc=0,0): the weapon is the only blow of a turn that is no spell.
            foreach (var (id, _) in Partes(fight, "solo_hechizos"))
                Apuntar(fight, id, $"{autor.Name} inflige des dégâts avec son arme");
        }

        /// <summary>A trigger of a cast: the states that come, and those a spell takes away.</summary>
        internal static void GuionesAlSaltarPor(FightInstance fight, Fighter quien, string disparador, Fighter fuente)
        {
            if (quien == null || string.IsNullOrEmpty(disparador) || !Util(fight)) return;

            int entra = EstadoQueEntra(disparador);
            if (entra != 0) GuionesAlEntrar(fight, quien, entra);
            int sale = EstadoQueSale(disparador);
            if (sale != 0) GuionesAlSalir(fight, quien, sale);
        }

        /// <summary>Any trigger going off: a state that fell with its row only says so here.</summary>
        internal static void GuionesAlSaltar(FightInstance fight, Fighter quien, string disparador)
        {
            if (quien == null || string.IsNullOrEmpty(disparador) || !Util(fight)) return;
            int sale = EstadoQueSale(disparador);
            if (sale != 0) GuionesAlSalir(fight, quien, sale);
            else GuionesAlSerGolpeado(fight, quien, disparador);
        }

        /// <summary>
        /// A blow as the triggers tell it. An invulnerable monster loses nothing, so the watcher is never
        /// called, and the blow still counts: Hell Mina's phase (1046) is played on an invulnerable boss,
        /// and the Pounicheur's little ones (1025) are invulnerable the whole fight.
        /// </summary>
        private static void GuionesAlSerGolpeado(FightInstance fight, Fighter quien, string disparador)
        {
            var n = DeGuion(fight);

            if (disparador == EffectEngine.CuandoMePeganDeCerca)
            {
                foreach (var (id, parte) in Partes(fight, "golpes_cerca_max"))
                {
                    if (!Esta(parte.Monstruos, quien.MonsterId)) continue;
                    if (!n.GolpesDeCerca.TryGetValue((id, quien.Id), out var golpes)) n.GolpesDeCerca[(id, quien.Id)] = golpes = new HashSet<int>();
                    golpes.Add(n.Lanzamientos);
                    if (golpes.Count > Math.Max(1, parte.Max))
                        Apuntar(fight, id, $"{quien.Name} est frappé {golpes.Count} fois au corps à corps");
                }
            }

            var atacante = fight.TriggeringAttacker;
            if (atacante == null) return;
            foreach (var (id, parte) in Partes(fight, "elemento_impuesto"))
            {
                if (!Esta(parte.Monstruos, quien.MonsterId)) continue;
                if (n.ElementoDebido.TryGetValue((id, atacante.Id), out int debido) && disparador == EffectEngine.DanoDeElemento(debido))
                    n.ElementoDebido.Remove((id, atacante.Id));
            }
        }

        /// <summary>The state of an <c>EOFF&lt;n&gt;</c>; 0 when it is none.</summary>
        internal static int EstadoQueSale(string disparador)
            => disparador.StartsWith("EOFF", StringComparison.Ordinal)
               && int.TryParse(disparador.AsSpan(4), out int estado) ? estado : 0;

        private static void GuionesAlEntrar(FightInstance fight, Fighter quien, int estado)
        {
            var n = DeGuion(fight);
            if (quien.TeamId != 0) n.EstadosDeEnemigos.Add(estado);

            foreach (var (id, parte) in Partes(fight, "estado_una_vez"))
                if (Esta(parte.Estados, estado) && Esta(parte.Monstruos, quien.MonsterId))
                    DePropios(fight).Logrados.Add(id);

            // 501: he took the offering and Noroi found him standing; whether it left him so is read afterwards.
            foreach (var (id, parte) in Partes(fight, "sobrevivir_al_estado"))
                if (Esta(parte.Estados, estado) && Juzgado(quien))
                    n.Pendientes.Add((id, quien.Id));

            foreach (var (id, parte) in Partes(fight, "estado_entre_sus_turnos"))
                if (Esta(parte.Estados, estado) && Esta(parte.Monstruos, quien.MonsterId))
                    n.Hechos.Add((id, quien.Id));

            foreach (var (id, parte) in Partes(fight, "todos_en_estado_antes_de_su_turno"))
                if (Esta(parte.Estados, estado) && EnemigoPropio(quien) && Esta(parte.Monstruos, quien.MonsterId))
                    n.Pendientes.Add((id, quien.Id));

            // 1046: the rage Hell Mina puts on a character says what he has to strike her with.
            foreach (var (id, parte) in Partes(fight, "elemento_impuesto"))
            {
                int cual = Array.IndexOf(parte.Estados, estado);
                if (cual >= 0 && cual < parte.Elementos.Length && Juzgado(quien))
                    n.ElementoDebido[(id, quien.Id)] = parte.Elementos[cual];
            }
        }

        private static void GuionesAlSalir(FightInstance fight, Fighter quien, int estado)
        {
            if (!quien.IsAlive || quien.Buffs.TieneEstado(estado)) return;
            var n = DeGuion(fight);

            foreach (var (id, parte) in Partes(fight, "estado_perdido"))
            {
                if (!Esta(parte.Estados, estado)) continue;
                if (parte.Monstruos.Length > 0 && !Esta(parte.Monstruos, quien.MonsterId)) continue;
                Apuntar(fight, id, $"{quien.Name} perd l'état {estado}");
            }

            // 523: the lotus ends with its bearer standing; it counts when his life is whole again.
            foreach (var (id, parte) in Partes(fight, "regenerado_antes_de_caer"))
                if (Esta(parte.Estados, estado) && Esta(parte.Monstruos, quien.MonsterId) && quien.CurrentHP >= quien.MaxHP)
                    n.Hechos.Add((id, quien.Id));
        }

        /// <summary>A wave is about to come in.</summary>
        internal static void GuionesAlLlegarOleada(FightInstance fight, int numero)
        {
            if (!Util(fight)) return;
            foreach (var (id, parte) in Partes(fight, "estado_al_llegar_oleada"))
            {
                if (numero != parte.Oleada) continue;
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || uno.EsInvocado || !Esta(parte.Monstruos, uno.MonsterId)) continue;
                    if (!TieneAlgunEstado(uno, parte.Estados)) continue;
                    Apuntar(fight, id, $"arrivée de la vague {numero} avec {uno.Name} encore dans l'état à perdre");
                    break;
                }
            }
        }

        // ─── What the watcher is told ────────────────────────────────────────────

        /// <summary>The fight starts: the first one to point at.</summary>
        private static async Task GuionesAlEmpezarAsync(NetworkStream stream, FightInstance fight)
        {
            if (!HayPartes(fight)) return;
            foreach (var (id, parte) in Partes(fight, "orden_senalado"))
                await SenalarUnoAsync(stream, fight, id, VivosDeEsos(fight, parte.Monstruos));
        }

        private static async Task GuionesInicioTurnoAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            if (!Util(fight)) return;
            await RomperLosApuntadosAsync(stream, fight);
            await RevisarLasInvocacionesAsync(stream, fight);
            var n = DeGuion(fight);

            foreach (var (id, parte) in Partes(fight, "glifo_prohibido_al_empezar"))
            {
                if (quien.TeamId == 0 || !Esta(parte.Monstruos, quien.MonsterId)) continue;
                if (EnUnGlifo(fight, quien, parte.Hechizos, salvoElSuyo: true))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} commence son tour dans un glyphe interdit");
            }

            foreach (var (id, _) in Partes(fight, "dano_tras_hechizo"))
                if (n.Pendientes.Remove((id, quien.Id)))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} rejoue sans avoir perdu de vie depuis son sort");

            foreach (var (id, parte) in Partes(fight, "estado_entre_sus_turnos"))
            {
                if (quien.TeamId == 0 || !Esta(parte.Monstruos, quien.MonsterId)) continue;
                var clave = (id, quien.Id);
                bool entro = n.Hechos.Remove(clave);
                bool habiaJugado = !n.HanJugado.Add(clave);
                if (habiaJugado && !entro && fight.RoundNumber >= parte.DesdeTurno)
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} rejoue sans être entré dans l'état demandé");
            }

            foreach (var (id, parte) in Partes(fight, "todos_en_estado_antes_de_su_turno"))
            {
                if (!n.Pendientes.Remove((id, quien.Id)) || !TieneAlgunEstado(quien, parte.Estados)) continue;
                foreach (var otro in fight.Rojo)
                {
                    if (otro == null || otro.Id == quien.Id || !otro.IsAlive || !EnemigoPropio(otro)) continue;
                    if (!Esta(parte.Monstruos, otro.MonsterId) && !TieneAlgunEstado(otro, parte.SiEstados)) continue;
                    if (TieneAlgunEstado(otro, parte.Estados)) continue;
                    await RomperUnoAsync(stream, fight, id, $"{otro.Name} n'est pas dans l'état de {quien.Name}");
                    break;
                }
            }

            // 1040: the boss points at who may be healed until he plays again.
            foreach (var (id, parte) in Partes(fight, "curas_al_senalado"))
            {
                if (!EnemigoPropio(quien) || !Esta(parte.Monstruos, quien.MonsterId)) continue;
                await SenalarUnoAsync(stream, fight, id, PersonajesVivos(fight));
            }

            // 1098: whom she pointed at has to be in her sight.
            foreach (var (id, parte) in Partes(fight, "senalado_a_la_vista"))
            {
                if (!EnemigoPropio(quien) || !Esta(parte.Monstruos, quien.MonsterId) || !n.Senalado.Remove(id, out long suyo)) continue;
                var senalado = fight.Buscar(suyo);
                MapManager.LosBlockingCells.TryGetValue(fight.MapId, out var tapan);
                if (senalado == null || !senalado.IsAlive)
                    await RomperUnoAsync(stream, fight, id, $"celui que {quien.Name} a désigné est tombé");
                else if (!MapGeometry.HasLineOfSight(quien.CellId, senalado.CellId, tapan!))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} ne voit pas {senalado.Name}, qu'il a désigné");
            }

            if (!Juzgado(quien)) return;

            foreach (var (id, parte) in Partes(fight, "inicio_turno_una_vez"))
                if (Todas(fight, quien, parte.Debe, null, parte)) DePropios(fight).Logrados.Add(id);

            foreach (var (id, parte) in Partes(fight, "marcas_por_autor"))
            {
                if (!n.Marcas.Remove((id, quien.Id), out var marcas) || marcas.Count <= parte.Max) continue;
                await RomperUnoAsync(stream, fight, id, $"{quien.Name} commence son tour avec {marcas.Count} faiblesses");
            }
        }

        private static async Task GuionesFinDeTurnoAsync(NetworkStream stream, FightInstance fight, Fighter quien)
        {
            if (!Util(fight)) return;
            await RevisarLasInvocacionesAsync(stream, fight);
            var n = DeGuion(fight);

            LosQueSobreviven(fight);

            foreach (var (id, parte) in Partes(fight, "fin_turno_monstruo_en_estado"))
            {
                if (fight.RoundNumber < parte.DesdeTurno) continue;   // 1092: the script's trigger waits a round
                if (!quien.IsAlive || !EnemigoPropio(quien) || !Esta(parte.Monstruos, quien.MonsterId)) continue;
                if (!TieneAlgunEstado(quien, parte.Estados))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} finit son tour hors de l'état demandé");
            }

            foreach (var (id, _) in Partes(fight, "golpes_cerca_max"))
                n.GolpesDeCerca.Remove((id, quien.Id));

            foreach (var (id, parte) in Partes(fight, "elemento_impuesto"))
            {
                if (!n.ElementoDebido.Remove((id, quien.Id), out int elemento) || !quien.IsAlive) continue;
                if (HayUnoEnEstado(fight, parte.Monstruos, parte.SiEstados))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} finit son tour sans frapper avec l'élément {elemento}");
            }

            foreach (var (id, parte) in Partes(fight, "senalado_a_la_vista"))
            {
                if (!quien.IsAlive || !EnemigoPropio(quien) || !Esta(parte.Monstruos, quien.MonsterId)) continue;
                await SenalarUnoAsync(stream, fight, id, PersonajesVivos(fight));
            }

            if (!Juzgado(quien) || !quien.IsAlive) return;

            foreach (var (id, parte) in Partes(fight, "fin_de_turno_una_vez"))
                if (Todas(fight, quien, parte.Debe, null, parte)) DePropios(fight).Logrados.Add(id);

            // 1079: the number of the cell he started the fight on.
            foreach (var (id, parte) in Partes(fight, "misma_zona_que_al_empezar"))
            {
                if (!DeJefes(fight).CasillaInicial.TryGetValue(quien.Id, out int primera)) continue;
                foreach (var zona in parte.Zonas)
                {
                    if (!Esta(zona.Inicio, primera)) continue;
                    if (!Esta(zona.Fin, quien.CellId))
                        await RomperUnoAsync(stream, fight, id, $"{quien.Name} ne finit pas sur le numéro de sa case de départ");
                    break;
                }
            }
        }

        private static async Task GuionesDanoAsync(NetworkStream stream, FightInstance fight, Fighter quien, Fighter? quienPega)
        {
            if (!HayPartes(fight)) return;
            var n = DeGuion(fight);

            foreach (var (id, _) in Partes(fight, "dano_tras_hechizo"))
                n.Pendientes.Remove((id, quien.Id));

            if (quienPega != null)
            {
                foreach (var (id, parte) in Partes(fight, "marcas_por_autor"))
                {
                    if (!Juzgado(quien) || quienPega.TeamId == 0) continue;
                    bool todas = Esta(parte.Otros, quienPega.MonsterId);   // the boss carries every mark
                    int suya = Array.IndexOf(parte.Monstruos, quienPega.MonsterId);
                    if (!todas && suya < 0) continue;
                    if (!n.Marcas.TryGetValue((id, quien.Id), out var marcas)) n.Marcas[(id, quien.Id)] = marcas = new HashSet<int>();
                    for (int i = 0; i < parte.Monstruos.Length; i++)
                        if (todas || i == suya) marcas.Add(i);
                }

                foreach (var (id, parte) in Partes(fight, "dano_solo_del_vinculado"))
                {
                    if (quienPega.TeamId != 0 || quien.TeamId == 0 || !Esta(parte.Monstruos, quien.MonsterId)) continue;
                    foreach (int estado in parte.Estados)
                    {
                        if (!quien.Buffs.TieneEstado(estado) || quienPega.Buffs.TieneEstado(estado)) continue;
                        await RomperUnoAsync(stream, fight, id, $"{quienPega.Name} frappe {quien.Name} sans lui être lié");
                        break;
                    }
                }
            }

            await RomperLosApuntadosAsync(stream, fight);
        }

        private static async Task GuionesCuraAsync(NetworkStream stream, FightInstance fight, Fighter quienCura, Fighter curado)
        {
            if (!HayPartes(fight)) return;
            var n = DeGuion(fight);

            foreach (var (id, parte) in Partes(fight, "curas_al_senalado"))
            {
                if (!Juzgado(curado) || !HayMonstruoVivo(fight, parte.Monstruos)) continue;
                if (n.Senalado.TryGetValue(id, out long suyo) && suyo == curado.Id) continue;
                await RomperUnoAsync(stream, fight, id, $"{curado.Name} est soigné sans être désigné");
            }

            foreach (var (id, parte) in Partes(fight, "cura_de_monstruo_en_estado"))
                if (Esta(parte.Monstruos, quienCura.MonsterId) && TieneAlgunEstado(quienCura, parte.Estados))
                    await RomperUnoAsync(stream, fight, id, $"{quienCura.Name} soigne {curado.Name} dans l'état interdit");

            foreach (var (id, _) in Partes(fight, "solo_hechizos"))
            {
                if (!Juzgado(quienCura) || De(fight).Turno != quienCura.Id) continue;
                if (n.UltimoLanzado.TryGetValue(quienCura.Id, out int hechizo) && hechizo == 0)
                    await RomperUnoAsync(stream, fight, id, $"{quienCura.Name} soigne avec son arme");
            }
        }

        private static async Task GuionesMuerteAsync(NetworkStream stream, FightInstance fight, Fighter victima,
                                                     Fighter? quienRemata, DamageSource origen)
        {
            if (!HayPartes(fight)) return;
            var n = DeGuion(fight);
            bool porAliado = quienRemata != null && quienRemata.TeamId == 0;

            foreach (var (id, parte) in Partes(fight, "invocacion_rematada_por_aliado"))
            {
                if (!victima.EsInvocado || !Esta(parte.Monstruos, victima.MonsterId)) continue;
                n.Hechos.Add((id, victima.Id));
                if (!porAliado || quienRemata!.Id == victima.Id)
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe sans qu'un allié l'achève");
            }

            foreach (var (id, parte) in Partes(fight, "victimas_min"))
            {
                if (!porAliado || !Esta(parte.Monstruos, victima.MonsterId)) continue;
                int van = n.Victimas[id] = n.Victimas.TryGetValue(id, out int antes) ? antes + 1 : 1;
                if (van >= parte.Min) DePropios(fight).Logrados.Add(id);
            }

            foreach (var (id, parte) in Partes(fight, "orden_senalado"))
            {
                if (victima.EsIlusion || !Esta(parte.Monstruos, victima.MonsterId)) continue;
                if (n.Senalado.TryGetValue(id, out long suyo) && suyo != victima.Id)
                {
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avant la poupée désignée");
                    continue;
                }
                await SenalarUnoAsync(stream, fight, id, VivosDeEsos(fight, parte.Monstruos));
            }

            if (!EnemigoPropio(victima)) return;

            foreach (var (id, parte) in Partes(fight, "matar_tras_estado_de_alguno"))
            {
                if (!LoHace(parte, quienRemata)) continue;
                bool alguno = false;
                foreach (int estado in parte.Estados) alguno |= n.EstadosDeEnemigos.Contains(estado);
                if (!alguno) await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avant que l'état demandé soit atteint");
            }

            foreach (var (id, parte) in Partes(fight, "regenerado_antes_de_caer"))
                if (Esta(parte.Monstruos, victima.MonsterId) && !n.Hechos.Contains((id, victima.Id)))
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe sans s'être régénéré entièrement");

            // 355: «{0} en premier», with a criterion that takes either of two monsters.
            foreach (var (id, parte) in Partes(fight, "uno_cae_primero"))
            {
                if (!porAliado || origen.IsAutomatic() || Esta(parte.Monstruos, victima.MonsterId)) continue;
                bool yaCayo = false;
                foreach (int monstruo in parte.Monstruos) yaCayo |= DePropios(fight).MonstruosCaidos.Contains(monstruo);
                if (!yaCayo && HayMonstruoVivo(fight, parte.Monstruos))
                    await RomperUnoAsync(stream, fight, id, $"{victima.Name} tombe avant celui qui devait tomber le premier");
            }
        }

        /// <summary>Won: what had to happen once.</summary>
        private static async Task GuionesAlFinalAsync(NetworkStream stream, FightInstance fight)
        {
            if (!HayPartes(fight)) return;
            LosQueSobreviven(fight);
            await RevisarLasInvocacionesAsync(stream, fight);
            var logrados = DePropios(fight).Logrados;
            foreach (string regla in ReglasDeUnaVez)
                foreach (var (id, _) in Partes(fight, regla))
                    if (!logrados.Contains(id))
                        await RomperUnoAsync(stream, fight, id, "ce que demande le défi n'est jamais arrivé");
        }

        // ─── What a spell invalidated, and the rule that judges it alone ─────────

        /// <summary>
        /// A rule marked <c>ignora_2877</c> in the JSON judges its challenge alone: the boss's script
        /// would break it with nobody at fault (502: its mask "g,P" reaches every ally; 505: its trigger
        /// has no delay, and the state it looks for only comes at the end of that first turn). The
        /// delays of the other scripts are the engine's, which holds a delayed trigger back.
        /// </summary>
        private static void OlvidarLoQueJuzgaSuRegla(FightInstance fight)
        {
            fight.ChallengesInvalidated.RemoveWhere(id =>
            {
                foreach (var parte in PartesDe(id))
                    if (parte.Ignora2877) return true;
                return false;
            });
        }

        // ─── Helpers ─────────────────────────────────────────────────────────────

        private static bool EnUnGlifo(FightInstance fight, Fighter quien, int[] hechizos, bool salvoElSuyo = false)
        {
            foreach (var glifo in fight.Glifos)
            {
                if (!Esta(hechizos, glifo.Hechizo) || !glifo.Cubre(quien.CellId)) continue;
                if (salvoElSuyo && glifo.Dueno == quien.Id) continue;
                return true;
            }
            return false;
        }

        private static bool HayUnoEnEstado(FightInstance fight, int[] monstruos, int[] estados)
        {
            foreach (var uno in fight.Rojo)
                if (uno != null && uno.IsAlive && Esta(monstruos, uno.MonsterId)
                    && (estados.Length == 0 || TieneAlgunEstado(uno, estados))) return true;
            return false;
        }

        private static List<Fighter> PersonajesVivos(FightInstance fight)
        {
            var salida = new List<Fighter>();
            foreach (var uno in fight.Azul)
                if (uno != null && uno.IsAlive && Juzgado(uno)) salida.Add(uno);
            return salida;
        }

        private static List<Fighter> VivosDeEsos(FightInstance fight, int[] monstruos)
        {
            var salida = new List<Fighter>();
            foreach (var uno in fight.Rojo)
                if (uno != null && uno.IsAlive && !uno.EsIlusion && Esta(monstruos, uno.MonsterId)) salida.Add(uno);
            return salida;
        }

        /// <summary>One of those, with the fight's die, and the client shows him (kwm).</summary>
        private static async Task SenalarUnoAsync(NetworkStream stream, FightInstance fight, int id, List<Fighter> entre)
        {
            var n = DeGuion(fight);
            n.Senalado.Remove(id);
            if (entre.Count == 0) return;
            var elegido = entre.Count == 1 ? entre[0] : entre[fight.Dado.Entre(0, entre.Count)];
            n.Senalado[id] = elegido.Id;
            await SenalarAsync(stream, fight, id, elegido);
        }

        private static void LosQueSobreviven(FightInstance fight)
        {
            var n = DeGuion(fight);
            foreach (var (id, _) in Partes(fight, "sobrevivir_al_estado"))
            {
                foreach (var uno in fight.Azul)
                    if (uno != null && n.Pendientes.Remove((id, uno.Id)) && uno.IsAlive)
                        DePropios(fight).Logrados.Add(id);
            }
        }

        /// <summary>
        /// 1094, 1095: the summon has to fall by an ally. When the boss's lotus ends first, his script
        /// takes it off the board, and that death does not go through the watcher: it is seen here.
        /// </summary>
        private static async Task RevisarLasInvocacionesAsync(NetworkStream stream, FightInstance fight)
        {
            var n = DeGuion(fight);
            foreach (var (id, parte) in Partes(fight, "invocacion_rematada_por_aliado"))
            {
                foreach (var lista in new[] { fight.Azul, fight.Rojo })
                    foreach (var uno in lista)
                        if (uno != null && uno.EsInvocado && Esta(parte.Monstruos, uno.MonsterId)) n.PorRematar.Add((id, uno.Id));

                foreach (var (reto, quien) in n.PorRematar)
                {
                    if (reto != id || n.Hechos.Contains((id, quien)) || fight.Buscar(quien)?.IsAlive == true) continue;
                    await RomperUnoAsync(stream, fight, id, "l'invocation a disparu avant qu'un allié l'achève");
                    break;
                }
            }
        }
    }
}
