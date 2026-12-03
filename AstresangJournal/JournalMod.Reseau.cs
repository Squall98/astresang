using System;
using System.Collections.Generic;
using System.Reflection;
using AstresangJournal.Noyau;
using HarmonyLib;
using Il2CppAnkama.SpinConnection.Network.Layers;
using Il2CppDotNetty.Buffers;
using Il2CppDotNetty.Transport.Channels;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace AstresangJournal
{
    /// <summary>
    /// Astresang : le journal du client, étape 2 (cahier 11.3) : connexions, échecs, requêtes HTTP
    /// du jeu et les 200 derniers messages réseau.
    /// </summary>
    /// <remarks>
    /// Accroches (carte du client, FAISABILITE.md point 4), toutes posées à la main dans un try
    /// (règle 23) : si l'une manque, le journal le dit et le reste marche.
    /// - connexion du jeu (DotNetty, vu en jeu le 28/10/2026) : <c>Bootstrap.DoResolveAndConnectAsync</c>
    ///   (adresse, puis la tâche et <c>IChannel.Active</c> relus à chaque image), messages par le
    ///   décodeur <c>gjj.Decode</c> (reçus) et l'encodeur <c>gjk.Encode</c> (envoyés, lus dans sa
    ///   sortie) ; erreurs du canal par <c>gjo.ExceptionCaught</c> ;
    /// - connexion du chat (Spin) : <c>TcpConnectionLayer.ConnectAsync</c> (préfixe seulement : son
    ///   résultat est une UniTask pas encore finie), puis <c>m_status</c> relu à chaque image ;
    ///   <c>Disconnect</c>, <c>ReaderThreadExceptionHandler</c> (fil lecteur) ; <c>Write(byte[])</c>
    ///   (envoyés) et son codec <c>erq.TryDeserialize(byte[], ref IMessage)</c> (reçus) ;
    /// - <c>Il2CppSystem.Net.Http.HttpClient.SendAsync</c> et <c>UnityWebRequest.SendWebRequest</c> :
    ///   adresse, puis code et durée relus à chaque image.
    /// L'échec d'authentification arrive par le journal de Unity (« Authentication failed: … »).
    /// Les préfixes ne fabriquent que des chaînes .NET ; tout le reste passe par le fil d'écriture.
    /// Journal de MelonLoader : rien (tout va dans UserData\Journal).
    /// </remarks>
    public partial class JournalMod
    {
        private static readonly SuiviConnexions _connexions = new SuiviConnexions();
        private static readonly Dictionary<long, TcpConnectionLayer> _couches = new Dictionary<long, TcpConnectionLayer>();
        private static readonly object _verrouCouches = new object();
        private static readonly List<RequeteSuivie> _requetes = new List<RequeteSuivie>();
        private static bool _ecranSelection;

        private sealed class RequeteSuivie
        {
            public string Adresse, Methode;
            public DateTime Debut;
            public Il2CppSystem.Threading.Tasks.Task<Il2CppSystem.Net.Http.HttpResponseMessage> Tache;
            public UnityEngine.Networking.UnityWebRequest Unity;
        }

        private void BrancherReseau()
        {
            var h = new HarmonyLib.Harmony("astresang.journal.reseau");
            Type tcp = typeof(TcpConnectionLayer);
            Poser(h, "connexions", AccessTools.Method(tcp, "ConnectAsync", new[] { typeof(string), typeof(int), typeof(bool) }), nameof(AvantConnexion));
            Poser(h, "déconnexions", AccessTools.Method(tcp, "Disconnect", Type.EmptyTypes), nameof(AvantDeconnexion));
            Poser(h, "erreurs de lecture", AccessTools.Method(tcp, "ReaderThreadExceptionHandler"), nameof(AvantErreurLecture));
            Poser(h, "messages envoyés", AccessTools.Method(tcp, "Write"), nameof(AvantEnvoi));
            Poser(h, "messages reçus", AccessTools.Method(typeof(Il2Cpp.erq), "TryDeserialize"), nameof(AvantReception));
            Type boot = typeof(Il2CppDotNetty.Transport.Bootstrapping.Bootstrap);
            Poser(h, "connexions du jeu", AccessTools.Method(boot, "DoResolveAndConnectAsync"), nameof(AvantConnexionJeu), nameof(ApresConnexionJeu));
            Poser(h, "messages reçus du jeu", AccessTools.Method(typeof(Il2Cpp.gjj), "Decode"), nameof(AvantDecodageJeu));
            Poser(h, "messages envoyés au jeu", AccessTools.Method(typeof(Il2Cpp.gjk), "Encode"), null, nameof(ApresEncodageJeu));
            Poser(h, "erreurs du canal du jeu", AccessTools.Method(typeof(Il2Cpp.gjo), "ExceptionCaught"), nameof(AvantErreurCanal));
            Poser(h, "requêtes HTTP", AccessTools.Method(typeof(Il2CppSystem.Net.Http.HttpClient), "SendAsync",
                new[] { typeof(Il2CppSystem.Net.Http.HttpRequestMessage), typeof(Il2CppSystem.Net.Http.HttpCompletionOption), typeof(Il2CppSystem.Threading.CancellationToken) }),
                nameof(AvantHttp), nameof(ApresHttp));
            Poser(h, "requêtes Unity", AccessTools.Method(typeof(UnityEngine.Networking.UnityWebRequest), "SendWebRequest", Type.EmptyTypes), nameof(AvantUnityWeb));
        }

        private void Poser(HarmonyLib.Harmony h, string quoi, MethodInfo cible, string prefixe, string postfixe = null)
        {
            try
            {
                if (cible == null) { _j.Ligne(Niveaux.Avert, Categories.Journal, quoi + " : méthode introuvable, non suivies"); return; }
                h.Patch(cible,
                    prefix: prefixe == null ? null : new HarmonyMethod(typeof(JournalMod).GetMethod(prefixe, BindingFlags.NonPublic | BindingFlags.Static)),
                    postfix: postfixe == null ? null : new HarmonyMethod(typeof(JournalMod).GetMethod(postfixe, BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception ex) { _j.Ligne(Niveaux.Avert, Categories.Journal, quoi + " : non suivies (" + ex.GetType().Name + " : " + ex.Message + ")"); }
        }

        // ------------------------------------------------------------------ préfixes (fil du jeu ou fil lecteur)

        private static void AvantConnexion(TcpConnectionLayer __instance, string host, int port, bool useSsl)
        {
            try
            {
                if (_j == null) return;
                long id = __instance.Pointer.ToInt64();
                string tag = __instance.m_logTag;
                lock (_verrouCouches)
                {
                    _couches[id] = __instance;
                    _j.Ligne(Niveaux.Info, Categories.Reseau, _connexions.Ouvrir(id, tag, host, port, useSsl, DateTime.Now));
                }
                _j.Effet(r => r.Compter("connexions"));
            }
            catch { }
        }

        private static void AvantDeconnexion(TcpConnectionLayer __instance)
        {
            try
            {
                if (_j == null) return;
                _j.Ligne(Niveaux.Info, Categories.Reseau, SuiviConnexions.Deconnexion(__instance.m_logTag, __instance.m_status.ToString()));
                _j.Effet(r => r.Compter("deconnexions_demandees"));
            }
            catch { }
        }

        private static void AvantErreurLecture(TcpConnectionLayer __instance, Il2CppSystem.Exception e, bool isCancellationRequested)
        {
            try
            {
                if (_j == null || isCancellationRequested) return;
                string nom = SuiviConnexions.NomCourt(__instance.m_logTag);
                _j.Entrer(new Entree
                {
                    Heure = DateTime.Now, Niveau = Niveaux.Erreur, Categorie = Categories.Reseau,
                    Texte = $"« {nom} » : lecture coupée ({e?.GetIl2CppType()?.Name ?? "?"} : {Format.UneLigne(e?.Message)})",
                    Cle = "ERREUR|reseau|lecture|" + nom,
                });
                _j.Effet(r => r.Compter("lectures_coupees"));
            }
            catch { }
        }

        private static void AvantEnvoi(TcpConnectionLayer __instance, Il2CppStructArray<byte> input)
        {
            try
            {
                if (_j == null || input == null) return;
                string nom = NomDeTrame(input);
                if (nom == "?") return; // battements de cœur et pings : rien à apprendre
                _j.Messages.Noter(DateTime.Now, DerniersMessages.Envoye, nom, input.Length, SuiviConnexions.NomCourt(__instance.m_logTag));
            }
            catch { }
        }

        private static void AvantReception(Il2CppStructArray<byte> data)
        {
            try
            {
                if (_j == null || data == null) return;
                _j.Messages.Noter(DateTime.Now, DerniersMessages.Recu, NomDeTrame(data), data.Length, "chat");
            }
            catch { }
        }

        // ------------------------------------------------------------------ connexion du jeu (DotNetty)

        private sealed class CanalSuivi
        {
            public long Id;
            public Il2CppSystem.Threading.Tasks.Task<IChannel> Tache;
            public IChannel Canal;
        }

        private static readonly List<CanalSuivi> _canaux = new List<CanalSuivi>();
        private static long _idCanal;
        [ThreadStatic] private static long _canalEnCours;

        private static void AvantConnexionJeu(Il2CppSystem.Net.EndPoint remoteAddress)
        {
            try
            {
                if (_j == null) return;
                string adresse = remoteAddress?.ToString() ?? "?";
                int deux = adresse.LastIndexOf(':');
                string hote = deux > 0 ? adresse.Substring(0, deux) : adresse;
                int port = 0;
                if (deux > 0) int.TryParse(adresse.Substring(deux + 1), out port);
                long id = -System.Threading.Interlocked.Increment(ref _idCanal); // négatif : jamais un pointeur
                _canalEnCours = id;
                lock (_verrouCouches) _j.Ligne(Niveaux.Info, Categories.Reseau, _connexions.Ouvrir(id, "jeu", hote, port, false, DateTime.Now));
                _j.Effet(r => r.Compter("connexions"));
            }
            catch { }
        }

        private static void ApresConnexionJeu(Il2CppSystem.Threading.Tasks.Task<IChannel> __result)
        {
            try
            {
                long id = _canalEnCours;
                _canalEnCours = 0;
                if (id == 0 || __result == null) return;
                lock (_verrouCouches) _canaux.Add(new CanalSuivi { Id = id, Tache = __result });
            }
            catch { }
        }

        private static void AvantDecodageJeu(IByteBuffer message)
        {
            try
            {
                if (_j == null || message == null) return;
                int n = message.ReadableBytes;
                string nom = NomDeTampon(message, n);
                _j.Messages.Noter(DateTime.Now, DerniersMessages.Recu, nom, n, "jeu");
                // Repère du lancement (cahier 11.3) : l'écran de sélection du personnage = message kvi.
                if (!_ecranSelection && nom == "kvi")
                {
                    _ecranSelection = true;
                    _j.Etape("ecran_selection", Categories.Lancement, "écran de sélection du personnage (message kvi)");
                }
            }
            catch { }
        }

        private static void ApresEncodageJeu(Il2CppSystem.Collections.Generic.List<Il2CppSystem.Object> output)
        {
            try
            {
                if (_j == null || output == null || output.Count == 0) return;
                IByteBuffer b = output[output.Count - 1].TryCast<IByteBuffer>();
                if (b == null) return;
                int n = b.ReadableBytes;
                _j.Messages.Noter(DateTime.Now, DerniersMessages.Envoye, NomDeTampon(b, n), n, "jeu");
            }
            catch { }
        }

        private static void AvantErreurCanal(Il2CppSystem.Exception cause)
        {
            try
            {
                if (_j == null) return;
                string type = cause?.GetIl2CppType()?.Name ?? "?";
                _j.Entrer(new Entree
                {
                    Heure = DateTime.Now, Niveau = Niveaux.Erreur, Categorie = Categories.Reseau,
                    Texte = $"« jeu » : erreur sur la connexion ({type} : {Format.UneLigne(cause?.Message)})",
                    Cle = "ERREUR|reseau|canal|" + type,
                });
            }
            catch { }
        }

        /// <summary>Le nom du message, lu au début du tampon sans le consommer (64 octets, puis 256 au besoin).</summary>
        private static string NomDeTampon(IByteBuffer t, int lisibles)
        {
            int debut = t.ReaderIndex;
            foreach (int essai in new[] { 64, DerniersMessages.OctetsLus })
            {
                int n = Math.Min(lisibles, essai);
                var b = new byte[n];
                for (int i = 0; i < n; i++) b[i] = t.GetByte(debut + i);
                string nom = DerniersMessages.NomDuMessage(b, n);
                if (nom != "?" || n == lisibles) return nom;
            }
            return "?";
        }

        /// <summary>Les premiers octets seulement : le nom du message est en tête.</summary>
        private static string NomDeTrame(Il2CppStructArray<byte> t)
        {
            int n = Math.Min(t.Length, DerniersMessages.OctetsLus);
            var b = new byte[n];
            for (int i = 0; i < n; i++) b[i] = t[i];
            return DerniersMessages.NomDuMessage(b, n);
        }

        private static void AvantHttp(Il2CppSystem.Net.Http.HttpRequestMessage request)
        {
            try
            {
                if (_j == null || request == null) return;
                _requeteEnCours = new RequeteSuivie
                {
                    Adresse = request.RequestUri?.ToString() ?? "?", Methode = request.Method?.Method ?? "?", Debut = DateTime.Now,
                };
                _j.Ligne(Niveaux.Info, Categories.Reseau, $"requête HTTP {_requeteEnCours.Methode} {_requeteEnCours.Adresse}");
                _j.Effet(r => r.Compter("requetes_http"));
            }
            catch { }
        }

        [ThreadStatic] private static RequeteSuivie _requeteEnCours;

        private static void ApresHttp(Il2CppSystem.Threading.Tasks.Task<Il2CppSystem.Net.Http.HttpResponseMessage> __result)
        {
            try
            {
                RequeteSuivie r = _requeteEnCours;
                _requeteEnCours = null;
                if (r == null || __result == null) return;
                r.Tache = __result;
                lock (_requetes) _requetes.Add(r);
            }
            catch { }
        }

        private static void AvantUnityWeb(UnityEngine.Networking.UnityWebRequest __instance)
        {
            try
            {
                if (_j == null || __instance == null) return;
                var r = new RequeteSuivie { Adresse = __instance.url ?? "?", Methode = __instance.method ?? "?", Debut = DateTime.Now, Unity = __instance };
                // Les fichiers lus sur le disque (Addressables, textes) : seulement s'ils échouent.
                if (!EstFichier(r.Adresse))
                {
                    _j.Ligne(Niveaux.Info, Categories.Reseau, $"requête Unity {r.Methode} {r.Adresse}");
                    _j.Effet(x => x.Compter("requetes_http"));
                }
                lock (_requetes) _requetes.Add(r);
            }
            catch { }
        }

        private static bool EstFichier(string adresse) =>
            adresse.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || adresse.StartsWith("jar:", StringComparison.OrdinalIgnoreCase)
            || (adresse.Length > 2 && adresse[1] == ':');

        // ------------------------------------------------------------------ à chaque image (fil du jeu)

        private static void SuivreReseau()
        {
            DateTime t = DateTime.Now;
            lock (_verrouCouches)
            {
                if (_couches.Count > 0)
                {
                    foreach (long id in _connexions.Identifiants)
                    {
                        if (!_couches.TryGetValue(id, out TcpConnectionLayer c)) continue;
                        string statut;
                        try { statut = c.m_status.ToString(); } catch { statut = SuiviConnexions.Libere; }
                        string ligne = _connexions.Lire(id, statut, t, out bool echec);
                        if (ligne == null) continue;
                        if (_connexions.Nom(id) == null) _couches.Remove(id);
                        if (echec)
                        {
                            _j.Entrer(new Entree { Heure = t, Niveau = Niveaux.Erreur, Categorie = Categories.Reseau, Texte = ligne });
                            _j.Effet(r => r.Compter("connexions_ratees"));
                        }
                        else
                        {
                            _j.Ligne(statut == SuiviConnexions.Connecte ? Niveaux.Info : Niveaux.Avert, Categories.Reseau, ligne);
                            if (statut != SuiviConnexions.Connecte) _j.Effet(r => r.Compter("deconnexions"));
                        }
                    }
                }
            }

            lock (_verrouCouches)
            {
                for (int i = _canaux.Count - 1; i >= 0; i--)
                {
                    CanalSuivi c = _canaux[i];
                    string statut;
                    try
                    {
                        if (c.Canal == null)
                        {
                            if (!c.Tache.IsCompleted) continue;
                            if (c.Tache.IsFaulted || c.Tache.IsCanceled) statut = SuiviConnexions.Deconnecte;
                            else { c.Canal = c.Tache.Result; statut = c.Canal != null && c.Canal.Active ? SuiviConnexions.Connecte : SuiviConnexions.Deconnecte; }
                        }
                        else statut = c.Canal.Active ? SuiviConnexions.Connecte : SuiviConnexions.Deconnecte;
                    }
                    catch { statut = SuiviConnexions.Libere; }
                    string ligne = _connexions.Lire(c.Id, statut, t, out bool echec);
                    if (_connexions.Nom(c.Id) == null) _canaux.RemoveAt(i);
                    if (ligne == null) continue;
                    if (echec)
                    {
                        string raison = "";
                        try { raison = Format.UneLigne(c.Tache.Exception?.InnerException?.Message ?? c.Tache.Exception?.Message); } catch { }
                        _j.Entrer(new Entree { Heure = t, Niveau = Niveaux.Erreur, Categorie = Categories.Reseau, Texte = ligne + (raison == "" ? "" : " : " + raison) });
                        _j.Effet(r => r.Compter("connexions_ratees"));
                    }
                    else if (statut == SuiviConnexions.Connecte) _j.Ligne(Niveaux.Info, Categories.Reseau, ligne);
                    else
                    {
                        // Avertissement et non erreur : le jeu ferme lui-même la connexion de l'écran
                        // des serveurs en entrant en jeu. Les messages d'avant disent si c'était voulu.
                        _j.Entrer(new Entree { Heure = t, Niveau = Niveaux.Avert, Categorie = Categories.Reseau, Texte = ligne, Messages = 20 });
                        _j.Effet(r => r.Compter("deconnexions"));
                    }
                }
            }

            List<RequeteSuivie> finies = null;
            lock (_requetes)
            {
                for (int i = _requetes.Count - 1; i >= 0; i--)
                {
                    RequeteSuivie r = _requetes[i];
                    bool fini;
                    try { fini = r.Tache != null ? r.Tache.IsCompleted : r.Unity.isDone; }
                    catch { fini = true; }
                    if (!fini && (t - r.Debut).TotalMinutes < 5) continue;
                    _requetes.RemoveAt(i);
                    (finies ??= new List<RequeteSuivie>()).Add(r);
                }
            }
            if (finies != null) foreach (RequeteSuivie r in finies) FinRequete(r, t);
        }

        private static void FinRequete(RequeteSuivie r, DateTime t)
        {
            string duree = SuiviConnexions.Ms((t - r.Debut).TotalMilliseconds);
            string resultat; bool rate;
            try
            {
                if (r.Tache != null)
                {
                    if (!r.Tache.IsCompleted) { resultat = "sans réponse après 5 min"; rate = true; }
                    else if (r.Tache.IsFaulted || r.Tache.IsCanceled)
                    {
                        resultat = r.Tache.IsCanceled ? "annulée" : "échec (" + Format.UneLigne(r.Tache.Exception?.Message) + ")";
                        rate = true;
                    }
                    else
                    {
                        int code = (int)r.Tache.Result.StatusCode;
                        resultat = "code " + code; rate = code >= 400;
                    }
                }
                else
                {
                    long code = r.Unity.responseCode;
                    string err = r.Unity.error;
                    rate = !string.IsNullOrEmpty(err) || code >= 400;
                    resultat = (code > 0 ? "code " + code : "") + (string.IsNullOrEmpty(err) ? "" : (code > 0 ? ", " : "") + err);
                    if (resultat == "") resultat = "terminée";
                    if (!rate && EstFichier(r.Adresse)) return;
                }
            }
            catch (Exception ex) { resultat = "illisible (" + ex.GetType().Name + ")"; rate = true; }

            string texte = $"{(r.Unity != null ? "requête Unity" : "requête HTTP")} {r.Methode} {r.Adresse} : {resultat} en {duree}";
            _j.Ligne(rate ? Niveaux.Erreur : Niveaux.Info, Categories.Reseau, texte);
            if (rate) _j.Effet(x => x.Compter("requetes_http_ratees"));
        }

        /// <summary>Appelé par le rappel de Unity (tout fil) : compte les échecs d'authentification.</summary>
        private static void SurveillerTexteUnity(string texte, DateTime t)
        {
            if (texte == null) return;
            if (texte.IndexOf("Authentication failed", StringComparison.Ordinal) >= 0)
                _j.Effet(r => r.Compter("echecs_authentification"));
            if (texte.IndexOf("synchronously", StringComparison.Ordinal) >= 0) _veille.Chargement(t);
        }
    }
}
