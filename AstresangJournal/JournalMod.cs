using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using AstresangJournal.Noyau;
using HarmonyLib;
using Il2CppInterop.Runtime;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

[assembly: MelonInfo(typeof(AstresangJournal.JournalMod), "AstresangJournal", AstresangJournal.JournalMod.Version, "Astresang")]
[assembly: MelonGame("Ankama", "Dofus")]
// Plus petit que AstresangFix (0 par défaut) : chargé le premier, il voit le démarrage des autres mods.
[assembly: MelonPriority(-1000)]

namespace AstresangJournal
{
    /// <summary>
    /// Astresang : le journal du client, étapes 1 et 2 (cahier 11.3, RF.10). Il remplace Sentry, coupé
    /// à l'étape D0-05 : chaque session du jeu laisse dans <c>UserData\Journal\</c> un fichier
    /// lisible (<c>session-AAAAMMJJ-HHMMSS.log</c>) et son résumé (<c>.json</c>, recopié dans
    /// <c>derniere-session.json</c>), nettoyés, en rotation sur 10 sessions.
    /// </summary>
    /// <remarks>
    /// Mod à part de AstresangFix : il marche même si AstresangFix plante, et voit ses erreurs.
    /// Étape 1 : fichier, rotation, nettoyage, erreurs de Unity et d'Ankama (et des mods), temps du
    /// lancement, fermeture, contexte (versions, langue, résolution, carte). Étape 2 : connexions,
    /// échecs, requêtes HTTP, 200 derniers messages réseau (<c>JournalMod.Reseau.cs</c>), gels
    /// (<c>JournalMod.Gels.cs</c>), et une copie des messages de Unity par session
    /// (<c>unity-….log</c> : Player.log est commun à toutes les copies du jeu). La touche « Signaler
    /// un bug » vient à l'étape 3 ; la lecture par le launcher à l'étape 4.
    ///
    /// Journal de MelonLoader : « [Astresang] Journal : session-… dans UserData\Journal ».
    /// </remarks>
    public partial class JournalMod : MelonMod
    {
        public const string Version = "2.0.0";

        private static Journal _j;
        private static DateTime _debutProcessus;
        private static bool _premiereImage, _enJeu;

        // Gardés en champs statiques : le GC ne les ramasse pas, et le retrait reçoit la même instance.
        private static Action<string, string, LogType> _gestionnaire;
        private static Application.LogCallback _rappelUnity;
        private static Il2CppSystem.Action _surQuitting;

        // ==========================================================================================
        //  Démarrage
        // ==========================================================================================

        public override void OnEarlyInitializeMelon()
        {
            try { _debutProcessus = Process.GetCurrentProcess().StartTime; }
            catch { _debutProcessus = DateTime.Now; }

            try
            {
                string dossier = Path.Combine(MelonEnvironment.UserDataDirectory, "Journal");
                _j = new Journal(dossier, new Nettoyage(Environment.UserName, Environment.MachineName));
                string precedente = _j.Ouvrir(_debutProcessus, Environment.ProcessId, Version);
                _j.Demarrer();
                if (precedente != null) _j.Ligne(Niveaux.Avert, Categories.Journal, precedente);
                _j.Entrer(new Entree
                {
                    Heure = _debutProcessus, Niveau = Niveaux.Etape, Categorie = Categories.Lancement,
                    Texte = "processus lancé", Jalon = "processus",
                });
                _j.Etape("mod_precoce", Categories.Lancement, "journal prêt (OnEarlyInitializeMelon)");
                LoggerInstance.Msg($"[Astresang] Journal : {_j.Session} dans UserData\\Journal.");
            }
            catch (Exception ex)
            {
                _j = null;
                LoggerInstance.Warning($"[Astresang] Journal : impossible à ouvrir ({ex.GetType().Name} : {ex.Message}).");
                return;
            }

            BrancherMelonLogger();
            AppDomain.CurrentDomain.UnhandledException += SurExceptionNonGeree;
        }

        public override void OnInitializeMelon()
        {
            if (_j == null) return;
            _j.Etape("mods_initialises", Categories.Lancement, "Il2Cpp prêt, mods chargés (OnInitializeMelon)");
            BrancherUnity();
            BrancherCarte();
            BrancherFinDefinitive();
            BrancherReseau();
            BrancherGels();
            NoterContexte("au démarrage");
        }

