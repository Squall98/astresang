using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// Le placement du staff (étape D1a-86) : un membre du staff pose un combattant de son combat sur une case libre de
    /// la carte de combat, comme une téléportation (le jeu voit le combattant changer de case), pour que le bot testeur
    /// prépare une situation précise (deux Corbacs collés avant le tour de celui qui désenvoûte, son propre personnage
    /// sur une case donnée…).
    ///
    /// Garde-fous (ceux du mode essai, <see cref="ModeEssai.Peut"/>) : refusé si le réglage
    /// <see cref="ReglagesModeEssai.Ouvert"/> est coupé (par défaut, et interdit en production) et hors staff ; refusé
    /// hors combat, hors de SON tour (la commande arrive par la connexion du joueur : pendant son tour, la boucle du
    /// combat l'attend, rien ne se croise avec le tour d'un monstre), pour une case hors de la carte, non marchable en
    /// combat ou déjà prise, et pour un combattant porté ou qui porte.
    ///
    /// Le déplacement lui-même (<c>FightHandler.PlacerParLeStaffAsync</c>) ne déclenche rien : ni piège, ni glyphe,
    /// ni réaction « téléporté » ; c'est une mise en place, pas un sort.
    /// </summary>
    public static class PlacementStaff
    {
        public enum Refus
        {
            Aucun, Coupe, PasStaff, PasEnCombat, PasTonTour, CombattantInconnu, CaseIllisible, HorsCarte, NonMarchable,
            Occupee, Porte,
        }

        /// <summary>
        /// Le combattant visé : un mot de <paramref name="motsMoi"/> pour son propre personnage, sinon un numéro de
        /// combattant du combat (ex. -1, ou un personnage), sinon un identifiant de monstre (ex. 2477, le premier vivant
        /// qui l'a). Seulement un combattant vivant.
        /// </summary>
        public static Fighter? Trouver(FightInstance combat, string vise, long personnage, IReadOnlyCollection<string> motsMoi)
        {
            if (combat == null) return null;
            string v = (vise ?? "").Trim();
            var vivants = combat.Todos.Where(f => f.IsAlive).ToList();
            if (motsMoi.Contains(v, StringComparer.OrdinalIgnoreCase)) return vivants.FirstOrDefault(f => f.Id == personnage);
            if (!long.TryParse(v, out long n)) return null;
            return vivants.FirstOrDefault(f => f.Id == n)
                ?? vivants.FirstOrDefault(f => f.IsMonster && f.MonsterId == n);
        }

        /// <summary>
        /// Contrôle la demande (ce que fait la commande avant de déplacer) : le refus, le combattant visé et la case.
        /// <paramref name="pisable"/> : si une case se marche en combat sur cette carte ; <paramref name="sonTour"/> :
        /// si c'est le tour du personnage (ou d'une invocation qu'il joue).
        /// </summary>
        public static (Refus Refus, Fighter? Combattant, int Case) Verifier(
            long compte, long personnage, FightInstance? combat, string vise, string caseTexte,
            IReadOnlyCollection<string> motsMoi, Func<FightInstance, int, bool> pisable,
            Func<FightInstance, long, bool> sonTour)
        {
            var garde = ModeEssai.Peut(compte);
            if (garde == ModeEssai.Refus.Coupe) return (Refus.Coupe, null, -1);
            if (garde != ModeEssai.Refus.Aucun) return (Refus.PasStaff, null, -1);
            if (combat == null) return (Refus.PasEnCombat, null, -1);
            if (!sonTour(combat, personnage)) return (Refus.PasTonTour, null, -1);

            var lui = Trouver(combat, vise, personnage, motsMoi);
            if (lui == null) return (Refus.CombattantInconnu, null, -1);
            if (!int.TryParse((caseTexte ?? "").Trim(), out int cellule)) return (Refus.CaseIllisible, lui, -1);
            if (!MapGeometry.IsValid(cellule)) return (Refus.HorsCarte, lui, cellule);
            if (!pisable(combat, cellule)) return (Refus.NonMarchable, lui, cellule);
            if (combat.Todos.Any(f => f.IsAlive && f.CellId == cellule)) return (Refus.Occupee, lui, cellule);
            if (lui.Carrying != 0 || lui.CarriedBy != 0) return (Refus.Porte, lui, cellule);
            return (Refus.Aucun, lui, cellule);
        }
    }
}
