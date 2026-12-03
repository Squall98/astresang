using System;
using System.Collections.Generic;
using System.Globalization;
using Astresang.Server.Ajouts.Commun;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>Pourquoi un transfert est « gros » ; <see cref="Renforcee"/> : le receveur est récent ou suspect.</summary>
    public sealed record VerdictGrosTransfert(string Raison, bool Renforcee, string Receveur, long FortuneAvant);

    /// <summary>
    /// L'alerte « gros transfert » [C5, S2.8, V.11] : des kamas qui passent d'un compte à un autre (échange, HDV, mode
    /// marchand, coffre), à partir de <c>securite.gros_transfert_kamas</c> (5 000 000) ou de
    /// <c>securite.gros_transfert_pourcent</c> (25 %) de la fortune de qui donne, comptée juste avant (kamas de ses
    /// personnages et de sa banque). Renforcée si le receveur est récent ou suspect (orange ou rouge). Rien n'est
    /// bloqué : le staff est prévenu (panel, Discord) et le voit dans la frise.
    /// <para>Choix (le cahier les laisse ouverts, 5.15 « en construisant l'alerte ») : la fortune comptée est celle de qui
    /// donne ; la part ne joue qu'à partir de <c>securite.gros_transfert_minimum</c> kamas ; les objets ne comptent pas
    /// (aucun prix sûr).</para>
    /// </summary>
    public static class GrosTransferts
    {
        /// <summary>Le verdict, ou null si ce n'est pas un gros transfert.</summary>
        /// <param name="fortuneApres">La fortune de qui donne, maintenant (le transfert est déjà écrit).</param>
        /// <param name="creeLe">La date de création du compte receveur (null : inconnue).</param>
        /// <param name="couleurSuspect">La couleur du receveur dans les comptes suspects (null : inconnue).</param>
        public static VerdictGrosTransfert? Decider(ChangementKamas k, ReglesJournalActions r, Func<long, long> fortuneApres,
                                                     Func<long, DateTime?> creeLe, Func<long, string?> couleurSuspect, DateTime maintenant)
        {
            if (k.Kamas <= 0 || k.Vers == null) return null;
            if (k.De.Compte <= 0 || k.Vers.Compte <= 0 || k.De.Compte == k.Vers.Compte) return null;

            long fortuneAvant = Math.Max(0, fortuneApres(k.De.Compte)) + k.Kamas;
            string? raison = null;
            if (r.SeuilKamas > 0 && k.Kamas >= r.SeuilKamas)
                raison = TextesJournalActions.Get("raison.montant", Nombre(r.SeuilKamas));
            else if (r.SeuilPourcent > 0 && k.Kamas >= r.MinimumPourcent && fortuneAvant > 0)
            {
                double part = k.Kamas * 100.0 / fortuneAvant;
                if (part >= r.SeuilPourcent)
                    raison = TextesJournalActions.Get("raison.part", Math.Round(part, MidpointRounding.AwayFromZero), r.SeuilPourcent);
            }
            if (raison == null) return null;

            var receveur = new List<string>();
            var cree = creeLe(k.Vers.Compte);
            if (r.RecentJours > 0 && cree.HasValue && maintenant - cree.Value < TimeSpan.FromDays(r.RecentJours))
                receveur.Add(TextesJournalActions.Get("receveur.recent", r.RecentJours));
            string? couleur = couleurSuspect(k.Vers.Compte);
            if (couleur is "orange" or "rouge")
                receveur.Add(TextesJournalActions.Get("receveur.suspect", couleur));

            return new VerdictGrosTransfert(raison, receveur.Count > 0, string.Join(TextesJournalActions.Get("receveur.et"), receveur), fortuneAvant);
        }

        /// <summary>Le texte de l'alerte du staff. Aucune IP : le salon n'en a pas besoin.</summary>
        public static string Texte(ChangementKamas k, VerdictGrosTransfert v, Func<long, string> nom)
        {
            string renfort = v.Renforcee ? TextesJournalActions.Get("alerte.gros_transfert.renforcee", v.Receveur) : "";
            return TextesJournalActions.Get("alerte.gros_transfert", TextesJournalActions.Get("genre." + k.Genre), nom(k.De.Compte), nom(k.Vers!.Compte),
                Nombre(k.Kamas), v.Raison, renfort);
        }

        internal static string Nombre(long n) => n.ToString("N0", CultureInfo.GetCultureInfo("fr-FR"));
    }
}
