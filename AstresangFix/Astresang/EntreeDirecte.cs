using System;
using System.Collections.Generic;
using System.Reflection;
using AstresangJournal.Noyau;
using HarmonyLib;
using Il2CppCore.UILogic.Auth;
using Il2CppCore.UILogic.Connection;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape DL-21, [RF.6]) : l'option « Entrer directement avec mon dernier personnage » du launcher.
    /// Ce que ça change : si le launcher a donné un personnage (variable <c>ASTRESANG_ENTREE_DIRECTE</c>), le mod valide
    /// pour le joueur le choix du serveur puis celui de ce personnage, par les méthodes du jeu
    /// (<c>ServerSelection.ValidateServerChoice</c>, <c>CharacterSelection.ValidateCharacterChoice</c>).
    /// </summary>
    /// <remarks>
    /// Une seule fois par lancement : « changer de personnage » ou une reconnexion montrent les écrans normaux.
    /// Dans le doute (plusieurs serveurs sans présélection, personnage absent, mort ou inutilisable) le joueur choisit.
    /// Journal : « [Astresang] EntreeDirecte : personnage N demandé par le launcher », « … : serveur S validé »,
    /// « … : personnage N validé », ou la raison de l'abandon.
    /// </remarks>
    internal static class EntreeDirecte
    {
        private static MelonLogger.Instance _log;
        private static long _cible;
        private static bool _lue, _finie, _serveurFait;
        private static ServerSelection _serveurs;
        private static CharacterSelection _personnages;
        private static DateTime _quand, _limite;

        public static void Brancher(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            _log = log;
            int poses = 0;
            poses += Poser(harmony, typeof(ServerSelection), "DisplayServer", nameof(ApresServeurs));
            poses += Poser(harmony, typeof(CharacterSelection), "FillCharacters", nameof(ApresPersonnages));
            if (poses > 0) MelonEvents.OnUpdate.Subscribe(ChaqueImage);
            log.Msg($"EntreeDirecte : {poses} patch(s) posé(s).");
        }

        private static int Poser(HarmonyLib.Harmony harmony, Type type, string methode, string suite)
        {
            string nom = $"{type.Name}.{methode}";
            try
            {
                var cible = AccessTools.Method(type, methode);
                if (cible == null)
                {
                    Commun.RegistrePatchs.Noter("EntreeDirecte", nom, false, "méthode absente");
                    return 0;
                }
                harmony.Patch(cible, postfix: new HarmonyMethod(typeof(EntreeDirecte).GetMethod(suite, BindingFlags.Static | BindingFlags.NonPublic)));
                Commun.RegistrePatchs.Noter("EntreeDirecte", nom, true);
                return 1;
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("EntreeDirecte", nom, false, ex.Message);
                return 0;
            }
        }

        /// <summary>Lue au premier écran de choix : les réglages du serveur (nom de la variable) sont alors arrivés.</summary>
        private static bool Demandee()
        {
            if (_finie) return false;
            if (!_lue)
            {
                _lue = true;
                var r = Commun.ClientServi.Actuels;
                _cible = ReglagesClient.Personnage(Environment.GetEnvironmentVariable(r.Variable));
                _limite = DateTime.UtcNow.AddSeconds(r.AbandonSecondes);
                if (_cible > 0) _log?.Msg($"EntreeDirecte : personnage {_cible} demandé par le launcher.");
                else _finie = true;
            }
            return !_finie;
        }

        private static void ApresServeurs(ServerSelection __instance)
        {
            if (!Demandee() || _serveurFait) return;
            _serveurs = __instance;
            Attendre();
        }

        private static void ApresPersonnages(CharacterSelection __instance)
        {
            if (!Demandee()) return;
            _serveurFait = true; // le jeu peut passer le choix du serveur de lui-même
            _serveurs = null;
            _personnages = __instance;
            Attendre();
        }

        private static void Attendre() => _quand = DateTime.UtcNow.AddMilliseconds(Commun.ClientServi.Actuels.AttenteMs);

        private static void ChaqueImage()
        {
            if (_finie || (_serveurs == null && _personnages == null)) return;
            var maintenant = DateTime.UtcNow;
            if (maintenant < _quand) return;
            try
            {
                if (maintenant > _limite) Abandonner("délai dépassé");
                else if (_personnages != null) ChoisirPersonnage(_personnages);
                else ChoisirServeur(_serveurs);
            }
            catch (Exception ex)
            {
                Abandonner($"{ex.GetType().Name} : {ex.Message}");
            }
        }

        private static void ChoisirServeur(ServerSelection ecran)
        {
            _serveurs = null;
            var liste = ecran.m_displayedServer;
            // La liste s'affiche une première fois vide : on attend la suivante.
            if (liste == null || liste.Count == 0) return;
            var comptes = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < liste.Count; i++)
            {
                // gr : dbni = numéro du serveur, dbnn = les personnages du compte dessus.
                var serveur = liste[i]?.serverWrapper;
                if (serveur == null) continue;
                comptes.Add(new KeyValuePair<int, int>(serveur.dbni, serveur.dbnn?.Count ?? 0));
            }
            int choisi = ReglagesClient.ServeurAChoisir(comptes, ecran.m_selectedServer?.serverWrapper?.dbni ?? 0);
            if (choisi <= 0)
            {
                Abandonner("le serveur du personnage n'est pas sûr, au joueur de choisir");
                return;
            }
            _serveurFait = true;
            ecran.ValidateServerChoice(choisi);
            _log?.Msg($"EntreeDirecte : serveur {choisi} validé.");
        }

        private static void ChoisirPersonnage(CharacterSelection ecran)
        {
            _personnages = null;
            var liste = ecran.m_characterWrappers;
            if (liste == null || liste.Count == 0) return;
            for (int i = 0; i < liste.Count; i++)
            {
                var p = liste[i];
                if (p == null || p.id != _cible) continue;
                if (p.unusable || p.deathState != 0)
                {
                    Abandonner("personnage inutilisable, au joueur de choisir");
                    return;
                }
                _finie = true;
                ecran.ValidateCharacterChoice(p);
                _log?.Msg($"EntreeDirecte : personnage {_cible} validé.");
                return;
            }
            Abandonner($"personnage {_cible} absent de la liste, au joueur de choisir");
        }

        private static void Abandonner(string raison)
        {
            _finie = true;
            _serveurs = null;
            _personnages = null;
            _log?.Warning($"EntreeDirecte : abandon ({raison}).");
        }
    }
}