        public override void OnLateInitializeMelon()
        {
            if (_j == null) return;
            _j.Etape("mods_tardif", Categories.Lancement, "premiers Start() de Unity passés (OnLateInitializeMelon)");
            LireLatestLog();
            NoterMods();
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            _scene = sceneName ?? "?";
            _veille.Chargement(DateTime.Now);
            _j?.Ligne(Niveaux.Info, Categories.Lancement, $"scène chargée : « {sceneName} » (n° {buildIndex})");
        }

        public override void OnUpdate()
        {
            if (_j == null) return;
            _veille.Battement(DateTime.Now);
            try { SuivreReseau(); } catch { }
            if (_premiereImage) return;
            _premiereImage = true;
            _j.Etape("premiere_image", Categories.Lancement, "première image (OnUpdate)");
        }

        // ==========================================================================================
        //  Fermeture
        // ==========================================================================================

        public override void OnApplicationQuit()
        {
            if (_j == null) return;
            _fermetureEnCours = true;
            _j.Etape("fermeture_demandee", Categories.Fermeture, "fermeture demandée (OnApplicationQuit)");
            NoterContexte("à la fermeture");
            _j.DebutFermeture();
            _j.ViderMaintenant(200);
        }

        private static void SurQuitting()
        {
            try
            {
                _j?.Etape("unity_quitting", Categories.Fermeture, "Unity se ferme (Application.quitting)");
                _j?.ViderMaintenant(100);
            }
            catch { }
        }

        /// <summary>
        /// La fermeture ne peut plus être annulée. AstresangFix termine le processus juste après (sortie
        /// immédiate, priorité maximale) : tout est écrit ici, sur ce fil, attente bornée.
        /// </summary>
        private static void SurFinDefinitive()
        {
            if (_j == null) return;
            _fermetureEnCours = true;
            _j.Etape("fin_definitive", Categories.Fermeture, "la fermeture ne peut plus être annulée (OnApplicationDefiniteQuit)");
            _j.DebutFermeture();
            _j.FinNormale("fermeture normale");
            _j.ViderMaintenant(300);
        }

        public override void OnPreferencesSaved()
        {
            if (_j == null) return;
            _j.Etape("preferences_enregistrees", Categories.Fermeture, "préférences de MelonLoader enregistrées (Preferences Saved!)");
            _j.ViderMaintenant(200);
        }

        public override void OnDeinitializeMelon()
        {
            if (_j == null) return;
            _j.Etape("mod_decharge", Categories.Fermeture, "MelonLoader décharge le mod (OnDeinitializeMelon)");
            _j.ViderMaintenant(200);
            // Pas de Dispose : le fil d'écriture reste pour noter « toujours vivant » si l'arrêt de
            // Unity ou d'IL2CPP traîne. Il meurt avec le processus.
        }

        // ==========================================================================================
        //  Branchements
        // ==========================================================================================

        private void BrancherUnity()
        {
            try
            {
                _gestionnaire = SurMessageUnity;
                _rappelUnity = _gestionnaire;   // conversion implicite : DelegateSupport.ConvertDelegate
                Application.add_logMessageReceivedThreaded(_rappelUnity);
                _j.Ligne(Niveaux.Info, Categories.Journal, "messages de Unity et d'Ankama : écoute branchée");
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Erreur, Categories.Journal, "messages de Unity : NON branchés (" + ex.GetType().Name + " : " + ex.Message + ")"); }

