using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.World.Fights;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Los retos de guion de jefe que esperaban una señal del motor (étape D1b-53): desplazado y por
    /// quién (empujón o tirón, teletransporte, cambio de sitio), entrar en un estado, una
    /// resurrección, una oleada que llega. Las señales llegan por el bus (<see cref="FightEvents.SaltaPor"/>,
    /// <see cref="FightEvents.Resucita"/>, <see cref="FightEvents.LlegaOleada"/>,
    /// <see cref="FightEvents.RetiraPuntos"/>); el bus no espera, así que lo que rompen se apunta y
    /// se anuncia en el juicio siguiente (lanzamiento, fin de turno, fin), como los «no quites
    /// puntos» de D1a-62. Las reglas y sus números vienen de <c>datos/defis_boss.json</c>.
    /// </summary>
    public static partial class ChallengeWatcher
    {
        /// <summary>Lo que se apunta de las señales en un combate.</summary>
        internal sealed class Senales
        {
            /// <summary>Desplazamientos de cada enemigo desde que empezó su último turno.</summary>
            public readonly Dictionary<long, int> DesplazadoDesdeSuTurno = new();
            /// <summary>Quién ha sido desplazado (empujado o atraído) en esta ronda.</summary>
            public readonly HashSet<long> EmpujadosEnLaRonda = new();
            /// <summary>Los enemigos que han desplazado a un aliado y aún no han sido desplazados por uno.</summary>
            public readonly HashSet<long> DebenSerDesplazados = new();
            /// <summary>(quien desplaza, enemigo desplazado) en el turno de quien desplaza.</summary>
            public readonly HashSet<(long, long)> DesplazadosEsteTurno = new();
            /// <summary>Quien ha cambiado de sitio con el jefe, y la ronda en la que tiene que haber caído.</summary>
            public readonly Dictionary<long, int> PlazoParaCaer = new();
            /// <summary>Los enemigos que han cambiado de sitio con un aliado desde su último turno.</summary>
            public readonly HashSet<long> IntercambiadosDesdeSuTurno = new();
            /// <summary>Los enemigos que ya han jugado un turno.</summary>
            public readonly HashSet<long> YaJugaron = new();
            /// <summary>Cuántas veces ha resucitado cada uno.</summary>
            public readonly Dictionary<long, int> Resurrecciones = new();
            /// <summary>Los estados en los que ha entrado cada uno.</summary>
            public readonly Dictionary<long, HashSet<int>> EstadosVistos = new();
        }

        /// <summary>De qué sorte de desplazamiento habla un disparador; null si no es uno.</summary>
        internal static string? TipoDeDesplazamiento(string disparador) => disparador switch
        {
            EffectEngine.AlSerEmpujado => "empuje",            // empujón y tirón
            EffectEngine.AlSerTeletransportado => "teletransporte",
            EffectEngine.AlCambiarDeSitio => "intercambio",
            _ => null,
        };

        /// <summary>
        /// Por qué se rompe un «sin desplazar», tal como sale en el diario: el tipo con su palabra francesa
        /// (<c>datos/mots_du_journal.json</c>, «empuje» → «poussée»), no con el nombre interno (D1b-109).
        /// </summary>
        internal static string LineaDesplazado(Fighter quien, string tipo, Fighter? autor)
            => $"{quien.Name} déplacé ({Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.Deplacement, tipo)}) " +
               $"par {autor?.Name ?? "personne"}";

        /// <summary>El estado de un disparador <c>EON&lt;n&gt;</c>; 0 si no es uno.</summary>
        internal static int EstadoQueEntra(string disparador)
            => disparador.StartsWith("EON", StringComparison.Ordinal)
               && int.TryParse(disparador.AsSpan(3), out int estado) ? estado : 0;

        /// <summary>¿El que sufre es del bando que pide la regla? «aliados»: los personajes; si no, los enemigos sin invocaciones.</summary>
        private static bool EsDelBando(ParteJefe parte, Fighter quien)
            => parte.Bando == "aliados" ? Juzgado(quien)
               : parte.Bando == "todos" ? !quien.EsIlusion
               : quien.TeamId != 0 && !quien.EsInvocado && !quien.EsIlusion;

        /// <summary>¿Lo hace quien pide la regla? «aliados»: el bando azul, invocaciones incluidas; «enemigos»; si no, cualquiera.</summary>
        private static bool LoHace(ParteJefe parte, Fighter? autor)
            => parte.Autor switch
            {
                "aliados" => autor != null && autor.TeamId == 0,
                "enemigos" => autor != null && autor.TeamId != 0,
                _ => true,
            };

        private static bool EsDeLosTipos(ParteJefe parte, string tipo)
            => parte.Tipos.Length == 0 || Array.IndexOf(parte.Tipos, tipo) >= 0;

        private static bool TieneAlgunEstado(Fighter quien, int[] estados)
        {
            foreach (int e in estados) if (quien.Buffs.TieneEstado(e)) return true;
            return false;
        }

        private static void Apuntar(FightInstance fight, int id, string porque) => De(fight).PorRomper.TryAdd(id, porque);

        // ─── Lo que llega por el bus ─────────────────────────────────────────────

        /// <summary>Un disparador de un lanzamiento: un desplazamiento o un estado que se pone.</summary>
        internal static void AlSaltarPor(FightInstance fight, Fighter quien, string disparador, Fighter fuente)
        {
            if (fight == null || quien == null || string.IsNullOrEmpty(disparador) || !Alguno(fight) || !HayPartes(fight)) return;
            string? tipo = TipoDeDesplazamiento(disparador);
            if (tipo != null) AlDesplazar(fight, quien, tipo, fuente);
            int estado = EstadoQueEntra(disparador);
            if (estado != 0) AlEntrarEnEstado(fight, quien, estado, fuente);
        }

        private static void AlDesplazar(FightInstance fight, Fighter quien, string tipo, Fighter? autor)
        {
            var s = DeJefes(fight).Senales;
            bool enemigo = quien.TeamId != 0 && !quien.EsInvocado && !quien.EsIlusion;
            bool porAliado = autor != null && autor.TeamId == 0;

            if (enemigo)
            {
                s.DesplazadoDesdeSuTurno[quien.Id] = s.DesplazadoDesdeSuTurno.TryGetValue(quien.Id, out int n) ? n + 1 : 1;
                if (tipo == "empuje") s.EmpujadosEnLaRonda.Add(quien.Id);
                if (porAliado) s.DebenSerDesplazados.Remove(quien.Id);
                if (porAliado && autor!.Id == De(fight).Turno) s.DesplazadosEsteTurno.Add((autor.Id, quien.Id));
            }

            if (tipo == "intercambio" && autor != null && autor.Id != quien.Id)
            {
                // Un cambio de sitio: el lanzador y el otro reciben los dos el aviso, con el lanzador de fuente.
                if (enemigo && porAliado) s.IntercambiadosDesdeSuTurno.Add(quien.Id);
                if (Juzgado(quien) && autor.TeamId != 0) s.IntercambiadosDesdeSuTurno.Add(autor.Id);
            }

            if (Juzgado(quien) && autor != null && autor.TeamId != 0 && !autor.EsInvocado && autor.Id != quien.Id)
            {
                foreach (var (_, parte) in Partes(fight, "desplazar_al_que_desplaza"))
                    if (EsDeLosTipos(parte, tipo)) s.DebenSerDesplazados.Add(autor.Id);
            }

            foreach (var (id, parte) in Partes(fight, "sin_desplazar"))
            {
                if (!EsDeLosTipos(parte, tipo) || !EsDelBando(parte, quien) || !LoHace(parte, autor)) continue;
                if (parte.Monstruos.Length > 0 && !parte.EsDeLosMonstruos(quien)) continue;
                if (parte.Estados.Length > 0 && !TieneAlgunEstado(quien, parte.Estados)) continue;
                Apuntar(fight, id, LineaDesplazado(quien, tipo, autor));
            }

            foreach (var (id, parte) in Partes(fight, "desplazado_max_entre_turnos"))
            {
                if (enemigo && EsDeLosTipos(parte, tipo) && s.DesplazadoDesdeSuTurno[quien.Id] > Math.Max(1, parte.Max))
                    Apuntar(fight, id, $"{quien.Name} déplacé {s.DesplazadoDesdeSuTurno[quien.Id]} fois entre deux de ses tours");
            }

            // El jefe cambia de sitio con uno de los suyos: a ése hay que tumbarlo en menos de N rondas.
            if (tipo == "intercambio" && autor != null && autor.TeamId != 0 && quien.TeamId == autor.TeamId && autor.Id != quien.Id)
            {
                foreach (var (_, parte) in Partes(fight, "matar_tras_intercambio"))
                    if (parte.EsDeLosMonstruos(autor)) s.PlazoParaCaer[quien.Id] = fight.RoundNumber + Math.Max(1, parte.Turno);
            }
        }

        private static void AlEntrarEnEstado(FightInstance fight, Fighter quien, int estado, Fighter? autor)
        {
            var s = DeJefes(fight).Senales;
            if (!s.EstadosVistos.TryGetValue(quien.Id, out var vistos)) s.EstadosVistos[quien.Id] = vistos = new HashSet<int>();
            vistos.Add(estado);

            foreach (var (id, parte) in Partes(fight, "estado_prohibido"))
            {
                if (Array.IndexOf(parte.Estados, estado) < 0 || !EsDelBando(parte, quien) || !LoHace(parte, autor)) continue;
                if (parte.Monstruos.Length > 0 && !parte.EsDeLosMonstruos(quien)) continue;
                if (Esta(parte.Excepto, quien.MonsterId)) continue;   // D1b-124 (1052, 1086, 1087, 2086)
                if (parte.Mientras.Length > 0 && !SinCaerTodavia(fight, parte.Mientras)) continue;
                Apuntar(fight, id, $"{quien.Name} entre dans l'état {estado}");
            }
        }

        /// <summary>D1b-124: "before X dies": X is standing and has not fallen once (a revived one has).</summary>
        private static bool SinCaerTodavia(FightInstance fight, int[] monstruos)
        {
            if (!HayMonstruoVivo(fight, monstruos)) return false;
            foreach (int m in monstruos) if (DePropios(fight).MonstruosCaidos.Contains(m)) return false;
            return true;
        }

        /// <summary>Alguien vuelve a la vida.</summary>
        internal static void AlResucitar(FightInstance fight, Fighter quien, Fighter porQuien)
        {
            if (fight == null || quien == null || !Alguno(fight) || !HayPartes(fight)) return;
            var s = DeJefes(fight).Senales;
            int veces = s.Resurrecciones[quien.Id] = s.Resurrecciones.TryGetValue(quien.Id, out int n) ? n + 1 : 1;
            foreach (var (id, parte) in Partes(fight, "resurrecciones_max"))
            {
                if (EsDelBando(parte, quien) && veces > Math.Max(0, parte.Max))
                    Apuntar(fight, id, $"{quien.Name} ressuscite pour la {veces}e fois");
            }
        }

        /// <summary>Va a entrar una oleada: lo que tenía que haber caído antes.</summary>
        internal static void AlLlegarOleada(FightInstance fight, int numero)
        {
            if (fight == null || !Alguno(fight) || !HayPartes(fight)) return;

            foreach (var (id, _) in Partes(fight, "oleada_limpia"))
            {
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || uno.EsInvocado || uno.EsIlusion) continue;
                    Apuntar(fight, id, $"arrivée de la vague {numero} avec {uno.Name} toujours debout");
                    break;
                }
            }

            foreach (var (id, parte) in Partes(fight, "monstruo_antes_de_oleada"))
            {
                if (numero < Math.Max(2, parte.Oleada) || parte.Monstruos.Length == 0) continue;
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || uno.EsInvocado || !parte.EsDeLosMonstruos(uno)) continue;
                    Apuntar(fight, id, $"arrivée de la vague {numero} avec {uno.Name} toujours debout");
                    break;
                }
            }
        }

        /// <summary>PA, PM o alcance quitados por el bando azul a un enemigo.</summary>
        internal static void SenalesAlRetirarPuntos(FightInstance fight, RetiroDePuntos retiro)
        {
            if (fight == null || !Alguno(fight) || !HayPartes(fight)) return;
            var autor = fight.Buscar(retiro.Autor);
            var victima = fight.Buscar(retiro.Quien);
            if (autor == null || victima == null || autor.TeamId != 0 || victima.TeamId == 0) return;
            foreach (var (id, parte) in Partes(fight, "sin_retirar_puntos"))
            {
                if (parte.Caracteristicas.Length > 0 && Array.IndexOf(parte.Caracteristicas, retiro.Caracteristica) < 0) continue;
                Apuntar(fight, id, $"{autor.Name} retire {retiro.Cuanto} (caractéristique {retiro.Caracteristica}) à {victima.Name}");
            }
        }

        // ─── Lo que se juzga en los avisos del combate ───────────────────────────

        /// <summary>Empieza ronda: el que tenía que haber sido empujado en la anterior; el que tenía que haber caído.</summary>
        private static async Task SenalesRondaAsync(NetworkStream stream, FightInstance fight)
        {
            if (!Alguno(fight) || !HayPartes(fight)) return;
            var s = DeJefes(fight).Senales;
            int anterior = fight.RoundNumber - 1;

            foreach (var (id, parte) in Partes(fight, "desplazado_cada_ronda"))
            {
                if (anterior < Math.Max(1, parte.DesdeTurno)) continue;
                foreach (var uno in fight.Rojo)
                {
                    if (uno == null || !uno.IsAlive || uno.EsInvocado || !parte.EsDeLosMonstruos(uno)) continue;
                    if (!s.EmpujadosEnLaRonda.Contains(uno.Id))
                    {
                        await RomperUnoAsync(stream, fight, id, $"{uno.Name} n'a été ni poussé ni attiré à la ronde {anterior}");
                        break;
                    }
                }
            }
            s.EmpujadosEnLaRonda.Clear();

            foreach (var (id, _) in Partes(fight, "matar_tras_intercambio"))
            {
                foreach (var (quien, ronda) in new List<KeyValuePair<long, int>>(s.PlazoParaCaer))
                {
                    var uno = fight.Buscar(quien);
                    if (uno == null || !uno.IsAlive) { s.PlazoParaCaer.Remove(quien); continue; }
                    if (fight.RoundNumber < ronda) continue;
                    await RomperUnoAsync(stream, fight, id, $"{uno.Name} toujours debout deux tours après avoir échangé de place avec le boss");
                    s.PlazoParaCaer.Remove(quien);
                    break;
                }
            }
        }

        /// <summary>Empieza el turno de un enemigo: lo que tenía que pasarle desde su turno anterior.</summary>
        private static async Task SenalesInicioTurnoEnemigoAsync(NetworkStream stream, FightInstance fight, Fighter enemigo)
        {
            if (enemigo.EsInvocado || enemigo.EsIlusion) return;
            var s = DeJefes(fight).Senales;
            await RomperLosApuntadosAsync(stream, fight);

            if (s.DebenSerDesplazados.Remove(enemigo.Id))
            {
                foreach (var (id, _) in Partes(fight, "desplazar_al_que_desplaza"))
                    await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} rejoue sans que personne ne l'ait déplacé");
            }

            if (s.YaJugaron.Contains(enemigo.Id) && !s.IntercambiadosDesdeSuTurno.Contains(enemigo.Id))
            {
                foreach (var (id, parte) in Partes(fight, "intercambio_entre_sus_turnos"))
                    if (parte.Monstruos.Length == 0 || HayMonstruoVivo(fight, parte.Monstruos))
                        await RomperUnoAsync(stream, fight, id, $"{enemigo.Name} rejoue sans avoir échangé de place avec un allié");
            }

            s.YaJugaron.Add(enemigo.Id);
            s.IntercambiadosDesdeSuTurno.Remove(enemigo.Id);
            s.DesplazadoDesdeSuTurno.Remove(enemigo.Id);
        }

        /// <summary>El bando azul le quita vida a un enemigo: ¿estaba desplazado?, ¿lo había desplazado él este turno?</summary>
        private static async Task SenalesDanoAsync(NetworkStream stream, FightInstance fight, Fighter quien, Fighter quienPega)
        {
            if (quien.EsInvocado || quien.EsIlusion) return;
            var s = DeJefes(fight).Senales;

            foreach (var (id, _) in Partes(fight, "desplazado_antes_de_dano"))
                if (!s.DesplazadoDesdeSuTurno.ContainsKey(quien.Id))
                    await RomperUnoAsync(stream, fight, id, $"{quien.Name} perd de la vie sans avoir été déplacé");

            foreach (var (id, _) in Partes(fight, "sin_dano_tras_desplazar"))
                if (s.DesplazadosEsteTurno.Contains((quienPega.Id, quien.Id)))
                    await RomperUnoAsync(stream, fight, id, $"{quienPega.Name} frappe {quien.Name} après l'avoir déplacé pendant son tour");
        }

        private static void SenalesMuerte(FightInstance fight, Fighter victima)
            => DeJefes(fight).Senales.PlazoParaCaer.Remove(victima.Id);

        /// <summary>Al final, ganado: cada personaje tenía que haber entrado en el estado.</summary>
        private static async Task SenalesAlFinalAsync(NetworkStream stream, FightInstance fight)
        {
            var s = DeJefes(fight).Senales;
            foreach (var (id, parte) in Partes(fight, "estado_obligatorio"))
            {
                foreach (var uno in fight.Azul)
                {
                    if (uno == null || !Juzgado(uno)) continue;
                    bool entro = false;
                    if (s.EstadosVistos.TryGetValue(uno.Id, out var vistos))
                        foreach (int e in parte.Estados) entro |= vistos.Contains(e);
                    if (entro) continue;
                    await RomperUnoAsync(stream, fight, id, $"{uno.Name} n'est jamais entré dans l'état demandé");
                    break;
                }
            }
        }
    }
}
