using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Boites;
using Astresang.Server.Ajouts.Forge;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// A workshop: the craft station of every craft job, the magus table of smithmagic, and the
    /// grinder that breaks items into runes.
    /// </summary>
    /// <remarks>
    /// ─── The cycle, measured ────────────────────────────────────────────────────────────────
    ///
    /// Open (every workshop capture, the oven, the mill, the alembic, the five magus tables):
    ///
    ///   C iwo { skill instance, element }
    ///   S iwn { f1: 1, element, skill, who }   ivx (with the kamas)   hlm {}   kgq { skill }
    ///   C itr { f3: 2 }                        S ivx   hlm {}
    ///
    /// Craft (the tutorial's ring, the grinder's rune fusion):
    ///
    ///   C kew { f2: result }          S kfb, one per stack the recipe needs
    ///   C kcr { f1: ±n, f2: uid }     S kfb when it enters, kex when it changes, kfs when it leaves
    ///   C kdx { f1: count }           S kgl { f1: count }
    ///   C kep { f1: true, f2: step }  S ium or ivj and kfs for each stack, itf or itu for the
    ///                                   result, kdr { f2 { f4: item }, f3: 2 }, isz on a new level,
    ///                                   irq, iun, and kgl { f1: 1 } after a craft of several
    ///
    /// Runes (two smithmagic sessions, 114 runes), two ways:
    ///
    ///   C kcr { f1: 1, f2: item }       S kfb: the item goes on the table
    ///   C kcj { f1: rune, f3: 1, f6 }   S kfb (the rune), irq when it entered, ivj or ium, kfs,
    ///                                     kdr { f2 { pool change, pool, item }, f3 }, kex, iun, kdb
    ///   C kcr { f1: 1, f2: rune }       S kfb: the rune in its slot
    ///   C kep { f1: true, f2: step }    S irq, ivj, kfs, kdr, kex, iun: the same, without kfb and kdb
    ///
    /// A signature rune laid on the table with kcr goes with the next rune: spent either way, the
    /// item signed only when that rune enters.
    ///
    /// Break (the grinder, skill 181):
    ///
    ///   C iwo                           S iwn, kbv {}
    ///   C kcr { f1: ±n, f2: uid }       S kfb (no float), kfs
    ///   C kbj { f2: true, f3: step }    S kgt { f3: 1, f4: me }, ium per item, ivj or iua per
    ///                                     rune, iun, kfp { per item: its runes, its coefficient }
    ///   C kla                           S khd { f3: 11 }
    ///
    /// Close: C kla   S khd { f3: 11 }, ivx, hlm {}.
    ///
    /// A magus table can also be a commission's (see <see cref="CommissionHandler"/>): then the
    /// item on it is the customer's, a rune or a signature may be theirs too, and every message
    /// the magus gets goes to the customer as well, marked as the other one's doing.
    /// </remarks>
    public static class WorkshopHandler
    {
        /// <summary>What one character has open.</summary>
        public sealed class Bench
        {
            public int ElementId { get; init; }
            public int SkillId { get; init; }

            /// <summary>A magus table: one item on it, and runes instead of recipes.</summary>
            public bool Magus { get; init; }

            /// <summary>The grinder breaking items.</summary>
            public bool Breaker { get; init; }

            /// <summary>An artisans' book: the directory is open.</summary>
            public bool Book { get; init; }

            /// <summary>A commission's table: the item on it is the customer's.</summary>
            public Commission? Commission { get; init; }

            /// <summary>What lies on a craft bench or the grinder: which stack and how many of it.</summary>
            public List<(long Uid, int Quantity)> Slots { get; } = new List<(long, int)>();

            /// <summary>How many times the recipe is to be crafted.</summary>
            public int Count { get; set; } = 1;

            /// <summary>The item on the magus table; zero when there is none.</summary>
            public long Item { get; set; }

            /// <summary>
            /// D1b-101 : la pile posée sur la table (plus d'un objet sur la ligne) et ses effets d'avant la pose,
            /// rendus au reste de la pile quand la première rune sépare l'objet forgé (<see cref="PileSurLaTable"/>).
            /// </summary>
            public (long Uid, string Effets)? PileAvantLaPose { get; set; }

            /// <summary>The rune laid on the magus table, and whether it is the customer's.</summary>
            public (long Uid, bool Customers)? RuneSlot { get; set; }

            /// <summary>The signature rune laid on the magus table, and whether it is the customer's.</summary>
            public (long Uid, bool Customers)? SignatureSlot { get; set; }
        }

        /// <summary>The "Base" job: the grinder's fusions and the odd quest recipe. It has no level.</summary>
        public const int BaseJob = 1;

        /// <summary>"Ninguna forjamagia futura": an item that carries it takes no rune.</summary>
        public const int NoMoreSmithmagic = Forgemagic.NoMoreSmithmagic;

        /// <summary>No more crafts at once than this, whatever the client asks.</summary>
        public const int MaxCount = 10000;

        [ThreadStatic] private static Random? _random;
        private static Random Dice => _random ??= new Random();

        public static bool IsOpen => SessionContext.State.Workshop != null;

        private static Task SendAsync(NetworkStream stream, string opcode, byte[] body)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(opcode, body));

        private static Task SendAsync(GameSession? session, string opcode, byte[] body)
            => session == null ? Task.CompletedTask : session.SendAsync(ConnectionProtocol.Push(opcode, body));

        /// <summary>
        /// The body of hlm for this character: their storage boxes, the inventory tabs they made
        /// (<see cref="ServiceBoites"/>, step D1b-27). The client rebuilds every tab from each hlm it
        /// gets, so an empty one hid them all until the next login (step D1b-85). Empty when the
        /// boxes are switched off, or when they cannot be read: the inventory still answers.
        /// </summary>
        internal static byte[] Boxes(long characterId)
        {
            try
            {
                return characterId > 0 && ReglagesBoites.EstActif() ? ServiceBoites.ContenuPour(characterId) : Array.Empty<byte>();
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Atelier] Boîtes de {characterId} non lues ({e.GetType().Name}) : hlm envoyé vide.");
                return Array.Empty<byte>();
            }
        }

        // ─── Open and close ─────────────────────────────────────────────────────────────────

        public static async Task OpenAsync(NetworkStream stream, int elementId, int skillId)
        {
            if (SessionContext.State.Commission != null)
            {
                Console.WriteLine($"[Atelier] {SessionContext.State.CharacterId} est dans une commande ; élément {elementId} non ouvert.");
                return;
            }

            if (skillId == Workshops.BookSkill)
            {
                await ArtisanHandler.OpenBookAsync(stream, elementId, skillId);
                return;
            }

            if (skillId == Breaking.Skill)
            {
                SessionContext.State.Workshop = new Bench { ElementId = elementId, SkillId = skillId, Breaker = true };
                await SendAsync(stream, Op.Iwn, ConnectionProtocol.BuildElementInUse(
                    elementId, skillId, SessionContext.State.CharacterId));
                await SendAsync(stream, Op.Kbv, Array.Empty<byte>());
                Console.WriteLine($"[Atelier] Élément {elementId} ouvert pour briser des objets.");
                return;
            }

            if (!SkillManager.TryGet(skillId, out var skill))
            {
                Console.WriteLine($"[Atelier] Compétence {skillId} inconnue sur l'élément {elementId}.");
                return;
            }
            if (!skill.IsForgemagus && RecipeManager.ForSkill(skillId).Count == 0)
            {
                Console.WriteLine($"[Atelier] La compétence {skillId} n'a aucune recette ; élément {elementId} non ouvert.");
                return;
            }

            await RemplacerAsync(stream, SessionContext.State.Workshop);
            SessionContext.State.Workshop = new Bench { ElementId = elementId, SkillId = skillId, Magus = skill.IsForgemagus };

            await SendAsync(stream, Op.Iwn, ConnectionProtocol.BuildElementInUse(
                elementId, skillId, SessionContext.State.CharacterId));
            await SendAsync(stream, Op.Ivx, ConnectionProtocol.BuildInventory());
            await SendAsync(stream, Op.Hlm, Boxes(SessionContext.State.CharacterId));
            await SendAsync(stream, Op.Kgq, WorkshopProtocol.BuildOpened(skillId));

            Console.WriteLine($"[Atelier] Élément {elementId} ouvert avec la compétence {skillId} " +
                              (skill.IsForgemagus ? "(table de forgemagie)." : $"({RecipeManager.ForSkill(skillId).Count} recettes)."));
        }

        /// <summary>
        /// Étape D1b-117 : un établi ouvert par-dessus un autre. Le jeu garde la même fenêtre et n'en vide pas les
        /// cases : ce qui était posé sur le premier lui est repris (kfs) avant le kgq du suivant.
        /// </summary>
        internal static Task RemplacerAsync(NetworkStream stream, Bench? avant)
            => avant == null || avant.Magus ? Task.CompletedTask : EmptyBenchAsync(stream, avant);

        public static async Task CloseAsync(NetworkStream stream)
        {
            var bench = SessionContext.State.Workshop;
            SessionContext.State.Workshop = null;
            SessionContext.State.DirectoryJob = 0;
            await SendAsync(stream, Op.Khd, ConnectionProtocol.BuildShopClosed());
            if (bench?.Breaker == true || bench?.Book == true) return;   // the grinder's close, and the book's, is the khd alone
            await SendAsync(stream, Op.Ivx, ConnectionProtocol.BuildInventory());
            await SendAsync(stream, Op.Hlm, Boxes(SessionContext.State.CharacterId));
        }

        /// <summary>
        /// A map change: a commission ends for both (each gets its khd from CommissionHandler).
        /// </summary>
        /// <remarks>
        /// Step D1b-106: the bench itself is no longer emptied here in silence. That left the client
        /// with its table open and no khd, and every bench after it refused to open. It is closed,
        /// khd and all, once the new map is shown (Ajouts.Fenetres.FenetresAuChangementDeCarte).
        /// </remarks>
        public static void Forget()
        {
            var session = SessionContext.Current;
            if (session.State.Commission != null) _ = CommissionHandler.AbandonAsync(session);
        }

        /// <summary>itr: the client wants its inventory again. ivx and hlm (empty in the twelve captures: no boxes there).</summary>
        public static async Task InventoryAsync(NetworkStream stream)
        {
            await SendAsync(stream, Op.Ivx, ConnectionProtocol.BuildInventory());
            await SendAsync(stream, Op.Hlm, Boxes(SessionContext.State.CharacterId));
        }

        // ─── The craft bench ────────────────────────────────────────────────────────────────

        /// <summary>kew: a recipe picked in the list fills the bench with the stacks it needs.</summary>
        public static async Task SelectRecipeAsync(NetworkStream stream, byte[] payload)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Kew)) return;   // D1b-129b : hors de l'aiguillage
            var bench = SessionContext.State.Workshop;
            byte[]? kew = ConnectionProtocol.ReadPayload(payload, Op.Kew);
            if (bench == null || bench.Magus || bench.Breaker || kew == null) return;

            int result = (int)VarOf(kew, 2);
            if (!CraftHandler.TryResolveRecipe(bench.SkillId, result, out var recipe, out string error))
            {
                Console.WriteLine($"[Atelier] Recette {result} refusée : {error}");
                return;
            }

            await EmptyBenchAsync(stream, bench);
            foreach (var ingredient in recipe.Ingredients)
            {
                int left = ingredient.Quantity;
                foreach (var stack in BagStacksOf(ingredient.ItemId))
                {
                    if (left <= 0) break;
                    int take = Math.Min(left, stack.Quantity);
                    bench.Slots.Add((stack.Uid, take));
                    left -= take;
                    await SendAsync(stream, Op.Kfb, WorkshopProtocol.BuildAdded(stack.Template, stack.Effects, take, stack.Uid));
                }
            }
            Console.WriteLine($"[Atelier] Recette {result} : {bench.Slots.Count} pile(s) sur l'établi.");
        }

        /// <summary>
        /// kcr inside a workshop: a stack onto the bench or the grinder, off it, or onto the magus
        /// table -- the item, a rune in its slot, the signature in its own.
        /// </summary>
        /// <returns>False when no workshop is open, so the chest gets it.</returns>
        public static async Task<bool> MoveAsync(NetworkStream stream, byte[] payload)
        {
            var bench = SessionContext.State.Workshop;
            if (bench == null) return false;
            byte[]? kcr = ConnectionProtocol.ReadPayload(payload, Op.Kcr);
            if (kcr == null) return true;

            // f1 is a signed int32: -1 travels as the ten-byte varint and reads back negative.
            int delta = (int)VarOf(kcr, 1);
            long uid = VarOf(kcr, 2);
            if (uid == 0 || delta == 0) return true;

            var item = Equipment.ByUid(uid);
            if (bench.Magus)
            {
                await MoveOnTableAsync(stream, bench, item, uid, delta);
                return true;
            }

            // The grinder only takes what gives runes; a craft bench takes anything.
            if (bench.Breaker && delta > 0 && (item == null || !Breaking.Breakable(item.Effects))) return true;

            int index = bench.Slots.FindIndex(s => s.Uid == uid);
            int had = index >= 0 ? bench.Slots[index].Quantity : 0;
            int now = item == null || item.Position != Equipment.Bag ? 0 : Math.Clamp(had + delta, 0, item.Quantity);
            if (now == had) return true;

            bool withFloat = !bench.Breaker;
            if (now == 0)
            {
                bench.Slots.RemoveAt(index);
                await SendAsync(stream, Op.Kfs, WorkshopProtocol.BuildRemoved(uid));
            }
            else if (index < 0)
            {
                bench.Slots.Add((uid, now));
                await SendAsync(stream, Op.Kfb, WorkshopProtocol.BuildAdded(item!.Template, item.Effects, now, uid, withFloat));
            }
            else
            {
                bench.Slots[index] = (uid, now);
                await SendAsync(stream, Op.Kex, WorkshopProtocol.BuildModified(item!.Template, item.Effects, now, uid));
            }
            return true;
        }

        /// <summary>kdx: how many times to craft.</summary>
        public static async Task CountAsync(NetworkStream stream, byte[] payload)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Kdx)) return;   // D1b-129b : hors de l'aiguillage
            var bench = SessionContext.State.Workshop;
            byte[]? kdx = ConnectionProtocol.ReadPayload(payload, Op.Kdx);
            if (bench == null || bench.Breaker || kdx == null) return;

            bench.Count = (int)Math.Clamp(VarOf(kdx, 1), 1, MaxCount);
            await SendAsync(stream, Op.Kgl, WorkshopProtocol.BuildCount(bench.Count));
            // D1b-64 : sur une table de forgemagie, c'est « Fusionner tout » (le kep suivant pose ce nombre de runes).
            if (bench.Magus) Console.WriteLine($"[Atelier] Table de forgemagie : kdx demande {bench.Count} rune(s) (tout fusionner).");
        }

        /// <summary>kep in a workshop: the craft button, or the magus' "apply the rune in the slot".</summary>
        /// <returns>False when no workshop is open, so a trade gets it.</returns>
        public static Task<bool> CraftAsync(NetworkStream stream, byte[] payload)
            => CraftAsync(stream, payload, DatabaseManager.WorldConnectionString);

        internal static async Task<bool> CraftAsync(NetworkStream stream, byte[] payload, string connexion)
        {
            var bench = SessionContext.State.Workshop;
            if (bench == null) return false;
            byte[]? kep = ConnectionProtocol.ReadPayload(payload, Op.Kep);
            if (kep == null || bench.Breaker || VarOf(kep, 1) == 0) return true;

            if (bench.Magus)
            {
                await MergeSlottedAsync(stream, bench);
                return true;
            }

            // What is on the bench, by template, the signature rune apart: it signs, it is no ingredient.
            var ingredients = new Dictionary<int, int>();
            bool signs = false;
            foreach (var (uid, quantity) in bench.Slots)
            {
                var item = Equipment.ByUid(uid);
                if (item == null || item.Position != Equipment.Bag) continue;
                if (item.Template == Forgemagic.SignatureRune) { signs = true; continue; }
                ingredients[item.Template] = ingredients.TryGetValue(item.Template, out int had) ? had + quantity : quantity;
            }

            var recipe = CraftHandler.Match(bench.SkillId, ingredients);
            int jobLevel = recipe == null ? 0 : SessionContext.State.JobLevel(recipe.JobId);
            var template = recipe == null ? null : Forgemagic.TemplateOf(recipe.ResultId);
            int count = bench.Count;
            var parRecette = recipe?.Ingredients.GroupBy(i => i.ItemId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
            if (parRecette != null)
                foreach (var (gid, quantite) in parRecette) count = Math.Min(count, BagCount(gid) / quantite);

            string? refusal = recipe == null ? "les ingrédients ne font aucune recette de cet atelier"
                            : recipe.JobId != BaseJob && jobLevel < recipe.ResultLevel && !SessionContext.State.ForgeGod
                                ? $"métier {recipe.JobId} niveau {jobLevel}, la recette demande {recipe.ResultLevel}"
                            : template == null ? $"aucun modèle pour {recipe.ResultId}"
                            : count <= 0 ? "le sac ne contient pas de quoi fabriquer une fois"
                            : null;
            if (refusal != null)
            {
                await SendAsync(stream, Op.Kdr, WorkshopProtocol.BuildImpossible());
                Console.WriteLine($"[Atelier] Fabrication refusée : {refusal}.");
                return true;
            }

            var e = SessionContext.State;
            int signatures = signs ? Math.Min(count, BagCount(Forgemagic.SignatureRune)) : 0;
            var ordre = bench.Slots.Select((s, i) => (s.Uid, i)).ToDictionary(x => x.Uid, x => x.i);
            var sac = Equipment.All.Where(o => o.Position == Equipment.Bag && o.Quantity > 0)
                .OrderBy(o => ordre.GetValueOrDefault(o.Uid, int.MaxValue)).ThenBy(o => o.Uid).ToList();
            string Effets(bool signe)
            {
                var effets = Forgemagic.Roll(template!, Dice);
                if (signe) effets = Forgemagic.Signed(effets, Forgemagic.CraftedBy, e.CharacterName);
                return Forgemagic.Serialize(effets);
            }

            var fabrication = FabricationAtelier.Fabriquer(connexion, e.CharacterId, recipe!.ResultId, count, signatures,
                Forgemagic.Stacks(template!), Effets, parRecette, sac);
            if (fabrication == null)
            {
                await SendAsync(stream, Op.Kdr, WorkshopProtocol.BuildImpossible());
                return true;
            }

            var ajouts = SuivreSorties(e.CharacterId, recipe.ResultId, fabrication.Sorties);
            foreach (var prelevement in fabrication.Ingredients) AppliquerConsommation(prelevement);

            count = fabrication.Sorties.Sum(s => s.Quantite);
            signatures = fabrication.Signatures;
            await Ajouts.Succes.ServiceSucces.FabriqueAsync(stream, recipe.ResultId, count);
            foreach (var prelevement in fabrication.Ingredients)
                await AnnoncerConsommationAsync(SessionContext.Current, prelevement, inWorkshop: true);
            await EmptyBenchAsync(stream, bench);
            foreach (var (item, empile) in ajouts)
                if (empile) await SendAsync(stream, Op.Itu, WorkshopProtocol.BuildStackGrew(item.Uid, item.Quantity));
            var nouveaux = ajouts.Where(a => !a.Regroupe).Select(a => Arrival(a.Item)).ToList();
            if (nouveaux.Count > 0)
                await SendAsync(stream, Op.Itf, WorkshopProtocol.BuildItemsArrived(nouveaux));

            var premier = ajouts[0].Item;
            await SendAsync(stream, Op.Kdr, WorkshopProtocol.BuildCrafted(recipe.ResultId, premier.Effects, count, premier.Uid));

            int experience = 0;
            if (recipe.JobId != BaseJob)
            {
                experience = JobExperience.Craft(jobLevel, recipe.ResultLevel) * count;
                await GiveJobExperienceAsync(stream, recipe.JobId, experience);
            }
            await SendPodsAsync(SessionContext.Current);
            if (bench.Count > 1)
            {
                bench.Count = 1;
                await SendAsync(stream, Op.Kgl, WorkshopProtocol.BuildCount(1));
            }

            Console.WriteLine($"[Atelier] Fabriqué {count} x {recipe.ResultId} (recette niveau {recipe.ResultLevel}, " +
                              $"métier {recipe.JobId} niveau {jobLevel}), +{experience} xp" +
                              (signatures > 0 ? $", {signatures} signé(s)." : "."));
            await Managers.Quests.OnCraftedAsync(stream, recipe.ResultId, count); // étape D1b-127
            return true;
        }

        private static (int, IReadOnlyList<Equipment.ItemEffect>, int, long) Arrival(Equipment.Item item)
            => (item.Template, item.Effects, item.Quantity, item.Uid);

        // ─── The magus table ────────────────────────────────────────────────────────────────

        /// <summary>
        /// kcr on a magus table: a rune goes into the rune slot, the signature into its own, and
        /// on a table of one's own an item of the table's types onto it.
        /// </summary>
        private static async Task MoveOnTableAsync(NetworkStream stream, Bench bench, Equipment.Item? item, long uid, int delta)
        {
            var customer = bench.Commission == null ? null : SessionRegistry.FindByCharacter(bench.Commission.CustomerId);
            bool withFloat = bench.Commission == null;

            if (delta < 0)
            {
                if (bench.RuneSlot?.Uid == uid && !bench.RuneSlot.Value.Customers) bench.RuneSlot = null;
                else if (bench.SignatureSlot?.Uid == uid && !bench.SignatureSlot.Value.Customers) bench.SignatureSlot = null;
                else if (bench.Item == uid && bench.Commission == null) { bench.Item = 0; bench.PileAvantLaPose = null; }
                else return;
                await SendAsync(stream, Op.Kfs, WorkshopProtocol.BuildRemoved(uid));
                await SendAsync(customer, Op.Kfs, WorkshopProtocol.BuildRemoved(uid, remote: true));
                return;
            }

            if (item == null || item.Position != Equipment.Bag) return;
            if (item.Template == Forgemagic.SignatureRune || Forgemagic.RuneOf(item.Template) != null
                || Forgemagic.TranscendenceOf(item.Template) != null || ForgeServeur.EstOutil(item.Template))
            {
                bool signature = item.Template == Forgemagic.SignatureRune;
                var slot = signature ? bench.SignatureSlot : bench.RuneSlot;
                if (slot != null)
                {
                    await SendAsync(stream, Op.Kfs, WorkshopProtocol.BuildRemoved(slot.Value.Uid));
                    await SendAsync(customer, Op.Kfs, WorkshopProtocol.BuildRemoved(slot.Value.Uid, remote: true));
                }
                if (signature) bench.SignatureSlot = (uid, false);
                else bench.RuneSlot = (uid, false);
                await SendAsync(stream, Op.Kfb, WorkshopProtocol.BuildAdded(item.Template, item.Effects, 1, uid, withFloat));
                await SendAsync(customer, Op.Kfb, WorkshopProtocol.BuildAdded(item.Template, item.Effects, 1, uid, false, remote: true));
                return;
            }

            // An item to mage: only on a table of one's own; a commission's item is the customer's.
            if (bench.Commission != null) return;
            var template = Forgemagic.TemplateOf(item.Template);
            if (template == null || !SkillManager.TryGet(bench.SkillId, out var skill)
                || (!skill.ModifiableItemTypeIds.Contains(template.Type) && !SessionContext.State.ForgeGod))
            {
                Console.WriteLine($"[Atelier] L'objet {item.Template} (type {template?.Type}) ne va pas avec la compétence {bench.SkillId}.");
                return;
            }

            if (bench.Item != 0 && bench.Item != uid)
                await SendAsync(stream, Op.Kfs, WorkshopProtocol.BuildRemoved(bench.Item));
            if (bench.Item != uid)
                bench.PileAvantLaPose = item.Quantity > 1 ? (uid, Forgemagic.Serialize(item.Effects)) : null;
            bench.Item = uid;

            // Forge lisible (D1b-25) : l'objet reçoit son état de forge dès qu'il est posé, pour que
            // la ligne annoncée ne change plus, même avant la première rune. D1b-101 : une pile ne monte
            // sur la table que pour un objet (kfb à 1) ; elle n'est coupée qu'à la première rune.
            var prepare = ForgeServeur.Preparer(template, item.Effects, new HasardDe(Dice));
            if (prepare != null) Equipment.Rewrite(item, item.Quantity, prepare);
            await SendAsync(stream, Op.Kfb, WorkshopProtocol.BuildAdded(item.Template, item.Effects, 1, uid));
        }

        /// <summary>kcj: one rune out of the bag, straight onto the item on the magus table.</summary>
        public static async Task RuneAsync(NetworkStream stream, byte[] payload)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Kcj)) return;   // D1b-129b : hors de l'aiguillage
            var bench = SessionContext.State.Workshop;
            byte[]? kcj = ConnectionProtocol.ReadPayload(payload, Op.Kcj);
            if (bench == null || !bench.Magus || kcj == null) return;

            var rune = Equipment.ByUid(VarOf(kcj, 1));
            if (rune == null || rune.Position != Equipment.Bag)
            {
                Console.WriteLine("[Atelier] Rune refusée : cette rune n'est pas dans le sac.");
                return;
            }
            await ApplyAsync(stream, bench, SessionContext.Current, rune, typed: true);
        }

        /// <summary>kep on a magus table: the rune in the slot goes onto the item.</summary>
        private static async Task<Forgemagic.Result?> ApplySlottedRuneAsync(NetworkStream stream, Bench bench, bool notice = true)
        {
            if (bench.RuneSlot is not { } slot) return null;
            var owner = slot.Customers && bench.Commission != null
                ? SessionRegistry.FindByCharacter(bench.Commission.CustomerId)
                : SessionContext.Current;
            if (owner == null) return null;
            var rune = CommissionHandler.As(owner, () => Equipment.ByUid(slot.Uid));
            if (rune == null || rune.Position != Equipment.Bag)
            {
                bench.RuneSlot = null;
                return null;
            }
            return await ApplyAsync(stream, bench, owner, rune, typed: false, notice: notice);
        }

        /// <summary>
        /// kep on a magus table (D1b-64): one rune, or the game's « Fusionner tout » when a kdx asked
        /// for more. Then the slot's rune is laid again and again, out of the same bag, one at a time
        /// with the same messages as kcj, until the count is spent, the bag is empty, or
        /// <see cref="FusionTout.Arret"/> says stop (refused, a line dropped with the box ticked, the
        /// exo is on, the line reached its maximum). One chat line sums it up.
        /// </summary>
        private static async Task MergeSlottedAsync(NetworkStream stream, Bench bench)
        {
            int asked = bench.Count;
            bench.Count = 1;
            if (asked <= 1 || bench.RuneSlot is not { } slot)
            {
                await ApplySlottedRuneAsync(stream, bench);
                return;
            }
            var owner = slot.Customers && bench.Commission != null
                ? SessionRegistry.FindByCharacter(bench.Commission.CustomerId)
                : SessionContext.Current;
            var first = owner == null ? null : CommissionHandler.As(owner, () => Equipment.ByUid(slot.Uid));
            if (owner == null || first == null || first.Position != Equipment.Bag)
            {
                await ApplySlottedRuneAsync(stream, bench);
                return;
            }

            int gid = first.Template;
            int count = FusionTout.Nombre(asked, CommissionHandler.As(owner, () => BagCount(gid)));
            int? effect = Forgemagic.RuneOf(gid)?.Effect;
            var item = ObjetSurLaTable();
            var template = item == null ? null : Forgemagic.TemplateOf(item.Template);
            bool underMax = effect != null && template != null && FusionTout.SousLeMax(template, item!.Effects, effect.Value);
            bool stopOnDrop = ForgeServeur.CasesDe(SessionContext.State.CharacterId).Arret;
            var customer = bench.Commission == null ? null : SessionRegistry.FindByCharacter(bench.Commission.CustomerId);

            int laid = 0, entered = 0;
            string? end = null;
            for (int n = 0; n < count; n++)
            {
                Forgemagic.Result? result;
                if (n == 0) result = await ApplySlottedRuneAsync(stream, bench, notice: false);
                else
                {
                    var next = CommissionHandler.As(owner, () => BagStacksOf(gid).FirstOrDefault());
                    if (next == null) { end = "plus de rune"; break; }
                    result = await ApplyAsync(stream, bench, owner, next, typed: true, notice: false);
                }
                if (result == null) { end = "rune bloquée"; break; }
                if (result.Refusal == null) { laid++; if (result.Succeeded) entered++; }
                if (effect == null) break;   // a stabiliser, an orb, a signature, a transcendence: once
                item = ObjetSurLaTable();
                end = item == null || template == null ? "plus d'objet sur la table"
                    : FusionTout.Arret(template, item.Effects, effect.Value, result, stopOnDrop, underMax);
                if (end != null) break;
            }

            await SendAsync(stream, Op.Kgl, WorkshopProtocol.BuildCount(1));
            if (ForgeServeur.Active && FusionTout.AvecMessages()) await NoticeAsync(stream, customer, FusionTout.Bilan(laid, entered, end));
            Console.WriteLine($"[Atelier] Tout fusionner {gid} x{count} : {laid} posée(s), {entered} entrée(s)" + FinDuJournal(end));
        }

        /// <summary>
        /// La fin de la ligne de journal de « Tout fusionner » : « , arrêt : &lt;raison&gt;. ». Étape D1b-98 :
        /// la raison « ligne baissée » commence déjà par « arrêt : » (<see cref="FusionTout.Arret"/>, aussi
        /// écrite dans le chat) et le journal la doublait (« arrêt : arrêt : Dommages a baissé »).
        /// </summary>
        internal static string FinDuJournal(string? end)
        {
            if (string.IsNullOrWhiteSpace(end)) return ".";
            const string prefixe = "arrêt : ";
            return ", " + (end.StartsWith(prefixe, StringComparison.Ordinal) ? end : prefixe + end) + ".";
        }

        /// <summary>
        /// One rune on the item on the table, from whichever bag it comes, and the item written in
        /// whichever bag it lives. On a commission's table the customer sees every step too.
        /// </summary>
        /// <returns>What the rune did (with <see cref="Forgemagic.Result.Refusal"/> when a rule kept it), or null when nothing happened.</returns>
        private static async Task<Forgemagic.Result?> ApplyAsync(NetworkStream stream, Bench bench, GameSession runeOwner,
                                             Equipment.Item rune, bool typed, bool notice = true)
        {
            var commission = bench.Commission;
            if (commission != null) await commission.Gate.WaitAsync();
            try
            {
                var crafter = SessionContext.Current;
                var customer = commission == null ? null : SessionRegistry.FindByCharacter(commission.CustomerId);
                var itemOwner = commission == null ? crafter : customer;
                if (itemOwner == null || (commission != null && commission.Ended)) return null;

                var item = CommissionHandler.As(itemOwner, () => Equipment.ByUid(bench.Item));
                if (item == null || item.Position != Equipment.Bag)
                {
                    Console.WriteLine("[Atelier] Rune refusée : aucun objet sur la table.");
                    return null;
                }
                var template = Forgemagic.TemplateOf(item.Template);
                bool god = crafter.State.ForgeGod;
                if (template == null || (!god && item.Effects.Any(e => e.Effect == NoMoreSmithmagic)))
                {
                    Console.WriteLine($"[Atelier] L'objet {item.Template} ne prend aucune rune.");
                    return null;
                }

                bool signatureRune = rune.Template == Forgemagic.SignatureRune;
                var transcendence = Forgemagic.TranscendenceOf(rune.Template);
                Forgemagic.Result result;
                if (transcendence is { } t)
                {
                    // On someone else's item the customer is asked first ("¿Aceptas que el artesano
                    // fusione este objeto con una runa de trascendencia?"), and that question is not
                    // captured. A transcendence the customer laid down themselves is their consent;
                    // the magus' own is refused.
                    string? refusal = god ? null
                        : commission != null && !ReferenceEquals(runeOwner, customer)
                            ? "une commande n'accepte que la transcendance du client lui-même"
                            : Forgemagic.TranscendenceRefusal(template, item.Effects, t);
                    if (refusal != null)
                    {
                        await RefuseTranscendenceAsync(stream, customer, item, typed, rune.Template, refusal);
                        return null;
                    }
                    result = god || Dice.Next(100) < t.Chance
                        ? Forgemagic.Transcend(item.Effects, t)
                        : new Forgemagic.Result
                        {
                            Outcome = Forgemagic.Outcome.Failure, PoolChange = Forgemagic.PoolChange.Same,
                            Pool = Forgemagic.PoolOf(item.Effects), Effects = item.Effects.ToList(),
                        };
                }
                else if (signatureRune)
                {
                    var signed = Forgemagic.Signed(item.Effects, Forgemagic.ModifiedBy, crafter.State.CharacterName);
                    result = new Forgemagic.Result
                    {
                        Outcome = Forgemagic.Outcome.Clean, PoolChange = Forgemagic.PoolChange.Same,
                        Pool = Forgemagic.PoolOf(signed), Effects = signed,
                    };
                }
                else if (ForgeServeur.EstOutil(rune.Template))
                {
                    // Forge lisible (D1b-25) : le stabilisant ou l'orbe, posé comme une rune.
                    result = ForgeServeur.Outil(template, item.Effects, rune.Template, new HasardDe(Dice), ForgeServeur.OptionsActuelles());
                }
                else
                {
                    var stat = Forgemagic.RuneOf(rune.Template);
                    if (stat == null)
                    {
                        Console.WriteLine($"[Atelier] {rune.Template} n'est pas une rune connue de cette table.");
                        return null;
                    }
                    // Forgegod: every rune goes in clean -- no loss, no cap on an over or an exo,
                    // as many AP of exo as there are runes.
                    result = god
                        ? Forgemagic.Resolve(template, item.Effects, stat.Value, Forgemagic.Outcome.Clean,
                                             new Forgemagic.Odds(1, 0, 0), Dice)
                        : Forgemagic.Apply(template, item.Effects, stat.Value, Dice);
                }

                // Forge lisible (D1b-25) : une rune bloquée par une règle ne se pose pas et n'est pas
                // dépensée ; le forgemage lit pourquoi.
                if (result.Refusal != null)
                {
                    await RefuseTranscendenceAsync(stream, customer, item, typed, rune.Template, result.Refusal);
                    if (result.Notice != null) await NoticeAsync(stream, customer, result.Notice);
                    return result;
                }

                // D1b-101 : posé depuis une pile, l'objet la quitte avant que la rune ne compte (la ligne garde 1,
                // le reste repart au sac) : la rune ne paie qu'un objet. Pas séparé : rien n'est dépensé.
                if (item.Quantity > 1)
                {
                    var avant = commission == null ? bench.PileAvantLaPose : null;
                    var pile = CommissionHandler.As(itemOwner, () => PileSurLaTable.AvantLaRune(item, avant));
                    if (pile.Count == 0)
                    {
                        Console.WriteLine($"[Atelier] Rune {rune.Template} refusée : la pile {item.Uid} n'a pas pu être séparée.");
                        return null;
                    }
                    foreach (var message in pile) await itemOwner.SendAsync(message);
                    bench.PileAvantLaPose = null;
                }

                // The signature laid on the table goes with this rune, and signs only if it entered.
                GameSession? signatureOwner = null;
                Equipment.Item? signature = null;
                if (!signatureRune && bench.SignatureSlot is { } sig)
                {
                    signatureOwner = sig.Customers ? customer : crafter;
                    signature = signatureOwner == null ? null : CommissionHandler.As(signatureOwner, () => Equipment.ByUid(sig.Uid));
                    if (signature != null && result.Succeeded)
                        result = new Forgemagic.Result
                        {
                            Outcome = result.Outcome, PoolChange = result.PoolChange, Pool = result.Pool,
                            Odds = result.Odds, Lost = result.Lost, Notice = result.Notice,
                            Effects = Forgemagic.Signed(result.Effects, Forgemagic.ModifiedBy, crafter.State.CharacterName),
                        };
                }

                // 1. The rune enters (kcj only: a slotted rune is already on the table).
                if (typed)
                {
                    await SendAsync(stream, Op.Kfb, WorkshopProtocol.BuildAdded(rune.Template, rune.Effects, 1, rune.Uid, commission == null));
                    await SendAsync(customer, Op.Kfb, WorkshopProtocol.BuildAdded(rune.Template, rune.Effects, 1, rune.Uid, false, remote: true));
                }

                // 2. The magus' experience, when it went in.
                int experience = 0;
                if (result.Succeeded && !signatureRune && !ForgeServeur.EstOutil(rune.Template)
                    && SkillManager.TryGet(bench.SkillId, out var skill))
                {
                    int level = crafter.State.JobLevel(skill.ParentJobId);
                    experience = JobExperience.Magus(level, template.Level);
                    await GiveJobExperienceAsync(stream, skill.ParentJobId, experience);
                }

                // 3. The rune is spent, out of whoever's bag it came, and leaves the table.
                long runeUid = rune.Uid;
                await ConsumeAsync(runeOwner, rune, 1);
                await SendAsync(stream, Op.Kfs, WorkshopProtocol.BuildRemoved(runeUid));
                await SendAsync(customer, Op.Kfs, WorkshopProtocol.BuildRemoved(runeUid, remote: true));
                if (!typed) bench.RuneSlot = null;

                // 4. So is the signature laid beside it.
                if (signature != null && signatureOwner != null)
                {
                    long signatureUid = signature.Uid;
                    await ConsumeAsync(signatureOwner, signature, 1);
                    await SendAsync(stream, Op.Kfs, WorkshopProtocol.BuildRemoved(signatureUid));
                    await SendAsync(customer, Op.Kfs, WorkshopProtocol.BuildRemoved(signatureUid, remote: true));
                    bench.SignatureSlot = null;
                }

                // 5. The item, in its owner's bag and on both screens.
                CommissionHandler.As(itemOwner, () => Equipment.Rewrite(item, item.Quantity, result.Effects));
                byte[] kdr = WorkshopProtocol.BuildRuneResult(result, item.Template, item.Uid);
                await SendAsync(stream, Op.Kdr, kdr);
                await SendAsync(stream, Op.Kex, WorkshopProtocol.BuildModified(item.Template, item.Effects, 1, item.Uid));
                await SendAsync(customer, Op.Kdr, kdr);
                await SendAsync(customer, Op.Kex, WorkshopProtocol.BuildModified(item.Template, item.Effects, 1, item.Uid, remote: true));
                if (ReferenceEquals(runeOwner, crafter) || ReferenceEquals(signatureOwner, crafter))
                    await SendPodsAsync(crafter);
                if (typed)
                {
                    await SendAsync(stream, Op.Kdb, WorkshopProtocol.BuildRuneDone());
                    await SendAsync(customer, Op.Kdb, WorkshopProtocol.BuildRuneDone());
                }
                if (commission != null) commission.Worked = true;
                if (notice && result.Notice != null) await NoticeAsync(stream, customer, result.Notice);

                Console.WriteLine($"[Atelier] Rune {rune.Template} sur {item.Template}" +
                                  (commission != null ? $" (client {commission.CustomerId})" : "") +
                                  (god ? " [forgegod]" : "") +
                                  $" : {Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.ResultatRune, result.Outcome)}, puits {result.Pool:0.##} ({Ajouts.Commun.MotsDuJournal.Mot(Ajouts.Commun.MotsDuJournal.PuitsForge, result.PoolChange)}), chances " +
                                  $"{result.Odds.Clean:P0}/{result.Odds.Partial:P0}/{result.Odds.Failure:P0}" +
                                  (result.Lost.Count > 0 ? ", perdu " + string.Join(" ", result.Lost.Select(l => $"{l.Value}x{l.Key}")) : "") +
                                  (signature != null ? (result.Succeeded ? ", signé" : ", signature dépensée") : "") +
                                  (experience > 0 ? $", +{experience} xp." : "."));
                return result;
            }
            finally { commission?.Gate.Release(); }
        }

        /// <summary>
        /// A transcendence that cannot go on: "receta fallida", the item as it was, and the rune
        /// left where it was -- nothing is spent on a rune the item refuses.
        /// </summary>
        private static async Task RefuseTranscendenceAsync(NetworkStream stream, GameSession? customer, Equipment.Item item,
                                                           bool typed, int runeGid, string why)
        {
            var unchanged = new Forgemagic.Result
            {
                Outcome = Forgemagic.Outcome.Failure, PoolChange = Forgemagic.PoolChange.Same,
                Pool = Forgemagic.PoolOf(item.Effects), Effects = item.Effects.ToList(),
            };
            byte[] kdr = WorkshopProtocol.BuildRuneResult(unchanged, item.Template, item.Uid);
            await SendAsync(stream, Op.Kdr, kdr);
            await SendAsync(customer, Op.Kdr, kdr);
            if (typed)
            {
                await SendAsync(stream, Op.Kdb, WorkshopProtocol.BuildRuneDone());
                await SendAsync(customer, Op.Kdb, WorkshopProtocol.BuildRuneDone());
            }
            Console.WriteLine($"[Atelier] Rune {runeGid} refusée sur {item.Template} : {why}.");
        }

        // ─── The grinder ────────────────────────────────────────────────────────────────────

        /// <summary>kbj: everything on the grinder breaks into runes.</summary>
        public static Task BreakAsync(NetworkStream stream, byte[] payload)
            => BreakAsync(stream, payload, DatabaseManager.WorldConnectionString);

        internal static async Task BreakAsync(NetworkStream stream, byte[] payload, string connexion)
        {
            if (Ajouts.Commun.RoutesAncienneChaine.RefuserSiCoupee(Op.Kbj)) return;   // D1b-129b : hors de l'aiguillage
            var bench = SessionContext.State.Workshop;
            byte[]? kbj = ConnectionProtocol.ReadPayload(payload, Op.Kbj);
            if (bench == null || !bench.Breaker || kbj == null || bench.Slots.Count == 0) return;

            var me = SessionContext.Current;
            int focus = FocusOf(kbj);
            await SendAsync(stream, Op.Kgt, WorkshopProtocol.BuildReady(true, me.CharacterId));
            var report = new List<(long Uid, IReadOnlyList<(int Rune, int Quantity)> Runes, float Coefficient)>();
            var consommations = new List<FabricationAtelier.Consommation>();
            var ajouts = new List<(Equipment.Item Item, bool Regroupe)>();
            var remises = new Dictionary<int, long>();
            var broken = new Dictionary<int, int>(); // étape D1b-135 : pour les succès
            foreach (var (uid, quantity) in bench.Slots.ToList())
            {
                var item = Equipment.ByUid(uid);
                if (item == null || item.Position != Equipment.Bag) continue;
                var template = Forgemagic.TemplateOf(item.Template);
                if (template == null) continue;
                int units = Math.Min(quantity, item.Quantity);
                double coefficient = Breaking.CoefficientOf(item.Template);
                var brisage = FabricationAtelier.Briser(connexion, me.CharacterId, item, units, nombre =>
                {
                    var runes = new Dictionary<int, int>();
                    for (int u = 0; u < nombre; u++)
                        foreach (var (rune, n) in Breaking.Yield(template.Level, item.Effects, coefficient, Dice, focus))
                            runes[rune] = checked(runes.GetValueOrDefault(rune) + n);
                    return runes;
                }, modele => Forgemagic.Serialize(Forgemagic.Roll(modele, Dice)));
                if (brisage == null) continue;

                AppliquerConsommation(brisage.Source);
                consommations.Add(brisage.Source);
                Breaking.Broke(item.Template, brisage.Source.Quantite);
                broken[item.Template] = broken.GetValueOrDefault(item.Template) + brisage.Source.Quantite;
                var livres = new List<(int Rune, int Quantity)>();
                foreach (var groupe in brisage.Sorties.GroupBy(s => s.Rune))
                {
                    int total = groupe.Sum(s => s.Sortie.Quantite);
                    ajouts.AddRange(SuivreSorties(me.CharacterId, groupe.Key, groupe.Select(s => s.Sortie)));
                    remises[groupe.Key] = remises.GetValueOrDefault(groupe.Key) + total;
                    livres.Add((groupe.Key, total));
                }
                report.Add((uid, livres, (float)coefficient));
            }
            bench.Slots.Clear();

            foreach (var consommation in consommations)
                await AnnoncerConsommationAsync(me, consommation, inWorkshop: false);
            foreach (var (objet, empile) in ajouts)
                await AnnoncerRemiseAsync(stream, objet, empile);
            await Ajouts.Succes.ServiceSucces.BriseAsync(stream, broken, remises.Values.Sum());
            Console.WriteLine($"[Atelier] Brisé {report.Count} objet(s){(focus != 0 ? $", focus sur l'effet {focus}" : "")} : " +
                              string.Join(", ", remises.Where(g => g.Value > 0).Select(g => $"{g.Value} x {g.Key}")) + ".");

            await SendPodsAsync(me);
            await SendAsync(stream, Op.Kfp, WorkshopProtocol.BuildBroken(report));
        }

        /// <summary>
        /// The characteristic a breaking focuses on, if any. No capture focuses: kbj carries ready
        /// in f2 and the step in f3, and leaves f1 and f4, two int32, unused. Whichever of them
        /// comes set is taken for the focus -- an effect, or a rune whose effect it is -- and the
        /// raw frame goes to the console so that the first real one settles which it is.
        /// </summary>
        private static int FocusOf(byte[] kbj)
        {
            long f1 = VarOf(kbj, 1), f4 = VarOf(kbj, 4);
            if (f1 == 0 && f4 == 0) return 0;
            Console.WriteLine($"[Atelier] Brisage avec f1={f1} f4={f4} : kbj {Convert.ToHexString(kbj)}");
            foreach (long candidate in new[] { f1, f4 })
            {
                if (candidate <= 0 || candidate > int.MaxValue) continue;
                int value = (int)candidate;
                if (Breaking.BaseRuneOf(value) != null) return value;
                var rune = Forgemagic.RuneOf(value);
                if (rune != null) return rune.Value.Effect;
            }
            return 0;
        }

        /// <summary>
        /// Something into the bag outside a craft -- the runes of the grinder, the ingredients of
        /// .receta. What rolls nothing joins a stack of the same thing with the same effects (ivj)
        /// or starts one (iua); what rolls is one item each, each rolled on its own, the way a
        /// craft makes them. False when the item has no template or nothing could be stored.
        /// </summary>
        public static async Task<bool> GiveAsync(NetworkStream stream, int gid, int quantity)
            => await GiveCountAsync(stream, gid, quantity, DatabaseManager.WorldConnectionString) > 0;

        /// <summary>Prélève un objet précis du sac et ajoute le lot choisi dans la même transaction.</summary>
        internal static async Task<bool> EchangerObjetAsync(GameSession session, NetworkStream stream,
            Equipment.Item source, int gid, int quantity)
        {
            var template = Forgemagic.TemplateOf(gid);
            if (template == null || quantity <= 0 || gid == source.Template) return false;

            long personnage = session.CharacterId;
            var remise = FabricationAtelier.Echanger(DatabaseManager.WorldConnectionString, personnage, source, gid,
                quantity, Forgemagic.Stacks(template), _ => Forgemagic.Serialize(Forgemagic.Roll(template, Dice)));
            if (remise == null) return false;

            var consommation = remise.Ingredients.Single();
            AppliquerConsommation(consommation);
            var ajouts = SuivreSorties(personnage, gid, remise.Sorties);
            await AnnoncerConsommationAsync(session, consommation, inWorkshop: false);
            foreach (var (item, empile) in ajouts)
                await AnnoncerRemiseAsync(stream, item, empile);
            await SendAsync(stream, Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max(session.State)));
            return true;
        }

        private static async Task<int> GiveCountAsync(NetworkStream stream, int gid, int quantity, string connexion)
        {
            var template = Forgemagic.TemplateOf(gid);
            if (template == null || quantity <= 0) return 0;
            long personnage = SessionContext.State.CharacterId;
            var remise = FabricationAtelier.Fabriquer(connexion, personnage, gid, quantity, signatures: 0,
                Forgemagic.Stacks(template), _ => Forgemagic.Serialize(Forgemagic.Roll(template, Dice)));
            if (remise == null) return 0;
            foreach (var (item, empile) in SuivreSorties(personnage, gid, remise.Sorties))
                await AnnoncerRemiseAsync(stream, item, empile);
            return remise.Sorties.Sum(s => s.Quantite);
        }

        private static Task AnnoncerRemiseAsync(NetworkStream stream, Equipment.Item item, bool empile)
            => empile
                ? SendAsync(stream, Op.Ivj, ConnectionProtocol.BuildItemQuantity(item.Uid, item.Quantity))
                : SendAsync(stream, Op.Iua, ConnectionProtocol.BuildItemArrived(3, new HavenBagStore.StoredItem
                {
                    Uid = item.Uid, Gid = item.Template, Quantity = item.Quantity, Effects = Forgemagic.Serialize(item.Effects),
                }));

        private static List<(Equipment.Item Item, bool Regroupe)> SuivreSorties(long personnage, int modele,
            IEnumerable<FabricationAtelier.Sortie> sorties)
            => sorties.Select(sortie =>
            {
                var arrivee = sortie.Arrivee;
                if (!arrivee.Regroupe)
                    Ajouts.Commun.Accroches.PublierObjetAjoute(personnage, arrivee.Uid, modele, sortie.Quantite);
                return (Equipment.ActualiserPile(arrivee.Uid, modele, arrivee.Total, sortie.Effets), arrivee.Regroupe);
            }).ToList();

        // ─── Shared ─────────────────────────────────────────────────────────────────────────

        /// <summary>Experience for a job, its level-up if there is one, and the save.</summary>
        public static async Task GiveJobExperienceAsync(NetworkStream stream, int jobId, long amount)
        {
            if (amount <= 0) return;
            bool up = SessionContext.State.AddJobExperience(jobId, amount, out long total, out int level);
            DatabaseManager.SaveJobExperience(SessionContext.State.CharacterId, jobId, total);
            if (up) await SendLevelUpAsync(stream, jobId, level);
            await SendAsync(stream, Op.Irq, ConnectionProtocol.BuildJobExperience(
                jobId, JobExperience.Next(level), level, JobExperience.Floor(level), total));
        }

        /// <summary>isz: the job's new level and all of its skills, the way the tutorial's ring sends it.</summary>
        public static async Task SendLevelUpAsync(NetworkStream stream, int jobId, int level)
        {
            var skills = SkillManager.ForJob(jobId).Select(s => s.IsGathering
                ? (s.Id, true, 1, level >= s.LevelMin ? GatheringHandler.Ceiling(level, s.LevelMin) : 1)
                : (s.Id, false, 0, 0));
            await SendAsync(stream, Op.Isz, WorkshopProtocol.BuildJobLevelUp(jobId, level, skills));
            await Achievements.ReveillerAsync(stream, new World.Achievements.AchievementSignal("PJ"),
                                              new World.Achievements.AchievementSignal("METIERS")); // étape D1b-135
        }

        /// <summary>
        /// Takes units off a stack in someone's bag and tells them: ium when it goes, ivj when
        /// some are left -- the workshop's ivj, or the plain one the grinder sends.
        /// </summary>
        private static async Task ConsumeAsync(GameSession owner, Equipment.Item item, int quantity, bool inWorkshop = true)
        {
            long uid = item.Uid;
            int left = item.Quantity - quantity;
            bool done = CommissionHandler.As(owner, () =>
            {
                if (!DatabaseManager.DestroyCharacterItem(owner.CharacterId, uid, quantity)) return false;
                Equipment.Remove(uid, quantity);
                return true;
            });
            if (!done) return;
            if (left <= 0)
                await SendAsync(owner, Op.Ium, ConnectionProtocol.BuildItemGone(uid));
            else
                await SendAsync(owner, Op.Ivj, inWorkshop ? WorkshopProtocol.BuildStackUsed(uid, left)
                                                          : ConnectionProtocol.BuildItemQuantity(uid, left));
        }

        private static void AppliquerConsommation(FabricationAtelier.Consommation consomme)
        {
            var objet = Equipment.ByUid(consomme.Objet.Uid) ?? consomme.Objet;
            if (consomme.Reste == 0) Equipment.Remove(objet.Uid, 0);
            else Equipment.ActualiserPile(objet.Uid, objet.Template, consomme.Reste, Forgemagic.Serialize(objet.Effects));
        }

        private static Task AnnoncerConsommationAsync(GameSession owner, FabricationAtelier.Consommation consomme,
                                                       bool inWorkshop)
        {
            long uid = consomme.Objet.Uid;
            int reste = consomme.Reste;
            return reste == 0 ? SendAsync(owner, Op.Ium, ConnectionProtocol.BuildItemGone(uid))
                : SendAsync(owner, Op.Ivj, inWorkshop ? WorkshopProtocol.BuildStackUsed(uid, reste)
                                                     : ConnectionProtocol.BuildItemQuantity(uid, reste));
        }

        /// <summary>Forge lisible (D1b-25) : une ligne d'information au forgemage, et au client d'une commande.</summary>
        private static async Task NoticeAsync(NetworkStream stream, GameSession? customer, string text)
        {
            await SendAsync(stream, Op.Lqn, ConnectionProtocol.BuildNotice(text));
            await SendAsync(customer, Op.Lqn, ConnectionProtocol.BuildNotice(text));
        }

        /// <summary>
        /// Forge lisible (D1b-25) : un objet du sac (rune, stabilisant, orbe) posé sur l'objet de la
        /// table, comme le fait kcj. Pour la commande <c>.forge</c>, quand le jeu ne laisse pas glisser
        /// l'objet dans la case de la rune. Rend la raison d'un refus, ou null quand c'est parti.
        /// </summary>
        internal static async Task<string?> PoserDepuisLeSacAsync(NetworkStream stream, int gid)
        {
            var bench = SessionContext.State.Workshop;
            if (bench == null || !bench.Magus) return "il faut être à une table de forgemagie";
            if (bench.Item == 0) return "pose d'abord un objet sur la table";
            var objet = BagStacksOf(gid).FirstOrDefault();
            if (objet == null) return "tu n'en as pas dans ton sac";
            await ApplyAsync(stream, bench, SessionContext.Current, objet, typed: true);
            return null;
        }

        /// <summary>Forge lisible (D1b-25) : l'objet posé sur la table de forgemagie de ce joueur, s'il en a un.</summary>
        internal static Equipment.Item? ObjetSurLaTable()
        {
            var bench = SessionContext.State.Workshop;
            if (bench == null || !bench.Magus || bench.Item == 0) return null;
            var owner = bench.Commission == null ? SessionContext.Current : SessionRegistry.FindByCharacter(bench.Commission.CustomerId);
            return owner == null ? null : CommissionHandler.As(owner, () => Equipment.ByUid(bench.Item));
        }

        private static async Task EmptyBenchAsync(NetworkStream stream, Bench bench)
        {
            foreach (var (uid, _) in bench.Slots)
                await SendAsync(stream, Op.Kfs, WorkshopProtocol.BuildRemoved(uid));
            bench.Slots.Clear();
        }

        private static Task SendPodsAsync(GameSession session)
            => SendAsync(session, Op.Iun, ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(session.State)));

        /// <summary>The bag's stacks of a template, oldest first. Worn items never go into a workshop.</summary>
        private static IEnumerable<Equipment.Item> BagStacksOf(int gid)
            => Equipment.All.Where(i => i.Template == gid && i.Position == Equipment.Bag && i.Quantity > 0)
                            .OrderBy(i => i.Uid).ToList();

        private static int BagCount(int gid) => BagStacksOf(gid).Sum(i => i.Quantity);

        private static long VarOf(byte[] body, int field)
        {
            foreach (var f in ProtoMessage.Parse(body).Fields)
                if (f.FieldNumber == field && f.WireType == 0) return f.VarIntValue;
            return 0;
        }
    }
}
