using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Carac = Astresang.Server.Network.ConnectionProtocol.Stat;

namespace Astresang.Server.Ajouts.Prereglages
{
    /// <summary>
    /// Ce qu'il faut du personnage pour montrer un ensemble (étape D1b-133) : sa fiche sans équipement, ses
    /// parchemins, ses objets, ses points et ses sorts du moment. Une photo, prise dans la session en cours
    /// (<see cref="DeLaSession"/>) : le calcul d'un ensemble ne lit plus rien d'autre.
    /// </summary>
    internal sealed class EtatDuPersonnage
    {
        public int Classe { get; init; }
        public int Niveau { get; init; }
        public long Capital { get; init; }

        /// <summary>La valeur de base de chaque caractéristique de la fiche (kub), équipement non compris.</summary>
        public IReadOnlyDictionary<int, long> Bases { get; init; } = new Dictionary<int, long>();

        public IReadOnlyDictionary<int, int> Points { get; init; } = new Dictionary<int, int>();
        public IReadOnlyDictionary<int, int> Parchemins { get; init; } = new Dictionary<int, int>();
        public IReadOnlyDictionary<int, IReadOnlyList<int>> Sorts { get; init; } = new Dictionary<int, IReadOnlyList<int>>();

        /// <summary>Prospection de la classe, avant la chance.</summary>
        public long ProspectionSansChance { get; init; }

        /// <summary>Pods avant la force (base, guilde) et pods par point de force.</summary>
        public long PodsSansForce { get; init; }
        public long PodsParForce { get; init; }

        /// <summary>Les effets « -pods » (réglage <c>pods.effets_retrait</c>).</summary>
        public IReadOnlyCollection<int> EffetsRetraitPods { get; init; } = new[] { 159 };

        /// <summary>Les pods que retirent ces objets.</summary>
        internal long PodsRetiresPar(IEnumerable<ObjetPrereglage> objets)
        {
            long total = 0;
            foreach (var o in objets)
                foreach (var effet in ObjetParUid(o.Uid)?.Effects ?? new List<Equipment.ItemEffect>())
                    if (EffetsRetraitPods.Contains(effet.Effect)) total += effet.Sheet;
            return total;
        }

        /// <summary>Un objet du sac ou porté, par son uid.</summary>
        public Func<long, Equipment.Item?> ObjetParUid { get; init; } = _ => null;

        /// <summary>Le point de capital par niveau, dès le deuxième (la même règle que la fiche).</summary>
        internal static long CapitalDuNiveau(int niveau) => Managers.CapitalCaracteristiques.DuNiveau(niveau);

        /// <summary>La photo du personnage de la session en cours.</summary>
        internal static EtatDuPersonnage DeLaSession()
        {
            var e = SessionContext.State;
            var bases = BasesDeLaFiche(ConnectionProtocol.BuildCharacteristics());

            long chance = Math.Max(0, e.TotalChance + Handlers.StatsHandler.GetEquipBonus(Carac.Chance)) / 10;
            long parForce = PodsPersonnage.Calculer(1, 0) - PodsPersonnage.Calculer(0, 0);

            return new EtatDuPersonnage
            {
                Classe = e.Breed,
                Niveau = e.CharacterLevel,
                Capital = CapitalDuNiveau(e.CharacterLevel),
                Bases = bases,
                Points = new Dictionary<int, int>
                {
                    { Carac.Strength, e.StatStrength }, { Carac.Vitality, e.StatVitality }, { Carac.Wisdom, e.StatWisdom },
                    { Carac.Chance, e.StatChance }, { Carac.Agility, e.StatAgility }, { Carac.Intelligence, e.StatIntelligence },
                },
                Parchemins = new Dictionary<int, int>
                {
                    { Carac.Strength, e.ScrolledStrength }, { Carac.Vitality, e.ScrolledVitality }, { Carac.Wisdom, e.ScrolledWisdom },
                    { Carac.Chance, e.ScrolledChance }, { Carac.Agility, e.ScrolledAgility }, { Carac.Intelligence, e.ScrolledIntelligence },
                },
                Sorts = SortsDuMoment(FightSpellLayout.Current(e.Breed, e.CharacterLevel)),
                ProspectionSansChance = (bases.TryGetValue(Carac.Prospecting, out long pp) ? pp : 0) - chance,
                PodsSansForce = PodsPersonnage.Max(0, e.CharacterId, niveau: e.CharacterLevel),   // D1b-216 : Oméga compris
                PodsParForce = parForce,
                EffetsRetraitPods = PodsPersonnage.Effets(PodsPersonnage.ReglageEffetsRetrait, PodsPersonnage.EffetsRetraitOfficiels),
                ObjetParUid = Photo(Equipment.All.ToList()),
            };
        }

