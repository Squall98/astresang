using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Droits
{
    /// <summary>
    /// Qui a le droit de quoi : la seule question que le serveur pose, depuis le panel, le launcher et
    /// le jeu. On relit la base à chaque fois : retirer un rôle prend effet tout de suite.
    ///
    /// Le fondateur (le seul compte de <c>journal_staff.compte_fondateur</c>) a tout, toujours, et personne
    /// n'agit sur lui [S2.16, S2.23]. Les autres ont les
    /// cases de leur rôle, plus ou moins leurs exceptions. Un compte qui n'a pas encore reçu de rôle
    /// prend celui de son niveau (<see cref="MatriceDepart.DuNiveau"/>).
    /// </summary>
    public static class Autorisations
    {
        /// <summary>La base des rôles, ou null (outils, tests d'autres modules) : la matrice de départ s'applique alors.</summary>
        public static MagasinDroits? Magasin { get; private set; }

        internal static void Brancher(MagasinDroits? magasin) => Magasin = magasin;

        /// <summary>
        /// LE fondateur : le seul compte désigné par <c>journal_staff.compte_fondateur</c>. Ni l'ancien rôle de jeu 5,
        /// ni un rôle staff, ni le bot de test ne le deviennent (D1b-224, P2).
        /// </summary>
        public static bool EstFondateur(long compte) => compte > 0 && compte == ReglagesServeur.Entier(ReglagesJournalStaff.Fondateur);

        private static readonly HashSet<string> DuFondateurSeul =
            new(MatriceDepart.Droits.Where(d => d.FondateurSeul).Select(d => d.Id));

        /// <summary>
        /// Les droits « Fondateur seul » de la liste validée (réglages du serveur, base, sauvegardes…) : ni un rôle,
        /// ni une exception, ni le bot de test ne les donnent.
        /// </summary>
        public static bool ReserveAuFondateur(string droit) => DuFondateurSeul.Contains(droit);

        /// <summary>
        /// Le niveau de 1 à 5 d'un compte, la seule question « à partir du niveau N » du serveur : celui de son
        /// rôle staff s'il en a un, sinon l'ancien rôle de jeu (<c>Accounts.Role</c>) ; le fondateur est au plus haut.
        /// Le launcher et le mod ne lisent que lui, pour l'affichage : les droits, eux, passent par <see cref="A"/>.
        /// </summary>
        public static int Niveau(long compte)
        {
            if (compte <= 0) return Roles.Jugador;
            if (EstFondateur(compte)) return Roles.Administrador;
            var magasin = Magasin;
            if (magasin == null) return DatabaseManager.GetAccountRole(compte);
            if (!magasin.LireCompte(compte, out int niveau, out long? role)) return Roles.Jugador;
            if (role is long id && magasin.Role(id) is { } choisi) return Math.Clamp(choisi.Niveau, Roles.Jugador, Roles.Administrador);
            return Math.Clamp(niveau, Roles.Jugador, Roles.Administrador);
        }

        private static bool EstCompteTest(long compte)
            => Magasin is { } magasin ? magasin.EstCompteTest(compte) : DatabaseManager.IsTestAccount(compte);

        /// <summary>
        /// En développement seulement, un compte de test de niveau 5 passe sans deuxième membre du staff : c'est
        /// le bot testeur des étapes. Il n'a que les droits de son rôle (plus aucun « tout permis » : c'était P2),
        /// et rien de ce qui est réservé au fondateur. Ignoré en production, quoi que dise le réglage.
        /// </summary>
        private static bool BotDeTest(long compte)
            => ReglagesServeur.Actuel.Profil == Profil.Developpement
               && ReglagesServeur.Booleen(ReglagesDroits.TestToutPermis)
               && EstCompteTest(compte)
               && Roles.AlMenos(Niveau(compte), Roles.Administrador);

        /// <summary>Passe sans deuxième validation : le fondateur [S2.16, DV.177], et le bot de test.</summary>
        public static bool SansValidation(long compte) => EstFondateur(compte) || BotDeTest(compte);

        public static bool A(long compte, string droit)
        {
            if (compte <= 0 || !DroitsStaff.Connu(droit)) return false;
            if (EstFondateur(compte)) return true;
            if (ReserveAuFondateur(droit)) return false;

            var magasin = Magasin;
            if (magasin == null) return DroitsStaff.A(DatabaseManager.GetAccountRole(compte), droit);

            var exception = magasin.Exceptions(compte).FirstOrDefault(e => e.Droit == droit);
            if (exception != null) return exception.Accorde;
            return RoleDe(compte)?.Droits.Contains(droit) == true;
        }

        public static IReadOnlyList<string> De(long compte)
        {
            if (compte <= 0) return Array.Empty<string>();
            if (EstFondateur(compte)) return DroitsStaff.Tous;

            var magasin = Magasin;
            if (magasin == null) return DroitsStaff.De(DatabaseManager.GetAccountRole(compte)).Where(d => !ReserveAuFondateur(d)).ToList();

            var siens = new HashSet<string>(RoleDe(compte)?.Droits ?? new HashSet<string>());
            foreach (var e in magasin.Exceptions(compte))
            {
                if (e.Accorde) siens.Add(e.Droit);
                else siens.Remove(e.Droit);
            }
            return DroitsStaff.Tous.Where(d => siens.Contains(d) && !ReserveAuFondateur(d)).ToList();
        }

        /// <summary>Le rôle d'un compte, ou null pour un simple joueur.</summary>
        public static RoleStaff? RoleDe(long compte)
        {
            var magasin = Magasin;
            if (magasin == null || compte <= 0) return null;
            if (EstFondateur(compte)) return magasin.RoleParCle(MatriceDepart.Fondateur);
            if (!magasin.LireCompte(compte, out int niveau, out long? role)) return null;
            if (role is long id && magasin.Role(id) is { } choisi) return choisi;
            return MatriceDepart.DuNiveau(niveau) is { } depart ? magasin.RoleParCle(depart.Cle) : null;
        }

        /// <summary>Le nom à montrer pour le rôle d'un compte.</summary>
        public static string NomRole(long compte)
        {
            if (Magasin != null) return RoleDe(compte)?.Nom ?? "Joueur";
            int niveau = DatabaseManager.GetAccountRole(compte);
            return EstFondateur(compte) ? "Fondateur" : MatriceDepart.DuNiveau(niveau)?.Nom ?? "Joueur";
        }

        /// <summary>Sa place dans le staff : 0 pour un joueur.</summary>
        public static int Rang(long compte)
        {
            if (EstFondateur(compte)) return int.MaxValue;
            if (Magasin != null) return RoleDe(compte)?.Rang ?? 0;
            return MatriceDepart.DuNiveau(DatabaseManager.GetAccountRole(compte))?.Rang ?? 0;
        }

        /// <summary>
        /// Le staff sur le staff : seulement un rang au-dessus, et personne sur le fondateur [S2.23].
        /// Un joueur n'a pas de rang : tout le staff peut agir sur lui, selon ses droits.
        /// </summary>
        public static bool PeutAgirSur(long acteur, long cible)
        {
            if (cible <= 0) return true;
            if (EstFondateur(cible)) return EstFondateur(acteur);
            if (EstFondateur(acteur)) return true;
            int rangCible = Rang(cible);
            return rangCible == 0 ? acteur != cible : Rang(acteur) > rangCible;
        }

        /// <summary>
        /// Ceux qui ont le rôle de bêta-testeur ou le droit d'essayer : ce que la liste blanche lira
        /// (l'ouverture et la liste, c'est DP-17) [2.5].
        /// </summary>
        public static bool ListeBlanche(long compte) => A(compte, "beta.tester");
    }

    /// <summary>
    /// Les réglages des rôles et de leurs garde-fous. Les chiffres que le cahier laissait ouverts (MA.32)
    /// ont une valeur prudente ici, listée dans le bilan de DP-10.
    /// </summary>
    internal sealed class ReglagesDroits : IDeclareReglages
    {
        public const string TestToutPermis = "droits.test_tout_permis";
        public const string DonKamasMax = "droits.don_kamas_max";
        public const string DonKamasCumulJour = "droits.don_kamas_cumul_jour";
        public const string ObjetsCourants = "droits.objets_courants";
        public const string ObjetsCourantsQuantite = "droits.objets_courants_quantite";
        public const string ValidationHeures = "droits.validation_heures";
        public const string ValidationCommandeMinutes = "droits.validation_commande_minutes";
        public const string DeuxFaMinutes = "droits.2fa_redemandee_minutes";
        public const string IpsFondateur = "droits.ips_fondateur";
        public const string AppareilHabituelJours = "droits.appareil_habituel_jours";
        public const string IpsLieesJours = "droits.ips_liees_jours";

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Droits du staff";
            yield return Reglage.OuiNon(TestToutPermis, module,
                "En développement : un compte de test de niveau 5 agit sans deuxième validation (le bot testeur), avec les droits de son rôle seulement. Sans effet en production.", true);
            yield return Reglage.Nombre(DonKamasMax, module,
                "Une « petite somme » : les kamas qu'un membre du staff donne d'un coup sans le droit des grosses sommes.", 100_000, 0, 1_000_000_000_000);
            yield return Reglage.Nombre(DonKamasCumulJour, module,
                "Les kamas qu'un membre du staff donne par jour sans le droit des grosses sommes.", 500_000, 0, 1_000_000_000_000);
            yield return Reglage.Texte(ObjetsCourants, module,
                "Les objets « courants » (numéros séparés par des virgules) : tout le reste demande le droit des objets rares. Vide : aucun.", "");
            yield return Reglage.Nombre(ObjetsCourantsQuantite, module,
                "Combien d'exemplaires d'un objet courant on donne d'un coup.", 1, 1, 10_000);
            yield return Reglage.Nombre(ValidationHeures, module,
                "Heures pendant lesquelles une demande de double validation attend un deuxième membre du staff.", 24, 1, 720);
            yield return Reglage.Nombre(ValidationCommandeMinutes, module,
                "Minutes pour retaper en jeu une commande qui vient d'être validée.", 10, 1, 1440);
            yield return Reglage.Nombre(DeuxFaMinutes, module,
                "La 2FA n'est pas redemandée plus d'une fois par cette durée pour les actions très graves (minutes).", 30, 1, 1440);
            yield return Reglage.Texte(IpsFondateur, module,
                "Les adresses IP du fondateur (séparées par des virgules). Vide : ses appareils de confiance seulement. Ce PC reste toujours accepté, en secours.", "");
            yield return Reglage.Nombre(AppareilHabituelJours, module,
                "Un appareil connu depuis moins de jours que ça est inhabituel : email d'alerte au fondateur pour une action très grave.", 7, 0, 365);
            yield return Reglage.Nombre(IpsLieesJours, module,
                "Deux comptes vus sur la même IP depuis moins de jours que ça sont liés, pour les alertes de don.", 30, 1, 365);
        }
    }
}
