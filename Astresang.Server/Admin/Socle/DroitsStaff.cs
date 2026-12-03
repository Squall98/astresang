using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.Droits;

namespace Astresang.Server.Admin.Socle
{
    /// <summary>
    /// Les droits du staff, par leur nom : l'API et le panel ne parlent que de droits, jamais de rôles.
    /// Qui a quoi, c'est <see cref="Autorisations"/> ; ici, la matrice de départ selon le niveau de 1 à 5,
    /// quand la base des rôles n'est pas branchée.
    /// </summary>
    public static class DroitsStaff
    {
        public const string PanelAcceder = "panel.acceder";
        public const string JoueursConsulter = "joueurs.consulter";
        public const string ComptesConsulter = "comptes.consulter";
        public const string ComptesExpulser = "comptes.expulser";
        public const string SanctionsAppliquer = "sanctions.appliquer";
        public const string AnnoncesDiffuser = "annonces.diffuser";
        public const string JournauxLire = "journaux.lire";
        public const string ServeurPiloter = "serveur.piloter";
        public const string ServeurRegler = "serveur.regler";
        public const string SauvegardesGerer = "sauvegardes.gerer";
        public const string ConsoleDiagnostic = "console.diagnostic";
        public const string RolesGerer = "roles.gerer";
        public const string RolesAttribuer = "roles.attribuer";
        public const string ProgressionModifier = "progression.modifier";
        public const string ComptesModifier = "comptes.modifier";
        public const string ComptesSecurite = "comptes.securite";
        public const string ComptesRetirer2Fa = "comptes.retirer_2fa";
        public const string FoyersDeclarer = "foyers.declarer";

        /// <summary>Les 68 droits, dans l'ordre de la liste validée.</summary>
        public static readonly IReadOnlyList<string> Tous = MatriceDepart.Droits.Select(d => d.Id).ToList();

        private static readonly HashSet<string> Connus = new(Tous);

        public static bool Connu(string droit) => Connus.Contains(droit);

        /// <summary>Un droit inconnu n'est à personne : une faute de frappe ferme, elle n'ouvre pas.</summary>
        public static bool A(int niveau, string droit)
        {
            if (!Connus.Contains(droit) || MatriceDepart.DuNiveau(niveau) is not { } role) return false;
            return MatriceDepart.Coche(MatriceDepart.Droits.First(d => d.Id == droit), role);
        }

        public static IReadOnlyList<string> De(int niveau) => Tous.Where(d => A(niveau, d)).ToList();
    }
}
