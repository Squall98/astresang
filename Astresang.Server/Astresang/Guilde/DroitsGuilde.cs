using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.CoffreGuilde;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Guilde
{
    /// <summary>
    /// Les droits des rangs de guilde (étape D1b-122), tels que le client 3.6.10.11 les décrit
    /// (<c>GuildRightsDataRoot</c>, relevés dans <c>developpement/D1b-122-…/essais/client-guilde.json</c>).
    /// Ceux du coffre sont dans <see cref="DroitsCoffre"/>.
    /// </summary>
    public static class DroitsGuilde
    {
        /// <summary>« Gérer les rangs et droits généraux inférieurs au mien ».</summary>
        public const int GererLesRangs = 1;
        /// <summary>« Gérer le coffre de guilde » : ses onglets, et qui y a droit.</summary>
        public const int GererLeCoffre = DroitsCoffre.GererLeCoffre;
        /// <summary>« Gérer le recrutement (annonce, type) ».</summary>
        public const int GererLeRecrutement = 5;
        /// <summary>« Gérer les candidatures et invitations ».</summary>
        public const int GererLesEntrees = 6;
        /// <summary>« Exclure un membre ».</summary>
        public const int Exclure = 13;
        /// <summary>« Gérer les notes des membres ».</summary>
        public const int GererLesNotes = 14;
        /// <summary>« Attribuer des rangs inférieurs au mien ».</summary>
        public const int AttribuerLesRangs = 26;
        /// <summary>« Gérer les achats ».</summary>
        public const int GererLesAchats = 38;

        /// <summary>Les droits qui se règlent avec « Gérer le coffre » et non avec « Gérer les rangs ».</summary>
        public static bool EstDuCoffre(int droit)
        {
            if (droit == DroitsCoffre.NomDansLeJournal) return true;
            for (int o = 1; o <= DroitsCoffre.NombreOnglets; o++)
            {
                var d = DroitsCoffre.De(o);
                if (droit == d.Consulter || droit == d.Deposer || droit == d.Retirer) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// La place d'un membre dans la hiérarchie de sa guilde : ce qu'il peut faire, et sur qui.
    /// </summary>
    /// <remarks>
    /// La règle officielle (devblog « coffre de guilde, journal, notes, droits et rangs ») : le maître
    /// de guilde a tous les droits ; les autres n'agissent que sur les rangs inférieurs au leur, avec le
    /// droit voulu ; une note se change soi-même, celle d'un autre avec le droit des notes, quel que
    /// soit son rang ; seul le maître donne sa place.
    ///
    /// Rien ici ne lit la base : tout se juge sur les rangs donnés, pour se tester seul.
    /// </remarks>
    public sealed class PlaceDansLaGuilde
    {
        private readonly IReadOnlyList<GuildStore.Rank> _rangs;
        private readonly HashSet<int> _droits;

        public PlaceDansLaGuilde(long personnage, int rang, IReadOnlyList<GuildStore.Rank> rangs)
        {
            Personnage = personnage;
            Rang = rang;
            _rangs = rangs;
            _droits = DroitsCoffre.Lire(rangs.FirstOrDefault(r => r.Id == rang)?.Rights);
        }

        public long Personnage { get; }
        public int Rang { get; }
        public bool Meneur => Rang == GuildStore.RankLeader;

        public bool A(int droit) => Meneur || _droits.Contains(droit) || OuvertATous(droit);

        /// <summary>
        /// Inviter, les candidatures (6) et les achats (38) : ouverts à tout membre tant que le réglage
        /// <c>guilde.entrees_et_achats_pour_tous</c> est à oui (comme avant les droits des rangs, rien n'est fermé).
        /// </summary>
        private static bool OuvertATous(int droit)
            => (droit == DroitsGuilde.GererLesEntrees || droit == DroitsGuilde.GererLesAchats)
               && ReglagesGuilde.EntreesEtAchatsPourTous();

        /// <summary>L'ordre d'un rang (0 = le plus haut) ; un rang inconnu est tout en bas.</summary>
        public int Ordre(int rang)
        {
            if (rang == GuildStore.RankLeader) return -1;
            foreach (var r in _rangs) if (r.Id == rang) return r.Order;
            return int.MaxValue;
        }

        /// <summary>Ce rang est-il strictement en dessous du mien ?</summary>
        public bool AuDessus(int rang) => Ordre(Rang) < Ordre(rang);

        public bool PeutExclure(GuildStore.Member cible)
            => cible.CharacterId != Personnage && cible.Rank != GuildStore.RankLeader
               && A(DroitsGuilde.Exclure) && AuDessus(cible.Rank);

        public bool PeutNoter(long cible) => cible == Personnage || A(DroitsGuilde.GererLesNotes);

        /// <summary>Donner ce rang à ce membre ; le rang de maître, seul le maître le donne.</summary>
        public bool PeutAttribuer(GuildStore.Member cible, int rang)
        {
            if (cible.CharacterId == Personnage || cible.Rank == GuildStore.RankLeader) return false;
            if (!_rangs.Any(r => r.Id == rang)) return false;
            if (Meneur) return true;
            return rang != GuildStore.RankLeader && A(DroitsGuilde.AttribuerLesRangs) && AuDessus(cible.Rank) && AuDessus(rang);
        }

        /// <summary>Nom, icône, place d'un rang : le maître les siens aussi, un autre seulement plus bas.</summary>
        public bool PeutModifier(int rang)
            => Meneur || (A(DroitsGuilde.GererLesRangs) && AuDessus(rang));

        /// <summary>
        /// Passer un rang de <paramref name="avant"/> à <paramref name="apres"/> droits. Chaque droit changé
        /// demande « Gérer le coffre » (droits du coffre) ou « Gérer les rangs » (les autres). On ne donne pas
        /// non plus un droit qu'on n'a pas : sans cela un officier s'ouvrirait tout par un second personnage.
        /// </summary>
        public bool PeutChangerLesDroits(int rang, byte[]? avant, byte[]? apres)
        {
            var a = DroitsCoffre.Lire(avant);
            var b = DroitsCoffre.Lire(apres);
            if (a.SetEquals(b)) return true;
            if (rang == GuildStore.RankLeader) return false;
            if (Meneur) return true;
            if (!AuDessus(rang)) return false;
            foreach (int d in b.Except(a))
                if (!A(d)) return false;
            foreach (int d in a.Except(b).Concat(b.Except(a)))
                if (!A(DroitsGuilde.EstDuCoffre(d) ? DroitsGuilde.GererLeCoffre : DroitsGuilde.GererLesRangs)) return false;
            return true;
        }

        /// <summary>
        /// La place d'un rang qu'on crée ou qu'on déplace, ramenée là où l'on a le droit de le mettre :
        /// sous soi, jamais avant le maître, jamais après « À l'essai ».
        /// </summary>
        public int Borner(int ordre)
        {
            int plusHaut = Meneur ? 1 : Math.Max(1, Ordre(Rang) + 1);
            var essai = _rangs.FirstOrDefault(r => r.Id == GuildStore.RankNewcomer);
            int plusBas = Math.Max(plusHaut, essai?.Order ?? _rangs.Count);
            return Math.Clamp(ordre, plusHaut, plusBas);
        }

        /// <summary>
        /// Un nouvel ordre des rangs (jcu) : la suite des n° du plus haut au plus bas. Le maître reste
        /// premier, « À l'essai » dernier, et un officier ne déplace que les rangs sous le sien.
        /// </summary>
        public bool PeutReordonner(IReadOnlyList<int> suite)
        {
            if (!A(DroitsGuilde.GererLesRangs)) return false;
            if (suite.Count != _rangs.Count || suite.Distinct().Count() != suite.Count) return false;
            if (suite.Any(id => _rangs.All(r => r.Id != id))) return false;
            if (suite[0] != GuildStore.RankLeader) return false;
            if (suite.Contains(GuildStore.RankNewcomer) && suite[^1] != GuildStore.RankNewcomer) return false;
            if (Meneur) return true;

            var actuelle = _rangs.OrderBy(r => r.Id == GuildStore.RankLeader ? -1 : r.Order).ThenBy(r => r.Id).Select(r => r.Id).ToList();
            for (int i = 0; i < actuelle.Count; i++)
                if (!AuDessus(actuelle[i]) && suite[i] != actuelle[i]) return false;
            return true;
        }
    }
}
