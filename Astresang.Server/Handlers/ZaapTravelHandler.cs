using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Usar un zaap.
    ///
    /// Leído de tres capturas reales —abrir la lista, viajar de Animatopia al Castillo de Amakna, y
    /// el zaapi de Bonta— y son dos pasos:
    ///
    ///   cliente  iwo { f1: uid de la habilidad, f2: elemento }   ha clicado el zaap
    ///   servidor iwn { f1: 1, f2: uid, f4: habilidad, f5: quién }  el elemento está en uso
    ///   servidor hjj { f2: mapa donde está, f3 (repetido): un destino }   la lista
    ///
    ///   cliente  hjc { f3: mapa de destino }                     ha elegido
    ///   servidor jru + el mapa entero + ivf con los kamas que quedan
    ///
    /// Cada destino del hjj es:
    ///
    ///   f1: el nivel de la zona     f2: lo que cuesta ir
    ///   f5: el mapa                 f6: la subzona
    ///
    /// El f6 se comprobó contra MapPositions en las veinticinco entradas de la captura y cuadra en
    /// todas. El destino donde uno ya está viaja sin f2, que es proto3 diciendo que cuesta cero.
    /// </summary>
    /// <remarks>
    /// Se llama ZaapTravelHandler y no ZaapHandler porque ese nombre ya está cogido: en
    /// Network vive el ZaapHandler del launcher, que no tiene nada que ver con esto —es el
    /// servicio Thrift que habla con el cliente antes de entrar al juego.
    /// </remarks>
    public static class ZaapTravelHandler
    {
        /// <summary>
        /// Lo que cuesta viajar, en kamas.
        ///
        /// El servidor real lo calcula por distancia —en la captura van de 170 a 1080 y los
        /// destinos lejanos son los caros— pero la fórmula exacta no está en ningún dato del
        /// cliente. Esta es nuestra, y hace lo mismo: cuesta más cuanto más lejos, con un suelo y
        /// un techo dentro del rango que se ve en la captura.
        /// </summary>
        private const int MinimumCost = 10;
        private const int MaximumCost = 1000;
        private const int CostPerStep = 10;

        /// <summary>El mapa del zaap que está abierto ahora mismo, para cobrar desde el sitio bueno.</summary>
        /// <summary>
        /// El cliente ha clicado el zaap. Se le contesta que el elemento está en uso y se le manda
        /// la lista de destinos.
        /// </summary>
        public static async Task OpenAsync(NetworkStream stream, Interactives.Element zaap, int skillId)
        {
            long here = Astresang.Server.Network.SessionContext.State.MapId;

            SessionContext.State.OpenZaapMapId = here;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    zaap.Id, skillId, Astresang.Server.Network.SessionContext.State.CharacterId)));

            // Desde un VESTIGIO no se va a los zaaps del mundo: sólo a las anomalías. Medido —el
            // hjj que contesta al vestigio de la Cuna de Alma trae dos entradas y las dos son
            // anomalías, mientras que el de un zaap normal trae cuarenta y ocho—. Tiene sentido:
            // un vestigio no es un zaap, es donde asoma una anomalía.
            bool vestige = Interactives.IsVestige(here, zaap);
            var destinations = vestige ? AnomalyDestinations(here) : Destinations(here);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hjj, ConnectionProtocol.BuildZaapList(
                    ZaapEnregistre(SessionContext.State.CarteSauvegarde, here, m => Interactives.WaypointOf(m) != null),
                    destinations)));

            Console.WriteLine($"[{(vestige ? "Vestige" : "Zaap")}] Ouvert sur la carte {here} : " +
                              $"{destinations.Count} destinations.");
        }

        /// <summary>
        /// Le f2 du hjj est le zaap ENREGISTRÉ du personnage, pas celui d'où la liste s'ouvre (docs/world.md, mesuré
        /// dans huit captures ; INV-329, étape D1b-132). Sans zaap enregistré : celui où il est, comme avant.
        /// </summary>
        internal static long ZaapEnregistre(long sauvegarde, long ici, Func<long, bool> aUnZaap)
            => sauvegarde > 0 && aUnZaap(sauvegarde) ? sauvegarde : ici;

        /// <summary>
        /// El botón de cerrar. El cliente manda un kla vacío y se queda esperando: la ventana no
        /// se cierra hasta que el servidor contesta.
        /// </summary>
        public static async Task CloseAsync(NetworkStream stream)
        {
            SessionContext.State.OpenZaapMapId = 0;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed()));
        }

        /// <summary>El cliente ha elegido destino. Se le cobra y se le lleva.</summary>
        public static async Task TravelAsync(NetworkStream stream, byte[] payload)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Hjc)) return;   // D1b-129b : hors de l'aiguillage
            byte[]? hjc = ConnectionProtocol.ReadPayload(payload, Op.Hjc);
            if (hjc == null) return;

            // El f2 dice de qué pestaña viene la elección, y de eso depende qué significa el f3:
            // para el zaap y el zaapi es el MAPA al que se va; para la anomalía es SU SUBZONA, que
            // es lo que la identifica. Medido: hjc { f2: 4, f3: 609 } contestado con un jru al
            // 196085762, que no es ningún mapa de la subzona 609.
            long chosen = 0;
            int kind = 0;
            foreach (var field in ProtoMessage.Parse(hjc).Fields)
            {
                if (field.WireType != 0) continue;
                if (field.FieldNumber == 2) kind = (int)field.VarIntValue;
                else if (field.FieldNumber == 3) chosen = field.VarIntValue;
            }
            if (chosen <= 0) return;

            // Sin ventana abierta aquí no se viaja, y en zaapi sólo dentro de la red (étape D1a-43).
            if (!Securite.Controles.ControleZaap.Accepte(kind == Zaapis.Kind, chosen)) return;

            long from = SessionContext.State.OpenZaapMapId != 0
                ? SessionContext.State.OpenZaapMapId
                : Astresang.Server.Network.SessionContext.State.MapId;

            long target;
            long cost;
            string what;

            if (kind == Anomalies.Kind)
            {
                if (!Anomalies.TryGet((int)chosen, out var anomaly))
                {
                    Console.WriteLine($"[Anomalies] Le client demande la sous-zone {chosen} qui n'est pas " +
                                      "dans la liste. Pas de voyage.");
                    await TextesRefus.DireAsync(stream, "zaap.indisponible");
                    return;
                }
                if (!RotationAnomalies.EstOuverte(anomaly.SubAreaId))
                {
                    Console.WriteLine($"[Anomalies] L'anomalie de la sous-zone {chosen} est fermée (rotation). Pas de voyage.");
                    await TextesRefus.DireAsync(stream, "zaap.indisponible");
                    return;
                }

                // Se cobra por dónde está el vestigio, no por dónde se acaba: en la captura los
                // seis costes de anomalía son idénticos a los del zaap normal a ese mismo mapa.
                target = Anomalies.ArrivalMap;
                cost = anomaly.MapId == from ? 0 : CostBetween(from, anomaly.MapId);
                what = $"anomalie « {anomaly.Name} » (sous-zone {anomaly.SubAreaId})";

                // D1b-273 : chaque anomalie mène à l'entrée du lieu de son gardien (content/anomalies/gardiens.json) ;
                // sans lien, la carte d'arrivée mesurée comme avant.
                var lieu = GardiensAnomalies.LieuDe(anomaly.SubAreaId);
                if (lieu != null && MapManager.GetMapInfo(lieu.Entree) != null)
                {
                    target = lieu.Entree;
                    what += $" vers « {lieu.Nom} », gardien {lieu.Gardien} en {lieu.Salle}";
                }
            }
            else if (kind == Zaapis.Kind)
            {
                // Un destino de zaapi NO está en la tabla de zaaps —son talleres y mercadillos— así
                // que aquí no se puede exigir un waypoint. Exigirlo era el fallo por el que el
                // viaje en zaapi no llevaba a ninguna parte.
                target = chosen;
                cost = Zaapis.Cost;
                what = $"zaapi vers la carte {target}";
            }
            else
            {
                target = chosen;
                var waypoint = Interactives.WaypointOf(target);
                if (waypoint == null)
                {
                    Console.WriteLine($"[Zaap] Le client demande à aller à {target}, qui n'a pas de zaap.");
                    await TextesRefus.DireAsync(stream, "zaap.indisponible");
                    return;
                }
                // Un zaap que le personnage n'a pas découvert ne se rejoint pas (étape D1b-39) : la
                // liste ne le propose pas, et un client qui le demanderait quand même est refusé.
                if (target != from && !Astresang.Server.Ajouts.Decouvertes.Decouvertes.ZaapConnu(
                        Astresang.Server.Network.SessionContext.State.CharacterId, target))
                {
                    Console.WriteLine($"[Zaap] Le zaap de {target} n'est pas découvert par ce personnage. No se viaja.");
                    await TextesRefus.DireAsync(stream, "zaap.non_decouvert");
                    return;
                }
                cost = CostBetween(from, target);
                what = $"zaap {waypoint.Id}";
            }

            if (MapManager.GetMapInfo(target) == null)
            {
                Console.WriteLine($"[Zaap] La carte {target} n'est pas dans les données du monde. Pas de voyage.");
                await TextesRefus.DireAsync(stream, "zaap.indisponible");
                return;
            }

            // Une zone fermée par une quête ne s'ouvre pas par le zaap (étape D1b-09) : on le dit, on
            // ferme la fenêtre, rien n'est payé.
            if (!await Astresang.Server.Ajouts.ZonesQuetes.GardeZones.PeutEntrerAsync(stream, target,
                    kind == Anomalies.Kind ? "Anomalie" : kind == Zaapis.Kind ? "Zaapi" : "Zaap"))
            {
                SessionContext.State.OpenZaapMapId = 0;
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed()));
                return;
            }

            if (Astresang.Server.Network.SessionContext.State.Kamas < cost)
            {
                Console.WriteLine($"[Zaap] Pas assez de kamas pour aller à {target} : coût {cost}, il y a " +
                                  $"{Astresang.Server.Network.SessionContext.State.Kamas}.");
                await TextesRefus.DireAsync(stream, "zaap.pas_assez_kamas", cost);
                return;
            }

            long mapaQueDeja = Astresang.Server.Network.SessionContext.State.MapId;
            await Astresang.Server.Ajouts.Fenetres.FenetresAuChangementDeCarte.AvantDeChangerDeCarteAsync(
                SessionContext.Current, mapaQueDeja, target);
            Astresang.Server.Network.SessionContext.State.Kamas -= cost;
            Astresang.Server.Network.SessionContext.State.MapId = target;

            // Se llega al lado del zaap, no encima: la casilla del zaap no se pisa.
            var arrival = Interactives.ZaapElements(target);
            Astresang.Server.Network.SessionContext.State.CellId = MapManager.GetNearestWalkableCell(
                target, arrival.Count > 0 ? arrival[0].Cell : 0);
            DatabaseManager.SaveCurrentCharacter();

            // Y que los dos mapas se enteren: el zaap no avisaba a ninguno.
            await SessionRegistry.AnunciarMudanzaAsync(SessionContext.Current, mapaQueDeja);

            // El mismo orden que la captura: primero se saca al personaje del mapa que deja, luego
            // se le manda cargar el nuevo, y los kamas al final.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildActorLeft(Astresang.Server.Network.SessionContext.State.CharacterId));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildLoadMap(target));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapClock());
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapDiscovered(target));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(Astresang.Server.Network.SessionContext.State.Kamas)));

            // Y cerrarle la ventana, que no se cierra sola. En la captura el kld sale aquí, entre
            // los kamas y el jss del mapa nuevo.
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed()));

            SessionContext.State.OpenZaapMapId = 0;
            Console.WriteLine($"[Zaap] Voyage vers {target} ({what}), case " +
                              $"{Astresang.Server.Network.SessionContext.State.CellId}, {cost} kamas. Attente du jrh.");
        }

        /// <summary>
        /// Los destinos que se le ofrecen: los zaaps activos que el personaje ha descubierto
        /// (étape D1b-39: entrando en su mapa, o todos con el réglage zaaps.tous_decouverts).
        ///
        /// Con una condición: que del destino se pueda volver. Un mapa cuyo zaap no sepamos dónde
        /// está es un sitio del que no se sale, y eso es peor que no ofrecerlo. El sitio donde uno
        /// ya está se ofrece igualmente, porque en la captura real el mapa propio sale en la lista
        /// con coste cero.
        /// </summary>
        private static List<ConnectionProtocol.ZaapDestination> Destinations(long from)
            => Destinations(from, Astresang.Server.Network.SessionContext.State.CharacterId);

        /// <summary>Los destinos para un personaje dado (separado para las pruebas).</summary>
        internal static List<ConnectionProtocol.ZaapDestination> Destinations(long from, long characterId)
        {
            var salida = new List<ConnectionProtocol.ZaapDestination>();
            foreach (var waypoint in Interactives.Waypoints)
            {
                if (!waypoint.Activated) continue;
                if (waypoint.MapId != from &&
                    !Astresang.Server.Ajouts.Decouvertes.Decouvertes.ZaapConnu(characterId, waypoint.MapId)) continue;
                if (MapManager.GetMapInfo(waypoint.MapId) == null) continue;
                if (waypoint.MapId != from && !Interactives.CanLeaveFrom(waypoint.MapId)) continue;

                salida.Add(new ConnectionProtocol.ZaapDestination(
                    waypoint.MapId,
                    waypoint.SubAreaId,
                    Interactives.LevelOfSubArea(waypoint.SubAreaId),
                    waypoint.MapId == from ? 0 : CostBetween(from, waypoint.MapId)));
            }

            // Y detrás, la pestaña de anomalías. Van en esta misma lista: lo que las separa es el
            // f3 de cada entrada, no un mensaje aparte.
            salida.AddRange(AnomalyDestinations(from));
            return salida;
        }

        /// <summary>
        /// Sólo la pestaña de anomalías.
        ///
        /// El nivel es el de SU subzona —el de la zona que la anomalía recrea, que casi nunca es el
        /// de la zona donde asoma— y por eso no se pasa por LevelOfSubArea del mapa de destino. Se
        /// comprobó en las dieciséis: cuadra en las dieciséis.
        ///
        /// Se cobra por dónde está el vestigio, no por dónde se acaba: en la captura los seis
        /// costes de anomalía son idénticos a los del zaap normal a ese mismo mapa.
        /// </summary>
        private static List<ConnectionProtocol.ZaapDestination> AnomalyDestinations(long from)
        {
            var salida = new List<ConnectionProtocol.ZaapDestination>();
            if (MapManager.GetMapInfo(Anomalies.ArrivalMap) == null) return salida;

            // D1b-274 : seulement les anomalies ouvertes par la rotation (toutes, si elle est coupée).
            foreach (var anomaly in RotationAnomalies.Ouvertes(RotationAnomalies.Maintenant).Select(o => o.Anomalie))
            {
                if (MapManager.GetMapInfo(anomaly.MapId) == null) continue;
                salida.Add(new ConnectionProtocol.ZaapDestination(
                    anomaly.MapId,
                    anomaly.SubAreaId,
                    anomaly.Level,
                    anomaly.MapId == from ? 0 : CostBetween(from, anomaly.MapId),
                    Anomalies.Kind,
                    Anomalies.MinutesLeft(anomaly.SubAreaId),
                    Anomalies.Duration));
            }
            return salida;
        }

        private static long CostBetween(long from, long to)
        {
            var a = MapManager.GetMapInfo(from);
            var b = MapManager.GetMapInfo(to);
            if (a == null || b == null || from == to) return 0;

            long steps = Math.Abs(a.PosX - b.PosX) + Math.Abs(a.PosY - b.PosY);
            return Math.Clamp(steps * CostPerStep, MinimumCost, MaximumCost);
        }
    }
}
