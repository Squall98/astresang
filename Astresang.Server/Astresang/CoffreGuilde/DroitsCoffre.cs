using System;
using System.Collections.Generic;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Les droits du coffre de guilde (étape D1b-17), tels que le client les décrit
    /// (<c>GuildRightsDataRoot</c> et <c>GuildChestTabsDataRoot</c>, lus dans le client 3.6.10.11) :
    /// quatre onglets, chacun avec « Consulter », « Déposer » et « Retirer », donnés par rang dans la
    /// fenêtre des rangs de la guilde.
    ///
    ///   onglet 1 : consulter 8,  déposer 24, retirer 23
    ///   onglet 2 : consulter 31, déposer 30, retirer 29
    ///   onglet 3 : consulter 32, déposer 33, retirer 34
    ///   onglet 4 : consulter 35, déposer 36, retirer 37
    ///   2  : gérer le coffre (nom et icône des onglets)
    ///   25 : afficher le nom dans les transactions (journal du coffre)
    ///
    /// Le meneur a tous les droits (comme l'officiel : « le maître de guilde possède tous les droits »).
    /// Les droits d'un rang sont rangés comme le client les envoie : une liste d'entiers « packée »
    /// (varints à la suite), voir <c>GuildStore.Rank.Rights</c>.
    /// </summary>
    public static class DroitsCoffre
    {
        public const int NombreOnglets = 4;
        public const int GererLeCoffre = 2;
        public const int NomDansLeJournal = 25;

        /// <summary>Les trois droits d'un onglet (1 à 4).</summary>
        public readonly record struct DroitsOnglet(int Consulter, int Deposer, int Retirer);

        private static readonly DroitsOnglet[] Onglets =
        {
            new(8, 24, 23),
            new(31, 30, 29),
            new(32, 33, 34),
            new(35, 36, 37),
        };

        public static DroitsOnglet De(int onglet)
        {
            if (onglet < 1 || onglet > NombreOnglets) throw new ArgumentOutOfRangeException(nameof(onglet));
            return Onglets[onglet - 1];
        }

        /// <summary>Les droits d'un rang, lus dans sa liste packée (varints à la suite).</summary>
        public static HashSet<int> Lire(byte[]? packes)
        {
            var droits = new HashSet<int>();
            if (packes == null) return droits;
            int i = 0;
            while (i < packes.Length)
            {
                long v = 0; int decalage = 0;
                while (i < packes.Length)
                {
                    byte b = packes[i++];
                    v |= (long)(b & 0x7F) << decalage;
                    decalage += 7;
                    if (b < 0x80 || decalage > 63) break;
                }
                if (v > 0 && v <= int.MaxValue) droits.Add((int)v);
            }
            return droits;
        }

        /// <summary>Ce qu'un membre peut faire dans un coffre : par onglet, et gérer.</summary>
        public sealed class Acces
        {
            private readonly bool _meneur;
            private readonly HashSet<int> _droits;

            public Acces(bool meneur, IEnumerable<int> droits)
            {
                _meneur = meneur;
                _droits = new HashSet<int>(droits);
            }

            public static Acces Rien { get; } = new(false, Array.Empty<int>());

            private bool A(int droit) => _meneur || _droits.Contains(droit);

            public bool Consulter(int onglet) => onglet >= 1 && onglet <= NombreOnglets && A(De(onglet).Consulter);
            /// <summary>Déposer demande aussi de voir l'onglet.</summary>
            public bool Deposer(int onglet) => Consulter(onglet) && A(De(onglet).Deposer);
            /// <summary>Retirer demande aussi de voir l'onglet.</summary>
            public bool Retirer(int onglet) => Consulter(onglet) && A(De(onglet).Retirer);
            public bool Gerer => A(GererLeCoffre);
            public bool NomDansLeJournal => A(DroitsCoffre.NomDansLeJournal);

            /// <summary>Le premier onglet ouvert que ce membre peut voir (0 : aucun).</summary>
            public int PremierVisible(int ouverts)
            {
                for (int o = 1; o <= Math.Min(ouverts, NombreOnglets); o++)
                    if (Consulter(o)) return o;
                return 0;
            }
        }
    }
}
