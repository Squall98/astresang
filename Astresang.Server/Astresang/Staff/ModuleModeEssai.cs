using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Admin.StaffDuJeu;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// La commande <c>.essai [oui | non]</c> (étape D1a-83) et ce qui fait finir le mode à la sortie du monde. Le nom,
    /// les autres noms et les phrases sont dans <c>datos\textes_mode_essai.json</c> ; les valeurs, dans les réglages
    /// <c>essai.*</c>. Le droit est celui de faire gagner un combat (<c>combats.gagner</c>) : qui peut finir un
    /// combat peut aussi s'y rendre résistant.
    /// </summary>
    internal sealed class ModuleModeEssai : IFournitModules, IDeclareCommandes
    {
        public const string Droit = "combats.gagner";

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("ModeEssai",
                "mode essai du staff : beaucoup de PV, presque pas de dégâts, pour le bot testeur (D1a-83)",
                Demarrer);
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            Accroches.SortieDuMonde += s =>
            {
                if (s == null || !ModeEssai.Actif(s.CharacterId)) return;
                ModeEssai.Oublier(s.CharacterId);
                Console.WriteLine($"[Staff] Mode essai fini pour le personnage {s.CharacterId} (sortie du monde).");
            };
            Console.WriteLine($"[Staff] Mode essai prêt ({(ModeEssai.Ouvert ? "ouvert" : "coupé")} sur ce serveur).");
        }

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            string nom = TextesModeEssai.Get(TextesModeEssai.Nom);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(nom, nom, TextesModeEssai.LesAlias(), CommandHandler.CategorieServeur,
                    TextesModeEssai.Get(TextesModeEssai.Syntaxe), TextesModeEssai.Get(TextesModeEssai.Description),
                    false, ""),
                Droit,
                EssaiAsync);
        }

        internal static async Task EssaiAsync(ContexteCommande c)
        {
            string l = c.Langue;
            bool avant = ModeEssai.Actif(c.Personnage);
            if (ModuleStaffEnJeu.Choix(c.Arguments, avant) is not bool veut)
            {
                await c.Repondre(TextesModeEssai.GetEn(l, TextesModeEssai.Mauvais));
                return;
            }
            var refus = ModeEssai.Mettre(c.Compte, c.Personnage, veut);
            if (refus != ModeEssai.Refus.Aucun)
            {
                Console.WriteLine($"[Staff] Mode essai refusé au compte {c.Compte} ({refus}).");
                await c.Repondre(TextesModeEssai.GetEn(l, refus == ModeEssai.Refus.Coupe
                    ? TextesModeEssai.RefusCoupe : TextesModeEssai.RefusPasStaff));
                return;
            }
            Console.WriteLine($"[Staff] Mode essai {(veut ? "mis" : "retiré")} : personnage {c.Personnage} (compte {c.Compte}).");
            await c.Repondre(veut
                ? TextesModeEssai.GetEn(l, TextesModeEssai.Active, ReglagesServeur.Entier(ReglagesModeEssai.Pv),
                                        ReglagesServeur.Entier(ReglagesModeEssai.DegatsPourcent))
                : TextesModeEssai.GetEn(l, TextesModeEssai.Desactive));
            if (veut && ReglagesServeur.Booleen(ReglagesModeEssai.CritiqueForce))
                await c.Repondre(TextesModeEssai.GetEn(l, TextesModeEssai.Critique));
            if (veut != avant && EnCombat(c.Personnage)) await c.Repondre(TextesModeEssai.GetEn(l, TextesModeEssai.EnCombat));
        }

        private static bool EnCombat(long personnage)
        {
            try { return SessionRegistry.FindByCharacter(personnage)?.State.FightId is > 0; }
            catch (Exception) { return false; }
        }
    }
}
