using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Recolectar: segar trigo, talar un fresno, pescar, minar.
    ///
    /// ─── El ciclo, medido en cuatro capturas ────────────────────────────────────────────────
    ///
    /// El cliente manda UN solo <c>iwo</c> y no vuelve a hablar. Todo lo demás lo pone el
    /// servidor, en dos tandas separadas por tres segundos exactos:
    ///
    ///   al momento   iwf  el recurso pasa a «en uso»
    ///                iwm  se vuelve a declarar con la habilidad ya no pulsable
    ///                iwn  arranca el gesto, con su duración
    ///   a los 3 s    iwi  se acabó el gesto
    ///                iua o ivj  el objeto: iua si es pila nueva, ivj si ya la tenías
    ///                iun  los pods
    ///                itn  cuánto se ha sacado
    ///                irq  la experiencia de oficio
    ///                iwf  el recurso queda agotado
    ///                iwm  y se declara por última vez, apagado
    ///
    /// Los tres segundos no son un número redondo elegido por nosotros: el <c>iwn</c> los manda
    /// en su campo 3 como 30 décimas, y el tiempo real entre ese mensaje y el <c>iwi</c> midió
    /// 2.987, 2.996, 2.999, 3.008, 3.038, 3.064 y 3.091 milisegundos en las siete recolecciones
    /// capturadas.
    ///
    /// ─── Cuánto se saca ─────────────────────────────────────────────────────────────────────
    ///
    /// Esto NO está en el cliente. Se buscó en skills.json (dieciséis campos, ninguno de
    /// cantidad), en InteractivesDataRoot (sólo id y nombre), en JobsDataRoot (cuatro campos) y en
    /// CollectablesDataRoot (que va de mascotas). Es regla de servidor, como el coste del zaap.
    ///
    /// Pero las capturas dejan seis medidas, y una regla sencilla las cuadra las seis:
    ///
    ///   Madera de fresno  nivel del recurso   1, oficio 200  ->  20, 17, 14
    ///   Lucio             nivel del recurso  80, oficio 200  ->  13, 12
    ///   Perca             nivel del recurso 120, oficio 200  ->   8
    ///   Trigo             nivel del recurso   1, oficio   1  ->   4
    ///
    ///   techo = max(4, 1 + (nivel del oficio − nivel del recurso) / 10)
    ///
    /// que da 20,9 · 13 · 9 · 4, y lo observado cae siempre entre el 70 % de ese techo y el techo.
    /// Así que se tira un número en ese margen. Sube con el nivel del oficio y baja con lo exigente
    /// que sea el recurso, que es lo que se ve en el juego.
    ///
    /// ─── Lo que hace falta para recolectar ──────────────────────────────────────────────────
    ///
    /// Nivel de oficio suficiente. Un pescador de nivel 10 no saca una perca, que pide 120, y aquí
    /// ni se le deja intentarlo: se le dice por el chat y no se toca el recurso. Los niveles suben
    /// solos recolectando, y al subir se sacan más unidades por la fórmula de arriba.
    /// </summary>
    public static class GatheringHandler
    {
        /// <summary>Lo que se saca como poco, en tanto por ciento del techo.</summary>
        private const int FloorPercent = 70;

        /// <summary>Suelo del techo: por debajo de esto no baja ni con un oficio recién empezado.</summary>
        private const int MinimumYield = 4;

        /// <summary>
        /// El azar de la cantidad. Va sembrado por personaje y elemento para que dos jugadores
        /// que siegan a la vez no saquen lo mismo, pero sin depender de un estático compartido.
        /// </summary>
        [ThreadStatic] private static Random? _random;

        private static Random Dice => _random ??= new Random();

        /// <summary>El techo de unidades para un oficio de este nivel sobre este recurso.</summary>
        public static int Ceiling(int jobLevel, int resourceLevel)
            => Math.Max(MinimumYield, 1 + (jobLevel - resourceLevel) / 10);

        /// <summary>Cuánto se saca esta vez.</summary>
        public static int Roll(int jobLevel, int resourceLevel)
        {
            int techo = Ceiling(jobLevel, resourceLevel);
            int suelo = Math.Max(1, techo * FloorPercent / 100);
            return Dice.Next(suelo, techo + 1);
        }

        /// <summary>
        /// El cliente ha clicado un recurso.
        ///
        /// El gesto dura tres segundos y durante ellos el jugador puede irse, así que la segunda
        /// tanda se manda desde una tarea aparte y comprueba antes que siga donde estaba. No se
        /// bloquea el hilo de red: bloquearlo dejaría al jugador sin poder ni andar.
        /// </summary>
        public static async Task GatherAsync(NetworkStream stream, int elementId, int skillId)
        {
            long mapId = SessionContext.State.MapId;
            if (!Resources.TryGet(mapId, elementId, out var resource))
            {
                Console.WriteLine($"[Métiers] Ressource inconnue : carte {mapId}, élément {elementId}.");
                return;
            }

            // El nivel ya lo ha filtrado el jss: un recurso que le queda grande le llega con la
            // habilidad apagada y el cliente ni deja clicarlo, igual que si estuviera agotado.
            // Esto es la red de seguridad por si llega un iwo de todas formas, y contesta con el
            // mensaje que el propio cliente tiene para esto —«No tienes el nivel de oficio
            // necesario»— y no con una línea de chat, que saldría por el canal general.
            int jobLevel = SessionContext.State.JobLevel(resource.JobId);
            if (jobLevel < resource.LevelMin)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(
                        InfoMessages.Warning, InfoMessages.JobLevelTooLow)));

                Console.WriteLine($"[Métiers] Métier {resource.JobId} niveau {jobLevel} n'atteint pas " +
                                  $"{resource.LevelMin} ; l'élément {elementId} n'est pas récolté. " +
                                  $"On lui dit : « {InfoMessages.Text(InfoMessages.Warning, InfoMessages.JobLevelTooLow)} »");
                return;
            }

            long characterId = SessionContext.State.CharacterId;

            // Una recolección a la vez (étape D1b-87): mientras dura el gesto de otra en este mapa,
            // el segundo iwo no coge nada. El juego oficial pone el segundo clic en cola y espera.
            if (!RecolteEnCours.Commencer(characterId, mapId, elementId, out var enCours))
            {
                Console.WriteLine($"[Métiers] {RecolteEnCours.Motif(elementId, mapId, enCours)}");
                return;
            }

            if (!Resources.TryHold(mapId, elementId))
            {
                RecolteEnCours.Finir(characterId, mapId, elementId);
                Console.WriteLine($"[Métiers] La ressource {elementId} de la carte {mapId} n'est pas disponible.");
                return;
            }

            int instance = Interactives.SkillInstanceOf(elementId);

            try
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iwf, ConnectionProtocol.BuildElementState(
                        resource.Cell, elementId, (int)ResourceState.Busy)));
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iwm, ConnectionProtocol.BuildElementRedeclared(
                        instance, skillId, elementId, resource.Type, usable: false)));
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildGatherStarted(
                        elementId, Resources.GatherTenths, skillId, characterId)));
            }
            catch
            {
                // La conexión se ha cortado antes de empezar: ni el recurso ni el personaje se quedan cogidos.
                Resources.Release(mapId, elementId);
                RecolteEnCours.Finir(characterId, mapId, elementId);
                throw;
            }

            var session = SessionContext.Current;
            _ = Task.Run(() => FinishAsync(session, stream, resource, skillId, instance, jobLevel, characterId));
        }

        /// <summary>
        /// El gesto se corta sin dar nada: el recurso se suelta y se le vuelve a declarar lleno y
        /// pulsable, para que el cliente no lo deje «en uso» para siempre.
        /// </summary>
        private static async Task CancelAsync(NetworkStream stream, Resources.Resource resource,
                                              int skillId, int instance)
        {
            Resources.Release(resource.MapId, resource.ElementId);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwf, ConnectionProtocol.BuildElementState(
                    resource.Cell, resource.ElementId, (int)ResourceState.Full)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwm, ConnectionProtocol.BuildElementRedeclared(
                    instance, skillId, resource.ElementId, resource.Type, usable: true)));
            Console.WriteLine($"[Métiers] Le joueur s'est éloigné de la ressource {resource.ElementId} " +
                              $"(case {SessionContext.State.CellId}) de la carte {resource.MapId} ; " +
                              "récolte annulée.");
        }

        /// <summary>
        /// Fin d'une récolte d'un métier sans expérience (étape D1a-75) : la ressource s'épuise comme
        /// les autres, sans isz ni irq.
        /// </summary>
        private static async Task TerminerSansExperienceAsync(NetworkStream stream, Resources.Resource resource,
                                                              int skillId, int instance, int cuantos)
        {
            Resources.Spend(resource.MapId, resource.ElementId);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwf, ConnectionProtocol.BuildElementState(
                    resource.Cell, resource.ElementId, (int)ResourceState.Depleted)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwm, ConnectionProtocol.BuildElementRedeclared(
                    instance, skillId, resource.ElementId, resource.Type, usable: false)));
            Console.WriteLine($"[Métiers] Métier {resource.JobId} : {cuantos} de {resource.ItemId}, " +
                              "+0 XP (métier sans expérience, inconnu de la liste du jeu), " +
                              $"carte {resource.MapId}.");
        }

        /// <summary>
        /// La récolte entre dans le sac (étape D1b-202) : la base, le sac en mémoire et le message du jeu, par la
        /// forme commune du butin (<see cref="Astresang.Objets.PilesAffichees.Suivre"/>). Avant, seule la base
        /// changeait : une ressource absente du sac ne s'affichait pas et l'atelier la disait manquante jusqu'à
        /// la reconnexion.
        /// </summary>
        internal static System.Collections.Generic.List<byte[]> EntrerAuSac(long characterId, int gid, int quantite)
        {
            var lignes = DatabaseManager.AddItemsToInventory(characterId,
                new System.Collections.Generic.Dictionary<int, int> { [gid] = quantite });
            return Ajouts.Objets.PilesAffichees.Suivre(lignes);
        }

        /// <summary>La segunda tanda, tres segundos después.</summary>
        private static async Task FinishAsync(GameSession session, NetworkStream stream,
                                              Resources.Resource resource, int skillId,
                                              int instance, int jobLevel, long perso)
        {
            try
            {
                await Task.Delay(Resources.GatherTenths * 100);

                using var _ = SessionContext.Push(session);

                // Si se ha ido del mapa, el recurso se suelta y no se le da nada: el cliente ya
                // no tiene ese elemento en pantalla y le llegarían mensajes de un sitio donde no
                // está.
                if (SessionContext.State.MapId != resource.MapId)
                {
                    Resources.Release(resource.MapId, resource.ElementId);
                    Console.WriteLine($"[Métiers] Le joueur a quitté la carte {resource.MapId} ; " +
                                      "récolte annulée.");
                    return;
                }

                // Se ha alejado durante el gesto: como en el juego oficial, no se recoge (étape D1b-81).
                if (!Astresang.Server.Securite.Controles.ControleRecolte.ToujoursAPortee(resource))
                {
                    await CancelAsync(stream, resource, skillId, instance);
                    return;
                }

                int cuantos = Roll(jobLevel, resource.LevelMin);
                long characterId = SessionContext.State.CharacterId;

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iwi, ConnectionProtocol.BuildGatherFinished(
                        resource.ElementId, skillId)));

                // Au sac de celui qui a récolté : base, sac en mémoire et jeu (étape D1b-202).
                foreach (var message in EntrerAuSac(characterId, resource.ItemId, cuantos))
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, message);

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(
                        0, Astresang.Server.Managers.PodsPersonnage.Max())));

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Itn, ConnectionProtocol.BuildGathered(
                        resource.ItemId, cuantos)));

                // Étape D1a-75 : un métier que le jeu ne connaît pas (le 1, « Base ») ne gagne ni
                // n'envoie d'expérience, sinon le client lève KeyNotFoundException sur l'irq.
                if (ReglagesRecolte.SansExperience(resource.JobId))
                {
                    await TerminerSansExperienceAsync(stream, resource, skillId, instance, cuantos);
                    return;
                }

                long antes = SessionContext.State.Jobs.TryGetValue(resource.JobId, out var progreso)
                    ? progreso.Experience : 0;
                bool subeNivel = SessionContext.State.AddJobExperience(
                    resource.JobId, JobExperience.PerGather, out long total, out int nivel);
                DatabaseManager.SaveJobExperience(characterId, resource.JobId, total);

                // The new level goes before the experience, as the wheat that took the farmer to
                // level 2 sends it: isz, then irq.
                if (subeNivel) await WorkshopHandler.SendLevelUpAsync(stream, resource.JobId, nivel);

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Irq, ConnectionProtocol.BuildJobExperience(
                        resource.JobId, JobExperience.Next(nivel), nivel,
                        JobExperience.Floor(nivel), total)));

                Resources.Spend(resource.MapId, resource.ElementId);

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iwf, ConnectionProtocol.BuildElementState(
                        resource.Cell, resource.ElementId, (int)ResourceState.Depleted)));
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iwm, ConnectionProtocol.BuildElementRedeclared(
                        instance, skillId, resource.ElementId, resource.Type, usable: false)));

                Console.WriteLine($"[Métiers] Métier {resource.JobId} : {cuantos} de {resource.ItemId}, " +
                                  $"+{total - antes} XP, niveau {nivel}" +
                                  (subeNivel ? " (monte !)" : "") + $", carte {resource.MapId}.");
            }
            catch (Exception ex)
            {
                Resources.Release(resource.MapId, resource.ElementId);
                Console.WriteLine($"[Métiers] Récolte interrompue : {ex.Message}");
            }
            finally
            {
                // Acabada, cancelada o cortada: el personaje puede lanzar la siguiente.
                RecolteEnCours.Finir(perso, resource.MapId, resource.ElementId);
            }
        }
    }

    /// <summary>
    /// Étape D1b-87 : une seule récolte à la fois par personnage. Tant que le geste d'une récolte
    /// n'est pas fini (récoltée, annulée parce qu'il s'est éloigné ou a quitté la carte), un 2e
    /// <c>iwo</c> ne prend rien. Une récolte restée sur une autre carte ne bloque pas : elle sera
    /// annulée à la fin de son geste (le joueur a changé de carte). Réglage
    /// <c>recolte.une_a_la_fois</c> (oui) ; le journal dit « ya está recolectando ».
    /// </summary>
    public static class RecolteEnCours
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, (long Carte, int Element)>
            _enCours = new();

        /// <summary>Le réglage ; sans service de réglages (tests, outils), la valeur de repli : oui.</summary>
        public static bool Active
        {
            get
            {
                try { return Astresang.Server.Reglages.ReglagesServeur.Booleen(ReglagesUneRecolte.UneALaFois); }
                catch { return ReglagesUneRecolte.ParDefaut; }
            }
        }

        /// <summary>
        /// Prend la place du personnage pour cette récolte. Faux s'il en a déjà une en cours sur
        /// la même carte (<paramref name="enCours"/> dit laquelle).
        /// </summary>
        public static bool Commencer(long perso, long carte, int element, out (long Carte, int Element) enCours)
        {
            enCours = default;
            if (!Active) return true;
            while (true)
            {
                if (_enCours.TryAdd(perso, (carte, element))) return true;
                if (!_enCours.TryGetValue(perso, out enCours)) continue;
                if (enCours.Carte == carte) return false;
                // Reste d'une récolte sur une carte quittée : elle ne compte plus.
                if (_enCours.TryUpdate(perso, (carte, element), enCours)) return true;
            }
        }

        /// <summary>Libère la place, seulement si c'est bien cette récolte qui la tient.</summary>
        public static void Finir(long perso, long carte, int element)
            => _enCours.TryRemove(new System.Collections.Generic.KeyValuePair<long, (long, int)>(perso, (carte, element)));

        public static bool EnCours(long perso) => _enCours.ContainsKey(perso);

        /// <summary>La ligne du journal d'un 2e clic refusé.</summary>
        public static string Motif(int element, long carte, (long Carte, int Element) enCours)
            => $"Le joueur récolte déjà l'élément {enCours.Element} de la carte {enCours.Carte} ; " +
               $"l'élément {element} de la carte {carte} n'est pas récolté (une récolte à la fois).";

        /// <summary>Pour les tests.</summary>
        internal static void Vider() => _enCours.Clear();
    }

    /// <summary>Réglage de l'étape D1b-87.</summary>
    internal sealed class ReglagesUneRecolte : Astresang.Server.Reglages.IDeclareReglages
    {
        public const string UneALaFois = "recolte.une_a_la_fois";
        public const bool ParDefaut = true;

        public System.Collections.Generic.IEnumerable<Astresang.Server.Reglages.Reglage> Declarer()
        {
            yield return Astresang.Server.Reglages.Reglage.OuiNon(UneALaFois, "Métiers",
                "Une seule récolte à la fois : pendant le geste d'une récolte, un clic sur une autre ressource de la carte ne la prend pas.",
                ParDefaut) with
            {
                Dangereux = v => v == "false",
                PourquoiDangereux = "sans ce réglage, un jeu modifié peut récolter toutes les ressources autour de lui en même temps",
            };
        }
    }
}
