using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Alignements
{
    /// <summary>
    /// Dons et titres d'alignement (étape D1b-277, lot AL3), lus dans les tables du client 3.6.10.11
    /// (<c>DonsEtTitres.Donnees.cs</c>, fabriqué) : le titre suit le camp et le grade, les dons suivent le rang d'ordre.
    /// Le client 3.6 n'a plus de message pour choisir ou améliorer un don : ils se montrent (<c>.ailes dons</c>), sans
    /// effet en jeu, comme les dons de l'officiel depuis Dofus 2.
    /// </summary>
    internal static partial class DonsEtTitres
    {
        /// <summary>Compteur pour les critères de succès (branchés par D1b-297).</summary>
        internal static int NombreDeDons => NomsDesDons.Count;

        /// <summary>
        /// La clé de texte du titre de ce camp à ce grade (grade 0 à 10, borné), et sa forme courte ; 0 pour un neutre
        /// ou un camp inconnu. Le grade 0 (aucun honneur) prend le premier titre du camp.
        /// </summary>
        internal static (int Nom, int Court) Titre(int camp, int grade)
        {
            if (camp <= 0 || !TitresDesCamps.TryGetValue(camp, out var t) || t.Noms.Length == 0) return (0, 0);
            int i = Math.Clamp(grade, 0, t.Noms.Length - 1);
            return (t.Noms[i], i < t.Courts.Length ? t.Courts[i] : 0);
        }

        /// <summary>Les dons de ce rang d'ordre (vide pour un rang sans dons : les rangs d'entrée 1 et 18).</summary>
        internal static IReadOnlyList<int> Dons(int rang)
            => DonsDesRangs.TryGetValue(rang, out var dons) ? dons : Array.Empty<int>();

        /// <summary>La clé de texte du nom d'un don ; 0 s'il n'existe pas.</summary>
        internal static int NomDuDon(int don) => NomsDesDons.GetValueOrDefault(don);

        /// <summary>La clé de texte du nom d'un rang d'ordre ; 0 s'il n'existe pas.</summary>
        internal static int NomDuRang(int rang) => Rangs.TryGetValue(rang, out var r) ? r.Nom : 0;

        /// <summary>Les lignes de <c>.ailes dons</c> : titre, rang, puis les dons (noms du client).</summary>
        internal static IEnumerable<string> Resume(EtatAlignement etat, int grade, string? langue, int maxDons = 40)
        {
            if (etat.Camp == 0)
            {
                yield return Texte(langue, "dons.neutre", "Neutre : ni titre ni dons d’alignement.");
                yield break;
            }
            var (titre, _) = Titre(etat.Camp, grade);
            yield return string.Format(Texte(langue, "dons.titre", "Titre : {0} (grade {1}). Rang : {2}."),
                Nom(titre, langue), grade, Nom(NomDuRang(etat.Rang), langue));
            var dons = Dons(etat.Rang);
            if (dons.Count == 0)
            {
                yield return Texte(langue, "dons.aucun", "Aucun don à ce rang : les dons viennent avec l’ordre choisi.");
                yield break;
            }
            yield return string.Format(Texte(langue, "dons.liste", "{0} don(s) à ce rang :"), dons.Count);
            foreach (var don in dons.Take(maxDons)) yield return "· " + Nom(NomDuDon(don), langue);
        }

        private static string Nom(int cle, string? langue)
        {
            if (cle == 0) return "—";
            string nom = TextesClient.Nom(cle, langue);
            return nom.Length > 0 ? nom : $"#{cle}";
        }

        private static string Texte(string? langue, string cle, string francais)
        {
            string t = HonneurEtAiles.Texte(langue ?? "fr", cle);
            return t == ".ailes [montrer|cacher]" ? francais : t;
        }
    }
}
