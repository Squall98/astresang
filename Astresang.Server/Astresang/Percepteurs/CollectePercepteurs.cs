using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>Un monstre vaincu, tel que le percepteur le voit.</summary>
    public readonly record struct MonstreVaincu(int MonsterId, int Grade, bool Boss);

    /// <summary>
    /// La collecte (étape D1b-18) : après chaque combat gagné contre des monstres dans la sous-zone
    /// d'un percepteur, il prend sa part.
    ///
    /// <list type="bullet">
    /// <item><b>Kamas</b> : la part du réglage (Altérya 1 %) est prise sur les kamas de chaque gagnant
    /// (accroche <see cref="FightEvents.AlRepartir"/>), comme le percepteur de l'officiel qui entre dans
    /// le partage.</item>
    /// <item><b>Objets</b> : un tirage à lui, une fois par combat (<see cref="FightEvents.Acaba"/>), sur
    /// la table de chaque monstre, avec sa prospection (300) et le taux de butin du serveur. Jamais :
    /// une ligne à condition (objets de quête, butin de raid : propres à un joueur), une clef de
    /// donjon, un Dofus (« sans Dofus de boss »). La limite par combat d'une ligne
    /// (<see cref="MonsterDrop.Limite"/>, le DropLimit) compte pour lui comme pour un joueur.</item>
    /// <item><b>Pods</b> : plein (3 000), il ne ramasse plus d'objets ; les kamas, si.</item>
    /// <item><b>XP</b> (D1b-221) : 5 % de l'XP que les joueurs donnent à leur guilde (Dofus 2.x), multipliés par sa sagesse,
    /// notés sur le percepteur et versés à sa guilde quand on le récolte.</item>
    /// </list>
    /// Les joueurs ne perdent aucun objet : le tirage du percepteur s'ajoute aux leurs.
    /// </summary>
    public static class CollectePercepteurs
    {
        /// <summary>Le type d'objet « Dofus » des données du client.</summary>
        public const int TypeDofus = 23;

        /// <summary>
        /// Le butin du percepteur pour ces monstres. Tout ce qui vient de dehors est passé en
        /// paramètre (tables, dé, poids) : testé sans base.
        /// </summary>
        public static Dictionary<int, int> TirerButin(IEnumerable<MonstreVaincu> monstres,
                                                      Func<int, int, List<MonsterDrop>> table,
                                                      Func<int, int> typeObjet,
                                                      Func<int, bool> estUneClef,
                                                      Func<MonsterDrop, double> chance,
                                                      Func<double> de,
                                                      Func<int, int> poids,
                                                      int podsLibres,
                                                      Action<int, string>? ecarte = null)
        {
            var butin = new Dictionary<int, int>();
            int charge = 0;
            foreach (var m in monstres)
            {
                var lignes = table(m.MonsterId, m.Grade);
                var tire = new Dictionary<int, int>(butin);
                TirageButin.Tirer(lignes,
                    l =>
                    {
                        string? pourquoi = !string.IsNullOrWhiteSpace(l.ReceiverCriterion) ? "à condition"
                                         : estUneClef(l.ObjectId) ? "clef"
                                         : typeObjet(l.ObjectId) == TypeDofus ? (m.Boss ? "Dofus de boss" : "Dofus") : null;
                        if (pourquoi != null) ecarte?.Invoke(l.ObjectId, pourquoi);
                        return pourquoi == null;
                    },
                    chance, de, tire);
                foreach (var (gid, total) in tire)
                {
                    butin.TryGetValue(gid, out int avant);
                    int nouveaux = total - avant;
                    for (int i = 0; i < nouveaux; i++)
                    {
                        int p = Math.Max(0, poids(gid));
                        if (charge + p > podsLibres) break;
                        charge += p;
                        butin[gid] = butin.TryGetValue(gid, out int q) ? q + 1 : 1;
                    }
                }
            }
            return butin;
        }

        /// <summary>La part des kamas d'un gagnant qui va au percepteur (arrondie à l'entier inférieur).</summary>
        public static long PartDesKamas(long kamas, int pourcent)
            => kamas <= 0 || pourcent <= 0 ? 0 : kamas * Math.Min(100, pourcent) / 100;

        /// <summary>Les pods que porte ce butin.</summary>
        public static int Charge(IReadOnlyDictionary<int, int> objets, Func<int, int> poids)
            => objets.Sum(kv => Math.Max(0, poids(kv.Key)) * kv.Value);

        /// <summary>Le percepteur qui collecte ce combat, s'il y en a un (combat contre des monstres, hors donjon).</summary>
        internal static Percepteur? DuCombat(FightInstance fight)
        {
            if (fight == null || !fight.Reglas.ReparteBotin || fight.Reglas.PagaElKoliseo
                || fight.Reglas == FightRules.AreneDAmes) return null;
            if (fight.RoleplayMapId == 0 || DungeonManager.IsRoom(fight.RoleplayMapId)) return null;
            if (!ReglagesPercepteurs.EstActif()) return null;
            int sousZone = DatabaseManager.SubAreaOfMap(fight.RoleplayMapId);
            return MagasinPercepteurs.SurCarte(fight.RoleplayMapId) ?? MagasinPercepteurs.DansSousZone(sousZone);
        }

        // ─── Les accroches du combat ────────────────────────────────────────────────────────────

        private static readonly Dictionary<int, int> _types = new();
        private static readonly object _verrouTypes = new();

        internal static int TypeDe(int gid)
        {
            lock (_verrouTypes) if (_types.TryGetValue(gid, out int t)) return t;
            int type = 0;
            try
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT Type FROM ItemTemplates WHERE Id = $g;";
                q.Parameters.AddWithValue("$g", gid);
                type = Convert.ToInt32(q.ExecuteScalar() ?? 0);
            }
            catch (Exception ex) { Program.LogDebug($"[Percepteurs] Type de l'objet {gid} : {ex.Message}"); }
            lock (_verrouTypes) _types[gid] = type;
            return type;
        }

        /// <summary>Fin d'un combat : le tirage du percepteur, une fois.</summary>
        internal static void SurFinDeCombat(FightInstance fight, bool azulGana)
        {
            if (!azulGana) return;
            var p = DuCombat(fight);
            if (p == null) return;
            var r = BoostsPercepteurs.PourLaGuilde(p.Guilde);   // D1b-221 : pods et prospection selon le niveau de la guilde

            var monstres = fight.Rojo.Where(m => m.IsMonster && !m.EsInvocado)
                                     .Select(m => new MonstreVaincu(m.MonsterId, m.GradeIndex, Dreams.IsBoss(m.MonsterId)))
                                     .ToList();
            if (monstres.Count == 0) return;

            var deja = MagasinPercepteurs.Objets(p.Id);
            int libres = Math.Max(0, r.Pods - Charge(deja, DatabaseManager.GetItemRealWeight));
            var taux = new ContexteTaux { Niveau = 200 };
            var ecartes = new SortedSet<string>(StringComparer.Ordinal);
            var butin = TirerButin(monstres,
                DatabaseManager.GetMonsterLoot,
                TypeDe,
                ClefsDesMonstres.EstUneClef,
                l => TirageButin.Chance(RegistreTaux.Actuel, l, taux, r.Prospection),
                () => Random.Shared.NextDouble() * 100.0,
                DatabaseManager.GetItemRealWeight,
                libres,
                (gid, pourquoi) => ecartes.Add($"{gid} ({pourquoi})"));
            if (ecartes.Count > 0)
                Console.WriteLine($"[Percepteurs] Combat #{fight.FightId} : le percepteur {p.Id} ne prend pas {string.Join(", ", ecartes)}."); 

            // L'XP du percepteur ne vient plus des monstres ici : elle est prise sur l'XP que les joueurs donnent
            // à leur guilde, au partage (PrendreXp, D1b-221, comme Dofus 2.x).
            long xp = 0;

            if (butin.Count == 0)
            {
                Program.LogDebug($"[Percepteurs] Combat #{fight.FightId} sur {fight.RoleplayMapId} : rien pour le percepteur {p.Id} ({libres} pods libres).");
                return;
            }
            MagasinPercepteurs.Ajouter(p.Id, butin, 0, xp);
            Console.WriteLine($"[Percepteurs] Combat #{fight.FightId} sur {fight.RoleplayMapId} : le percepteur {p.Id} (guilde {p.Guilde}) ramasse " +
                              $"{(butin.Count == 0 ? "aucun objet" : string.Join(", ", butin.Select(kv => $"{kv.Key}×{kv.Value}")))}{(xp > 0 ? $", {xp} XP" : "")}.");
        }

        /// <summary>
        /// La part du percepteur sur un don d'XP à la guilde (D1b-221, Dofus 2.x) : il prend
        /// <paramref name="pourcent"/> % de l'XP donnée (5 %), que la guilde du joueur ne reçoit donc pas, et
        /// en garde autant multiplié par sa sagesse (+1 % par point) pour sa propre guilde.
        /// </summary>
        public static (long Prise, long Gardee) PartXp(long donnee, int pourcent, int sagesse)
        {
            if (donnee <= 0 || pourcent <= 0) return (0, 0);
            long prise = donnee * Math.Min(100, pourcent) / 100;
            long gardee = prise * (100 + Math.Max(0, sagesse)) / 100;
            return (prise, gardee);
        }

        /// <summary>
        /// Le partage d'un gagnant qui donne de l'XP à sa guilde (appelé par <c>ServiceXpGuilde</c>) : le
        /// percepteur de la sous-zone prend sa part du don. Rend ce qui est pris (0 : pas de percepteur).
        /// </summary>
        internal static long PrendreXp(Handlers.Reparto reparto, long donnee)
        {
            if (reparto == null || !reparto.Gano || donnee <= 0) return 0;
            var p = DuCombat(reparto.Combate);
            if (p == null) return 0;
            var r = BoostsPercepteurs.PourLaGuilde(p.Guilde);
            var (prise, gardee) = PartXp(donnee, r.PartXpPourcent, r.Sagesse);
            if (prise <= 0) return 0;
            MagasinPercepteurs.Ajouter(p.Id, new Dictionary<int, int>(), 0, gardee);
            Console.WriteLine($"[Percepteurs] Combat #{reparto.Combate?.FightId} : le percepteur {p.Id} (guilde {p.Guilde}) prend {prise} XP sur le don du personnage {reparto.Personaje} et en garde {gardee} (sagesse {r.Sagesse}).");
            return prise;
        }

        /// <summary>Le partage d'un gagnant : la part des kamas du percepteur.</summary>
        internal static void SurPartage(Handlers.Reparto reparto)
        {
            if (!reparto.Gano || reparto.Kamas <= 0) return;
            var p = DuCombat(reparto.Combate);
            if (p == null) return;
            long part = PartDesKamas(reparto.Kamas, ReglagesPercepteurs.Actuelles().PartKamasPourcent);
            if (part <= 0) return;
            reparto.Kamas -= part;
            MagasinPercepteurs.Ajouter(p.Id, new Dictionary<int, int>(), part, 0);
            Console.WriteLine($"[Percepteurs] Combat #{reparto.Combate.FightId} : {part} kamas du personnage {reparto.Personaje} vont au percepteur {p.Id}.");
        }
    }
}
