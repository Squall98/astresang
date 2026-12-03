using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>Les règles des alertes de la frise, à un instant donné (relues à chaque transaction).</summary>
    public sealed record ReglesJournalActions
    {
        /// <summary>Kamas à partir desquels un transfert alerte, quoi qu'il arrive [C5].</summary>
        public long SeuilKamas { get; init; } = 5_000_000;
        /// <summary>Part de la fortune de qui donne (en %) à partir de laquelle un transfert alerte [C5].</summary>
        public int SeuilPourcent { get; init; } = 25;
        /// <summary>En dessous, la règle de la part ne joue pas : 25 % de 1 000 kamas n'est pas un gros transfert.</summary>
        public long MinimumPourcent { get; init; } = 100_000;
        /// <summary>Un receveur créé depuis moins de jours que ça est « récent » : alerte renforcée [S2.8].</summary>
        public int RecentJours { get; init; } = 7;
        public bool AlerteGrosTransfert { get; init; } = true;
        public bool GelDoublons { get; init; } = true;
        /// <summary>Minutes entre deux recherches de doublons dans toute la base (0 : seulement à chaque transaction).</summary>
        public int DoublonsMinutes { get; init; } = 30;
        /// <summary>Kamas sans provenance entre deux recherches à partir desquels le staff est prévenu (0 : jamais).</summary>
        public long SeuilSansProvenance { get; init; } = 5_000_000;
        public int KamasReleveMinutes { get; init; } = ReglagesJournalActions.CadenceKamasParDefaut;
    }

    /// <summary>
    /// Les réglages de la frise des actions (étape DP-27). Les deux seuils du cahier (<c>securite.gros_transfert_kamas</c>
    /// et <c>_pourcent</c>) sont déclarés par <c>ReglagesComptes</c> (DP-07) et lus ici ; les autres chiffres, que le
    /// cahier laisse ouverts (MA.32), ont une valeur prudente et se changent au panel.
    /// </summary>
    internal sealed class ReglagesJournalActions : IDeclareReglages
    {
        public const string Module = "Sécurité";
        public const string MinimumPourcent = "securite.gros_transfert_minimum";
        public const string RecentJours = "securite.gros_transfert_recent_jours";
        public const string Alerte = "securite.gros_transfert_alerte";
        public const string Gel = "doublons.gel";
        public const string DoublonsMinutes = "doublons.verification_minutes";
        public const string SansProvenance = "securite.kamas_sans_provenance";
        public const string KamasReleveMinutes = "securite.kamas_releve_minutes";
        internal static int CadenceKamasParDefaut { get; } = LireCadenceKamas();

        private static int LireCadenceKamas()
        {
            const int repli = 30;
            try
            {
                string chemin = Astresang.Launcher.Paths.Resolve(Path.Combine(TextesJournalActions.Dossier, "reglages_journal_actions.json"));
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                return doc.RootElement.TryGetProperty(KamasReleveMinutes, out var cadence)
                    && cadence.TryGetInt32(out int minutes) && minutes is >= 1 and <= 1440 ? minutes : repli;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return repli;
            }
        }

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Alerte, Module,
                "Alerter le staff (panel et Discord, selon leurs interrupteurs) à chaque gros transfert de kamas entre deux comptes.", true);
            yield return Reglage.Nombre(MinimumPourcent, Module,
                "Kamas au moins pour que la règle « part de la fortune » alerte (en dessous, seul le montant fixe compte).", 100_000, 0, 1_000_000_000_000);
            yield return Reglage.Nombre(RecentJours, Module,
                "Jours depuis la création du compte receveur pendant lesquels il est « récent » (alerte renforcée).", 7, 0, 365);
            yield return Reglage.OuiNon(Gel, Module,
                "Geler (ni vente ni échange) les comptes qui ont un objet en double, et alerter le staff. Rien n'est supprimé ni banni.", true);
            yield return Reglage.Nombre(SansProvenance, Module,
                TextesJournalActions.Get("reglage.kamas_sans_provenance"),
                5_000_000, 0, 1_000_000_000_000);
            yield return Reglage.Nombre(KamasReleveMinutes, Module,
                TextesJournalActions.Get("reglage.kamas_releve_minutes"), CadenceKamasParDefaut, 1, 1440)
                with { PriseEffet = PriseEffet.AuRedemarrage };
            yield return Reglage.Nombre(DoublonsMinutes, Module,
                "Minutes entre deux recherches d'objets en double dans toute la base (0 : seulement à chaque transaction).", 30, 0, 1440);
        }

        public static ReglesJournalActions Actuelles()
        {
            var d = new ReglesJournalActions();
            long N(string cle, long repli)
            {
                try { return ReglagesServeur.Entier(cle); }
                catch (Exception) { return repli; }
            }
            bool B(string cle, bool repli)
            {
                try { return ReglagesServeur.Booleen(cle); }
                catch (Exception) { return repli; }
            }
            return new ReglesJournalActions
            {
                SeuilKamas = N(ReglagesComptes.GrosTransfertKamas, d.SeuilKamas),
                SeuilPourcent = (int)N(ReglagesComptes.GrosTransfertPourcent, d.SeuilPourcent),
                MinimumPourcent = N(MinimumPourcent, d.MinimumPourcent),
                RecentJours = (int)N(RecentJours, d.RecentJours),
                AlerteGrosTransfert = B(Alerte, d.AlerteGrosTransfert),
                GelDoublons = B(Gel, d.GelDoublons),
                DoublonsMinutes = (int)N(DoublonsMinutes, d.DoublonsMinutes),
                SeuilSansProvenance = N(SansProvenance, d.SeuilSansProvenance),
                KamasReleveMinutes = (int)N(KamasReleveMinutes, d.KamasReleveMinutes),
            };
        }
    }
}
