using System;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-117) : un atelier que le serveur ouvre reste ouvert, même si sa fenêtre était encore affichée.
    /// <para>Cause (rétro-ingénierie, <c>essais\rea\</c> de l'étape) : à l'ouverture d'un établi (message <c>kgq</c> →
    /// <c>emc.zou</c> → évènement <c>bgy</c> → <c>fsm.bifd</c>), ce client n'ouvre pas la fenêtre d'artisanat : il la
    /// <b>bascule</b> (<c>gax.bjrn</c> : <c>Toggle(!visible)</c>). Encore affichée (le client ne la ferme pas lui-même sur
    /// un <c>khd</c>), elle se cache, et en se cachant envoie <c>kla</c> : le serveur ferme l'atelier qu'il venait d'ouvrir.
    /// C'est le défaut INV-003 (Carte de Frakacia, Montres, Idole, explosifs) : il ne dépend pas de la recette.</para>
    /// <para>Le patch : pendant cette ouverture seulement, <c>CraftUi.Toggle(false)</c> devient <c>Toggle(true)</c> (le jeu
    /// remet la fenêtre devant, puis la remplit avec la compétence reçue) et la fermeture en attente de
    /// <see cref="FermerAteliersAuKhd"/> ne la vise plus. Même chose pour la table de forgemagie que le jeu remplit de
    /// nouveau (<c>SmithMagicUi.SetData</c>) avant la fin de ce délai. La croix, Échap et le <c>khd</c> ferment comme avant.</para>
    /// <para>Deuxième moitié de la même cause : une fenêtre fermée <b>parce que</b> le serveur a fini l'échange (<c>khd</c>)
    /// envoyait quand même <c>kla</c> (évènement <c>dhj</c>, quatre envoyeurs qui ne font que ça). Quand le jeu a du retard
    /// (gros sac : une seconde), ce <c>kla</c> arrivait après l'ouverture de l'atelier suivant et le fermait. Le temps de
    /// cette fermeture-là, il n'est plus envoyé : le serveur a déjà fermé.</para>
    /// <para>Réglages : <c>UserData\MelonPreferences.cfg</c>, catégorie <c>[AtelierResteOuvert]</c> (Actif, Ouverture,
    /// Fenetre, Methode, Remplissages, Adieux). Aucun texte n'est montré au joueur.</para>
    /// </summary>
    /// <remarks>
    /// Journal : « [Astresang] AtelierResteOuvert : prêt (actif). », puis à chaque fois
    /// « [Astresang] AtelierResteOuvert : atelier ouvert sur une fenêtre encore affichée : gardée ouverte. »
    /// </remarks>
    internal static class AtelierResteOuvert
    {
        private const string Sujet = "AtelierResteOuvert";

        // Valeurs de repli (les vraies sont dans MelonPreferences.cfg, catégorie AtelierResteOuvert).
        private const string OuvertureParDefaut = "Il2Cpp.fsm:bifd";
        private const string FenetreParDefaut = "Il2CppCore.UILogic.Crafting.CraftUi";
        private const string MethodeParDefaut = "Toggle";
        private const string RemplissagesParDefaut = "Il2CppCore.UILogic.SmithMagic.SmithMagicUi:SetData";

        private const string AdieuxParDefaut = "Il2Cpp.emq:zso|Il2Cpp.enr:bace|Il2Cpp.eoa:baen|Il2Cpp.erf:bbsg";

        private static MelonPreferences_Entry<bool> _actif;
        private static MelonPreferences_Entry<string> _adieux;
        private static MelonPreferences_Entry<string> _ouverture, _fenetre, _methode, _remplissages;
        private static bool _branche;
        private static bool _enOuverture; // vrai seulement le temps de fsm.bifd, sur le fil du jeu

        internal static void Brancher()
        {
            if (_branche) return;
            _branche = true;
            try
            {
                var c = MelonPreferences.CreateCategory(Sujet, "Astresang : un atelier ouvert par le serveur reste ouvert");
                _actif = c.CreateEntry("Actif", true, "Étape D1b-117 : ouvrir un atelier ne referme pas la fenêtre encore affichée (le jeu la basculait).");
                _ouverture = c.CreateEntry("Ouverture", OuvertureParDefaut, "Gestionnaire du jeu qui ouvre la fenêtre d'un atelier (Type:méthode).");
                _fenetre = c.CreateEntry("Fenetre", FenetreParDefaut, "Type de la fenêtre que le jeu bascule au lieu de l'ouvrir.");
                _methode = c.CreateEntry("Methode", MethodeParDefaut, "Méthode de bascule de cette fenêtre (un seul paramètre : affichée ou non).");
                _remplissages = c.CreateEntry("Remplissages", RemplissagesParDefaut, "Fenêtres que le jeu remplit de nouveau sans les rouvrir (Type:méthode, séparés par |) : la fermeture en attente ne les vise plus.");
                _adieux = c.CreateEntry("Adieux", AdieuxParDefaut, "Envoyeurs du kla d'une fenêtre qui se ferme (Type:méthode, séparés par |) : muets quand c'est le serveur qui a fermé.");

                string[] ouverture = Valeur(_ouverture, OuvertureParDefaut).Split(':');
                if (ouverture.Length != 2) throw new FormatException("réglage Ouverture : Type:méthode attendu");
                var gestionnaire = Cible(ouverture[0], ouverture[1]);
                var bascule = Cible(Valeur(_fenetre, FenetreParDefaut), Valeur(_methode, MethodeParDefaut));

                var harmony = new HarmonyLib.Harmony("AstresangFix.Astresang." + Sujet);
                harmony.Patch(bascule, prefix: new HarmonyMethod(typeof(AtelierResteOuvert), nameof(AvantBascule)));
                harmony.Patch(gestionnaire,
                    prefix: new HarmonyMethod(typeof(AtelierResteOuvert), nameof(AvantOuverture)),
                    finalizer: new HarmonyMethod(typeof(AtelierResteOuvert), nameof(FinOuverture)));
                foreach (string cible in Liste(_remplissages, RemplissagesParDefaut))
                    Poser(cible, m => harmony.Patch(m, postfix: new HarmonyMethod(typeof(AtelierResteOuvert), nameof(ApresRemplissage))));
                foreach (string cible in Liste(_adieux, AdieuxParDefaut))
                    Poser(cible, m => harmony.Patch(m, prefix: new HarmonyMethod(typeof(AtelierResteOuvert),
                        m.ReturnType == typeof(bool) ? nameof(AvantAdieuTraite) : nameof(AvantAdieu))));
                Commun.RegistrePatchs.Noter(Sujet, _ouverture.Value + " + " + _fenetre.Value + "." + _methode.Value, true);
                MelonLogger.Msg($"{Sujet} : prêt ({(_actif.Value ? "actif" : "coupé")}).");
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter(Sujet, "branchement", false, ex.Message);
                MelonLogger.Warning($"{Sujet} : pas posé ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        private static string Valeur(MelonPreferences_Entry<string> reglage, string repli)
            => string.IsNullOrWhiteSpace(reglage.Value) ? repli : reglage.Value.Trim();

        private static System.Reflection.MethodInfo Cible(string type, string methode)
        {
            // Par le nom complet, assemblée par assemblée : TypeByName lit tous les types, ce qui échoue sur l'interop.
            var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(type, false)).FirstOrDefault(x => x != null)
                    ?? throw new InvalidOperationException($"type {type} absent");
            return AccessTools.DeclaredMethod(t, methode) ?? throw new InvalidOperationException($"méthode {type}.{methode} absente");
        }

        private static string[] Liste(MelonPreferences_Entry<string> reglage, string repli)
            => Valeur(reglage, repli).Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();

        /// <summary>Une accroche de plus, dans son try : une cible absente est notée, la bascule reste corrigée.</summary>
        private static void Poser(string cible, Action<System.Reflection.MethodInfo> accrocher)
        {
            try
            {
                string[] morceaux = cible.Split(':');
                if (morceaux.Length != 2) throw new FormatException("Type:méthode attendu");
                accrocher(Cible(morceaux[0], morceaux[1]));
                Commun.RegistrePatchs.Noter(Sujet, cible, true);
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter(Sujet, cible, false, ex.Message);
                MelonLogger.Warning($"{Sujet} : {cible} pas accroché ({ex.Message}).");
            }
        }

        private static void ApresRemplissage(Il2CppObjectBase __instance)
        {
            try
            {
                if (_actif.Value) FermerAteliersAuKhd.Rouverte(__instance);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"{Sujet} : fenêtre remplie non suivie ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        /// <summary>Faux (kla pas envoyé) quand la fenêtre se ferme parce que le serveur a déjà fini l'échange.</summary>
        private static bool AvantAdieu()
            => !(_actif.Value && FermerAteliersAuKhd.EnFermeture);

        /// <summary>Le même, pour les envoyeurs qui répondent « traité ».</summary>
        private static bool AvantAdieuTraite(ref bool __result)
        {
            if (AvantAdieu()) return true;
            __result = true;
            return false;
        }

        private static void AvantOuverture() => _enOuverture = true;

        private static void FinOuverture() => _enOuverture = false;

        private static void AvantBascule(Il2CppObjectBase __instance, ref bool __0)
        {
            try
            {
                if (!_enOuverture || __0 || !_actif.Value) return;
                __0 = true;
                FermerAteliersAuKhd.Rouverte(__instance);
                MelonLogger.Msg($"[Astresang] {Sujet} : atelier ouvert sur une fenêtre encore affichée : gardée ouverte.");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"[Astresang] {Sujet} : bascule laissée au jeu ({ex.GetType().Name} : {ex.Message}).");
            }
        }
    }

    /// <summary>
    /// Branche <see cref="AtelierResteOuvert"/> au démarrage du mod sans ligne dans <c>Class1.cs</c> : Harmony appelle
    /// <c>Prepare</c> ; elle pose les accroches à la main et répond « non ».
    /// </summary>
    [HarmonyPatch]
    public static class AtelierResteOuvertBranchement
    {
        public static bool Prepare()
        {
            AtelierResteOuvert.Brancher();
            return false;
        }
    }
}
