using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>
    /// Les messages de l'ancienne chaîne de <c>GameNodeProxy</c> qu'on veut pouvoir couper à chaud (étape
    /// D1b-123, INV-172) : leur code et leur rôle. Ils y sont toujours traités ; ce qui les coupe et ce que
    /// lit alors le joueur est dans <c>content/admin/fonctions.json</c>, comme pour les autres routes.
    /// Un message qui gagne sa propre route s'enlève d'ici.
    /// </summary>
    internal sealed class RoutesAncienneChaine : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return Ancienne(Op.Kea, "achat PNJ : acheter");
            yield return Ancienne(Op.Lsm, "kolizéum : s'inscrire en groupe");
            yield return Ancienne(Op.Luy, "kolizéum : répondre à un combat trouvé");
            yield return Ancienne(Op.Lte, "kolizéum : revenir");
            yield return Ancienne(Op.Hph, "défi : défier un joueur");
            yield return Ancienne(Op.Hpu, "défi : répondre à un défi");
            yield return Ancienne(Op.Kew, "atelier : choisir une recette");
            yield return Ancienne(Op.Kdx, "atelier : combien en faire");
            yield return Ancienne(Op.Kep, "atelier : fabriquer");
            yield return Ancienne(Op.Kcj, "atelier : poser une rune");
            yield return Ancienne(Op.Kbj, "atelier : briser");
            yield return Ancienne(Op.Kbl, "atelier : proposer une commande");
            yield return Ancienne(Op.Kgi, "atelier : accepter une commande");
            yield return Ancienne(Op.Hjc, "zaap : voyager");
            yield return Ancienne(Op.Iyc, "songes : aller au Plan astral");
            yield return Ancienne(Op.Ixf, "songes : commencer un songe");
            yield return Ancienne(Op.Jbn, "havre-sac : entrer");
            yield return Ancienne(Op.Jkw, "boutique de guilde : acheter un oracle");
            yield return Ancienne(Op.Jky, "boutique de guilde : activer un oracle");
            yield return Ancienne(Op.Jlb, "boutique de guilde : contribuer");
        }

        private static readonly Dictionary<string, string> Roles
            = new RoutesAncienneChaine().Messages().ToDictionary(r => r.Type, r => r.Role, StringComparer.Ordinal);

        /// <summary>
        /// La coupure, à revérifier dans le handler (étape D1b-129b) : une trame dont le premier code est un autre
        /// n'est pas prise par l'aiguillage et arrive quand même au handler. Vrai : refusé et noté.
        /// </summary>
        internal static bool RefuserSiCoupee(string type)
        {
            if (!Roles.TryGetValue(type, out string? role) || Admin.OuvertureDuServeur.Fonctions.MessageSiCoupee(role) == null)
                return false;
            Securite.Controles.Triches.Refuser("Fonction coupée", $"{type} ({role}) hors de l'aiguillage");
            return true;
        }

        private static RouteMessage Ancienne(string type, string role)
            => new(type, role, _ => Task.CompletedTask) { AncienneChaine = true };
    }
}
