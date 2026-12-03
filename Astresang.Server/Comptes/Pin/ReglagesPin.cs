using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>Les règles du PIN à un instant donné : le service les relit à chaque demande.</summary>
    public sealed record ReglesPin
    {
        /// <summary>Repli des tests et d'une erreur de lecture : allumé (sûr). Le départ du réglage est « coupé » (DV.198).</summary>
        public bool Actif { get; init; } = true;
        public int MemorisationJours { get; init; } = 30;
        public int Essais { get; init; } = 3;
        public int OubliEssaisHeures { get; init; } = 24;
        public int LongueurMin { get; init; } = 4;
        public int LongueurMax { get; init; } = 6;
        public int LienOubliMinutes { get; init; } = 30;
        public int LienDeblocageHeures { get; init; } = 24;
        public int MemorisationConnexionHeures { get; init; } = 24;

        /// <summary>D1b-215 (DV.169) : PIN obligatoire à l'entrée en jeu (choisi à la première, puis redemandé).</summary>
        public bool Obligatoire { get; init; } = true;

        /// <summary>D1b-215 : pas de PIN à l'entrée en jeu depuis une IP où il a déjà été tapé.</summary>
        public bool MemoriserIp { get; init; } = true;

        /// <summary>D1b-215 : jours pendant lesquels une IP reste de confiance après le bon PIN.</summary>
        public int IpDureeJours { get; init; } = 30;
    }

    /// <summary>
    /// Les réglages du PIN (cahier 3.4, RF.14, RF.15), déclarés au panel. La durée du gel est celle des
    /// restrictions (<c>restrictions.gel_minutes</c>, 60 min), commune au PIN et au code par email.
    /// </summary>
    internal sealed class ReglagesPin : IDeclareReglages
    {
        public const string Actif = "pin.actif";
        public const string MemorisationJours = "pin.memorisation_jours";
        public const string Essais = "pin.essais";
        public const string OubliEssaisHeures = "pin.oubli_essais_heures";
        public const string LongueurMin = "pin.longueur_min";
        public const string LongueurMax = "pin.longueur_max";
        public const string LienOubliMinutes = "pin.lien_oubli_minutes";
        public const string LienDeblocageHeures = "pin.lien_deblocage_heures";
        public const string MemorisationConnexionHeures = "pin.memorisation_connexion_heures";
        public const string Obligatoire = "pin.obligatoire";
        public const string MemoriserIp = "pin.memoriser_ip";
        public const string IpDureeJours = "pin.ip_duree_jours";

        /// <summary>Les bornes du réglage de longueur : un PIN choisi avant un changement du réglage reste entre elles.</summary>
        public const int LongueurBorneMin = 4, LongueurBorneMax = 12;

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Code PIN";
            yield return Reglage.OuiNon(Actif, module,
                "Demander le code PIN avant les actions protégées (échange, HDV, mode marchand, jeter ou détruire, supprimer un personnage, ogrines). " +
                "Coupé au départ (DV.198), sans garde-fou de production : s'allume au panel.", false);
            yield return Reglage.Nombre(MemorisationJours, module,
                "Jours pendant lesquels le PIN reste mémorisé sur un PC et une connexion (même pays, même opérateur).", 30, 0, 365);
            yield return Reglage.Nombre(Essais, module,
                "PIN faux à la suite avant le gel des actions à risque, l'email d'alerte et l'alerte du staff.", 3, 1, 20);
            yield return Reglage.Nombre(OubliEssaisHeures, module,
                "Heures sans erreur après lesquelles les PIN faux repartent de zéro.", 24, 1, 720);
            yield return Reglage.Nombre(LongueurMin, module, "Chiffres du PIN, au moins.", 4, LongueurBorneMin, PinEnJeu.ChiffresMaxFenetre);
            yield return Reglage.Nombre(LongueurMax, module, "Chiffres du PIN, au plus (la fenêtre du jeu n'en prend pas plus de 8).",
                6, LongueurBorneMin, PinEnJeu.ChiffresMaxFenetre);
            yield return Reglage.Nombre(LienOubliMinutes, module, "Validité du lien « PIN oublié », en minutes.", 30, 5, 1440);
            yield return Reglage.Nombre(LienDeblocageHeures, module,
                "Validité du lien « C'est moi : débloquer » envoyé après les PIN faux, en heures.", 24, 1, 720);
            yield return Reglage.Nombre(MemorisationConnexionHeures, module,
                "Heures au plus pendant lesquelles le PIN reste retenu pour une seule connexion au jeu (case « PC partagé », PC sans empreinte).", 24, 1, 168);
            // D1b-215 (DV.169) : le PIN obligatoire à l'entrée en jeu.
            yield return Reglage.OuiNon(Obligatoire, module,
                "PIN obligatoire : choisi à la première entrée en jeu d'un compte (on ne joue pas sans), puis demandé à chaque entrée en jeu, " +
                "sauf depuis une adresse IP de confiance ; non = proposé seulement (pin.jeu.proposer_a_la_connexion).", true) with
            {
                Dangereux = v => v == "false",
                PourquoiDangereux = "sans PIN obligatoire, un mot de passe volé suffit pour jouer le compte",
            };
            yield return Reglage.OuiNon(MemoriserIp, module,
                "Ne pas redemander le PIN à l'entrée en jeu depuis une adresse IP où il a déjà été tapé (IP de confiance du compte).", true);
            yield return Reglage.Nombre(IpDureeJours, module,
                "Jours pendant lesquels une adresse IP reste de confiance après le bon PIN (0 : jamais, le PIN est demandé à chaque entrée).", 30, 0, 365);
        }

        public static ReglesPin Actuelles()
        {
            int min = (int)ReglagesServeur.Entier(LongueurMin), max = (int)ReglagesServeur.Entier(LongueurMax);
            return new ReglesPin
            {
                Actif = ReglagesServeur.Booleen(Actif),
                MemorisationJours = (int)ReglagesServeur.Entier(MemorisationJours),
                Essais = (int)ReglagesServeur.Entier(Essais),
                OubliEssaisHeures = (int)ReglagesServeur.Entier(OubliEssaisHeures),
                LongueurMin = min,
                LongueurMax = max < min ? min : max,
                LienOubliMinutes = (int)ReglagesServeur.Entier(LienOubliMinutes),
                LienDeblocageHeures = (int)ReglagesServeur.Entier(LienDeblocageHeures),
                MemorisationConnexionHeures = (int)ReglagesServeur.Entier(MemorisationConnexionHeures),
                Obligatoire = ReglagesServeur.Booleen(Obligatoire),
                MemoriserIp = ReglagesServeur.Booleen(MemoriserIp),
                IpDureeJours = (int)ReglagesServeur.Entier(IpDureeJours),
            };
        }
    }
}
