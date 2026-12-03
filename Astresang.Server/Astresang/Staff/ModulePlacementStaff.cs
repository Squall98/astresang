using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// La commande <c>.placer &lt;combattant&gt; &lt;case&gt;</c> (étape D1a-86, <see cref="PlacementStaff"/>).
    /// Nom, autres noms et phrases : <c>datos\textes_mode_essai.json</c> (clés <c>placer.*</c>) ; même réglage et même
    /// droit que le mode essai (<see cref="ModuleModeEssai.Droit"/>).
    /// </summary>
    internal sealed class ModulePlacementStaff : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            string nom = TextesModeEssai.Get(TextesModeEssai.PlacerNom);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(nom, nom, TextesModeEssai.LesAlias(TextesModeEssai.PlacerAlias),
                    CommandHandler.CategorieServeur, TextesModeEssai.Get(TextesModeEssai.PlacerSyntaxe),
                    TextesModeEssai.Get(TextesModeEssai.PlacerDescription), false, ""),
                ModuleModeEssai.Droit,
                c => PlacerAsync(c, FightHandler.FightOf, FightHandler.PisablePourLeStaff, FightHandler.JoueCeTour,
                                 FightHandler.PlacerParLeStaffAsync));
        }

        /// <summary>
        /// La commande ; <paramref name="combatDe"/>, <paramref name="pisable"/>, <paramref name="sonTour"/> et
        /// <paramref name="deplacer"/> sont ceux du combat (les tests en donnent d'autres).
        /// </summary>
        internal static async Task PlacerAsync(ContexteCommande c, Func<long, FightInstance?> combatDe,
                                               Func<FightInstance, int, bool> pisable,
                                               Func<FightInstance, long, bool> sonTour,
                                               Func<FightInstance, Fighter, int, Task> deplacer)
        {
            string l = c.Langue;
            var mots = (c.Arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

            // Les garde-fous d'abord : un joueur sans droit n'apprend rien d'autre.
            var garde = ModeEssai.Peut(c.Compte);
            if (garde != ModeEssai.Refus.Aucun)
            {
                Console.WriteLine($"[Staff] Placement refusé au compte {c.Compte} ({garde}).");
                await c.Repondre(TextesModeEssai.GetEn(l, garde == ModeEssai.Refus.Coupe
                    ? TextesModeEssai.RefusCoupe : TextesModeEssai.RefusPasStaff));
                return;
            }
            if (mots.Length != 2)
            {
                await c.Repondre(TextesModeEssai.GetEn(l, TextesModeEssai.PlacerMauvais));
                return;
            }

            var combat = combatDe(c.Personnage);
            var (refus, qui, cellule) = PlacementStaff.Verifier(c.Compte, c.Personnage, combat, mots[0], mots[1],
                TextesModeEssai.Mots(TextesModeEssai.LancerMotsMoi), pisable, sonTour);
            if (refus != PlacementStaff.Refus.Aucun)
            {
                Console.WriteLine($"[Staff] Placement refusé au compte {c.Compte} ({refus}) : {c.Arguments}.");
                await c.Repondre(refus switch
                {
                    PlacementStaff.Refus.Coupe => TextesModeEssai.GetEn(l, TextesModeEssai.RefusCoupe),
                    PlacementStaff.Refus.PasStaff => TextesModeEssai.GetEn(l, TextesModeEssai.RefusPasStaff),
                    PlacementStaff.Refus.PasEnCombat => TextesModeEssai.GetEn(l, TextesModeEssai.LancerPasEnCombat),
                    PlacementStaff.Refus.PasTonTour => TextesModeEssai.GetEn(l, TextesModeEssai.PlacerPasTonTour),
                    PlacementStaff.Refus.CombattantInconnu => TextesModeEssai.GetEn(l, TextesModeEssai.LancerCibleInconnue, mots[0]),
                    PlacementStaff.Refus.CaseIllisible => TextesModeEssai.GetEn(l, TextesModeEssai.PlacerMauvais),
                    PlacementStaff.Refus.HorsCarte => TextesModeEssai.GetEn(l, TextesModeEssai.PlacerHorsCarte, mots[1]),
                    PlacementStaff.Refus.NonMarchable => TextesModeEssai.GetEn(l, TextesModeEssai.PlacerNonMarchable, cellule),
                    PlacementStaff.Refus.Occupee => TextesModeEssai.GetEn(l, TextesModeEssai.PlacerOccupee, cellule),
                    _ => TextesModeEssai.GetEn(l, TextesModeEssai.PlacerPorte, qui?.Name ?? mots[0]),
                });
                return;
            }

            int avant = qui!.CellId;
            await deplacer(combat!, qui, cellule);
            Console.WriteLine($"[Staff] Placement : le compte {c.Compte} pose {qui.Id} de la case {avant} à la case {cellule} " +
                              $"au combat {combat!.FightId}.");
            await c.Repondre(TextesModeEssai.GetEn(l, TextesModeEssai.PlacerFait, qui.Name, qui.Id, avant, cellule));
        }
    }
}