        private static Func<long, Equipment.Item?> Photo(List<Equipment.Item> objets)
        {
            var parUid = new Dictionary<long, Equipment.Item>();
            foreach (var objet in objets) parUid[objet.Uid] = objet;
            return uid => parUid.TryGetValue(uid, out var o) ? o : null;
        }

        /// <summary>
        /// Les valeurs de base d'un kub { f2 { f11 { f1 carac, f4 { f2 } | f5 { f1 } | f2 { f2 } } } }. Le malus de
        /// vie du moment n'est pas une caractéristique de l'ensemble.
        /// </summary>
        internal static Dictionary<int, long> BasesDeLaFiche(byte[] kub)
        {
            var bases = new Dictionary<int, long>();
            var corps = ProtoMessage.Parse(kub).Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
            if (corps == null) return bases;
            foreach (var ligne in ProtoMessage.Parse(corps.BytesValue).Fields.Where(f => f.FieldNumber == 11 && f.WireType == 2))
            {
                long carac = 0, valeur = 0;
                foreach (var f in ProtoMessage.Parse(ligne.BytesValue).Fields)
                {
                    if (f.FieldNumber == 1 && f.WireType == 0) carac = f.VarIntValue;
                    else if (f.WireType == 2 && f.FieldNumber is 2 or 4 or 5)
                    {
                        int champ = f.FieldNumber == 5 ? 1 : 2;
                        valeur = ProtoMessage.Parse(f.BytesValue).Fields
                            .FirstOrDefault(g => g.FieldNumber == champ && g.WireType == 0)?.VarIntValue ?? 0;
                    }
                }
                if (carac < 0 || carac > short.MaxValue) continue;
                bases[(int)carac] = carac == FightProtocol.TemporaryLifeMalus ? 0 : valeur;
            }
            return bases;
        }

        /// <summary>Les sorts du moment : chaque sort connu et ses cases (aucune : hors de la barre).</summary>
        internal static Dictionary<int, IReadOnlyList<int>> SortsDuMoment(FightSpellLayout.Layout barre)
        {
            var sorts = new Dictionary<int, IReadOnlyList<int>>();
            foreach (var (sort, _) in barre.Spells)
            {
                if (sort <= 0) continue;
                sorts[sort] = barre.Bar.Where(b => b.Spell == sort && b.Slot < ContenuPrereglage.CasesDeBarre)
                                       .Select(b => b.Slot).ToList();
            }
            return sorts;
        }

        /// <summary>Les bonus de ces objets, panoplies et plafonds compris : le calcul de <see cref="Equipment.Bonuses"/>.</summary>
        internal Dictionary<int, long> BonusDe(IEnumerable<ObjetPrereglage> objets)
        {
            var total = new Dictionary<int, long>();
            var portes = objets.Select(o => ObjetParUid(o.Uid)).Where(i => i != null).Select(i => i!).ToList();
            void Ajouter(int effet, long valeur)
            {
                if (valeur == 0 || !EffectTable.TryGet(effet, out var quoi) || quoi.Characteristic == 0) return;
                total.TryGetValue(quoi.Characteristic, out long avant);
                total[quoi.Characteristic] = avant + quoi.Sign * valeur;
            }
            foreach (var objet in portes)
                foreach (var effet in objet.Effects)
                    Ajouter(effet.Effect, effet.Sheet);
            if (portes.Count == 0) return total;
            foreach (var (effet, valeur) in ItemSets.BonusesFor(portes.Select(i => i.Template))) Ajouter(effet, valeur);
            Forge.PlafondsServeur.Appliquer(total, portes.Select(i => (i.Template, (IReadOnlyList<Equipment.ItemEffect>)i.Effects)));
            return total;
        }
    }
}
