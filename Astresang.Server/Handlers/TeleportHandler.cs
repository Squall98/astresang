using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Llevar al personaje a un mapa cualquiera sin que haya andado hasta él.
    ///
    /// No es un camino nuevo: es el mismo que ya hacen el zaap
    /// (<see cref="ZaapTravelHandler.TravelAsync"/>) y el cambio de mapa por el borde
    /// (<see cref="WorldMoveHandler.ChangeMapAsync"/>), y son los cuatro mensajes que manda la
    /// captura real, en este orden:
    ///
    ///   jsd   el personaje sale del mapa en el que estaba — antes de decirle que cargue otro
    ///   jru   carga este mapa
    ///   lqu   el reloj del servidor, que viaja con el jru en todos los cambios de la captura
    ///   hjk   mapa descubierto
    ///
    /// Y ahí se para: el cliente contesta con un jrh y es GameNodeProxy quien le manda entonces el
    /// bloque del mapa con todo lo que hay dentro. Por eso esto no manda ningún jss.
    /// </summary>
    public static class TeleportHandler
    {
        /// <summary>
        /// A dónde se apunta cuando no hay una casilla concreta a la que llegar.
        ///
        /// Es el centro aproximado del tablero —el mismo 280 con el que nace un personaje en
        /// GameState— y no se usa tal cual: <see cref="MapManager.GetNearestWalkableCell"/> busca
        /// desde ahí la andable más cercana. Aterrizar en el centro y no en la esquina importa
        /// porque desde el borde el cliente puede pedir salida de mapa nada más llegar.
        /// </summary>
        public const int MapCentre = 280;

        /// <summary>
        /// Usar un paso registrado en el mapa donde está el personaje.
        ///
        /// Los tres mensajes de en medio no son adorno. El «.sun» de Giny cuelga la acción del
        /// elemento sin quitarle su gráfico, y en el cliente 3.6 dejar sólo el iwn antes de
        /// cambiar de mapa deja a veces el elemento marcado como ocupado en su caché: al volver,
        /// su gráfico ya no está. Cerrar el uso, devolverlo a disponible y volver a declararlo
        /// hace que el ciclo se pueda repetir.
        /// </summary>
        public static async Task UseAsync(NetworkStream stream, int elementId, int skillId)
        {
            long sourceMapId = SessionContext.State.MapId;
            if (!TeleportManager.TryGet(sourceMapId, elementId, skillId, out var route))
            {
                Console.WriteLine($"[Téléportation] Route inconnue : carte {sourceMapId}, élément {elementId}.");
                return;
            }

            // Étape D1b-256 : un passage du graphe du client gardé par une condition (quête, niveau, objet porté).
            if (!TeleportManager.PassageOuvert(route))
            {
                Console.WriteLine($"[Téléportation] Élément {elementId} sur {sourceMapId} : condition « {route.Criterion} » " +
                                  "non remplie, pas de passage.");
                return;
            }

            // Portes, échelles, escaliers : pas d'entrée dans une zone fermée par une quête (étape D1b-09).
            if (!await Astresang.Server.Ajouts.ZonesQuetes.GardeZones.PeutEntrerAsync(
                    stream, route.DestinationMapId, "Passage"))
                return;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    elementId, skillId, SessionContext.State.CharacterId)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwi,
                    ConnectionProtocol.BuildInteractiveUseEnded(elementId, skillId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwf,
                    ConnectionProtocol.BuildElementState(
                        route.SourceCellId, elementId, state: 0)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iwm,
                    ConnectionProtocol.BuildElementRedeclared(
                        Interactives.SkillInstanceOf(elementId), skillId,
                        elementId, route.InteractiveType, usable: true)));

            int landed = await ToRouteAsync(stream, route);
            if (landed >= 0)
                Console.WriteLine($"[Téléportation] Élément {elementId} : {sourceMapId} -> " +
                                  $"{route.DestinationMapId}, case {landed}.");
        }

        /// <summary>
        /// Étape D1b-82 : la case où pose un passage (porte cliquée ou passage au sol), jugée comme
        /// l'arrivée par un bord depuis D1b-52 : sur la liste complète des cases hors combat
        /// (<see cref="MapManager.LandingCell"/>), et non sur la liste rognée de
        /// map_walkable_cells.json. Avec la liste rognée, une case d'arrivée pourtant marchable
        /// (115608069 case 252, porte 115607045/482722) était remplacée par la « plus proche »
        /// de la liste, à 6 cases et de l'autre côté d'un mur. Carte sans liste complète : ancien
        /// calcul.
        /// </summary>
        internal static int RouteLanding(long mapId, int cell)
        {
            int horsCombat = MapManager.LandingCell(mapId, cell);
            return horsCombat >= 0 ? horsCombat : MapManager.GetNearestWalkableCell(mapId, cell);
        }

        /// <summary>Emprunter un passage : sa carte d'arrivée, sur la case de <see cref="RouteLanding"/>.</summary>
        public static Task<int> ToRouteAsync(NetworkStream stream, InteractiveTeleport route)
            => ToMapAsync(stream, route.DestinationMapId,
                          RouteLanding(route.DestinationMapId, route.DestinationCellId), casePosee: true);

        /// <summary>
        /// Deja al personaje en ese mapa y avisa al cliente. Devuelve la casilla donde ha caído,
        /// o -1 si el mapa no sirve.
        /// </summary>
        public static async Task<int> ToMapAsync(NetworkStream stream, long mapId,
                                                 int targetCell = MapCentre,
                                                 bool casePosee = false)
        {
            if (mapId <= 0) return -1;

            // Un mapa que no está en los datos del mundo es un mapa que el cliente tampoco sabe
            // cargar: recibe el jru, no encuentra nada y el personaje no aparece en ningún sitio.
            // Es la misma comprobación que hacen el zaap y el cambio de mapa por el borde.
            if (MapManager.GetMapInfo(mapId) == null)
            {
                Console.WriteLine($"[Téléportation] La carte {mapId} n'est pas dans les données du monde. Pas de départ.");
                return -1;
            }

            long mapaQueDeja = SessionContext.State.MapId;

            // Étape D1b-106 : lo que tenga abierto se cierra AHORA, con su khd, mientras el cliente
            // sigue en el mapa de antes (después del lva, el cliente ya no cierra la ventana).
            await Ajouts.Fenetres.FenetresAuChangementDeCarte.AvantDeChangerDeCarteAsync(
                SessionContext.Current, mapaQueDeja, mapId);

            SessionContext.State.MapId = mapId;
            // casePosee (D1b-82) : la case est déjà choisie par l'appelant (RouteLanding).
            SessionContext.State.CellId = casePosee ? targetCell : MapManager.GetNearestWalkableCell(mapId, targetCell);
            DatabaseManager.SaveCurrentCharacter();

            // Los otros dos mapas implicados: del que sale y al que entra. Sin esto, teletransportarse
            // dejaba un fantasma donde estaba y llegaba invisible a donde iba.
            await SessionRegistry.AnunciarMudanzaAsync(SessionContext.Current, mapaQueDeja);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildActorLeft(SessionContext.State.CharacterId));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildLoadMap(mapId));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapClock());
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildMapDiscovered(mapId));

            Console.WriteLine($"[Téléportation] Vers la carte {mapId}, case {SessionContext.State.CellId}. " +
                              "Attente du jrh.");
            return SessionContext.State.CellId;
        }
    }
}
