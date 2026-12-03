using System;
using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Social
{
    /// <summary>
    /// Le statut de connexion montré aux amis (étape D1b-100).
    ///
    /// Lu dans le client 3.6.10.11 (`developpement\D1b-100-…\essais\rea\`) : la case « Masquer mon statut de
    /// connexion aux contacts en jeu » (<c>FriendsUI.chk_hideStatus</c>) est l'option de COMPTE
    /// <c>shareStatus</c> du jeu (<c>DofusOptionsContainer</c> +0x620), gardée chez le joueur
    /// (<c>Accounts\&lt;compte&gt;\dofus.json</c>), <b>fausse d'origine</b> (le constructeur la crée à faux, comme
    /// les quatre « prévenir » voisins). Dès que ses options de compte sont chargées, le jeu les renvoie toutes
    /// au serveur (<c>fhl.cvu</c> → <c>kon { f2 shareStatus }</c>, avec <c>koe</c>, <c>kpb</c>, <c>knc</c>,
    /// <c>koc</c>) : un jeu qui n'a jamais touché la case envoie donc un <c>kon</c> vide (« masqué ») à chaque
    /// connexion. Le serveur répond l'état retenu par <c>knz { f1 partagé }</c> (<c>fhk.bfbh</c> →
    /// <c>FriendsUI.OnShareStatusState</c>, qui remet la case).
    /// </summary>
    internal sealed class ReglagesStatut : IDeclareReglages
    {
        public const string Module = "Social";
        public const string IgnorerEnvoiConnexion = "social.statut_ignorer_envoi_connexion";
        public const string FenetreConnexion = "social.statut_fenetre_connexion_s";

        /// <summary>Valeurs de repli (sans service de réglages : tests, outils).</summary>
        internal const bool IgnorerDepart = false; // D1b-237 : comme l'officiel
        internal const int FenetreDepart = 30;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(IgnorerEnvoiConnexion, Module,
                "Le statut de connexion reste montré aux amis tant que le joueur ne coche pas « Masquer mon statut » "
                + "pendant la partie. Le jeu renvoie à chaque connexion la case gardée chez lui, cochée d'origine : "
                + "oui = cet envoi de connexion est ignoré (seul le choix fait dans la fenêtre Amis compte, gardé en base) ; "
                + "non = comme l'officiel, l'envoi de connexion compte (un joueur qui n'a jamais touché la case est masqué). "
                + "Vaut aussi pour les options « me prévenir » (connexion d'un ami, niveau, succès, mort).",
                IgnorerDepart);
            yield return Reglage.Nombre(FenetreConnexion, Module,
                "Secondes après l'entrée en jeu pendant lesquelles le premier « masquer mon statut » reçu est pris pour "
                + "l'envoi de connexion du jeu (ses options de compte), pas pour un clic du joueur.",
                FenetreDepart, 1, 600);
        }

        internal static bool IgnorerALaConnexion() => Lire(() => ReglagesServeur.Booleen(IgnorerEnvoiConnexion), IgnorerDepart);

        internal static TimeSpan Fenetre()
            => TimeSpan.FromSeconds(Math.Clamp(Lire(() => ReglagesServeur.Entier(FenetreConnexion), (long)FenetreDepart), 1, 600));

        private static T Lire<T>(Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }
}
