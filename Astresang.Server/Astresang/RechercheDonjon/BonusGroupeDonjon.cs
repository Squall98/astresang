using System.Collections.Concurrent;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>
    /// Le bonus de groupe en donjon (étape D1b-21, RF.42 qui remplace les +25 % / +50 % d'IV.19) :
    /// +10 % à deux, +20 % à quatre, rien à trois (comme Stasis), sur l'XP et le butin. C'est un bonus
    /// personnel : il compte dans le plafond de +50 % (S5.37) et se voit dans <c>.taux</c>.
    /// </summary>
    /// <remarks>
    /// Compté pour un joueur qui est dans une salle d'un donjon, avec les membres de son groupe qui
    /// sont dans une salle du même donjon (lui compris). Pour tous les groupes, file ou amis (IV.19),
    /// sauf si le réglage <c>recherche_donjon.bonus_amis</c> le réserve aux groupes venus par la file.
    /// </remarks>
    public static class BonusGroupeDonjon
    {
        public const string NomSource = "recherche de donjon (groupe)";

        /// <summary>Le donjon où chaque personnage a été amené par la file (pour <c>bonus_amis</c> = non).</summary>
        private static readonly ConcurrentDictionary<long, int> _venusParLaFile = new();

        public static void NoterVenuParLaFile(long personnage, int donjon) => _venusParLaFile[personnage] = donjon;

        /// <summary>Le bonus, en %, pour un nombre de joueurs du même groupe dans le donjon.</summary>
        public static int Pourcent(int joueurs, int duo, int trois, int equipe)
            => joueurs switch { 2 => duo, 3 => trois, >= 4 => equipe, _ => 0 };

        /// <summary>La source inscrite au registre des taux.</summary>
        public static SourceTaux Source()
            => new(NomSource, CoucheTaux.Personnel, (gain, contexte) =>
            {
                if (gain is not (GainTaux.Xp or GainTaux.Butin) || contexte.Personnage == 0) return 0m;
                var reglages = contexte.LesReglages;
                int n = JoueursDuGroupeDansLeDonjon(contexte.Personnage, reglages.Booleen("recherche_donjon.bonus_amis"));
                return Pourcent(n, (int)reglages.Entier("recherche_donjon.bonus_duo"),
                                (int)reglages.Entier("recherche_donjon.bonus_trois"),
                                (int)reglages.Entier("recherche_donjon.bonus_equipe"));
            });

        /// <summary>
        /// Combien de membres de son groupe (lui compris) sont dans une salle du donjon où il est ; 0
        /// s'il n'est pas dans un donjon, pas en groupe, ou (sans bonus pour les amis) pas venu par la file.
        /// </summary>
        public static int JoueursDuGroupeDansLeDonjon(long personnage, bool amisAussi)
        {
            var moi = SessionRegistry.FindByCharacter(personnage);
            var donjon = moi == null ? null : DungeonManager.OfRoom(moi.MapId);
            if (donjon == null) return 0;
            if (!amisAussi && (!_venusParLaFile.TryGetValue(personnage, out int venu) || venu != donjon.Id)) return 0;

            var groupe = Parties.Of(personnage);
            if (groupe == null || !Parties.IsInParty(personnage)) return 0;

            return Parties.MembersOf(groupe).Count(id =>
            {
                var s = SessionRegistry.FindByCharacter(id);
                return s != null && DungeonManager.OfRoom(s.MapId)?.Id == donjon.Id;
            });
        }
    }
}
