using Astresang.Server.Ajouts.Expeditions;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Où revient un joueur vaincu par des monstres (étape D1a-20, S4.8) : l'entrée du donjon s'il y
    /// était, sinon son point de sauvegarde. Reprendre le donjon à la salle atteinte, c'est D1a-23.
    /// </summary>
    public static class RetourDefaite
    {
        /// <summary>Une carte et sa case ; carte 0 = il reste où il est.</summary>
        public readonly record struct Lieu(long Carte, int Case);

        /// <summary>
        /// Le lieu du retour pour ce combat. Un Songe décide lui-même (DreamHandler.AfterTheFight), et
        /// un duel, le Kolizéum ou un entraînement ne déplacent personne.
        /// </summary>
        public static Lieu Pour(FightInstance fight)
        {
            if (fight.Reglas == null || !fight.Reglas.ReparteBotin) return default;
            if (Dreams.IsDreamMap(fight.RoleplayMapId)) return default;

            var donjon = DungeonManager.OfRoom(fight.RoleplayMapId);
            if (donjon?.IsExpedition == true)
            {
                var hall = DialogueHomer.Monde.RetourSurDefaite(SessionContext.State.CharacterId, fight.RoleplayMapId);
                if (hall != null) return new Lieu(hall.Carte, TeleportHandler.RouteLanding(hall.Carte, hall.Arrivee));
                donjon = null;
            }
            string cle = fight.Reglas == FightRules.AreneDAmes
                ? Ajouts.Combat.AreneDAmes.CleRetour
                : donjon != null ? "defaite.retour_donjon" : "defaite.retour";
            string regle = Reglages.ReglagesServeur.Valeur(cle);

            var lieu = Choisir(regle, donjon?.EntranceMapId ?? 0, SessionContext.State.CarteSauvegarde,
                               SessionContext.State.CaseSauvegarde,
                               Reglages.ReglagesServeur.Entier("depart.carte"));

            // Une carte absente du monde (réglage mal écrit) : on ne l'y envoie pas.
            if (lieu.Carte == 0 || MapManager.GetMapInfo(lieu.Carte) == null) return default;

            return lieu.Case > 0 ? lieu : new Lieu(lieu.Carte, CaseDArrivee(lieu.Carte));
        }

        /// <summary>La règle seule, sans le monde autour. Case 0 : à choisir à l'arrivée.</summary>
        public static Lieu Choisir(string regle, long entreeDonjon, long carteSauvegarde, int caseSauvegarde,
                                   long carteDepart)
        {
            switch (regle)
            {
                case "sur_place":
                    return default;
                case "depart":
                    return new Lieu(carteDepart, 0);
                case "entree" when entreeDonjon != 0:
                    return new Lieu(entreeDonjon, 0);
                default:
                    // Pas encore de sauvegarde : il repart de la carte où il est né.
                    return carteSauvegarde != 0 ? new Lieu(carteSauvegarde, caseSauvegarde)
                                                : new Lieu(carteDepart, 0);
            }
        }

        /// <summary>À côté du zaap s'il y en a un, sinon au milieu de la carte.</summary>
        private static int CaseDArrivee(long carte)
        {
            var zaap = Interactives.ZaapOf(carte);
            return MapManager.GetNearestWalkableCell(carte, zaap.Id != 0 ? zaap.Cell : Handlers.TeleportHandler.MapCentre);
        }
    }
}
