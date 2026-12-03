using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Astresang.Server.Network;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using static Astresang.Server.Network.NetworkEnvelope;
using static Astresang.Protocol.NetworkMessage;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    // Una parte de FightHandler (clase parcial, etapa D1a-05). Las oleadas: la siguiente tanda de monstruos que entra cuando cae la anterior (hoy, las del Fin del sueño).
    // Las reglas de FightArchitectureTests valen para todas las partes.
    public static partial class FightHandler
    {
        /// <summary>
        /// What goes as the look of a fighter who comes in mid-fight (a wave, an ally, a dream's wave): his
        /// bones, as on the map and at the fight's start. The client reads that number as bones
        /// («bone_N»): the monster's own number made it draw another monster, or nothing and throw
        /// (bone_8046, Breuil du Vénérable, recette D1b-28 ; D1b-96).
        /// </summary>
        internal static int AspectoDeLlegada(Fighter fighter)
            => fighter.LookBoneId > 0 ? fighter.LookBoneId : HuesoDelAspecto(null);

        // Comme pour une invocation ordinaire, le jwe et le jzu sont deux étapes de la
        // même séquence. Le client met le jzu de combat en file dans FightSequence.
        private static Task AnunciarLlegadaAsync(FightInstance fight, Fighter source, Fighter fighter)
            => DentroDeUnaSecuenciaAsync(fight, source, async () =>
            {
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildSummon(
                        source.Id, fighter.Id, fighter.CellId, FacingOf(fight, fighter),
                        AspectoDeLlegada(fighter), fighter.MonsterId, fighter.GradeIndex + 1, FullSheetOf(fighter))));
                await ReenviarLaListaAsync(fight);
            });

        /// <summary>
        /// The side is empty: the next wave, of a Fin du rêve or of a wave dungeon (D1a-31).
        /// False when there is none, and the fight is over.
        /// </summary>
        private static async Task<bool> NextWaveAsync(NetworkStream stream, FightInstance fight)
        {
            if (await NextDreamWaveAsync(stream, fight)) return true;
            var enCours = Vagues.De(fight.FightId);
            if (enCours == null) return false;
            int numero = Vagues.QuiArrive(enCours, fight.RoundNumber, videe: true);
            return numero > 0 && await DungeonWaveAsync(stream, fight, enCours, numero);
        }

        /// <summary>
        /// Le staff finit le combat (D1b-108, cahier 5.4 « le staff peut faire gagner un combat ») : plus
        /// aucune vague n'arrive, ni d'un donjon à vagues (ou d'un combat de quête à vagues), ni d'une Fin
        /// du rêve. Sans ça, l'arène vidée par <c>.gagner</c> faisait venir la vague suivante, et le
        /// combat ne finissait qu'après la dernière (défaut vu par le bot, D1a-82, Breuil du Vénérable).
        /// </summary>
        /// <returns>Le nombre de vagues de donjon qui ne viendront pas (0 s'il n'y en avait plus).</returns>
        internal static int AcabarLasOleadas(FightInstance fight, string porque)
        {
            int quedaban = 0;
            var enCours = Vagues.De(fight.FightId);
            if (enCours != null && !enCours.Finie)
            {
                quedaban = enCours.Donjon.Liste.Count - enCours.Prochaine + 1;
                Console.WriteLine($"[Vagues] {enCours.Donjon.Nom}, combat #{fight.FightId} : {porque}, " +
                                  $"les vagues {enCours.Prochaine} à {enCours.Donjon.Liste.Count} ne viennent pas.");
                enCours.Prochaine = enCours.Donjon.Liste.Count + 1;
            }
            DreamHandler.AcabarLasOleadas(fight, porque);
            return quedaban;
        }

        /// <summary>
        /// A wave dungeon's room (D1a-31): its first wave instead of the room's group -- the boss
        /// once and monsters of the wave's pool, <see cref="Vagues.Taille"/> of them -- and its
        /// waves counted from here. The same for a quest's wave fight (D1a-35), whose waves were
        /// set aside for this player when the quest launched it. Null anywhere else: the group as it is.
        /// </summary>
        private static List<MobSpawnManager.MobMember>? FirstDungeonWave(FightInstance fight, int players)
        {
            var donjon = Vagues.PrendreLePrevu(GameState.CharacterId) ?? Vagues.DeLaCarte(fight.RoleplayMapId);
            if (donjon == null) return null;
            var group = MobSpawnManager.ComposeOffMap(Vagues.Tirer(donjon, 1, players, fight.Dado.Derivado()));
            if (group == null || group.Members.Count == 0) return null;
            Vagues.Commencer(fight.FightId, donjon, players);
            return group.Members;
        }

        /// <summary>
        /// A quest's wave fight is on the board, before anybody sees it (D1a-35b): the first wave's life
        /// by the number of players, and the allies who start with the player. They take the next
        /// placement cells of the blue side, and the server plays them, as any monster outside a summon.
        /// </summary>
        internal static void AlEmpezarLasVagues(FightInstance fight)
        {
            var enCours = Vagues.De(fight.FightId);
            if (enCours == null) return;
            foreach (var monstruo in fight.Rojo) AjustarLaVida(monstruo, enCours);
            foreach (var present in enCours.Donjon.Presents) PonerPresente(fight, present);
            foreach (var aliado in enCours.Donjon.Allies.Where(a => a.Vague <= 1))
            {
                for (int i = 0; i < aliado.Nombre; i++)
                {
                    var nuevo = NuevoAliado(fight, aliado.Monstre, 0);
                    if (nuevo != null) fight.AddPlayer(nuevo);
                }
            }
        }

        /// <summary>
        /// Ce qui est sur le terrain dès le début, hors des vagues (D1b-159 : l'Autel de la Chasse du donjon
        /// 165). Du côté des monstres, à sa case de <c>saisies.json</c> (ou la libre la plus proche), avec
        /// son grade ; pas une invocation : il ne tombe pas avec la Déchireuse.
        /// </summary>
        private static void PonerPresente(FightInstance fight, Vagues.Present present)
        {
            var member = MobSpawnManager.ComposeOffMap(new[] { (present.Monstre, present.Grade) })?.Members.FirstOrDefault();
            if (member == null)
            {
                Console.WriteLine($"[Vagues] Présent {present.Monstre} inconnu : il ne vient pas.");
                return;
            }
            int cell = present.Case;
            if (cell < 0 || !PisableEnCombate(fight, cell) || Occupied(fight, cell))
                cell = CasillaLibreCerca(fight, cell >= 0 ? cell : fight.RedPlacementCells.FirstOrDefault());
            var fighter = BuildMonsterFighter(member, fight.SiguienteIdDeInvocado(), cell);
            fight.AddMonster(fighter);
            if (cell >= 0) fighter.CellId = cell;
            fighter.CasillaAlEmpezarCombate = fighter.CellId;
            Console.WriteLine($"[Vagues] {Vagues.De(fight.FightId)?.Donjon.Nom}, combat #{fight.FightId} : " +
                              $"{present.Monstre} posé en case {fighter.CellId} dès le début.");
        }

        /// <summary>The life a quest's monster has with this many players, when its guide says it changes.</summary>
        private static void AjustarLaVida(Fighter monstruo, Vagues.EnCours enCours)
        {
            double factor = Vagues.FacteurDePv(enCours.Donjon, enCours.Joueurs);
            if (factor == 1) return;
            monstruo.MaxHP = Math.Max(1, (int)(monstruo.MaxHP * factor));
            monstruo.CurrentHP = monstruo.MaxHP;
        }

        private static Fighter? NuevoAliado(FightInstance fight, int monstre, int cell)
        {
            // Its highest grade: Morora and Ralag have several, and the guides show them at the top one.
            var member = MobSpawnManager.ComposeOffMap(new[] { (monstre, int.MaxValue) })?.Members.FirstOrDefault();
            if (member == null)
            {
                Console.WriteLine($"[Vagues] Allié {monstre} inconnu : il ne vient pas.");
                return null;
            }
            return BuildMonsterFighter(member, fight.SiguienteIdDeInvocado(), cell);
        }

        /// <summary>The allies who come with this wave, announced as a summon of the first player.</summary>
        private static async Task<List<Fighter>> AliadosDeLaVagueAsync(FightInstance fight, Vagues.EnCours enCours, int numero)
        {
            var llegan = new List<Fighter>();
            var jugador = fight.Bando(FightInstance.Azules).Find(f => !f.IsMonster);
            if (numero <= 1 || jugador == null) return llegan;
            foreach (var aliado in enCours.Donjon.Allies.Where(a => a.Vague == numero))
            {
                for (int i = 0; i < aliado.Nombre; i++)
                {
                    int cell = fight.BluePlacementCells.Where(c => !Occupied(fight, c)).DefaultIfEmpty(-1).First();
                    if (cell < 0) cell = CasillaLibreCerca(fight, jugador.CellId);
                    if (cell < 0) continue;
                    var nuevo = NuevoAliado(fight, aliado.Monstre, cell);
                    if (nuevo == null) continue;
                    fight.JoinAlly(nuevo);
                    llegan.Add(nuevo);
                    await AnunciarLlegadaAsync(fight, jugador, nuevo);
                }
            }
            return llegan;
        }

        /// <summary>
        /// Who has won, for what a quest's wave fight adds (D1a-35b). The allies do not hold the fight
        /// for the player: he falls, or the ally whose death loses it falls, and his whole side has lost.
        /// And when every wave has come, those there is nothing to beat in (the invulnerable Individu)
        /// go with the last of the others.
        /// </summary>
        private static async Task ReglasDeFinDeQueteAsync(FightInstance fight)
        {
            var enCours = Vagues.De(fight.FightId);
            if (enCours == null) return;
            var plan = enCours.Donjon;

            var azules = fight.Bando(FightInstance.Azules);
            if (azules.Exists(f => f.IsMonster && !f.EsInvocado))
            {
                bool perdu = !azules.Exists(f => !f.IsMonster && f.IsAlive)
                             || azules.Exists(f => !f.IsAlive && f.IsMonster && plan.MortDefaite.Contains(f.MonsterId));
                if (perdu) await HacerCaerAsync(fight, azules.Where(f => f.IsAlive).ToList());
            }

            if (enCours.Finie && plan.NeComptentPas.Count > 0)
            {
                var quedan = fight.Rojo.Where(f => f.IsAlive).ToList();
                if (quedan.Count > 0 && quedan.All(f => f.EsInvocado || plan.NeComptentPas.Contains(f.MonsterId)))
                    await HacerCaerAsync(fight, quedan);
            }
        }

        /// <summary>They fall, as in a surrender: no blow, no reward of their own, the fight ends the usual way.</summary>
        private static async Task HacerCaerAsync(FightInstance fight, List<Fighter> caen)
        {
            if (caen.Count == 0) return;
            var author = (fight.CurrentFighter ?? caen[0]).Id;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jto,
                Network.FightProtocol.BuildSequenceStart(author, Network.FightProtocol.SurrenderSequence)));
            foreach (var cae in caen)
            {
                cae.CurrentHP = 0;
                await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                    Network.FightProtocol.BuildDeath(cae.Id, cae.Id)));
            }
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwi,
                Network.FightProtocol.BuildSequenceEnd(fight.SiguienteAccion(), author,
                                                       Network.FightProtocol.SurrenderSequence)));
        }

        /// <summary>
        /// A new round of a wave dungeon: those who came in invulnerable and have played their first
        /// turn are no longer, and the wave whose round it is comes in. True when the fight is over:
        /// the round a quest's fight is won by itself (D1a-35b).
        /// </summary>
        private static async Task<bool> DungeonWavesAtRoundAsync(NetworkStream stream, FightInstance fight)
        {
            var enCours = Vagues.De(fight.FightId);
            if (enCours == null) return false;

            if (enCours.Donjon.VictoireRonde > 0 && fight.RoundNumber >= enCours.Donjon.VictoireRonde)
            {
                Console.WriteLine($"[Vagues] {enCours.Donjon.Nom}, combat #{fight.FightId} : gagné de lui-même à la ronde {fight.RoundNumber}.");
                enCours.Prochaine = enCours.Donjon.Liste.Count + 1;
                PararElReloj(fight);
                await HacerCaerAsync(fight, fight.Rojo.Where(f => f.IsAlive).ToList());
                return await CheckFightOverAsync(stream, fight);
            }

            foreach (long id in Vagues.FinDeProtection(enCours, fight.RoundNumber))
            {
                bool connue = enCours.FilesDeProtection.Remove(id, out int fila);
                if (connue && fight.Buscar(id) is { } protege) await QuitarLaProteccionAsync(fight, protege, fila);
            }

            int numero = Vagues.QuiArrive(enCours, fight.RoundNumber, videe: !fight.SigueVivo(FightInstance.Rojos));
            if (numero > 0) await DungeonWaveAsync(stream, fight, enCours, numero);
            return false;
        }

        /// <summary>
        /// A wave of a dungeon on the board, the way a Fin du rêve's comes in: built as any fight
        /// builds its monsters, at the wave's share of their life, invulnerable until their first
        /// turn is over if the dungeon says so, and announced as a summon.
        /// </summary>
        private static async Task<bool> DungeonWaveAsync(NetworkStream stream, FightInstance fight,
                                                         Vagues.EnCours enCours, int numero)
        {
            var vague = enCours.Donjon.Liste[numero - 1];
            enCours.Prochaine = numero + 1;
            FightEvents.AvisarLlegaOleada(fight, numero);   // D1b-53 : los retos, antes de que entre nadie
            var group = MobSpawnManager.ComposeOffMap(Vagues.Tirer(enCours.Donjon, numero, enCours.Joueurs, fight.Dado.Derivado()));
            if (group == null || group.Members.Count == 0) return false;

            var source = fight.Rojo.LastOrDefault(f => f.IsAlive) ?? fight.Rojo.LastOrDefault();
            int joined = 0;
            foreach (var member in group.Members)
            {
                int cell = fight.RedPlacementCells.Where(c => !Occupied(fight, c)).DefaultIfEmpty(-1).First();
                if (cell < 0) cell = CasillaLibreCerca(fight, source?.CellId ?? fight.RedPlacementCells.FirstOrDefault());
                if (cell < 0) break;

                var monster = BuildMonsterFighter(member, fight.SiguienteIdDeInvocado(), cell);
                if (vague.PvPourcent != 100)
                {
                    monster.MaxHP = Math.Max(1, monster.MaxHP * vague.PvPourcent / 100);
                    monster.CurrentHP = monster.MaxHP;
                }
                AjustarLaVida(monster, enCours);
                fight.Join(monster);
                joined++;

                await AnunciarLlegadaAsync(fight, source ?? monster, monster);

                // After the summon: the client must know the fighter before it hears of his state.
                if (enCours.Donjon.InvulnerableALArrivee)
                {
                    enCours.FilesDeProtection[monster.Id] = await PonerLaProteccionAsync(fight, monster, source);
                    enCours.Proteges[monster.Id] = fight.RoundNumber;
                }
            }
            if (joined == 0) return false;
            var aliados = await AliadosDeLaVagueAsync(fight, enCours, numero);

            foreach (var recien in fight.Rojo.Skip(fight.Rojo.Count - joined).Concat(aliados).ToList())
            {
                recien.CasillaAlEmpezarCombate = recien.CellId;
                await LanzarLaConductaAsync(stream, fight, recien);
            }
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Lqn,
                ConnectionProtocol.BuildNotice(CommandTexts.Get("vague.arrivee", numero, enCours.Donjon.Liste.Count))));
            Console.WriteLine($"[Vagues] {enCours.Donjon.Nom}, combat #{fight.FightId} : vague {numero}/" +
                              $"{enCours.Donjon.Liste.Count} à la ronde {fight.RoundNumber}, {joined} monstre(s)" +
                              $"{(vague.PvPourcent != 100 ? $" à {vague.PvPourcent} % de PV" : "")}.");
            return true;
        }

        /// <summary>
        /// Invulnerable until his first turn is over (D1a-33): a real row, the way a Zombi's state
        /// goes on, so that the client shows it on the fighter too.
        /// </summary>
        /// <returns>The number of the row, the one to take off later and no other (D1b-57).</returns>
        private static async Task<int> PonerLaProteccionAsync(FightInstance fight, Fighter monster, Fighter? source)
        {
            long quien = source?.Id ?? monster.Id;
            var fila = monster.Buffs.Poner(new Astresang.World.Fights.Buff
            {
                EffectId = Astresang.World.Combat.EffectSupport.AddState, Estado = Vagues.EtatInvulnerable,
                Quien = quien, Disparador = Managers.EffectEngine.AlLanzar,
                CaducaEnRonda = -1, EmpiezaEnRonda = fight.RoundNumber,
            }, fight.SiguienteEmbrujo);
            monster.Buffs.PonerEstado(Vagues.EtatInvulnerable);
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jxm,
                Network.FightProtocol.BuildBuff(monster.Id, quien, fila.Numero,
                    Astresang.World.Combat.EffectSupport.AddState, 0, Vagues.EtatInvulnerable, 0, 0, 0,
                    Managers.EffectEngine.AlLanzar, -1, 0, 2)));
            return fila.Numero;
        }

        /// <summary>
        /// His first turn is over: the arrival's row comes off, gone and expired for the client. That
        /// row only (D1b-57): an Invulnerable his own mechanic put on him since (a Lotus) stays.
        /// </summary>
        private static async Task QuitarLaProteccionAsync(FightInstance fight, Fighter monster, int numero)
        {
            var fila = Vagues.QuitarLaProteccion(monster.Buffs, numero);
            if (fila == null) return;
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jya,
                Network.FightProtocol.BuildBuffGone(monster.Id, fila.Numero)));
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Jwe,
                Network.FightProtocol.BuildBuffExpired(monster.Id, fila.Numero)));
        }

        /// <summary>
        /// The next wave of a Fin du rêve, on the board: each of its monsters built as any fight
        /// builds them, brought to the wave's level, placed on a free defender cell, and announced
        /// the way a summon is -- the one way the client knows to take a fighter in mid-fight --
        /// in the name of the last of the wave that fell, with the fighter list in the same sequence.
        /// False when there is no next wave, and the fight is over.
        /// </summary>
        private static async Task<bool> NextDreamWaveAsync(NetworkStream stream, FightInstance fight)
        {
            var next = DreamHandler.NextWave(fight);
            if (next == null) return false;
            var (members, level, wave) = next.Value;

            var group = MobSpawnManager.ComposeOffMap(members);
            if (group == null || group.Members.Count == 0) return false;

            var fallen = fight.Rojo.LastOrDefault();
            int joined = 0;
            foreach (var member in group.Members)
            {
                int cell = fight.RedPlacementCells.Where(c => !Occupied(fight, c)).DefaultIfEmpty(-1).First();
                if (cell < 0) cell = CasillaLibreCerca(fight, fallen?.CellId ?? fight.RedPlacementCells.FirstOrDefault());
                if (cell < 0) break;

                var monster = BuildMonsterFighter(member, fight.SiguienteIdDeInvocado(), cell);
                Managers.Dreams.ScaleTo(monster, level);
                fight.Join(monster);
                joined++;

                await AnunciarLlegadaAsync(fight, fallen ?? monster, monster);
            }
            if (joined == 0) return false;

            // And their behaviour spells, now that the client knows them, as at a fight's start.
            foreach (var recien in fight.Rojo.Skip(fight.Rojo.Count - joined).ToList())
            {
                recien.CasillaAlEmpezarCombate = recien.CellId;
                await LanzarLaConductaAsync(stream, fight, recien);
            }
            await ATodosAsync(fight, ConnectionProtocol.Push(Op.Lqn,
                ConnectionProtocol.BuildNotice(CommandTexts.Get("dream.wave", wave, level))));
            Program.LogDebug($"[Songes] Vague {wave} : {joined} monstre(s) au niveau {level}.");
            return true;
        }
    }
}
