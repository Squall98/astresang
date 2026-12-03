using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Droits
{
    /// <summary>
    /// Le registre des commandes du jeu : le droit que demande chacune. Une commande ajoutée sans ligne
    /// ici demande <see cref="ParDefaut"/>, qui est le côté sûr pour se tromper : l'oubli ferme, il n'ouvre pas.
    ///
    /// Le droit de la console ne remplace jamais celui du geste : ici, c'est toujours le droit du geste.
    ///
    /// Depuis D1b-02, une nouvelle commande déclare son droit avec elle, dans son module
    /// (<see cref="Astresang.Commun.RegistreCommandesJeu"/>) : ce registre le lit, sans nouvelle ligne ici.
    /// </summary>
    public static class RegistreCommandes
    {
        public const string ParDefaut = "console.diagnostic";

        /// <summary>Null : ouverte à tous.</summary>
        private static readonly Dictionary<string, string?> Table = new(StringComparer.OrdinalIgnoreCase)
        {
            [".gremio"] = null,

            [".teleport"] = "deplacements.soi",
            [".relative"] = "deplacements.soi",

            [".level"] = "progression.modifier",
            [".oficio"] = "progression.modifier",
            [".oficios"] = "progression.modifier",
            [".receta"] = "progression.modifier",
            [".sueno"] = "progression.modifier",
            [".sueño"] = "progression.modifier",
            [".dream"] = "progression.modifier",
            [".reve"] = "progression.modifier",

            [".size"] = "apparence.modifier",
            [".shop"] = "objets.donner_courant",
            [".itemset"] = "objets.donner_rare",
            [".forjadios"] = "objets.modifier",
            [".forgegod"] = "objets.modifier",
            [".forgedieu"] = "objets.modifier",

            [".raid"] = "monstres.poser",
            [".packets"] = ParDefaut,

            [".reglage"] = "serveur.regler",
            [".reglages"] = "serveur.regler",
            [".réglage"] = "serveur.regler",
            [".réglages"] = "serveur.regler",
            [".redemarrage"] = "serveur.piloter",
            [".redémarrage"] = "serveur.piloter",
            [".reboot"] = "serveur.piloter",

            [".garder"] = "combats.observer",
            [".combats"] = "combats.observer",
            [".combat"] = "combats.observer",
            [".observer"] = "combats.observer",
            [".gagner"] = "combats.gagner",
            [".annuler"] = "combats.annuler",
        };

        /// <summary>Si le registre a une ligne pour cette commande : les tests vérifient qu'aucune n'est oubliée.</summary>
        public static bool Connait(string commande) => Table.ContainsKey(commande) || Ajouts.Commun.RegistreCommandesJeu.Connait(commande) || commande.Equals(".kamas", StringComparison.OrdinalIgnoreCase) || commande.Equals(".item", StringComparison.OrdinalIgnoreCase);

        /// <summary>Le droit que demande cette commande écrite ainsi. Null : ouverte à tous.</summary>
        public static string? Droit(string commande, string arguments, long compte = 0)
        {
            string[] morceaux = (arguments ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            switch (commande.ToLowerInvariant())
            {
                case ".kamas":
                    return DroitKamas(morceaux.FirstOrDefault(), compte);
                case ".item":
                    return DroitObjet(morceaux);
                case ".combats" or ".combat" when morceaux.FirstOrDefault()?.Equals("purge", StringComparison.OrdinalIgnoreCase) == true:
                    return "serveur.regler";
            }
            if (Table.TryGetValue(commande, out string? droit)) return droit;
            // Une commande inscrite par son module porte son droit avec elle (étape D1b-02).
            string? inscrit = Ajouts.Commun.RegistreCommandesJeu.Droit(commande, out bool estInscrite);
            return estInscrite ? inscrit : ParDefaut;
        }

        /// <summary>Annuler un redémarrage annoncé ne peut pas attendre un deuxième membre du staff, comme depuis le panel.</summary>
        public static bool SansDeuxieme(string commande, string arguments)
            => Droit(commande, arguments) == "serveur.piloter"
               && (arguments ?? "").TrimStart().StartsWith("annuler", StringComparison.OrdinalIgnoreCase);

        /// <summary>Une petite somme, dans la limite du jour ; tout le reste (un retrait compris) est une grosse somme.</summary>
        private static string DroitKamas(string? montant, long compte)
        {
            const string petite = "monnaies.donner", grosse = "monnaies.grosse_somme";
            if (!long.TryParse(montant, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) return petite;
            if (n <= 0 || n > ReglagesServeur.Entier(ReglagesDroits.DonKamasMax)) return grosse;
            var magasin = Autorisations.Magasin;
            if (magasin != null && compte > 0 && magasin.CumulDons(compte, Jour()) + n > ReglagesServeur.Entier(ReglagesDroits.DonKamasCumulJour)) return grosse;
            return petite;
        }

        /// <summary>Un objet de la liste des courants, en petite quantité ; tout le reste est un objet rare.</summary>
        private static string DroitObjet(string[] morceaux)
        {
            const string courant = "objets.donner_courant", rare = "objets.donner_rare";
            if (morceaux.Length == 0) return courant;
            long quantite = 1;
            if (morceaux.Length > 1 && !long.TryParse(morceaux[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out quantite)) return rare;
            bool connu = ReglagesServeur.Valeur(ReglagesDroits.ObjetsCourants)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(morceaux[0]);
            return connu && quantite is > 0 && quantite <= ReglagesServeur.Entier(ReglagesDroits.ObjetsCourantsQuantite) ? courant : rare;
        }

        /// <summary>Compte une petite somme dans la limite du jour, une fois la commande acceptée.</summary>
        public static void NoterDon(string commande, string arguments, string droit, long compte)
        {
            if (droit != "monnaies.donner" || !commande.Equals(".kamas", StringComparison.OrdinalIgnoreCase)) return;
            if (long.TryParse((arguments ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) && n > 0)
                Autorisations.Magasin?.AjouterAuCumul(compte, Jour(), n);
        }

        private static string Jour() => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
