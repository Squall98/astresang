using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

namespace Astresang.Server.Admin.JournalDuStaff
{
    /// <summary>Un don fait par le staff : des kamas, un objet, ou les deux.</summary>
    /// <param name="Gid">L'objet donné, 0 s'il n'y en a pas.</param>
    public sealed record DonStaff(long Staff, string NomStaff, long Cible, string NomCible, long Kamas, long Gid,
                                  long Quantite, string Origine);

    /// <summary>Les réglages du moment, pour décider d'une alerte.</summary>
    public sealed record ReglesAlertes(long SeuilKamas, long SeuilObjets, long Fondateur);

    /// <summary>
    /// Quand un don du staff mérite une alerte sur le Discord du staff [S2.15] : au-dessus d'un seuil,
    /// à soi-même, ou à un compte lié ; le reste va au journal seulement. Pas d'alerte pour les
    /// comptes de test ni pour les actions du fondateur. On ne refuse rien ici : un membre du staff
    /// peut devoir passer par son compte [D3].
    /// </summary>
    public static class AlertesStaff
    {
        /// <summary>Le motif de l'alerte, ou null s'il n'y a pas lieu d'alerter.</summary>
        public static string? Motif(DonStaff don, ReglesAlertes regles, Func<long, bool> estTest, Func<long, long, bool> lies)
        {
            if (don.Kamas <= 0 && don.Quantite <= 0) return null;
            if (don.Staff == regles.Fondateur) return null;
            if (estTest(don.Staff) || estTest(don.Cible)) return null;

            if (don.Staff == don.Cible) return "don à soi-même";
            if (lies(don.Staff, don.Cible)) return "don à un compte lié";
            if (don.Kamas >= regles.SeuilKamas) return "au-dessus du seuil de kamas";
            if (don.Quantite >= regles.SeuilObjets) return "au-dessus du seuil d'objets";
            return null;
        }

        /// <summary>Le texte de l'alerte. Aucune adresse IP : le salon n'en a pas besoin, le journal non plus.</summary>
        public static string Texte(DonStaff don, string motif)
        {
            var quoi = new List<string>();
            if (don.Kamas > 0) quoi.Add(don.Kamas.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")) + " kamas");
            if (don.Quantite > 0) quoi.Add(don.Gid > 0 ? $"objet {don.Gid} × {don.Quantite}" : $"{don.Quantite} objet(s)");
            return $"⚠️ Don du staff ({motif}) : {don.NomStaff} → {don.NomCible} : {string.Join(", ", quoi)} (depuis : {don.Origine}).";
        }

        /// <summary>
        /// Deux comptes liés par la même dernière adresse IP (hors adresses locales, qui ne disent rien).
        /// Même PC et même foyer : <c>MagasinComptes.ComptesLies</c>, appelé avec ceci par <c>JournalStaff</c>.
        /// </summary>
        public static bool MemeAdresse(IEnumerable<string> ipsA, IEnumerable<string> ipsB)
        {
            var a = ipsA.Where(Parlante).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return ipsB.Where(Parlante).Any(a.Contains);
        }

        private static bool Parlante(string? ip)
            => !string.IsNullOrWhiteSpace(ip) && IPAddress.TryParse(ip, out var adresse) && !IPAddress.IsLoopback(adresse);
    }
}
