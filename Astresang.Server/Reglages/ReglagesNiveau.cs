using System.Collections.Generic;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Astresang (étape D1b-50) : <c>.level</c> vers le bas (commande du staff). Le jeu ne prend le niveau
    /// que du message de montée (<c>kua</c>, lu dans le client 3.6.10.11 : <c>ees.nep</c> → <c>ees.wum</c>,
    /// qui pose le niveau puis ouvre la fenêtre de montée). Sans lui, la jauge d'XP garde l'ancien niveau.
    /// Le patch du mod <c>AstresangFix\Astresang\NiveauBaisse.cs</c> pose le niveau plus bas sans ouvrir la
    /// fenêtre ; ce réglage dit au serveur d'envoyer <c>kua</c> aussi en baissant.
    /// </summary>
    internal sealed class ReglagesNiveau : IDeclareReglages
    {
        public const string Module = "Commandes";
        public const string KuaEnBaissant = "commandes.level_baisse_envoie_kua";

        /// <summary>Valeur de repli : oui (le mod d'Astresang sait recevoir un niveau plus bas).</summary>
        public const bool KuaEnBaissantParDefaut = true;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(KuaEnBaissant, Module,
                "« .level » vers le bas : envoyer au jeu le nouveau niveau (message de montée), pour que la jauge d'XP " +
                "dise le bon niveau. Demande le mod d'Astresang (patch NiveauBaisse) ; sans lui, le jeu ouvrirait la " +
                "fenêtre de montée avec des gains absurdes.", KuaEnBaissantParDefaut);
        }

        /// <summary>Le réglage, ou la valeur de repli s'il est illisible (essais sans réglages chargés).</summary>
        public static bool EnvoyerKuaEnBaissant()
        {
            try { return ReglagesServeur.Booleen(KuaEnBaissant); }
            catch { return KuaEnBaissantParDefaut; }
        }
    }
}
