using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Astresang.World.Achievements;
using Astresang.World.Quests;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>
    /// Ce qu'un personnage connecté a fait, vu par ses succès (étape D1b-135) : ses compteurs, gardés en
    /// mémoire et écrits quand ils bougent, et ce que les succès lisent de sa session. Rien ici ne lit la
    /// base : un pas, un changement de carte ne coûtent aucune lecture.
    /// </summary>
    internal sealed class SuiviSucces : IAchievementFacts
    {
        private readonly SessionState _etat;
        private readonly QuestLog _quetesALEntree;

        /// <summary>
        /// Le journal de quêtes du moment : <c>.quete zero</c> en recharge un neuf en cours de partie, et
        /// l'ancien ne voit plus rien finir (vu au rejeu de D1b-135 : 8519 jamais donné).
        /// </summary>
        private QuestLog Quetes => _etat.Quests ?? _quetesALEntree;
        private readonly MagasinSucces _magasin;

        private readonly ConcurrentDictionary<(string Genre, int Cle), long> _compteurs = new();
        private readonly ConcurrentDictionary<int, SuccesGagne> _gagnes = new();
        private readonly ConcurrentQueue<AchievementSignal> _aRevoir = new();
        private readonly object _ecriture = new();

        private HashSet<int> _defisDejaFaits = new();
        private List<LigneDuCompte> _compte = new();

        internal SuiviSucces(long personnage, SessionState etat, QuestLog quetes, MagasinSucces magasin,
                             Func<int> typeDeServeur)
        {
            Personnage = personnage;
            _etat = etat;
            _quetesALEntree = quetes;
            _magasin = magasin;
            _typeDeServeur = typeDeServeur;
        }

        private readonly Func<int> _typeDeServeur;

        internal long Personnage { get; }

        /// <summary>La base où ce personnage est lu, et donc où ses gains et ses paiements s'écrivent.</summary>
        internal MagasinSucces Magasin => _magasin;

        /// <summary>Une demande de récompense à la fois pour ce personnage.</summary>
        internal SemaphoreSlim Paiement { get; } = new SemaphoreSlim(1, 1);

        /// <summary>Le passage complet de l'entrée en jeu est fait.</summary>
        internal bool Balaye { get; set; }

        private int _niveauVu;

        /// <summary>
        /// Vrai une fois par niveau : un millier de succès portent un <c>PL</c>, inutile de les rejuger à
        /// chaque carte. Un niveau posé par le staff est vu de la même façon.
        /// </summary>
        internal bool NiveauAChange() => Interlocked.Exchange(ref _niveauVu, Level) != Level;

        /// <summary>Lit tout ce qu'il faut, une fois, à l'entrée en jeu.</summary>
        /// <param name="defisDejaFaits">Les défis de donjon notés avant que les succès les comptent.</param>
        internal void Charger(IEnumerable<int> defisDejaFaits)
        {
            foreach (var (genre, cle, valeur) in _magasin.Compteurs(Personnage)) _compteurs[(genre, cle)] = valeur;
            foreach (var gagne in _magasin.Gagnes(Personnage)) _gagnes[gagne.Succes] = gagne;
            _defisDejaFaits = new HashSet<int>(defisDejaFaits);
            RelireLeCompte();
        }

        /// <summary>Le registre du compte : un autre personnage a pu gagner depuis l'entrée en jeu.</summary>
        internal void RelireLeCompte() => _compte = _magasin.DuCompte(Personnage);

        internal IReadOnlyList<LigneDuCompte> Compte => _compte;

        internal SuccesGagne? Gagne(int succes) => _gagnes.TryGetValue(succes, out var g) ? g : null;

        internal void Retenir(SuccesGagne gagne) => _gagnes[gagne.Succes] = gagne;

        // ─── Les compteurs ────────────────────────────────────────────────────

        /// <summary>
        /// Ajoute et met en attente ce qu'il faudra rejuger. La mémoire ne bouge que si la base a gardé :
        /// un succès ne se gagne pas sur un compte qui serait perdu au redémarrage.
        /// </summary>
        internal bool Ajouter(IReadOnlyDictionary<(string Genre, int Cle), long> ajouts)
        {
            if (ajouts.Count == 0) return false;
            lock (_ecriture)
            {
                try
                {
                    _magasin.Ajouter(Personnage, ajouts);
                }
                catch (Exception ex)
                {
                    PannesSucces.Noter($"compteurs du personnage {Personnage}", ex);
                    return false;
                }

                foreach (var (cle, combien) in ajouts)
                {
                    _compteurs.AddOrUpdate(cle, combien, (_, avant) => avant + combien);
                    ARevoir(SignalDe(cle.Genre, cle.Cle));
                }
            }
            return true;
        }

        /// <summary>Une sous-zone vue : écrite la première fois seulement.</summary>
        internal void Decouvrir(int sousZone)
        {
            if (sousZone <= 0 || _compteurs.ContainsKey((AchievementCounters.Visited, sousZone))) return;
            Ajouter(new Dictionary<(string, int), long> { [(AchievementCounters.Visited, sousZone)] = 1 });
        }

        /// <summary>Ce fait est-il déjà retenu ?</summary>
        internal bool DejaVu(string genre, int cle) => _compteurs.ContainsKey((genre, cle));

        /// <summary>Un fait qui ne compte qu'une fois (PNJ parlé, carte vue, hall visité ; étape D1b-310).</summary>
        internal bool UneFois(string genre, int cle)
        {
            if (cle <= 0 || _compteurs.ContainsKey((genre, cle))) return false;
            return Ajouter(new Dictionary<(string, int), long> { [(genre, cle)] = 1 });
        }

        private static AchievementSignal SignalDe(string genre, int cle) => genre switch
        {
            AchievementCounters.BeatenInDungeon => new AchievementSignal(AchievementCounters.Beaten, cle),
            AchievementCounters.Beaten or AchievementCounters.ChallengeAgainst or AchievementCounters.Challenge
                or AchievementCounters.Visited or AchievementCounters.QuestRepeated or AchievementCounters.Crafted
                or AchievementCounters.Obtained or AchievementCounters.Broken or AchievementCounters.Used
                or AchievementCounters.TalkedTo or AchievementCounters.MapSeen
                or AchievementCounters.Recruit => new AchievementSignal(genre, cle),
            _ => new AchievementSignal(genre),
        };

        internal void ARevoir(AchievementSignal signal) => _aRevoir.Enqueue(signal);

        internal HashSet<AchievementSignal> PrendreCeQuiEstARevoir()
        {
            var pris = new HashSet<AchievementSignal>();
            while (_aRevoir.TryDequeue(out var signal)) pris.Add(signal);
            return pris;
        }

        // ─── Ce que les critères lisent ───────────────────────────────────────

        public int Level => _etat.CharacterLevel;
        public long MapId => _etat.MapId;
        public bool Finished(int questId) => Quetes.Finished(questId);
        public bool Active(int questId) => Quetes.Active(questId);
        public bool ObjectiveDone(int objectiveId) => Quetes.ObjectiveDone(objectiveId);
        public int? AlignmentSide => Quetes.AlignmentSide;
        public int? AlignmentRank => Quetes.AlignmentRank;
        public int? AlignmentLevel => Quetes.AlignmentLevel;

        /// <summary>Les compteurs tenus par un système (<see cref="SourcesSucces"/>), lus une fois par code jusqu'à son signal.</summary>
        private readonly ConcurrentDictionary<string, IReadOnlyDictionary<int, long>> _externes = new(StringComparer.Ordinal);

        /// <summary>Le système a bougé : ce code sera relu à sa prochaine question.</summary>
        internal void Oublier(string code) => _externes.TryRemove(code, out _);

        public long Count(string counter, int id)
        {
            if (SourcesSucces.Tient(counter))
            {
                var lus = _externes.GetOrAdd(counter, code => SourcesSucces.Lire(code, Personnage));
                return lus.TryGetValue(id, out long n) ? n : 0;
            }

            long compte = _compteurs.TryGetValue((counter, id), out long valeur) ? valeur : 0;

            // CharacterChallenges gardait déjà les défis de donjon réussis : ils ne sont pas à refaire.
            if (compte == 0 && counter == AchievementCounters.Challenge && _defisDejaFaits.Contains(id)) return 1;
            return compte;
        }

        public long ItemCount(int itemId)
        {
            long total = 0;
            foreach (var objet in _etat.EquipmentItems.Values)
            {
                if (objet.Template == itemId) total += objet.Quantity;
            }
            return total;
        }

        public IEnumerable<(int Job, int Level)> Jobs
            => _etat.Jobs.Select(metier => (metier.Key, metier.Value.Level)).ToList();

        // Une quête : une fois, même refaite. Compter les répétitions donnerait « 100 quêtes » à qui
        // refait cent fois la même.
        public int FinishedQuests => Quetes.Runs.Values.Count(run => run.Finished);

        public int ServerType => _typeDeServeur();

        public bool EarnedByAnotherOfTheAccount(int achievementId)
        {
            long leMien = Gagne(achievementId)?.Rang ?? long.MaxValue;
            return _compte.Any(ligne => ligne.Succes == achievementId && ligne.Rang < leMien);
        }
    }
}
