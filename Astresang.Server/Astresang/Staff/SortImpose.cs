using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// Le sort imposé du staff (étape D1a-84) : un membre du staff fait lancer à un monstre de son combat un sort
    /// précis de la propre liste de ce monstre, au grade du monstre, pour que le bot testeur prouve l'EFFET d'une
    /// mécanique de boss que l'IA ne lance pas en 15 rondes (Koulosse 25972, Blop Coco Royal 11749, Merkator 4009…).
    /// L'IA elle-même reste à juger par de vrais joueurs.
    ///
    /// Le sort part <b>au début du prochain tour du monstre</b>, par le même lancer que l'IA
    /// (<c>FightHandler.MonsterCastAsync</c>), puis le monstre joue son tour normal avec les PA qui restent. Pas tout
    /// de suite : le lancer d'un monstre vit dans le déroulé de SON tour (PA, sorts par tour et recharge comptés pour
    /// ce tour, « passe son tour » 1031 qui finirait le tour en cours — celui du joueur —, fin du combat vérifiée à la
    /// sortie du tour), alors que la commande arrive par la connexion du joueur, en même temps que la boucle du
    /// combat ; au tour du monstre, rien ne se croise.
    ///
    /// Garde-fous (les mêmes que le mode essai, <see cref="ModeEssai.Peut"/>) : refusée si le réglage
    /// <see cref="ReglagesModeEssai.Ouvert"/> est coupé (par défaut, et interdit en production) et hors staff ;
    /// refusée si le sort n'est pas dans la liste du monstre. Revérifié au moment du lancer (réglage recoupé, compte
    /// qui n'est plus staff : rien ne part). Un ordre par monstre ; il tombe à la fin du combat.
    /// </summary>
    public static class SortImpose
    {
        public enum Refus { Aucun, Coupe, PasStaff, PasEnCombat, MonstreInconnu, SortHorsListe, CibleInconnue }

        /// <summary>Un sort imposé, en attente du tour du monstre. <paramref name="Cible"/> 0 : la cible normale.</summary>
        public sealed record Ordre(long Combat, long Monstre, int Sort, int Grade, long Cible, long Compte, long Personnage);

        private static readonly ConcurrentDictionary<(long Combat, long Monstre), Ordre> EnAttente = new();

        /// <summary>
        /// Les sorts que ce monstre peut lancer, à son grade : ceux que pèse son IA
        /// (<see cref="FightHandler.TacticsOf"/> : sa liste, ou celle d'une invocation, avec un coût lisible).
        /// </summary>
        public static IReadOnlyList<MonsterTactics.Spell> SortsDe(Fighter monstre) => FightHandler.TacticsOf(monstre);

        /// <summary>
        /// Trouve le monstre visé : un numéro de combattant du combat (ex. -1), sinon un identifiant de monstre
        /// (ex. 670, le premier vivant qui l'a). Seulement un monstre vivant.
        /// </summary>
        public static Fighter? TrouverMonstre(FightInstance combat, string vise)
        {
            if (combat == null || !long.TryParse((vise ?? "").Trim(), out long n)) return null;
            var vivants = combat.Todos.Where(f => f.IsMonster && f.IsAlive).ToList();
            return vivants.FirstOrDefault(f => f.Id == n) ?? vivants.FirstOrDefault(f => f.MonsterId == n);
        }

        /// <summary>
        /// Prépare l'ordre (ce que fait la commande) ; refusé, rien n'est gardé. <paramref name="cible"/> : null ou
        /// vide pour la cible normale, un mot de <paramref name="motsMoi"/> pour soi, sinon un numéro de combattant.
        /// </summary>
        public static (Refus Refus, Ordre? Ordre, Fighter? Monstre) Demander(long compte, long personnage, FightInstance? combat,
                                                                           string monstre, int sort, string? cible,
                                                                           IReadOnlyCollection<string> motsMoi)
        {
            var garde = ModeEssai.Peut(compte);
            if (garde == ModeEssai.Refus.Coupe) return (Refus.Coupe, null, null);
            if (garde != ModeEssai.Refus.Aucun) return (Refus.PasStaff, null, null);
            if (combat == null) return (Refus.PasEnCombat, null, null);

            var lui = TrouverMonstre(combat, monstre);
            if (lui == null) return (Refus.MonstreInconnu, null, null);
            var leSort = SortsDe(lui).FirstOrDefault(s => s.Id == sort);
            if (leSort == null) return (Refus.SortHorsListe, null, lui);

            long visee = 0;
            string c = (cible ?? "").Trim();
            if (c.Length > 0)
            {
                if (motsMoi.Contains(c, StringComparer.OrdinalIgnoreCase)) visee = personnage;
                else if (!long.TryParse(c, out visee)) visee = long.MinValue;
                if (combat.Todos.FirstOrDefault(f => f.Id == visee && f.IsAlive) == null) return (Refus.CibleInconnue, null, lui);
            }

            var ordre = new Ordre(combat.FightId, lui.Id, leSort.Id, leSort.Grade, visee, compte, personnage);
            EnAttente[(combat.FightId, lui.Id)] = ordre;
            return (Refus.Aucun, ordre, lui);
        }

        /// <summary>Un ordre attend-il ce monstre ?</summary>
        public static bool Attend(long combat, long monstre) => EnAttente.ContainsKey((combat, monstre));

        /// <summary>
        /// Au début du tour du monstre : l'ordre qui l'attend (retiré), et le sort tel que son IA le pèse ; null s'il
        /// n'y en a pas, ou si les garde-fous ne le permettent plus (réglage recoupé, compte plus staff, sort plus
        /// dans sa liste).
        /// </summary>
        public static (Ordre Ordre, MonsterTactics.Spell Sort)? Prendre(FightInstance combat, Fighter monstre,
                                                                       IReadOnlyList<MonsterTactics.Spell> sorts)
        {
            if (combat == null || monstre == null || EnAttente.IsEmpty) return null;
            if (!EnAttente.TryRemove((combat.FightId, monstre.Id), out var ordre)) return null;
            var garde = ModeEssai.Peut(ordre.Compte);
            if (garde != ModeEssai.Refus.Aucun)
            {
                Program.LogDebug($"[Staff] Sort imposé {ordre.Sort} à {monstre.Id} abandonné : {garde} au moment du lancer.");
                return null;
            }
            var leSort = sorts.FirstOrDefault(s => s.Id == ordre.Sort);
            if (leSort == null)
            {
                Program.LogDebug($"[Staff] Sort imposé {ordre.Sort} à {monstre.Id} abandonné : il n'est plus dans sa liste.");
                return null;
            }
            return (ordre, leSort);
        }

        /// <summary>
        /// Qui et quelle case le sort vise : la cible dite si elle vit encore ; sinon celle que l'IA choisirait pour
        /// ce sort sans marcher ; sinon le monstre lui-même pour un sort à portée 0, et l'ennemi vivant le plus proche
        /// pour les autres (lui-même s'il n'y en a pas).
        /// </summary>
        public static (Fighter Cible, int Case) Viser(FightInstance combat, Fighter monstre, MonsterTactics.Spell sort,
                                                     long cible, MonsterTactics.Board? plateau)
        {
            if (cible != 0 && combat.Todos.FirstOrDefault(f => f.Id == cible && f.IsAlive) is { } dite)
                return (dite, dite.CellId);

            if (plateau != null)
            {
                try
                {
                    var choix = MonsterTactics.Next(plateau, monstre, new[] { sort });
                    if (choix != null && choix.Path.Count <= 1 && choix.Target != null) return (choix.Target, choix.TargetCell);
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Staff] Sort imposé : la cible de l'IA n'a pas pu être cherchée ({ex.Message}).");
                }
            }

            if (sort.MaxRange <= 0) return (monstre, monstre.CellId);
            var proche = combat.Todos.Where(f => f.IsAlive && f.TeamId != monstre.TeamId)
                               .OrderBy(f => MapGeometry.Distance(monstre.CellId, f.CellId))
                               .FirstOrDefault();
            return proche != null ? (proche, proche.CellId) : (monstre, monstre.CellId);
        }

        /// <summary>
        /// Le sort à lancer, payé avec ce que le monstre a : son coût s'il a les PA, sinon ce qui lui reste (le staff
        /// impose, le monstre ne passe pas sous zéro et finit son tour sans rien d'autre).
        /// </summary>
        public static MonsterTactics.Spell Paye(MonsterTactics.Spell sort, int pa)
        {
            int cout = Math.Clamp(sort.Cost, 0, Math.Max(0, pa));
            if (cout == sort.Cost) return sort;
            return new MonsterTactics.Spell
            {
                Id = sort.Id, Grade = sort.Grade, Cost = cout, MinRange = sort.MinRange, MaxRange = sort.MaxRange,
                NeedsLineOfSight = sort.NeedsLineOfSight, InLine = sort.InLine, PerTurn = sort.PerTurn,
                PerTarget = sort.PerTarget, EndsTurn = sort.EndsTurn, Armed = sort.Armed, Lasts = sort.Lasts,
            };
        }

        /// <summary>La fin d'un combat : ses ordres tombent.</summary>
        public static void OublierCombat(long combat)
        {
            foreach (var cle in EnAttente.Keys.Where(k => k.Combat == combat).ToList()) EnAttente.TryRemove(cle, out _);
        }

        /// <summary>Pour les tests : tout oublier.</summary>
        internal static void Vider() => EnAttente.Clear();
    }
}
