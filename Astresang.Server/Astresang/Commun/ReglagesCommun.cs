using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>Les réglages du socle commun (étape D1b-02).</summary>
    internal sealed class ReglagesCommun : IDeclareReglages
    {
        public const string ObjetsLiesCompte = "garde.objets_lies_compte";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(ObjetsLiesCompte, "Garde des transactions",
                "Objets d'Astresang liés au compte en plus de ceux du jeu (numéros séparés par des virgules ; les Osatons quand ils existeront). Ni échange, ni HDV, ni mode marchand ; la banque reste permise.", "");
        }
    }

    /// <summary>
    /// <c>.motif</c> (étape D1b-02) : le joueur lit en jeu ce qui pèse sur son compte (compte gelé et
    /// son motif, 24 h sans échange, gel d'une heure) et combien de temps il reste. Première commande
    /// du registre : elle déclare son droit (aucun) avec elle.
    /// </summary>
    internal sealed class CommandeMotif : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".motif", ".motif", [".restrictions"], CommandHandler.CategorieJoueurs, ".motif",
                    "Ce qui bloque son compte (échange, HDV, chat) et pour combien de temps encore, avec le motif du staff.", false, ""),
                null,
                TraiterAsync);
        }

        internal static async Task TraiterAsync(ContexteCommande c)
        {
            foreach (string ligne in Lignes(c.Compte, c.Langue, DateTime.UtcNow))
                await c.Repondre(ligne);
        }

        internal static IEnumerable<string> Lignes(long compte, string? langue, DateTime maintenant)
        {
            List<Restriction> actives;
            try { actives = Restrictions.Actuel?.Actives(compte) ?? new List<Restriction>(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Motif] Compte {compte} : {ex.Message}");
                return new[] { Restrictions.Texte(null, langue, maintenant) };
            }
            if (actives.Count == 0)
            {
                return new[]
                {
                    langue switch
                    {
                        "es" => "Tu cuenta no tiene ninguna restricción.",
                        "en" => "Your account has no restriction.",
                        _ => "Aucune restriction sur votre compte.",
                    },
                };
            }
            return actives.Select(r => Restrictions.Texte(r, langue, maintenant)).Distinct().ToList();
        }
    }
}
