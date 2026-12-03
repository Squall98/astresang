using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Les objets qui font surgir un monstre à combattre (étape D1b-304) : effet 621 « Invoque » (Abragland 10664,
    /// Craqueloroche 10832, Viande d'aventurier 11498, Coffre Vorace endormi 11790) et 905 « Affronte » (Monstre Pain
    /// 10839, Monstre Brioche de Nowel 13617). DiceSide = le monstre, DiceNum = son grade (5 sur les six objets).
    /// </summary>
    /// <remarks>
    /// Supposée (web) : la Viande d'aventurier « fait surgir un Smilomouth affamé » dans sa forêt, l'objet sert une
    /// fois. Le combat s'ouvre sur la carte du joueur avec un groupe hors carte d'un seul monstre (comme le duel des
    /// invocations et le kanojedo), le groupe du joueur entre selon la règle habituelle. La zone vient des critères
    /// « PB=sous-zone » de l'objet (Abragland : forêt des Abraknydes…), lus ici seulement pour ces deux effets : le
    /// reste des objets garde la lecture d'avant (rien de fermé). Hors zone, en combat, en salle d'expédition sans
    /// contrat ou monstre inconnu : l'objet reste au sac (« Vous ne remplissez pas les conditions »).
    /// </remarks>
    internal sealed class EffetCombatObjet : IDeclareEffetsUsage
    {
        public const int Invoque = 621;
        public const int Affronte = 905;

        /// <summary>Pour les tests : le monstre existe-t-il ? (null : la table des monstres du serveur)</summary>
        internal static Func<int, bool>? MonstreConnuPourTests;

        /// <summary>Pour les tests : le combat n'est pas ouvert, seulement noté.</summary>
        internal static Action<int, int, long>? LancementPourTests;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return Effet(Invoque, "fait surgir un monstre à combattre");
            yield return Effet(Affronte, "lance un combat contre un monstre");
        }

        private static EffetUsage Effet(int effet, string role)
            => new(effet, role, (e, etat, t) => Prevoir(e, MonstreConnu), AppliquerAsync) { Preparer = Preparer };

        private static bool MonstreConnu(int monstre)
            => MonstreConnuPourTests?.Invoke(monstre) ?? MobSpawnManager.GetMonsterData(monstre) != null;

        /// <summary>Le monstre est connu : un combat à lancer ; sinon rien, l'objet reste.</summary>
        internal static Prevision Prevoir(Equipment.ItemEffect e, Func<int, bool> connu)
            => e.DiceSide > 0 && e.DiceSide <= int.MaxValue && connu((int)e.DiceSide)
                ? new Prevision(1) : Prevision.Rien(MessageJeu.PasLesConditions);

        /// <summary>Les sous-zones « PB=n » des critères (vide : partout).</summary>
        internal static HashSet<int> SousZones(string? criteres)
        {
            var zones = new HashSet<int>();
            if (string.IsNullOrEmpty(criteres)) return zones;
            foreach (Match m in Regex.Matches(criteres, @"(?<![A-Za-z])PB=(\d+)"))
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int z)) zones.Add(z);
            return zones;
        }

        /// <summary>Le joueur peut-il ouvrir ce combat ici ? null : oui.</summary>
        internal static MessageJeu? Refus(string? criteres, int sousZoneDuJoueur, bool enCombat)
        {
            if (enCombat) return MessageJeu.ImpossibleEnCombat;
            var zones = SousZones(criteres);
            return zones.Count == 0 || zones.Contains(sousZoneDuJoueur) ? null : MessageJeu.PasLesConditions;
        }

        private static MessageJeu? Preparer(ContexteUsage c, IReadOnlyList<Equipment.ItemEffect> effets)
        {
            var moi = SessionContext.State;
            int sousZone = MapManager.GetMapInfo(moi.MapId)?.SubAreaId ?? -1;
            var refus = Refus(ItemUseHandler.Criteres(c.Objet.Template), sousZone, moi.IsInFight || moi.FightId != 0);
            if (refus != null)
            {
                Console.WriteLine($"[Objets] Combat de l'objet {c.Objet.Template} refusé : sous-zone {sousZone}, critères « {ItemUseHandler.Criteres(c.Objet.Template)} ».");
                return refus;
            }
            if (LancementPourTests == null && !Expeditions.DialogueHomer.Monde.PeutCombattre(moi.CharacterId, moi.MapId))
                return MessageJeu.PasLesConditions;
            return null;
        }

        private static Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            int monstre = (int)e.DiceSide;
            int grade = (int)Math.Max(1, e.DiceNum);
            long carte = SessionContext.State.MapId;
            if (LancementPourTests != null)
            {
                LancementPourTests(monstre, grade, carte);
                return Task.CompletedTask;
            }
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (monstre, grade - 1) });
            if (groupe == null || c.Stream == null)
            {
                Console.WriteLine($"[Objets] Combat de l'objet {c.Objet.Template} : monstre {monstre} introuvable, pas de combat.");
                return Task.CompletedTask;
            }
            Console.WriteLine($"[Objets] Objet {c.Objet.Template} : combat contre le monstre {monstre} (grade {grade}) sur la carte {carte}.");
            var stream = c.Stream;
            var avant = c.ApresUsage;
            c.ApresUsage = async () =>
            {
                if (avant != null) await avant();
                await FightHandler.InitiateFightFromMobCollision(stream, groupe, carte);
            };
            return Task.CompletedTask;
        }
    }
}
