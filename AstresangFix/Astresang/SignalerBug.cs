using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AstresangJournal.Noyau;
using MelonLoader;
using MelonLoader.Utils;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape DL-04, S8.16, S2.4, cahier 11.8) : la touche « Signaler un bug » du jeu.
    /// Ce que ça change : une touche (<c>Ctrl+F12</c> par défaut, réglage du serveur <c>bugs_jeu.touche</c>) prend une
    /// capture d'écran, joint la carte, les versions, l'heure, les 300 dernières lignes du journal (nettoyées) et le
    /// résumé de la session (coupures, gels), les envoie au serveur de la copie
    /// (<c>POST /api/lanceur/v1/bugs/brouillon</c>, qui ajoute compte et personnage et relaie au panel), puis ouvre
    /// dans le navigateur le formulaire du site, prérempli : le joueur n'a plus que les 4 champs à remplir.
    /// </summary>
    /// <remarks>
    /// Rien n'est construit dans l'interface du jeu (long et fragile en IL2CPP) : le formulaire est celui du site.
    /// La touche est lue à chaque image par <c>Keyboard.current</c> (Input System) ; la capture par
    /// <c>ScreenCapture.CaptureScreenshot</c> (chemin absolu, puis on attend que le fichier soit complet, hors du fil
    /// de l'image) ; tout le reste (lecture du journal, envoi, navigateur) en tâche de fond. Le jeu ne se fige jamais.
    /// Qui signale : la clé du compte que le launcher donne au jeu (relevée par ForgeLisible), jamais le mot de passe.
    /// Journal : « [Astresang] SignalerBug : touche Ctrl+F12 (…) », puis « brouillon n° N envoyé, formulaire ouvert »
    /// (jamais l'adresse, qui porte la clé du brouillon) ou la raison de l'échec, dite aussi au joueur
    /// (<see cref="MessageEnJeu"/>, DL-21).
    /// </remarks>
    internal static class SignalerBug
    {
        private const string DossierCaptures = "SignalerBug";
        private const string MotifCaptures = "capture-*.png";
        private const string DossierJournal = "Journal";

        private static readonly HttpClient Http = TransportSignalement.Creer(TimeSpan.FromSeconds(30));

        private static MelonLogger.Instance _log;
        private static volatile ReglagesSignaler _r = new ReglagesSignaler();
        private static volatile Touche _touche;
        private static int _occupe;
        private static bool _ditErreurTouche, _ditToucheInconnue;
        private static int _branche;

        /// <summary>Appelé une fois au démarrage du mod (une ligne dans <c>Class1.cs</c>).</summary>
        public static void Brancher(MelonLogger.Instance log)
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            _log = log;
            Touche.Essayer(_r.Touche, out var t);
            _touche = t;
            try
            {
                MelonEvents.OnUpdate.Subscribe(ChaqueImage);
                Commun.RegistrePatchs.Noter("SignalerBug", "Keyboard.current (à chaque image)", true);
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("SignalerBug", "Keyboard.current (à chaque image)", false, ex.Message);
                log.Warning($"SignalerBug : touche non branchée ({ex.Message}).");
                return;
            }
            Task.Run(LireReglages);
        }

        /// <summary>Les réglages du serveur (canal du mod), en fond : 3 essais, sinon les valeurs de repli.</summary>
        private static void LireReglages()
        {
            string json = null;
            for (int essai = 1; essai <= 3 && json == null; essai++)
            {
                json = Commun.CanalServeur.Lire(ReglagesSignaler.Sujet, frais: true);
                if (json == null) Thread.Sleep(5000);
            }
            var r = ReglagesSignaler.Lire(json);
            Touche.Essayer(r.Touche, out var t);
            _r = r;
            _touche = t;
            _log?.Msg($"SignalerBug : touche {t} ({(r.DuServeur ? "servie par le serveur" : "valeur de repli, serveur muet")}" +
                      $"{(r.Actif ? "" : ", coupée par le serveur")}).");
        }

        // ─── À chaque image ─────────────────────────────────────────────────────────────────

        private static void ChaqueImage()
        {
            try
            {
                var r = _r;
                var t = _touche;
                if (!r.Actif || t == null || Volatile.Read(ref _occupe) == 1) return;
                if (!Appuyee(t)) return;
                if (Interlocked.Exchange(ref _occupe, 1) == 1) return;
                Declencher(r);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _occupe, 0);
                if (_ditErreurTouche) return;
                _ditErreurTouche = true;
                _log?.Warning($"SignalerBug : lecture de la touche impossible ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        private static bool Appuyee(Touche t)
        {
            var clavier = UnityEngine.InputSystem.Keyboard.current;
            if (clavier == null) return false;
            if (!Enum.TryParse(t.Nom, true, out UnityEngine.InputSystem.Key cle) || cle == UnityEngine.InputSystem.Key.None)
            {
                if (!_ditToucheInconnue) { _ditToucheInconnue = true; _log?.Warning($"SignalerBug : touche « {t.Nom} » inconnue du jeu."); }
                return false;
            }
            if (!clavier[cle].wasPressedThisFrame) return false;
            return (!t.Ctrl || clavier.ctrlKey.isPressed) && (!t.Alt || clavier.altKey.isPressed) && (!t.Maj || clavier.shiftKey.isPressed);
        }

        /// <summary>Sur le fil de l'image : ce qui demande Unity (capture, versions, écran), le reste part en fond.</summary>
        private static void Declencher(ReglagesSignaler r)
        {
            DateTime heure = DateTime.UtcNow;
            string dossier = Path.Combine(MelonEnvironment.UserDataDirectory, DossierCaptures);
            string capture = null;
            try
            {
                Directory.CreateDirectory(dossier);
                capture = Path.Combine(dossier, "capture-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                UnityEngine.ScreenCapture.CaptureScreenshot(capture);
            }
            catch (Exception ex)
            {
                _log?.Warning($"SignalerBug : capture impossible ({ex.GetType().Name}) ; le signalement part sans.");
                capture = null;
            }

            var infos = new PaquetBug.Infos
            {
                CleJeu = ForgeLisible.CleDuCompte.Cle,
                Heure = heure,
                VersionClient = SansErreur(() => UnityEngine.Application.version),
                VersionMod = typeof(SignalerBug).Assembly.GetName().Version?.ToString(),
                Resolution = SansErreur(() => UnityEngine.Screen.width + "x" + UnityEngine.Screen.height),
                Langue = AstresangJournal.Noyau.ReglagesClient.Langue(Commun.ClientServi.Langue()),
                Scene = SansErreur(() => UnityEngine.SceneManagement.SceneManager.GetActiveScene().name),
            };
            _log?.Msg("SignalerBug : touche appuyée, signalement en préparation.");
            Task.Run(() => Envoyer(infos, capture, dossier, r));
        }

        // ─── En fond ────────────────────────────────────────────────────────────────────────

        private static void Envoyer(PaquetBug.Infos infos, string capture, string dossierCaptures, ReglagesSignaler r)
        {
            try
            {
                infos.Capture = AttendreCapture(capture, r);
                string journaux = Path.Combine(MelonEnvironment.UserDataDirectory, DossierJournal);
                string journal = PaquetBug.DernierJournal(journaux);
                infos.Journal = PaquetBug.DernieresLignes(journal, r.LignesJournal);
                infos.Resume = PaquetBug.Resume(journaux, journal);
                if (long.TryParse(PaquetBug.DansResume(infos.Resume, "carte"), out long carte)) infos.Carte = carte;
                string langue = PaquetBug.DansResume(infos.Resume, "langue");
                if (!string.IsNullOrWhiteSpace(langue)) infos.Langue = langue;
                // DP-49 : Application.version dit « 3.0.0.0 » ; la vraie version vient du fichier du jeu, sinon du résumé.
                infos.VersionClient = PaquetBug.VersionClient(
                    SansErreur(() => Path.GetDirectoryName(Environment.ProcessPath)), infos.Resume, infos.VersionClient);

                if (string.IsNullOrEmpty(infos.CleJeu))
                    _log?.Warning("SignalerBug : clé du compte pas encore reçue (jeu lancé hors du launcher ?) ; le serveur refusera sans elle.");

                string corps = PaquetBug.Corps(infos, new Nettoyage(Environment.UserName, Environment.MachineName), r.CaptureMaxOctets);
                using var contenu = new StringContent(corps, Encoding.UTF8, "application/json");
                using var reponse = Http.PostAsync(Ports.HaapiUrl + r.Route, contenu).GetAwaiter().GetResult();
                string json = reponse.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!reponse.IsSuccessStatusCode)
                {
                    // La phrase du serveur (dans la langue du joueur) ; un corps qui n'est pas du JSON garde la nôtre.
                    var refus = PaquetSignaler.LireReponse(json);
                    _log?.Warning($"SignalerBug : refusé par le serveur ({(int)reponse.StatusCode} {refus.Code}).");
                    MessageEnJeu.Montrer(refus.Message, "bug.refus");
                    return;
                }
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                var e = doc.RootElement;
                string adresse = e.TryGetProperty("adresse", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : "";
                string id = e.TryGetProperty("id", out var n) ? n.GetRawText() : "?";
                if (!PaquetBug.AdresseOuvrable(adresse))
                {
                    _log?.Warning($"SignalerBug : brouillon n° {id} envoyé, mais l'adresse du formulaire est refusée (elle ne doit porter que la clé).");
                    MessageEnJeu.Dire("bug.adresse");
                    return;
                }
                try { Process.Start(new ProcessStartInfo(adresse) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex)
                {
                    _log?.Warning($"SignalerBug : brouillon n° {id} envoyé, mais le navigateur ne s'ouvre pas ({ex.GetType().Name}).");
                    MessageEnJeu.Dire("bug.adresse");
                    return;
                }
                _log?.Msg($"SignalerBug : brouillon n° {id} envoyé ({(infos.Capture != null ? "avec" : "sans")} capture, " +
                          $"{infos.Journal.Count} ligne(s) de journal), formulaire ouvert dans le navigateur.");
            }
            catch (Exception ex)
            {
                _log?.Warning($"SignalerBug : envoi impossible ({ex.GetType().Name} : {ex.Message}).");
                MessageEnJeu.Dire("bug.envoi_impossible");
            }
            finally
            {
                foreach (string vieille in PaquetBug.CapturesEnTrop(dossierCaptures, MotifCaptures, r.CapturesGardees))
                {
                    try { File.Delete(vieille); } catch { }
                }
                Interlocked.Exchange(ref _occupe, 0);
            }
        }

        /// <summary>La capture une fois le fichier complet (même taille deux fois de suite), ou null après le délai.</summary>
        private static byte[] AttendreCapture(string chemin, ReglagesSignaler r)
        {
            if (string.IsNullOrEmpty(chemin)) return null;
            var fin = DateTime.UtcNow.AddSeconds(r.SecondesCapture);
            long avant = -1;
            while (DateTime.UtcNow < fin)
            {
                Thread.Sleep(200);
                try
                {
                    if (!File.Exists(chemin)) continue;
                    long taille = new FileInfo(chemin).Length;
                    if (taille > 0 && taille == avant)
                    {
                        if (taille > r.CaptureMaxOctets)
                        {
                            _log?.Warning($"SignalerBug : capture trop grande ({taille / 1024} Ko) ; le signalement part sans.");
                            return null;
                        }
                        return File.ReadAllBytes(chemin);
                    }
                    avant = taille;
                }
                catch (IOException) { /* encore en écriture */ }
            }
            _log?.Warning("SignalerBug : capture pas écrite à temps ; le signalement part sans.");
            return null;
        }

        private static string SansErreur(Func<string> f)
        {
            try { return f(); } catch { return null; }
        }
    }
}
