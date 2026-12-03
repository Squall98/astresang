using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;

namespace Astresang.Server.Admin.SignalementsDuJeu
{
    /// <summary>
    /// <c>.signaler &lt;personnage&gt; &lt;raison&gt;</c> (étape DP-22, S4.26) : la première porte des signalements, avant les
    /// boutons du mod (DL-05), et elle reste pour les essais. Ouverte à tous les joueurs ; les derniers messages du chat
    /// partent avec ; 3 par jour au plus. Le signalement arrive au même endroit que ceux du site et de Discord.
    /// </summary>
    internal sealed class CommandeSignaler : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".signaler", ".signaler", [".report"], CommandHandler.CategorieJoueurs, ".signaler <personnage> <raison>",
                    TextesSignalements.Get("fr", TextesSignalements.AideCommande),
                    false, ""),
                null,
                TraiterAsync);
        }

        internal static async Task TraiterAsync(ContexteCommande c)
        {
            string args = (c.Arguments ?? "").Trim();
            int espace = args.IndexOfAny(new[] { ' ', '\t' });
            if (args.Length == 0 || espace <= 0)
            {
                await c.Repondre(ServiceSignalements.Textes.Usage(c.Langue));
                return;
            }
            string cible = args[..espace].Trim();
            string raison = args[(espace + 1)..].Trim();

            string nom = "";
            long carte = 0;
            try
            {
                nom = GameState.CharacterName ?? "";
                carte = GameState.MapId;
            }
            catch (Exception) { /* hors d'une session de jeu (console, tests) : sans nom ni carte */ }

            var r = ServiceSignalements.Deposer(new DemandeSignalement(SourceSignalement.Jeu, LieuSignalement.Commande, c.Compte, c.Personnage,
                nom, cible, raison, carte), c.Langue);
            await c.Repondre(r.Message);
        }
    }
}
