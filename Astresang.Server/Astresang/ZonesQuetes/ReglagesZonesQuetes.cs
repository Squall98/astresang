using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.ZonesQuetes
{
    /// <summary>
    /// Les zones fermées par une quête, réglables zone par zone dans le panel, tout ouvert au départ
    /// [S4.28, VJ.14] (étape D1b-09).
    ///
    /// Une seule liste, écrite comme le client écrit ses conditions (l'évaluateur est
    /// <see cref="Astresang.World.Content.Criterion"/>) :
    ///
    ///   1234:Qf=489            la sous-zone 1234 tant que la quête 489 n'est pas finie
    ///   r45:Qf=489&amp;PL>59      toute la région 45 : quête 489 finie et niveau 60 au moins
    ///
    /// Les entrées se séparent par « ; ». Vide = tout ouvert (la valeur de départ).
    /// </summary>
    internal sealed class ReglagesZonesQuetes : IDeclareReglages
    {
        public const string Module = "Zones";
        public const string Liste = "zones.fermees";
        public const string Actif = "zones.fermees_actives";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(Liste, Module,
                "Zones fermées tant qu'une condition n'est pas remplie, séparées par « ; ». Une sous-zone : " +
                "« 1234:Qf=489 » (quête 489 finie) ; une région entière : « r45:Qf=489 ». Conditions comprises : " +
                "Qf (quête finie), Qa (en cours), Qo (objectif), PL (niveau), PO (objet), OA (succès), Pj (métier). " +
                "Vide = tout ouvert.", "") with
            {
                Verifier = VerrousDeZones.Normaliser,
                Attendu = "des entrées « sous-zone:condition » ou « r<région>:condition » séparées par « ; », " +
                          "avec des conditions comprises par le serveur (ex. 1234:Qf=489 ; r45:PL>59)",
            };

            yield return Reglage.OuiNon(Actif, Module,
                "Appliquer les zones fermées (non = tout ouvert, sans effacer la liste).", true);
        }
    }
}
