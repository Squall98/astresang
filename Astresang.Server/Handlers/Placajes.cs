using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using static Astresang.Server.Network.NetworkEnvelope;
using static Astresang.Protocol.NetworkMessage;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    // Una parte de FightHandler (clase parcial). El placaje: what leaving an enemy's side costs,
    // and the triggers CT and T that go with it. D1a-26. The sums are in World.Fights.Placaje.
    public static partial class FightHandler
    {
        /// <summary>The setting, off until it is decided to change every fight (see ReglagesDuJeu).</summary>
        internal static bool TacleAllume => Reglages.ReglagesServeur.Booleen("combat.tacle");

        /// <summary>A path goes on past a cell that tackles, paying again there (D1b-131, see Placaje).</summary>
        internal static bool TacleCheminContinue
        {
            get
            {
                try { return Reglages.ReglagesServeur.Booleen(ReglagesTacle.CheminContinue); }
                catch { return true; }
            }
        }

        /// <summary>Each enemy's share capped at 1 before the product (D1a-68, see Placaje).</summary>
        internal static bool TaclePlafonne
        {
            get
            {
                try { return Reglages.ReglagesServeur.Booleen(ReglagesTacle.PlafondParTacleur); }
                catch { return true; }
            }
        }

        /// <summary>What a fighter dodges and tackles with now: his sheet and his rows.</summary>
        internal static int HuidaDe(FightInstance fight, Fighter quien)
            => quien.Otra(Placaje.Huida) + quien.Buffs.De(Placaje.Huida, fight.RoundNumber);

        internal static int BloqueoDe(FightInstance fight, Fighter quien)
            => quien.Otra(Placaje.Bloqueo) + quien.Buffs.De(Placaje.Bloqueo, fight.RoundNumber);

        /// <summary>A monster's tackle and dodge: a tenth of its agility, as a character's.</summary>
        private static void PonerElPlacajeDelBicho(Fighter bicho)
        {
            if (!TacleAllume) return;
            bicho.Otras[Placaje.Huida] = bicho.Agility / 10;
            bicho.Otras[Placaje.Bloqueo] = bicho.Agility / 10;
        }

        private static readonly ConcurrentDictionary<int, bool> _plantillasQuePlacan = new();

        /// <summary>
        /// Whether a monster's template tackles: the value-128 bit of its m_flags, next to
        /// canPlay's 64. Off on 358 of 5,134: the bombs, the totems, the trees, the walls.
        /// </summary>
        private static bool SuPlantillaPlaca(int plantilla)
        {
            if (plantilla == 0) return true;
            return _plantillasQuePlacan.GetOrAdd(plantilla, id =>
            {
                try
                {
                    using var connection = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = "SELECT Data FROM MonsterTemplates WHERE Id = $id;";
                    command.Parameters.AddWithValue("$id", id);
                    if (command.ExecuteScalar() is not string data) return true;
                    using var doc = JsonDocument.Parse(data);
                    return !doc.RootElement.TryGetProperty("m_flags", out var flags)
                           || !flags.TryGetInt64(out long bits) || (bits & 128) != 0;
                }
                catch (Exception)
                {
                    return true;
                }
            });
        }

        /// <summary>
        /// Who tackles: his template's flag, no state against it, and not invisible -- the devblog
        /// "tacle déterministe": the invisible cannot tackle and always get away (D1a-68).
        /// </summary>
        internal static bool PuedePlacar(Fighter quien)
            => SuPlantillaPlaca(quien.MonsterId) && !SpellStates.KeepsFromTackling(quien) && !quien.Buffs.Invisible;

        /// <summary>
        /// A walk through whoever tackles, as the client previews it (D1b-131): leaving a cell next
        /// to enemies costs, out of what is left then, and the path goes on as long as MP are left.
        /// The stretches before the last are walked here, tackle by tackle; the last one is given
        /// back to the caller, who walks it. Nothing to walk: less than two cells.
        /// </summary>
        internal static async Task<List<int>> PasarElPlacajeAsync(NetworkStream stream, FightInstance fight,
                                                                  Fighter quien, List<int> camino)
        {
            if (!TacleAllume || NadieLePlaca(quien)) return camino;
            bool plafonner = TaclePlafonne;
            bool continua = TacleCheminContinue;
            var turno = fight.CurrentFighter;
            var estado = fight.State;
            var resto = camino;

            while (true)
            {
                int salida = resto[0];
                int pmAlSalir = quien.CurrentMP;
                bool pagado = false;
                if (!NadieLePlaca(quien))
                {
                    var perdida = LoQueCuesta(fight, quien, salida, quien.CurrentMP, plafonner);
                    if (perdida.Alguna)
                    {
                        await PagarElPlacajeAsync(stream, fight, quien, salida, perdida);
                        pagado = true;
                    }
                }

                // What the tackle set off may have killed him or moved him, ended his turn or the
                // fight, or put somebody on the way: the walk is over then (relecture D1b-131).
                if (quien.CurrentMP <= 0 || NoSePuedeSeguir(salida))
                {
                    var nada = pagado ? SinPasos(pmAlSalir) : new List<int>();
                    await CerrarSiAcabaAsync();
                    return nada;
                }

                int quedan = quien.CurrentMP, andados = 0;
                int pasos = Placaje.PasosHastaElPlacaje(resto, quedan, celda =>
                {
                    andados++;
                    return !NadieLePlaca(quien)
                           && LoQueCuesta(fight, quien, celda, quedan - andados, plafonner).Alguna;
                });
                if (pasos == resto.Count - 1) return resto;

                var tramo = resto.GetRange(0, pasos + 1);
                // Out of MP there, or the old rule (setting off): the walk ends on that cell.
                if (!continua || pasos >= quedan) return tramo;

                await AndarElTramoAsync(stream, fight, quien, tramo);
                resto = resto.GetRange(pasos, resto.Count - pasos);

                // What he walked on may have done the same. That stretch is in the journal already,
                // and nothing more was paid: there is no other gesture to note.
                if (NoSePuedeSeguir(resto[0]))
                {
                    await CerrarSiAcabaAsync();
                    return new List<int>();
                }
            }

            // The last enemy gone on the way, him still standing: WalkAsync only looks when he
            // dies, so the fight is closed here (waves included, by the usual end).
            async Task CerrarSiAcabaAsync()
            {
                if (quien.IsAlive && fight.State == Astresang.World.Fights.FightState.Ongoing
                    && (!fight.SigueVivo(FightInstance.Azules) || !fight.SigueVivo(FightInstance.Rojos)))
                    await CheckFightOverAsync(stream, fight);
            }

            bool NoSePuedeSeguir(int celda)
                => !quien.IsAlive || quien.CellId != celda || fight.CurrentFighter != turno || fight.State != estado
                   || !fight.SigueVivo(FightInstance.Azules) || !fight.SigueVivo(FightInstance.Rojos)
                   || resto.Skip(1).Any(c => fight.Todos.Any(f => f != null && f != quien && f.IsAlive && f.CellId == c));

            // A walk that goes nowhere still cost him: the journal notes the gesture asked for,
            // or the replay bench has nothing to give the engine for that cost. Cut to the MP he
            // had on leaving: the bench gives it back as a new walk, which asks for no more steps
            // than that before paying the same tackle (relecture D1b-131).
            List<int> SinPasos(int pm)
            {
                int hasta = Math.Min(resto.Count, Math.Max(1, pm) + 1);
                FightEvents.AvisarCamina(fight, quien, resto.GetRange(0, hasta));
                return new List<int>();
            }
        }

        /// <summary>The invisible, the states that say so and whoever is under control are never tackled.</summary>
        private static bool NadieLePlaca(Fighter quien)
            => SpellStates.KeepsFromBeingTackled(quien) || EstSousControle(quien) || quien.Buffs.Invisible;

        /// <summary>What leaving a cell costs with the AP in hand and that many MP left.</summary>
        private static Placaje.Perdida LoQueCuesta(FightInstance fight, Fighter quien, int celda, int pm, bool plafonner)
        {
            var alrededor = Placaje.Quienes(fight, quien, celda, PuedePlacar);
            return alrededor.Count == 0
                ? default
                : Placaje.Calcular(quien.CurrentAP, pm, HuidaDe(fight, quien),
                                   alrededor.Select(f => BloqueoDe(fight, f)), plafonner);
        }

        /// <summary>A tackle paid: the announcement, the points, CT on those who tackle and T on him.</summary>
        private static async Task PagarElPlacajeAsync(NetworkStream stream, FightInstance fight, Fighter quien,
                                                      int salida, Placaje.Perdida perdida)
        {
            var placadores = Placaje.Quienes(fight, quien, salida, PuedePlacar);
            quien.CurrentAP -= perdida.PA;
            quien.CurrentMP -= perdida.PM;
            // A loss that fails the Nómada. The Zombi does not see it: it counts the cells walked,
            // through the fight's bus (D1a-60), and a tackle walks none.
            fight.TackledThisTurn = true;

            Program.LogDebug($"[Combat] {quien.Id} est taclé par {string.Join(", ", placadores.Select(p => p.Id))} : " +
                             $"perd {perdida.PA} PA et {perdida.PM} PM, il lui reste {quien.CurrentAP} et {quien.CurrentMP}.");

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(quien.Id, Network.FightProtocol.WalkSequence)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildTackled(quien.Id, placadores.Select(p => p.Id))));
            if (perdida.PA > 0)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildPointsLost(quien.Id, Network.FightProtocol.ActionPointsLost, quien.Id, perdida.PA)));
                await FichaATodosAsync(fight, quien.Id, (ActionPointsCharacteristic, (long)quien.CurrentAP, 0L, 0L));
            }
            if (perdida.PM > 0)
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildPointsLost(quien.Id, Network.FightProtocol.MovementPointsLost, quien.Id, perdida.PM)));
                await FichaATodosAsync(fight, quien.Id, (MovementPointsCharacteristic, (long)quien.CurrentMP, 0L, 0L));
            }
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id, Network.FightProtocol.WalkSequence)));

            var antes = fight.TriggeringAttacker;
            foreach (var placador in placadores)
            {
                fight.TriggeringAttacker = quien;
                await DispararAsync(stream, fight, placador, EffectEngine.AlPlacar);
            }
            fight.TriggeringAttacker = placadores[0];
            await DispararAsync(stream, fight, quien, EffectEngine.AlSerPlacado);
            fight.TriggeringAttacker = antes;
        }

        /// <summary>
        /// A stretch walked up to a cell that tackles: a walk like any other, with what WalkAsync
        /// does on arrival (the steps' hooks, the walls, what lies on the ground there).
        /// </summary>
        private static async Task AndarElTramoAsync(NetworkStream stream, FightInstance fight, Fighter quien, List<int> tramo)
        {
            int pasos = tramo.Count - 1;
            quien.CurrentMP -= pasos;
            quien.MoverA(tramo[pasos]);
            FightEvents.AvisarCamina(fight, quien, tramo);
            CarriedFollows(fight, quien);

            Program.LogDebug($"[Combat] {quien.Id} marche jusqu'à la case {tramo[pasos]} avant un tacle : {pasos} pas, " +
                             $"il lui reste {quien.CurrentMP} PM.");

            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(quien.Id, Network.FightProtocol.WalkSequence)));
            await ATodosAsync(fight, ConnectionProtocol.BuildActorMoved(
                quien.Id, tramo.ConvertAll(celda => (long)celda), FacingOf(fight, quien)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildAction(quien.Id, Network.FightProtocol.Walked,
                                                  Network.FightProtocol.Spent(quien.Id, pasos),
                                                  Network.FightProtocol.PointsDetail)));
            var cuenta = StatisticsBehind(fight, quien);
            if (cuenta != null) cuenta.MovementPointsSpent += pasos;
            await FichaATodosAsync(fight, quien.Id, (MovementPointsCharacteristic, (long)quien.CurrentMP, 0L, 0L));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), quien.Id, Network.FightProtocol.WalkSequence)));

            for (int paso = 0; paso < pasos; paso++)
                await EngancheAsync(stream, fight, quien, EffectEngine.AlAndar);

            await WalkThroughTheWallsAsync(stream, fight, quien, tramo);
            if (!quien.IsAlive) return;
            await ReconciliarLosMurosAsync(stream, fight);
            await DispararLosGlifosAsync(stream, fight, quien, alPisar: true, skipWalls: true);
        }
    }

    /// <summary>The tackle's settings: each enemy's share capped at 1 (D1a-68), the path that goes on (D1b-131).</summary>
    internal sealed class ReglagesTacle : Reglages.IDeclareReglages
    {
        public const string PlafondParTacleur = "combat.tacle_plafond_par_tacleur";
        public const string CheminContinue = "combat.tacle_chemin_continue";

        public IEnumerable<Reglages.Reglage> Declarer()
        {
            yield return Reglages.Reglage.OuiNon(PlafondParTacleur, "Combat",
                "Tacle à plusieurs : un ennemi qui ne pourrait pas tacler seul (fuite largement au-dessus de son tacle) " +
                "n'aide pas à fuir les autres. Coupé : les parts de chaque ennemi se multiplient telles quelles, " +
                "et un ennemi faible au contact réduit la perte due à un ennemi fort.", true);
            yield return Reglages.Reglage.OuiNon(CheminContinue, "Combat",
                "Tacle en chemin : un déplacement qui passe au contact continue, en payant le tacle à chaque case quittée, " +
                "comme l'annonce l'aperçu du jeu (officiel : allumé). Coupé : le déplacement s'arrête à la première case qui tacle.", true);
        }
    }
}
