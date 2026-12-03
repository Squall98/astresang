using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.OuvertureDuServeur
{
    /// <summary>Un nom réservé : pour un compte (son login), ou pour personne (le staff seul peut le prendre).</summary>
    public sealed record PseudoReserve(string Nom, string Pour);

    /// <summary>
    /// Les noms de personnages réservés (PA-OUVERTURE-09, gardé au tri) : « bloquer des noms de personnages
    /// pour des joueurs précis ». La liste est le réglage <c>ouverture.pseudos_reserves</c> : son historique
    /// et son retour arrière viennent avec. La comparaison ignore la casse et les accents, comme le jeu
    /// pour un nom déjà pris.
    /// </summary>
    public static class PseudosReserves
    {
        /// <summary>Un nom de personnage tel que le jeu les accepte, en plus large (accents permis ici, comparés sans).</summary>
        private static readonly Regex Nom = new(@"^[\p{L}][\p{L}\-]{1,19}$", RegexOptions.CultureInvariant);

        private static readonly Regex Login = new(@"^[A-Za-z0-9_.\-@]{1,64}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Remet la liste en forme (une entrée par ligne, sans doublon), ou null si une entrée ne va pas.
        /// Sert de vérification au réglage.
        /// </summary>
        public static string? Normaliser(string brute)
        {
            var vus = new HashSet<string>(StringComparer.Ordinal);
            var lignes = new List<string>();
            foreach (string morceau in (brute ?? "").Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string entree = morceau.Trim();
                if (entree.Length == 0) continue;
                string nom = entree, pour = "";
                int deux = entree.IndexOf(':');
                if (deux >= 0)
                {
                    nom = entree[..deux].Trim();
                    pour = entree[(deux + 1)..].Trim();
                    if (pour.Length > 0 && !Login.IsMatch(pour)) return null;
                }
                if (!Nom.IsMatch(nom)) return null;
                if (!vus.Add(Cle(nom))) continue;
                lignes.Add(pour.Length > 0 ? $"{nom}:{pour}" : nom);
            }
            return string.Join("\n", lignes);
        }

        /// <summary>La liste lue dans un texte déjà normalisé.</summary>
        public static List<PseudoReserve> Lire(string texte)
        {
            var liste = new List<PseudoReserve>();
            foreach (string ligne in (texte ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int deux = ligne.IndexOf(':');
                liste.Add(deux >= 0 ? new PseudoReserve(ligne[..deux], ligne[(deux + 1)..]) : new PseudoReserve(ligne, ""));
            }
            return liste;
        }

        /// <summary>La liste du serveur (réglage).</summary>
        public static List<PseudoReserve> Actuels()
        {
            try { return Lire(ReglagesServeur.Valeur(ReglagesOuverture.PseudosReserves)); }
            catch (Exception) { return new List<PseudoReserve>(); }
        }

        /// <summary>
        /// Pourquoi ce compte ne peut pas prendre ce nom, ou null s'il le peut. Le staff prend tout ; un nom
        /// réservé pour un login ne va qu'à ce compte.
        /// </summary>
        /// <param name="login">Le login du compte qui crée le personnage.</param>
        public static string? Refus(string nom, string login, bool staff, IReadOnlyList<PseudoReserve> liste)
        {
            if (staff || string.IsNullOrWhiteSpace(nom)) return null;
            string cle = Cle(nom);
            var r = liste.FirstOrDefault(p => Cle(p.Nom) == cle);
            if (r == null) return null;
            if (r.Pour.Length > 0 && string.Equals(r.Pour, login ?? "", StringComparison.OrdinalIgnoreCase)) return null;
            return r.Pour.Length > 0 ? $"le nom « {r.Nom} » est réservé à un autre joueur" : $"le nom « {r.Nom} » est réservé";
        }

        /// <summary>Le refus pour un compte du vrai serveur (login et staff lus dans la base), ou null.</summary>
        public static string? Refus(string nom, long compte)
        {
            var liste = Actuels();
            if (liste.Count == 0) return null;
            string login = "";
            try { login = Comptes.ServiceComptes.Actuel?.Magasin.ParId(compte)?.Login ?? ""; } catch (Exception) { }
            return Refus(nom, login, Ouverture.EstStaff(compte), liste);
        }

        /// <summary>Sans casse ni accents : « Élise » et « elise » sont le même nom.</summary>
        internal static string Cle(string nom)
        {
            string d = (nom ?? "").Trim().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }
    }
}
