using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.World.Content;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>Un monstre battu, tel que les objectifs le regardent.</summary>
    public readonly record struct MonstreBattu(int Id, int Niveau = 0, bool Boss = false);

    /// <summary>Ce qui vient d'arriver à un membre d'une guilde, et qui peut faire avancer une mission (étape D1b-282).</summary>
    public enum GenreFait { Combat, Objet, Quete, Songe, GardienAnomalie }

    /// <summary>
    /// Un fait de jeu, tel que les objectifs des missions le lisent (étape D1b-282) : un combat gagné, un objet obtenu, une
    /// quête finie, un palier de songe terminé, un gardien d'anomalie battu. Les champs qui ne servent pas restent à zéro.
    /// </summary>
    public sealed record FaitMission
    {
        public GenreFait Genre { get; init; } = GenreFait.Combat;
        public IReadOnlyList<MonstreBattu> Monstres { get; init; } = Array.Empty<MonstreBattu>();
        public long Carte { get; init; }
        public int SousZone { get; init; }
        public bool Donjon { get; init; }

        /// <summary>Sous anomalie (D1b-274 le dira par <see cref="AccrochesMissionsGuilde.AnomalieDe"/>), et le niveau du territoire.</summary>
        public bool SousAnomalie { get; init; }
        public int NiveauAnomalie { get; init; }

        /// <summary>Les états du joueur (critère <c>HS</c> : élixirs uchroniques 3383 à 3385…).</summary>
        public IReadOnlyCollection<int> Etats { get; init; } = Array.Empty<int>();

        public int Objet { get; init; }
        public int Quantite { get; init; }
        public int Quete { get; init; }

        /// <summary>Songes infinis : l'intensité, le dernier palier terminé, l'épreuve (sa graine) et si c'est la fin du rêve.</summary>
        public int SongeIntensite { get; init; }
        public int SongePalier { get; init; }
        public int SongeEpreuve { get; init; }
        public bool SongeFinal { get; init; }

        public static FaitMission Combat(IEnumerable<int> monstres, long carte, bool donjon)
            => new() { Monstres = monstres.Select(m => new MonstreBattu(m)).ToList(), Carte = carte, Donjon = donjon };
    }

    /// <summary>
    /// De combien un fait fait avancer un objectif de mission (étape D1b-282) : monstres, familles, monstres « sous anomalie »,
    /// gardiens, objets, quêtes, paliers de songe et épreuves, avec le critère d'activation du client
    /// (<c>PB</c>, <c>Mt</c>, <c>HS</c>, <c>Sc</c>, <c>Wv</c>…).
    /// </summary>
    /// <remarks>
    /// Critères lus : <c>PB</c> sous-zone du combat ; <c>Mt</c> boss (1) ou non (0), monstre par monstre (comme le butin,
    /// <see cref="Managers.ConditionsDuButin"/>) ; <c>HS</c> état du joueur ; <c>Sc</c> événement ouvert
    /// (<see cref="AccrochesMissionsGuilde.EvenementOuvert"/>) ; <c>Wv</c> combat final d'un songe. Les autres (<c>PO</c>,
    /// <c>SG</c>, <c>Sd</c>, <c>Pn</c>) sont « inconnus » et ne bloquent pas (choix fait seul).
    /// </remarks>
    public static class FaitsMissionsGuilde
    {
        /// <summary>Supercatégories du client.</summary>
        public const int Donjon = 1, Regulation = 2, Anomalie = 3, Songes = 4, Contrats = 5, Evenements = 6;

        /// <summary>Ce que l'objectif demande : sa quantité (au moins 1).</summary>
        public static int Cible(DonneesMissionsGuilde.Objectif o) => Math.Max(1, o.Quantite);

        /// <summary>Un objectif que le serveur sait suivre.</summary>
        public static bool Suivi(DonneesMissionsGuilde.Objectif o)
            => o.Monstre > 0 || o.MonstresFamille.Count > 0 || o.Objet > 0 || o.QuetesAFinir.Count > 0
               || o.Etage > 0 || o.Graine > 0 || o.Supercategorie == Anomalie;

        /// <summary>Le critère d'activation, pour ce fait (et ce monstre s'il y en a un).</summary>
        public static bool CritereOk(DonneesMissionsGuilde.Objectif o, FaitMission f, MonstreBattu? monstre, Func<int, bool> evenementOuvert)
        {
            if (string.IsNullOrWhiteSpace(o.Critere)) return true;
            return Criterion.Met(o.Critere, c => Repondre(c, o, f, monstre, evenementOuvert), unknownCounts: true);
        }

        internal static Answer Repondre(Condition c, DonneesMissionsGuilde.Objectif o, FaitMission f, MonstreBattu? monstre,
                                        Func<int, bool> evenementOuvert)
        {
            switch (c.Code)
            {
                case "PB":
                    // La sous-zone du combat (celle du donjon : « PB=82 » Cour du Bouftou Royal) ; la carte de l'objectif
                    // elle-même compte aussi (comme D1b-281 : salle de l'objectif).
                    if (o.Carte > 0 && f.Carte == o.Carte) return Answer.True;
                    return f.SousZone > 0 ? Criterion.Compare(c.Operator, f.SousZone, c.Value) : Answer.Unknown;
                case "Mt":
                    return monstre is MonstreBattu m ? Criterion.Compare(c.Operator, m.Boss ? 1 : 0, c.Value) : Answer.Unknown;
                case "HS":
                    {
                        bool a = f.Etats.Contains((int)c.Value);
                        return c.Operator switch { '=' => a ? Answer.True : Answer.False, '!' => a ? Answer.False : Answer.True, _ => Answer.Unknown };
                    }
                case "Sc":
                    {
                        bool ouvert = evenementOuvert((int)c.Value);
                        return c.Operator switch { '=' => ouvert ? Answer.True : Answer.False, '!' => ouvert ? Answer.False : Answer.True, _ => Answer.Unknown };
                    }
                case "Wv":
                    return f.Genre == GenreFait.Songe ? Criterion.Compare(c.Operator, f.SongeFinal ? 1 : 0, c.Value) : Answer.Unknown;
                default:
                    return Answer.Unknown;
            }
        }

        /// <summary>
        /// De combien ce fait fait avancer cet objectif (0 : pas du tout). La quantité est plafonnée plus tard, par l'appelant.
        /// </summary>
        public static int Avance(DonneesMissionsGuilde.Objectif o, FaitMission f, Func<int, bool>? evenementOuvert = null)
        {
            evenementOuvert ??= AccrochesMissionsGuilde.EvenementOuvert;
            bool anomalie = o.Supercategorie == Anomalie;
            switch (f.Genre)
            {
                case GenreFait.Combat:
                    {
                        if (o.Objet > 0 || o.QuetesAFinir.Count > 0 || o.Etage > 0 || o.Graine > 0) return 0;
                        if (anomalie && !f.SousAnomalie) return 0;
                        if (o.Monstre > 0)
                            return f.Monstres.Count(m => m.Id == o.Monstre && DansSonLieu(o, f) && CritereOk(o, f, m, evenementOuvert));
                        if (o.MonstresFamille.Count > 0)
                            return f.Monstres.Count(m => o.MonstresFamille.Contains(m.Id) && (!o.EnDonjon || f.Donjon)
                                                         && CritereOk(o, f, m, evenementOuvert));
                        if (!anomalie) return 0;
                        if (o.Quantite > 0)
                            // « Vaincre {0} monstres dans un territoire {1} ou + sous anomalie » : tous les monstres battus.
                            return f.NiveauAnomalie >= o.NiveauMin ? f.Monstres.Count(m => CritereOk(o, f, m, evenementOuvert)) : 0;
                        if (o.NiveauMin > 0)
                            // « Vaincre un gardien de donjon sous anomalie de niveau {0} ou + » : un boss de donjon.
                            return f.Donjon && f.Monstres.Any(m => m.Boss && Math.Max(m.Niveau, f.NiveauAnomalie) >= o.NiveauMin
                                                                   && CritereOk(o, f, m, evenementOuvert)) ? 1 : 0;
                        return 0;
                    }
                case GenreFait.GardienAnomalie:
                    // « Vaincre un gardien d'anomalie » : l'objectif d'anomalie sans monstre, sans quantité, sans niveau.
                    return anomalie && o.Monstre == 0 && o.MonstresFamille.Count == 0 && o.Objet == 0 && o.Quantite == 0
                           && o.NiveauMin == 0 && CritereOk(o, f, null, evenementOuvert) ? 1 : 0;
                case GenreFait.Objet:
                    if (o.Objet <= 0 || o.Objet != f.Objet || f.Quantite <= 0) return 0;
                    if (anomalie && !f.SousAnomalie) return 0;
                    return CritereOk(o, f, null, evenementOuvert) ? f.Quantite : 0;
                case GenreFait.Quete:
                    return o.QuetesAFinir.Contains(f.Quete) && CritereOk(o, f, null, evenementOuvert) ? 1 : 0;
                case GenreFait.Songe:
                    if (o.Graine > 0)
                        return f.SongeEpreuve == o.Graine && f.SongeFinal && CritereOk(o, f, null, evenementOuvert) ? 1 : 0;
                    if (o.Etage > 0)
                        return f.SongeIntensite >= Math.Max(1, o.Intensite) && f.SongePalier >= o.Etage ? 1 : 0;
                    return 0;
            }
            return 0;
        }

        /// <summary>Un monstre précis « dans son donjon » : une carte de donjon, ou la carte de l'objectif.</summary>
        private static bool DansSonLieu(DonneesMissionsGuilde.Objectif o, FaitMission f)
            => !o.EnDonjon || f.Donjon || (o.Carte > 0 && f.Carte == o.Carte);

        /// <summary>
        /// Les événements (<c>Sc=…</c>) qu'une mission demande : ceux de ses objectifs. Vide : la mission n'est liée à aucun
        /// événement connu (elle ne s'ouvre pas).
        /// </summary>
        public static IReadOnlyList<int> EvenementsDe(DonneesMissionsGuilde d, DonneesMissionsGuilde.Mission m)
            => m.Objectifs.Where(d.Objectifs.ContainsKey)
                .SelectMany(o => System.Text.RegularExpressions.Regex.Matches(d.Objectifs[o].Critere, @"Sc=(\d+)").Select(x => int.Parse(x.Groups[1].Value)))
                .Distinct().ToList();

        /// <summary>
        /// Une mission d'événement est ouverte si ses objectifs citent un événement et que leurs critères <c>Sc</c> sont
        /// vrais avec les événements ouverts (le reste du critère ne compte pas ici).
        /// </summary>
        public static bool MissionDEvenementOuverte(DonneesMissionsGuilde d, DonneesMissionsGuilde.Mission m, Func<int, bool> evenementOuvert)
        {
            if (m.Supercategorie != Evenements || EvenementsDe(d, m).Count == 0) return false;
            foreach (int id in m.Objectifs)
            {
                if (!d.Objectifs.TryGetValue(id, out var o)) continue;
                var r = Criterion.Evaluate(o.Critere, c => c.Code == "Sc"
                    ? (c.Operator == '=' ? (evenementOuvert((int)c.Value) ? Answer.True : Answer.False)
                       : c.Operator == '!' ? (evenementOuvert((int)c.Value) ? Answer.False : Answer.True) : Answer.Unknown)
                    : Answer.Unknown);
                if (r == Answer.False) return false;
            }
            return true;
        }
    }
}
