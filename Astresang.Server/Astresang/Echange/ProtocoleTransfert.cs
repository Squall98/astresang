using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Network;
using Champs = Astresang.Server.Ajouts.Banque.Champs;
using Transfert = Astresang.Server.Ajouts.Banque.Transfert;

namespace Astresang.Server.Ajouts.Echange
{
    /// <summary>
    /// Les messages des boutons « Transférer » de la banque et de l'échange (étape D1b-67), lus dans
    /// le client 3.6.10.11 avec REA (notes : <c>developpement/D1b-67-…/essais/rea/</c>) :
    ///
    ///   bouton (comportement du client)                       action   message
    ///   sac → banque/échange : tout (TransferAll)              cyk      kez { }
    ///   sac → banque/échange : existants (TransferExisting)    cym      kgx { }
    ///   sac → banque/échange : visibles, sélection             cyd      kdd { f1 (rep) : uids }
    ///   banque → sac : tout ; échange : tout reprendre         cyl      kcg { }
    ///   banque → sac : existants                               cyo      kck { }
    ///   banque → sac : visibles, sélection                     cye      kcz { f2 (rep) : uids }
    ///   banque → sac : ingrédients d'une recette               cyf      kfv { f1 (rep) { f2 : uid, f3 : quantité } }
    ///
    /// Le client coupe chaque liste à 800 objets (400 pour kfv). Ce sont les messages de l'officiel
    /// « ExchangeObjectTransfert{All,Existing,List}{From,To}Inv » ; le serveur ne répond rien de plus
    /// que pour un objet déplacé à la main (mêmes messages, un par objet).
    /// </summary>
    public static class ProtocoleTransfert
    {
        public const string ToutDuSac = "kez";
        public const string ExistantsDuSac = "kgx";
        public const string ListeDuSac = "kdd";
        public const string ToutVersSac = "kcg";
        public const string ExistantsVersSac = "kck";
        public const string ListeVersSac = "kcz";
        public const string QuantitesVersSac = "kfv";

        /// <summary>Chaque code, ce qu'il demande, et son nom pour l'aiguillage.</summary>
        public static readonly IReadOnlyList<(string Code, Transfert Quoi, string Role)> Codes = new[]
        {
            (ToutDuSac, Transfert.ToutDuSac, "tout du sac"),
            (ExistantsDuSac, Transfert.ExistantsDuSac, "les existants du sac"),
            (ListeDuSac, Transfert.ListeDuSac, "une liste du sac"),
            (ToutVersSac, Transfert.ToutVersSac, "tout vers le sac"),
            (ExistantsVersSac, Transfert.ExistantsVersSac, "les existants vers le sac"),
            (ListeVersSac, Transfert.ListeVersSac, "une liste vers le sac"),
            (QuantitesVersSac, Transfert.ListeVersSac, "des quantités vers le sac"),
        };

        /// <summary>Ce qu'un bouton de l'échange peut demander (pas de « vers le sac » sauf tout reprendre).</summary>
        public static bool ServentALEchange(Transfert quoi)
            => quoi is Transfert.ToutDuSac or Transfert.ExistantsDuSac or Transfert.ListeDuSac or Transfert.ToutVersSac;

        /// <summary>
        /// La liste (uid, quantité ; 0 = toute la pile) d'un message à liste ; null pour les autres.
        /// </summary>
        public static IReadOnlyList<(long Uid, int Quantite)>? ListeBanque(string code, byte[] trame)
        {
            if (code is not (ListeDuSac or ListeVersSac or QuantitesVersSac)) return null;
            byte[]? corps = ConnectionProtocol.ReadPayload(trame, code);
            if (corps == null) return new List<(long, int)>();
            switch (code)
            {
                case ListeDuSac:
                    return Champs.Liste(corps, 1).Select(u => (u, 0)).ToList();
                case ListeVersSac:
                    // f2 d'après le client ; f1 lu aussi au cas où (il ne l'écrit pas).
                    var uids = Champs.Liste(corps, 2);
                    if (uids.Count == 0) uids = Champs.Liste(corps, 1);
                    return uids.Select(u => (u, 0)).ToList();
                default:
                    return Champs.Messages(corps, 1)
                        .Select(m => (Champs.Var(m, 2), (int)System.Math.Clamp(Champs.Var(m, 3), 0, int.MaxValue)))
                        .Where(o => o.Item2 > 0)
                        .ToList();
            }
        }
    }
}
