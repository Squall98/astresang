using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ComptesDeJeu
{
    /// <summary>
    /// La création libre de personnages pour le haut du staff (étape D1b-204, suggestion du responsable aux
    /// vérifications finales) : le fondateur et les comptes d'un niveau au moins égal au réglage ne passent
    /// ni par la forme des noms du jeu, ni par les mots interdits, ni par les pseudos réservés, et leur limite
    /// de personnages est le plafond. Restent refusés : un nom vide, déjà pris, ou qui n'est pas fait de lettres
    /// (et de tirets), pour que le jeu sache l'afficher.
    /// </summary>
    internal sealed class ReglagesCreationLibre : IDeclareReglages
    {
        public const string Niveau = "personnages.creation_libre_niveau";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(Niveau, "Comptes de jeu",
                "Niveau de staff à partir duquel un compte crée ses personnages sans les règles des noms ni la limite " +
                "par compte (le fondateur toujours). 0 : personne, même pas le fondateur.",
                5, 0, 5);
        }
    }

    public static class CreationLibre
    {
        private static readonly Regex Lettres = new(@"^[\p{L}][\p{L}\-]{1,19}$", RegexOptions.CultureInvariant);

        /// <summary>Vrai si ce compte crée sans les règles, d'après le niveau réglé et le rôle lu dans la base.</summary>
        public static bool Pour(long compte)
        {
            if (compte <= 0) return false;
            long niveau = ReglagesServeur.Entier(ReglagesCreationLibre.Niveau);
            // Le niveau passe par la seule fonction du serveur (D1b-224, P2) : celui du rôle staff, sinon l'ancien rôle.
            int role = 0;
            try { role = Autorisations.Niveau(compte); } catch (Exception) { }
            return Pour(niveau, Autorisations.EstFondateur(compte), role);
        }

        internal static bool Pour(long niveau, bool fondateur, int role)
            => niveau > 0 && (fondateur || role >= niveau);

        /// <summary>Le seul contrôle de forme qui reste : 2 à 20 lettres ou tirets, sans espace autour.</summary>
        public static bool NomAffichable(string nom) => !string.IsNullOrEmpty(nom) && Lettres.IsMatch(nom);
    }
}