            try
            {
                _surQuitting = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(SurQuitting));
                Application.add_quitting(_surQuitting);
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, "Application.quitting : non branché (" + ex.Message + ")"); }
        }

        /// <summary>Appelé par Unity depuis n'importe quel fil : on ne fait que fabriquer l'entrée.</summary>
        private static void SurMessageUnity(string texte, string pile, LogType type)
        {
            try
            {
                if (_j == null) return;
                DateTime t = DateTime.Now;
                _j.EntrerUnity(t, (int)type, texte, pile);
                SurveillerTexteUnity(texte, t);
                Entree e = LigneUnity.Lire(t, texte, pile, (int)type);
                if (e != null) _j.Entrer(e);
            }
            catch { } // jamais d'exception vers IL2CPP
        }

        private void BrancherFinDefinitive()
        {
            try
            {
                // Juste avant la sortie immédiate de AstresangFix (int.MaxValue) : les abonnés passent
                // dans l'ordre croissant.
                MelonEvents.OnApplicationDefiniteQuit.Subscribe(SurFinDefinitive, int.MaxValue - 1);
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, "OnApplicationDefiniteQuit : non branché (" + ex.Message + ")"); }
        }

        /// <summary>Les messages des mods (AstresangFix compris) : leurs avertissements, erreurs et lignes [Astresang].</summary>
        private void BrancherMelonLogger()
        {
            try
            {
                MelonLogger.ErrorCallbackHandler += (section, msg) => DepuisMelon(Niveaux.Erreur, section, msg);
                MelonLogger.WarningCallbackHandler += (section, msg) => DepuisMelon(Niveaux.Avert, section, msg);
                MelonLogger.MsgDrawingCallbackHandler += (c1, c2, section, msg) =>
                {
                    if (msg != null && msg.StartsWith("[Astresang]", StringComparison.Ordinal)) DepuisMelon(Niveaux.Info, section, msg);
                };
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, "messages des mods : non branchés (" + ex.Message + ")"); }
        }

        private static void DepuisMelon(string niveau, string section, string msg)
        {
            try
            {
                if (_j == null || section == "AstresangJournal") return;
                // Les avertissements internes d'Il2CppInterop au démarrage (« Failed to init IL2CPP
                // patch backend… ») reviennent à chaque lancement et ne gênent pas : notés, pas comptés.
                if (section == "Il2CppInterop" && niveau == Niveaux.Avert) niveau = Niveaux.Info;
                string t = Format.UneLigne(msg);
                string texte = string.IsNullOrEmpty(section) ? t : section + " : " + t;
                _j.Entrer(new Entree
                {
                    Heure = DateTime.Now, Niveau = niveau, Categorie = Categories.Mod, Texte = texte,
                    Cle = niveau == Niveaux.Info ? null : niveau + "|mod|" + texte,
                });
                // La sortie immédiate de AstresangFix termine le processus juste après cette ligne.
                if (msg != null && msg.StartsWith("[Astresang] Sortie immédiate", StringComparison.Ordinal) && msg.Contains("se termine"))
                    _j.ViderMaintenant(100);
            }
            catch { }
        }

        private static void SurExceptionNonGeree(object sender, UnhandledExceptionEventArgs a)
        {
            try
            {
                var ex = a.ExceptionObject as Exception;
                _j?.Entrer(new Entree
                {
                    Heure = DateTime.Now, Niveau = Niveaux.Exception, Categorie = Categories.Mod,
                    Texte = "exception .NET non gérée : " + (ex == null ? "?" : ex.GetType().FullName + ": " + ex.Message),
                    Pile = LigneUnity.DecouperPile(ex?.StackTrace),
                });
                if (a.IsTerminating) _j?.ViderMaintenant(300);
            }
            catch { }
        }

        /// <summary>
        /// La carte (cahier 11.3, FAISABILITE.md point 7) : <c>MapInfoUI.UpdateContextualOptions(long mapId)</c>
        /// reçoit l'identifiant à chaque mise à jour de l'interface de carte. Posé à la main dans un
        /// try (règle 23) : si la méthode manque, le journal le dit et tout le reste marche.
        /// </summary>
        private void BrancherCarte()
        {
            try
            {
                Type t = typeof(Il2CppCore.UILogic.GameUICore.MapInfoUI);
                MethodInfo m = AccessTools.Method(t, "UpdateContextualOptions", new[] { typeof(long) });
                if (m == null) { _j.Ligne(Niveaux.Avert, Categories.Journal, "carte : MapInfoUI.UpdateContextualOptions introuvable"); return; }
                new HarmonyLib.Harmony("astresang.journal.carte").Patch(m,
                    prefix: new HarmonyMethod(typeof(JournalMod).GetMethod(nameof(AvantCarte), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, "carte : non branchée (" + ex.GetType().Name + " : " + ex.Message + ")"); }
        }

        private static void AvantCarte(long mapId)
        {
            try
            {
                if (_j == null || mapId <= 0 || mapId == _j.Carte) return;
                _j.Carte = mapId;
                _j.Effet(r => r.Carte = mapId);
                if (!_enJeu)
                {
                    _enJeu = true;
                    _j.Effet(r => r.EnJeu = true);
                    _j.Etape("premiere_carte", Categories.Lancement, "en jeu : première carte " + mapId);
                }
                else _j.Ligne(Niveaux.Info, Categories.Contexte, "carte " + mapId);
            }
            catch { }
        }

        // ==========================================================================================
        //  Contexte
        // ==========================================================================================

        private void NoterContexte(string quand)
        {
            try
            {
                // Application.version dit « 3.0.0.0 » : la vraie version est dans StreamingAssetsersion.
                string client = VersionDuClient() ?? SansErreur(() => Application.version);
                string unity = SansErreur(() => Application.unityVersion);
                string melon = SansErreur(() => MelonLoader.Properties.BuildInfo.Version);
                string langue = ValeurApres(Environment.GetCommandLineArgs(), "--langCode") ?? SansErreur(() => Application.systemLanguage.ToString());
                string ecran = SansErreur(() => $"{Screen.width}x{Screen.height}");
                _j.Effet(r =>
                {
                    if (!string.IsNullOrEmpty(client) && client != "?") r.VersionClient = client;
                    r.VersionUnity = unity;
                    r.VersionMelonLoader = melon;
                    r.Langue = langue;
                    r.Resolution = ecran;
                });
                _j.Ligne(Niveaux.Info, Categories.Contexte,
                    $"{quand} : client {client}, Unity {unity}, MelonLoader {melon}, journal {Version}, langue {langue}, écran {ecran}");
            }
            catch { }
        }

        private void NoterMods()
        {
            try
            {
                var noms = new System.Collections.Generic.List<string>();
                foreach (MelonMod m in MelonMod.RegisteredMelons)
                    noms.Add($"{m.Info.Name} {m.Info.Version}");
                _j.Effet(r => { r.Mods.Clear(); r.Mods.AddRange(noms); });
                _j.Ligne(Niveaux.Info, Categories.Contexte, "mods : " + string.Join(", ", noms));
            }
            catch { }
        }

        /// <summary>
        /// Les heures que MelonLoader a écrites avant que le mod soit chargé (son démarrage, le
        /// chargement des mods, Il2Cpp prêt), relues dans MelonLoader\Latest.log.
        /// </summary>
        private void LireLatestLog()
        {
            try
            {
                string chemin = Path.Combine(MelonEnvironment.MelonLoaderDirectory, "Latest.log");
                if (!File.Exists(chemin)) return;
                string texte;
                using (var fs = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    texte = sr.ReadToEnd();

                var heure = new Regex(@"^\[(\d\d):(\d\d):(\d\d)\.(\d{3})\] (.*)$", RegexOptions.Multiline);
                foreach (Match m in heure.Matches(texte))
                {
                    string l = m.Groups[5].Value;
                    string jalon = l.StartsWith("MelonLoader v") ? "melonloader_debut"
                                 : l.StartsWith("Loading Mods...") ? "melonloader_mods"
                                 : l.StartsWith("Support Module Loaded") ? "melonloader_il2cpp"
                                 : null;
                    if (jalon == null) continue;
                    DateTime t = _debutProcessus.Date.Add(new TimeSpan(0, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value)));
                    if (t < _debutProcessus.AddSeconds(-1)) t = t.AddDays(1); // passage de minuit
                    _j.Effet(r => r.NoterEtape(jalon, t, false));
                }
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, "Latest.log illisible (" + ex.Message + ")"); }
        }

        /// <summary>« Version=3.6.10.11 » de Dofus_Data\StreamingAssetsersion (null si illisible).</summary>
        private static string VersionDuClient()
        {
            try
            {
                string f = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "Dofus_Data", "StreamingAssets", "version");
                if (!File.Exists(f)) return null;
                foreach (string l in File.ReadAllLines(f))
                    if (l.StartsWith("Version=", StringComparison.Ordinal)) return l.Substring(8).Trim();
            }
            catch { }
            return null;
        }

        private static string SansErreur(Func<string> f)
        {
            try { return f() ?? "?"; } catch { return "?"; }
        }

        private static string ValeurApres(string[] args, string nom)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i].TrimEnd(','), nom, StringComparison.OrdinalIgnoreCase)) return args[i + 1].TrimEnd(',');
            return null;
        }
    }
}
