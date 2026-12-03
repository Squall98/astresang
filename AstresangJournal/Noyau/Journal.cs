using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace AstresangJournal.Noyau
{
    /// <summary>Les réglages du journal (valeurs du cahier 11.3 par défaut ; les tests les réduisent).</summary>
    public sealed class ReglagesJournal
    {
        public int SessionsGardees = Rotation.Garder;
        public long PlafondFichier = 5L * 1024 * 1024;
        public long FinGardee = 2L * 1024 * 1024;
        public int PlafondFile = 20000;
        public TimeSpan Passage = TimeSpan.FromMilliseconds(500);
        public TimeSpan Regroupement = TimeSpan.FromSeconds(10);
        public TimeSpan Resume = TimeSpan.FromSeconds(2);
        public TimeSpan Vivant = TimeSpan.FromSeconds(1);
        public int DerniersMessages = AstresangJournal.Noyau.DerniersMessages.Taille;
        /// <summary>Plafond de la copie des messages de Unity (son Player.log à elle).</summary>
        public long PlafondUnity = 5L * 1024 * 1024;
        public int PlafondFileUnity = 20000;
    }

    /// <summary>
    /// Le journal d'une session : une file en mémoire plafonnée, remplie par n'importe quel fil, et
    /// un fil d'écriture en arrière-plan qui nettoie, regroupe et écrit (cahier 11.3).
    /// </summary>
    /// <remarks>
    /// Règles (FAISABILITE.md, point 5) : le fil d'écriture est un fil .NET (<c>IsBackground</c>) qui
    /// ne touche jamais un objet IL2CPP ni Unity ; il passe toutes les 500 ms, et tout de suite après
    /// une erreur grave ; toutes les attentes sont bornées ; il ne retient jamais la fermeture du
    /// jeu. Après la demande de fermeture, il écrit « toujours vivant +N s » chaque seconde : si ces
    /// lignes durent, on voit où la fermeture s'arrête.
    /// </remarks>
    public sealed class Journal : IDisposable
    {
        private readonly string _dossier;
        private readonly Nettoyage _nettoyage;
        private readonly Func<DateTime> _horloge;
        private readonly ReglagesJournal _r;
        private readonly ConcurrentQueue<Entree> _file = new ConcurrentQueue<Entree>();
        private readonly AutoResetEvent _reveil = new AutoResetEvent(false);
        private readonly object _verrou = new object();
        private readonly Regroupeur _regroupeur;
        private readonly ConcurrentQueue<string> _fileUnity = new ConcurrentQueue<string>();
        private int _enFileUnity;
        private long _perduesUnity;
        private long _messagesRecopies;
        private FichierSession _fichier;
        private FichierSession _unity;
        private Thread _fil;
        private int _enFile;
        private long _perdues, _perduesEcrites;
        private long _carte;
        private volatile bool _arret;
        private volatile bool _fermeture;
        private DateTime _demandeFermeture, _dernierVivant, _dernierResume;
        private bool _resumeSale;

        public ResumeSession Resume { get; } = new ResumeSession();
        public string CheminJournal => _fichier?.Chemin;
        public string CheminResume { get; private set; }
        public string CheminDerniere => Path.Combine(_dossier, Rotation.Resume);
        public string Session => Resume.Session;
        public string CheminUnity => _unity?.Chemin;

        /// <summary>Les derniers messages réseau, recopiés sous chaque erreur et chaque gel.</summary>
        public DerniersMessages Messages { get; }

        /// <summary>Carte où se trouve le joueur, mise à jour par le fil du jeu ; notée sur les erreurs.</summary>
        public long Carte
        {
            get => Interlocked.Read(ref _carte);
            set => Interlocked.Exchange(ref _carte, value);
        }

        public Journal(string dossier, Nettoyage nettoyage, Func<DateTime> horloge = null, ReglagesJournal reglages = null)
        {
            _dossier = dossier;
            _nettoyage = nettoyage ?? new Nettoyage(null, null);
            _horloge = horloge ?? (() => DateTime.Now);
            _r = reglages ?? new ReglagesJournal();
            _regroupeur = new Regroupeur(_r.Regroupement);
            Messages = new DerniersMessages(_r.DerniersMessages);
        }

        /// <summary>
        /// Prépare le dossier : marque la session précédente si elle ne s'est pas fermée, fait
        /// tourner les anciennes, ouvre le nouveau fichier et écrit l'en-tête. Renvoie la phrase sur
        /// la session précédente (ou null). Le fil d'écriture n'est pas encore lancé.
        /// </summary>
        public string Ouvrir(DateTime debutProcessus, int processus, string versionMod)
        {
            Directory.CreateDirectory(_dossier);
            string precedente = null;
            try
            {
                string derniere = Rotation.Sessions(_dossier).LastOrDefault();
                if (derniere != null) precedente = ResumeSession.MarquerAnormale(Path.Combine(_dossier, derniere + ".json"));
                string p2 = ResumeSession.MarquerAnormale(CheminDerniere);
                precedente ??= p2;
            }
            catch (Exception ex) { precedente = "résumé de la session précédente illisible (" + ex.GetType().Name + ")"; }

            int retirees = 0;
            try { retirees = Rotation.Tourner(_dossier, _r.SessionsGardees - 1); } catch { }

            DateTime maintenant = _horloge();
            string nom = Rotation.NomLibre(_dossier, maintenant);
            _fichier = new FichierSession(Path.Combine(_dossier, nom + ".log"), _r.PlafondFichier, _r.FinGardee);
            CheminResume = Path.Combine(_dossier, nom + ".json");
            try
            {
                _unity = new FichierSession(Path.Combine(_dossier, Rotation.NomUnity(nom)), _r.PlafondUnity, _r.PlafondUnity * 2 / 5);
                _unity.Ecrire(_nettoyage.Nettoyer($"# Messages de Unity de la session {nom} (comme Player.log, mais pour cette copie du jeu seulement), nettoyés"));
            }
            catch { _unity = null; } // sans copie : le journal marche quand même

            Resume.Session = nom;
            Resume.DebutProcessus = debutProcessus;
            Resume.Processus = processus;
            Resume.VersionMod = versionMod;
            Resume.DernierSigneDeVie = maintenant;

            Brut($"# AstresangJournal {versionMod} | {nom} | processus {processus} lancé le {debutProcessus:yyyy-MM-dd HH:mm:ss.fff}");
            Brut("# Colonnes : heure | niveau | catégorie | texte [| carte=…] ; « (xN depuis HH:MM:SS) » = la même ligne N fois à la suite ; « à » = une fonction de la pile");
            Brut($"# Capture depuis {maintenant:HH:mm:ss.fff} (ce qui précède n'est que dans Player.log et MelonLoader\\Latest.log)"
                 + (retirees > 0 ? $" ; {retirees} ancienne(s) session(s) retirée(s), {_r.SessionsGardees} gardées" : ""));
            _fichier.Vider(true);
            EcrireResume();
            return precedente;
        }

        /// <summary>Lance le fil d'écriture.</summary>
        public void Demarrer()
        {
            if (_fil != null) return;
            _fil = new Thread(Boucle) { IsBackground = true, Name = "AstresangJournal", Priority = ThreadPriority.BelowNormal };
            _fil.Start();
        }

        // ------------------------------------------------------------------ entrées (tout fil)

        public void Entrer(Entree e)
        {
            if (e == null || _arret) return;
            if (Interlocked.Increment(ref _enFile) > _r.PlafondFile)
            {
                Interlocked.Decrement(ref _enFile);
                Interlocked.Increment(ref _perdues);
                return;
            }
            if (e.Carte == 0 && (Niveaux.EstErreur(e.Niveau) || e.Niveau == Niveaux.Avert)) e.Carte = Carte;
            _file.Enqueue(e);
            if (Niveaux.Grave(e.Niveau)) _reveil.Set();
        }

        /// <summary>
        /// Un message de Unity tel quel, pour la copie de la session (<c>unity-….log</c>) : Player.log
        /// est commun à toutes les copies du jeu, ce fichier-là non. Tout fil ; le texte est fabriqué ici.
        /// </summary>
        public void EntrerUnity(DateTime heure, int type, string texte, string pile)
        {
            if (_arret || _unity == null) return;
            if (Interlocked.Increment(ref _enFileUnity) > _r.PlafondFileUnity)
            {
                Interlocked.Decrement(ref _enFileUnity);
                Interlocked.Increment(ref _perduesUnity);
                return;
            }
            string t = heure.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " [" + NomType(type) + "] " + (texte ?? "").TrimEnd();
            if (!string.IsNullOrEmpty(pile) && type != LigneUnity.TypeLog) t += "\n" + pile.TrimEnd();
            _fileUnity.Enqueue(t);
        }

        private static string NomType(int type) => type switch
        {
            LigneUnity.TypeErreur => "Error",
            LigneUnity.TypeAssert => "Assert",
            LigneUnity.TypeAvert => "Warning",
            LigneUnity.TypeException => "Exception",
            _ => "Log",
        };

        public void Ligne(string niveau, string categorie, string texte) =>
            Entrer(Entree.Ligne(_horloge(), niveau, categorie, texte));

        /// <summary>Une étape du lancement ou de la fermeture : une ligne, et son heure dans le résumé.</summary>
        public void Etape(string jalon, string categorie, string texte, bool garderDerniere = false) =>
            Entrer(new Entree
            {
                Heure = _horloge(), Niveau = Niveaux.Etape, Categorie = categorie,
                Texte = texte ?? jalon, Jalon = jalon, JalonDernier = garderDerniere,
            });

        /// <summary>Change le résumé depuis le fil d'écriture (sans ligne).</summary>
        public void Effet(Action<ResumeSession> effet) =>
            Entrer(new Entree { Heure = _horloge(), Niveau = Niveaux.Info, Categorie = Categories.Journal, Effet = effet, Silencieuse = true });

        /// <summary>La fermeture commence : le fil d'écriture note désormais « toujours vivant ».</summary>
        public void DebutFermeture()
        {
            DateTime t = _horloge();
            Effet(r => { if (r.FermetureDemandee == default) r.FermetureDemandee = t; });
            if (!_fermeture) { _demandeFermeture = t; _dernierVivant = t; _fermeture = true; }
            _reveil.Set();
        }

        /// <summary>Fin normale (la fermeture ne peut plus être annulée) : le résumé passe à « normale ».</summary>
        public void FinNormale(string detail) =>
            Effet(r => { r.Fin = ResumeSession.FinNormale; r.FinDetail = detail; });

        /// <summary>
        /// Vide la file tout de suite sur le fil appelant (fermeture) : attente du verrou bornée à
        /// <paramref name="attenteMs"/>. Renvoie faux si le fil d'écriture tenait le verrou trop longtemps.
        /// </summary>
        public bool ViderMaintenant(int attenteMs)
        {
            if (_fichier == null) return false;
            if (!Monitor.TryEnter(_verrou, attenteMs)) { _reveil.Set(); return false; }
            try { Passage(true, true); return true; }
            finally { Monitor.Exit(_verrou); }
        }

        // ------------------------------------------------------------------ fil d'écriture

        private void Boucle()
        {
            while (!_arret)
            {
                try
                {
                    _reveil.WaitOne(_r.Passage);
                    if (_arret) break;
                    if (!Monitor.TryEnter(_verrou, 1000)) continue;
                    try { Passage(false, false); }
                    finally { Monitor.Exit(_verrou); }
                }
                catch { /* le fil ne doit jamais mourir */ }
            }
        }

        /// <summary>Un passage d'écriture. Appelé avec le verrou.</summary>
        private void Passage(bool disque, bool resumeForce)
        {
            if (_fichier == null) return;
            DateTime maintenant = _horloge();
            bool grave = false;
            while (_file.TryDequeue(out Entree e))
            {
                Interlocked.Decrement(ref _enFile);
                try { Traiter(e, ref grave); } catch { }
            }
            try { PassageUnity(disque); } catch { }
            try
            {
                foreach (string l in _regroupeur.Vider(maintenant, disque)) _fichier.Ecrire(l);

                long perdues = Interlocked.Read(ref _perdues);
                if (perdues > _perduesEcrites)
                {
                    _fichier.Ecrire(Format.Ligne(maintenant, Niveaux.Avert, Categories.Journal,
                        $"{perdues - _perduesEcrites} ligne(s) perdue(s) : la file du journal était pleine ({_r.PlafondFile})", 0));
                    _perduesEcrites = perdues;
                    Resume.LignesPerdues = perdues;
                    _resumeSale = true;
                }

                if (_fermeture && maintenant - _dernierVivant >= _r.Vivant)
                {
                    _dernierVivant = maintenant;
                    double s = (maintenant - _demandeFermeture).TotalSeconds;
                    _fichier.Ecrire(Format.Ligne(maintenant, Niveaux.Info, Categories.Fermeture,
                        $"toujours vivant +{s.ToString("0.0", CultureInfo.InvariantCulture)} s après la demande de fermeture", 0));
                }

                Resume.DernierSigneDeVie = maintenant;
                Resume.LignesSautees = _fichier.LignesSautees;
                _fichier.Vider(disque || grave);
                if (resumeForce || grave || _resumeSale || maintenant - _dernierResume >= _r.Resume) EcrireResume();
            }
            catch { }
        }

        private void Traiter(Entree e, ref bool grave)
        {
            if (e.Effet != null) { e.Effet(Resume); _resumeSale = true; }
            if (e.Jalon != null) { Resume.NoterEtape(e.Jalon, e.Heure, e.JalonDernier); _resumeSale = true; }
            if (e.Silencieuse) return;

            e.Texte = _nettoyage.Nettoyer(e.Texte);
            if (e.Pile != null)
                for (int i = 0; i < e.Pile.Length; i++) e.Pile[i] = _nettoyage.Nettoyer(e.Pile[i]);

            if (Niveaux.EstErreur(e.Niveau) || e.Niveau == Niveaux.Avert)
            {
                Resume.CompterErreur(e.Niveau, e.Categorie, e.Texte);
                if (Niveaux.Grave(e.Niveau)) grave = true;
                _resumeSale |= Niveaux.EstErreur(e.Niveau);
            }
            foreach (string l in _regroupeur.Ajouter(e)) _fichier.Ecrire(l);
            if (!_regroupeur.DerniereRegroupee) RecopierMessages(e);
        }

        /// <summary>
        /// Sous une erreur (ou un gel) : les messages réseau arrivés depuis la dernière recopie, pour
        /// savoir ce que faisait le joueur juste avant (cahier 11.3).
        /// </summary>
        private void RecopierMessages(Entree e)
        {
            if (e.Messages < 0 || (e.Messages == 0 && !Niveaux.EstErreur(e.Niveau))) return;
            var liste = Messages.Depuis(_messagesRecopies, e.Messages);
            if (liste.Count == 0) return;
            _messagesRecopies = liste[liste.Count - 1].Numero;
            long avant = liste[0].Numero - 1;
            _fichier.Ecrire($"    ┌ {liste.Count} dernier(s) message(s) réseau (n° {liste[0].Numero} à {_messagesRecopies}"
                            + (avant > 0 ? $", {avant} plus ancien(s) non recopié(s) ici" : "") + ") :");
            foreach (MessageReseau m in liste) _fichier.Ecrire("    │ " + m);
        }

        private void PassageUnity(bool disque)
        {
            if (_unity == null) return;
            bool ecrit = false;
            while (_fileUnity.TryDequeue(out string t))
            {
                Interlocked.Decrement(ref _enFileUnity);
                foreach (string l in t.Replace("\r\n", "\n").Split('\n')) _unity.Ecrire(_nettoyage.Nettoyer(l));
                ecrit = true;
            }
            long perdues = Interlocked.Exchange(ref _perduesUnity, 0);
            if (perdues > 0) { _unity.Ecrire($"# {perdues} message(s) perdu(s) : file pleine"); ecrit = true; }
            if (ecrit || disque) _unity.Vider(disque);
        }

        private void Brut(string ligne) => _fichier.Ecrire(_nettoyage.Nettoyer(ligne));

        private void EcrireResume()
        {
            _dernierResume = _horloge();
            _resumeSale = false;
            try
            {
                string json = Resume.EnJson();
                ResumeSession.EcrireFichier(CheminResume, json);
                ResumeSession.EcrireFichier(CheminDerniere, json);
            }
            catch { }
        }

        /// <summary>Arrête le fil (tests, ou décharge du mod sans fermeture du jeu) après un dernier passage.</summary>
        public void Dispose()
        {
            ViderMaintenant(1000);
            _arret = true;
            _reveil.Set();
            try { _fil?.Join(1000); } catch { }
            lock (_verrou) { _fichier?.Dispose(); _fichier = null; _unity?.Dispose(); _unity = null; }
        }
    }
}
