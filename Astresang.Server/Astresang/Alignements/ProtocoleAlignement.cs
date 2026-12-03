using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Alignements
{
    internal static class ProtocoleAlignement
    {
        // Client 3.6.10.11 : kub/2/9 (ldn → llp) et fiche de l'acteur (lim/1).
        // giq::bkjt convertit llp en eih, lu par AlignmentUi : niveau, camp, grade, honneur et état JcJ.
        internal const int CampNeutreClient = 2;

        /// <summary>f3 du bloc JcJ : 500 dans toutes les captures (personnage neuf comme ancien), sens inconnu ; gardé tel quel.</summary>
        private const int JcjF3DesCaptures = 500;

        /// <summary>
        /// D1b-277b : le client 3.6 ne dessine pas les ailes sur le personnage mais dans son infobulle (survol) :
        /// CharacterTooltipBuilder.ShowAlignmentOrOrnament → HasAlignment(eih) = camp client ≥ 3 et grade (f4) &gt; 0,
        /// puis ShowAlignmentWings prend l'image n° grade + (camp client − 3) × 10. Il ne regarde pas l'état JcJ :
        /// pour l'acteur vu sur la carte (<paramref name="pourActeur"/>), le grade n'est donc envoyé que ailes
        /// déployées, sinon « .ailes cacher » ne cacherait rien (choix supposé, comme l'ancien jeu). La fiche du
        /// personnage (kub) garde toujours son grade.
        /// </summary>
        internal static Pb Fiche(EtatAlignement etat, DonneesAlignement? data, int puissance = 1, bool pourActeur = false)
        {
            int campClient = etat.Camp + CampNeutreClient;
            var jcj = Pb.New().VarIfNotZero(1, etat.Honneur).VarIfNotZero(2, etat.Ailes ? 1 : 0).Var(3, JcjF3DesCaptures);
            int grade = etat.Camp == 0 || (pourActeur && !etat.Ailes) ? 0 : data?.Grade(etat.Honneur) ?? 0;
            return Pb.New().VarIfNotZero(1, etat.Niveau).Var(2, campClient).Msg(3, jcj)
                .VarIfNotZero(4, grade).VarIfNotZero(5, puissance);
        }

        internal static EtatAlignement EtatVisible(long personnage)
        {
            if (SessionContext.Actual?.CharacterId == personnage) return SessionContext.State.Alignement;
            return SessionRegistry.FindByCharacter(personnage)?.State.Alignement ?? EtatAlignement.Neutre;
        }
    }
}
