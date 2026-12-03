using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Les réglages des sanctions. Les types eux-mêmes (durées, malus, niveaux) se règlent un par un dans
    /// le panel, rubrique « Sanctions et signalements » : ils sont dans la base, pas ici.
    /// </summary>
    internal sealed class ReglagesSanctions : IDeclareReglages
    {
        public const string Module = "Sanctions";

        public const string BaremeJours = "sanctions.bareme_jours";
        public const string AvertirJoueur = "sanctions.avertir_joueur";
        public const string RappelConnexion = "sanctions.rappel_connexion";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(BaremeJours, Module,
                "Barème de récidive : les sanctions reçues depuis combien de jours comptent pour proposer la marche suivante.",
                365, 1, 3650);
            yield return Reglage.OuiNon(AvertirJoueur, Module,
                "Dire au joueur en jeu qu'il est sanctionné (motif et durée), puis après chaque combat ce qui reste de son malus.",
                true);
            yield return Reglage.OuiNon(RappelConnexion, Module,
                "À chaque entrée en jeu, rappeler au joueur ses sanctions en cours (muet, malus de gains, Émissaire) et ce qui en reste. Se tait aussi si l'avertissement du joueur est coupé.",
                true);
        }
    }

    /// <summary>Les réglages des bannissements (étape DP-21b) : quelles IP ne se bannissent jamais.</summary>
    internal sealed class ReglagesBannissements : IDeclareReglages
    {
        public const string Module = "Sanctions";

        public const string IpMobiles = "bannissements.ip_mobiles";
        public const string IpPartageePcs = "bannissements.ip_partagee_pcs";
        public const string IpMobilesFichier = "bannissements.ip_mobiles_fichier";
        public const string ContestationIpBannie = "bannissements.contestation_ip_bannie";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(IpMobiles, Module,
                "Adresses d'opérateurs mobiles en plus de celles du fichier, jamais bannies (blocs CIDR ou adresses, séparés par des virgules ; ex. 37.160.0.0/12).",
                "");
            yield return Reglage.Texte(IpMobilesFichier, Module,
                "Fichier des réseaux d'opérateurs mobiles, jamais bannis (relu au démarrage ; relevé dans la base RIPE, source et licence dedans).",
                ReseauxMobiles.FichierParDefaut);
            yield return Reglage.Nombre(IpPartageePcs, Module,
                "Une IP par où sont passés au moins ce nombre de PC différents est jugée partagée : le panel refuse de la bannir (on bannit les PC).",
                6, 2, 1000);
            // D4-17 (S7.31, choix tranché le 21/11) : contester reste possible depuis une IP bannie du site, et seulement contester.
            yield return Reglage.OuiNon(ContestationIpBannie, Module,
                "Depuis une IP bannie du site, laisser un joueur se connecter seulement pour contester ses sanctions (la page de contestation, et elle seule). Coupé : l'IP bannie ne voit plus rien du site.",
                true);
        }
    }

}
