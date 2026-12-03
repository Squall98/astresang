using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;

namespace Astresang.Server.Ajouts.Tutoriel
{
    /// <summary>
    /// Le bouton « Quitter le tutoriel » du jeu (TutorialUI.btn_leaveTutorial, après sa confirmation) :
    /// le jeu envoie <c>idt</c>, sans champ (relevé en jeu le 26/11/2026, étape D1b-217). Le serveur fait
    /// comme <c>.tutoriel passer</c> : Incarnam, le kit une seule fois, la phrase au chat.
    /// Pris seulement si le personnage est encore dans le tutoriel ; sinon <c>idt</c> suit son chemin
    /// d'avant (relevé sans réponse).
    /// </summary>
    internal sealed class RoutesTutoriel : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Idt, "tutoriel : bouton « Quitter le tutoriel »", QuitterAsync)
            { Prend = c => EstDansLeTutoriel(c.Session.CharacterId) };
        }

        internal static bool EstDansLeTutoriel(long personnage)
            => personnage > 0 && Tutoriel.Magasin.Lire(personnage)?.Etat == EtatTutoriel.EnCours;

        private static async Task QuitterAsync(ContexteMessage c)
        {
            string texte = await Tutoriel.SortirAsync(c.Session, EtatTutoriel.Quitte, "bouton « Quitter le tutoriel » du jeu");
            if (texte.Length > 0) await Tutoriel.DireAsync(c.Session, texte);
        }
    }
}
