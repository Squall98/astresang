using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.StaffDuJeu
{
    /// <summary>
    /// Le module du staff en jeu (étape DP-20) : ouvre la table des états dans <c>auth.db</c>, branche la règle
    /// « qui voit qui » du socle (un MJ invisible n'est vu que du staff), et prévient le MJ à son arrivée en jeu
    /// s'il est invisible ou si ses messages privés sont bloqués.
    /// </summary>
    internal sealed class ModuleStaffEnJeu : IFournitModules, IDeclareCommandes
    {
        public const string NomFiltre = "staff-invisible";

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("StaffEnJeu",
                "staff en jeu : marque [MJ], invisibilité, messages privés bloqués, noms interdits (DP-20)",
                Demarrer) { Apres = new[] { "Database" } };
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            try { StaffEnJeu.Ouvrir(Astresang.Launcher.Paths.AuthConnectionString); }
            catch (Exception ex) { Console.WriteLine($"[Staff] Table StaffEnJeu illisible : {ex.Message} (états en mémoire seulement)."); }
            Accroches.AjouterFiltreVisibilite(NomFiltre, StaffEnJeu.Voit);
            // Étape DP-41 : la marque et sa couleur pour le mod du jeu (patch MarqueStaff), relues à chaque demande.
            try { CanalMod.Publier(StaffEnJeu.SujetMod, StaffEnJeu.PourLeMod); }
            catch (Exception ex) { Console.WriteLine($"[Staff] Canal du mod : {ex.Message}"); }
            Accroches.EntreeDansLeMonde += s =>
            {
                var e = StaffEnJeu.Etat(s.AccountId);
                if (!(e.Invisible || e.MpBloques) || !StaffEnJeu.EstStaff(s.AccountId)) return;
                _ = Task.Run(async () =>
                {
                    try { await s.SendAsync(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn, ConnectionProtocol.BuildNotice(Rappel(e)))); }
                    catch (Exception ex) { Program.LogDebug($"[Staff] Rappel : {ex.Message}"); }
                });
            };
            Console.WriteLine("[Staff] Prêt : marque du staff, invisibilité, messages privés bloqués, noms interdits.");
        }

        internal static string Rappel(EtatStaff e)
            => e switch
            {
                { Invisible: true, MpBloques: true } => TextesStaffEnJeu.Get(TextesStaffEnJeu.RappelLesDeux),
                { Invisible: true } => TextesStaffEnJeu.Get(TextesStaffEnJeu.RappelInvisible),
                _ => TextesStaffEnJeu.Get(TextesStaffEnJeu.RappelMp),
            };

        // ─── Les commandes ──────────────────────────────────────────────────

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".invisible", ".invisible", [".invi"], CommandHandler.CategorieServeur, ".invisible [oui | non]",
                    "Staff : se rendre invisible des joueurs (le staff le voit encore) ; la marque reste quand on parle. Sans mot : bascule.",
                    false, ""),
                StaffEnJeu.DroitInvisible,
                InvisibleAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".bloquermp", ".bloquermp", [".mpbloques"], CommandHandler.CategorieServeur, ".bloquermp [oui | non]",
                    "Staff : refuser les messages privés (sauf de qui on vient d'écrire, 30 min). Sans mot : bascule.",
                    false, ""),
                StaffEnJeu.DroitBloquerMp,
                BloquerMpAsync);
        }

        /// <summary>« oui », « non », ou rien (bascule) ; null si le mot ne veut rien dire.</summary>
        internal static bool? Choix(string? arguments, bool actuel)
        {
            string a = (arguments ?? "").Trim().ToLowerInvariant();
            return a switch
            {
                "" => !actuel,
                "oui" or "on" or "si" or "sí" or "yes" or "1" => true,
                "non" or "off" or "no" or "0" => false,
                _ => null,
            };
        }

        internal static async Task InvisibleAsync(ContexteCommande c)
        {
            var avant = StaffEnJeu.Etat(c.Compte);
            if (Choix(c.Arguments, avant.Invisible) is not bool veut)
            {
                await c.Repondre(TextesStaffEnJeu.Get(TextesStaffEnJeu.SyntaxeInvisible));
                return;
            }
            StaffEnJeu.Poser(c.Compte, avant with { Invisible = veut });
            int n = 0;
            if (SessionRegistry.FindByCharacter(c.Personnage) is { } lui) n = await StaffEnJeu.AnnoncerAsync(lui);
            int amis = await StaffEnJeu.PrevenirAmisAsync(c.Compte); // étape DP-41 : hors ligne (ou de retour) dans leur liste
            Console.WriteLine($"[Staff] Compte {c.Compte} : invisible {(veut ? "oui" : "non")} ({n} joueur(s) de la carte prévenus, {amis} ami(s) mis à jour).");
            await c.Repondre(TextesStaffEnJeu.Get(veut ? TextesStaffEnJeu.DevenuInvisible : TextesStaffEnJeu.DevenuVisible));
        }

        internal static async Task BloquerMpAsync(ContexteCommande c)
        {
            var avant = StaffEnJeu.Etat(c.Compte);
            if (Choix(c.Arguments, avant.MpBloques) is not bool veut)
            {
                await c.Repondre(TextesStaffEnJeu.Get(TextesStaffEnJeu.SyntaxeBloquerMp));
                return;
            }
            StaffEnJeu.Poser(c.Compte, avant with { MpBloques = veut });
            Console.WriteLine($"[Staff] Compte {c.Compte} : messages privés bloqués {(veut ? "oui" : "non")}.");
            await c.Repondre(TextesStaffEnJeu.Get(veut ? TextesStaffEnJeu.MpFermes : TextesStaffEnJeu.MpOuverts));
        }
    }
}
