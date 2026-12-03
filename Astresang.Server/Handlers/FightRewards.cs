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
    // Una parte de FightHandler (clase parcial, etapa D1a-05). El final del combate: quién gana, la pantalla de resultados de cada uno y lo que se cobra (experiencia, kamas, botín).
    // Las reglas de FightArchitectureTests valen para todas las partes.
    public static partial class FightHandler
    {
        private static async Task<bool> CheckFightOverAsync(NetworkStream stream, FightInstance fight,
                                                            int esperarAcuse = 0)
        {
            // What a quest's wave fight adds to who has won (D1a-35b).
            await ReglasDeFinDeQueteAsync(fight);

            bool alliesAlive = fight.SigueVivo(FightInstance.Azules);
            bool enemiesAlive = fight.SigueVivo(FightInstance.Rojos);

            // The Fin du rêve and a wave dungeon do not end with a wave: the next one comes in.
            if (alliesAlive && !enemiesAlive && await NextWaveAsync(stream, fight)) return false;

            if (alliesAlive && enemiesAlive) return false;

            // Si el golpe que lo ha terminado acaba de salir, no se le enseña el final hasta que el
            // cliente diga que ha tragado la secuencia; si no, se come las animaciones.
            if (esperarAcuse != 0)
            {
                fight.FinPendiente = esperarAcuse;
                Program.LogDebug($"[Combat] Combat fini, mais on attend que le client confirme l' " +
                                 $"action {esperarAcuse} avant d'afficher la fin.");
                return true;
            }

            await EndFightAsync(fight);
            return true;
        }

        /// <summary>Lo que se manda cuando el combate se acaba de verdad.</summary>
        private static async Task EndFightAsync(FightInstance fight)
        {
            // Quien gana es un hecho del combate; «he ganado yo» depende de en qué lado estabas.
            // Contra monstruos son lo mismo y por eso esto se escribio con un solo booleano, pero
            // en un desafio el perdedor tambien tiene que recibir su pantalla y su vuelta al mapa:
            // sin esto se quedaba plantado en la arena para siempre.
            bool azulGana = fight.SigueVivo(FightInstance.Azules);

            FightEvents.AvisarAcaba(fight, azulGana);

            await ACadaUnoAsync(fight, sesion =>
            {
                return TerminarParaUnoAsync(sesion.Stream, fight,
                                            fight.HaGanado(sesion.State.CharacterId), azulGana);
            });
        }

        /// <summary>Una línea de la lista de resultados.</summary>
        /// <remarks>
        /// La ficha —nivel, experiencia y botín— sólo se rellena para quien recibe la lista: es lo
        /// suyo y sale de su <c>GameState</c>. De los demás sólo se dice quién son y si ganaron,
        /// que es lo que el cliente necesita para pintar los dos bandos.
        /// </remarks>
        private static Network.FightProtocol.FightResult FinDe(
            Fighter fighter, bool gano, bool esQuienMira, long xpGained,
            Network.FightProtocol.Spoils spoils, bool gane)
        {
            // Un monstruo va sin ficha: solo quien es y si gano.
            if (fighter.IsMonster)
            {
                return new Network.FightProtocol.FightResult { Fighter = fighter.Id, Winner = gano };
            }

            // Una PERSONA lleva SIEMPRE su nivel, sea quien sea. En el jyg del koliseo real las
            // cuatro entradas -- las dos que ganan y las dos que pierden -- traen su bloque de
            // experiencia con su nivel dentro: 227, 354, 447...
            //
            // Aqui solo se rellenaba el de quien miraba, y el cliente entiende que una entrada sin
            // nivel es un monstruo. Como del rival no tenia monstruo que dibujar, en la pantalla de
            // fin de combate salia una interrogacion donde tenia que ir su retrato.
            if (!esQuienMira)
            {
                // La experiencia exacta del rival no la tenemos aqui -- la ficha de la base no la
                // guarda -- asi que va el suelo de su nivel, que es la unica cifra que no miente:
                // el minimo que hay que tener para estar en ese nivel. Su barra sale vacia, y eso
                // es cosmetico; lo que hacia falta era el NIVEL, que es lo que distingue a una
                // persona de un monstruo.
                int nivel = Math.Max(1, fighter.Level);
                return new Network.FightProtocol.FightResult
                {
                    Fighter = fighter.Id,
                    Winner = gano,
                    Level = nivel,
                    Xp = ExperienceTable.LevelFloor(nivel),
                };
            }

            return new Network.FightProtocol.FightResult
            {
                Fighter = fighter.Id,
                Winner = gano,
                Level = GameState.CharacterLevel,
                Xp = GameState.Experience,
                XpGained = xpGained,
                Spoils = gane ? spoils : null,
            };
        }

        /// <summary>El final del combate tal y como lo vive UNA de las personas que estaba dentro.</summary>
        /// <param name="gane">Si ganó quien recibe esto.</param>
        /// <param name="azulGana">Si ganó el equipo azul, que es lo que va en la lista de resultados.</param>
        private static async Task TerminarParaUnoAsync(NetworkStream stream, FightInstance fight,
                                                       bool gane, bool azulGana)
        {
            bool alliesAlive = gane;

            // Lo que se gana. La experiencia es la que declara cada monstruo en su ficha (gradeXp),
            // que es la misma que enseña el cliente al pasar el ratón por el grupo; no hay fórmula
            // inventada. Los kamas y los objetos, lo que suelte cada uno.
            bool won = alliesAlive;

            // Los retos, antes de todo lo del final: el servidor real manda sus kwl unas pocas
            // tramas por delante del jyg, y en una derrota los manda todos seguidos ahi mismo.
            // Lo que devuelve es el extra de los cumplidos, en tanto por ciento: uno de experiencia
            // y otro de botín, que en Astresang no valen lo mismo (S10.54, étape D1a-27).
            var retos = await ChallengeWatcher.FightEndedAsync(stream, fight, won);

            // Y el de la dificultad del sueño (étape D1a-44): el 50 % a 300 % que el cliente pinta
            // bajo el nombre del sueño no se aplicaba nunca. Se suma al de los retos, igual que
            // en el oficial se suman los bonus de experiencia y de botín.
            int extraDelSueno = ExtraDelSueno(fight.RoleplayMapId, GameState.CharacterId);

            // Y las misiones que pedian vencer a algo, por lo mismo: aqui es donde se sabe
            // que ha caido de verdad, y de eso no se fia uno del cliente.
            bool areneDAmes = fight.Reglas == FightRules.AreneDAmes;
            if (!areneDAmes || Reglages.ReglagesServeur.Booleen(Ajouts.Combat.AreneDAmes.CleProgression))
                await QuestWatcher.FightEndedAsync(stream, fight, won);

            // Y aqui se aplica. En el cable NO viaja desglosado: el porcentaje solo existe dentro
            // del ldd de la preparacion, y la cifra del final llega ya con el extra sumado. Se
            // revisaron los 68 jyg de las capturas y no hay ningun hueco donde quepa un desglose,
            // asi que es el servidor quien tiene que aplicarlo antes de mandar el numero.
            // Sin los invocados. La suma iba sobre TODO el bando contrario, y una invocación
            // entra en él con su nivel puesto: un monstruo que invoque estaba pagando kamas por
            // criaturas que él mismo se fabricaba durante el combate. La experiencia no lo
            // notaba porque un invocado no lleva XpReward, pero los kamas sí.
            // En un desafio no se gana nada: ni experiencia, ni kamas, ni objetos. Sin esto, el
            // ganador cobraba kamas por el nivel del rival como si fuera un monstruo.
            var quePagan = fight.Reglas.ReparteBotin
                ? fight.Rojo.Where(m => !m.EsInvocado).ToList()
                : new List<Fighter>();
            // Toda la cuenta sale de la única fórmula de cumul (Managers\Taux.cs, étape D1a-19). Por
            // monstruo y no sobre la suma: el bonus de un Éclipsé o un Ardent es de ése solo.
            var taux = new ContexteTaux
            {
                Niveau = GameState.CharacterLevel,
                Personnage = GameState.CharacterId,
                DefisXp = retos.Xp + extraDelSueno,
                DefisButin = retos.Butin + extraDelSueno,
                EnAreneDAmes = areneDAmes,
                BonusGroupeArene = fight.BonusGroupeArene,
            };
            // A varios, la parte de cada uno (étape D1b-07): el bonus de grupo oficial y el reparto
            // por nivel. Solo, la parte es exactamente 1 y no cambia nada.
            double parte = won ? ParteDeXp(fight, GameState.CharacterId) : 1.0;
            long xpGained = won ? quePagan.Sum(m => Ajouts.CombatsGroupe.CombatsGroupe.XpDeBase(
                RegistreTaux.Actuel.Appliquer(GainTaux.Xp, taux with { Monstre = m.MonsterId, Carte = fight.RoleplayMapId },
                                               m.XpReward), parte)) : 0;
            long kamas = won ? quePagan.Sum(m => RegistreTaux.Actuel.Appliquer(GainTaux.Kamas, taux, 10L + (m.Level * 5L))) : 0;
            var caidos = new List<byte[]>();
            var loot = won ? RollFightLoot(fight, taux, out caidos)
                           : new Dictionary<int, int>();
            // L'âme ne tombe pas comme un butin : elle se capture (étape D1b-120, DV.78).
            if (won && fight.Reglas.ReparteBotin && !areneDAmes) CapturerLesAmes(fight, loot, caidos);
            // La monture sauvage se capture avec un filet du sac (étape D1b-313).
            if (won && fight.Reglas.ReparteBotin && !areneDAmes) CapturerLesMontures(fight, loot, caidos);

            // El koliseo paga LO SUYO. No entra por lo de arriba porque enfrente no hay monstruos
            // de los que sacar experiencia, kamas ni tabla de botín: lo paga el koliseo por ganar,
            // y son kolichas y vitorichas. El que pierde no cobra nada, ni siquiera experiencia
            // — en el jyg de la captura su bloque va SIN el campo de lo ganado, no con un cero —.
            if (won && fight.Reglas.PagaElKoliseo)
            {
                xpGained = Managers.KoliseoRewards.Experiencia(GameState.CharacterLevel);
                kamas = Managers.KoliseoRewards.KamasPorVictoria;
                loot = Managers.KoliseoRewards.Botin();
                EntregarBotin(loot, out caidos);

                Program.LogDebug($"[Kolizéum] Victoire : {kamas} kamas, " +
                                 $"{Managers.KoliseoRewards.KolichasPorVictoria} kolicha(s), " +
                                 $"{Managers.KoliseoRewards.VitorichasPorVictoria} vitoricha(s) et " +
                                 $"{xpGained} d'expérience.");
            }

            if (taux.DefisXp > 0 || taux.DefisButin > 0)
            {
                Program.LogDebug($"[Défis] Les défis réussis ajoutent +{taux.DefisXp} % d'expérience et " +
                                 $"+{taux.DefisButin} % de butin : {xpGained} d'expérience et {kamas} kamas.");
            }

            // Lo que se cobra pasa por el bus antes de darlo: ahí meterán la mano los malus, el
            // familiar... Sin nadie escuchando sale lo mismo que entró.
            var reparto = FightEvents.Repartir(fight, GameState.CharacterId, won, xpGained, kamas);
            xpGained = reparto.Experiencia;
            kamas = reparto.Kamas;

            // Y los objetos de más que haya puesto quien escucha (la parte del botín de un
            // recaudador vencido, étape D1b-19): a la mochila y a la pantalla, como el resto.
            if (reparto.Objetos.Count > 0)
            {
                EntregarBotin(reparto.Objetos, out var deMas);
                caidos.AddRange(deMas);
                loot = new Dictionary<int, int>(loot);
                foreach (var kv in reparto.Objetos)
                    loot[kv.Key] = (loot.TryGetValue(kv.Key, out int ya) ? ya : 0) + kv.Value;
            }

            int nivelAntes = GameState.CharacterLevel;
            if (xpGained > 0) xpGained = await Managers.Experiencia.GanarAsync(stream, xpGained);
            if (kamas > 0) GameState.Kamas += kamas;
            if (xpGained > 0 || kamas > 0 || loot.Count > 0) DatabaseManager.SaveCurrentCharacter();

            var spoils = new Network.FightProtocol.Spoils { Kamas = kamas };
            foreach (var kv in loot) spoils.Items.Add((kv.Value, kv.Key));

            // Quien gano va en absoluto -- azul o rojo -- y no «yo o el otro»: la lista es la misma
            // para los dos clientes y cada uno se busca a si mismo dentro. Iba con «won», que es
            // del que mira, asi que en un desafio el perdedor recibia la lista con los ganadores
            // cambiados de sitio.
            // People and monsters, not summons: the real jyg of the Tymobot fight lists the
            // Rogue and the four monsters, and none of the eight bombs and bots he put out.
            var results = new List<Network.FightProtocol.FightResult>();
            long yo = GameState.CharacterId;
            foreach (var f in fight.Azul)
            {
                if (f.EsInvocado || f.EsIlusion) continue;
                results.Add(FinDe(f, azulGana, f.Id == yo, xpGained, spoils, gane));
            }
            foreach (var f in fight.Rojo)
            {
                if (f.EsInvocado || f.EsIlusion) continue;
                results.Add(FinDe(f, !azulGana, f.Id == yo, xpGained, spoils, gane));
            }

            int duration = (int)Math.Max(0, (DateTime.UtcNow - fight.StartedAt).TotalMilliseconds);
            ActivityJournal.Current.Write("fight.ended", SessionContext.Current.AccountId,
                GameState.CharacterId,
                new
                {
                    fightId = fight.FightId,
                    won,
                    durationMs = duration,
                    xp = xpGained,
                    kamas,
                    itemKinds = loot.Count,
                    itemQuantity = loot.Sum(item => item.Value),
                });

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kuf,
                Network.FightProtocol.BuildFightOver()));
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jyg,
                Network.FightProtocol.BuildFightResults(results, duration)));

            // His own numbers, and nobody else's: "kuf jyg jxo" in every capture.
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Jxo,
                Network.FightProtocol.BuildFightStatistics(yo, fight.StatisticsOf(yo),
                                                           EnemigosCaidos(fight, yo))));

            // Y AHORA SE LE DICE AL CLIENTE QUE LOS TIENE.
            //
            // Esto faltaba entero, y es la razón de que el botín se guardara bien y no se viera
            // por ningún lado: la pantalla de fin de combate lo pintaba —el jyg— pero nadie le
            // decía al cliente que esos objetos habían entrado en el inventario, así que no
            // aparecían hasta el siguiente login. Con la Astresang Coin se vio clarísimo: 73 unidades
            // en la base y ninguna en la mochila.
            //
            // El servidor real manda un iua por objeto. Medido en la mazmorra de los jalates:
            // cuatro iua de 17 bytes con f3{f1:63, f5{gid, cantidad, uid}}. El 63 es la mochila.
            //
            // D1b-99 (chasse aux iua) : un objeto que ya tenías sube su pila, y esa pila va con su total en
            // ivj; un iua sobre un uid que ya se ve SUMA su cantidad a la casilla (10 + 3 mostraba 23).
            foreach (var aviso in caidos)
                await WriteFrameAsync(stream, aviso);

            Program.LogDebug($"[Combat] Répartition : {xpGained} d'expérience (total {GameState.Experience}, " +
                             $"niveau {GameState.CharacterLevel}), {kamas} kamas et {loot.Count} sorte(s) d'objet.");

            // Los PV de después, antes de la ficha que los lleva (étape D1a-20): contra monstruos,
            // lo que quedara al ganar (con toda la vida si ha subido de nivel); al perder, el
            // porcentaje del réglage. El resto, ni los toca.
            if (fight.Reglas.ReparteBotin)
            {
                if (!won) VieJoueur.ApresDefaite(StatsHandler.GetPlayerMaxHp());
                else if (GameState.CharacterLevel == nivelAntes) VieJoueur.ApresVictoire(fight.Buscar(yo));
            }

            // La ficha del personaje otra vez, que si no el cliente se queda con la del COMBATE
            // puesta al volver al mapa: se salía con los puntos de acción que quedaran al terminar
            // —cuatro— y con la vida del combatiente.
            //
            // Y va por el opcode kub, que es la ficha de esta versión. Antes se mandaba por "kri",
            // y ése no existe: cero apariciones en las 295 capturas de todas las carpetas, contra
            // 672 de kub. O sea que el paquete salía de aquí y el cliente no lo recogía nunca, y
            // por eso el arreglo anterior no cambió nada.
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kub,
                ConnectionProtocol.BuildCharacteristics()));

            // El grupo que se acaba de matar desaparece del mapa, y en su sitio sale otro.
            //
            // Esto estaba escrito en SendFightEnd, que no lo llama nadie: sus tres llamadores
            // cuelgan de métodos que a su vez no llama nadie. El final que corre de verdad es éste,
            // y no borraba el grupo. En el registro se ve limpio: doce combates ganados y CERO
            // líneas de «removed from map», y el mismo grupo empezando tres combates seguidos
            // dentro de la misma ejecución. O sea que al volver al mapa el grupo muerto seguía
            // dibujado, con su mismo id, y se le podía volver a atacar: experiencia, kamas y botín
            // infinitos sobre el mismo grupo.
            // Una vez por combate: a varios, este final pasa por cada ganador, y el grupo se
            // reponía una vez por cabeza (étape D1b-07).
            if (won && fight.Reglas.BorraElGrupoAlGanar && !fight.GrupoRetirado)
            {
                fight.GrupoRetirado = true;
                long muerto = GameState.CurrentFightMobId;
                var grupoMuerto = MobSpawnManager.GetMobGroupById(muerto);
                MobSpawnManager.RemoveMobGroup(fight.RoleplayMapId, muerto);
                Program.LogDebug($"[Combat] Le groupe #{muerto} disparaît de la carte {fight.RoleplayMapId}.");

                // En una sala de sueño NO se repone: la sala se limpia y se queda limpia, que es
                // lo que hace que avanzar signifique algo. Reponerla dejaría al jugador peleando
                // la misma sala para siempre.
                if (!DreamHandler.SalaLimpiada(muerto, fight.RoleplayMapId))
                {
                    // A dungeon room comes back as itself -- its eight, its boss -- and not as a
                    // random group of the subarea, which could have the boss in it.
                    // Fuera, el grupo nuevo sale al cabo del tiempo del reglaje y con las reglas de
                    // los archimonstruos (étape D1a-44); la sala de mazmorra sigue reponiéndose ya.
                    if (DungeonManager.IsRoom(fight.RoleplayMapId))
                    {
                        var repuesto = MobSpawnManager.RecomposeDungeonRoom(fight.RoleplayMapId);
                        if (repuesto != null)
                        {
                            Program.LogDebug($"[Combat] Groupe #{repuesto.MobId} remis sur la case " +
                                             $"{repuesto.CellId} avec {repuesto.Members.Count} membre(s).");
                        }
                    }
                    else
                    {
                        MobSpawnManager.GrupoVencido(fight.RoleplayMapId, grupoMuerto);
                    }
                }
            }
            GameState.CurrentFightMobId = 0;

            // Y de vuelta al mapa de donde se salió, que el de arena es de instancia.
            long back = Network.SessionContext.State.RoleplayMapId != 0
                ? Network.SessionContext.State.RoleplayMapId
                : fight.RoleplayMapId;
            LeaveFight();

            // ¿Se peleaba dentro de una mazmorra? Entonces ganar mueve: a la sala siguiente, o
            // fuera si era la última. Se decide AQUÍ y no después de que esto termine, porque el
            // jru de abajo ya nombra un mapa y el cliente contesta a ése: un teletransporte
            // posterior se lo comería el kkr que llega de vuelta.
            //
            // Hay que tocar las dos cosas, `back` y el estado, porque `back` se leyó antes de que
            // LeaveFight() borrase el mapa de rol. Cambiar sólo una deja al cliente cargando un
            // mapa y al servidor creyendo que está en otro.
            if (alliesAlive && fight.Reglas.AvanzaDeSala)
            {
                var destination = FightEvents.DestinationApresVictoire(GameState.CharacterId, back);
                if (destination.Carte == 0)
                {
                    long enLaMazmorra = DungeonHandler.AfterAWinIn(back);
                    // La salle suivante est gardée ; le boss mort, plus rien (étape D1a-23).
                    if (enLaMazmorra != 0)
                    {
                        DungeonHandler.NoterLaVictoire(GameState.CharacterId, back, enLaMazmorra);
                        destination = new RetourDefaite.Lieu(enLaMazmorra,
                            MapManager.GetNearestWalkableCell(enLaMazmorra, TeleportHandler.MapCentre));
                    }
                }
                if (destination.Carte != 0 && destination.Carte != back && MapManager.GetMapInfo(destination.Carte) != null)
                {
                    back = destination.Carte;
                    Network.SessionContext.State.MapId = destination.Carte;
                    Network.SessionContext.State.CellId = destination.Case;
                    DatabaseManager.SaveCurrentCharacter();
                }
            }

            // Perder contra monstruos manda a la entrada de la mazmorra o al punto de guardado
            // (étape D1a-20, S4.8), y aquí por lo mismo que ganar: el jru de abajo nombra el mapa.
            if (!alliesAlive)
            {
                var retorno = RetourDefaite.Pour(fight);
                if (retorno.Carte != 0 && (retorno.Carte != back || areneDAmes))
                {
                    back = retorno.Carte;
                    Network.SessionContext.State.MapId = retorno.Carte;
                    Network.SessionContext.State.CellId = retorno.Case;
                }
            }
            if (fight.Reglas.ReparteBotin) DatabaseManager.SaveCurrentCharacter();

            // A fight in a dream's room decides the dream: won at its end, lost without an arena.
            // Decided here, before the jru below names the map, for the same reason as a dungeon.
            var (fueraDelSueno, casillaFuera, avisoDelSueno, suenoAcabado) = DreamHandler.AfterTheFight(fight, alliesAlive);
            if (fueraDelSueno != 0 && fueraDelSueno != back && MapManager.GetMapInfo(fueraDelSueno) != null)
            {
                back = fueraDelSueno;
                Network.SessionContext.State.MapId = fueraDelSueno;
                Network.SessionContext.State.CellId = casillaFuera > 0
                    ? casillaFuera
                    : MapManager.GetNearestWalkableCell(fueraDelSueno, TeleportHandler.MapCentre);
                DatabaseManager.SaveCurrentCharacter();
            }

            // Si esto era una sala de sueño, el estado ha cambiado —la sala está hecha y los
            // puntos han subido— y hay que decírselo antes de recargar el mapa, o la ventana
            // seguirá enseñando lo de antes hasta que se cambie de sala. Only then: any other
            // fight, with a dream left to be continued, put the dream's interface on the world.
            if (Managers.Dreams.IsDreamMap(fight.RoleplayMapId) && !suenoAcabado)
                await DreamHandler.RefrescarEstadoAsync(stream);
            if (suenoAcabado) { await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Ixg)); DreamHandler.MarkLeft(); }
            if (avisoDelSueno != null)
                await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(avisoDelSueno)));

            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kml));
            await WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kmp));

            // Regeneration begins again, right behind the roleplay context: "kml kmp ktz" in all
            // 143 captures of it. The world entry replays the captured one; here it is built.
            await WriteFrameAsync(stream, ConnectionProtocol.BuildRegenerationStarted(
                ConnectionProtocol.RegenerationRate));
            Network.SessionContext.State.RegenerationStartedUtc = DateTime.UtcNow;

            await WriteFrameAsync(stream, ConnectionProtocol.BuildLoadMap(back));
            await WriteFrameAsync(stream, ConnectionProtocol.BuildMapClock());

            Program.LogDebug($"[Combat] Fin du combat #{fight.FightId} : " +
                             $"{(alliesAlive ? "victoire" : "défaite")}. Retour sur la carte {back}.");
        }

        // Aqui habia un segundo Random —_lootRandom— sin candado, mientras el otro (_dado) si lo
        // llevaba. Random NO es seguro entre hilos: dos combates tirando a la vez no es que saquen
        // el mismo numero, es que dejan el estado interno hecho un lio y a partir de ahi devuelve
        // CEROS para siempre. Con el botin eso es un servidor donde no cae nada y nadie entiende
        // por que. Se quito y ahora las dos tiradas salen del mismo sitio, con su candado.

        /// <summary>
        /// Rolls the loot of every defeated monster and puts it into the inventory.
        ///
        /// Each monster has its own table in MonsterTemplates.drops, with one probability per
        /// grade. The red piwi chief, for instance, drops a red piwi feather at 100 %, sesame
        /// seeds at 18 % and a pouch of lemons at 3 %.
        ///
        /// La chance : voir <see cref="Managers.TirageButin.Chance"/> ; la prospection du joueur y entre, sauf sur les
        /// lignes « sans modificateur ». Les conditions : <see cref="Managers.ConditionsDuButin"/> (étape D1a-24).
        /// </summary>
        /// <summary>El bonus de experiencia y botín del sueño en curso, en %, si se pelea en uno.</summary>
        internal static int ExtraDelSueno(long mapa, long personaje)
        {
            if (!Managers.Dreams.IsDreamMap(mapa)) return 0;
            var sueno = Managers.Dreams.De(personaje);
            // El f8 que el cliente pinta (Bonus), que arranca en el de la dificultad.
            return sueno == null ? 0 : sueno.Bonus > 0 ? sueno.Bonus : Managers.Dreams.BonusOf(sueno.Dificultad);
        }

        /// <summary>
        /// La parte de la experiencia de los monstruos que le toca a este personaje (étape D1b-07):
        /// las personas de su bando que no se han ido, con la fórmula oficial de
        /// <see cref="Astresang.CombatsGroupe.CombatsGroupe.PartDeXp"/>. Solo, 1.
        /// </summary>
        internal static double ParteDeXp(FightInstance fight, long characterId)
        {
            if (!Ajouts.CombatsGroupe.CombatsGroupe.XpOfficielle) return 1.0;
            int bando = fight.EquipoDe(characterId);
            if (bando < 0) return 1.0;

            var personas = fight.Bando(bando)
                .Where(f => !f.IsMonster && !f.EsInvocado && !f.EsIlusion && !fight.Salidos.Contains(f.Id))
                .ToList();
            var yo = personas.FirstOrDefault(f => f.Id == characterId);
            if (yo == null || personas.Count <= 1) return 1.0;

            return Ajouts.CombatsGroupe.CombatsGroupe.PartDeXp(yo.Level, personas.Select(f => f.Level).ToList());
        }

        private static Dictionary<int, int> RollFightLoot(FightInstance fight, ContexteTaux taux,
                                                          out List<byte[]> caidos)
        {
            caidos = new List<byte[]>();
            var loot = new Dictionary<int, int>();

            bool conProspeccion = Reglages.ReglagesServeur.Booleen(ReglagesButin.CleProspection);
            bool conCondiciones = Reglages.ReglagesServeur.Booleen(ReglagesButin.CleConditions);
            int prospeccion = conProspeccion ? StatsHandler.GetPlayerProspecting() : StatsHandler.BaseProspecting;
            var enLaBolsa = new Dictionary<int, int>();
            foreach (var pieza in GameState.GetInventoryCopy())
            {
                enLaBolsa.TryGetValue(pieza.ItemId, out int llevaba);
                enLaBolsa[pieza.ItemId] = llevaba + pieza.Quantity;
            }

            // Los INVOCADOS no pagan. Entran en el bando del que los invoca con IsMonster
            // puesto, así que un monstruo que invoque metería a su criatura en este bucle: se
            // llevaría su propia tabla de botín y, con la moneda, sería una fábrica de dinero
            // que se abre sola. Se distinguen por el Invocador, que sólo tienen ellos.
            foreach (var monster in fight.Rojo.Where(m => m.IsMonster && !m.EsInvocado))
            {
                // La moneda del servidor. Cae SIEMPRE, sin tirar el dado: no es un objeto de la
                // tabla del monstruo, es lo que paga el combate. La cantidad sale del nivel, de
                // 25 en 25 (ver Managers.AstresangCoin). Cortada hasta la sesión de la tienda [MA.13].
                if (Managers.Vendors.MonnaieActive)
                {
                    int monedas = Managers.AstresangCoin.RewardFor(monster.Level);
                    loot.TryGetValue(Managers.AstresangCoin.TemplateId, out int llevadas);
                    loot[Managers.AstresangCoin.TemplateId] = llevadas + monedas;
                }

                // Las dos tablas del monstruo: la suya, con un porcentaje por grado, y la GLOBAL, donde
                // viven el equipo y el botín de las raids. En el botin los taux suben la PROBABILIDAD
                // de que caiga, no la cantidad: es una tirada por objeto y por monstruo.
                var faits = new FaitsDuJoueur(fight.RoleplayMapId, Managers.Dreams.IsBoss(monster.MonsterId),
                    enLaBolsa, loot) { IssuDUnePierreDAme = taux.EnAreneDAmes, Combattant = fight.Buscar(GameState.CharacterId) };
                var tabla = DatabaseManager.GetMonsterLoot(monster.MonsterId, monster.GradeIndex);
                var tirees = new List<string>();
                // Le monstre et la carte : un bonus de l'Almanax peut ne viser qu'eux (D1b-36).
                var tauxDuMonstre = taux with { Monstre = monster.MonsterId, Carte = fight.RoleplayMapId };
                Managers.TirageButin.Tirer(
                    tabla,
                    // Une clef de donjon ne tombe que par son propre tirage, plus bas (D1a-23).
                    drop => !Managers.ClefsDesMonstres.EstUneClef(drop.ObjectId)
                            && (string.IsNullOrWhiteSpace(drop.ReceiverCriterion)
                                || (conCondiciones && SeLoLleva(drop.ReceiverCriterion, faits))),
                    drop =>
                    {
                        double chance = Managers.TirageButin.Chance(RegistreTaux.Actuel, drop, tauxDuMonstre, prospeccion);
                        tirees.Add($"{drop.ObjectId}:{chance:0.###}%{(string.IsNullOrWhiteSpace(drop.ReceiverCriterion) ? "" : "c")}");
                        return chance;
                    },
                    TirarPorcentaje,
                    loot,
                    // Étape D1b-287 : une ligne d'altération (objet -1) qui tombe la pose au joueur.
                    drop => Ajouts.Alterations.ServiceAlterations.Butin(GameState.CharacterId, drop.AlterationId, monster.MonsterId));
                Program.LogDebug($"[Butin] Monstre {monster.MonsterId} grade {monster.GradeIndex}, prospection {prospeccion} : " +
                                 $"{tirees.Count} sur {tabla.Count} lignes tirées (c = avec condition) : {string.Join(" ", tirees)}");
            }

            // La clef de donjon (étape D1a-23, S4.13, MA.17) : un tirage pour ce joueur et ce combat,
            // 2 % + 0,5 % par monstre, 5 % au plus, hors taux de butin et bonus ; sur les monstres de
            // la sous-zone de l'entrée d'un donjon. Ce bout tourne une fois par joueur du combat.
            int clef = taux.EnAreneDAmes ? 0 : TirerUneClef(fight);
            if (clef != 0)
            {
                loot.TryGetValue(clef, out int q);
                loot[clef] = q + 1;
            }

            EntregarBotin(loot, out caidos);
            return loot;
        }

        /// <summary>
        /// La capture d'une monture sauvage par ce joueur (étape D1b-313, <see cref="Astresang.Montures.CaptureMontures"/>) :
        /// le filet du sac part d'abord ; chaque monture prise va à l'étable (au sac si l'étable est pleine ou la monture
        /// inconnue de l'élevage) et compte pour les succès « capturer » (HD).
        /// </summary>
        private static void CapturerLesMontures(FightInstance fight, Dictionary<int, int> loot, List<byte[]> caidos)
        {
            var regles = Ajouts.Montures.CaptureMontures.Actuelles;
            var joueur = fight.Buscar(GameState.CharacterId);
            if (regles == null || joueur == null) return;
            var vaincus = fight.Rojo.Where(f => f.IsMonster && !f.IsAlive && !f.EsInvocado).Select(f => f.MonsterId).ToList();
            var sac = SessionContext.State.EquipmentItems.Values.Where(i => !Managers.Equipment.IsWorn(i.Position)).ToList();
            var prise = regles.Capturer(vaincus, sac.Select(i => i.Template), TirarPorcentaje);
            if (prise == null) return;

            long perso = GameState.CharacterId;
            var filet = sac.Where(i => i.Template == prise.Filet).OrderBy(i => i.Uid).FirstOrDefault();
            if (filet == null || !DatabaseManager.DestroyCharacterItem(perso, filet.Uid, 1))
            {
                Program.LogDebug($"[Montures] Capture : le filet {prise.Filet} de {perso} n'est pas parti, aucune monture.");
                return;
            }
            bool entier = filet.Quantity <= 1;
            Managers.Equipment.Remove(filet.Uid, 1);
            caidos.Add(entier
                ? ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(filet.Uid))
                : Managers.Equipment.LeftOf(filet.Uid, filet.Quantity));

            var auSac = new Dictionary<int, int>();
            foreach (var monture in prise.Montures)
            {
                long? etable = Ajouts.Montures.ServiceMontures.CapturerALEtable(perso, monture.Objet, monture.Monstre);
                if (etable == null) auSac[monture.Objet] = auSac.GetValueOrDefault(monture.Objet) + 1;
                Ajouts.Succes.ServiceSucces.Capture(perso, monture.Objet);
                Console.WriteLine($"[Montures] Capture : le personnage {perso} capture la monture sauvage {monture.Monstre} " +
                                  $"(monture {monture.Objet}) avec le filet {prise.Filet} → " +
                                  (etable is long n ? $"étable, monture n° {n}." : "sac (étable pleine ou monture inconnue)."));
            }
            if (auSac.Count == 0) return;
            EntregarBotin(auSac, out var lignes);
            caidos.AddRange(lignes);
            foreach (var (objet, n) in auSac) loot[objet] = loot.GetValueOrDefault(objet) + n;
        }

        /// <summary>
        /// La capture d'âme de ce joueur (<see cref="Astresang.Combat.CaptureDAmes"/>) : la pierre part
        /// d'abord, l'âme n'entre qu'ensuite, et seulement si la pierre est partie.
        /// </summary>
        private static void CapturerLesAmes(FightInstance fight,
                                                       Dictionary<int, int> loot, List<byte[]> caidos)
        {
            var joueur = fight.Buscar(GameState.CharacterId);
            if (!Ajouts.Combat.CaptureDAmes.Cherche(joueur)) return;

            var sac = new Dictionary<int, int>();
            foreach (var piece in GameState.GetInventoryCopy())
            {
                sac.TryGetValue(piece.ItemId, out int deja);
                sac[piece.ItemId] = deja + piece.Quantity;
            }
            var (pierre, ames) = Ajouts.Combat.CaptureDAmes.Capturer(
                joueur, fight.Rojo,
                Managers.Equipment.WornOf(GameState.CharacterId).Select(p => p.Template),
                (condition, monstre) => SeLoLleva(condition, new FaitsDuJoueur(
                    fight.RoleplayMapId, Managers.Dreams.IsBoss(monstre.MonsterId), sac, loot)),
                TirarPorcentaje);
            if (pierre == null)
            {
                Program.LogDebug($"[Capture d'âme] {GameState.CharacterId} cherchait des âmes : rien de capturé " +
                                 "(pierre absente ou trop faible, ou aucune âme pour lui dans ce combat).");
                return;
            }
            // La pierre PORTÉE part, pas une pile du même modèle dans le sac (relecture croisée).
            var portee = SessionContext.State.EquipmentItems.Values
                .FirstOrDefault(i => i.Template == pierre.Value.Objet && Managers.Equipment.IsWorn(i.Position));
            if (portee == null
                || !DatabaseManager.DestroyCharacterItem(GameState.CharacterId, portee.Uid, 1))
            {
                Program.LogDebug($"[Capture d'âme] La pierre {pierre.Value.Objet} de {GameState.CharacterId} n'est pas partie : aucune âme.");
                return;
            }
            bool entiere = portee.Quantity <= 1;
            Managers.Equipment.Remove(portee.Uid, 1);
            // Dit au jeu avec les lignes du butin, par la même porte (FightArchitectureTests).
            caidos.Add(entiere
                ? ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(portee.Uid))
                : Managers.Equipment.LeftOf(portee.Uid, portee.Quantity));

            var gagnees = ames.ToDictionary(ame => ame, _ => 1);
            List<byte[]> lignes;
            try
            {
                int bonus = Ajouts.Etoiles.EtoilesGroupes.BonusEnCours(GameState.CharacterId);
                EntregarBotin(gagnees, out lignes, gid => Ajouts.Combat.AreneDAmes.EffetsCaptures(gid, bonus));
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException)
            {
                // L'âme n'a pas pu entrer : la pierre revient, rien n'est perdu (relecture croisée).
                Program.LogDebug($"[Capture d'âme] Âme de {GameState.CharacterId} pas livrée ({ex.Message}) : la pierre " +
                                 $"{pierre.Value.Objet} lui est rendue.");
                EntregarBotin(new Dictionary<int, int> { [pierre.Value.Objet] = 1 }, out var rendue);
                caidos.AddRange(rendue);
                return;
            }
            caidos.AddRange(lignes);
            foreach (int ame in ames)
            {
                loot.TryGetValue(ame, out int deja);
                loot[ame] = deja + 1;
            }
            Program.LogDebug($"[Capture d'âme] {GameState.CharacterId} capture {string.Join(", ", ames)} avec la pierre " +
                             $"{pierre.Value.Objet} (niveau {pierre.Value.NiveauMax} au plus).");
        }

        /// <summary>La clef gagnée par ce joueur dans ce combat, ou 0.</summary>
        private static int TirerUneClef(FightInstance fight)
        {
            var clefs = Managers.ClefsDesMonstres.DeLaZone(fight.RoleplayMapId);
            if (clefs.Count == 0) return 0;

            int monstres = fight.Rojo.Count(m => m.IsMonster && !m.EsInvocado);
            double chance = Managers.ClefsDesMonstres.Chance(monstres);
            double tirage = TirarPorcentaje();
            int clef = Managers.ClefsDesMonstres.Tirer(clefs, chance, tirage, TirarPorcentaje() / 100.0);
            Program.LogDebug($"[Donjon] Jet de clef : {monstres} monstre(s), {chance:0.#} %, " +
                             $"tiré {tirage:0.##}{(clef != 0 ? $" -> clef {clef}" : "")}.");
            return clef;
        }

        /// <summary>
        /// Si a este jugador le toca una fila de la tabla global, según el criterio que ella trae.
        /// </summary>
        /// <remarks>
        /// Lo que no se sabe NO cae, y eso es la mitad de por qué esto funciona. La fila de los
        /// fragmentos de anomalía la llevan casi todos los monstruos del juego con el criterio
        /// <c>(HA=50|HS=3383)&amp;Az=1&amp;Pm!28049666</c>, del que no sabemos contestar ni una
        /// letra: sale Desconocido, no cae, y el mundo entero sigue como estaba. Las de la raid no
        /// traen criterio ninguno, así que caen.
        /// </remarks>
        private static bool SeLoLleva(string criterion, Managers.IFaitsDuButin faits)
        {
            if (string.IsNullOrWhiteSpace(criterion)) return true;
            var deLaRaid = Managers.GuildRaidManager.ResolverFor(GameState.CharacterId);
            return Astresang.World.Content.Criterion.Met(criterion, c =>
            {
                var respuesta = deLaRaid(c);
                return respuesta != Astresang.World.Content.Answer.Unknown
                    ? respuesta
                    : Managers.ConditionsDuButin.Repondre(c, faits);
            });
        }

        /// <summary>Lo que una condición de botín pregunta, contestado desde la sesión de este jugador.</summary>
        private sealed class FaitsDuJoueur : Managers.IFaitsDuButin
        {
            private readonly Dictionary<int, int> _bolsa, _botin;
            private readonly Astresang.World.Quests.QuestLog? _quetes = Managers.Quests.Log;

            public FaitsDuJoueur(long carte, bool boss, Dictionary<int, int> bolsa, Dictionary<int, int> botin)
            {
                Carte = carte;
                MonstreBoss = boss;
                _bolsa = bolsa;
                _botin = botin;
            }

            public int Niveau => GameState.CharacterLevel;
            public bool IssuDUnePierreDAme { get; init; }
            public long Carte { get; }
            public int SousZone => DatabaseManager.SubAreaOfMap(Carte);
            public bool MonstreBoss { get; }

            public int Quantite(int objet)
            {
                _bolsa.TryGetValue(objet, out int enSac);
                _botin.TryGetValue(objet, out int gagne);
                return enSac + gagne;
            }

            public bool QueteFinie(int quete) => _quetes?.Finished(quete) ?? false;
            public bool QueteEnCours(int quete) => _quetes?.Active(quete) ?? false;
            public bool ObjectifFait(int objectif) => _quetes?.ObjectiveDone(objectif) ?? false;
            public bool ObjectifOuvert(int objectif) => _quetes?.ObjectiveOpen(objectif) ?? false;
            public bool SuccesObtenu(int succes) => Managers.Achievements.Log?.Has(succes) ?? false;
            public int NiveauMetier(int metier) => Network.SessionContext.State.JobLevel(metier);
            public bool ArmeDeChasse => StatsHandler.HasHuntingWeapon();

            /// <summary>Étape D1b-287 : son combattant, pour le critère HS (l'état qu'il porte à la fin du combat).</summary>
            public Fighter? Combattant { get; init; }
            public bool? AEtat(int etat) => Combattant?.Buffs.TieneEstado(etat);
        }

        /// <summary>
        /// Mete el botín en el inventario y deja las DOS vistas al día.
        /// </summary>
        /// <remarks>
        /// Estaba dentro de <see cref="RollFightLoot"/> y sale de ahí porque el koliseo paga lo
        /// suyo sin pasar por las tablas de los monstruos y necesita exactamente esto mismo. Que
        /// haya dos caminos que entregan objetos y sólo uno refresque las vistas es la forma
        /// conocida de que el botín se guarde bien en la base y el jugador no lo vea.
        ///
        /// Hay dos vistas del inventario: <c>GameState</c> es la del estado de sesión, y la que lee
        /// BuildInventory para armar el ivx es <c>Managers.Equipment</c>. Refrescar sólo la primera
        /// dejaba a la segunda con lo de antes hasta el siguiente login — 73 Astresang Coin en
        /// CharacterItems y ni una en la pantalla.
        ///
        /// De una vez y no de uno en uno: cada AddItemToInventory cargaba el inventario entero para
        /// ver si el objeto ya estaba, así que cinco objetos distintos eran cinco lecturas.
        /// </remarks>
        private static void EntregarBotin(Dictionary<int, int> loot, out List<byte[]> caidos,
                                          Func<int, string?>? effetsImposes = null)
        {
            var lineas = DatabaseManager.AddItemsToInventory(GameState.CharacterId, loot, effetsImposes);
            foreach (var kv in loot)
                Program.LogDebug($"[Combat] Butin : objet {kv.Key} x{kv.Value} ajouté à l'inventaire.");

            caidos = new List<byte[]>();
            if (loot.Count == 0) return;

            GameState.SetInventory(DatabaseManager.LoadInventory(GameState.CharacterId));

            // Las dos vistas al día y el aviso de cada línea, hecho AHORA: si la línea ya estaba en la
            // bolsa se sabe antes de meterla (D1b-99, Ajouts.Objets.PilesAffichees).
            caidos = Ajouts.Objets.PilesAffichees.Suivre(lineas);
        }
    }
}
