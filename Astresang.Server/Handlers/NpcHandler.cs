using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Expeditions;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Protocol;
using Astresang.World.Content;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Hablar con un NPC y comprarle.
    ///
    /// Todo esto está medido de la captura del servidor de torneos, donde hay cincuenta y un
    /// vendedores repartidos por siete mapas y la montaña de kamas. Son cuatro opcodes para la
    /// tienda y cuatro para el diálogo, y el servidor contesta siempre por EMPUJE, sin emparejar
    /// ids de petición:
    ///
    ///   cliente  iov { f1: acción, f2: mapa, f3: id contextual }   ha clicado al NPC
    ///
    ///   si la acción es 1 u 11 (comprar):
    ///   servidor kbd { f1 (repetido): el catálogo entero, f2: id contextual }
    ///   cliente  kea { f1: objeto, f2: cantidad }                  comprar
    ///   servidor lqn, ivf, iua, iun, kdg, ivf, iun
    ///   cliente  kla (vacío)                                       cerrar
    ///   servidor khd { f3: 11 }
    ///
    ///   si la acción es 3 (hablar):
    ///   servidor ioc { f4: mapa, f5: id contextual }
    ///   servidor ios { f1: pregunta, f2 (repetido): las respuestas }
    ///   cliente  ioy { f1: la respuesta elegida }
    ///   servidor kld { f1: 1 }  y lo que dé esa respuesta
    ///
    /// El f1 del iov no es un tipo de mensaje: es el id de acción de la plantilla del NPC, el mismo
    /// número que sale en su actions[]. Cuadra en los sesenta y cinco iov de la captura. Un NPC que
    /// no declare la acción ni siquiera la ofrece en el menú.
    /// </summary>
    /// <remarks>
    /// Lo que había aquí antes era de la 3.6.4.3 y usaba ilr, ilu, ilq, kjl, kjn, lxh y kns. Ni uno
    /// de esos siete opcodes aparece una sola vez en la captura de la 3.6.10.10.
    /// </remarks>
    public static class NpcHandler
    {
        /// <summary>Qué NPC tiene la tienda abierta ahora mismo, o cero.</summary>
        private static long OpenShop
        {
            get => SessionContext.State.OpenNpcShopId;
            set => SessionContext.State.OpenNpcShopId = value;
        }

        /// <summary>Qué vendedor es, para saber si vende lo que el cliente pide.</summary>
        private static int OpenShopNpc
        {
            get => SessionContext.State.OpenNpcShopNpcId;
            set => SessionContext.State.OpenNpcShopNpcId = value;
        }

        public static bool IsShopOpen => OpenShop != 0;

        /// <summary>
        /// Si hay una conversación de NPC abierta ahora mismo.
        /// </summary>
        /// <remarks>
        /// Lo pregunta la cadena del kla para saber de quién es la X que se acaba de pulsar. Sin
        /// esto, la X de una conversación se la quedaba el zaap —que es el caso por defecto de esa
        /// cadena— y salía un kld con la razón 10; la de cerrar una conversación es la 1, así que
        /// el cliente dejaba la ventana puesta y no había forma de salir salvo eligiendo una
        /// respuesta.
        /// </remarks>
        public static bool IsDialogueOpen => SessionContext.State.OpenDialogueNpcId != 0;

        /// <summary>
        /// Desde dónde se numeran los objetos comprados.
        ///
        /// Cada cosa que fabrica objetos tiene su tramo: 900.000.000 el inventario de prueba,
        /// 950.000.000 la lotería del merkasako y 960.000.000 las apariencias regaladas. Ese último
        /// tramo lo BORRA entero dotar_apariencias.py cada vez que se relanza, así que lo comprado
        /// no puede caer ahí o desaparecería sin avisar.
        /// </summary>
        private const long FirstUid = 970000000L;

        /// <summary>
        /// Lo que da la montaña de kamas.
        ///
        /// La cifra no está en ningún dato del cliente ni en la plantilla del NPC: es una constante
        /// del servidor. En la captura se cobró tres veces y las tres subió exactamente lo mismo,
        /// de cero a 50.000.000, de 49.999.998 a 99.999.998 y de ahí a 149.999.998.
        /// </summary>
        private const long KamasMountainReward = 50_000_000L;

        /// <summary>
        /// La respuesta que paga. La 70285 es "Hacerte con esos millones de kamas que no sirven a
        /// nadie" y la 70286, la de al lado, se marcha sin cobrar: el servidor contesta el kld y
        /// nada más.
        /// </summary>
        private const long KamasMountainReply = 70285;

        /// <summary>
        /// El cliente ha clicado un NPC (iov). Según la acción, se le abre la tienda o el diálogo.
        /// </summary>
        public static async Task InteractAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? iov = ConnectionProtocol.ReadPayload(payload, Op.Iov);
            if (iov == null) return;

            long action = 0, mapId = 0, contextualId = 0;
            foreach (var field in ProtoMessage.Parse(iov).Fields)
            {
                if (field.WireType != 0) continue;
                if (field.FieldNumber == 1) action = field.VarIntValue;
                else if (field.FieldNumber == 2) mapId = field.VarIntValue;
                else if (field.FieldNumber == 3) contextualId = field.VarIntValue;
            }

            var npc = Npcs.Find(mapId, contextualId);
            if (npc == null)
            {
                Console.WriteLine($"[PNJ] Le client clique sur {contextualId} de la carte {mapId}, " +
                                  "qui ne correspond à personne ici.");
                return;
            }

            if (action == Npcs.Trade || action == Npcs.TradeCosmetics)
            {
                // Étape D1b-215 (DV.167) : une boutique sans catalogue est masquée ; le PNJ reste, le clic le dit.
                if (Ajouts.VentePnj.BoutiquesVides.Masquee(npc.NpcId, action))
                {
                    Console.WriteLine($"[PNJ] Action {action} du PNJ {npc.NpcId} masquée : aucun catalogue.");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Lqn,
                        ConnectionProtocol.BuildNotice(Ajouts.VentePnj.BoutiquesVides.Phrase(SessionContext.State.Language, action))));
                    return;
                }
                await OpenShopAsync(stream, npc);
                return;
            }

            if (action == Npcs.Talk)
            {
                CerrarConversacion();
                await OpenDialogAsync(stream, npc, mapId);
                return;
            }

            Console.WriteLine($"[PNJ] Action {action} sur le PNJ {npc.NpcId}, pas encore faite.");
            AnotarMudo(npc.NpcId, $"acción {action} sin hacer", $"mapa {mapId}", mapId);
        }

        /// <summary>
        /// Un PNJ que se queda mudo va a la lista única de lo que el juego no sabe hacer, agrupado
        /// por PNJ y motivo.
        /// </summary>
        private static void AnotarMudo(int npcId, string motivo, string detalle, long mapId)
            => Journaux.ActionsNonGerees.Anotar(Journaux.ActionsNonGerees.Tipo.Pnj,
                   $"pnj {npcId} {motivo}", detalle, mapId);

        /// <summary>La phrase dite au joueur quand un marchand n'a rien à vendre (<c>datos\textes_vente_pnj.json</c>, D1b-157).</summary>
        internal static string TexteBoutiqueVide(string? langue)
            => Ajouts.VentePnj.TextesVentePnj.Get(langue, "boutique.vide");

        /// <summary>El catálogo entero, de una sola vez, que es como lo manda el servidor real.</summary>
        private static async Task OpenShopAsync(NetworkStream stream, Npcs.Spawn npc)
        {
            var catalogue = NpcShops.CatalogueOf(npc.NpcId);
            if (catalogue.Count == 0)
            {
                Console.WriteLine($"[PNJ] Le PNJ {npc.NpcId} a une action de boutique mais ne vend rien.");
                AnotarMudo(npc.NpcId, "tienda vacía", "", -1);
                // Étape D1b-157 : sans un mot, le joueur clique « Acheter » et rien ne se passe ; on le lui dit.
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Lqn,
                    ConnectionProtocol.BuildNotice(TexteBoutiqueVide(SessionContext.State.Language))));
                return;
            }

            OpenShop = npc.ContextualId;
            OpenShopNpc = npc.NpcId;

            // Si este vendedor cobra en fichas, se le dice al cliente cuál es la moneda. Sin
            // esto el f3 no viaja y el cliente pinta el precio en kamas, que es lo de siempre.
            var tokenShop = TokenShops.Of(npc.NpcId);
            byte[] kbd = ConnectionProtocol.BuildShop(npc.ContextualId, catalogue, tokenShop);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kbd, kbd));

            string moneda = tokenShop == null ? "kamas" : $"la ficha {tokenShop.TokenGid}";
            Console.WriteLine($"[PNJ] Boutique du PNJ {npc.NpcId} : {catalogue.Count} objets, " +
                              $"{kbd.Length} octets, payée en {moneda}.");
        }

        /// <summary>
        /// «Hasta luego.», la despedida que se le pone a quien no trae ninguna respuesta.
        ///
        /// No es un número inventado: es la respuesta MÁS USADA de todo el juego, la llevan 62
        /// NPCs de los 6.467, y su texto en el catálogo del cliente es exactamente «Hasta luego.».
        /// Se eligió por eso y no por lo que dice: hace falta un id de respuesta que el cliente
        /// sepa resolver a un texto, y éste lo es en los cinco idiomas.
        /// </summary>
        private const long RespuestaDeDespedida = 7846;

        /// <summary>
        /// La ventana de diálogo y su primera pregunta.
        ///
        /// Si hay una conversación escrita para este NPC, se abre por donde ella diga y con las
        /// respuestas que ella diga. Si no, se hace lo de siempre: la frase de la plantilla y TODAS
        /// sus respuestas de golpe, que es lo que hace que Snori Nairb ofrezca treinta y nueve.
        /// </summary>
        private static async Task OpenDialogAsync(NetworkStream stream, Npcs.Spawn npc, long mapId)
        {
            var expeditions = CatalogueExpeditions.Actuel;
            if (npc.NpcId == expeditions.Homer)
            {
                var etat = SessionContext.State;
                if (etat.CharacterId <= 0 || etat.MapId != mapId || etat.IsInFight
                    || (expeditions.Hall(mapId) == null && expeditions.DeLaSalle(mapId) == null)) return;

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(mapId, npc.ContextualId)));
                etat.OpenDialogueNpcId = npc.NpcId;
                etat.OpenDialogueMapId = mapId;
                await EnvoyerPageHomerAsync(stream, DialogueHomer.Monde.Accueil(etat.CharacterId, mapId));
                if (DialogueHomer.Monde.AvisAccueil(etat.CharacterId, mapId) is { } pourquoi) await DecirleAsync(stream, pourquoi);
                return;
            }

            // ¿Es una luminomáquina? Entonces ni plantilla ni árbol escrito: lo que dice y lo que
            // ofrece salen de la luz que tenga la planta y de la sal que lleve encima el jugador.
            if (npc.NpcId == Luminomachine.NpcId)
            {
                await OpenMachineAsync(stream, npc, mapId);
                return;
            }

            // Y el cofre de la raid tampoco tiene árbol: lo que ofrece depende de si traes tesoros.
            if (npc.NpcId == RaidChest.NpcId)
            {
                await OpenChestAsync(stream, npc, mapId);
                return;
            }

            // El puch maestro del kanojedo: los seis niveles, y luego cuántos.
            if (npc.NpcId == Kanojedo.MasterNpc)
            {
                await OpenMasterAsync(stream, npc, mapId);
                return;
            }

            // Étape D1b-217 : Ganymède pose la question « tutoriel ou Incarnam directement » (une fois).
            if (await Ajouts.Tutoriel.ChoixTutoriel.OuvrirAsync(stream, npc, mapId)) return;

            // Étape D1b-235 (DV.210) : Marissa Domaseau, l'épreuve de Maîtrise des Invocations (phrase selon l'étape).
            if (await Ajouts.Commun.EpreuveMaitriseInvocations.OuvrirAsync(stream, npc, mapId)) return;

            var template = Npcs.TemplateOf(npc.NpcId);
            var dialogue = SessionContext.State;
            if (mapId == dialogue.MapId && Ajouts.Alignements.DialoguesAlignement.Ouvrir(dialogue, npc.NpcId, mapId) is { } alignement)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(mapId, npc.ContextualId)));
                dialogue.OpenDialogueNpcId = npc.NpcId;
                dialogue.OpenDialogueMapId = mapId;
                dialogue.OpenDialogueMessage = alignement.Phrase;
                await PreguntarAsync(stream, alignement.Phrase, alignement.Reponses);
                // Relecture D1b-197 : parler au recruteur (recrutement ou refus) compte aussi pour les
                // objectifs « aller voir » (quête 1424) ; carte et combat sont déjà vérifiés par Ouvrir.
                await Managers.Quests.OnTalkingToAsync(stream, npc.NpcId);
                return;
            }
            var escrito = NpcDialogues.For(npc.NpcId, mapId);
            var primera = escrito?.First();

            // Étape D1b-150 : une quête que ce PNJ donne et qu'aucun arbre écrit ne donne s'ouvre sur
            // sa propre phrase (le dialogId de sa première étape, une des phrases du PNJ dans le
            // client). Avant, seule l'ouverture du modèle était joignable : 18 quêtes hors arbres.
            var offre = Managers.Quests.OffreAOuvrir(npc.NpcId, mapId);
            long phraseDeQuete = primera == null ? offre?.Phrase ?? 0 : 0;

            if (phraseDeQuete == 0 && primera == null && (template == null || template.DialogMessageId == 0))
            {
                Console.WriteLine($"[PNJ] Le PNJ {npc.NpcId} n'a pas de dialogue dans son modèle.");
                AnotarMudo(npc.NpcId, "sin diálogo", $"mapa {mapId}", mapId);
                // Étape D1b-235 : sans dialogue, aller le voir compte quand même (« Rencontrer Chacha Témou », 1549).
                await Managers.Quests.OnTalkingToAsync(stream, npc.NpcId);
                return;
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(mapId, npc.ContextualId)));

            long pregunta = phraseDeQuete != 0 ? phraseDeQuete : primera?.Message ?? template!.DialogMessageId;
            long[] respuestas = primera != null
                ? SortsApprenables.Filtrer(npc.NpcId, LasQueTocan(primera))
                : template != null ? SinArbolEscrito(template) : Array.Empty<long>();
            if (offre == null && primera == null && Ajouts.Alignements.ServiceAlignement.Donnees?.DuCamp(dialogue.Alignement.Camp) is { } milice
                && milice.Pnj == npc.NpcId && milice.Carte == mapId)
            {
                pregunta = milice.Attente;
                respuestas = new[] { milice.Partir };
            }
            if (phraseDeQuete != 0 && offre != null)
            {
                offre = OffreAffichable(offre, template, npc.NpcId, mapId);
                pregunta = offre.Phrase;
            }
            if (phraseDeQuete != 0 && offre != null
                && Ajouts.Alignements.ServiceAlignement.Donnees?.ReponsesQuetes.TryGetValue(offre.Quete, out long reponse) == true
                && template?.Replies.Contains(reponse) == true)
                respuestas = new[] { reponse };

            // Un banquier : « Je voudrais consulter mon coffre » en tête (étape D1b-14). Sans arbre
            // écrit, il n'offrait que sa dernière réponse, et la banque ne s'ouvrait jamais.
            long[] banque = Astresang.Server.Ajouts.Banque.Banque.RepliquesDuBanquier(npc.NpcId);
            if (banque.Length > 0)
            {
                var todas = new List<long>(banque);
                foreach (long r in respuestas) if (!todas.Contains(r)) todas.Add(r);
                respuestas = todas.ToArray();
            }

            // Y si este NPC guarda la puerta de una mazmorra, sus dos opciones por delante.
            //
            // Sin esto, un guardian sin arbol escrito cae en SinArbolEscrito, que devuelve LA
            // ULTIMA respuesta de la plantilla y nada mas: Mawy Ingals declara diecinueve y lo
            // unico que salia en pantalla era "No.". El manojo va siempre que la mazmorra lo
            // acepte; la llave suelta solo si esta en la bolsa, porque una opcion que no puede
            // funcionar no se distingue de una puerta rota. Ver DungeonHandler.DoorReplies.
            long[] puerta = DungeonHandler.DoorReplies(npc.NpcId, mapId);
            if (puerta.Length > 0)
            {
                var todas = new List<long>(puerta.Length + respuestas.Length);
                todas.AddRange(puerta);

                // Detras, lo que ya se iba a decir, sin repetir ninguna. La despedida importa:
                // sin una salida el jugador se queda con una ventana que no cierra.
                foreach (long r in respuestas)
                {
                    if (!todas.Contains(r)) todas.Add(r);
                }

                respuestas = todas.ToArray();
            }

            // Y si lanza el combate a oleadas de una misión en curso, su respuesta por delante
            // (étape D1a-35): sin árbol escrito, la que cita la guía no saldría nunca.
            long[] combate = Managers.Quests.WaveFightReplies(npc.NpcId);
            if (combate.Length > 0)
            {
                var todas = new List<long>(combate);
                foreach (long r in respuestas)
                {
                    if (!todas.Contains(r)) todas.Add(r);
                }

                respuestas = todas.ToArray();
            }

            // Se apunta por dónde va la conversación. Sin esto el ioy que llega después no se puede
            // situar: trae el id de la respuesta y nada más, ni de qué NPC ni de qué frase venía.
            dialogue.OpenDialogueNpcId = npc.NpcId;
            dialogue.OpenDialogueMapId = mapId;
            dialogue.OpenDialogueMessage = pregunta;
            if (offre != null && primera != null && template != null)
            {
                // Réutiliser une réplique que le client sait afficher pour ce PNJ, libre à cette racine.
                // D1b-235 (lot 14) : libre dans TOUT l'arbre écrit, pas seulement à sa racine : la 68465 de 1607,
                // qui donne la 2461 deux phrases plus bas, servait à ouvrir l'offre et ne donnait plus la quête.
                var choix = template.Replies.Where(r => r != 0 && !respuestas.Contains(r)
                    && escrito!.Lines.All(l => l.Choice(r) == null)
                    && r != KamasMountainReply && Readables.ByAcceptReply(r) == null)
                    .Distinct().TakeLast(2).ToArray();
                if (choix.Length > 0)
                {
                    respuestas = respuestas.Append(choix[0]).ToArray();
                    dialogue.BrancheQuete = (choix[0], choix[^1]);
                }
                else offre = null;
            }
            dialogue.OffreDialogue = offre;

            // D1b-165 : la phrase du banquier porte le prix d'ouverture du coffre (« #1 kamas »).
            IReadOnlyList<string>? parametresQuestion = banque.Length > 0
                ? new[] { Astresang.Server.Ajouts.Banque.Banque.PrixOuverture(SessionContext.Current.AccountId).ToString(System.Globalization.CultureInfo.InvariantCulture) }
                : null;

            await PreguntarAsync(stream, pregunta, respuestas, template,
                                 escrito?.Line(pregunta), parametresQuestion);

            // L'offrande du jour de l'Almanax, donnée par Théodoran Ax (étape D1b-36), avant les objectifs.
            await Astresang.Server.Ajouts.Almanax.ServiceAlmanax.AuDialogueAsync(stream, npc.NpcId, mapId);

            // Y si alguna misión en curso pedía justamente venir a ver a éste, ya está.
            await Managers.Quests.OnTalkingToAsync(stream, npc.NpcId);

            Console.WriteLine($"[PNJ] Dialogue du PNJ {npc.NpcId} : question {pregunta}, " +
                              $"{Math.Max(respuestas.Length, 1)} réponses" +
                              (escrito != null ? $" (écrit, {escrito.Lines.Count} phrases)" : " (du modèle)") + ".");
        }

        /// <summary>
        /// Étape D1b-203 : l'offre telle que le jeu sait l'afficher. Le client ne montre que les phrases du
        /// PNJ (<c>dialogMessages</c>) ; une phrase supposée (921 chez Amayiro, quête 55 ; 812 chez le
        /// recruteur de Brâkmar) restait une fenêtre cachée qui bloquait ensuite tous les PNJ. Elle est
        /// remplacée par une phrase que le PNJ dit : celle d'attente de sa milice, sinon son ouverture.
        /// </summary>
        internal static Managers.Quests.OffreDialogue OffreAffichable(Managers.Quests.OffreDialogue offre,
                                                                      Npcs.Template? modele, int pnj, long carte)
        {
            if (modele == null || modele.Says(offre.Phrase)) return offre;
            long attente = Ajouts.Alignements.ServiceAlignement.Donnees?.Milices
                .FirstOrDefault(m => m.Pnj == pnj && m.Carte == carte)?.Attente ?? 0;
            long phrase = modele.Says(attente) ? attente : modele.Says(modele.DialogMessageId) ? modele.DialogMessageId : 0;
            if (phrase == 0) return offre;
            Console.WriteLine($"[PNJ] Quête {offre.Quete} : la phrase {offre.Phrase} n'est pas une phrase du PNJ {pnj}, " +
                              $"offerte sur la phrase {phrase}.");
            return offre with { Phrase = phrase };
        }

        /// <summary>
        /// La ventana de una luminomáquina: lo que le queda por iluminar y lo que cuesta.
        /// </summary>
        /// <remarks>
        /// La máquina no tiene conversación escrita en ninguna parte y no la necesita: sus setenta
        /// y seis respuestas dicen cada una lo suyo -«Dejar 4 sales de las profundidades para
        /// iluminar la segunda franja»- y lo único que hay que decidir es cuáles enseñar. Eso lo
        /// resuelve <see cref="Luminomachine.RepliesFor"/> con dos números: cuánta luz tiene la
        /// planta y cuánta sal lleva quien pregunta.
        ///
        /// Fuera de una raid la máquina está muerta. No es que se esconda: está en el mapa y se
        /// puede hablar con ella, pero no hay instancia ninguna que iluminar, así que lo único que
        /// ofrece es no tocarla. Prometer luz que no se puede encender sería peor que callarse.
        /// </remarks>
        private static async Task OpenMachineAsync(NetworkStream stream, Npcs.Spawn npc, long mapId)
        {
            int floor = Luminomachines.FloorOn(mapId);
            int light = floor == 0 ? -1 : Luminomachines.LightOn(GameState.CharacterId, floor);
            int salt = Managers.Equipment.HowMany(Luminomachine.SaltItem);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(mapId, npc.ContextualId)));

            long pregunta;
            long[] respuestas;

            if (light < 0)
            {
                pregunta = Luminomachine.LitMessage;
                respuestas = new[] { Luminomachine.DontTouchReply };
            }
            else
            {
                pregunta = Luminomachine.MessageAt(floor, light);
                respuestas = Lista(Luminomachine.RepliesFor(floor, light, salt));
            }

            SessionContext.State.OpenDialogueNpcId = npc.NpcId;
            SessionContext.State.OpenDialogueMapId = mapId;
            SessionContext.State.OpenDialogueMessage = pregunta;

            await PreguntarAsync(stream, pregunta, respuestas);

            Console.WriteLine($"[Luminomachines] Étage {floor}, lumière {light}, {salt} sels : " +
                              $"question {pregunta}, {respuestas.Length} réponses.");
            AnnoncerDialogue(npc.NpcId, pregunta, respuestas.Length, "luminomachine");
        }

        /// <summary>
        /// Lo que hace una respuesta de la luminomáquina: cobrar la sal y subir la luz.
        /// </summary>
        /// <remarks>
        /// La sal se cobra ANTES de tocar la luz, y si la luz ha cambiado entre medias se le
        /// devuelve. Con ocho personas en la misma planta eso no es una rareza teórica: dos que
        /// hablen a la vez con la misma máquina ven los dos la misma oferta, y el segundo en
        /// contestar estaría pagando por una franja que ya está encendida.
        /// </remarks>
        private static async Task MachineReplyAsync(NetworkStream stream, long reply)
        {
            var elegida = Luminomachine.Read(reply);

            CerrarConversacion();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed(
                    ConnectionProtocol.NpcDialogCloseReason)));

            // No tocarla, o irse a buscar más sal: las dos se van sin pagar nada.
            if (elegida == null || !elegida.Value.Buys) return;

            var compra = elegida.Value;
            if (!await Managers.Equipment.TakeAsync(stream, Luminomachine.SaltItem, compra.Cost))
            {
                await DecirleAsync(stream, CommandTexts.Get("light.nosalt", compra.Cost));
                return;
            }

            int luz = Luminomachines.Deposit(GameState.CharacterId, compra.Floor, compra.From, compra.To);
            if (luz < 0)
            {
                await Managers.Equipment.GiveAsync(stream, Luminomachine.SaltItem, compra.Cost);
                await DecirleAsync(stream, CommandTexts.Get("light.changed"));
                return;
            }

            await DecirleAsync(stream, CommandTexts.Get("light.lit", compra.Floor, luz, compra.Cost));
        }

        /// <summary>
        /// El cofre de la raid: soltar los tesoros, acercarse, o dar media vuelta.
        /// </summary>
        /// <remarks>
        /// Soltar los tesoros sólo sale cuando se trae alguno, por lo mismo que en la máquina. Y
        /// fuera de una raid el cofre no es de nadie: no hay puntuación que subir ni raid que
        /// acabar, así que lo único que ofrece es retroceder.
        /// </remarks>
        private static async Task OpenChestAsync(NetworkStream stream, Npcs.Spawn npc, long mapId)
        {
            long who = GameState.CharacterId;
            long score = Managers.RaidChests.ScoreOf(who);
            var traidos = score < 0 ? new Dictionary<int, int>() : Managers.RaidTreasures.InTheBag();

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(mapId, npc.ContextualId)));

            await PreguntaDelCofreAsync(stream, npc, mapId, score, traidos.Count > 0);

            Console.WriteLine($"[Raids] Coffre de la carte {mapId} : {score} points, " +
                              $"{traidos.Count} sortes de trésor dessus.");
        }

        /// <summary>La primera pantalla del cofre, que se vuelve a poner después de soltar.</summary>
        private static async Task PreguntaDelCofreAsync(NetworkStream stream, Npcs.Spawn npc, long mapId,
                                                        long score, bool carrying)
        {
            long[] respuestas = score < 0
                ? new[] { RaidChest.StepBack }
                : Lista(RaidChest.FirstReplies(carrying));

            SessionContext.State.OpenDialogueNpcId = npc.NpcId;
            SessionContext.State.OpenDialogueMapId = mapId;
            SessionContext.State.OpenDialogueMessage = RaidChest.Vibrating;

            await PreguntarAsync(stream, RaidChest.Vibrating, respuestas);
            AnnoncerDialogue(npc.NpcId, RaidChest.Vibrating, respuestas.Length, "coffre de raid");
        }

        /// <summary>
        /// Étape D1b-301 : la ligne « [PNJ] Dialogue du PNJ … » que le dialogue commun écrit, aussi pour les PNJ à
        /// dialogue propre (luminomachine, coffre de raid, maître du kanojedo). Sans elle, la preuve d'un dialogue
        /// ouvert manquait dans le journal pour 11 PNJ posés (7416, 7861, 8007) qui répondent pourtant.
        /// </summary>
        internal static void AnnoncerDialogue(int pnj, long question, int reponses, string sorte)
            => Console.WriteLine($"[PNJ] Dialogue du PNJ {pnj} : question {question}, {Math.Max(reponses, 1)} réponses ({sorte}).");

        /// <summary>
        /// Lo que hace cada respuesta del cofre.
        /// </summary>
        /// <remarks>
        /// Se cobra lo que DE VERDAD sale de la bolsa, no lo que se ofreció: entre que la ventana
        /// se abre y llega la respuesta, una pila puede haberse ido a otra parte, y puntuar lo que
        /// no se entregó sería puntuar el aire.
        /// </remarks>
        private static async Task ChestReplyAsync(NetworkStream stream, long reply)
        {
            long who = GameState.CharacterId;
            long mapa = SessionContext.State.OpenDialogueMapId;
            var npc = CofreDelMapa(mapa);

            if (reply == RaidChest.DropTreasures)
            {
                var traidos = Managers.RaidTreasures.InTheBag();
                var entregados = new Dictionary<int, int>();
                foreach (var kv in traidos)
                {
                    if (await Managers.Equipment.TakeAsync(stream, kv.Key, kv.Value))
                    {
                        entregados[kv.Key] = kv.Value;
                    }
                }

                long ahora = Managers.RaidChests.Drop(who, entregados);
                if (entregados.Count == 0 || ahora < 0)
                {
                    await DecirleAsync(stream, CommandTexts.Get("chest.gone"));
                }
                else
                {
                    long cuantos = 0;
                    foreach (var kv in entregados) cuantos += kv.Value;
                    await DecirleAsync(stream, CommandTexts.Get("chest.dropped", cuantos,
                                                                Managers.RaidTreasures.Worth(entregados), ahora));
                }

                // Y la ventana se queda puesta, ahora sin la opción de soltar: lo normal después de
                // vaciar la bolsa es acercarse al cofre, no tener que volver a hablarle.
                if (npc != null)
                {
                    await PreguntaDelCofreAsync(stream, npc, mapa, Managers.RaidChests.ScoreOf(who), false);
                    return;
                }
            }
            else if (reply == RaidChest.Approach)
            {
                SessionContext.State.OpenDialogueMessage = RaidChest.Warning;
                await PreguntarAsync(stream, RaidChest.Warning, Lista(RaidChest.WarningReplies()));
                return;
            }
            else if (reply == RaidChest.TakeAndRun)
            {
                var raid = Managers.GuildRaidManager.RaidOf(who);
                int cual = raid?.RaidId ?? 0;

                CerrarConversacion();
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed(
                        ConnectionProtocol.NpcDialogCloseReason)));

                long guild = raid?.GuildId ?? 0;
                long puntos = await Managers.RaidChests.TakeAsync(who);
                if (puntos <= 0)
                {
                    await DecirleAsync(stream, CommandTexts.Get("chest.taken.none"));
                    return;
                }

                int puesto = Managers.GuildStore.PlaceOf(guild, cual, DateTimeOffset.UtcNow);
                await DecirleAsync(stream, CommandTexts.Get("chest.taken", puntos, puesto,
                                                            Astresang.World.Content.Raids.Of(cual)?.Name ?? ""));
                return;
            }

            CerrarConversacion();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed(
                    ConnectionProtocol.NpcDialogCloseReason)));
        }

        /// <summary>
        /// El puch maestro: la primera pantalla, con los seis niveles.
        /// </summary>
        /// <remarks>
        /// Medido en la captura del Hipermago sobre el kanojedo de Amakna: ioc, y un ios con la
        /// 54965 y las seis respuestas de nivel, de la 200 a la 1, en ese orden.
        /// </remarks>
        private static async Task OpenMasterAsync(NetworkStream stream, Npcs.Spawn npc, long mapId)
        {
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(mapId, npc.ContextualId)));

            SessionContext.State.OpenDialogueNpcId = npc.NpcId;
            SessionContext.State.OpenDialogueMapId = mapId;
            SessionContext.State.OpenDialogueMessage = Kanojedo.FirstMessage;

            await PreguntarAsync(stream, Kanojedo.FirstMessage, Lista(Kanojedo.LevelReplies));
            Console.WriteLine($"[Kanojedo] Le maître de la carte {mapId} propose ses six niveaux.");
            AnnoncerDialogue(npc.NpcId, Kanojedo.FirstMessage, Kanojedo.LevelReplies.Count, "maître du kanojedo");
        }

        /// <summary>
        /// Lo que hace cada respuesta del puch maestro.
        /// </summary>
        /// <remarks>
        /// Un nivel lleva a la segunda pantalla, cuyas cuatro respuestas de «Entrenarte con N»
        /// llevan el parámetro 905 que llevan en la captura -y la de volver, no-. Una cuenta abre
        /// el combate en el acto: en la captura, tras el ioy vienen el kld y la misma ráfaga que
        /// al pisar un grupo, con un id de grupo que en el mapa no estaba. Y así se hace: el grupo
        /// se compone y no se pone en el mapa.
        /// </remarks>
        private static async Task MasterReplyAsync(NetworkStream stream, long reply)
        {
            long mapa = SessionContext.State.OpenDialogueMapId;
            if (mapa == 0) mapa = SessionContext.State.MapId;

            int nivel = Kanojedo.LevelIndexOf(reply);
            if (nivel >= 0)
            {
                var parametros = new Dictionary<long, IReadOnlyList<long>>();
                var cuentas = Kanojedo.CountReplies(nivel);
                for (int i = 0; i < Kanojedo.MostPuchs; i++)
                {
                    parametros[cuentas[i]] = new[] { Kanojedo.ReplyParameter };
                }

                SessionContext.State.OpenDialogueMessage = Kanojedo.MessageFor(nivel);
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ios,
                        ConnectionProtocol.BuildNpcQuestion(Kanojedo.MessageFor(nivel), Lista(cuentas), parametros)));
                return;
            }

            if (Kanojedo.IsBack(reply))
            {
                SessionContext.State.OpenDialogueMessage = Kanojedo.FirstMessage;
                await PreguntarAsync(stream, Kanojedo.FirstMessage, Lista(Kanojedo.LevelReplies));
                return;
            }

            CerrarConversacion();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed(
                    ConnectionProtocol.NpcDialogCloseReason)));

            var pedido = Kanojedo.ReadCount(reply);
            if (pedido == null) return;

            int level = Kanojedo.LevelAt(pedido.Value.LevelIndex);
            var elegidos = Kanojedo.Pick(level, pedido.Value.Count);
            var grupo = Managers.MobSpawnManager.ComposeOffMap(elegidos);
            if (grupo == null)
            {
                Console.WriteLine($"[Kanojedo] Aucun puch avec un grade au niveau {level}.");
                return;
            }

            Console.WriteLine($"[Kanojedo] Séance au niveau {level} avec {elegidos.Count} puch(s) : " +
                              string.Join(", ", elegidos.Select(e => e.Monster)) + ".");
            await FightHandler.InitiateFightFromMobCollision(stream, grupo, mapa);
        }

        /// <summary>D1b-302 : le grade (0 = premier) dont le niveau est le plus proche de celui du personnage.</summary>
        internal static int GradeDuDopeul(Managers.MobSpawnManager.MonsterData? monstre, int niveau)
        {
            if (monstre == null || monstre.Grades.Count == 0) return 0;
            int meilleur = 0;
            for (int i = 1; i < monstre.Grades.Count; i++)
                if (Math.Abs(monstre.Grades[i].Level - niveau) < Math.Abs(monstre.Grades[meilleur].Level - niveau)) meilleur = i;
            return meilleur;
        }

        /// <summary>El cofre que hay puesto en un mapa, para volver a preguntarle.</summary>
        private static Npcs.Spawn CofreDelMapa(long mapId)
        {
            foreach (var puesto in Npcs.Of(mapId))
            {
                if (puesto.NpcId == RaidChest.NpcId) return puesto;
            }

            return null;
        }

        /// <summary>Una lista de respuestas como el array que espera la trama.</summary>
        private static long[] Lista(IReadOnlyList<long> respuestas)
        {
            var fuera = new long[respuestas.Count];
            for (int i = 0; i < respuestas.Count; i++) fuera[i] = respuestas[i];
            return fuera;
        }

        /// <summary>An information line, which is where what has no window of its own is told.</summary>
        private static Task DecirleAsync(NetworkStream stream, string text)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(text)));

        private static Task EnvoyerPageHomerAsync(NetworkStream stream, DialogueHomer.Page page)
        {
            var etat = SessionContext.State;
            etat.OpenDialogueMessage = page.Message;
            etat.ReponsesDialogue = page.Reponses;
            return Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Ios,
                ConnectionProtocol.BuildNpcQuestion(page.Message, page.Reponses, null,
                    page.Parametre == null ? null : new[] { page.Parametre })));
        }

        /// <summary>
        /// Envoie les réponses retenues pour cette phrase.
        /// </summary>
        /// <remarks>
        /// Une phrase écrite peut rester sans réponse quand ses conditions ne sont pas remplies.
        /// La croix de la fenêtre ferme alors le dialogue.
        /// </remarks>
        internal static async Task PreguntarAsync(NetworkStream stream, long pregunta, long[] respuestas,
                                                 Npcs.Template? plantilla = null,
                                                 Astresang.World.Content.DialogueLine? frase = null,
                                                 IReadOnlyList<string>? parametresQuestion = null)
        {
            if (respuestas.Length == 0 && frase == null && plantilla != null)
            {
                respuestas = SinArbolEscrito(plantilla);
            }

            SessionContext.State.ReponsesDialogue = respuestas;

            if (respuestas.Length == 0)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ios, ConnectionProtocol.BuildNpcQuestion(pregunta,
                        Array.Empty<long>(), null, parametresQuestion)));
                return;
            }

            // Los números que algunas respuestas llevan dentro, si el árbol escrito los dice.
            Dictionary<long, IReadOnlyList<long>>? parametros = null;
            if (frase != null)
            {
                foreach (var opcion in frase.Choices)
                {
                    if (opcion.Parameters.Count == 0) continue;
                    parametros ??= new Dictionary<long, IReadOnlyList<long>>();
                    parametros[opcion.Reply] = opcion.Parameters;
                }
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ios,
                    ConnectionProtocol.BuildNpcQuestion(pregunta, respuestas, parametros, parametresQuestion)));
        }

        /// <summary>
        /// El jugador ha cerrado la ventana con la X (kla).
        /// </summary>
        /// <remarks>
        /// Sin esto la X no cerraba nada. El opcode no estaba ni declarado, así que el paquete
        /// caía en la rama de desconocidos y el servidor no contestaba; el cliente se queda con la
        /// ventana puesta hasta que llega el kld. Con los NPCs que no ofrecen ninguna respuesta
        /// —la Brakmariana enfadada, el Bontariano enfadado— eso dejaba al jugador encerrado en la
        /// conversación sin más salida que reconectar.
        ///
        /// Sale 192 veces en las 401 capturas y siempre va vacío: no dice de qué NPC viene, así
        /// que se cierra lo que hubiera abierto, que es lo único que puede haber.
        /// </remarks>
        public static Task CloseAsync(NetworkStream stream, byte[] payload) => CloseAsync(stream);

        /// <summary>
        /// Étape D1b-205 : la croix (kla) quand le serveur ne voit plus rien d'ouvert.
        /// </summary>
        /// <remarks>
        /// Le serveur peut avoir fermé la conversation (kld 1 envoyé) alors que le jeu garde encore sa
        /// fenêtre de dialogue à l'écran (vu le 24/11 chez Amayiro, Guilda, le Sergent d'armes : la
        /// fenêtre restait, Échap n'y faisait rien et les autres PNJ se figeaient jusqu'à « Changer de
        /// personnage »). Avant, ce kla tombait sur le zaap, qui ne répond que le kld 10 : le jeu
        /// l'ignore pour une fenêtre de PNJ. Maintenant le kld 1 part d'abord (sans effet si aucune
        /// fenêtre de PNJ n'est ouverte), puis la fermeture du zaap comme avant.
        /// </remarks>
        public static async Task FermerCroixSansRienAsync(NetworkStream stream)
        {
            if (SessionContext.State.OpenZaapMapId == 0)
                await CloseAsync(stream);
            await ZaapTravelHandler.CloseAsync(stream);
        }

        /// <summary>
        /// Cierra la conversación abierta, sin que haga falta un mensaje del cliente.
        /// </summary>
        /// <remarks>
        /// El cliente no cierra la ventana por su cuenta: en la captura de hablar con un NPC no
        /// manda NADA al terminar, se queda esperando el kld del servidor. Por eso una conversación
        /// que el servidor daba por acabada sin mandarlo se quedaba pegada en pantalla y la equis
        /// tampoco la quitaba -- no es que la equis fallara, es que también esperaba al kld.
        ///
        /// Lo necesita cualquier sitio que termine la conversación por su cuenta, como el guardián
        /// de una mazmorra que acepta la llave y te mete dentro.
        /// </remarks>
        public static async Task CloseAsync(NetworkStream stream)
        {
            CerrarConversacion();

            await EnvoyerKldAsync(stream);
        }

        /// <summary>
        /// Las respuestas de una frase que este personaje debe ver.
        /// </summary>
        /// <remarks>
        /// Una respuesta que pertenece a una misión no se le ofrece a quien no la lleva, y una que
        /// pertenece a un paso no se ofrece antes de estar en ese paso. Lo dice el árbol escrito;
        /// aquí sólo se le pregunta al diario del personaje.
        /// </remarks>
        internal static long[] LasQueTocan(DialogueLine linea)
        {
            var diario = SessionContext.State.Quests;

            return linea.RepliesFor(
                mision => diario?.Active(mision) == true,
                mision => diario?.Finished(mision) == true,
                (mision, paso) => diario?.Run(mision)?.StepId == paso,
                (mision, objetivo) => diario?.Run(mision)?.Done.Contains(objetivo) == true,
                elemento => SessionContext.State.ElementsUsed.Contains(elemento));
        }

        /// <summary>
        /// Qué ofrecer cuando no hay conversación escrita para este NPC.
        /// </summary>
        /// <remarks>
        /// <b>Una sola respuesta, no las que declare la plantilla.</b> Un NPC declara TODAS las
        /// respuestas de TODOS sus árboles juntas —Snori Nairb tiene treinta y nueve— y mandarlas
        /// de golpe le enseña al jugador respuestas de misiones que no ha empezado, de fases a las
        /// que no ha llegado y de tres conversaciones distintas mezcladas. Y además ninguna lleva a
        /// ningún sitio, porque sin árbol no hay a dónde llevar: cualquiera de las treinta y nueve
        /// cierra la ventana igual.
        ///
        /// Así que se ofrece una para despedirse y ya está. Es menos de lo que había y es lo único
        /// que no miente. Lo que hace falta de verdad es el árbol, y eso se escribe en el editor.
        /// </remarks>
        private static long[] SinArbolEscrito(Npcs.Template plantilla)
            => plantilla.Replies.Length > 0
                ? new[] { plantilla.Replies[^1] }
                : Array.Empty<long>();

        /// <summary>Deja de haber conversación abierta.</summary>
        /// <summary>
        /// Lo que una respuesta compra: cobra los kamas y da el objeto.
        /// </summary>
        /// <remarks>
        /// El precio va escrito en el texto de la respuesta -- «Ponme una limonada. Toma, 1 kama.»
        /// -- y hasta ahora eso era todo lo que había: una frase que no hacía nada. Pulsarla no
        /// daba el objeto ni cobraba, y como la limonada es la que hace salir a la rata, la misión
        /// se quedaba sin manera de avanzar.
        ///
        /// Se cobra ANTES de dar. Al revés, un fallo al descontar dejaría el objeto regalado; así,
        /// lo peor que puede pasar es que se cobre y la entrega falle, y eso se dice por consola en
        /// vez de callarlo.
        /// </remarks>
        private static async Task ComprarAsync(NetworkStream stream, DialogueChoice choice)
        {
            if (GameState.Kamas < choice.BuysPrice)
            {
                Console.WriteLine($"[PNJ] Pas assez pour {choice.BuysItem} : coûte " +
                                  $"{choice.BuysPrice} et il a {GameState.Kamas}.");
                // No hay un mensaje medido de «no te llega», asi que se usa el generico de que
                // falta algo. Inventar un id sin captura detras es peor que decirlo de mas.
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(
                        InfoMessages.Warning, InfoMessages.MissingItem)));
                return;
            }

            if (choice.BuysPrice > 0)
            {
                GameState.Kamas -= choice.BuysPrice;
                DatabaseManager.SaveCurrentCharacter();
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(GameState.Kamas)));
            }

            if (!await Managers.Equipment.GiveAsync(stream, choice.BuysItem, choice.BuysCount))
            {
                // Se devuelve lo cobrado (étape D1a-44): antes se perdía, sólo quedaba en la consola.
                if (choice.BuysPrice > 0)
                {
                    GameState.Kamas += choice.BuysPrice;
                    DatabaseManager.SaveCurrentCharacter();
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(GameState.Kamas)));
                }
                Console.WriteLine($"[PNJ] Impossible de remettre {choice.BuysCount}x{choice.BuysItem} : " +
                                  $"{choice.BuysPrice} kamas rendus.");
                await TextesRefus.DireAsync(stream, "pnj.echange.remise_impossible");
                return;
            }

            Console.WriteLine($"[PNJ] Vendu {choice.BuysCount}x{choice.BuysItem} pour " +
                              $"{choice.BuysPrice} kamas ; il reste {GameState.Kamas}.");
        }

        private static void CerrarConversacion()
        {
            SessionContext.State.OpenDialogueNpcId = 0;
            SessionContext.State.OpenDialogueMapId = 0;
            SessionContext.State.OpenDialogueMessage = 0;
            SessionContext.State.OffreDialogue = null;
            SessionContext.State.ReponsesDialogue = Array.Empty<long>();
            SessionContext.State.BrancheQuete = default;
        }

        /// <summary>
        /// El jugador ha elegido una respuesta (ioy).
        ///
        /// El diálogo se cierra siempre, se acepte o se rechace: el kld sale las cuatro veces de la
        /// captura y va DELANTE de los kamas.
        /// </summary>
        public static async Task ReplyAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? ioy = ConnectionProtocol.ReadPayload(payload, Op.Ioy);
            if (ioy == null) return;

            long reply = 0;
            foreach (var field in ProtoMessage.Parse(ioy).Fields)
            {
                if (field.FieldNumber == 1 && field.WireType == 0) reply = field.VarIntValue;
            }

            var dialogue = SessionContext.State;
            bool reponseAfficheeIci = dialogue.OpenDialogueNpcId != 0 && dialogue.OpenDialogueMapId == dialogue.MapId
                && Array.IndexOf(dialogue.ReponsesDialogue, reply) >= 0;
            if (dialogue.OpenDialogueNpcId != 0 && dialogue.OpenDialogueNpcId == CatalogueExpeditions.Actuel.Homer)
            {
                // D1b-205 : une réponse qu'Homer n'a pas affichée ici (ou en combat) ferme quand même la
                // fenêtre ; avant, rien ne partait et le jeu attendait le kld pour toujours.
                if (!reponseAfficheeIci || dialogue.IsInFight)
                {
                    await CloseAsync(stream);
                    return;
                }
                var suite = DialogueHomer.Monde.Repondre(dialogue.CharacterId, dialogue.CharacterLevel,
                    dialogue.MapId, dialogue.OpenDialogueMessage, reply);
                if (!string.IsNullOrEmpty(suite.Avis)) await DecirleAsync(stream, suite.Avis);
                if (suite.Page != null)
                {
                    await EnvoyerPageHomerAsync(stream, suite.Page);
                    return;
                }

                await CloseAsync(stream);
                if (suite.Destination is { } destination)
                    await TeleportHandler.ToMapAsync(stream, destination.Carte,
                        TeleportHandler.RouteLanding(destination.Carte, destination.Arrivee), casePosee: true);
                return;
            }

            if (reponseAfficheeIci && await Ajouts.Tutoriel.ChoixTutoriel.RepondreAsync(stream, dialogue, reply)) return; // D1b-217
            if (reponseAfficheeIci && await Ajouts.Commun.EpreuveMaitriseInvocations.RepondreAsync(stream, dialogue, reply)) return; // D1b-235 (DV.210)

            if (reponseAfficheeIci && await Ajouts.Alignements.DialoguesAlignement.RepondreAsync(stream, dialogue, reply) is { } alignement)
            {
                dialogue.OpenDialogueMessage = alignement.Phrase;
                await PreguntarAsync(stream, alignement.Phrase, alignement.Reponses);
                return;
            }

            // D1b-203 : la première mission demandée juste après le recrutement ouvre l'offre du camp.
            if (reponseAfficheeIci && Ajouts.Alignements.DialoguesAlignement.PremiereMission(dialogue, reply) is { } milice)
            {
                var modele = Npcs.TemplateOf(milice.Pnj);
                var offreDuCamp = Managers.Quests.OffreAOuvrir(milice.Pnj, milice.Carte);
                if (offreDuCamp != null) offreDuCamp = OffreAffichable(offreDuCamp, modele, milice.Pnj, milice.Carte);
                long[] suite = offreDuCamp == null ? new[] { milice.Partir }
                    : Ajouts.Alignements.ServiceAlignement.Donnees?.ReponsesQuetes.TryGetValue(offreDuCamp.Quete, out long r) == true
                      && modele?.Replies.Contains(r) == true ? new[] { r }
                    : modele != null ? SinArbolEscrito(modele) : new[] { milice.Partir };
                dialogue.BrancheQuete = default;
                dialogue.OffreDialogue = offreDuCamp;
                dialogue.OpenDialogueMessage = offreDuCamp?.Phrase ?? milice.Attente;
                await PreguntarAsync(stream, dialogue.OpenDialogueMessage, suite);
                Console.WriteLine($"[PNJ] Première mission chez le PNJ {milice.Pnj} : " +
                                  (offreDuCamp == null ? "aucune quête à offrir." : $"quête {offreDuCamp.Quete}, phrase {offreDuCamp.Phrase}."));
                return;
            }

            var (ouvrir, accepter) = dialogue.BrancheQuete;
            if (reponseAfficheeIci && reply == ouvrir && dialogue.OffreDialogue is { } branche)
            {
                // D1b-235 (lot 5) : on garde la réponse « accepter » : sous un arbre dont l'ouverture est la phrase de
                // l'offre (quête sans phrase, PNJ 5583), l'arbre reprenait la main et l'acceptation ne donnait rien.
                dialogue.BrancheQuete = (0, accepter);
                dialogue.OpenDialogueMessage = branche.Phrase;
                await PreguntarAsync(stream, branche.Phrase, new[] { accepter });
                return;
            }

            // ¿Ha contestado una luminomáquina? Ni misiones ni árbol escrito: lo que hace cada una
            // de sus respuestas lo dice la respuesta misma.
            if (SessionContext.State.OpenDialogueNpcId == Luminomachine.NpcId &&
                Luminomachine.Owns(reply))
            {
                await MachineReplyAsync(stream, reply);
                return;
            }

            // « Je voudrais consulter mon coffre » chez un banquier : la conversation se ferme et la
            // banque du compte s'ouvre (étape D1b-14).
            if (Astresang.Server.Ajouts.Banque.Banque.EstConsultation(SessionContext.State.OpenDialogueNpcId, reply))
            {
                await CloseAsync(stream);
                await Astresang.Server.Ajouts.Banque.Banque.OuvrirAsync(SessionContext.Current);
                return;
            }

            // Y lo mismo el cofre de la raid.
            if (SessionContext.State.OpenDialogueNpcId == RaidChest.NpcId && RaidChest.Owns(reply))
            {
                await ChestReplyAsync(stream, reply);
                return;
            }

            // Y el puch maestro del kanojedo.
            if (SessionContext.State.OpenDialogueNpcId == Kanojedo.MasterNpc && Kanojedo.Owns(reply))
            {
                await MasterReplyAsync(stream, reply);
                return;
            }

            // Étape D1b-235c (lot 10) : une liaison « talk » qui attend cette réplique précise de ce PNJ se ferme ici ;
            // la conversation continue comme d'habitude.
            await Managers.Quests.OnReplyChosenAsync(stream, SessionContext.State.OpenDialogueNpcId, reply);

            // ¿Esta respuesta lanza el combate a oleadas de una misión? Se cierra la conversación y
            // empieza, como el del puch maestro (étape D1a-35).
            var combate = Managers.Quests.WaveFightOfReply(SessionContext.State.OpenDialogueNpcId,
                                                           SessionContext.State.OpenDialogueMapId, reply);
            if (combate != null)
            {
                await CloseAsync(stream);
                await Managers.Quests.LaunchWaveFightAsync(stream, combate);
                return;
            }

            // ¿La frase en la que está reparte alguna misión? Se mira ANTES de seguir, porque
            // seguir cambia OpenDialogueMessage, y antes de CerrarConversacion, que lo pone a cero.
            //
            // Va después de elegir y no al llegar a la frase porque así está en la captura: el
            // servidor baja la conversación hasta la 50071, el jugador elige la 66788, y sólo
            // entonces sale el ief con la misión 2432.
            // ¿Esta respuesta concreta da una misión? Lo dice el árbol escrito. Si no hay árbol,
            // se cae en la regla vieja: cualquier respuesta de la frase que el paso nombra.
            // D1b-235 (lot 5) : l'acceptation de la branche de quête ne passe pas par l'arbre écrit.
            bool accepteBranche = dialogue.BrancheQuete.Accepter != 0 && reply == dialogue.BrancheQuete.Accepter
                                  && dialogue.OffreDialogue != null;
            if (accepteBranche) dialogue.BrancheQuete = default;
            var frase = accepteBranche ? null : NpcDialogues.For(SessionContext.State.OpenDialogueNpcId,
                                         SessionContext.State.OpenDialogueMapId)
                                    ?.Line(SessionContext.State.OpenDialogueMessage);
            var elegidaAhora = frase?.Choice(reply);

            // Con quién se hablaba, antes de que CerrarConversacion lo ponga a cero: la montaña de
            // kamas sólo paga a quien habla con un NPC que ofrece esa respuesta (étape D1a-43).
            int conQuienHabla = SessionContext.State.OpenDialogueNpcId;

            // ¿Es la respuesta con la que se acepta una oferta leída? Entonces no hay NPC de por
            // medio: la pregunta la hizo un cartel, y aceptarla es lo que deja constancia de
            // haberla leído. Se mira aquí porque el ioy llega suelto, sin decir de dónde venía.
            var oferta = Readables.ByAcceptReply(reply);
            if (oferta != null)
            {
                if (SessionContext.State.ElementsUsed.Add(oferta.Value.Element))
                {
                    DatabaseManager.RememberElement(GameState.CharacterId, oferta.Value.Element);
                }

                Console.WriteLine($"[Lectures] Offre de l'élément {oferta.Value.Element} acceptée.");
                await CloseAsync(stream);
                // Étape D1b-235 : accepter l'offre d'une affiche donne la quête qu'elle porte (liaison « starts »
                // de cet élément), et ferme l'objectif « lire » qui l'attend.
                await Managers.Quests.OnInteractiveUsedAsync(stream, SessionContext.State.MapId, oferta.Value.Element);
                return;
            }

            // Cette réponse apprend-elle un sort (étape D1a-53) ? Seulement si elle est bien dans la
            // phrase ouverte. Refusée, la conversation se ferme sans rien de plus.
            if (elegidaAhora != null && SortsApprenables.De(conQuienHabla, reply) is { } sortAppris
                && !await SortsApprenables.ApprendreAsync(stream, sortAppris))
            {
                await CloseAsync(stream);
                return;
            }

            // ¿La respuesta compra algo? Antes de la misión, porque una compra que falle no debe
            // dejar la conversación a medias con la misión ya empezada.
            if (elegidaAhora != null && elegidaAhora.BuysItem != 0
                && Securite.Controles.Triches.Juger("Achat",
                       Securite.Controles.ControleDialogue.Achat(conQuienHabla, frase!.Choice(reply) != null, reply)))
            {
                await ComprarAsync(stream, elegidaAhora);
            }

            // ¿La respuesta toca los puntos del sueño? Es la tienda de la fuente, que no tiene
            // protocolo propio: es este mismo diálogo, y lo que compra va escrito en la respuesta.
            if (elegidaAhora != null && elegidaAhora.DreamPointsPercent != 0)
            {
                var sueno = Managers.Dreams.De(GameState.CharacterId);
                var aqui = sueno?.SalaActual;
                if (sueno != null && aqui != null && aqui.FavorTaken)
                {
                    // Once per fountain: his favor was taken here already. It could be asked for
                    // again and again, and 25 points became as many as one had patience for.
                    Console.WriteLine($"[Songes] La faveur du Roi Gob a déjà été prise dans la salle {aqui.Id}.");
                }
                else if (sueno != null)
                {
                    if (aqui != null) aqui.FavorTaken = true;
                    // The dream points, the f11: 25 become 38 in the long capture, 25 x 1.5 rounded up.
                    int antes = sueno.DreamPoints;
                    sueno.DreamPoints = (int)Math.Round(sueno.DreamPoints * elegidaAhora.DreamPointsPercent / 100.0,
                                                        MidpointRounding.AwayFromZero);

                    Console.WriteLine($"[Songes] La réponse {reply} fait passer les points de " +
                                      $"{antes} à {sueno.DreamPoints} " +
                                      $"({elegidaAhora.DreamPointsPercent}%).");

                    DreamHandler.Persist(sueno);
                    await DreamHandler.RefrescarEstadoAsync(stream);
                }
                else
                {
                    Console.WriteLine($"[Songes] La réponse {reply} touche aux points et " +
                                      "aucun songe n'est en cours.");
                }
            }

            // D1b-208 (défaut n° 10) : une réponse qui démarre une quête et ne mène plus à rien ferme la
            // fenêtre AVANT la quête. Avant, ief, idu et iom partaient devant le kld (quête 55, Amayiro)
            // et le jeu gardait sa fenêtre. La conversation reste ouverte côté serveur jusqu'au bout
            // (une porte de donjon la lit encore) ; seul le kld part plus tôt, et une seule fois.
            bool kldDejaParti = false;
            if (reponseAfficheeIci)
            {
                bool quetePossible = (elegidaAhora != null && elegidaAhora.StartsQuest != 0) || frase == null;
                if (quetePossible && FinitApresCetteReponse(reply))
                {
                    await EnvoyerKldAsync(stream);
                    kldDejaParti = true;
                }

                if (elegidaAhora != null && elegidaAhora.StartsQuest != 0)
                    await Managers.Quests.StartAsync(stream, elegidaAhora.StartsQuest);
                else if (frase == null)
                {
                    if (dialogue.OffreDialogue is { } offre && offre.Phrase == dialogue.OpenDialogueMessage)
                        await Managers.Quests.StartAsync(stream, offre.Quete);
                    else
                        foreach (int quete in Managers.Quests.QuetesDuRepli(conQuienHabla, dialogue.OpenDialogueMapId, dialogue.OpenDialogueMessage))
                            await Managers.Quests.StartAsync(stream, quete);
                }
            }

            // D1b-302 : une réponse qui lance un combat (le Dopeul du temple) : la conversation finit,
            // le monstre seul, composé hors carte comme les puchs du kanojedo, au grade le plus proche
            // du niveau du personnage.
            if (elegidaAhora != null && elegidaAhora.Fights != 0)
            {
                CerrarConversacion();
                if (!kldDejaParti) await EnvoyerKldAsync(stream);
                long ici = SessionContext.State.OpenDialogueMapId;
                if (ici == 0) ici = SessionContext.State.MapId;
                // Décision du 1/12 : un combat par jour et par personnage contre chaque Dopeul (réglage).
                if (!Ajouts.Combat.DopeulsDuJour.Actuel.Prendre(SessionContext.State.CharacterId,
                                                                  elegidaAhora.Fights, DateTime.UtcNow))
                {
                    Console.WriteLine($"[PNJ] Réponse {reply} : le monstre {elegidaAhora.Fights} a déjà été combattu aujourd'hui.");
                    await DecirleAsync(stream, CommandTexts.Get("dopeul.today"));
                    return;
                }
                int grade = GradeDuDopeul(Managers.MobSpawnManager.GetMonsterData(elegidaAhora.Fights),
                                          SessionContext.State.CharacterLevel);
                var grupo = Managers.MobSpawnManager.ComposeOffMap(new[] { (elegidaAhora.Fights, grade) });
                if (grupo == null)
                {
                    Console.WriteLine($"[PNJ] Réponse {reply} : le monstre {elegidaAhora.Fights} n'existe pas.");
                    return;
                }
                Console.WriteLine($"[PNJ] Réponse {reply} : combat contre le monstre {elegidaAhora.Fights} " +
                                  $"(grade {grupo.Members[0].GradeIndex + 1}, niveau {grupo.Members[0].Level}) sur la carte {ici}.");
                await FightHandler.InitiateFightFromMobCollision(stream, grupo, ici);
                return;
            }

            // ¿Y este NPC guarda la puerta de una mazmorra? Si entra, la conversación ha acabado en
            // un cambio de mapa y no hay nada más que decirle.
            long dondeHabla = SessionContext.State.OpenDialogueMapId;
            if (dondeHabla == 0) dondeHabla = SessionContext.State.MapId;
            // Sin conversación, una respuesta suelta no abre la puerta (étape D1a-44).
            if (DungeonManager.AtEntrance(dondeHabla) != null
                && !Securite.Controles.Triches.Juger("Porte",
                       Securite.Controles.ControleDialogue.PorteDeDonjon(conQuienHabla, reply)))
            {
                CerrarConversacion();
                return;
            }
            if (await DungeonHandler.AtTheDoorAsync(stream, dondeHabla, reply))
            {
                CerrarConversacion();
                return;
            }

            // ¿Esta respuesta mueve al jugador? Va ANTES de seguir la conversación porque una
            // respuesta que teletransporta la termina: en la captura el servidor manda el kld y
            // acto seguido el jru, sin una frase más de por medio.
            if (elegidaAhora != null && (elegidaAhora.TeleportsTo != 0 || elegidaAhora.ReturnsHome))
            {
                long adonde = elegidaAhora.TeleportsTo;
                if (elegidaAhora.ReturnsHome)
                {
                    // De donde salió, que es lo que se apuntó al entrar. Si no hay apunte -alguien
                    // que llegó por su cuenta, o un servidor recién arrancado- se le deja en la
                    // entrada del pozo en vez de dejarlo encerrado, que es lo que pasaba antes.
                    adonde = Managers.Dreams.DeDondeViene(GameState.CharacterId).Mapa;
                    if (adonde == 0) adonde = Managers.Dreams.MapaDelPozo;
                }

                CerrarConversacion();

                if (!kldDejaParti) await EnvoyerKldAsync(stream);

                await WorldMoveHandler.TeleportAsync(stream, adonde);
                Console.WriteLine($"[PNJ] Réponse {reply} : mène à la carte {adonde}.");
                return;
            }

            // ¿Esta respuesta lleva a otra frase? Es lo único que hace de esto una conversación en
            // vez de una pregunta suelta, y sólo lo puede decir el árbol escrito a mano: el cliente
            // trae las frases y las respuestas pero nunca cuál va con cuál.
            if (await SeguirLaConversacionAsync(stream, reply)) return;

            CerrarConversacion();

            if (!kldDejaParti) await EnvoyerKldAsync(stream);

            if (reply != KamasMountainReply)
            {
                Console.WriteLine($"[PNJ] Réponse {reply} : ne donne rien.");
                return;
            }

            if (!Securite.Controles.ControleDialogue.Accepte(conQuienHabla, reply)) return;

            GameState.Kamas += KamasMountainReward;
            DatabaseManager.SaveCurrentCharacter();

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(GameState.Kamas)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(
                    ConnectionProtocol.KamasReceivedMessage, KamasMountainReward.ToString())));

            Console.WriteLine($"[PNJ] La montagne de kamas paie {KamasMountainReward} ; " +
                              $"il a maintenant {GameState.Kamas}.");
        }

        /// <summary>
        /// Si la respuesta elegida lleva a otra frase, la manda y dice que sí.
        /// </summary>
        /// <remarks>
        /// Devuelve <c>false</c> cuando la conversación termina aquí, que es lo que pasa con todo
        /// NPC sin árbol escrito: entonces el que llama cierra con el kld como siempre.
        ///
        /// El ioy no dice de qué NPC viene ni de qué frase, así que se sitúa por el estado de
        /// sesión. Si no cuadra —el jugador tiene otra ventana abierta, o ninguna— se cierra, que
        /// es lo seguro: dejar la ventana puesta es dejarla sin salida.
        /// </remarks>
        /// <summary>
        /// D1b-208 : la conversation s'arrête-t-elle après cette réponse ? Oui sauf si l'arbre écrit
        /// mène à une phrase suivante (ce que fait <see cref="SeguirLaConversacionAsync"/>) ou si le
        /// PNJ garde l'entrée d'un donjon (sa porte a son propre chemin de fermeture).
        /// </summary>
        internal static bool FinitApresCetteReponse(long reply)
        {
            var estado = SessionContext.State;
            long donde = estado.OpenDialogueMapId != 0 ? estado.OpenDialogueMapId : estado.MapId;
            if (DungeonManager.AtEntrance(donde) != null) return false;
            if (estado.OpenDialogueNpcId == 0 || reply == 0) return true;
            var conversacion = NpcDialogues.For(estado.OpenDialogueNpcId, estado.OpenDialogueMapId);
            var elegida = conversacion?.Line(estado.OpenDialogueMessage)?.Choice(reply);
            return elegida == null || elegida.Ends || conversacion!.Line(elegida.Next) == null;
        }

        /// <summary>
        /// Le kld de fin de dialogue de PNJ (raison 1), le seul que le jeu écoute. D1b-208 : son heure est
        /// notée, pour le renvoyer après la carte suivante si une téléportation suit (Klasmor).
        /// </summary>
        private static async Task EnvoyerKldAsync(NetworkStream stream)
        {
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed(
                    ConnectionProtocol.NpcDialogCloseReason)));
            Ajouts.Fenetres.FenetresAuChangementDeCarte.NoterKldDialogue(SessionContext.Current);
        }

        private static async Task<bool> SeguirLaConversacionAsync(NetworkStream stream, long reply)
        {
            var estado = SessionContext.State;
            if (estado.OpenDialogueNpcId == 0 || reply == 0) return false;

            var conversacion = NpcDialogues.For(estado.OpenDialogueNpcId, estado.OpenDialogueMapId);
            var frase = conversacion?.Line(estado.OpenDialogueMessage);
            var elegida = frase?.Choice(reply);
            if (elegida == null || elegida.Ends) return false;

            var siguiente = conversacion!.Line(elegida.Next);
            if (siguiente == null)
            {
                // El editor comprueba esto antes de guardar, así que llegar aquí quiere decir que
                // el fichero se editó a mano. Se dice y se cierra en vez de dejar al jugador
                // mirando una ventana que no responde.
                Console.WriteLine($"[PNJ] La réponse {reply} du PNJ {estado.OpenDialogueNpcId} mène " +
                                  $"à la phrase {elegida.Next}, qui n'est pas écrite. Fermeture.");
                return false;
            }

            estado.OpenDialogueMessage = siguiente.Message;
            await PreguntarAsync(stream, siguiente.Message,
                                 SortsApprenables.Filtrer(estado.OpenDialogueNpcId, LasQueTocan(siguiente)),
                                 Npcs.TemplateOf(estado.OpenDialogueNpcId), siguiente);

            Console.WriteLine($"[PNJ] La réponse {reply} mène à la phrase {siguiente.Message}, " +
                              $"avec {Math.Max(siguiente.Choices.Count, 1)} réponses.");
            return true;
        }

        /// <summary>
        /// Comprar (kea). El cliente manda sólo el objeto y la cantidad: el precio lo pone el
        /// servidor, que es el que mandó el catálogo.
        /// </summary>
        public static async Task BuyAsync(NetworkStream stream, byte[] payload)
        {
            byte[]? kea = ConnectionProtocol.ReadPayload(payload, Op.Kea);
            if (kea == null) return;
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Kea)) return;   // D1b-129b

            int gid = 0;
            long quantity = 1;
            foreach (var field in ProtoMessage.Parse(kea).Fields)
            {
                if (field.WireType != 0) continue;
                if (field.FieldNumber == 1) gid = (int)field.VarIntValue;
                else if (field.FieldNumber == 2) quantity = field.VarIntValue;
            }

            if (gid == 0 || quantity <= 0) return;
            // Un familier à la fois : il ne s'empile pas, chacun a sa ligne (étape D1b-75).
            if (quantity > 1 && !Ajouts.Familiers.EmpilageFamiliers.Empilable(gid)) quantity = 1;

            if (OpenShop == 0)
            {
                Console.WriteLine($"[PNJ] Achat de l'objet {gid} sans boutique ouverte.");
                return;
            }

            // Y que el vendedor siga estando donde está el jugador.
            //
            // La tienda se quedaba abierta al cambiar de mapa —Forget() existía pero no lo
            // llamaba nadie— así que se podía hablar con un vendedor, irse andando tres mapas y
            // seguir comprando de su catálogo desde el otro lado del mundo. Mirar sólo
            // «OpenShop != 0» no basta: eso dice que hubo una tienda, no que la haya ahora.
            //
            // Se comprueba aquí y no sólo al cambiar de mapa a propósito. Acordarse de llamar a
            // Forget() en los siete sitios desde los que se cambia de mapa —andar, zaap, zaapi,
            // puerta de mazmorra, casa, anomalía, fin de combate— es acordarse siete veces; esto
            // es una sola y no depende de por dónde se haya salido.
            //
            // Étape D1b-129b : et que ce soit le même marchand. Le numéro d'acteur se répète d'une carte à l'autre
            // (-1, -2…), et le clic sur un PNJ prend la carte envoyée par le client : ouvrir la boutique d'une
            // autre carte puis acheter ici passait si un PNJ quelconque portait le même numéro.
            var vendeurIci = Managers.Npcs.Find(SessionContext.State.MapId, OpenShop);
            if (vendeurIci == null || vendeurIci.NpcId != OpenShopNpc)
            {
                Console.WriteLine($"[PNJ] Le vendeur {OpenShopNpc} n'est pas sur la carte " +
                                  $"{SessionContext.State.MapId} : la boutique se ferme.");
                Forget();
                return;
            }

            // Que el vendedor que está abierto lo tenga de verdad: el catálogo lo mandamos nosotros,
            // así que pedir otra cosa no es una compra válida.
            bool onSale = false;
            foreach (int sold in NpcShops.CatalogueOf(OpenShopNpc))
            {
                if (sold == gid) { onSale = true; break; }
            }
            if (!onSale)
            {
                Console.WriteLine($"[PNJ] Le vendeur {OpenShopNpc} ne vend pas l'objet {gid}.");
                await TextesRefus.DireAsync(stream, "pnj.achat.non_vendu");
                return;
            }

            // Con qué se paga aquí. Sin tienda de fichas es lo de siempre: kamas.
            var tokenShop = TokenShops.Of(OpenShopNpc);
            long unitaire = tokenShop == null ? NpcShops.PriceOf(gid) : TokenShops.PriceOf(tokenShop, gid);

            // Étape D1b-129b : la route de l'aiguillage ne voit pas toutes les trames, la garde est donc aussi ici.
            if (Ajouts.VentePnj.GardeAchatPnj.Impossible(quantity, unitaire, tokenShop != null,
                    Ajouts.VentePnj.ReglagesAchatPnj.QuantiteMax()) is { } motif)
            {
                Securite.Controles.Triches.Refuser("Achat chez un PNJ", motif);
                return;
            }
            long price = unitaire * quantity;

            // La pila de fichas del jugador, si es que la tiene. Se busca por plantilla en el
            // inventario: una ficha es un recurso y se apila, así que hay una sola.
            long tokenUid = 0;
            int tokenLeft = 0;
            if (tokenShop != null)
            {
                foreach (var item in GameState.GetInventoryCopy())
                {
                    if (item.ItemId != tokenShop.TokenGid || item.Position != Equipment.Bag) continue;
                    tokenUid = item.Uid;
                    tokenLeft = item.Quantity;
                    break;
                }

                if (tokenUid == 0 || tokenLeft < price)
                {
                    Console.WriteLine($"[PNJ] L'objet {gid} coûte {price} jeton(s) de " +
                                      $"{tokenShop.TokenGid} et il n'y en a que {tokenLeft}.");
                    await TextesRefus.DireAsync(stream, "pnj.achat.pas_assez_jetons", price);
                    return;
                }
            }
            else if (GameState.Kamas < price)
            {
                Console.WriteLine($"[PNJ] L'objet {gid} coûte {price} et il n'y a que {GameState.Kamas}.");
                await TextesRefus.DireAsync(stream, "pnj.achat.pas_assez_kamas", price);
                return;
            }

            // Étape D1b-129b : les jetons partent d'abord, et seulement si la base en a assez. Avant, l'objet était
            // donné puis la pile retirée sans lire le résultat ; une pile plus petite en base que le prix partait
            // en entier et l'objet restait.
            Ajouts.VentePnj.PaiementJetons.Retrait? jetonsPayes = null;
            if (tokenShop != null)
            {
                jetonsPayes = Ajouts.VentePnj.PaiementJetons.Retirer(DatabaseManager.WorldConnectionString,
                    GameState.CharacterId, tokenUid, (int)price);
                if (!jetonsPayes.Ok)
                {
                    Console.WriteLine($"[PNJ] L'objet {gid} coûte {price} jeton(s) : la pile {tokenUid} ne les a pas en base.");
                    GameState.SetInventory(DatabaseManager.LoadInventory(GameState.CharacterId));
                    return;
                }
            }

            string effects = NpcShops.EffectsOf(gid);

            // Étape D1b-98 : l'achat rejoint la pile identique du sac au lieu d'une ligne neuve.
            long uid = Ajouts.Objets.RegroupementPiles.PileDe(GameState.CharacterId, gid, effects);
            int dansLaPile = uid == 0 ? -1 : Ajouts.Objets.RegroupementPiles.Ajouter(GameState.CharacterId, uid, (int)quantity);
            if (dansLaPile > 0)
            {
                var enMemoire = Equipment.ByUid(uid);
                if (enMemoire != null) enMemoire.Quantity = dansLaPile;
                else Equipment.Add(uid, gid, dansLaPile, Equipment.Bag, effects);
                GameState.SetInventory(DatabaseManager.LoadInventory(GameState.CharacterId));
            }
            else
            {
                uid = NextUid();
                if (!DatabaseManager.InsertCharacterItem(uid, GameState.CharacterId, gid, (int)quantity,
                                                         Equipment.Bag, effects))
                {
                    Console.WriteLine($"[PNJ] Impossible d'enregistrer l'objet {gid}.");
                    if (jetonsPayes != null)
                        Ajouts.VentePnj.PaiementJetons.Rendre(DatabaseManager.WorldConnectionString,
                            GameState.CharacterId, tokenUid, (int)price, jetonsPayes);
                    return;
                }

                effects = Ajouts.Familiers.NaissanceFamiliers.EffetsAJour(uid, effects) ?? effects; // D1b-68 : familier neuf
                Equipment.Add(uid, gid, (int)quantity, Equipment.Bag, effects);
            }

            if (tokenShop == null)
            {
                GameState.Kamas -= price;
                DatabaseManager.SaveCurrentCharacter();
            }
            else
            {
                // Las fichas ya se quitaron de la base antes de dar el objeto (D1b-129b, PaiementJetons) ;
                // aquí sólo se pone al día lo que hay en memoria.
                Equipment.Remove(tokenUid, (int)price);
                tokenLeft -= (int)price;
                GameState.SetInventory(DatabaseManager.LoadInventory(GameState.CharacterId));
            }

            var bought = new HavenBagStore.StoredItem
            {
                Uid = uid,
                Gid = gid,
                Quantity = dansLaPile > 0 ? dansLaPile : (int)quantity,
                Effects = effects,
            };

            // El orden es el medido, y las dos tandas de ivf/iun también: el servidor real las manda
            // idénticas antes y después del kdg. Como las dos llevan el total y no un incremento,
            // repetirlas no descuadra nada.
            long capacity = Astresang.Server.Managers.PodsPersonnage.Max();

            if (tokenShop == null)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(
                        ConnectionProtocol.PurchaseMessage,
                        gid.ToString(), uid.ToString(), quantity.ToString(), price.ToString())));

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(GameState.Kamas)));
            }
            else
            {
                // El aviso de la compra en fichas y el nuevo total de la pila. El ivj lleva LO QUE
                // QUEDA, no lo gastado: se ve en el mercadillo de runas de la captura, donde una
                // misma pila va 107 -> 117 -> 217 -> 1217.
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(
                        ConnectionProtocol.TokenPurchaseMessage,
                        gid.ToString(), uid.ToString(), quantity.ToString(), price.ToString(),
                        tokenShop.TokenGid.ToString(), "0")));

                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ivj,
                        ConnectionProtocol.BuildItemQuantity(tokenUid, tokenLeft)));
            }

            // D1b-99 : une pile du sac qui grandit reçoit ivj (son total) ; iua sur un uid déjà affiché
            // ajoute sa quantité à ce que le jeu montre (D1b-17).
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, dansLaPile > 0
                ? ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(uid, dansLaPile))
                : ConnectionProtocol.Push(Op.Iua, ConnectionProtocol.BuildItemArrived(3, bought)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, capacity)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Kdg));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(GameState.Kamas)));

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, capacity)));

            Console.WriteLine(tokenShop == null
                ? $"[PNJ] Objet {gid} x{quantity} acheté (uid {uid}) pour {price} ; " +
                  $"il reste {GameState.Kamas} kamas."
                : $"[PNJ] Objet {gid} x{quantity} acheté (uid {uid}) pour {price} jeton(s) " +
                  $"de {tokenShop.TokenGid} ; il reste {tokenLeft}.");
        }

        /// <summary>
        /// El botón de cerrar de la tienda (kla vacío).
        ///
        /// El cliente lo manda DOS veces seguidas, separadas menos de un milisegundo, y el servidor
        /// real contesta un solo khd. Por eso se cierra a la primera y la segunda se cae sola: al
        /// no haber ya tienda abierta, GameNodeProxy la lleva al zaap y ése tampoco tiene nada
        /// abierto.
        /// </summary>
        public static async Task CloseShopAsync(NetworkStream stream)
        {
            OpenShop = 0;
            OpenShopNpc = 0;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildShopClosed()));
        }

        /// <summary>
        /// Al cambiar de mapa no queda nada abierto: ni la tienda ni la conversación.
        /// </summary>
        /// <remarks>
        /// La conversación se limpia aquí desde que la X de un diálogo se atiende ANTES que la del
        /// zaap. Con el estado rancio —el jugador abre una conversación y se va sin cerrarla— la
        /// siguiente X, la que era del zaap, se la quedaría el diálogo y la lista de destinos no
        /// se cerraría. Es el mismo fallo que tenía la X del diálogo, del revés.
        ///
        /// Y se llama desde donde se manda la lista de actores, que es por donde pasan las cinco
        /// maneras de llegar a un mapa. El comentario anterior decía que lo llamaban
        /// WorldMoveHandler y FightHandler; lo de FightHandler no era cierto, no hay ninguna
        /// llamada suya en todo el repositorio.
        ///
        /// BuyAsync vuelve a comprobar que el vendedor esté en el mapa: esto es por orden, no por
        /// seguridad, y de la seguridad se encarga quien cobra.
        /// <para>Étape D1b-106 : la tienda ya no se olvida aquí en silencio (el cliente se quedaba con la
        /// ventana abierta, sin khd). La cierra, con su khd, Ajouts.Fenetres.FenetresAuChangementDeCarte
        /// en cuanto se enseña el mapa nuevo.</para>
        /// </remarks>
        public static void Forget()
        {
            CerrarConversacion();
        }

        /// <summary>
        /// El uid del objeto que se acaba de comprar.
        ///
        /// Esto leia MAX(Uid) de la base en cada compra, lo cual repartia bien pero no era
        /// atomico: dos compras a la vez leen el mismo maximo y devuelven el mismo numero, y la
        /// segunda pisa la fila de la primera. Ahora lo reparte DatabaseManager para todo el
        /// servidor, de una vez y con un contador.
        /// </summary>
        private static long NextUid() => DatabaseManager.NextItemUid();
    }
}
