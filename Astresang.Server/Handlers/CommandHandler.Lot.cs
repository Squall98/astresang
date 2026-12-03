using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Reglages;

namespace Astresang.Server.Handlers
{
    public static partial class CommandHandler
    {
        /// <summary>
        /// Atiende la línea. Devuelve cierto cuando era un comando y por tanto NO hay que publicarla
        /// por el chat (ver <see cref="TraiterUneAsync"/>).
        ///
        /// Étape D1b-208 (suggestion n° 8) : plusieurs commandes d'un coup. Des lignes collées (retours
        /// à la ligne) ou le séparateur du réglage <c>commandes.separateur</c> (« ;; » au départ ; vide :
        /// seulement les lignes) découpent la ligne en morceaux. Le lot n'existe que si CHAQUE morceau
        /// commence par un point : sinon la ligne passe entière, comme avant (un « ;; » dans le texte
        /// d'une annonce ne coupe rien). Chaque morceau passe, dans l'ordre, par la même porte qu'une
        /// commande seule : droits vérifiés et journal du staff, commande par commande. Au-delà de
        /// <c>commandes.lot_maximum</c> morceaux (20), rien ne part et le joueur lit pourquoi.
        /// </summary>
        public static async Task<bool> TryHandleAsync(NetworkStream stream, string text,
                                                      int channel = 0, long accountId = 0)
        {
            var morceaux = MorceauxDuLot(text, ReglagesLotCommandes.Separateur());
            if (morceaux == null) return await TraiterUneAsync(stream, text, channel, accountId);

            long plafond = ReglagesLotCommandes.Maximum();
            if (morceaux.Count > plafond)
            {
                Console.WriteLine($"[Commandes] Lot de {morceaux.Count} commandes refusé (au plus {plafond}).");
                await NotifyAsync(stream, TextesCommandesStaff.Get(TextesCommandesStaff.LotTrop, morceaux.Count, plafond), channel, accountId);
                return true;
            }

            Console.WriteLine($"[Commandes] Lot de {morceaux.Count} commandes.");
            foreach (string morceau in morceaux)
            {
                // Une commande inconnue dans un lot n'est pas publiée au chat (ce serait montrer le lot) :
                // elle est seulement signalée.
                if (!await TraiterUneAsync(stream, morceau, channel, accountId))
                    await NotifyAsync(stream, TextesCommandesStaff.Get(TextesCommandesStaff.LotInconnue, CommandOf(morceau) ?? morceau), channel, accountId);
            }
            return true;
        }

        /// <summary>
        /// Les morceaux d'un lot, ou null si la ligne n'en est pas un (un seul morceau, ou un morceau qui
        /// ne commence pas par un point).
        /// </summary>
        internal static List<string>? MorceauxDuLot(string text, string separateur)
        {
            if (string.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith(".", StringComparison.Ordinal)) return null;
            var coupures = new List<string> { "\r\n", "\n", "\r" };
            if (!string.IsNullOrWhiteSpace(separateur)) coupures.Add(separateur.Trim());
            var morceaux = text.Split(coupures.ToArray(), StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                               .ToList();
            if (morceaux.Count < 2) return null;
            return morceaux.All(m => m.StartsWith(".", StringComparison.Ordinal)) ? morceaux : null;
        }
    }

    /// <summary>Les réglages des lots de commandes (étape D1b-208).</summary>
    internal sealed class ReglagesLotCommandes : IDeclareReglages
    {
        public const string Module = "Commandes";
        public const string CleSeparateur = "commandes.separateur";
        public const string CleMaximum = "commandes.lot_maximum";
        private const string SeparateurParDefaut = ";;";
        private const long MaximumParDefaut = 20;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte(CleSeparateur, Module,
                "Sépare plusieurs commandes du staff écrites sur une seule ligne (les lignes collées se découpent toujours) ; vide = seulement les lignes.", SeparateurParDefaut);
            yield return Reglage.Nombre(CleMaximum, Module,
                "Nombre de commandes au plus dans un même envoi (au-delà, rien ne part).", MaximumParDefaut, 1, 200);
        }

        internal static string Separateur()
        {
            try { return ReglagesServeur.Valeur(CleSeparateur) ?? SeparateurParDefaut; }
            catch { return SeparateurParDefaut; }
        }

        internal static long Maximum()
        {
            try { return ReglagesServeur.Entier(CleMaximum); }
            catch { return MaximumParDefaut; }
        }
    }
}
