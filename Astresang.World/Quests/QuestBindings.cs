using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Astresang.World.Quests
{
    /// <summary>
    /// How a free-text objective is finished. The text says which, and only the text does.
    /// </summary>
    /// <remarks>
    /// Type 0 is not one thing. Reading the 205 still unbound in the quests this server can hand
    /// out, the French sorts into four verbs and a long tail:
    ///
    ///   Click       "Examiner la stèle", "Utiliser la longue-vue de Matu Vuh", "Fouiller la tombe"
    ///   Talk        "Parler à un vieux de la vieille", "Parler au premier malade"
    ///   Enter       "Pénétrer dans l'antre du Milimilou", "Entrer dans la taverne d'Astrub"
    ///   Beat        "Vaincre le Milimilou"
    ///
    /// and 118 of the 205 that say none of those. Treating them all as "click something" would put
    /// a clickable stele where the quest wanted a conversation.
    /// </remarks>
    public enum QuestBindingKind
    {
        /// <summary>Click one of the elements. The default, and the commonest.</summary>
        Click,

        /// <summary>Talk to the NPC. The catalogue has a type for this; these are the ones it did not use.</summary>
        Talk,

        /// <summary>Arrive on the map. Safe to work out, because the objective carries the map itself.</summary>
        Enter,

        /// <summary>Beat the monster.</summary>
        Beat,

        /// <summary>Use an item from the bag (étape D1b-235) : « Lire le parchemin », « Boire la potion ». The item stays.</summary>
        Use,

        /// <summary>Closes when another quest is finished (étape D1b-235) : « Aider les habitants », « Finir la quête X ».</summary>
        QuestDone,

        /// <summary>
        /// Étape D1b-235c (lot 10) : se ferme quand le joueur équipe un objet pendant l'étape (tutoriel 2511, objectif
        /// 19537 « Équiper des objets »). <see cref="QuestBinding.UseItemId"/> non nul : seulement ce modèle d'objet.
        /// </summary>
        Equip,
    }

    /// <summary>
    /// What a quest objective is finished by, when the catalogue does not say.
    /// </summary>
    /// <remarks>
    /// 5,670 of the game's 15,547 objectives are type 0, which the client calls "#1" and fills in
    /// with a line of text: "Examiner la stèle d'un vestige dans les pâturages", "Utiliser la
    /// longue-vue de Matu Vuh", "Inspecter la cave". The catalogue gives them no map, no element
    /// and no item — only that text. On Ankama's server something decided when they were done, and
    /// whatever that was never left it.
    ///
    /// It is not the client either. Across the 401 captures there are exactly 16 <c>idw</c> frames
    /// — the client claiming an objective is finished — and all 16 are type 0 and all 16 are from
    /// the guided tutorial. Outside it the client never claims one.
    ///
    /// So this is the join, and it is content: one row says "objective 9817 is finished by clicking
    /// element 504680 on map 153356296". Written by a person, checked by
    /// <c>tools/check_quest_bindings.py</c>, and kept apart from Ankama's catalogue so the two are
    /// never confused.
    /// </remarks>
    public sealed class QuestBinding
    {
        /// <summary>The objective this closes. The join to Ankama's catalogue.</summary>
        public int ObjectiveId { get; init; }

        /// <summary>The quest it belongs to, carried so a bad row can be spotted without a lookup.</summary>
        public int QuestId { get; init; }

        /// <summary>What finishes it. See <see cref="QuestBindingKind"/>.</summary>
        public QuestBindingKind Kind { get; init; } = QuestBindingKind.Click;

        /// <summary>The NPC to talk to, for <see cref="QuestBindingKind.Talk"/>.</summary>
        public int NpcId { get; init; }

        /// <summary>The map to arrive on, for <see cref="QuestBindingKind.Enter"/>.</summary>
        public long MapId { get; init; }

        /// <summary>The monster to beat, for <see cref="QuestBindingKind.Beat"/>.</summary>
        public int MonsterId { get; init; }

        /// <summary>The item a <see cref="QuestBindingKind.Use"/> row wants used, from the bag (étape D1b-235).</summary>
        public int UseItemId { get; init; }

        /// <summary>The quest a <see cref="QuestBindingKind.QuestDone"/> row waits for (étape D1b-235).</summary>
        public int DoneQuestId { get; init; }

        /// <summary>
        /// Étape D1b-235 (lot 7) : pour une ligne <see cref="QuestBindingKind.QuestDone"/> sans « done », les quêtes dont
        /// UNE suffit (« done_any » : « achever une des quêtes de récolte », « engagez-vous auprès d'une équipe »).
        /// </summary>
        public IReadOnlyList<int> DoneAnyOf { get; init; } = System.Array.Empty<int>();

        /// <summary>Étape D1b-235 (lot 7) : la quête <paramref name="q"/> ferme-t-elle cette ligne « questdone » ?</summary>
        public bool AttendQuete(int q) => q != 0 && (q == DoneQuestId || DoneAnyOf.Contains(q));

        /// <summary>Étape D1b-235 (lot 7) : les quêtes attendues (« done », sinon « done_any »).</summary>
        public IEnumerable<int> QuetesAttendues => DoneQuestId != 0 ? new[] { DoneQuestId } : DoneAnyOf;

        /// <summary>
        /// The elements that finish it. Any one of them, not all.
        /// </summary>
        /// <remarks>
        /// A set and not one element because the objectives say so. "Examiner la stèle d'UN vestige
        /// dans les pâturages" — a vestige, not the vestige — and there are two steles in the
        /// pastures. Binding one of the two would send a player who clicked the other one walking
        /// to the far side of the subarea for no reason he could ever work out.
        /// </remarks>
        public IReadOnlyList<(long MapId, int ElementId)> Elements { get; init; }
            = Array.Empty<(long, int)>();

        /// <summary>
        /// Étape D1b-235 : les PNJ d'une liaison <see cref="QuestBindingKind.Talk"/>, chacun sur sa carte (0 : partout).
        /// Un seul suffit, comme pour <see cref="Elements"/> ; une liaison d'un seul PNJ en a un (<see cref="NpcId"/>,
        /// <see cref="MapId"/>). Écrit <c>"npcs": [{"npc": …, "map": …}, …]</c>.
        /// </summary>
        public IReadOnlyList<(int NpcId, long MapId)> Npcs
        {
            get => _npcs is { Count: > 0 } ? _npcs
                : NpcId != 0 ? new[] { (NpcId, MapId) } : Array.Empty<(int, long)>();
            init => _npcs = value;
        }

        private readonly IReadOnlyList<(int NpcId, long MapId)>? _npcs;

        /// <summary>
        /// Étape D1b-235 : les monstres d'une liaison <see cref="QuestBindingKind.Beat"/>, un seul suffit (sur <see cref="MapId"/>
        /// si donné). Une liaison d'un seul monstre en a un (<see cref="MonsterId"/>). Écrit <c>"monsters": [ … ]</c>.
        /// </summary>
        public IReadOnlyList<int> Monsters
        {
            get => _monsters is { Count: > 0 } ? _monsters
                : MonsterId != 0 ? new[] { MonsterId } : Array.Empty<int>();
            init => _monsters = value;
        }

        private readonly IReadOnlyList<int>? _monsters;

        /// <summary>
        /// Étape D1b-235 : « N différents ». 0 ou 1 : une seule cible suffit (« un parmi N »). N &gt; 1 : il faut N cibles
        /// distinctes de la liste (éléments, PNJ ou monstres ; « fouiller 3 tonneaux »), comptées par personnage
        /// (<see cref="QuestRun.Seen"/>). Ce que la liaison exige, prend et donne vaut à la N-ième, quand elle se ferme.
        /// </summary>
        public int Distinct { get; init; }

        /// <summary>Combien de cibles différentes il faut : 1 sauf pour « N différents ».</summary>
        public int Needed => Distinct > 1 ? Distinct : 1;

        /// <summary>
        /// Les cibles de la liaison selon sa sorte : éléments (ou groupes), PNJ ou monstres. Ce que compte « N différents ».
        /// Une liaison « questdone » comptée n'a pas de borne (chaque fin de quête est une cible nouvelle).
        /// </summary>
        public int TargetCount => Kind switch
        {
            QuestBindingKind.Click => Groups.Count > 0 ? Groups.Count : Elements.Count,
            QuestBindingKind.Talk => Npcs.Count,
            QuestBindingKind.Beat => Monsters.Count,
            QuestBindingKind.QuestDone => int.MaxValue,
            _ => 1,
        };

        // ── Étape D1b-235c (lot 10) : groupes, ordre, réplique, fins comptées, tirage, classes ────────────

        /// <summary>
        /// Étape D1b-235c : des groupes d'éléments, chacun compté comme UNE cible (« prier dans chaque salle des saisons » :
        /// un autel de chaque salle, 2488). Vide : chaque élément est sa propre cible. Écrit
        /// <c>"groups": [[475745, 475746], [479595, …], …]</c> (numéros d'élément, ceux de <see cref="Elements"/>).
        /// </summary>
        public IReadOnlyList<IReadOnlyList<int>> Groups { get; init; } = Array.Empty<IReadOnlyList<int>>();

        /// <summary>
        /// Étape D1b-235c : la cible que compte un clic sur cet élément : son groupe (1, 2, …) s'il y a des groupes,
        /// sinon l'élément lui-même ; 0 : l'élément n'est dans aucun groupe, il ne compte pas.
        /// </summary>
        public int Cible(int elementId)
        {
            if (Groups.Count == 0) return elementId;
            for (int i = 0; i < Groups.Count; i++)
                if (Groups[i].Contains(elementId)) return i + 1;
            return 0;
        }

        /// <summary>
        /// Étape D1b-235c : les cibles dans l'ordre où la ligne les écrit (éléments ou groupes, PNJ, monstres) ;
        /// ce que suivent <see cref="Ordered"/> et <see cref="Draw"/>.
        /// </summary>
        public IReadOnlyList<int> Targets
        {
            get
            {
                var cibles = new List<int>();
                switch (Kind)
                {
                    case QuestBindingKind.Click:
                        if (Groups.Count > 0) for (int i = 1; i <= Groups.Count; i++) cibles.Add(i);
                        else foreach (var (_, element) in Elements) if (!cibles.Contains(element)) cibles.Add(element);
                        break;
                    case QuestBindingKind.Talk:
                        foreach (var (npc, _) in Npcs) if (!cibles.Contains(npc)) cibles.Add(npc);
                        break;
                    case QuestBindingKind.Beat:
                        foreach (int monstre in Monsters) if (!cibles.Contains(monstre)) cibles.Add(monstre);
                        break;
                }
                return cibles;
            }
        }

        /// <summary>
        /// Étape D1b-235c : « N différents » dans l'ordre écrit (les quatre Cavaliers de 2138 : Guerre, Servitude, Misère,
        /// Corruption). Une cible hors de son tour ne compte pas et ne remet rien à zéro (supposée). Écrit <c>"ordered": true</c>.
        /// </summary>
        public bool Ordered { get; init; }

        /// <summary>Étape D1b-235c : la cible est-elle la suivante, <paramref name="dejaFaites"/> étant déjà comptées ?</summary>
        public bool IsNext(int cible, int dejaFaites)
        {
            if (!Ordered) return true;
            var cibles = Targets;
            return dejaFaites >= 0 && dejaFaites < cibles.Count && cibles[dejaFaites] == cible;
        }

        /// <summary>
        /// Étape D1b-235c : pour « talk », la réplique qu'il faut choisir dans la conversation (0 : ouvrir la conversation
        /// suffit, comme avant). Écrit <c>"reply": …</c> sur la ligne, ou par PNJ dans <c>"npcs"</c>.
        /// </summary>
        public long Reply { get; init; }

        /// <summary>Étape D1b-235c : la réplique propre à un PNJ de la liste (<c>{"npc": …, "map": …, "reply": …}</c>).</summary>
        public IReadOnlyDictionary<int, long> NpcReplies { get; init; } = new Dictionary<int, long>();

        /// <summary>Étape D1b-235c : la réplique attendue de ce PNJ (la sienne, sinon celle de la ligne ; 0 : aucune).</summary>
        public long ReplyFor(int npcId) => NpcReplies.TryGetValue(npcId, out long r) && r != 0 ? r : Reply;

        /// <summary>
        /// Étape D1b-235c : les quêtes dont la fin ferme une liaison « questdone » (une seule suffit) : 876 attend 881 OU 887
        /// OU 888, les trois tranches de niveau des « Préparatifs de Nowel ». Écrit <c>"done": 881</c> ou <c>"dones": [881, 887, 888]</c>.
        /// </summary>
        public IReadOnlyList<int> DoneQuests
        {
            get => _dones is { Count: > 0 } ? _dones
                : DoneQuestId != 0 ? new[] { DoneQuestId } : Array.Empty<int>();
            init => _dones = value;
        }

        private readonly IReadOnlyList<int>? _dones;

        /// <summary>Étape D1b-235c : la fin de cette quête compte-t-elle pour cette liaison « questdone » ?</summary>
        public bool WaitsForQuest(int questId) => questId != 0 && DoneQuests.Contains(questId);

        /// <summary>
        /// Étape D1b-235c : seules les fins de quête faites pendant l'étape comptent, pas une fin plus ancienne. Vrai d'office
        /// pour une liaison « questdone » comptée (<c>"distinct": 3</c> : la 3e fin). Écrit <c>"fresh": true</c>.
        /// </summary>
        public bool Fresh
        {
            get => _fresh || (Kind == QuestBindingKind.QuestDone && Distinct > 1);
            init => _fresh = value;
        }

        private readonly bool _fresh;

        /// <summary>
        /// Étape D1b-235c : tirage par personnage (pièges de 2526) : seules <see cref="Draw"/> cibles de la liste, tirées pour
        /// chaque personnage et toujours les mêmes pour lui, comptent et se montrent. 0 : toutes. Écrit <c>"draw": 5</c>.
        /// </summary>
        public int Draw { get; init; }

        /// <summary>Étape D1b-235c : les cibles tirées pour ce personnage (toutes sans tirage).</summary>
        public HashSet<int> DrawnFor(long characterId)
        {
            var cibles = Targets;
            if (Draw <= 0 || Draw >= cibles.Count) return new HashSet<int>(cibles);
            // Un mélange stable (même personnage, même objectif : même tirage), sans rien écrire en base.
            return new HashSet<int>(cibles
                .OrderBy(c => Melange((ulong)characterId, (ulong)(uint)ObjectiveId, (ulong)(uint)c))
                .ThenBy(c => c)
                .Take(Draw));
        }

        /// <summary>Étape D1b-235c : cette cible fait-elle partie du tirage de ce personnage ?</summary>
        public bool IsDrawn(int cible, long characterId) => Draw <= 0 || DrawnFor(characterId).Contains(cible);

        private static ulong Melange(ulong a, ulong b, ulong c)
        {
            ulong x = a * 0x9E3779B97F4A7C15UL ^ (b + 0xBF58476D1CE4E5B9UL) * 0x94D049BB133111EBUL ^ c * 0xD6E8FEB86659FD93UL;
            x ^= x >> 30; x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27; x *= 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        /// <summary>
        /// Étape D1b-235c : la classe (race) pour laquelle vaut cette variante (1 Féca … 18 Ouginak) ;
        /// <see cref="AnyBreed"/> pour une ligne qui n'est pas une variante de classe.
        /// </summary>
        public int Breed { get; init; } = AnyBreed;

        /// <summary>
        /// Étape D1b-235c : les variantes par classe, comme <see cref="Camps"/> (2194 : le maître du temple de SA classe ;
        /// 1936 : patrouiller autour de SON temple). Vide : la ligne vaut pour toutes.
        /// </summary>
        public IReadOnlyDictionary<int, QuestBinding> Classes { get; init; } = NoCamps;

        /// <summary>Avec des variantes de classe : si la ligne elle-même vaut pour une classe sans la sienne. Non par défaut.</summary>
        public bool DefaultForOtherClasses { get; init; }

        /// <summary>Étape D1b-235c : la liaison qui vaut pour cette classe (sa variante, la ligne, ou rien).</summary>
        public QuestBinding? ForBreed(int breed)
        {
            if (Classes.Count == 0) return this;
            if (Classes.TryGetValue(breed, out var variante)) return variante;
            return DefaultForOtherClasses ? this : null;
        }

        /// <summary>Étape D1b-235c : la liaison pour ce camp ET cette classe.</summary>
        public QuestBinding? For(int camp, int breed) => For(camp)?.ForBreed(breed);

        /// <summary>Étape D1b-235c : si cette ligne (ou variante) vaut pour un joueur de ce camp et de cette classe.</summary>
        public bool AppliesTo(int camp, int breed)
        {
            if (Breed != AnyBreed) return Breed == breed;
            if (Classes.Count > 0 && ForBreed(breed) != this) return false;
            return AppliesTo(camp);
        }

        /// <summary>Une ligne qui n'est pas une variante de classe.</summary>
        public const int AnyBreed = -1;

        /// <summary>Ce PNJ, sur cette carte, est-il une des cibles « parler à » ? (Étape D1b-235.)</summary>
        public bool WantsNpc(int npcId, long mapId)
        {
            if (Kind != QuestBindingKind.Talk || npcId == 0) return false;
            foreach (var (npc, map) in Npcs)
                if (npc == npcId && (map == 0 || map == mapId)) return true;
            return false;
        }

        /// <summary>Les monstres de la liste vaincus dans ce combat, sur cette carte. (Étape D1b-235.)</summary>
        public List<int> BeatenAmong(ICollection<int> beaten, long mapId)
        {
            var found = new List<int>();
            if (Kind != QuestBindingKind.Beat || (MapId != 0 && MapId != mapId)) return found;
            foreach (int monster in Monsters)
                if (monster != 0 && beaten.Contains(monster) && !found.Contains(monster)) found.Add(monster);
            return found;
        }

        /// <summary>Ce qui cloche dans une liaison « un parmi N » / « N différents », ou null. (Étape D1b-235.)</summary>
        public string? Problem()
        {
            if (Distinct < 0) return "distinct négatif";
            bool aCibles = Kind == QuestBindingKind.Click || Kind == QuestBindingKind.Talk || Kind == QuestBindingKind.Beat;
            if (Distinct > 1)
            {
                if (!aCibles && Kind != QuestBindingKind.QuestDone)
                    return "distinct seulement pour click, talk, beat ou questdone";
                if (Distinct > TargetCount) return $"distinct {Distinct} pour {TargetCount} cible(s)";
            }

            // Étape D1b-235c (lot 10).
            if (Groups.Count > 0)
            {
                if (Kind != QuestBindingKind.Click) return "groups seulement pour click";
                foreach (var groupe in Groups)
                {
                    if (groupe.Count == 0) return "groupe vide";
                    foreach (int element in groupe)
                        if (!Elements.Any(e => e.ElementId == element)) return $"groupe : élément {element} absent des éléments";
                }
            }
            if (Ordered)
            {
                if (!aCibles) return "ordered seulement pour click, talk ou beat";
                if (Distinct <= 1) return "ordered sans distinct";
            }
            if (Draw < 0) return "draw négatif";
            if (Draw > 0)
            {
                if (!aCibles) return "draw seulement pour click, talk ou beat";
                if (Draw > TargetCount) return $"draw {Draw} pour {TargetCount} cible(s)";
                if (Distinct > Draw) return $"distinct {Distinct} pour un tirage de {Draw}";
            }
            if ((Reply != 0 || NpcReplies.Count > 0) && Kind != QuestBindingKind.Talk) return "reply seulement pour talk";
            if (Camps.Count > 0 && Classes.Count > 0) return "camps et classes sur la même ligne";
            foreach (var variante in Classes.Values)
            {
                string? sienne = variante.Problem();
                if (sienne != null) return $"classe {variante.Breed} : {sienne}";
            }
            return null;
        }

        /// <summary>
        /// The skill the element offers. <c>Utiliser</c> unless a row says otherwise.
        /// </summary>
        /// <remarks>
        /// An element with no skill is not clickable at all, so one has to be declared even for
        /// something the player just clicks. The <c>iwo</c> the client sends carries the skill
        /// INSTANCE and not the skill, so the captures cannot say which one Ankama used; 114 is the
        /// client's own generic "Utiliser", it exists in Skills, and it renders in every language.
        /// </remarks>
        public int SkillId { get; init; } = DefaultSkill;

        /// <summary>
        /// What the client is told the element IS. Minus one unless a row says otherwise.
        /// </summary>
        /// <remarks>
        /// Measured, not chosen. <c>datos/tipos_interactivos_3.6.10.10.json</c> is built from the
        /// captures — graphic to the type the server declared for it — and graphic 3518, which is
        /// the stele of Incarnam, appears 32 times and carries -1 every one of them, with no
        /// disagreement between captures. A zaap is 16 and an anomaly vestige is 359; a thing that
        /// exists only for a quest is -1, and that is what goes out.
        /// </remarks>
        public int TypeId { get; init; } = DefaultType;

        /// <summary>Items the click puts in the bag, if any: template and how many.</summary>
        public IReadOnlyList<(int Item, int Count)> Gives { get; init; }
            = Array.Empty<(int, int)>();

        /// <summary>Lo que hay que llevar encima para que el elemento responda.</summary>
        /// <remarks>
        /// Se comprueba antes de cerrar nada: sin ello, «pulsar el tirador con la limonada» y
        /// «pulsar el tirador» son lo mismo, y la mitad de la misión se salta sola.
        /// </remarks>
        public IReadOnlyList<(int Item, int Count)> Requires { get; init; }
            = Array.Empty<(int, int)>();

        /// <summary>Si lo exigido se gasta al usarlo. Por omisión no: basta con llevarlo.</summary>
        public bool SpendsRequired { get; init; }

        /// <summary>El monstruo que sale al pulsarlo, y cuántos. Cero cuando no sale ninguno.</summary>
        /// <remarks>
        /// «Haz salir a la rata de su escondite» no es una frase decorativa: el objetivo siguiente
        /// es vencerla, y sin esto no hay nada contra lo que pelear. La Rata Nsiosa está en cero
        /// grupos del mundo porque no debe estar puesta -- aparece cuando se la hace aparecer.
        /// </remarks>
        public int SpawnsMonster { get; init; }
        public int SpawnsCount { get; init; } = 1;

        /// <summary>La misión que ENTREGA este elemento, cuando no la da un NPC.</summary>
        /// <remarks>
        /// Hay misiones que empiezan pulsando algo, no hablando: «Mort au rat» arranca en el
        /// anuncio de la fachada de la taberna. Cambia además cuándo se ve el elemento -- se
        /// enseña mientras la misión NO se ha cogido, que es lo contrario de todos los demás.
        /// </remarks>
        public int Starts { get; init; }

        /// <summary>
        /// L'élément a déjà sa propre action (zaap, porte, livre) : le clic ferme l'objectif et
        /// l'action se fait quand même (étape D1b-127). La quête ne le déclare donc pas au client
        /// une seconde fois.
        /// </summary>
        public bool Continues { get; init; }

        /// <summary>Why this row says what it says. Never read by the server; read by people.</summary>
        public string Why { get; init; } = "";

        /// <summary>
        /// Étape D1b-235 (30/11) : l'objectif qui doit être fait avant que celui-ci se ferme ; 0 : aucun.
        /// « Ramener X à la milice » ne se ferme pas en passant par la milice avant de l'avoir capturé.
        /// </summary>
        public int After { get; init; }

        /// <summary>
        /// Étape D1b-235 (30/11) : le camp pour lequel vaut cette variante (0 neutre, 1 Bonta, 2 Brâkmar) ;
        /// <see cref="AnyCamp"/> pour une ligne qui n'est pas une variante de camp.
        /// </summary>
        public int Camp { get; init; } = AnyCamp;

        /// <summary>
        /// Étape D1b-235 (30/11) : les variantes par camp d'alignement (« Ramener à la milice » : la milice de
        /// Bonta ou celle de Brâkmar). Vide : la ligne vaut pour tous.
        /// </summary>
        public IReadOnlyDictionary<int, QuestBinding> Camps { get; init; } = NoCamps;

        /// <summary>
        /// Avec des variantes : si la ligne elle-même (sa « kind ») vaut pour un camp qui n'a pas la sienne.
        /// Non par défaut : un neutre n'a rien à faire d'une milice.
        /// </summary>
        public bool DefaultForOtherCamps { get; init; }

        /// <summary>
        /// La liaison qui vaut pour ce camp : la variante du camp, sinon la ligne si elle vaut pour les autres
        /// camps, sinon rien (l'objectif ne se ferme pas pour ce camp). Sans variantes, la ligne elle-même.
        /// </summary>
        public QuestBinding? For(int camp)
        {
            if (Camps.Count == 0) return this;
            if (Camps.TryGetValue(camp, out var variante)) return variante;
            return DefaultForOtherCamps ? this : null;
        }

        /// <summary>Si cette ligne (ou cette variante) vaut pour un joueur de ce camp.</summary>
        public bool AppliesTo(int camp)
            => Camp != AnyCamp ? Camp == camp : For(camp) == this;

        /// <summary>Une ligne qui n'est pas une variante de camp.</summary>
        public const int AnyCamp = -1;

        private static readonly IReadOnlyDictionary<int, QuestBinding> NoCamps = new Dictionary<int, QuestBinding>();

        /// <summary>The client's generic "Utiliser", skill 114, element action 3.</summary>
        public const int DefaultSkill = 114;

        /// <summary>What the captures declare for a quest-only element. See <see cref="TypeId"/>.</summary>
        public const int DefaultType = -1;
    }

    /// <summary>Every binding there is, indexed the two ways the server asks for them.</summary>
    public sealed class QuestBindingBook
    {
        private readonly Dictionary<int, QuestBinding> _byObjective = new Dictionary<int, QuestBinding>();

        private readonly Dictionary<(long MapId, int ElementId), List<QuestBinding>> _byElement
            = new Dictionary<(long, int), List<QuestBinding>>();

        private readonly Dictionary<long, List<QuestBinding>> _byMap
            = new Dictionary<long, List<QuestBinding>>();

        public int Count => _byObjective.Count;

        /// <summary>How many map-and-element pairs are spoken for.</summary>
        public int ElementCount => _byElement.Count;

        public QuestBinding? Of(int objectiveId)
            => _byObjective.TryGetValue(objectiveId, out var row) ? row : null;

        /// <summary>Étape D1b-235 (30/11) : la liaison de cet objectif pour un joueur de ce camp (variante comprise).</summary>
        public QuestBinding? Of(int objectiveId, int camp) => Of(objectiveId)?.For(camp);

        /// <summary>Étape D1b-235c : la liaison de cet objectif pour ce camp et cette classe (variantes comprises).</summary>
        public QuestBinding? Of(int objectiveId, int camp, int breed) => Of(objectiveId)?.For(camp, breed);

        /// <summary>
        /// The bindings a click on that element could close. More than one is allowed on purpose:
        /// nothing says two quests cannot want the same stele examined.
        /// </summary>
        public IReadOnlyList<QuestBinding> At(long mapId, int elementId)
            => _byElement.TryGetValue((mapId, elementId), out var rows)
                ? rows
                : (IReadOnlyList<QuestBinding>)Array.Empty<QuestBinding>();

        /// <summary>Everything bound on a map, for deciding what to declare to a player.</summary>
        public IReadOnlyList<QuestBinding> OnMap(long mapId)
            => _byMap.TryGetValue(mapId, out var rows)
                ? rows
                : (IReadOnlyList<QuestBinding>)Array.Empty<QuestBinding>();

        public void Add(QuestBinding binding)
        {
            _byObjective[binding.ObjectiveId] = binding;
            Index(binding);

            // Les variantes de camp ont leurs propres éléments : elles se trouvent aussi par carte et par élément,
            // et celui qui les lit demande AppliesTo(camp) (étape D1b-235, 30/11).
            foreach (var variante in binding.Camps.Values) Index(variante);
            foreach (var variante in binding.Classes.Values) Index(variante);   // D1b-235c : variantes de classe
        }

        /// <summary>Retire la liaison de cet objectif (et ses variantes) ; vrai si elle y était.</summary>
        public bool Remove(int objectiveId)
        {
            if (!_byObjective.Remove(objectiveId, out var row)) return false;
            foreach (var liste in _byElement.Values) liste.RemoveAll(b => b.ObjectiveId == objectiveId);
            foreach (var liste in _byMap.Values) liste.RemoveAll(b => b.ObjectiveId == objectiveId);
            foreach (var vide in _byElement.Where(p => p.Value.Count == 0).Select(p => p.Key).ToList()) _byElement.Remove(vide);
            foreach (var vide in _byMap.Where(p => p.Value.Count == 0).Select(p => p.Key).ToList()) _byMap.Remove(vide);
            return row != null;
        }

        private void Index(QuestBinding binding)
        {
            foreach (var (mapId, elementId) in binding.Elements)
            {
                if (!_byElement.TryGetValue((mapId, elementId), out var here))
                {
                    _byElement[(mapId, elementId)] = here = new List<QuestBinding>();
                }

                here.Add(binding);

                if (!_byMap.TryGetValue(mapId, out var onMap))
                {
                    _byMap[mapId] = onMap = new List<QuestBinding>();
                }

                if (!onMap.Contains(binding)) onMap.Add(binding);
            }
        }
    }

    /// <summary>Reads <c>content/quests/objectives.json</c>.</summary>
    public static class QuestBindingContent
    {
        public const string AuthoredFile = "quests/objectives.json";

        /// <summary>
        /// Reads the file, or gives back an empty book. A missing file is not an error: without it
        /// the free-text objectives simply stay open, which is what happened before it existed.
        /// </summary>
        public static QuestBindingBook Load(string path, Action<string>? complain = null)
        {
            var book = new QuestBindingBook();
            if (!File.Exists(path)) return book;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("bindings", out var rows)
                    || rows.ValueKind != JsonValueKind.Array)
                {
                    return book;
                }

                foreach (var row in rows.EnumerateArray())
                {
                    var binding = Read(row);
                    if (binding == null) continue;

                    // Étape D1b-235 : un « N différents » qui demande plus de cibles qu'il n'en a ne se fermerait jamais.
                    string? probleme = binding.Problem();
                    if (probleme != null)
                    {
                        complain?.Invoke($"[Quêtes] Liaison de l'objectif {binding.ObjectiveId} ignorée : {probleme}.");
                        continue;
                    }

                    book.Add(binding);
                }
            }
            catch (Exception ex)
            {
                complain?.Invoke($"[Quêtes] No se ha podido leer {path}: {ex.Message}");
            }

            return book;
        }

        private static QuestBinding? Read(JsonElement row)
        {
            int objective = Int(row, "objective");
            if (objective == 0) return null;
            int quest = Int(row, "quest"), after = Int(row, "after");
            string why = Text(row, "why");
            var ligne = Read(row, objective, quest, after, why, QuestBinding.AnyCamp, null);

            // Étape D1b-235 (30/11) : « camps » : {"bonta": {...}, "brakmar": {...}, "neutre": {...}}. Chaque variante
            // est une liaison entière (kind, npc, map, elements...) ; quest, after et why viennent de la ligne
            // quand la variante ne les dit pas.
            // Étape D1b-235c : « classes » : {"feca": {...}, "8": {...}}, comme « camps ».
            if (row.TryGetProperty("classes", out var classes) && classes.ValueKind == JsonValueKind.Object)
            {
                var parClasse = new Dictionary<int, QuestBinding>();
                foreach (var classe in classes.EnumerateObject())
                {
                    int numero = ClassNumber(classe.Name);
                    if (numero < 0 || classe.Value.ValueKind != JsonValueKind.Object) continue;
                    var v = classe.Value;
                    parClasse[numero] = Read(v, objective, quest,
                        v.TryGetProperty("after", out _) ? Int(v, "after") : after,
                        v.TryGetProperty("why", out _) ? Text(v, "why") : why, QuestBinding.AnyCamp, null, numero);
                }
                if (parClasse.Count > 0)
                    ligne = Read(row, objective, quest, after, why, QuestBinding.AnyCamp, null, QuestBinding.AnyBreed, parClasse);
            }

            if (!row.TryGetProperty("camps", out var camps) || camps.ValueKind != JsonValueKind.Object) return ligne;

            var variantes = new Dictionary<int, QuestBinding>();
            foreach (var camp in camps.EnumerateObject())
            {
                int numero = CampNumber(camp.Name);
                if (numero < 0 || camp.Value.ValueKind != JsonValueKind.Object) continue;
                var v = camp.Value;
                variantes[numero] = Read(v, objective, quest,
                    v.TryGetProperty("after", out _) ? Int(v, "after") : after,
                    v.TryGetProperty("why", out _) ? Text(v, "why") : why, numero, null);
            }
            if (variantes.Count == 0) return ligne;

            // Camps et classes ensemble : la ligne garde les deux et Problem() la refuse.
            return Read(row, objective, quest, after, why, QuestBinding.AnyCamp, variantes, QuestBinding.AnyBreed,
                ligne.Classes.Count > 0 ? ligne.Classes : null);
        }

        /// <summary>
        /// Étape D1b-235c : le numéro de la classe (race du client) : 1 Féca, 2 Osamodas, 3 Enutrof, 4 Sram, 5 Xélor,
        /// 6 Ecaflip, 7 Eniripsa, 8 Iop, 9 Crâ, 10 Sadida, 11 Sacrieur, 12 Pandawa, 13 Roublard, 14 Zobal, 15 Steamer,
        /// 16 Eliotrope, 17 Huppermage, 18 Ouginak, 20 Forgelance (supposée) ; -1 inconnu.
        /// </summary>
        public static int ClassNumber(string name)
        {
            string n = (name ?? "").Trim().ToLowerInvariant()
                .Replace("é", "e").Replace("è", "e").Replace("â", "a").Replace("ê", "e");
            if (int.TryParse(n, out int numero)) return numero >= 1 && numero <= 20 ? numero : -1;
            switch (n)
            {
                case "feca": return 1;
                case "osamodas": return 2;
                case "enutrof": return 3;
                case "sram": return 4;
                case "xelor": return 5;
                case "ecaflip": return 6;
                case "eniripsa": return 7;
                case "iop": return 8;
                case "cra": return 9;
                case "sadida": return 10;
                case "sacrieur": return 11;
                case "pandawa": return 12;
                case "roublard": return 13;
                case "zobal": return 14;
                case "steamer": return 15;
                case "eliotrope": return 16;
                case "huppermage": return 17;
                case "ouginak": return 18;
                case "forgelance": return 20;
                default: return -1;
            }
        }

        /// <summary>Le numéro du camp d'alignement (celui du serveur) : 0 neutre, 1 Bonta, 2 Brâkmar ; -1 inconnu.</summary>
        public static int CampNumber(string name)
        {
            switch ((name ?? "").Trim().ToLowerInvariant())
            {
                case "0": case "neutre": case "neutral": return 0;
                case "1": case "bonta": return 1;
                case "2": case "brakmar": case "brâkmar": return 2;
                default: return -1;
            }
        }

        private static string Text(JsonElement row, string name)
            => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

        private static QuestBinding Read(JsonElement row, int objective, int quest, int after, string why, int camp,
            IReadOnlyDictionary<int, QuestBinding>? camps, int breed = QuestBinding.AnyBreed,
            IReadOnlyDictionary<int, QuestBinding>? classes = null)
        {
            // Étape D1b-235c : groupes d'éléments, quêtes attendues, répliques par PNJ.
            var groupes = new List<IReadOnlyList<int>>();
            if (row.TryGetProperty("groups", out var gs) && gs.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in gs.EnumerateArray())
                {
                    if (g.ValueKind != JsonValueKind.Array) continue;
                    var groupe = new List<int>();
                    foreach (var e in g.EnumerateArray())
                        if (e.TryGetInt32(out int el) && el != 0 && !groupe.Contains(el)) groupe.Add(el);
                    groupes.Add(groupe);
                }
            }

            var dones = new List<int>();
            if (row.TryGetProperty("dones", out var ds) && ds.ValueKind == JsonValueKind.Array)
                foreach (var d in ds.EnumerateArray())
                    if (d.TryGetInt32(out int q) && q != 0 && !dones.Contains(q)) dones.Add(q);
            if (dones.Count == 0 && Int(row, "done") != 0) dones.Add(Int(row, "done"));
            // lot 7 (« done_any ») et lot 10 (« dones ») disent la même chose : une des quêtes suffit.
            if (dones.Count == 0 && row.TryGetProperty("done_any", out var da) && da.ValueKind == JsonValueKind.Array)
                foreach (var d in da.EnumerateArray())
                    if (d.TryGetInt32(out int q) && q != 0 && !dones.Contains(q)) dones.Add(q);

            var repliques = new Dictionary<int, long>();
            if (row.TryGetProperty("npcs", out var avecRepliques) && avecRepliques.ValueKind == JsonValueKind.Array)
                foreach (var one in avecRepliques.EnumerateArray())
                    if (Int(one, "npc") != 0 && Long(one, "reply") != 0) repliques[Int(one, "npc")] = Long(one, "reply");

            var elements = new List<(long, int)>();
            if (row.TryGetProperty("elements", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var one in list.EnumerateArray())
                {
                    long map = Long(one, "map");
                    int element = Int(one, "element");
                    if (map != 0 && element != 0) elements.Add((map, element));
                }
            }

            var gives = new List<(int, int)>();
            if (row.TryGetProperty("gives", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var one in items.EnumerateArray())
                {
                    int item = Int(one, "item");
                    if (item != 0) gives.Add((item, Math.Max(1, Int(one, "count"))));
                }
            }

            // Lo que hay que llevar encima para que el elemento responda. Sin esto no se puede
            // escribir «el tirador sólo funciona si llevas la limonada», que es la mitad de las
            // misiones que encadenan comprar algo con usarlo en un sitio.
            var requires = new List<(int, int)>();
            if (row.TryGetProperty("requires", out var needed) && needed.ValueKind == JsonValueKind.Array)
            {
                foreach (var one in needed.EnumerateArray())
                {
                    int item = Int(one, "item");
                    if (item != 0) requires.Add((item, Math.Max(1, Int(one, "count"))));
                }
            }

            int spawnMonster = 0, spawnCount = 0;
            if (row.TryGetProperty("spawns", out var spawn) && spawn.ValueKind == JsonValueKind.Object)
            {
                spawnMonster = Int(spawn, "monster");
                spawnCount = Math.Max(1, Int(spawn, "count"));
            }

            // Étape D1b-235 : « un parmi N » pour les PNJ et les monstres, comme les éléments.
            var npcs = new List<(int, long)>();
            if (row.TryGetProperty("npcs", out var pnjs) && pnjs.ValueKind == JsonValueKind.Array)
            {
                foreach (var one in pnjs.EnumerateArray())
                {
                    int npc = Int(one, "npc");
                    long carte = Long(one, "map");
                    if (npc != 0 && !npcs.Contains((npc, carte))) npcs.Add((npc, carte));
                }
            }
            else if (Int(row, "npc") != 0)
            {
                npcs.Add((Int(row, "npc"), Long(row, "map")));
            }

            var monsters = new List<int>();
            if (row.TryGetProperty("monsters", out var monstres) && monstres.ValueKind == JsonValueKind.Array)
            {
                foreach (var one in monstres.EnumerateArray())
                    if (one.TryGetInt32(out int monster) && monster != 0 && !monsters.Contains(monster)) monsters.Add(monster);
            }
            else if (Int(row, "monster") != 0)
            {
                monsters.Add(Int(row, "monster"));
            }

            int skill = Int(row, "skill");
            bool hasType = row.TryGetProperty("type", out _);

            return new QuestBinding
            {
                ObjectiveId = objective,
                QuestId = quest,
                After = after,
                Camp = camp,
                Camps = camps ?? new Dictionary<int, QuestBinding>(),
                DefaultForOtherCamps = camps != null && row.TryGetProperty("kind", out _),
                Kind = Kind(row),
                NpcId = npcs.Count > 0 ? npcs[0].Item1 : 0,
                MapId = Long(row, "map"),
                MonsterId = monsters.Count > 0 ? monsters[0] : 0,
                Npcs = npcs,
                Monsters = monsters,
                Distinct = Int(row, "distinct"),
                UseItemId = Int(row, "item"),
                DoneQuestId = Int(row, "done"),
                DoneAnyOf = row.TryGetProperty("done_any", out var doneAny) && doneAny.ValueKind == JsonValueKind.Array
                    ? doneAny.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetInt32()).ToArray()
                    : System.Array.Empty<int>(),
                                DoneQuests = dones,
                Fresh = row.TryGetProperty("fresh", out var fresh) && fresh.ValueKind == JsonValueKind.True,
                Groups = groupes,
                Ordered = row.TryGetProperty("ordered", out var ordre) && ordre.ValueKind == JsonValueKind.True,
                Reply = Long(row, "reply"),
                NpcReplies = repliques,
                Draw = Int(row, "draw"),
                Breed = breed,
                Classes = classes ?? new Dictionary<int, QuestBinding>(),
                DefaultForOtherClasses = classes != null && row.TryGetProperty("kind", out _),
                Elements = elements,
                Gives = gives,
                Requires = requires,
                SpendsRequired = row.TryGetProperty("spends", out var spends)
                                 && spends.ValueKind == JsonValueKind.True,
                SpawnsMonster = spawnMonster,
                SpawnsCount = spawnCount,
                Starts = Int(row, "starts"),
                Continues = row.TryGetProperty("continues", out var continues)
                            && continues.ValueKind == JsonValueKind.True,
                SkillId = skill == 0 ? QuestBinding.DefaultSkill : skill,

                // Not `Int(...) == 0 ? default : value`, because -1 IS the default and 0 is a
                // legitimate type: whether the row said anything has to be asked separately.
                TypeId = hasType ? Int(row, "type") : QuestBinding.DefaultType,
                Why = why,
            };
        }

        /// <summary>
        /// The kind a row declares. Click when it says nothing, because it is the commonest and
        /// because the field was added after the first rows were written.
        /// </summary>
        private static QuestBindingKind Kind(JsonElement row)
        {
            if (!row.TryGetProperty("kind", out var value) || value.ValueKind != JsonValueKind.String)
                return QuestBindingKind.Click;

            return (value.GetString() ?? "") switch
            {
                "talk" => QuestBindingKind.Talk,
                "enter" => QuestBindingKind.Enter,
                "beat" => QuestBindingKind.Beat,
                "use" => QuestBindingKind.Use,
                "questdone" => QuestBindingKind.QuestDone,
                "equip" => QuestBindingKind.Equip,
                _ => QuestBindingKind.Click,
            };
        }

        private static int Int(JsonElement row, string name)
            => row.TryGetProperty(name, out var value) && value.TryGetInt32(out int number) ? number : 0;

        private static long Long(JsonElement row, string name)
            => row.TryGetProperty(name, out var value) && value.TryGetInt64(out long number) ? number : 0;
    }
}
