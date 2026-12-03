using System;
using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Securite.Monocompte
{
    /// <summary>Les réglages du monocompte, à un instant donné (relus à chaque ticket de jeu).</summary>
    public sealed record ReglesMonocompte
    {
        /// <summary>1 compte en jeu par PC [RF.11]. Éteint au départ (consigne de DL-13) : le panel l'allume.</summary>
        public bool ParPc { get; init; }

        /// <summary>1 compte en jeu par IP [RF.11]. Éteint tant que M-AUTH-5 (vraie IP derrière le relais, D4-09) n'est pas fait.</summary>
        public bool ParIp { get; init; }

        /// <summary>Un foyer déclaré couvre aussi deux comptes sur le même PC (le cahier dit « PC différents obligatoires » : éteint).</summary>
        public bool FoyerMemePc { get; init; }

        /// <summary>VPN et hébergeurs refusés au ticket de jeu (listes de DP-05), sauf la case « VPN autorisé » du compte.</summary>
        public bool VpnRefuse { get; init; } = true;

        /// <summary>Prévenir le staff d'un refus (alertes du panel et Discord, selon leurs interrupteurs, MA.25).</summary>
        public bool Alertes { get; init; } = true;

        /// <summary>Une même alerte (même compte, même genre) n'est redite qu'après ce délai.</summary>
        public int AlerteRepetitionMinutes { get; init; } = 60;
    }

    /// <summary>
    /// Déclarés au panel (module « Monocompte ») [RF.11, S1.3, S1.4]. L'interrupteur « tout couper en développement »
    /// n'est PAS ici : il est dans la configuration du serveur local (<see cref="MonocompteLocal"/>), jamais dans le panel [S2.11].
    /// </summary>
    internal sealed class ReglagesMonocompte : IDeclareReglages
    {
        public const string Module = "Monocompte";

        public const string ParPc = "monocompte.par_pc";
        public const string ParIp = "monocompte.par_ip";
        public const string FoyerMemePc = "monocompte.foyer_meme_pc";
        public const string VpnRefuse = "monocompte.vpn_refuse";
        public const string Alertes = "monocompte.alertes";
        public const string AlerteRepetitionMinutes = "monocompte.alerte_repetition_minutes";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ParPc, Module,
                "1 compte en jeu par PC (RF.11) : le deuxième compte est refusé au ticket de jeu, le premier reste. Exceptions : " +
                "case « multicompte autorisé », compte de test, staff. Éteint au départ (à allumer avant l'ouverture).", false);
            yield return Reglage.OuiNon(ParIp, Module,
                "1 compte en jeu par adresse IP (RF.11). Exceptions en plus : foyer déclaré, IP d'opérateur mobile (liste des " +
                "bannissements). À n'allumer qu'avec la vraie IP des joueurs (M-AUTH-5, relais D4-09).", false);
            yield return Reglage.OuiNon(FoyerMemePc, Module,
                "Un foyer déclaré autorise aussi deux comptes en jeu sur le même PC. Le cahier veut des PC différents : éteint.", false);
            yield return Reglage.OuiNon(VpnRefuse, Module,
                "Refuser le ticket de jeu depuis un VPN ou un hébergeur (listes d'IP), sauf la case « VPN autorisé » du compte.", true);
            yield return Reglage.OuiNon(Alertes, Module,
                "Prévenir le staff d'un deuxième compte refusé (alertes du panel et Discord, selon leurs interrupteurs).", true);
            yield return Reglage.Nombre(AlerteRepetitionMinutes, Module,
                "Une même alerte du monocompte (même compte, même raison) n'est redite qu'après ce délai, en minutes.", 60, 1, 10080);
        }

        /// <summary>Les valeurs du panel ; celles de départ si le registre des réglages n'est pas prêt (outils).</summary>
        public static ReglesMonocompte Actuelles()
        {
            try
            {
                return new ReglesMonocompte
                {
                    ParPc = ReglagesServeur.Booleen(ParPc),
                    ParIp = ReglagesServeur.Booleen(ParIp),
                    FoyerMemePc = ReglagesServeur.Booleen(FoyerMemePc),
                    VpnRefuse = ReglagesServeur.Booleen(VpnRefuse),
                    Alertes = ReglagesServeur.Booleen(Alertes),
                    AlerteRepetitionMinutes = (int)ReglagesServeur.Entier(AlerteRepetitionMinutes),
                };
            }
            catch (Exception)
            {
                return new ReglesMonocompte();
            }
        }
    }
}
