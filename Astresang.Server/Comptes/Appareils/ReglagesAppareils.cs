using System;
using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Comptes.Appareils
{
    /// <summary>Les réglages de l'empreinte du PC, à un instant donné (relus à chaque demande).</summary>
    public sealed record ReglesAppareils
    {
        /// <summary>Éléments identiques sur 4 pour reconnaître un PC (3 sur 4 : V.11).</summary>
        public int SeuilElements { get; init; } = 3;
        public bool VmRefusee { get; init; }
        public bool Alertes { get; init; } = true;
        public bool NotesFiche { get; init; } = true;
        public int ChangementsMinutes { get; init; } = 30;
        public int ChangementsMax { get; init; } = 3;
        public int SuccessionHeures { get; init; } = 24;
        public int SuccessionComptes { get; init; } = 3;
        public int AlerteRepetitionMinutes { get; init; } = 60;
    }

    /// <summary>
    /// Déclarés au panel (module « Empreinte du PC ») [S8.10, V.11, RF.11]. Valeurs de départ : le cahier (3 sur 4),
    /// sinon une valeur prudente notée au bilan de DL-09.
    /// </summary>
    internal sealed class ReglagesAppareils : IDeclareReglages
    {
        public const string Module = "Empreinte du PC";

        public const string SeuilElements = "appareils.seuil_elements";
        public const string VmRefusee = "appareils.vm_refusee";
        public const string Alertes = "appareils.alertes";
        public const string NotesFiche = "appareils.notes_fiche";
        public const string ChangementsMinutes = "appareils.changements_minutes";
        public const string ChangementsMax = "appareils.changements_max";
        public const string SuccessionHeures = "appareils.succession_heures";
        public const string SuccessionComptes = "appareils.succession_comptes";
        public const string AlerteRepetitionMinutes = "appareils.alerte_repetition_minutes";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(SeuilElements, Module,
                "Le PC est reconnu (pas de code « nouveau PC », même jeton) quand ce nombre d'éléments sur 4 sont identiques : " +
                "carte mère, processeur, disque, installation du système. 3 au départ (V.11). Plus bas, deux PC du même modèle " +
                "risquent d'être confondus ; 4, changer une pièce redemande le code.", 3, 1, 4);
            yield return Reglage.OuiNon(VmRefusee, Module,
                "Refuser le launcher lancé depuis une machine virtuelle (repérée par le matériel, RF.11). Éteint au départ " +
                "pendant le développement : la machine virtuelle est seulement notée et signalée au staff.", false);
            yield return Reglage.OuiNon(Alertes, Module,
                "Prévenir le staff (alertes du panel et Discord, selon leurs interrupteurs) : machine virtuelle, compte qui change " +
                "de PC très souvent, comptes qui se succèdent sur le même PC. Jamais de blocage (S8.10).", true);
            yield return Reglage.OuiNon(NotesFiche, Module,
                "Une note sur la fiche du compte quand il joue sur un nouveau PC ou qu'une pièce a changé (jamais bloquant).", true);
            yield return Reglage.Nombre(ChangementsMinutes, Module,
                "Fenêtre (minutes) de l'alerte « compte qui change de PC toutes les quelques minutes ».", 30, 1, 1440);
            yield return Reglage.Nombre(ChangementsMax, Module,
                "Nombre de PC différents dans cette fenêtre qui déclenche l'alerte.", 3, 2, 50);
            yield return Reglage.Nombre(SuccessionHeures, Module,
                "Fenêtre (heures) de l'alerte « plusieurs comptes qui se succèdent sur le même PC ».", 24, 1, 720);
            yield return Reglage.Nombre(SuccessionComptes, Module,
                "Nombre de comptes différents sur le même PC dans cette fenêtre qui déclenche l'alerte.", 3, 2, 50);
            yield return Reglage.Nombre(AlerteRepetitionMinutes, Module,
                "Une même alerte d'empreinte (même PC ou même compte) n'est redite qu'après ce délai, en minutes.", 60, 1, 10080);
        }

        /// <summary>Les valeurs du panel ; celles de départ si le registre des réglages n'est pas prêt (outils).</summary>
        public static ReglesAppareils Actuelles()
        {
            try
            {
                return new ReglesAppareils
                {
                    SeuilElements = (int)ReglagesServeur.Entier(SeuilElements),
                    VmRefusee = ReglagesServeur.Booleen(VmRefusee),
                    Alertes = ReglagesServeur.Booleen(Alertes),
                    NotesFiche = ReglagesServeur.Booleen(NotesFiche),
                    ChangementsMinutes = (int)ReglagesServeur.Entier(ChangementsMinutes),
                    ChangementsMax = (int)ReglagesServeur.Entier(ChangementsMax),
                    SuccessionHeures = (int)ReglagesServeur.Entier(SuccessionHeures),
                    SuccessionComptes = (int)ReglagesServeur.Entier(SuccessionComptes),
                    AlerteRepetitionMinutes = (int)ReglagesServeur.Entier(AlerteRepetitionMinutes),
                };
            }
            catch (Exception)
            {
                return new ReglesAppareils();
            }
        }
    }
}
