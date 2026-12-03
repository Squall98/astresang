using System;
using System.Collections.Generic;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Suspects
{
    /// <summary>
    /// Tout ce qui règle le score des comptes suspects (étape DP-26) [S1.3b, S2.12, V.11, MA.32]. Les points de chaque
    /// critère et les deux seuils sont déclarés par DP-07 (<c>suspects.*</c>, <c>ReglagesComptes</c>) ; ce qui suit
    /// précise comment chaque critère se lit. Valeurs de départ prudentes, toutes réglables au panel.
    /// </summary>
    public sealed record ReglesSuspects
    {
        public int PointsCommun { get; init; } = 5;
        public int PointsEchanges { get; init; } = 10;
        public int PointsAlternees { get; init; } = 15;
        public int PointsEmpreinte { get; init; } = 25;
        public int PointsIp { get; init; } = 10;
        public int PointsVpn { get; init; } = 10;
        public int PointsDeuxiemeCompte { get; init; } = 30;
        public int SeuilOrange { get; init; } = 30;
        public int SeuilRouge { get; init; } = 60;

        /// <summary>Sur combien de jours on regarde (connexions, jeu, refus).</summary>
        public int FenetreJours { get; init; } = 30;
        /// <summary>Deux connexions de comptes différents sur la même IP « se relaient » si moins de ces minutes les séparent.</summary>
        public int AlternanceMinutes { get; init; } = 30;
        /// <summary>Combien de relais il faut au moins pour compter le critère.</summary>
        public int AlternancesMin { get; init; } = 3;
        /// <summary>Un même numéro de combat (ou de groupe) n'est le même que dans ces heures (le compteur repart à chaque démarrage).</summary>
        public int CombatHeures { get; init; } = 6;
        /// <summary>Groupes, combats et échanges ne comptent qu'avec un compte déjà proche (même PC, même IP, connexions qui se relaient).</summary>
        public bool CommunSeulementProches { get; init; } = true;
        /// <summary>Alerte du staff (panel et Discord, selon leurs interrupteurs) quand un compte passe au rouge.</summary>
        public bool AlerteRouge { get; init; } = true;
        /// <summary>Tous les combien de minutes le serveur refait le calcul pour les alertes (0 : jamais tout seul).</summary>
        public int VerificationMinutes { get; init; } = 15;
    }

    internal sealed class ReglagesSuspects : IDeclareReglages
    {
        public const string Module = "Comptes suspects";
        public const string FenetreJours = "suspects.fenetre_jours";
        public const string AlternanceMinutes = "suspects.alternance_minutes";
        public const string AlternancesMin = "suspects.alternances_min";
        public const string CombatHeures = "suspects.combat_heures";
        public const string CommunSeulementProches = "suspects.commun_seulement_proches";
        public const string AlerteRouge = "suspects.alerte_rouge";
        public const string VerificationMinutes = "suspects.verification_minutes";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(FenetreJours, Module, "Jours regardés pour le score (connexions, jeu, refus).", 30, 1, 365);
            yield return Reglage.Nombre(AlternanceMinutes, Module,
                "Minutes au plus entre deux connexions de comptes différents sur la même IP pour dire qu'elles « se relaient ».", 30, 1, 1440);
            yield return Reglage.Nombre(AlternancesMin, Module, "Relais au moins pour compter le critère « connexions qui se relaient ».", 3, 1, 1000);
            yield return Reglage.Nombre(CombatHeures, Module,
                "Heures pendant lesquelles un même numéro de combat ou de groupe désigne le même (il repart à chaque démarrage).", 6, 1, 72);
            yield return Reglage.OuiNon(CommunSeulementProches, Module,
                "Groupes, combats et échanges ne comptent qu'avec un compte déjà proche (même PC, même IP, connexions qui se relaient).", true);
            yield return Reglage.OuiNon(AlerteRouge, Module,
                "Alerter le staff (panel et Discord, selon leurs interrupteurs) quand un compte passe au rouge.", true);
            yield return Reglage.Nombre(VerificationMinutes, Module,
                "Minutes entre deux calculs du serveur pour les alertes (0 : seulement à l'ouverture de la page).", 15, 0, 1440);
        }

        /// <summary>Les règles du moment ; un réglage illisible garde sa valeur de départ.</summary>
        public static ReglesSuspects Actuelles()
        {
            var d = new ReglesSuspects();
            int N(string cle, int repli)
            {
                try { return (int)ReglagesServeur.Entier(cle); }
                catch (Exception) { return repli; }
            }
            bool B(string cle, bool repli)
            {
                try { return ReglagesServeur.Booleen(cle); }
                catch (Exception) { return repli; }
            }
            return new ReglesSuspects
            {
                PointsCommun = N(ReglagesComptes.PointsCommun, d.PointsCommun),
                PointsEchanges = N(ReglagesComptes.PointsEchanges, d.PointsEchanges),
                PointsAlternees = N(ReglagesComptes.PointsAlternees, d.PointsAlternees),
                PointsEmpreinte = N(ReglagesComptes.PointsEmpreinte, d.PointsEmpreinte),
                PointsIp = N(ReglagesComptes.PointsIp, d.PointsIp),
                PointsVpn = N(ReglagesComptes.PointsVpn, d.PointsVpn),
                PointsDeuxiemeCompte = N(ReglagesComptes.PointsDeuxiemeCompte, d.PointsDeuxiemeCompte),
                SeuilOrange = N(ReglagesComptes.SeuilOrange, d.SeuilOrange),
                SeuilRouge = N(ReglagesComptes.SeuilRouge, d.SeuilRouge),
                FenetreJours = N(FenetreJours, d.FenetreJours),
                AlternanceMinutes = N(AlternanceMinutes, d.AlternanceMinutes),
                AlternancesMin = N(AlternancesMin, d.AlternancesMin),
                CombatHeures = N(CombatHeures, d.CombatHeures),
                CommunSeulementProches = B(CommunSeulementProches, d.CommunSeulementProches),
                AlerteRouge = B(AlerteRouge, d.AlerteRouge),
                VerificationMinutes = N(VerificationMinutes, d.VerificationMinutes),
            };
        }
    }
}
