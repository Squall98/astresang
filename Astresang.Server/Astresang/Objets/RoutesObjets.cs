using System.Collections.Generic;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// <c>iuu</c> (utiliser un objet), étape D1b-11 : la route sans condition. Les routes à condition
    /// (potion de percepteur, D1b-18) passent avant elle ; tout le reste vient ici.
    /// </summary>
    internal sealed class RoutesObjets : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ItemUseHandler.Message, "objets : utiliser un consommable (pain, potion, parchemin)",
                c => ItemUseHandler.UseAsync(c.Session, c.Stream, c.Payload));
            // Étape D1b-49 : « Utiliser plusieurs » (ivs { uid, quantité }).
            yield return new RouteMessage(ItemUseHandler.MessagePlusieurs, "objets : utiliser plusieurs exemplaires d'une pile",
                c => ItemUseHandler.UsePlusieursAsync(c.Session, c.Stream, c.Payload));
        }
    }

    /// <summary>Les réglages de l'usage des objets (étape D1b-11).</summary>
    internal sealed class ReglagesObjets : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ItemUseHandler.ReglageActif, "Objets",
                "Pain, potions et parchemins s'utilisent (double clic). Non : comme avant, rien ne se passe.", true);
            yield return Reglage.Nombre(ItemUseHandler.ReglagePlafond, "Objets",
                "Plafond des points additionnels donnés par les parchemins, dans chaque caractéristique (officiel : 100).", 100, 0, 101);
        }
    }
}
