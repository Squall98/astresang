using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// La commande <c>.fairelancer &lt;monstre&gt; &lt;sort&gt; [cible | moi]</c> (étape D1a-84, <see cref="SortImpose"/>).
    /// Nom, autres noms et phrases : <c>datos\textes_mode_essai.json</c> (clés <c>lancer.*</c>) ; même réglage et même
    /// droit que le mode essai (<see cref="ModuleModeEssai.Droit"/>). Les ordres d'un combat tombent à sa fin.
    /// </summary>
    internal sealed class ModuleSortImpose : IFournitModules, IDeclareCommandes
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("SortImpose",
                "sort imposé du staff : un monstre du combat lance un sort précis de sa liste, pour le bot testeur (D1a-84)",
                Demarrer);
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            FightEvents.Acaba += (f, _) => SortImpose.OublierCombat(f.FightId);
            FightEvents.Anula += f => SortImpose.OublierCombat(f.FightId);
        }

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            string nom = TextesModeEssai.Get(TextesModeEssai.LancerNom);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(nom, nom, TextesModeEssai.LesAlias(TextesModeEssai.LancerAlias),
                    CommandHandler.CategorieServeur, TextesModeEssai.Get(TextesModeEssai.LancerSyntaxe),
                    TextesModeEssai.Get(TextesModeEssai.LancerDescription), false, ""),
                ModuleModeEssai.Droit,
                c => LancerAsync(c, FightHandler.FightOf));
        }

        /// <summary>La commande ; <paramref name="combatDe"/> trouve le combat du personnage (les tests en donnent un).</summary>
        internal static async Task LancerAsync(ContexteCommande c, Func<long, FightInstance?> combatDe)
        {
            string l = c.Langue;
            var mots = (c.Arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

            // Les garde-fous d'abord : un joueur sans droit n'apprend rien d'autre.
            var garde = ModeEssai.Peut(c.Compte);
            if (garde != ModeEssai.Refus.Aucun)
            {
                Console.WriteLine($"[Staff] Sort imposé refusé au compte {c.Compte} ({garde}).");
                await c.Repondre(TextesModeEssai.GetEn(l, garde == ModeEssai.Refus.Coupe
                    ? TextesModeEssai.RefusCoupe : TextesModeEssai.RefusPasStaff));
                return;
            }
            if (mots.Length < 2 || mots.Length > 3 || !int.TryParse(mots[1], out int sort))
            {
                await c.Repondre(TextesModeEssai.GetEn(l, TextesModeEssai.LancerMauvais));
                return;
            }

            var combat = combatDe(c.Personnage);
            string? cible = mots.Length == 3 ? mots[2] : null;
            var (refus, ordre, monstre) = SortImpose.Demander(c.Compte, c.Personnage, combat, mots[0], sort, cible,
                                                              TextesModeEssai.Mots(TextesModeEssai.LancerMotsMoi));
            if (refus != SortImpose.Refus.Aucun)
            {
                Console.WriteLine($"[Staff] Sort imposé refusé au compte {c.Compte} ({refus}) : {c.Arguments}.");
                await c.Repondre(refus switch
                {
                    SortImpose.Refus.Coupe => TextesModeEssai.GetEn(l, TextesModeEssai.RefusCoupe),
                    SortImpose.Refus.PasStaff => TextesModeEssai.GetEn(l, TextesModeEssai.RefusPasStaff),
                    SortImpose.Refus.PasEnCombat => TextesModeEssai.GetEn(l, TextesModeEssai.LancerPasEnCombat),
                    SortImpose.Refus.MonstreInconnu => TextesModeEssai.GetEn(l, TextesModeEssai.LancerMonstreInconnu, mots[0]),
                    SortImpose.Refus.SortHorsListe => TextesModeEssai.GetEn(l, TextesModeEssai.LancerHorsListe, sort,
                        monstre!.Name, monstre.Id, string.Join(", ", SortImpose.SortsDe(monstre).Select(s => s.Id))),
                    _ => TextesModeEssai.GetEn(l, TextesModeEssai.LancerCibleInconnue, cible ?? ""),
                });
                return;
            }

            string sur = ordre!.Cible == 0
                ? TextesModeEssai.GetEn(l, TextesModeEssai.LancerCibleNormale)
                : $"{combat!.Buscar(ordre.Cible)?.Name} ({ordre.Cible})";
            Console.WriteLine($"[Staff] Sort imposé : le compte {c.Compte} fait lancer {ordre.Sort} (grade {ordre.Grade}) à " +
                              $"{monstre!.Id} ({monstre.MonsterId}) au combat {ordre.Combat}, cible {(ordre.Cible == 0 ? "normale" : ordre.Cible)}.");
            await c.Repondre(TextesModeEssai.GetEn(l, TextesModeEssai.LancerImpose, ordre.Sort, monstre.Name, monstre.Id,
                                                   ordre.Grade, sur));
        }
    }
}
