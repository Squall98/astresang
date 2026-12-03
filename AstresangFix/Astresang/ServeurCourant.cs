using System;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-04) : sur quel monde on joue, test ou officiel [S8.6, VJ.9]. Un seul mod pour
    /// les deux mondes ; ce qui ne doit s'allumer que sur le monde de test demande <see cref="EstTest"/>
    /// à chaque appel (on change de monde sans relancer le jeu).
    /// </summary>
    /// <remarks>
    /// Deux accroches : le bouton « Jouer » de l'écran des serveurs (<c>ServerSelection.ValidateServerChoice</c>,
    /// celle que conseillait l'essai de vérification en jeu) et le service joueur du jeu, qui garde le
    /// serveur courant toute la partie (<c>edc.wmv()</c>, relu par le jeu lui-même : il couvre aussi une
    /// entrée sans passer par l'écran des serveurs). Le rôle d'un numéro (« beta » = monde de test) vient
    /// de l'identité servie par le serveur (<see cref="Identite.Identite.Serveurs"/>).
    ///
    /// Patch d'essai : sur le monde de test seulement, le titre de la fenêtre finit par « · bêta test »
    /// (<see cref="Titre"/>, lu par <see cref="Identite.Fenetre"/>).
    ///
    /// Journal : « [Astresang] Serveur courant : 291 (beta, monde de test), vu par … ».
    /// </remarks>
    internal static class ServeurCourant
    {
        private static volatile int _id;

        /// <summary>Le numéro du serveur choisi, 0 avant le premier choix.</summary>
        public static int Id => _id;

        /// <summary>Vrai quand on joue sur le monde de test (« bêta test »).</summary>
        public static bool EstTest => Role(_id) == "beta";

        /// <summary>Le titre de fenêtre voulu : celui du serveur, marqué sur le monde de test (patch d'essai).</summary>
        internal static string Titre(string titre)
            => EstTest && !string.IsNullOrEmpty(titre) ? titre + " · bêta test" : titre;

        internal static void Noter(int id, string source)
        {
            if (id <= 0 || id == _id) return;
            _id = id;
            string role = Role(id);
            MelonLogger.Msg($"Serveur courant : {id} ({(role.Length == 0 ? "inconnu" : role)}" +
                            $"{(role == "beta" ? ", monde de test : nouveautés d'essai allumées" : "")}), vu par {source}.");
        }

        private static string Role(int id)
        {
            if (id <= 0) return "";
            try
            {
                foreach (var s in Identite.Identite.Serveurs)
                    if (s.Id == id) return s.Role ?? "";
            }
            catch { }
            return "";
        }
    }

    /// <summary>Le bouton « Jouer » de l'écran des serveurs : l'id tout de suite.</summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.Auth.ServerSelection), "ValidateServerChoice")]
    public static class ServeurChoisiPatch
    {
        public static void Prefix(object[] __args)
        {
            try
            {
                if (__args != null && __args.Length > 0 && __args[0] != null)
                    ServeurCourant.Noter(Convert.ToInt32(__args[0]), "le bouton Jouer");
            }
            catch (Exception ex) { MelonLogger.Warning($"Serveur courant (bouton) : {ex.Message}"); }
        }
    }

    /// <summary>Le service joueur du jeu, qui garde le serveur courant toute la partie.</summary>
    [HarmonyPatch(typeof(Il2Cpp.edc), "wmv")]
    public static class ServeurDuJeuPatch
    {
        private static bool _erreurVue;

        public static void Postfix(object __result)
        {
            try
            {
                if (__result is Il2CppCore.DataCenter.Metadata.Server.ServerData donnees)
                    ServeurCourant.Noter(donnees.id, "le jeu");
            }
            catch (Exception ex)
            {
                if (!_erreurVue) { _erreurVue = true; MelonLogger.Warning($"Serveur courant (jeu) : {ex.Message}"); }
            }
        }
    }
}
