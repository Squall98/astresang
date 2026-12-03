using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Alignements;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Network;
using Astresang.World.Quests;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// The quest engine: what a character has in hand, and what moves it on.
    /// </summary>
    /// <remarks>
    /// Two halves that must not be confused. The <b>catalogue</b> is Ankama's — 1,976 quests, the
    /// same for everybody, read once at startup and never written — so it is static. The
    /// <b>progress</b> is one player's, so it lives on <see cref="SessionState"/> and is reached
    /// through <c>SessionContext.State</c>. Putting progress in a static field is the exact bug
    /// the August 2026 session refactor removed, and it would not show up with one client
    /// connected: talking to an NPC would advance somebody else's quest.
    ///
    /// The rules about what happens live in <see cref="QuestLog"/>, in the shared project, where
    /// they can be tested without a server. This class is the join between those rules, the
    /// database and the wire, and it owns exactly one thing of its own: the decision of which
    /// packets each change is worth.
    /// </remarks>
    public static class Quests
    {
        /// <summary>
        /// Volatile, and assigned only once <see cref="QuestCatalogue"/> is fully built: readers
        /// take no lock, so this assignment is what publishes the catalogue to them. Without it a
        /// reader could hold a non-null Book whose innards were still being filled in.
        /// </summary>
        private static volatile QuestCatalogue? _book;
        private static readonly object _loadLock = new object();

        /// <summary>Line of dialogue to the steps it hands over.</summary>
        /// <remarks>
        /// Built once at load. The catalogue itself has no index from a dialogue line back to a
        /// step — only <c>Of(questId)</c> and <c>Step(stepId)</c> — and asking the question the
        /// other way round on every line of every conversation would walk 2,225 steps each time.
        ///
        /// A list rather than a single step because nothing guarantees a line belongs to one quest,
        /// and 1,260 steps declare one. Measured on the real catalogue it is one step per line
        /// everywhere, but a data file is not a promise.
        /// </remarks>
        private static readonly Dictionary<long, List<QuestStep>> HandedOverBy
            = new Dictionary<long, List<QuestStep>>();

        /// <summary>Ankama's catalogue. Null until <see cref="Load"/> has run.</summary>
        public static QuestCatalogue? Book => _book;

        public static bool Ready => _book != null && _book.Ready;

        /// <summary>This character's log. Null before entering the world.</summary>
        public static QuestLog? Log => SessionContext.State.Quests;

        /// <summary>
        /// Reads the catalogue. Once, at startup: it is 3 MB of JSON and it never changes.
        /// </summary>
        /// <remarks>
        /// THE CATALOGUE IS PUBLISHED LAST, once its two side tables are built. It used to be
        /// assigned the moment it was constructed, several lines before HandedOverBy and GivenBy
        /// were filled from it, so anybody who checked Ready in that window got a catalogue whose
        /// indexes were still empty -- an NPC that hands over a quest step would have had nothing
        /// to hand over, and said nothing about it.
        /// </remarks>
        public static void Load()
        {
            if (_book != null) return;
            lock (_loadLock)
            {
                if (_book != null) return;

                // No ClientText: the server has no use for translated quest names, and handing it
                // one would make it read a 339,342-entry language file it would never look at.
                var book = new QuestCatalogue(null, Console.WriteLine);
                if (!book.Ready)
                {
                    Console.WriteLine("[Quêtes] Pas de catalogue. Personne ne pourra prendre une quête.");
                    _book = book;   // published anyway: Ready stays false and Load does not retry
                    return;
                }

                Build(book);
                _book = book;
            }
        }

        /// <summary>Fills the indexes that hang off the catalogue, before it is published.</summary>
        private static void Build(QuestCatalogue book)
        {
            HandedOverBy.Clear();
            foreach (var quest in book.All())
            {
                foreach (var step in quest.Steps)
                {
                    if (step.DialogId <= 0) continue;

                    if (!HandedOverBy.TryGetValue(step.DialogId, out var steps))
                    {
                        HandedOverBy[step.DialogId] = steps = new List<QuestStep>();
                    }

                    steps.Add(step);
                }
            }

            GivenBy.Clear();
            foreach (var quest in book.All())
            {
                foreach (var giver in quest.Givers)
                {
                    if (giver.NpcId == 0) continue;
                    if (!GivenBy.TryGetValue(giver.NpcId, out var mine))
                    {
                        GivenBy[giver.NpcId] = mine = new List<(int, long)>();
                    }

                    mine.Add((quest.Id, giver.MapId));
                }
            }

            // Étape D1b-156 : la phrase de la quête dite par un autre PNJ posé sur la carte du donneur.
            int voisins = 0;
            if (Reglage(ReglagePhraseDuVoisin, true))
            {
                foreach (var quest in book.All())
                {
                    foreach (var (npcId, mapId) in VoisinsQuiDisentLaPhrase(quest, Npcs.OnMap, Npcs.TemplateOf))
                    {
                        if (!GivenBy.TryGetValue(npcId, out var mine)) GivenBy[npcId] = mine = new List<(int, long)>();
                        if (!mine.Contains((quest.Id, mapId))) { mine.Add((quest.Id, mapId)); voisins++; }
                    }
                }
            }
            if (voisins > 0) Console.WriteLine($"[Quêtes] {voisins} quête(s) données par un voisin du donneur qui a leur phrase.");

            _donneursDuRepli = DonneursDuRepli().Where(d => book.Of(d.Quete) != null).ToLookup(d => d.Pnj);

            Bindings = QuestBindingContent.Load(
                Astresang.Launcher.Paths.ContentFile(QuestBindingContent.AuthoredFile),
                Console.WriteLine);

            Complements = QuestSupplements.Load(
                Astresang.Launcher.Paths.ContentFile(QuestSupplements.AuthoredFile),
                Console.WriteLine);

            Console.WriteLine($"[Quêtes] {book.QuestCount:N0} quêtes, {book.StepCount:N0} étapes, " +
                              $"{HandedOverBy.Count:N0} répliques qui en donnent une, " +
                              $"{GivenBy.Count:N0} PNJ qui les donnent.");

            if (Bindings.Count > 0)
            {
                Console.WriteLine($"[Quêtes] {Bindings.Count} objectif(s) liés à un élément cliquable, " +
                                  $"dans {Bindings.ElementCount} élément(s).");
            }
        }

        /// <summary>
        /// Puts this character's quest log on, from the database.
        /// </summary>
        /// <remarks>
        /// Called on entering the world. It replaces the log rather than adding to it, because the
        /// same connection can go back to the character list and come in with a different
        /// character of the same account — and a log that was merged instead of replaced would give
        /// the second one the first one's quests.
        /// </remarks>
        public static void LoadFrom(long characterId)
        {
            if (_book == null || !_book.Ready)
            {
                SessionContext.State.Quests = null;
                return;
            }

            var log = new QuestLog(_book,
                () => SessionContext.State.CharacterLevel,
                () => SessionContext.State.MapId);

            int rows = 0;
            foreach (var row in DatabaseManager.LoadQuestProgress(characterId))
            {
                log.Restore(row.QuestId, row.StepId, row.Objectives, row.Completed);
                rows++;
            }

            log.FactsFor = questId => FaitsPour(log, questId);
            ServiceAlignement.Lier(log, SessionContext.State);
            log.Items = id => Reglage(ReglageObjetVerifie, false) ? ObjetsPortes(id) : null;
            log.BreedOf = () => Reglage(ReglageClasseVerifiee, false) ? SessionContext.State.Breed : null;
            log.ServerTypeOf = TypeDuServeur;   // D1b-235 (DV.214) : SC=5 (Osatopia) refusé sur un serveur classique
            log.Achievements = id => SessionContext.State.Achievements?.Has(id);   // D1b-235 lot 6 : OA des conditions de prise (2051…)
            SessionContext.State.Quests = log;
            if (rows > 0) Console.WriteLine($"[Quêtes] {rows} dans le journal du personnage {characterId}.");
        }

        /// <summary>The steps a line of dialogue hands over. Empty for the other 53,777 lines.</summary>
        public static IReadOnlyList<QuestStep> StepsHandedOverBy(long dialogId)
            => HandedOverBy.TryGetValue(dialogId, out var steps)
                ? steps
                : (IReadOnlyList<QuestStep>)Array.Empty<QuestStep>();

        /// <summary>
        /// The player is talking to an NPC. Tick off any objective that just wanted that.
        /// </summary>
        /// <remarks>
        /// Types 1 and 9 — "go and see #1" and "go back and see #1" — are 5,012 of the 15,547
        /// objectives, the second biggest kind after free text, and nothing was closing them.
        /// Without this a quest whose next step is "go and see Tek Abir" stops there for ever,
        /// however faithfully its dialogue is written.
        ///
        /// Only the step in hand is looked at, which <see cref="QuestLog.Tick"/> enforces anyway:
        /// walking past an NPC a later step will want must not skip the steps in between.
        /// </remarks>
        public static async Task OnTalkingToAsync(NetworkStream stream, int npcId)
        {
            await Ajouts.Commun.Accroches.PublierPnjParleAsync(Network.SessionContext.Current, npcId, Network.SessionContext.State.MapId); // étape D1b-217
            var log = Log;
            if (log == null || _book == null || npcId == 0) return;

            foreach (var run in new List<QuestRun>(log.Doing()))
            {
                var step = _book.Step(run.StepId);
                if (step == null) continue;

                foreach (var objective in step.Objectives)
                {
                    if (objective.NpcId != npcId) continue;
                    if (run.Done.Contains(objective.Id)) continue;   // déjà fait : ses objets ne se reprennent pas (D1b-127)
                    // VS6 : l'objectif d'un combat à vagues lancé par la réponse de CE PNJ se ferme à la victoire, pas à
                    // l'ouverture du dialogue (sinon la prise passait la suite de l'étape et le combat n'était plus offert).
                    if (ObjectifDuCombatChezCePnj(run.QuestId, objective.Id, npcId, SessionContext.State.MapId)) continue;
                    if (!CarteDeLObjectifVaut(objective.MapId, SessionContext.State.MapId)
                        && !PnjAilleursSeulement(npcId, objective.MapId)) continue;

                    // "Bring me five ortie" and "show me the ring" name the same NPC as "come and
                    // see me", and turning up empty-handed must not tick them off.
                    var exigences = objective.ItemId == 0 ? Array.Empty<(int, int)>()
                        : new[] { (objective.ItemId, Math.Max(1, objective.ItemCount)) };
                    if (objective.ItemId != 0 && Equipment.HowMany(objective.ItemId) < exigences[0].Item2) continue;
                    await ValiderAvecObjetsAsync(stream, run.QuestId, objective.Id, exigences, objective.ConsumesItems,
                        Complements.OnHandover(objective.Id));
                }

                // And the free-text ones that are a conversation in all but the catalogue's type:
                // "Parler à un vieux de la vieille" is a talk objective Ankama wrote as prose.
                foreach (var objective in step.Objectives)
                {
                    var binding = Liaison(objective.Id);
                    if (binding == null || binding.Kind != QuestBindingKind.Talk) continue;
                    // Étape D1b-235 : un PNJ parmi ceux de la liaison, chacun sur sa carte.
                    if (!binding.WantsNpc(npcId, SessionContext.State.MapId)) continue;
                    // Étape D1b-235c : une liaison qui attend une réplique précise se ferme au choix de la réplique.
                    if (binding.ReplyFor(npcId) != 0) continue;
                    if (ObjectifDuCombatChezCePnj(run.QuestId, binding.ObjectiveId, npcId, SessionContext.State.MapId)) continue;   // VS6

                    await CloseAsync(stream, binding, npcId);
                }
            }
        }

        /// <summary>
        /// Étape D1b-235c (lot 10) : le joueur a choisi une réplique dans la conversation d'un PNJ. Les liaisons « talk »
        /// qui attendent cette réplique de ce PNJ se ferment (les Cavaliers de 2138, chacun avec sa réplique). Vrai si une
        /// s'est fermée ; la conversation continue comme d'habitude.
        /// </summary>
        public static async Task<bool> OnReplyChosenAsync(NetworkStream stream, int npcId, long reply)
        {
            var log = Log;
            if (log == null || _book == null || npcId == 0 || reply == 0) return false;
            bool ferme = false;
            foreach (var run in new List<QuestRun>(log.Doing()))
            {
                var step = _book.Step(run.StepId);
                if (step == null) continue;
                foreach (var objective in step.Objectives)
                {
                    var binding = Liaison(objective.Id);
                    if (binding == null || binding.Kind != QuestBindingKind.Talk) continue;
                    if (!binding.WantsNpc(npcId, SessionContext.State.MapId) || binding.ReplyFor(npcId) != reply) continue;
                    if (await CloseAsync(stream, binding, npcId)) ferme = true;
                }
            }
            if (ferme) Console.WriteLine($"[Quêtes] La réplique {reply} du PNJ {npcId} ferme un objectif (liaison « talk »).");
            return ferme;
        }

        /// <summary>
        /// Étape D1b-235c (lot 10) : un objet vient d'être équipé. Les liaisons « equip » de l'étape en cours se ferment
        /// (tutoriel 2511, « Équiper des objets en prévision du prochain combat ») ; avec « item », seulement ce modèle.
        /// </summary>
        public static async Task<bool> OnItemEquippedAsync(NetworkStream stream, int itemTemplate)
        {
            var log = Log;
            if (log == null || _book == null) return false;
            bool ferme = false;
            foreach (var run in new List<QuestRun>(log.Doing()))
            {
                var step = _book.Step(run.StepId);
                if (step == null) continue;
                foreach (var objective in step.Objectives)
                {
                    var binding = Liaison(objective.Id);
                    if (binding == null || binding.Kind != QuestBindingKind.Equip) continue;
                    if (binding.UseItemId != 0 && binding.UseItemId != itemTemplate) continue;
                    if (binding.MapId != 0 && binding.MapId != SessionContext.State.MapId) continue;
                    if (await CloseAsync(stream, binding)) ferme = true;
                }
            }
            if (ferme) Console.WriteLine($"[Quêtes] L'objet {itemTemplate} équipé ferme un objectif (liaison « equip »).");
            return ferme;
        }

        /// <summary>
        /// Étape D1b-235c (lot 10) : cette cible compte-t-elle pour ce joueur ? Elle doit être tirée pour lui (« draw »)
        /// et, pour une liaison « ordered », venir à son tour (autant de cibles déjà comptées que sa place dans la liste).
        /// </summary>
        internal static bool CibleAdmise(QuestBinding binding, int cible)
        {
            if (cible == 0) return true;
            if (!binding.IsDrawn(cible, SessionContext.State.CharacterId)) return false;
            if (!binding.Ordered) return true;
            var run = Log?.Run(binding.QuestId);
            int faites = run != null && run.Seen.TryGetValue(binding.ObjectiveId, out var vues) ? vues.Count : 0;
            return binding.IsNext(cible, faites);
        }

        /// <summary>
        /// Étape D1b-235c : cet élément de quête est-il caché à ce joueur ? Déjà compté (son groupe compris, « N différents »)
        /// ou pas tiré pour lui.
        /// </summary>
        internal static bool ElementCache(QuestBinding binding, int elementId)
        {
            int cible = binding.Cible(elementId);
            if (cible == 0) return true;
            if (binding.Needed > 1 && DejaVu(binding, cible)) return true;
            return !binding.IsDrawn(cible, SessionContext.State.CharacterId);
        }

        // ── La carte d'un objectif que le monde n'a plus (étape D1b-90) ─────────────────────────

        /// <summary>
        /// La carte que le catalogue donne à un objectif vaut-elle pour celle où est le joueur ?
        /// </summary>
        /// <remarks>
        /// Le catalogue d'Ankama nomme parfois une carte que le monde du client figé n'a pas (50
        /// objectifs) : les huit de l'étape 2249, « L'anneau de tous les dangers » du tutoriel, visent
        /// 153093380, l'ancienne salle des métiers, sans coordonnées. Le PNJ 2895 qu'ils nomment est
        /// en 241440769 : la quête 1630 l'y fait donneur, les captures l'y posent, et le premier
        /// objectif de l'étape (9655, « Entrer dans la salle des métiers ») mène à cette carte. Exiger
        /// une carte absente fermait l'objectif pour toujours ; elle ne contraint donc plus rien, et
        /// aucune carte n'est devinée : le PNJ ne se parle de toute façon que là où il est posé.
        /// Monde non chargé (tests, outils) : la carte est exigée comme avant.
        /// </remarks>
        public static bool CarteDeLObjectifVaut(long carteObjectif, long ici, Func<long, bool>? dansLeMonde = null)
        {
            if (carteObjectif == 0 || carteObjectif == ici) return true;
            return !(dansLeMonde ?? CarteDuMonde)(carteObjectif);
        }

        /// <summary>
        /// Étape D1b-235 : le PNJ que nomme l'objectif n'est pas posé sur la carte de l'objectif, mais ailleurs (59 objectifs :
        /// le catalogue garde une ancienne carte). Il se parle là où il est posé, comme pour une carte que le monde n'a plus ;
        /// rien n'est déplacé ni deviné. Posé nulle part : il apparaît sur la carte de l'objectif (règle d'avant).
        /// </summary>
        internal static bool PnjAilleursSeulement(int npc, long carteObjectif)
        {
            if (carteObjectif == 0 || !PoseQuelquePart(npc)) return false;
            foreach (var spawn in Npcs.Of(carteObjectif)) if (spawn.NpcId == npc) return false;
            return true;
        }

        private static bool CarteDuMonde(long carte) => !MapManager.HayMapas || MapManager.Maps.ContainsKey(carte);

        /// <summary>The bindings from free-text objectives to the things that finish them.</summary>
        public static QuestBindingBook Bindings { get; private set; } = new QuestBindingBook();

        /// <summary>Étape D1b-235 (30/11) : le camp d'alignement du joueur de la session (0 neutre, 1 Bonta, 2 Brâkmar).</summary>
        internal static int CampDuJoueur => SessionContext.State.Alignement.Camp;

        /// <summary>
        /// Étape D1b-235 (30/11) : la liaison de cet objectif pour le joueur de la session, variante de son camp comprise
        /// (« Ramener à la milice » : celle de Bonta ou celle de Brâkmar). Null : rien ne le ferme pour ce camp.
        /// </summary>
        public static QuestBinding? Liaison(int objectiveId) => Bindings.Of(objectiveId, CampDuJoueur, ClasseDuJoueur);

        /// <summary>Étape D1b-235c : la classe (race) du personnage de la session, pour les variantes « classes ».</summary>
        internal static int ClasseDuJoueur => SessionContext.State.Breed;

        /// <summary>Étape D1b-235c : cette ligne (ou variante) vaut-elle pour ce joueur (son camp ET sa classe) ?</summary>
        internal static bool Vaut(QuestBinding binding) => binding.AppliesTo(CampDuJoueur, ClasseDuJoueur);

        /// <summary>
        /// The player has clicked something a quest cares about.
        /// </summary>
        /// <remarks>
        /// This is what the tutorial capture shows and what nothing did before. Six clicks on the
        /// six elements 541424-541429, and after each one the client asks <c>ieo {1629}</c> — where
        /// has quest 1629 got to. It asks because the click moved it on.
        ///
        /// Only the step in hand counts, which <see cref="QuestLog.Tick"/> enforces: clicking a
        /// stele a later step will want must not skip the steps in between, and clicking one from a
        /// quest already finished must do nothing at all.
        ///
        /// Returns whether anything happened, so the caller knows whether the click was answered.
        /// </remarks>
        public static async Task<bool> OnInteractiveUsedAsync(NetworkStream stream, long mapId, int elementId)
        {
            var log = Log;
            if (log == null || _book == null) return false;

            // Un combat à vagues qui part d'un clic, le coffre d'« Énergie renouvelable » (D1a-35b).
            foreach (var combat in WaveFightsInHand())
            {
                if (combat.Lancement != "element" || combat.Carte != mapId) continue;
                if (await LaunchWaveFightAsync(stream, combat)) return true;
            }

            bool moved = false;
            foreach (var binding in Bindings.At(mapId, elementId))
            {
                if (binding.Kind != QuestBindingKind.Click || !Vaut(binding)) continue;
                // Étape D1b-235c : avec des groupes, la cible est le groupe de l'élément (une salle des saisons).
                int cible = binding.Cible(elementId);
                if (cible == 0) continue;
                if (await CloseAsync(stream, binding, cible) && !binding.Continues) moved = true;
            }

            // Étape D1b-235 : ce que le clic fait apparaître (le Méryde après la prière à l'autel).
            if (moved) await PlaceWaveFightNpcsAsync(stream, mapId);

            return moved;
        }

        /// <summary>
        /// Étape D1b-235 : un objet du sac vient d'être utilisé. Les liaisons « use » de l'étape en cours qui l'attendent se
        /// ferment (« Lire le parchemin d'Aisling ») ; l'objet n'est pas consommé. Vrai si une s'est fermée.
        /// </summary>
        public static async Task<bool> OnItemUsedAsync(NetworkStream stream, int itemTemplate)
        {
            var log = Log;
            if (log == null || _book == null || itemTemplate == 0) return false;
            bool ferme = false;
            foreach (var run in new List<QuestRun>(log.Doing()))
            {
                var step = _book.Step(run.StepId);
                if (step == null) continue;
                foreach (var objective in step.Objectives)
                {
                    var binding = Liaison(objective.Id);
                    if (binding == null || binding.Kind != QuestBindingKind.Use || binding.UseItemId != itemTemplate) continue;
                    if (binding.MapId != 0 && binding.MapId != SessionContext.State.MapId) continue;
                    if (await CloseAsync(stream, binding)) ferme = true;
                }
            }
            if (ferme) Console.WriteLine($"[Quêtes] L'objet {itemTemplate} utilisé ferme un objectif (liaison « use »).");
            return ferme;
        }

        /// <summary>
        /// Un objet vient d'être fabriqué : les objectifs « Fabriquer » (type 17) qui l'attendent
        /// (étape D1b-127). Le jeu ne les dit jamais finis hors du tutoriel : c'est au serveur de le voir.
        /// </summary>
        public static async Task OnCraftedAsync(NetworkStream stream, int itemId, int count)
        {
            var log = Log;
            if (log == null || _book == null) return;

            foreach (var (quete, objectif) in FabricationsAttendues(log, _book, itemId, count))
                await TickAsync(stream, quete, objectif);
        }

        /// <summary>Les objectifs « Fabriquer » que cette fabrication remplit. Pure, pour les tests.</summary>
        public static List<(int Quete, int Objectif)> FabricationsAttendues(QuestLog log, QuestCatalogue book,
                                                                            int itemId, int count)
        {
            var remplis = new List<(int, int)>();
            foreach (var run in log.Doing())
            {
                var step = book.Step(run.StepId);
                if (step == null) continue;

                foreach (var objective in step.Objectives)
                {
                    if (objective.TypeId != QuestCatalogue.CraftItem || run.Done.Contains(objective.Id)) continue;
                    if (objective.ItemId == itemId && count >= objective.ItemCount) remplis.Add((run.QuestId, objective.Id));
                }
            }

            return remplis;
        }

        private static MagasinObjetsDeQuete.Mouvements? EnregistrerObjets(QuestRun? avant, QuestRun apres,
            IReadOnlyList<(int Item, int Count)> exigences, bool consommer, IReadOnlyList<(int Item, int Count)> objets)
        {
            long personnage = SessionContext.State.CharacterId;
            if (personnage <= 0) return null;
            try
            {
                var dons = new List<MagasinObjetsDeQuete.Don>();
                foreach (var (item, count) in objets)
                {
                    if (!DatabaseManager.TryGetItemTemplateEffects(item, out string effets)) return null;
                    if (EmpilageFamiliers.Empilable(item))
                        dons.Add(new(item, count, effets, DatabaseManager.NextItemUid(), RegroupementPiles.Actif()));
                    else
                        for (int n = 0; n < count; n++)
                            dons.Add(new(item, 1, effets, DatabaseManager.NextItemUid(), false));
                }
                return MagasinObjetsDeQuete.Enregistrer(DatabaseManager.WorldConnectionString, personnage, avant, apres,
                    exigences, consommer, dons);
            }
            catch (Exception ex) { Console.WriteLine($"[Quêtes] Écriture de la quête {apres.QuestId} : {ex.GetType().Name}"); }
            return null;
        }

        private static List<byte[]> AppliquerMouvements(MagasinObjetsDeQuete.Mouvements mouvements)
        {
            var trames = new List<byte[]>();
            long personnage = SessionContext.State.CharacterId;
            foreach (var retrait in mouvements.Retraits)
            {
                Equipment.Remove(retrait.Uid, retrait.Quantite);
                trames.Add(retrait.Reste == 0
                    ? ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(retrait.Uid))
                    : Equipment.LeftOf(retrait.Uid, retrait.Reste));
            }
            foreach (var (don, stock) in mouvements.Arrivees)
            {
                if (!stock.Regroupe) Accroches.PublierObjetAjoute(personnage, stock.Uid, don.Gid, don.Quantite);
                string effets = NaissanceFamiliers.EffetsAJour(stock.Uid, don.Effets) ?? don.Effets;
                trames.Add(RegroupementPiles.Suivre(stock, don.Gid, don.Quantite, effets));
            }
            return trames;
        }

        private static async Task<bool> ValiderAvecObjetsAsync(NetworkStream stream, int quete, int objectif,
            IReadOnlyList<(int Item, int Count)> exigences, bool consommer, IReadOnlyList<(int Item, int Count)> dons,
            int cible = 0, int distinctes = 0)
        {
            var log = Log;
            if (log == null) return false;
            if (dons.Count == 0 && (!consommer || exigences.Count == 0))
            {
                var avance = log.Tick(quete, objectif, cible: cible, distinctes: distinctes);
                if (avance.Nothing) return false;
                Console.WriteLine($"[Quêtes] Objectif {objectif} de la quête {quete} fait.");   // D1b-235 : suivi
                await AfterMoveAsync(stream, quete, avance);
                await EmmenerApresAsync(stream, objectif);
                return true;
            }

            MagasinObjetsDeQuete.Mouvements? mouvements = null;
            var move = log.Tick(quete, objectif, enregistrer: (avant, apres) =>
                (mouvements = EnregistrerObjets(avant, apres, exigences, consommer, dons)) != null,
                cible: cible, distinctes: distinctes);
            if (move.Nothing || mouvements == null) return false;
            Console.WriteLine($"[Quêtes] Objectif {objectif} de la quête {quete} fait (objets).");   // D1b-235 : suivi
            foreach (var trame in AppliquerMouvements(mouvements))
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame);
            await AfterMoveAsync(stream, quete, move, dejaEnregistre: true);
            await EmmenerApresAsync(stream, objectif);
            return true;
        }

        /// <summary>Ce que le catalogue ne dit pas d'objectifs que le moteur ferme (étape D1b-127).</summary>
        public static QuestSupplements Complements { get; private set; } = new QuestSupplements();

        /// <summary>
        /// Marks a bound objective off, if this character is really on it.
        /// </summary>
        /// <remarks>
        /// The guard is the whole safety of the binding file. A row is a claim that clicking
        /// something finishes an objective; without checking the run, a player who has never taken
        /// the quest would finish an objective of it by walking past a stele, and one who finished
        /// it last week would do it again.
        /// </remarks>
        private static async Task<bool> CloseAsync(NetworkStream stream, QuestBinding binding, int cible = 0)
        {
            var log = Log;
            if (log == null || _book == null) return false;

            // Étape D1b-235 (30/11) : la variante d'un autre camp ne ferme rien pour ce joueur.
            if (!Vaut(binding)) return false;
            // Étape D1b-235 : « N différents ». Une cible déjà comptée ne fait rien, pas même le message d'objet manquant.
            if (binding.Needed > 1 && cible != 0 && DejaVu(binding, cible)) return false;
            // Étape D1b-235c : hors tirage ou hors de son tour, la cible ne fait rien.
            if (!CibleAdmise(binding, cible)) return false;

            // Lo que hay que llevar encima. Va lo primero de todo: si no se cumple, el elemento no
            // hace NADA -- ni entrega, ni marca, ni saca al bicho --, que es la diferencia entre
            // «pulsar el tirador con la limonada» y «pulsar el tirador».
            foreach (var (item, count) in binding.Requires)
            {
                if (Equipment.HowMany(item) >= count) continue;

                Console.WriteLine($"[Quêtes] L'objectif {binding.ObjectiveId} demande {count}x{item} " +
                                  $"et le joueur ne l'a pas sur lui.");
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(
                        InfoMessages.Warning, InfoMessages.MissingItem)));
                return false;
            }

            // Un elemento que entrega la misión: se coge aquí y se acaba: no hay objetivo que
            // marcar todavía, porque el primer paso empieza justo ahora.
            if (binding.Starts != 0)
            {
                if (log.Run(binding.Starts) != null) return false;

                // Dit après le départ (étape D1b-118) : une quête refusée sur sa condition (avis de
                // Brâkmar à un neutre) ne « commence » pas ; StartAsync dit alors pourquoi.
                bool donnee = await StartAsync(stream, binding.Starts);
                if (donnee) Console.WriteLine($"[Quêtes] La quête {binding.Starts} commence au clic sur un élément.");
                return donnee;
            }

            var run = log.Run(binding.QuestId);
            if (run == null || run.Finished) return false;
            if (run.Done.Contains(binding.ObjectiveId)) return false;

            // Étape D1b-235 (30/11) : « Ramener X à la milice » attend que X soit capturé.
            if (binding.After != 0 && !run.Done.Contains(binding.After)) return false;

            var step = _book.Step(run.StepId);
            if (step == null) return false;

            bool wanted = false;
            foreach (var objective in step.Objectives)
            {
                if (objective.Id == binding.ObjectiveId) { wanted = true; break; }
            }

            if (!wanted) return false;

            // Étape D1b-235 : avant la N-ième cible, l'objectif avance sans se fermer : rien n'est pris ni donné, rien ne sort.
            if (binding.Needed > 1 && cible != 0 && !DerniereCible(run, binding))
                return await ValiderAvecObjetsAsync(stream, binding.QuestId, binding.ObjectiveId,
                    Array.Empty<(int, int)>(), false, Array.Empty<(int, int)>(), cible, binding.Needed);

            if (!await ValiderAvecObjetsAsync(stream, binding.QuestId, binding.ObjectiveId,
                    binding.Requires, binding.SpendsRequired, binding.Gives, cible, binding.Needed)) return false;

            if (binding.SpawnsMonster != 0)
                await SpawnAsync(stream, binding);

            return true;
        }

        /// <summary>Étape D1b-235 : cette cible d'une liaison « N différents » est-elle déjà comptée pour ce personnage ?</summary>
        internal static bool DejaVu(QuestBinding binding, int cible)
        {
            var run = Log?.Run(binding.QuestId);
            return run != null && run.Seen.TryGetValue(binding.ObjectiveId, out var vues) && vues.Contains(cible);
        }

        /// <summary>Étape D1b-235 : la prochaine cible nouvelle ferme-t-elle l'objectif « N différents » ?</summary>
        internal static bool DerniereCible(QuestRun run, QuestBinding binding)
            => (run.Seen.TryGetValue(binding.ObjectiveId, out var vues) ? vues.Count : 0) + 1 >= binding.Needed;

        /// <summary>
        /// Saca al monstruo que un elemento hace aparecer, y hace que el cliente lo vea.
        /// </summary>
        /// <remarks>
        /// Hay que reenviar la lista de actores. El grupo se dibuja cuando se carga el mapa, y aquí
        /// el jugador ya está plantado en él: sin esto el bicho existe para el servidor y no está
        /// en la pantalla, que es la peor de las dos mitades.
        ///
        /// Se manda sólo a quien lo ha provocado. Es su misión, su elemento y su bicho; a los demás
        /// no les aparece nada en mitad del mapa.
        /// </remarks>
        private static async Task SpawnAsync(NetworkStream stream, QuestBinding binding)
        {
            long mapId = SessionContext.State.MapId;
            var grupo = MobSpawnManager.SpawnNamed(mapId, binding.SpawnsMonster, binding.SpawnsCount);

            if (grupo == null)
            {
                Console.WriteLine($"[Quêtes] L'objectif {binding.ObjectiveId} devait faire apparaître le " +
                                  $"monstre {binding.SpawnsMonster} et n'a pas pu.");
                return;
            }

            var ficha = DatabaseManager.GetCharacterById(GameState.CharacterId);
            if (ficha == null) return;

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Jss, ConnectionProtocol.BuildMapActors(
                    mapId, ficha, SessionContext.State.CellId, SessionContext.State.Orientation,
                    SessionContext.Current.AccountId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildActorsComplete());

            Console.WriteLine($"[Quêtes] Le monstre {binding.SpawnsMonster} apparaît " +
                              $"(x{binding.SpawnsCount}) sur la case {grupo.CellId}.");
        }

        /// <summary>
        /// Whether this character should be shown a quest element on this map at all.
        /// </summary>
        /// <remarks>
        /// The stele appears when the quest is taken and goes when it is done, which is how the
        /// real game behaves and the reason this is asked per player rather than baked into the
        /// map. Answered from the step in hand, so it also goes as soon as that objective is
        /// ticked off rather than lingering until the whole quest ends.
        /// </remarks>
        public static bool ShouldSee(QuestBinding binding)
        {
            var log = Log;
            if (log == null || _book == null) return false;

            // Étape D1b-235 (30/11) : l'élément de la variante d'un autre camp ne se montre pas.
            if (!Vaut(binding)) return false;

            // Un elemento que ENTREGA la misión va al revés que todos los demás: se enseña
            // mientras no se tiene, y desaparece en cuanto se coge. El anuncio de la taberna no
            // puede pedir que la misión esté en curso para dejarse pulsar, porque es él quien la
            // pone en curso.
            if (binding.Starts != 0)
            {
                var yaVa = log.Run(binding.Starts);
                return yaVa == null;
            }

            // Un zaap, une porte, un livre se déclarent eux-mêmes, quête ou pas (étape D1b-127).
            if (binding.Continues) return false;

            var run = log.Run(binding.QuestId);
            if (run == null || run.Finished) return false;
            if (run.Done.Contains(binding.ObjectiveId)) return false;

            var step = _book.Step(run.StepId);
            if (step == null) return false;

            foreach (var objective in step.Objectives)
            {
                if (objective.Id == binding.ObjectiveId) return true;
            }

            return false;
        }

        /// <summary>
        /// The character has arrived on a map: whatever that finishes, and the marks for here.
        /// </summary>
        /// <remarks>
        /// Two kinds close by walking, and neither closed before:
        ///
        ///   4  "Découvrir la carte : X"   765 of the 874 carry the map on the objective itself.
        ///                                 The other 109 name it only as text and stay open.
        ///   5  "Découvrir la zone X"      five in the game, all naming a real subarea.
        ///
        /// The green marks go out from here too. They used to be sent once, on entering the world,
        /// so walking to the next map left every NPC on it unmarked until the next relog — which
        /// looked exactly like "this map has no quests".
        /// </remarks>
        public static async Task OnMapEnteredAsync(NetworkStream stream, long mapId, int subAreaId)
        {
            await Ajouts.Commun.Accroches.PublierCarteAfficheeAsync(Network.SessionContext.Current, mapId); // étape D1b-18 : après le lva de la carte
            // D1b-235 (lot T) : les quêtes sans donneur qui commencent à l'arrivée (datos/quetes_departs.json).
            if (mapId != 0) await QuetesDeparts.ALArriveeAsync(stream, mapId);
            bool advanced = false;
            var log = Log;
            if (log != null && _book != null && mapId != 0)
            {
                foreach (var run in new List<QuestRun>(log.Doing()))
                {
                    var step = _book.Step(run.StepId);
                    if (step == null) continue;

                    foreach (var objective in step.Objectives)
                    {
                        bool here = Complements.DiscoverMapOf(objective) == mapId
                                    || (subAreaId != 0 && objective.DiscoverAreaId == subAreaId);

                        if (here)
                        {
                            await TickAsync(stream, run.QuestId, objective.Id);
                            advanced = true;
                        }
                    }

                    // And the free-text ones that are an arrival: "Pénétrer dans l'antre du
                    // Milimilou", "Entrer dans la taverne d'Astrub". These are the safest kind of
                    // binding there is, because the map is not guessed — the objective carries it.
                    foreach (var objective in step.Objectives)
                    {
                        var binding = Liaison(objective.Id);
                        if (binding == null || binding.Kind != QuestBindingKind.Enter) continue;
                        if (binding.MapId != mapId) continue;

                        await CloseAsync(stream, binding);
                        advanced = true;
                    }
                }
            }

            // D1b-235 : les quêtes de camp prises avant la règle (repère et objectif de l'autre camp).
            await QuetesDeCamp.FermerAsync(stream);

            // Only when arriving actually finished something. The marks for this map went out
            // BEFORE the actor list, which is where the captures put them -- see the caller in
            // GameNodeProxy. Sending them again here every time would be a second frame per step
            // saying exactly what the first one said.
            if (advanced) await SendMarksAsync(stream, mapId);

            await PlaceWaveFightNpcsAsync(stream, mapId);

            // « Dès que vous arrivez sur la map vous êtes agressé » : ces combats n'ont personne à qui parler (D1a-35b).
            foreach (var combat in WaveFightsInHand())
            {
                if (combat.Lancement != "agression" || combat.Carte != mapId) continue;
                await LaunchWaveFightAsync(stream, combat);
                break;
            }
        }

        // ── Les combats à vagues des quêtes (étape D1a-35) ─────────────────────────────────────

        /// <summary>
        /// Les combats à vagues que ce personnage peut lancer maintenant : sa quête à l'étape du
        /// combat, et un de ses objectifs pas encore fait.
        /// </summary>
        /// <remarks>
        /// Les objectifs d'avant dans l'étape ne sont pas exigés : la plupart sont du texte libre
        /// que le serveur ne sait pas encore fermer, et les exiger bloquerait le combat pour de bon.
        /// </remarks>
        public static List<Vagues.CombatDeQuete> WaveFightsInHand(bool avecOfferts = false)
        {
            var log = Log;
            var mine = new List<Vagues.CombatDeQuete>();
            if (log == null) return mine;

            foreach (var combat in Vagues.DesQuetes)
            {
                var run = log.Run(combat.Quete);
                if (run == null || run.Finished || run.StepId != combat.Etape) continue;
                if (combat.Objectifs.Count > 0 && combat.Objectifs.TrueForAll(run.Done.Contains)
                    && !(avecOfferts && EstOffert(combat))) continue;
                mine.Add(combat);
            }
            return mine;
        }

        // VS4 : quand l'objectif du combat est « parler à ce PNJ », OnTalkingToAsync le ferme à l'ouverture du
        // dialogue, avant que la réponse n'arrive : le combat offert n'était plus « en main » et la réponse ne
        // donnait rien. On note ce qui a été offert à l'ouverture, et la réponse le retrouve.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(long, string), byte> _offerts = new();

        private static bool EstOffert(Vagues.CombatDeQuete combat)
            => _offerts.ContainsKey((GameState.CharacterId, combat.Id));

        /// <summary>Les réponses que ce PNJ doit offrir parce qu'elles lancent un combat de quête en cours.</summary>
        public static long[] WaveFightReplies(int npcId)
        {
            // D'abord la réponse qui donne une quête à vagues à ce personnage, si ce PNJ en est le
            // donneur ici (D1b-43) : c'est la même porte que celle des combats, NpcHandler n'en a qu'une.
            var replies = new List<long>(WaveQuestStartReplies(npcId, SessionContext.State.MapId));
            foreach (var combat in WaveFightsInHand())
            {
                if (combat.Lancement != "pnj" || combat.Pnj != npcId || combat.Reponse == 0) continue;
                if (combat.DansLArbre) continue;   // l'arbre écrit la montre au bon moment (D1b-127)
                if (combat.Carte != 0 && combat.Carte != SessionContext.State.MapId) continue;
                if (!replies.Contains(combat.Reponse)) replies.Add(combat.Reponse);
                _offerts[(GameState.CharacterId, combat.Id)] = 0;
            }
            return replies.ToArray();
        }

        /// <summary>
        /// Le combat de quête que cette réponse à ce PNJ lance, ou rien. La réponse que cite le
        /// guide d'abord ; à défaut, un combat dont le guide ne cite pas la réponse se lance sur
        /// n'importe laquelle. Jamais celui d'une autre carte : le même PNJ lance deux des trois
        /// combats de « SOS d'un Douzien en détresse » et deux de « Cultures et turpitudes », chacun
        /// sur la sienne, et l'un d'eux seulement a sa réponse dans le guide (D1a-35b).
        /// </summary>
        public static Vagues.CombatDeQuete? WaveFightOfReply(int npcId, long mapId, long reply)
        {
            if (npcId == 0) return null;

            // La réponse du donneur : pas un combat, la quête à prendre ; LaunchWaveFightAsync la donne (D1b-43).
            int prise = WaveQuestOfStartReply(npcId, mapId, reply);
            if (prise != 0)
                return new Vagues.CombatDeQuete { Id = PriseChezLeDonneur, Quete = prise, Lancement = PriseChezLeDonneur, Pnj = npcId, Reponse = reply };

            Vagues.CombatDeQuete? best = null;
            int bestScore = 0;
            foreach (var combat in WaveFightsInHand(avecOfferts: true))
            {
                if (combat.Lancement != "pnj" || combat.Pnj != npcId) continue;
                if (combat.Carte != 0 && combat.Carte != mapId) continue;
                int score = combat.Reponse == reply ? 4 : combat.Reponse == 0 ? 2 : 0;
                if (score == 0) continue;
                if (score > bestScore) { best = combat; bestScore = score; }
            }
            return best;
        }

        /// <summary>
        /// Lance le combat : un groupe composé hors de la carte, comme le puch maestro, et ses vagues
        /// mises de côté pour ce personnage, que la création du combat reprend (FirstDungeonWave).
        /// </summary>
        public static async Task<bool> LaunchWaveFightAsync(NetworkStream stream, Vagues.CombatDeQuete combat)
        {
            if (combat.Lancement == PriseChezLeDonneur)
            {
                Console.WriteLine($"[Vagues] Quête {combat.Quete} prise chez son donneur {combat.Pnj} (réponse {combat.Reponse}).");
                return await StartAsync(stream, combat.Quete);
            }

            if (GameState.IsInFight) return false;
            var porteur = Vagues.Porteur(combat.LesVagues);
            var group = porteur == null ? null : MobSpawnManager.ComposeOffMap(new[] { porteur.Value });
            if (group == null)
            {
                Console.WriteLine($"[Vagues] {combat.LesVagues.Nom} : aucun monstre connu pour lancer le combat.");
                return false;
            }

            long who = GameState.CharacterId;
            _offerts.TryRemove((who, combat.Id), out _);
            Console.WriteLine($"[Vagues] {combat.LesVagues.Nom} : lancé par la quête {combat.Quete}, " +
                              $"objectif(s) {string.Join(", ", combat.Objectifs)}.");
            Vagues.Prevoir(who, combat.LesVagues);
            try
            {
                await Handlers.FightHandler.InitiateFightFromMobCollision(stream, group, SessionContext.State.MapId);
            }
            finally
            {
                Vagues.OublierLePrevu(who);
            }
            return true;
        }

        /// <summary>
        /// Si ce journal de quêtes laisse entrer son personnage dans ce combat de quête, avec le groupe
        /// de celui qui le lance (D1b-84). Un combat ouvert au groupe : oui. Un combat réservé
        /// (<see cref="Vagues.RejoindreSiQuete"/>, Marteau-Aigri : « seuls ceux qui ont la quête en
        /// cours à cette étape ou l'ont déjà terminée peuvent […] entrer dans votre combat ») : la
        /// quête à cette étape, à une étape d'après, ou finie.
        /// </summary>
        public static bool PeutRejoindre(QuestLog? log, Vagues.CombatDeQuete combat, QuestCatalogue? book = null)
        {
            if (combat.Rejoindre != Vagues.RejoindreSiQuete) return true;
            var run = log?.Run(combat.Quete);
            if (run == null) return false;
            if (run.Finished || run.StepId == combat.Etape) return true;

            var steps = (book ?? _book)?.Of(combat.Quete)?.Steps;
            if (steps == null) return false;
            int ici = -1, la = -1;
            for (int i = 0; i < steps.Count; i++)
            {
                if (steps[i].Id == run.StepId) ici = i;
                if (steps[i].Id == combat.Etape) la = i;
            }
            return ici >= 0 && la >= 0 && ici > la;
        }

        /// <summary>
        /// Un combat à vagues gagné : les objectifs qu'il ferme, si ce personnage en est là.
        /// </summary>
        /// <remarks>
        /// Appelé par <see cref="Handlers.QuestWatcher"/> pour chaque joueur du combat : chacun ferme
        /// les siens, et celui qui n'a pas la quête ne ferme rien.
        /// </remarks>
        public static async Task AfterWaveFightAsync(NetworkStream stream, long fightId)
        {
            var combat = Vagues.GagneDeQuete(fightId);
            if (combat == null) return;
            var run = Log?.Run(combat.Quete);
            if (run == null || run.Finished || run.StepId != combat.Etape) return;
            if (!combat.FermeLObjectif)
            {
                Console.WriteLine($"[Vagues] {combat.LesVagues.Nom} gagné : l'objectif attend encore ce que demande le guide après le combat.");
                return;
            }

            foreach (int objective in combat.Objectifs) await TickAsync(stream, combat.Quete, objective);
            Console.WriteLine($"[Vagues] {combat.LesVagues.Nom} gagné : objectif(s) {string.Join(", ", combat.Objectifs)} de la quête {combat.Quete}.");
        }

        /// <summary>
        /// VS6 : si cet objectif est celui d'un combat à vagues que CE PNJ lance par sa réponse, sur cette carte, et que
        /// la victoire ferme (<see cref="Vagues.CombatDeQuete.FermeLObjectif"/>). Parler au PNJ ne doit pas le fermer :
        /// Une petite démangeaison (19421, PNJ 7772), De fil en aiguille (9315, PNJ 646) et le 2e combat de Cultures et
        /// turpitudes (18934, PNJ 7159) se finissaient sans combat, la suite de l'étape passée dès l'ouverture.
        /// </summary>
        internal static bool ObjectifDuCombatChezCePnj(int quete, int objectif, int npcId, long carte)
        {
            if (npcId == 0 || objectif == 0) return false;
            foreach (var combat in Vagues.DesQuetes)
            {
                if (combat.Quete != quete || combat.Lancement != "pnj" || combat.Pnj != npcId || !combat.FermeLObjectif) continue;
                if (combat.Carte != 0 && combat.Carte != carte) continue;
                if (combat.Objectifs.Contains(objectif)) return true;
            }
            return false;
        }

        /// <summary>Si un objectif est fermé par un combat à vagues : le jeu n'a pas à le dire fini.</summary>
        public static bool IsWaveFightObjective(int objectiveId)
        {
            foreach (var combat in Vagues.DesQuetes)
                if (combat.Objectifs.Contains(objectiveId)) return true;
            return false;
        }

        /// <summary>
        /// Les PNJ qui lancent un combat en cours de ce personnage, posés sur leur carte s'ils n'y
        /// sont pas : 32 des 38 ne sont placés nulle part dans le monde. Une fois posés ils restent
        /// (comme le Rey Gob d'un rêve) ; sans la quête ils ne proposent rien de plus que leur
        /// modèle.
        /// </summary>
        /// <remarks>
        /// La liste des acteurs est déjà partie quand on arrive ici, donc elle se renvoie, comme
        /// pour le monstre qu'un élément fait sortir (<see cref="SpawnAsync"/>).
        /// </remarks>
        private static async Task PlaceWaveFightNpcsAsync(NetworkStream stream, long mapId)
        {
            if (!PoserPnjsDeQuete(mapId)) return;
            await EnvoyerActeursAsync(stream, mapId);
        }

        /// <summary>
        /// Étape D1b-235 : la quête vient de commencer ou d'avancer alors que le joueur est déjà sur sa carte.
        /// Il reçoit tout de suite, comme s'il venait d'arriver, les PNJ que sa nouvelle étape fait apparaître
        /// et les éléments qu'elle rend cliquables ; rien si rien n'a changé (pas de double), rien pour les
        /// autres joueurs (le jss part sur son seul flux), rien en combat ni sur une carte pas encore affichée.
        /// </summary>
        internal static async Task RafraichirCarteAsync(NetworkStream stream)
        {
            long mapId = SessionContext.State.MapId;
            if (mapId == 0 || GameState.IsInFight) return;
            bool poses = PoserPnjsDeQuete(mapId);
            if (!poses && ElementsDeQueteNonDeclares(mapId).Count == 0) return;
            if (SessionContext.State.CarteDesElementsDeQuete != mapId) return;   // la carte n'est pas encore affichée : l'arrivée enverra tout
            await EnvoyerActeursAsync(stream, mapId);
        }

        /// <summary>
        /// Étape D1b-235 : les éléments de quête que ce joueur devrait voir sur cette carte (avant le filtre
        /// des dessins de <see cref="ConnectionProtocol"/>, le même des deux côtés de la comparaison).
        /// </summary>
        internal static HashSet<int> ElementsDeQueteVisibles(long mapId)
        {
            var vus = new HashSet<int>();
            foreach (var binding in Bindings.OnMap(mapId))
            {
                if (!ShouldSee(binding)) continue;
                foreach (var (where, elementId) in binding.Elements)
                    if (where == mapId && !ElementCache(binding, elementId)) vus.Add(elementId);   // D1b-235c : groupes, tirage
            }
            return vus;
        }

        /// <summary>Étape D1b-235 : un jss part pour cette carte ; ce qu'il déclare est noté pour ce joueur.</summary>
        internal static void NoterElementsDeclares(long mapId)
        {
            var etat = SessionContext.State;
            etat.CarteDesElementsDeQuete = mapId;
            etat.ElementsDeQueteDeclares = ElementsDeQueteVisibles(mapId);
        }

        /// <summary>
        /// Étape D1b-235 : les éléments que le joueur devrait voir ici et que son dernier jss de cette carte
        /// ne déclarait pas. Vide si ce dernier jss était pour une autre carte.
        /// </summary>
        internal static List<int> ElementsDeQueteNonDeclares(long mapId)
        {
            var etat = SessionContext.State;
            var nouveaux = new List<int>();
            if (etat.CarteDesElementsDeQuete != mapId) return nouveaux;
            foreach (int e in ElementsDeQueteVisibles(mapId))
                if (!etat.ElementsDeQueteDeclares.Contains(e)) nouveaux.Add(e);
            return nouveaux;
        }

        /// <summary>Pose sur la carte les PNJ de <see cref="WaveNpcsFor"/> qui n'y sont pas. Vrai si un l'a été.</summary>
        private static bool PoserPnjsDeQuete(long mapId)
        {
            bool placed = false;
            foreach (var (npc, why) in WaveNpcsFor(mapId))
            {
                // D1b-235 : un PNJ jamais posé n'a pas encore sa plantille en mémoire (les Mérydes).
                if ((Npcs.TemplateOf(npc) ?? Npcs.ChargerPlantilla(npc)) == null) continue;

                bool there = false;
                var taken = new HashSet<int> { SessionContext.State.CellId };
                foreach (var spawn in Npcs.Of(mapId))
                {
                    if (spawn.NpcId == npc) there = true;
                    taken.Add(spawn.Cell);
                }
                if (there) continue;

                int cell = WaveNpcCell(mapId, taken);
                if (cell == 0)
                {
                    Console.WriteLine($"[Vagues] PNJ {npc} pas posé sur la carte {mapId} : aucune case de marche libre ({why}).");
                    continue;
                }

                Npcs.PonerDelSueno(mapId, npc, cell, 1);
                Console.WriteLine($"[Vagues] PNJ {npc} posé sur la carte {mapId}, case {cell}, {why}.");
                placed = true;
            }
            return placed;
        }

        /// <summary>Renvoie à ce joueur seul la liste des acteurs de sa carte, et la marque de fin.</summary>
        private static async Task EnvoyerActeursAsync(NetworkStream stream, long mapId)
        {
            var ficha = DatabaseManager.GetCharacterById(GameState.CharacterId);
            if (ficha == null) return;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Jss, ConnectionProtocol.BuildMapActors(
                    mapId, ficha, SessionContext.State.CellId, SessionContext.State.Orientation,
                    SessionContext.Current.AccountId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.BuildActorsComplete());
        }

        /// <summary>
        /// Les PNJ à poser sur cette carte pour ce personnage, et pourquoi : celui qui lance un combat
        /// de sa quête (D1a-35), le donneur d'une quête à vagues (toujours, comme un PNJ du monde), et
        /// ceux que l'étape en cours d'une quête à vagues fait aller voir ici (D1b-43). 32 des 38 PNJ de
        /// combat, presque tous les donneurs et 159 des PNJ à aller voir ne sont placés nulle part.
        /// </summary>
        internal static List<(int Npc, string Why)> WaveNpcsFor(long mapId)
        {
            var list = new List<(int Npc, string Why)>();
            void Add(int npc, string why)
            {
                if (npc == 0) return;
                foreach (var (n, _) in list) if (n == npc) return;
                list.Add((npc, why));
            }

            foreach (var combat in WaveFightsInHand())
            {
                if (combat.Lancement == "pnj" && combat.Carte == mapId) Add(combat.Pnj, $"pour {combat.LesVagues.Nom}");
            }

            foreach (var prise in Vagues.Prises.Values)
            {
                foreach (var donneur in prise.Donneurs)
                {
                    if (donneur.Carte == mapId) Add(donneur.Pnj, $"donneur de la quête {prise.Quete}");
                }
            }

            var log = Log;
            if (log != null && _book != null)
            {
                foreach (var run in log.Doing())
                {
                    if (!Vagues.Prises.TryGetValue(run.QuestId, out var prise)) continue;
                    var step = _book.Step(run.StepId);
                    if (step == null) continue;
                    foreach (var objective in step.Objectives)
                    {
                        if (run.Done.Contains(objective.Id) || prise.APasser.Contains(objective.Id)) continue;
                        if (objective.NpcId == 0 || objective.MapId != mapId) continue;
                        Add(objective.NpcId, $"objectif {objective.Id} de la quête {run.QuestId}");
                    }
                }

                // Étape D1b-235 : la même règle pour toutes les quêtes. Un PNJ que l'étape en cours fait
                // aller voir et que le monde ne pose nulle part apparaît sur sa carte : celle que porte
                // l'objectif (jamais devinée), ou celles de datos/pnj_d_objectif.json (les Mérydes de
                // l'Almanax apparaissent dans la salle de la saison, après la prière à l'autel).
                foreach (var run in log.Doing())
                {
                    var step = _book.Step(run.StepId);
                    if (step == null) continue;
                    foreach (var objective in step.Objectives)
                    {
                        int npc = objective.NpcId;
                        if (npc == 0 || run.Done.Contains(objective.Id)) continue;
                        // D1b-235 (lot 14) : posé ailleurs, il ne vient que si sa règle le dit, et sur les cartes qu'elle nomme.
                        bool ailleurs = PoseQuelquePart(npc);
                        if (ailleurs && (!PnjsDObjectif.VientMemeSiPose(npc, mapId) || DejaPoseIci(npc, mapId))) continue;
                        if (!ailleurs && objective.MapId == mapId)
                        {
                            Add(npc, $"objectif {objective.Id} de la quête {run.QuestId} (D1b-235)");
                            continue;
                        }
                        var regle = PnjsDObjectif.Of(npc);
                        if (regle == null || !regle.Cartes.Contains(mapId)) continue;
                        if (regle.Apres != 0 && !run.Done.Contains(regle.Apres)) continue;
                        Add(npc, $"objectif {objective.Id} de la quête {run.QuestId} ({regle.Pourquoi})");
                    }

                    // Et les liaisons « parler à » des objectifs en texte libre : même règle, la carte de la liaison.
                    foreach (var objective in step.Objectives)
                    {
                        var binding = Liaison(objective.Id);
                        if (binding == null || binding.Kind != QuestBindingKind.Talk || run.Done.Contains(objective.Id)) continue;
                        foreach (var (pnj, carte) in binding.Npcs)   // « un parmi N » : chacun sur sa carte
                        {
                            if (pnj == 0 || carte != mapId) continue;
                            if (PoseQuelquePart(pnj) && (!PnjsDObjectif.VientMemeSiPose(pnj, mapId) || DejaPoseIci(pnj, mapId))) continue;
                            if (binding.Needed > 1 && run.Seen.TryGetValue(objective.Id, out var vus) && vus.Contains(pnj)) continue;
                            Add(pnj, $"liaison de l'objectif {objective.Id} de la quête {run.QuestId} (D1b-235)");
                        }
                    }
                }
            }

            return list;
        }

        /// <summary>
        /// Étape D1b-235 : ferme les objectifs liés « questdone » qui attendent la quête <paramref name="finie"/>, dans les
        /// étapes en cours ; et, appelé avec 0 au début d'une étape, ceux dont la quête attendue est déjà finie.
        /// </summary>
        private static readonly System.Threading.AsyncLocal<bool> _dansQueteFinieLocal = new();
        private static bool _dansQueteFinie { get => _dansQueteFinieLocal.Value; set => _dansQueteFinieLocal.Value = value; }

        internal static async Task QueteFinieFermeAsync(NetworkStream stream, int finie)
        {
            var log = Log;
            if (log == null || _book == null || _dansQueteFinie) return;
            _dansQueteFinie = true;
            try { await QueteFinieFermeCoeurAsync(stream, finie, log); }
            finally { _dansQueteFinie = false; }
        }

        private static async Task QueteFinieFermeCoeurAsync(NetworkStream stream, int finie, QuestLog log)
        {
            foreach (var run in new List<QuestRun>(log.Doing()))
            {
                var step = _book.Step(run.StepId);
                if (step == null) continue;
                foreach (var objective in step.Objectives)
                {
                    var b = Liaison(objective.Id);
                    // lot 7 « done_any » et lot 10 « dones » : DoneQuests porte les deux (une des quêtes suffit).
                    if (b == null || b.Kind != QuestBindingKind.QuestDone || b.DoneQuests.Count == 0 || run.Done.Contains(objective.Id)) continue;
                    // Étape D1b-235c : une quête parmi plusieurs (881 OU 887 OU 888) ; une liaison « fresh » ou comptée ne
                    // prend que les fins faites pendant l'étape, jamais une fin plus ancienne.
                    if (finie != 0 ? !b.WaitsForQuest(finie) : (b.Fresh || !b.DoneQuests.Any(log.Finished))) continue;
                    // Comptée (« distinct » : la N-ième fin) : chaque fin est une cible nouvelle, numérotée.
                    int cible = b.Needed > 1 ? (run.Seen.TryGetValue(objective.Id, out var fins) ? fins.Count : 0) + 1 : 0;
                    await CloseAsync(stream, b, cible);
                }
            }
        }

        /// <summary>Lot 15 (D1b-235) : une suite se juge sur l'alignement d'avant la fin de la quete qui la lance : elle
        /// est donnee dans le meme geste, la progression de la campagne ne doit pas la fermer (311 apres 310).</summary>
        private static async Task<bool> DemarrerSuiteAsync(NetworkStream stream, int suite, EtatAlignement avant)
        {
            var etat = SessionContext.State;
            var apres = etat.Alignement;
            if (apres == avant) return await StartAsync(stream, suite);
            etat.Alignement = avant;
            try { return await StartAsync(stream, suite); }
            finally { etat.Alignement = apres; }
        }

        private static Dictionary<int, List<int>>? _suites;

        /// <summary>Étape D1b-235 : les quêtes qui commencent seules à la fin de celle-ci (<c>datos/quetes_suites.json</c>).</summary>
        internal static IReadOnlyList<int> SuitesDe(int quete)
        {
            if (_suites == null)
            {
                var suites = new Dictionary<int, List<int>>();
                string f = System.IO.Path.Combine(Astresang.Launcher.Paths.Root, "datos", "quetes_suites.json");
                try
                {
                    if (System.IO.File.Exists(f))
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(f));
                        foreach (var l in doc.RootElement.GetProperty("suites").EnumerateArray())
                        {
                            int apres = l.GetProperty("apres").GetInt32(), q = l.GetProperty("quete").GetInt32();
                            if (!suites.TryGetValue(apres, out var liste)) suites[apres] = liste = new List<int>();
                            liste.Add(q);
                        }
                    }
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or System.IO.IOException or InvalidOperationException or KeyNotFoundException)
                {
                    Console.WriteLine($"[Quêtes] quetes_suites.json illisible : {ex.Message}");
                }
                _suites = suites;
            }
            return _suites.TryGetValue(quete, out var l2) ? l2 : (IReadOnlyList<int>)Array.Empty<int>();
        }

        private static HashSet<int>? _posesAuDemarrage;

        /// <summary>Un PNJ posé quelque part dans le monde au démarrage (D1b-235) : celui-là se rejoint à pied.</summary>
        /// <summary>D1b-235 (lot 14) : le monde pose déjà ce PNJ sur cette carte (pas de second exemplaire).</summary>
        private static bool DejaPoseIci(int npc, long mapId)
        {
            foreach (var spawn in Npcs.Of(mapId)) if (spawn.NpcId == npc) return true;
            return false;
        }

        internal static bool PoseQuelquePart(int npc)
        {
            var poses = _posesAuDemarrage;
            if (poses == null)
            {
                poses = new HashSet<int>();
                foreach (var carte in Npcs.Maps)
                    foreach (var spawn in Npcs.Of(carte)) poses.Add(spawn.NpcId);
                if (poses.Count > 0) _posesAuDemarrage = poses;
            }
            return poses.Contains(npc);
        }

        // ── Prendre les quêtes à vagues chez leur donneur (étape D1b-43) ───────────────────────

        /// <summary>
        /// Les quêtes à vagues que ce PNJ donne sur cette carte, avec la réponse qui les donne.
        /// Toutes, qu'elles puissent être prises ou non : c'est la marque qui filtre.
        /// </summary>
        public static List<(int Quete, Vagues.Donneur Donneur)> DonneursDe(int npcId, long mapId)
        {
            var list = new List<(int Quete, Vagues.Donneur Donneur)>();
            if (npcId == 0) return list;
            foreach (var prise in Vagues.Prises.Values)
            {
                foreach (var donneur in prise.Donneurs)
                {
                    if (donneur.Pnj != npcId || (donneur.Carte != 0 && donneur.Carte != mapId)) continue;
                    list.Add((prise.Quete, donneur));
                    break;
                }
            }
            return list;
        }

        /// <summary>
        /// Le « lancement » d'une réponse qui donne une quête au lieu de lancer un combat : NpcHandler
        /// passe les deux par WaveFightOfReply puis LaunchWaveFightAsync, sans faire la différence.
        /// </summary>
        public const string PriseChezLeDonneur = "prise";

        /// <summary>Les réponses que ce PNJ offre parce qu'elles donnent une quête à vagues que ce personnage peut prendre.</summary>
        public static long[] WaveQuestStartReplies(int npcId, long mapId)
        {
            var log = Log;
            var replies = new List<long>();
            if (log == null) return replies.ToArray();
            foreach (var (quete, donneur) in DonneursDe(npcId, mapId))
            {
                if (donneur.Reponse == 0 || !log.CanStart(quete, out _)) continue;
                if (!replies.Contains(donneur.Reponse)) replies.Add(donneur.Reponse);
            }
            return replies.ToArray();
        }

        /// <summary>La quête à vagues que cette réponse à ce PNJ donne, ou 0.</summary>
        public static int WaveQuestOfStartReply(int npcId, long mapId, long reply)
        {
            var log = Log;
            if (log == null || reply == 0) return 0;
            foreach (var (quete, donneur) in DonneursDe(npcId, mapId))
            {
                if (donneur.Reponse == reply && log.CanStart(quete, out _)) return quete;
            }
            return 0;
        }

        /// <summary>
        /// Ce contre quoi se juge la condition d'une quête : pour une quête à vagues, les quêtes d'avant
        /// qui ne se jouent pas ici tenues pour faites (réglage), sinon le journal lui-même.
        /// </summary>
        private static IQuestFacts? FaitsPour(QuestLog log, int questId)
        {
            if (!Vagues.Prises.TryGetValue(questId, out var prise)) return null;
            if (prise.QuetesDAvantLevees.Count == 0 && prise.SuccesLeves.Count == 0) return null;
            if (!Reglages.ReglagesServeur.Booleen(Vagues.ReglageQuetesDAvant)) return null;
            return new FaitsSansQuetesDAvant(log, prise.QuetesDAvantLevees, _book, prise.SuccesLeves);
        }

        /// <summary>
        /// Juger le camp, le niveau et le rang d'ordre du personnage dans les conditions de quête.
        /// </summary>
        public const string ReglageAlignement = "quetes.alignement_verifie";

        /// <summary>Étape D1b-150 : renvoyer le journal et les marques quand une quête se termine.</summary>
        public const string ReglageJournalALaFin = "quetes.journal_a_la_fin";

        /// <summary>Étape D1b-150 : ouvrir la conversation sur la phrase de quête du donneur (toutes ses phrases, pas seulement l'ouverture).</summary>
        public const string ReglagePhraseDuDonneur = "quetes.phrase_du_donneur";

        /// <summary>Étape D1b-156 : un PNJ posé sur la carte du donneur qui a la phrase de la quête la donne.</summary>
        public const string ReglagePhraseDuVoisin = "quetes.phrase_du_voisin";

        /// <summary>Étape D1b-160 : repli de la règle « toute réponse sur la phrase de la quête la donne » là où aucune offre n'est liée à la phrase.</summary>
        public const string ReglageToutReponse = "quetes.toute_reponse_donne";

        /// <summary>
        /// Étape D1b-235, allumé au départ depuis D1b-261a (DV.192) : une quête dont l'étape 0 n'a aucune phrase s'offre
        /// sur la phrase d'ouverture de son donneur (sans arbre écrit), comme une offre ordinaire.
        /// </summary>
        public const string ReglageSansPhrase = "quetes.sans_phrase_au_donneur";

        /// <summary>
        /// Étape D1b-235 (lot 5, 30/11) : la même règle sous un arbre écrit qui ne donne pas la quête. L'offre passe
        /// alors par la branche de quête que le serveur ajoute en dernière réponse (NpcHandler, BrancheQuete). Avant,
        /// une quête sans phrase d'un PNJ à arbre écrit ne s'offrait jamais (PNJ 5583 : 2181-2183, 2186, 2188-2191).
        /// </summary>
        public const string ReglageSansPhraseSousArbre = "quetes.sans_phrase_sous_arbre";

        /// <summary>
        /// Étape D1b-172 : juger les <c>PO</c> (objet porté) des conditions de quête. Éteint : ils sont
        /// laissés passer comme avant (l'allumer ferme les quêtes qui demandent un objet que le joueur
        /// n'a pas encore : décision du responsable du projet). Allumé ou non, le donneur ouvre d'abord
        /// sur une offre dont les <c>PO</c> sont vrais (<see cref="OffreAOuvrir"/>).
        /// </summary>
        public const string ReglageObjetVerifie = "quetes.objet_verifie";

        /// <summary>Étape D1b-172 : le donneur s'ouvre d'abord sur une offre dont les <c>PO</c> sont vrais (rien n'est fermé).</summary>
        public const string ReglageOffreObjetDAbord = "quetes.offre_objet_d_abord";

        /// <summary>Étape D1b-172 : juger la classe demandée (<c>PG</c>) par une condition de quête (éteint : laissée passer).</summary>
        public const string ReglageClasseVerifiee = "quetes.classe_verifiee";

        /// <summary>Combien de cet objet le personnage connecté porte (sac et équipement).</summary>
        internal static long ObjetsPortes(int objet)
        {
            long total = 0;
            var objets = SessionContext.State.EquipmentItems;
            foreach (var o in objets.Values)
                if (o.Template == objet) total += o.Quantity;
            return total;
        }

        /// <summary>Les faits d'une quête, avec l'inventaire et la classe toujours connus (choix de l'offre à ouvrir).</summary>
        /// <summary>Le type du serveur (réglage succes.type_serveur) ; null si les réglages ne sont pas chargés (tests).</summary>
        private static int? TypeDuServeur()
        {
            try { return Ajouts.Succes.ServiceSucces.TypeDeServeur(); }
            catch { return null; }
        }

        internal sealed class FaitsAvecObjets : IQuestFacts
        {
            private readonly IQuestFacts _f;
            private readonly Func<int, long> _objets;
            public FaitsAvecObjets(IQuestFacts f, Func<int, long> objets) { _f = f; _objets = objets; }
            public int Level => _f.Level;
            public long MapId => _f.MapId;
            public int? AlmanaxDay => _f.AlmanaxDay;
            public int? AlignmentSide => _f.AlignmentSide;
            public int? AlignmentLevel => _f.AlignmentLevel;
            public int? ServerType => _f.ServerType;
            public long? HeldItems(int itemId) => _objets(itemId);
            public int? Breed => SessionContext.State.Breed;
            public bool Finished(int questId) => _f.Finished(questId);
            public bool Active(int questId) => _f.Active(questId);
            public bool ObjectiveDone(int objectiveId) => _f.ObjectiveDone(objectiveId);
            public bool ObjectiveOpen(int objectiveId) => _f.ObjectiveOpen(objectiveId);   // lot 7 : Qo=
            public bool AchievementDone(int achievementId) => _f.AchievementDone(achievementId);
        }

        /// <summary>Étape D1b-156 : une phrase de quête qu'aucun PNJ du client n'a est supposée être celle du donneur (éteint, décision du responsable).</summary>
        public const string ReglagePhraseSupposee = "quetes.phrase_supposee";

        /// <summary>Le journal, sauf pour les quêtes d'avant levées : faites, en cours, et leurs objectifs faits.</summary>
        internal sealed class FaitsSansQuetesDAvant : IQuestFacts
        {
            private readonly IQuestFacts _log;
            private readonly ISet<int> _levees;
            private readonly QuestCatalogue? _book;
            private readonly ISet<int> _succes;

            public FaitsSansQuetesDAvant(IQuestFacts log, ISet<int> levees, QuestCatalogue? book, ISet<int>? succes = null)
            {
                _log = log;
                _levees = levees;
                _book = book;
                _succes = succes ?? new HashSet<int>();
            }

            public int Level => _log.Level;
            public long MapId => _log.MapId;
            public int? AlmanaxDay => _log.AlmanaxDay;
            public int? AlignmentSide => _log.AlignmentSide;
            public int? AlignmentLevel => _log.AlignmentLevel;
            public int? AlignmentRank => _log.AlignmentRank;
            public int? ServerType => _log.ServerType;
            public long? HeldItems(int itemId) => _log.HeldItems(itemId);
            public int? Breed => _log.Breed;
            public bool Finished(int questId) => _levees.Contains(questId) || _log.Finished(questId);
            public bool Active(int questId) => _levees.Contains(questId) || _log.Active(questId);
            public bool AchievementDone(int achievementId) => _succes.Contains(achievementId) || _log.AchievementDone(achievementId);
            // lot 7 : Qo= ; l'objectif d'une quête d'avant levée compte comme en cours (comme ObjectiveDone : fait)
            public bool ObjectiveOpen(int objectiveId) => _log.ObjectiveOpen(objectiveId) || (!_log.ObjectiveDone(objectiveId) && ObjectiveDone(objectiveId));

            public bool ObjectiveDone(int objectiveId)
            {
                if (_log.ObjectiveDone(objectiveId)) return true;
                if (_book == null) return false;
                foreach (int quete in _levees)
                {
                    var quest = _book.Of(quete);
                    if (quest == null) continue;
                    foreach (var step in quest.Steps)
                        foreach (var objective in step.Objectives)
                            if (objective.Id == objectiveId) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Passe, dans l'ordre, les objectifs d'une quête à vagues que le serveur ne voit pas (texte
        /// libre, objet de quête qu'aucune action codée ne donne, PNJ introuvable…), dès que tous ceux
        /// d'avant sont faits. Sans ça, 529 des 779 objectifs de ces 43 quêtes restaient ouverts pour
        /// toujours et aucune ne se finissait.
        /// </summary>
        private static async Task PasserAsync(NetworkStream stream, int questId)
        {
            var log = Log;
            if (log == null || _book == null) return;
            if (!Vagues.Prises.TryGetValue(questId, out var prise) || prise.APasser.Count == 0) return;

            var run = log.Run(questId);
            if (run == null || run.Finished) return;
            var step = _book.Step(run.StepId);
            if (step == null) return;

            var ids = new List<int>(step.Objectives.Count);
            foreach (var objective in step.Objectives) ids.Add(objective.Id);
            var passer = Vagues.APasserMaintenant(ids, run.Done, prise.APasser);
            if (passer.Count == 0) return;

            Console.WriteLine($"[Vagues] Quête {questId} : objectif(s) {string.Join(", ", passer)} passé(s), le serveur ne les voit pas.");

            // Tous sauf le dernier sans rien envoyer : le dernier envoie l'étape, ou la fin d'étape, en une fois.
            for (int i = 0; i < passer.Count - 1; i++) log.Tick(questId, passer[i]);
            await TickAsync(stream, questId, passer[^1]);
        }

        /// <summary>Où poser le PNJ : près du centre de la carte, sinon autour.</summary>
        private static readonly int[] WaveNpcCells = { Handlers.TeleportHandler.MapCentre, 252, 308, 266, 294, 224, 336 };

        /// <summary>
        /// La case où poser un PNJ de quête à vagues sur cette carte, hors des cases prises (le joueur,
        /// les autres PNJ), ou 0. Chaque case visée prend la case de marche LIBRE la plus proche
        /// (étape D1b-110) : avant, elle prenait la plus proche tout court, et sur une carte dont
        /// les cases de marche sont loin du centre toutes tombaient sur la même, celle du joueur
        /// arrivé par le centre (2529, carte 234751496 ; donneur de 2195, carte 221511680).
        /// </summary>
        internal static int WaveNpcCell(long mapId, ICollection<int> taken)
        {
            foreach (int target in WaveNpcCells)
            {
                int near = MapManager.GetNearestFreeWalkableCell(mapId, target, taken);
                if (near != 0) return near;
            }
            return 0;
        }

        /// <summary>
        /// Starts a quest and tells the client, if the character is allowed it.
        /// </summary>
        public static async Task<bool> StartAsync(NetworkStream stream, int questId)
        {
            var log = Log;
            if (log == null) return false;

            if (!log.CanStart(questId, out var verdict))
            {
                if (verdict.Broke)
                {
                    Console.WriteLine($"[Quêtes] La condition de la quête {questId} n'est pas comprise : " +
                                      $"{_book?.Of(questId)?.Criterion}");
                }
                else if (log.Run(questId) == null && _book?.Of(questId) is { } refusee)
                {
                    // Dit au journal (étape D1b-118) : une quête refusée sur sa condition ne se voyait
                    // nulle part, on ne savait pas si elle était refusée ou jamais demandée.
                    Console.WriteLine($"[Quêtes] La quête {questId} est refusée : sa condition n'est pas remplie ({refusee.Criterion}).");
                }

                return false;
            }

            var dons = Complements.OnStart(questId);
            MagasinObjetsDeQuete.Mouvements? mouvements = null;
            var run = dons.Count == 0 ? log.Start(questId) : log.Start(questId, (avant, apres) =>
                (mouvements = EnregistrerObjets(avant, apres, Array.Empty<(int, int)>(), false, dons)) != null);
            if (run == null) return false;

            // Said once per start rather than swallowed: a quest handed out on a condition that was
            // only half read is a different thing from one whose condition passed, and the person
            // running the server is the only one who can judge whether it matters.
            if (!verdict.FullyJudged)
            {
                Console.WriteLine($"[Quêtes] La quête {questId} est donnée sans vérifier {string.Join(", ", verdict.Skipped)} : " +
                                  "cet émulateur ne gère pas ça.");
            }

            if (mouvements == null) Save(questId, run);
            var trames = mouvements == null ? null : AppliquerMouvements(mouvements);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ief, QuestProtocol.BuildQuestStarted(questId)));

            await SendStepAsync(stream, questId);
            if (trames != null)
                foreach (var trame in trames)
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame);

            // Y se apaga la marca verde del que la acaba de dar.
            await SendMarksAsync(stream, SessionContext.State.MapId);

            Console.WriteLine($"[Quêtes] Début de la quête {questId}, à l'étape {run.StepId}.");

            // Une quête à vagues qui commence par ce que le serveur ne voit pas (D1b-43).
            await PasserAsync(stream, questId);

            // Et ceux qu'elle fait venir ici, tout de suite : le joueur est déjà sur la carte, il n'y
            // « arrivera » pas (le Commandant Rhoarim se tient sur la carte du Capitaine Blair).
            // Étape D1b-235 : pour toute quête, PNJ et éléments de quête (avant : les quêtes à vagues seules).
            await RafraichirCarteAsync(stream);
            await QueteFinieFermeAsync(stream, 0);   // D1b-235 : « finir la quête X » déjà finie
            await QuetesDeCamp.FermerAsync(stream);   // D1b-235 : repère et objectif de l'autre camp (Kohrog / Lantamaï)

            // D1b-235 (lot T) : les quêtes qui commencent seules au début de celle-ci (datos/quetes_departs.json).
            await QuetesDeparts.AuDebutDeAsync(stream, questId);
            return true;
        }

        /// <summary>
        /// Tells the client where a quest has got to (idu), which is what the ieo asks for.
        /// </summary>
        public static async Task SendStepAsync(NetworkStream stream, int questId)
        {
            var log = Log;
            var run = log?.Run(questId);
            if (log == null || run == null || run.Finished || _book == null) return;

            var step = _book.Step(run.StepId);
            if (step == null) return;

            var objectives = new List<int>(step.Objectives.Count);
            foreach (var objective in step.Objectives) objectives.Add(objective.Id);

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Idu,
                    QuestProtocol.BuildQuestStep(questId, run.StepId, objectives, run.Done)));
        }

        /// <summary>
        /// Puts the green mark over the NPCs of a map that have something to offer.
        /// </summary>
        /// <remarks>
        /// Sent on arriving at a map and again whenever a quest starts, because the mark going out
        /// is the same message with an empty list — that is how the captures do it, and 235 of the
        /// 380 of them are exactly that.
        ///
        /// Every NPC on the map is named, including the ones with nothing: an actor left out is an
        /// actor the client has heard nothing about, so it goes on drawing whatever it was told
        /// last time. Saying "this one has none" is the only way to take a mark away.
        ///
        /// The question asked per NPC is the real one — <see cref="QuestLog.CanStart"/> — so a
        /// quest whose level or prerequisite is not met does not light the mark up.
        ///
        /// What lights it up is <see cref="QuestsOfferedBy"/> and not the catalogue, which is the
        /// difference between a mark and a promise. The catalogue names a giver for 1,958
        /// quest-and-NPC pairs and only 70 of them can be handed over by a conversation this server
        /// can hold; marking the other 1,888 would put a green mark over most of the world that
        /// never goes out however long the player talks, because the line that hands the quest over
        /// is not one anybody can reach.
        /// </remarks>
        public static async Task SendMarksAsync(NetworkStream stream, long mapId)
        {
            var log = Log;
            if (log == null || _book == null || mapId == 0) return;

            var here = Npcs.OnMap(mapId);
            if (here.Count == 0)
            {
                // An EMPTY frame, not silence. "iom (0)" is what the real server sends on entering
                // a map with nobody to mark, and it turns up in 20 of the captures -- every single
                // map load has one. Saying nothing is not the same thing: the client would go on
                // drawing whatever the previous map told it, so a mark could follow the player
                // around. The payload is genuinely zero bytes, map id included, which is why this
                // does not go through BuildQuestMarks.
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Iom, Array.Empty<byte>()));
                return;
            }

            // Solo los que tienen algo. El iom es un indice, no un censo: en las 145 tramas
            // reales no hay ni un actor nombrado con la lista vacia. Quien deja de tener nada
            // desaparece del indice, y eso es lo que le quita la marca.
            var marks = new List<(long Actor, IReadOnlyList<int> Quests)>(here.Count);
            foreach (var npc in here)
            {
                var offers = OfferedRightNowBy(npc.NpcId, mapId);
                if (offers.Count > 0) marks.Add((npc.ContextualId, offers));
            }

            // Y si en este mapa no queda nadie con nada, la trama vacia, que es como lo dice
            // Ankama al entrar en un mapa sin marcas: "iom (0)", cero bytes de cuerpo.
            byte[] cuerpo = marks.Count > 0
                ? QuestProtocol.BuildQuestMarks(mapId, marks)
                : Array.Empty<byte>();

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Iom, cuerpo));

            // Se dice en voz alta porque la ausencia de marca tiene DOS causas que se ven igual —no
            // se ha mandado nada, o se ha mandado la lista vacía— y distinguirlas costaba abrir el
            // registro de tráfico y decodificar el iom a mano. Con esta línea se ve de un vistazo si
            // el NPC no tiene nada que ofrecer o si es el envío el que no llega.
            int conMarca = 0, ofrecidas = 0;
            foreach (var (_, quests) in marks)
            {
                if (quests.Count == 0) continue;
                conMarca++;
                ofrecidas += quests.Count;
            }

            Console.WriteLine($"[Quêtes] Marques de la carte {mapId} : {conMarca} sur {here.Count} PNJ, " +
                              $"{ofrecidas} quête(s) à proposer.");
        }

        /// <summary>
        /// What this NPC can hand over to THIS character right now, conditions included.
        /// </summary>
        /// <remarks>
        /// Two callers and they must never disagree: the green mark travels in the NPC's own actor
        /// record inside the jss -- see <c>ConnectionProtocol.AddNpcs</c>, which is what actually
        /// draws it -- and the iom carries the same list again as a sub-area index. Two copies of
        /// this filter would be two chances to drift.
        /// </remarks>
        public static List<int> OfferedRightNowBy(int npcId, long mapId)
        {
            var log = Log;
            var offers = new List<int>();
            if (log == null) return offers;

            foreach (int questId in QuestsOfferedBy(npcId, mapId))
            {
                if (log.CanStart(questId, out _)) offers.Add(questId);
            }

            return offers;
        }

        /// <summary>
        /// Quests already in hand whose current step wants something from this NPC here.
        /// </summary>
        /// <remarks>
        /// The other half of the marker over an NPC's head: measured in the captures as f1 of the
        /// same block that carries the offered list in f3, and it is what turns the mark into the
        /// "come back and tell me" one rather than the "I have work for you" one.
        ///
        /// The question is the same one <see cref="OnTalkingToAsync"/> asks when the player
        /// actually walks up, so the mark cannot promise a conversation that then does nothing.
        /// </remarks>
        public static List<int> InProgressWith(int npcId, long mapId)
        {
            var log = Log;
            var doing = new List<int>();
            if (log == null || _book == null || npcId == 0) return doing;

            foreach (var run in log.Doing())
            {
                var step = _book.Step(run.StepId);
                if (step == null) continue;

                bool wants = false;
                foreach (var objective in step.Objectives)
                {
                    if (run.Done.Contains(objective.Id)) continue;

                    if (objective.NpcId == npcId
                        && CarteDeLObjectifVaut(objective.MapId, mapId))
                    {
                        wants = true;
                        break;
                    }

                    var binding = Liaison(objective.Id);
                    if (binding != null && binding.WantsNpc(npcId, mapId)   // étape D1b-235 : un parmi N
                        && !(binding.Needed > 1 && run.Seen.TryGetValue(objective.Id, out var vus) && vus.Contains(npcId)))
                    {
                        wants = true;
                        break;
                    }
                }

                if (wants) doing.Add(run.QuestId);
            }

            return doing;
        }

        /// <summary>
        /// What this NPC will really hand over here: what the mark is drawn from.
        /// </summary>
        /// <remarks>
        /// Two sources, and the tree is the one that decides. The catalogue names a giver, which is
        /// where the list starts, but a name is not a conversation and most of those quests cannot
        /// be reached — see <see cref="CanBeTakenFrom"/>. And the tree can offer a quest the
        /// catalogue names nobody for: 155 quests have no giver at all, and "Mort au rat !" is one
        /// of them even though the tavern keeper declares the reply "Dire que vous avez vu
        /// l'affiche placardée dehors". Where the catalogue has no opinion, the tree is the only
        /// thing that knows.
        /// </remarks>
        public static List<int> QuestsOfferedBy(int npcId, long mapId)
        {
            var offers = new List<int>();

            foreach (int questId in QuestsGivenBy(npcId, mapId))
            {
                if (CanBeTakenFrom(npcId, mapId, questId)) offers.Add(questId);
            }

            // Les quêtes à vagues : leur donneur les donne par sa réponse (D1b-43).
            foreach (var (questId, _) in DonneursDe(npcId, mapId))
            {
                if (!offers.Contains(questId)) offers.Add(questId);
            }

            var written = NpcDialogues.For(npcId, mapId);
            if (written != null)
            {
                foreach (var line in written.Lines)
                {
                    foreach (var choice in line.Choices)
                    {
                        if (choice.StartsQuest != 0 && !offers.Contains(choice.StartsQuest))
                        {
                            offers.Add(choice.StartsQuest);
                        }
                    }
                }
            }

            return offers;
        }

        /// <summary>
        /// Whether a conversation with this NPC can really hand that quest over.
        /// </summary>
        public static bool CanBeTakenFrom(int npcId, long mapId, int questId)
        {
            var quest = _book?.Of(questId);
            if (quest == null) return false;

            var written = NpcDialogues.For(npcId, mapId);
            if (written != null)
            {
                foreach (var line in written.Lines)
                {
                    foreach (var choice in line.Choices)
                    {
                        if (choice.StartsQuest == questId) return true;
                    }
                }
            }

            // Étape D1b-150 : la phrase de la quête n'a plus besoin d'être l'ouverture du modèle,
            // il suffit que le PNJ l'ait. Un arbre écrit l'offre depuis sa racine.
            return PhraseQuiLaDonne(quest, Npcs.TemplateOf(npcId), written) != 0;
        }

        /// <summary>
        /// La phrase du PNJ sur laquelle cette quête se donne quand aucun arbre écrit ne la donne ; 0 sinon.
        /// </summary>
        /// <remarks>
        /// Étape D1b-150. C'est le <c>dialogId</c> de la première étape, à condition que ce PNJ l'ait
        /// parmi ses phrases (<see cref="Npcs.Template.Says"/>, lu dans <c>dialogMessages</c> du
        /// client). Avant, seule l'ouverture du modèle comptait : 18 quêtes sur 1 976 en dehors des
        /// arbres écrits. Un arbre écrit garde la main sur ce qu'il écrit : s'il donne la quête, ou
        /// s'il écrit cette phrase, rien n'est ajouté.
        /// </remarks>
        /// <summary>Étape D1b-235 (lot 5) : une réplique de l'arbre écrit démarre-t-elle cette quête ?</summary>
        internal static bool ArbreLaDonne(Astresang.World.Content.NpcDialogue written, int questId)
            => written.Lines.Any(l => l.Choices.Any(c => c.StartsQuest == questId));

        public static long PhraseQuiLaDonne(Quest quest, Npcs.Template? template, Astresang.World.Content.NpcDialogue? written)
        {
            long declared = quest.Steps.Count > 0 ? quest.Steps[0].DialogId : 0;
            if (declared <= 0 || template == null) return 0;

            // Réglage éteint : la règle d'avant, l'ouverture du modèle seulement et jamais sous un arbre écrit.
            if (!PhraseDuDonneurPermise()) return written == null && template.DialogMessageId == declared ? declared : 0;
            if (!template.Says(declared) && !PhraseSupposee(quest, template.Id, declared)) return 0;

            if (written != null)
            {
                if (written.Line(declared) != null) return 0;
                foreach (var line in written.Lines)
                {
                    foreach (var choice in line.Choices)
                    {
                        if (choice.StartsQuest == quest.Id) return 0;
                    }
                }
            }

            return declared;
        }

        /// <summary>Le réglage <see cref="ReglagePhraseDuDonneur"/> ; allumé si les réglages ne sont pas chargés (tests).</summary>
        private static bool PhraseDuDonneurPermise()
        {
            try { return Reglages.ReglagesServeur.Booleen(ReglagePhraseDuDonneur); }
            catch { return true; }
        }

        /// <summary>
        /// Étape D1b-156 : les PNJ posés sur la carte d'un donneur qui ont la phrase de la quête, quand aucun donneur ne l'a.
        /// </summary>
        /// <remarks>
        /// Le client nomme le donneur (<c>givers</c>) et la phrase (<c>dialogId</c> de la 1re étape),
        /// mais pour quelques quêtes la phrase est chez un autre PNJ de la même carte (Capitaine Jeanne
        /// Heuway à côté de Betty Boob, quête 724 ; le second Volkaragnar, 2037 ; Maisial à côté de
        /// Martalo, 2122). Celui-là la donne. Un PNJ d'une autre carte ne compte pas : rien dans le
        /// client ne dit qu'il est le donneur.
        /// </remarks>
        public static List<(int NpcId, long MapId)> VoisinsQuiDisentLaPhrase(Quest quest,
            Func<long, IReadOnlyList<Npcs.Spawn>> pnjDeLaCarte, Func<int, Npcs.Template?> modele)
        {
            var trouves = new List<(int, long)>();
            long declared = quest.Steps.Count > 0 ? quest.Steps[0].DialogId : 0;
            if (declared <= 0 || quest.Givers.Count == 0) return trouves;
            foreach (var giver in quest.Givers)
            {
                if (modele(giver.NpcId)?.Says(declared) == true) return trouves;
            }

            foreach (var giver in quest.Givers)
            {
                if (giver.MapId == 0) continue;
                foreach (var spawn in pnjDeLaCarte(giver.MapId))
                {
                    if (spawn.NpcId == giver.NpcId) continue;
                    if (modele(spawn.NpcId)?.Says(declared) != true) continue;
                    if (!trouves.Contains((spawn.NpcId, giver.MapId))) trouves.Add((spawn.NpcId, giver.MapId));
                }
            }

            return trouves;
        }

        /// <summary>
        /// Étape D1b-156, réglage <see cref="ReglagePhraseSupposee"/> (allumé depuis DV.211) : la phrase de la quête
        /// qu'aucun PNJ du client n'a (surtout les quêtes d'alignement) est supposée être celle du donneur.
        /// </summary>
        private static bool PhraseSupposee(Quest quete, int pnj, long declared)
            // DV.211 (étape D1b-235) : allumé, le réglage ne suppose la phrase qu'au donneur déclaré de la quête.
            => ((Reglage(ReglagePhraseSupposee, true) && quete.Givers.Any(g => g.NpcId == pnj))
                || ServiceAlignement.PeutSupposerLaPhrase(quete, pnj)
                || DonneeParLeRepli(quete.Id, pnj))
                && (!Npcs.QuelquUnDit(declared) || PhraseDUnAutreDonneur(quete, pnj, declared))
               || PhraseAuDonneurEcrite(quete, pnj);

        /// <summary>
        /// Étape D1b-235 (lot 13) : la phrase de la 1re étape n'est dite que par un PNJ qui n'est pas donneur (DV.211 ne la
        /// suppose alors jamais) et la quête est écrite dans <see cref="FichierPhraseAuDonneur"/>, une par une, avec sa
        /// raison : le donneur déclaré la dit quand même. Comme l'arbre écrit de 2895 pour 1630 (lot 12), sans réécrire
        /// l'arbre de chaque donneur. Seulement chez un donneur déclaré de la quête.
        /// </summary>
        internal static bool PhraseAuDonneurEcrite(Quest quete, int pnj)
            => quete.Givers.Any(g => g.NpcId == pnj) && QuetesPhraseAuDonneur().Contains(quete.Id);

        /// <summary>Le fichier des quêtes dont la phrase est supposée chez le donneur déclaré (lot 13), dans <c>datos/</c>.</summary>
        internal const string FichierPhraseAuDonneur = "quetes_phrase_au_donneur.json";

        private static IReadOnlySet<int>? _phraseAuDonneur;

        /// <summary>Lit <c>{ "quetes": { "221": "raison" } }</c> ; vide si le fichier manque ou se lit mal.</summary>
        internal static IReadOnlySet<int> QuetesPhraseAuDonneur()
        {
            if (_phraseAuDonneur != null) return _phraseAuDonneur;
            var lues = new HashSet<int>();
            try
            {
                string chemin = Astresang.Launcher.Paths.Resolve(FichierPhraseAuDonneur);
                if (System.IO.File.Exists(chemin))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var e in doc.RootElement.GetProperty("quetes").EnumerateObject())
                        if (int.TryParse(e.Name, out int q)) lues.Add(q);
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Quêtes] {FichierPhraseAuDonneur} illisible : {ex.Message}"); }
            return _phraseAuDonneur = lues;
        }

        /// <summary>
        /// Étape D1b-235 (lot 9) : la phrase de la 1re étape dite par un AUTRE donneur déclaré de la même quête est
        /// celle des donneurs : elle est supposée chez chaque donneur déclaré. « La colère des dieux » (1938) a 19
        /// donneurs, un par temple (PG), et seul le modèle 3712 dit la phrase 30109 : les 18 autres ne la donnaient
        /// jamais. De même 283 (972), 679 (1378), 1711 (3173), 1770 (197), 2434 (6608)… Une phrase dite par un PNJ qui
        /// n'est pas donneur de la quête reste jamais supposée (DV.211).
        /// </summary>
        internal static bool PhraseDUnAutreDonneur(Quest quete, int pnj, long declared)
            => quete.Givers.Any(g => g.NpcId == pnj)
               && Npcs.QuiDit(declared).Any(qui => qui != pnj && quete.Givers.Any(g => g.NpcId == qui));

        /// <summary>
        /// Une offre explicite de <c>quetes_donneurs_repli.json</c> fait de ce PNJ un donneur de la quête : sa première
        /// phrase, que personne ne dit, lui est supposée comme pour un donneur déclaré (D1b-196 : 272, 273 et 274 chez
        /// le PNJ 6401, phrase 4446 partagée avec la 271). Suit le réglage <see cref="ReglageToutReponse"/>.
        /// </summary>
        private static bool DonneeParLeRepli(int quete, int pnj)
            => DonneursDuRepliParPnj.Contains(pnj) && Reglage(ReglageToutReponse, true)
               && DonneursDuRepliParPnj[pnj].Any(d => d.Quete == quete);

        /// <summary>Un réglage oui/non ; <paramref name="parDefaut"/> si les réglages ne sont pas chargés (tests).</summary>
        private static bool Reglage(string cle, bool parDefaut)
        {
            try { return Reglages.ReglagesServeur.Booleen(cle); }
            catch { return parDefaut; }
        }

        internal sealed record OffreDialogue(int Quete, long Phrase);

        /// <summary>La première offre automatique éligible du PNJ sur cette carte, liée à sa phrase.</summary>
        internal static OffreDialogue? OffreAOuvrir(int npcId, long mapId)
        {
            var log = Log;
            if (log == null || _book == null) return null;

            var template = Npcs.TemplateOf(npcId);
            var written = NpcDialogues.For(npcId, mapId);
            var donnees = QuestsGivenBy(npcId, mapId);
            var alignement = ServiceAlignement.Donnees;
            int camp = SessionContext.State.Alignement.Camp;
            if (camp != 0 && ServiceAlignement.VerifierQuetes && alignement?.DuCamp(camp) is { } milice
                && milice.Pnj == npcId && milice.Carte == mapId)
            {
                donnees = donnees.OrderByDescending(id => _book.Of(id)?.CategoryId == milice.Categorie).ToArray();
            }
            // Étape D1b-172 : une offre dont l'objet (PO) ou la classe (PG) demandés ne sont pas ceux du
            // personnage ne passe plus devant les autres ; elle reste le repli si le donneur n'a rien d'autre.
            OffreDialogue? repli = null;
            foreach (int questId in donnees)
            {
                var quest = _book.Of(questId);
                if (quest == null) continue;
                long phrase = PhraseQuiLaDonne(quest, template, written);
                if (phrase == 0 && template != null && template.DialogMessageId > 0
                    && quest.Steps.Count > 0 && quest.Steps[0].DialogId == 0 && Reglage(ReglageSansPhrase, true)
                    && (written == null || (Reglage(ReglageSansPhraseSousArbre, true) && !ArbreLaDonne(written, quest.Id))))
                    phrase = template.DialogMessageId;   // D1b-235 : étape 0 sans phrase, offerte sur l'ouverture (lot 5 : aussi sous un arbre)
                if (phrase == 0 || !log.CanStart(questId, out _)) continue;
                var faits = new FaitsAvecObjets(log.FactsFor?.Invoke(questId) ?? log, ObjetsPortes);
                if (!Reglage(ReglageOffreObjetDAbord, true) || QuestCriterion.Judge(quest.Criterion, faits).Met)
                    return new(questId, phrase);
                repli ??= new(questId, phrase);
            }
            if (repli != null) return repli;

            // Un modèle peut servir de donneur historique quand le catalogue n'en déclare aucun.
            // Ce repli reste réservé à l'ouverture d'origine et à une première étape.
            long ouverture = written == null ? template?.DialogMessageId ?? 0 : 0;
            foreach (var etape in StepsHandedOverBy(ouverture))
            {
                var quete = _book.Of(etape.QuestId);
                if (quete is { Givers.Count: 0, Steps.Count: > 0 } && quete.Steps[0] == etape && log.CanStart(quete.Id, out _))
                    return new(quete.Id, ouverture);
            }
            return null;
        }

        /// <summary>
        /// Vrai si cette phrase est celle d'une offre de ce PNJ (une quête qu'il donne, ou le repli du
        /// modèle sans donneur déclaré), sans regarder ce que le personnage peut prendre maintenant.
        /// </summary>
        internal static bool PhraseAUneOffre(IEnumerable<Quest> donnees, IEnumerable<Quest> deLaPhrase,
                                             Npcs.Template? template, Astresang.World.Content.NpcDialogue? written, long phrase)
        {
            if (phrase <= 0) return false;
            foreach (var q in donnees)
                if (PhraseQuiLaDonne(q, template, written) == phrase) return true;
            if (written != null || template == null || template.DialogMessageId != phrase) return false;
            foreach (var q in deLaPhrase)
                if (q is { Givers.Count: 0, Steps.Count: > 0 } && q.Steps[0].DialogId == phrase) return true;
            return false;
        }

        /// <summary>
        /// Étape D1b-160 (repli, réglage <see cref="ReglageToutReponse"/>, allumé par défaut) : la règle d'avant,
        /// « toute réponse sur la phrase d'une quête donne les quêtes de cette phrase », sur les phrases sans
        /// offre de ce PNJ à cet endroit. Une offre reste réservée même si le personnage n'y est plus éligible.
        /// </summary>
        internal static IReadOnlyList<int> QuetesDuRepli(int pnj, long carte, long phrase)
        {
            if (_book is not { } book || phrase <= 0 || !Reglage(ReglageToutReponse, true)) return Array.Empty<int>();
            var quetes = StepsHandedOverBy(phrase).Select(s => s.QuestId).Distinct().ToList();
            if (quetes.Count == 0 || PhraseAUneOffre(QuestsGivenBy(pnj, carte).Select(book.Of).OfType<Quest>(),
                quetes.Select(book.Of).OfType<Quest>(), Npcs.TemplateOf(pnj), NpcDialogues.For(pnj, carte), phrase))
                return Array.Empty<int>();
            var exclues = ExcluesDuRepli();
            return quetes.Where(q => !exclues.Contains(q)).ToList();
        }

        /// <summary>Le fichier des quêtes retirées du repli ; vide s'il manque.</summary>
        internal const string FichierExcluesDuRepli = "quetes_repli_exclues.json";

        private static ILookup<int, (int Pnj, long Carte, int Quete)>? _donneursDuRepli;

        /// <summary>
        /// Les offres explicites par PNJ : celles de <see cref="Build"/>, sinon le fichier lu à la demande (D1b-196b).
        /// Avant, une phrase demandée avant le chargement (comptage du repli lancé seul) ne voyait aucune offre
        /// explicite et perdait 272, 273 et 274.
        /// </summary>
        private static ILookup<int, (int Pnj, long Carte, int Quete)> DonneursDuRepliParPnj
            => _donneursDuRepli ??= DonneursDuRepli().ToLookup(d => d.Pnj);

        internal static IReadOnlyList<(int Pnj, long Carte, int Quete)> DonneursDuRepli()
        {
            const string fichier = "quetes_donneurs_repli.json";
            var donneurs = new List<(int, long, int)>();
            string chemin = Astresang.Launcher.Paths.Resolve(fichier);
            if (!System.IO.File.Exists(chemin)) return donneurs;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                foreach (var d in doc.RootElement.GetProperty("donneurs").EnumerateArray())
                {
                    int pnj = d.GetProperty("pnj").GetInt32();
                    long carte = d.GetProperty("carte").GetInt64();
                    foreach (var q in d.GetProperty("quetes").EnumerateArray())
                        donneurs.Add((pnj, carte, q.GetInt32()));
                }
                return donneurs;
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                Console.WriteLine($"[Quêtes] {fichier} illisible : {e.Message}");
                return Array.Empty<(int, long, int)>();
            }
        }

        private static HashSet<int>? _excluesDuRepli;

        internal static IReadOnlySet<int> ExcluesDuRepli()
        {
            if (_excluesDuRepli != null) return _excluesDuRepli;
            var lues = new HashSet<int>();
            try
            {
                string chemin = Astresang.Launcher.Paths.Resolve(FichierExcluesDuRepli);
                if (System.IO.File.Exists(chemin))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var e in doc.RootElement.GetProperty("quetes").EnumerateArray()) lues.Add(e.GetInt32());
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Quêtes] {FichierExcluesDuRepli} illisible : {ex.Message}"); }
            return _excluesDuRepli = lues;
        }

        /// <summary>Which quests an NPC hands out, on that map or anywhere.</summary>
        /// <remarks>
        /// Built once at load, like the dialogue index and for the same reason: asking it the other
        /// way round would walk 1,976 quests every time somebody steps onto a map.
        /// </remarks>
        public static IReadOnlyList<int> QuestsGivenBy(int npcId, long mapId)
        {
            var here = new List<int>();
            if (GivenBy.TryGetValue(npcId, out var mine))
                foreach (var (questId, where) in mine)
                    if (where == 0 || where == mapId) here.Add(questId);
            if (DonneursDuRepliParPnj.Contains(npcId) && Reglage(ReglageToutReponse, true))
                foreach (var donneur in DonneursDuRepliParPnj[npcId])
                    if (donneur.Carte == mapId && !here.Contains(donneur.Quete)) here.Add(donneur.Quete);

            return here;
        }

        /// <summary>NPC to the quests it hands out, with the map each one is offered on.</summary>
        private static readonly Dictionary<int, List<(int Quest, long Map)>> GivenBy
            = new Dictionary<int, List<(int, long)>>();

        /// <summary>
        /// Sends this character's whole quest journal, one idu per quest under way.
        /// </summary>
        /// <remarks>
        /// Sent on entering the world, in place of what the replayed capture used to carry. That
        /// capture holds 261 idu frames in the first block and 4 more in the map block, and every
        /// one of them belongs to the account somebody recorded — so before this, anybody who
        /// logged in was shown a stranger's quest journal, and once there was an engine those
        /// quests would also have been ones the server did not think they had.
        ///
        /// Nothing is sent for a character with no quests, which is what a new one looks like.
        /// </remarks>
        public static async Task SendJournalAsync(NetworkStream stream)
        {
            var log = Log;
            if (log == null) return;

            if (_book == null) return;

            // One idr with the lot, which is how the captured block does it, rather than one idu
            // per quest. Sending it even when it is empty matters: the client fills the window from
            // this message, and an empty one is what says "this character has no journal".
            var doing = new List<(int, int, IReadOnlyList<int>, IReadOnlyCollection<int>)>();
            foreach (var run in log.Doing())
            {
                var step = _book.Step(run.StepId);
                if (step == null) continue;

                var objectives = new List<int>(step.Objectives.Count);
                foreach (var objective in step.Objectives) objectives.Add(objective.Id);

                doing.Add((run.QuestId, run.StepId, objectives, run.Done));
            }

            var finished = new List<int>();
            foreach (var pair in log.Runs)
            {
                if (pair.Value.Finished) finished.Add(pair.Key);
            }

            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Idr, QuestProtocol.BuildJournal(doing, finished)));

            Console.WriteLine($"[Quêtes] Journal envoyé : {doing.Count} en cours, {finished.Count} terminée(s).");
        }

        /// <summary>
        /// Ticks an objective off and sends whatever that changed.
        /// </summary>
        /// <remarks>
        /// One method for both ways an objective can be finished — the client saying so, and the
        /// server working it out — so that the packets that follow cannot differ between them.
        /// </remarks>
        public static async Task TickAsync(NetworkStream stream, int questId, int objectiveId,
                                           int amount = 0, int cible = 0, int distinctes = 0)
        {
            var log = Log;
            if (log == null) return;

            var move = log.Tick(questId, objectiveId, amount, cible: cible, distinctes: distinctes);
            if (move.Nothing) return;
            Console.WriteLine($"[Quêtes] Objectif {objectiveId} de la quête {questId} fait{(amount > 0 ? $" ({amount})" : "")}.");   // D1b-235 : suivi

            await AfterMoveAsync(stream, questId, move);
            await EmmenerApresAsync(stream, objectiveId);
        }

        /// <summary>
        /// Étape D1b-235 (lot 14) : l'objectif fait emmène le personnage ailleurs (« moves » de supplements.json) :
        /// la prison de 1595, où aucune porte ni aucun bord ne mène.
        /// </summary>
        private static async Task EmmenerApresAsync(NetworkStream stream, int objectiveId)
        {
            if (Complements.MoveAfter(objectiveId) is not { } lieu || GameState.IsInFight) return;
            int arrivee = await Astresang.Server.Handlers.TeleportHandler.ToMapAsync(stream, lieu.Map, lieu.Cell);
            Console.WriteLine($"[Quêtes] Objectif {objectiveId} fait : le personnage est emmené sur la carte {lieu.Map}, case {arrivee}.");
        }

        /// <summary>Finishes the step in hand outright and sends what that changed.</summary>
        public static async Task FinishStepAsync(NetworkStream stream, int questId)
        {
            var log = Log;
            if (log == null) return;

            var move = log.FinishStep(questId);
            if (move.Nothing) return;

            await AfterMoveAsync(stream, questId, move);
        }

        private static async Task AfterMoveAsync(NetworkStream stream, int questId, QuestMove move, bool dejaEnregistre = false)
        {
            var run = Log?.Run(questId);
            if (run == null) return;

            if (!dejaEnregistre) Save(questId, run);
            // Lot 15 (D1b-235) : l'alignement d'avant la fin, pour juger les suites (310 fait passer Brakmar au niveau 100,
            // sa suite 311 demande Pa=65, comme la 310 elle-meme).
            var alignementAvant = SessionContext.State.Alignement;
            if (move.QuestFinished) await ServiceAlignement.QueteTermineeAsync(stream, questId);

            if (move.StepFinished)
            {
                // idz names the step that WAS in hand, not the one now in hand, and it goes out
                // before the next step does. The tutorial shows that order 21 times.
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Idz,
                        QuestProtocol.BuildStepValidated(questId, move.FinishedStep)));

                await PayAsync(stream, move.FinishedStep);
            }

            if (!move.QuestFinished)
            {
                await SendStepAsync(stream, questId);
                if (move.StepFinished) await QueteFinieFermeAsync(stream, 0);   // D1b-235 : la quête attendue est peut-être déjà finie
            }
            else
            {
                Console.WriteLine($"[Quêtes] Quête {questId} terminée.");

                // Étape D1b-150 : le client n'apprenait jamais qu'elle était finie (seul l'idz de
                // la dernière étape partait), et elle restait dans « Quêtes suivies ». C'est l'ied
                // {1: quête} qui la retire (mesuré en jeu : ni l'idr, ni l'iel, ni l'ieg ne le font).
                // Le journal entier (idr) la range dans les terminées ; les marques de la carte
                // suivent, car une quête finie en ouvre souvent une autre chez le même PNJ.
                if (Reglages.ReglagesServeur.Booleen(ReglageJournalALaFin))
                {
                    await SendJournalAsync(stream);
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Ied, QuestProtocol.BuildQuestValidated(questId)));
                    await SendMarksAsync(stream, SessionContext.State.MapId);
                }

                // Y lo que esa misión acabada haya ganado. 259 logros cuelgan de terminar una, y
                // el 8518 «Primer tiempo» del tutorial es literalmente (Qf=2511).
                await Achievements.AfterQuestAsync(stream, questId);

                // Le sort qu'elle apprend, quand le catalogue ne le porte pas (étape D1b-92).
                await ApprendreSortsDeFinAsync(stream, questId);

                // Étape D1b-235 : les objectifs « finir la quête X » qui attendaient celle-ci.
                await QueteFinieFermeAsync(stream, questId);

                // Étape D1b-235 : la quête qui commence seule à la fin de celle-ci (datos/quetes_suites.json).
                foreach (int suite in SuitesDe(questId))
                    if (await DemarrerSuiteAsync(stream, suite, alignementAvant))
                        Console.WriteLine($"[Quêtes] La quête {suite} commence à la fin de la quête {questId}.");
                return;
            }

            // Une quête à vagues : ce que le serveur ne voit pas et qui suit ce qui vient d'être fait (D1b-43).
            await PasserAsync(stream, questId);

            // Étape D1b-235 : l'étape a changé sur place (ou un objectif a fait venir un PNJ) : le joueur reçoit
            // tout de suite ce qui apparaît sur sa carte, pour toute quête et pas seulement celles à vagues.
            // Y compris quand c'est l'arrivée qui l'a fait avancer, après l'envoi du jss (GameNodeProxy).
            await RafraichirCarteAsync(stream);
        }

        /// <summary>
        /// Hands over what a finished step promised: its items, its experience and its kamas.
        /// </summary>
        /// <remarks>
        /// Étape D1a-44. The experience and kamas used to be logged and never paid: they are
        /// <em>ratios</em>, and the base they multiply was not known. It is the client's own,
        /// read off GameAssembly.dll (<see cref="World.Quests.QuestRewardFormula"/>), so the
        /// number paid is the one the quest window showed.
        ///
        /// ONE reward, not all of them: a step carries one reward per bracket of level (375 steps
        /// have ten) and the client shows the first whose bracket holds the character's level.
        /// Paying them all handed over ten brackets of items at once.
        ///
        /// Nothing here can fail the step. A bag with no room, or an item id the database does not
        /// know, must not leave a quest half advanced — the step is already validated by the time
        /// this runs, on purpose.
        /// </remarks>
        private static async Task PayAsync(NetworkStream stream, int stepId)
        {
            var step = _book?.Step(stepId);
            if (step == null || step.Rewards.Count == 0) return;

            int level = GameState.CharacterLevel;
            var reward = RewardFor(step, level);
            if (reward == null) return;

            // Relecture D1b-192 (E2) : une quête de cité reprise après un changement de camp ne repaie pas une étape
            // déjà payée (objets, titres, expérience, kamas). L'étape reste validée.
            if (ServiceAlignement.RecompenseDejaVersee(GameState.CharacterId, step))
            {
                Console.WriteLine($"[Quêtes] L'étape {stepId} a déjà payé le personnage {GameState.CharacterId} " +
                                  "avant son changement de camp : rien n'est versé une seconde fois.");
                return;
            }

            foreach (var (item, count) in reward.Items)
            {
                bool given = await Equipment.GiveAsync(stream, item, Math.Max(1, count));
                if (!given)
                {
                    Console.WriteLine($"[Quêtes] L'objet {item} de l'étape {stepId} n'a " +
                                      "pas pu être donné.");
                }
            }

            // Títulos: apuntados para siempre y la lista del cliente renovada (étape D1b-39).
            if (reward.Titles.Count > 0)
            {
                await Ajouts.Decouvertes.GainsTitres.DonnerAsync(stream, GameState.CharacterId,
                    reward.Titles, Array.Empty<int>(), $"étape de quête {stepId}");
            }

            // El mismo bonus que la ventana de misiones (hox f1, étape D1b-83): lo pagado = lo mostrado.
            var (bonus, share) = Achievements.ExperienceModifier(Achievements.QuestRateField);
            var (xp, kamas) = Amounts(step, reward, level, bonus, share);
            if (xp <= 0 && kamas <= 0) return;

            if (xp > 0) await Experiencia.GanarAsync(stream, xp);
            if (kamas > 0)
            {
                GameState.Kamas += kamas;
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(GameState.Kamas)));
            }
            DatabaseManager.SaveCurrentCharacter();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            Console.WriteLine($"[Quêtes] L'étape {stepId} rapporte {xp} d'expérience et {kamas} kamas " +
                              $"(niveau {level}, bonus d'expérience {bonus} %, part {share} %).");
        }

        /// <summary>
        /// The experience and kamas of one reward of a step for a level, as the quest window shows
        /// them: <c>ld.nyf</c> hands <c>lg.nza</c> the bonus and share of <c>ezw</c> slots 0x5e and 0x62
        /// (<see cref="Achievements.ExperienceModifier"/> with <see cref="Achievements.QuestRateField"/>);
        /// the kamas (<c>lg.nzd</c>) get no bonus.
        /// </summary>
        public static (long Experience, long Kamas) Amounts(World.Quests.QuestStep step,
                                                            World.Quests.QuestReward reward, int level,
                                                            int bonusPercent = 0, int sharePercent = 100)
        {
            long xp = reward.ExperienceRatio > 0
                ? World.Quests.QuestRewardFormula.Experience(level, step.OptimalLevel, reward.ExperienceRatio,
                                                             step.Duration, bonusPercent, sharePercent)
                : 0;
            long kamas = reward.KamasRatio > 0
                ? World.Quests.QuestRewardFormula.Kamas(level, step.OptimalLevel, reward.KamasRatio, step.Duration,
                                                        reward.KamasScale)
                : 0;
            return (xp, kamas);
        }

        /// <summary>The reward of a step for a level: the first whose bracket holds it, as the client does.</summary>
        internal static World.Quests.QuestReward? RewardFor(World.Quests.QuestStep step, int level)
        {
            foreach (var reward in step.Rewards)
            {
                if (reward.Fits(level)) return reward;
            }
            return null;
        }

        private static void Save(int questId, QuestRun run)
        {
            long characterId = SessionContext.State.CharacterId;
            if (characterId == 0) return;

            DatabaseManager.SaveQuestProgress(characterId, new DatabaseManager.QuestRow(
                questId, run.StepId, QuestLog.Pack(run), run.Finished));
        }

        // ── L'arme fatale (étape D1b-92) : objectif fermé par un objet, sort de fin de quête ─────

        /// <summary>
        /// La quête dont l'étape en cours attend cet objectif, ou 0. Pure : le journal et le catalogue
        /// sont donnés, pour les tests.
        /// </summary>
        public static int QueteQuiAttend(QuestLog log, QuestCatalogue book, int objectiveId)
        {
            foreach (var run in log.Doing())
            {
                if (run.Done.Contains(objectiveId)) continue;
                var step = book.Step(run.StepId);
                if (step == null) continue;
                foreach (var objective in step.Objectives)
                {
                    if (objective.Id == objectiveId) return run.QuestId;
                }
            }
            return 0;
        }

        /// <summary>
        /// Cet objectif attend-il maintenant dans une quête de ce personnage ? (Un objet à effet 30
        /// ne sert qu'à ce moment-là.)
        /// </summary>
        public static bool ObjectifAttend(int objectiveId)
        {
            var log = Log;
            return log != null && _book != null && QueteQuiAttend(log, _book, objectiveId) != 0;
        }

        /// <summary>
        /// Ferme un objectif qui attend, de la quête qui l'attend. False s'il n'attend nulle part.
        /// Ce que l'usage d'un objet à effet 30 appelle (les Sacrifices de L'arme fatale).
        /// </summary>
        public static async Task<bool> FermerObjectifAsync(NetworkStream stream, int objectiveId)
        {
            var log = Log;
            if (log == null || _book == null) return false;

            int questId = QueteQuiAttend(log, _book, objectiveId);
            if (questId == 0) return false;

            Console.WriteLine($"[Quêtes] Objectif {objectiveId} de la quête {questId} validé en utilisant un objet.");
            await TickAsync(stream, questId, objectiveId);
            return true;
        }

        /// <summary>
        /// Apprend les sorts que cette quête donne en finissant (<c>datos/sorts_de_quetes.json</c>).
        /// Un sort déjà connu n'est pas redonné (<see cref="SortsApprenables.ApprendreAsync"/>).
        /// </summary>
        private static async Task ApprendreSortsDeFinAsync(NetworkStream stream, int questId)
        {
            foreach (var fin in SortsDeQuetes.De(questId))
            {
                await SortsApprenables.ApprendreAsync(stream, new SortsApprenables.Sort(
                    fin.Sort, fin.Nom, 0, 0, 0, Array.Empty<SortsApprenables.Cout>()));
            }
        }
    }

    /// <summary>
    /// Les sorts qu'une quête apprend en finissant (étape D1b-92) : <c>datos/sorts_de_quetes.json</c>.
    /// </summary>
    /// <remarks>
    /// Le catalogue d'Ankama ne porte pas toujours le sort : la récompense 5706 de L'arme fatale n'a ni
    /// sort ni objet, Nécronyx venait d'un geste de leur serveur. Sans fichier : aucun sort, comme avant.
    /// </remarks>
    public static class SortsDeQuetes
    {
        public sealed record Fin(int Quete, int Sort, string Nom);

        private static readonly Lazy<List<Fin>> _tous = new(() => Lire(
            System.IO.Path.Combine(Astresang.Launcher.Paths.Root, "datos", "sorts_de_quetes.json")));

        public static IReadOnlyList<Fin> Tous => _tous.Value;

        public static IEnumerable<Fin> De(int questId)
        {
            foreach (var fin in Tous)
            {
                if (fin.Quete == questId) yield return fin;
            }
        }

        /// <summary>Le fichier lu ; absent ou illisible : liste vide, et le serveur le dit.</summary>
        public static List<Fin> Lire(string fichier)
        {
            var liste = new List<Fin>();
            if (!System.IO.File.Exists(fichier)) return liste;

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(fichier));
                if (!doc.RootElement.TryGetProperty("sorts", out var sorts)) return liste;
                foreach (var e in sorts.EnumerateArray())
                {
                    if (!e.TryGetProperty("quete", out var q) || !q.TryGetInt32(out int quete)) continue;
                    if (!e.TryGetProperty("sort", out var s) || !s.TryGetInt32(out int sort)) continue;
                    string nom = e.TryGetProperty("nom", out var n) ? n.GetString() ?? "" : "";
                    if (quete > 0 && sort > 0) liste.Add(new Fin(quete, sort, nom));
                }
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException
                                           or System.IO.IOException)
            {
                Console.WriteLine($"[Quêtes] sorts_de_quetes.json illisible, aucun sort de fin de quête : {ex.Message}");
                liste.Clear();
            }

            return liste;
        }
    }

    /// <summary>Étape D1b-118 : le réglage qui fait juger l'alignement des conditions de quête.</summary>
    internal sealed class ReglagesAlignementQuetes : Reglages.IDeclareReglages
    {
        public IEnumerable<Reglages.Reglage> Declarer()
        {
            yield return Reglages.Reglage.OuiNon(Quests.ReglageAlignement, "Quêtes",
                "Quêtes : vérifier le camp, le niveau d'alignement et le rang d'ordre du personnage (milices, avis de recherche et ordres).",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglageJournalALaFin, "Quêtes",
                "Quêtes : à la fin d'une quête, renvoyer le journal et les marques au client (sans cela, une quête finie reste dans « Quêtes suivies »).",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglagePhraseDuDonneur, "Quêtes",
                "Quêtes : un donneur sans arbre écrit pour la quête s'ouvre sur la phrase de la quête (prise parmi toutes ses phrases du client), et n'importe quelle réponse la donne.",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglagePhraseDuVoisin, "Quêtes",
                "Quêtes : quand aucun donneur n'a la phrase de la quête, un autre PNJ posé sur la carte du donneur qui l'a donne la quête (lu au démarrage).",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglageSansPhrase, "Quêtes",
                "Quêtes (D1b-235, allumé au départ : DV.192) : une quête dont l'étape 0 n'a aucune phrase s'offre sur la phrase d'ouverture de son donneur (sans arbre écrit), qui propose « Accepter la quête ». Ouvre une centaine de quêtes ; éteint, elles restent fermées.",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglageSansPhraseSousArbre, "Quêtes",
                "Quêtes (D1b-235 lot 5) : la règle précédente aussi chez un donneur à arbre écrit qui ne donne pas la quête : elle s'offre par la branche de quête ajoutée en dernière réponse. Éteint : ces quêtes restent fermées (8 au PNJ 5583).",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglageToutReponse, "Quêtes",
                "Quêtes : là où aucune offre du PNJ n'est liée à la phrase, toute réponse sur la phrase d'une quête la donne (règle d'avant D1b-160, gardée en repli). Une phrase qui porte une offre ne donne que l'offre affichée.",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglagePhraseSupposee, "Quêtes",
                "Quêtes (allumé au départ : DV.211, étape D1b-235) : une phrase de 1re étape qu'aucun PNJ du client ne dit (la 144 « Chargez ! » de Starky, les quêtes d'alignement de Bonta et Brâkmar) est supposée être celle du donneur, qui la donne. Une phrase dite par un PNJ n'est jamais supposée (D1b-156 reste valable pour elles). Éteint : ces quêtes restent fermées.",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglageObjetVerifie, "Quêtes",
                "Quêtes : vérifier l'objet porté demandé par une condition (PO). Éteint : laissé passer comme avant ; l'allumer ferme 36 quêtes à un personnage qui n'a pas encore l'objet (à décider par le responsable).",
                false);
            yield return Reglages.Reglage.OuiNon(Quests.ReglageOffreObjetDAbord, "Quêtes",
                "Quêtes : un donneur qui a plusieurs offres s'ouvre d'abord sur une offre dont l'objet (PO) et la classe (PG) demandés sont ceux du personnage ; les autres restent en repli (rien n'est fermé).",
                true);
            yield return Reglages.Reglage.OuiNon(Quests.ReglageClasseVerifiee, "Quêtes",
                "Quêtes : vérifier la classe demandée par une condition (PG, quêtes de classe). Éteint : laissée passer comme avant ; l'allumer réserve chaque quête de classe à sa classe (à décider par le responsable).",
                false);
        }
    }
}
