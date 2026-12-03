using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Security;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Compte;

namespace Astresang.Launcher.Ecrans
{
    /// <summary>Les écrans de la fenêtre (look A : Accueil, Jouer, Options en haut ; les autres s'y ouvrent).</summary>
    public enum EcranId { Accueil, Connexion, Code, Jouer, Options, Installation }

    /// <summary>Un personnage du compte, pour l'écran Jouer.</summary>
    public sealed record Personnage(long Id, string Nom, int Niveau, int Classe);

    /// <summary>Le compte connecté.</summary>
    public sealed record CompteConnecte(long Id, string Pseudo, int Role, bool DeuxFa, string Login = "");

    /// <summary>
    /// Ce que montre la fenêtre et ce que font ses boutons, sans aucun contrôle Avalonia : testable sans écran.
    /// Tout appel au serveur part hors du fil de l'interface (<see cref="ClientLanceur"/>) ; les résultats
    /// reviennent par <c>surLeFil</c> (le fil de l'interface dans la fenêtre, tout de suite dans les tests),
    /// puis <see cref="Change"/> prévient l'écran.
    /// </summary>
    public sealed class ControleurLanceur : IDisposable
    {
        private readonly ClientLanceur _client;
        private readonly SessionLanceur _session;
        private readonly ChercheurClient _chercheur;
        private readonly Func<ChaineLancement> _chaine;
        private readonly TextesLanceur _t;
        private readonly ReglagesLanceur _r;
        private readonly Action<Action> _surLeFil;
        private readonly CancellationTokenSource _arret = new();
        private readonly ComptesMemorises _comptes;
        private readonly INavigateur _navigateur;
        private readonly Func<Network.RefusCertificat?> _refusTls;
        private readonly Func<IReadOnlyList<string>> _illisibles;
        private readonly EntretienDuJeu? _entretien;
        private readonly bool _installe;

        /// <param name="comptes">Les comptes mémorisés (DL-10) ; null : ceux du profil.</param>
        /// <param name="navigateur">Le navigateur du joueur (« Se connecter avec le site », aide) ; null : celui de Windows.</param>
        /// <param name="refusTls">Le dernier certificat refusé par le relais (DL-10) ; null : celui de <see cref="Network.RemoteRelay"/>.</param>
        public ControleurLanceur(ClientLanceur client, SessionLanceur session, ChercheurClient chercheur, Func<ChaineLancement> chaine,
                                 TextesLanceur textes, ReglagesLanceur reglages, Action<Action> surLeFil,
                                 ComptesMemorises? comptes = null, INavigateur? navigateur = null,
                                 Func<Network.RefusCertificat?>? refusTls = null,
                                 Func<IReadOnlyList<string>>? fichiersIllisibles = null,
                                 EntretienDuJeu? entretien = null, bool installe = false, string? annonce = null)
        {
            _entretien = entretien;
            _installe = installe;
            Annonce = annonce ?? "";
            _illisibles = fichiersIllisibles ?? (() => FichierJson.Illisibles);
            _client = client; _session = session; _chercheur = chercheur; _chaine = chaine;
            _t = textes; _r = reglages; _surLeFil = surLeFil;
            _comptes = comptes ?? new ComptesMemorises(session.Magasin, reglages);
            _navigateur = navigateur ?? new NavigateurSysteme();
            _refusTls = refusTls ?? (() => Network.RemoteRelay.IsRunning ? Network.RemoteRelay.DernierRefus : null);
            Recherche = _chercheur.Chercher();
            ComptesSurCePc = _comptes.Liste;
        }

        // ─── L'état montré ──────────────────────────────────────────────────────────────────

        public event Action? Change;

        public EcranId Ecran { get; private set; } = EcranId.Accueil;

        /// <summary>null : pas encore de réponse ; vrai : le serveur répond.</summary>
        public bool? ServeurEnLigne { get; private set; }
        public string VersionServeur { get; private set; } = "";

        /// <summary>
        /// D1b-224 (L2) : la version du jeu montrée en bas : celle du client trouvé sur ce PC (son fichier
        /// <c>Dofus_Data\StreamingAssets\version</c>, 3.6.10.11), sinon celle que le serveur annonce, sinon celle du protocole.
        /// </summary>
        public string VersionDuJeu
        {
            get
            {
                if (Recherche.Trouve && VersionDuClient.Lire(DossierDuClient(Recherche.Chemin)) is { } installee) return installee;
                return VersionServeur.Length > 0 ? VersionServeur : Contract.Version;
            }
        }

        /// <summary>Le dossier du client à partir du chemin trouvé (l'exe du jeu, ou déjà son dossier).</summary>
        internal static string DossierDuClient(string chemin)
        {
            if (string.IsNullOrEmpty(chemin)) return "";
            if (System.IO.Directory.Exists(chemin)) return chemin;
            return System.IO.Path.GetDirectoryName(chemin) ?? "";
        }

        /// <summary>Le relais a refusé le certificat du serveur (DL-10) : « Hors ligne » ne suffit pas, on le dit.</summary>
        public bool CertificatRefuse { get; private set; }
        public string HoteRefuse { get; private set; } = "";

        /// <summary>Les comptes gardés sur ce PC, le dernier utilisé en tête (DL-10).</summary>
        public IReadOnlyList<CompteMemorise> ComptesSurCePc { get; private set; } = Array.Empty<CompteMemorise>();

        /// <summary>Mots de passe refusés à la suite ; au seuil (<c>connexion.echecs_avant_site</c>, 3), on renvoie au site.</summary>
        public int EchecsConnexion { get; private set; }
        public bool RenvoiSite { get; private set; }

        /// <summary>« Se connecter avec le site » en cours : le launcher attend le retour du navigateur.</summary>
        public bool AttenteSite { get; private set; }

        public CompteConnecte? Compte { get; private set; }
        public bool Gele { get; private set; }
        public string MessageGel { get; private set; } = "";
        public bool EmailManquant { get; private set; }

        public IReadOnlyList<Personnage> Personnages { get; private set; } = Array.Empty<Personnage>();
        public bool PersonnagesCharges { get; private set; }

        /// <summary>D1b-224 (L5) : la dernière liste vient bien du serveur (pas d'une erreur) : on peut s'y fier pour oublier un personnage disparu.</summary>
        public bool PersonnagesSurs { get; private set; }
        public long? PersonnageChoisi { get; private set; }

        /// <summary>Le défi en cours (code par e-mail ou 2FA) et sa raison (<c>nouveau-pc</c>, <c>2fa</c>…).</summary>
        public string Defi { get; private set; } = "";
        public string RaisonDefi { get; private set; } = "";

        public bool Occupe { get; private set; }
        /// <summary>Au moins un jeu lancé par ce launcher tourne encore.</summary>
        public bool EnJeu { get; private set; }

        /// <summary>
        /// Étape D1b-207 : les comptes dont un jeu lancé par ce launcher tourne (un par jeu ; touché seulement sur le fil
        /// de <see cref="Publier"/>). Un raccourci <c>--jouer</c> d'un autre compte ouvre un 2e jeu à côté, comme fermer puis
        /// rouvrir le launcher le permettait déjà ; jamais deux jeux du même compte.
        /// </summary>
        private readonly List<long> _comptesEnJeu = new();

        /// <summary>Combien de jeux ce launcher a lancés (la fenêtre se réduit à chacun).</summary>
        public int JeuxLances { get; private set; }

        /// <summary>Un jeu de ce compte, lancé par ce launcher, tourne-t-il ?</summary>
        public bool CompteEnJeu(long compte) { lock (_comptesEnJeu) return _comptesEnJeu.Contains(compte); }

        private void JeuOuvert(long compte) { lock (_comptesEnJeu) _comptesEnJeu.Add(compte); EnJeu = true; JeuxLances++; }

        private void JeuFerme(long compte) { lock (_comptesEnJeu) { _comptesEnJeu.Remove(compte); EnJeu = _comptesEnJeu.Count > 0; } }

        /// <summary>La phrase d'état (sous un formulaire, dans la barre), déjà traduite.</summary>
        public string Message { get; private set; } = "";
        public bool MessageEstErreur { get; private set; }

        /// <summary>L'étape du lancement en cours (<c>lancement.etape.*</c>), ou vide.</summary>
        public string EtapeLancement { get; private set; } = "";

        /// <summary>
        /// DL-18 (défaut n° 3 de la recette DL-17) : une étape longue (téléchargement du jeu, mise à jour) dit où elle en est ;
        /// la barre du bas montre alors sa barre de progression. <see cref="Avancement"/> null : barre « en cours » sans chiffre.
        /// </summary>
        public bool AvancementEnCours { get; private set; }
        public double? Avancement { get; private set; }

        /// <summary>
        /// DL-18 (défaut n° 8) : les fichiers de réglages trouvés illisibles depuis le démarrage (chemin complet) ; la barre
        /// du bas le dit au joueur au lieu de se taire.
        /// </summary>
        public IReadOnlyList<string> FichiersIllisibles => _illisibles();

        public ResultatRecherche Recherche { get; private set; }

        /// <summary>Lot L01 : ce qu'il faut dire dès l'ouverture (« l'ancienne version du launcher est revenue »), ou vide.</summary>
        public string Annonce { get; private set; }

        /// <summary>Launcher installé, jeu pas encore là : « Jouer » le télécharge (lot L01).</summary>
        public bool JeuATelecharger => _installe && !Recherche.Trouve;

        /// <summary>Lot L01 : « Réparer les fichiers » et les décors se posent dans Options.</summary>
        public bool PeutEntretenir => _entretien != null;

        /// <summary>« Réparer les fichiers » des Options ; jamais pendant un lancement ni en jeu.</summary>
        public Task<Distribution.ResultatDistribution> Reparer(IProgress<Distribution.ProgresDistribution>? progres, CancellationToken annuler)
            => Entretenir(e => e.ReparerAsync(progres, annuler));

        /// <summary>« Installer les décors choisis » des Options.</summary>
        public Task<Distribution.ResultatDistribution> InstallerDecors(IProgress<Distribution.ProgresDistribution>? progres, CancellationToken annuler)
            => Entretenir(e => e.InstallerDecorsAsync(progres, annuler));

        private async Task<Distribution.ResultatDistribution> Entretenir(Func<EntretienDuJeu, Task<Distribution.ResultatDistribution>> geste)
        {
            if (_entretien == null) throw new Distribution.DistributionException(Distribution.MotifsDistribution.NonConfiguree);
            if (EnJeu || Interlocked.Exchange(ref _entretienEnCours, 1) != 0)
                throw new Distribution.DistributionException(Distribution.MotifsDistribution.JeuOuvert);
            Publier(() => Occupe = true);
            try { return await geste(_entretien).ConfigureAwait(false); }
            finally
            {
                Interlocked.Exchange(ref _entretienEnCours, 0);
                var trouve = _chercheur.Chercher();
                Publier(() => { Occupe = false; Recherche = trouve; });
            }
        }

        private int _entretienEnCours;

        public TextesLanceur Textes => _t;

        /// <summary>Le code d'appareil de ce PC (DL-09), à donner au staff pour déclarer un foyer ; vide si le matériel est illisible.</summary>
        public string CodeAppareil => _session.CodeAppareil;

        /// <summary>
        /// « Le jeu ne se lance pas ? » (DL-15, branché par la recette DL-17) : versions et journaux nettoyés envoyés avec le
        /// jeton de la session, puis le formulaire du site ouvert prérempli.
        /// </summary>
        public Task<Rapports.ResultatSignalement> SignalerLeLancement(CancellationToken annuler)
            => new Rapports.SignalerLancement().EnvoyerAsync(_jeton, _session.Appareil, Recherche.Trouve ? Recherche.Chemin : null, _r.Langue, annuler);

        /// <summary>L'adresse du serveur et les empreintes de sa clé (Options, DL-10).</summary>
        public ServeurDistant Serveur => new(_session.Magasin);

        /// <summary>« Enregistrer » à côté de l'adresse du serveur : vérifié, gardé, appliqué au prochain démarrage du launcher.</summary>
        public bool EnregistrerServeur(string adresse, string empreintes)
        {
            var res = Serveur.Enregistrer(adresse, empreintes);
            Publier(() => Dire(_t.T(res.CleMessage, res.Detail), !res.Ok));
            return res.Ok;
        }

        // ─── Démarrage et état du serveur ───────────────────────────────────────────────────

        /// <summary>
        /// Lance la sonde du serveur et reprend la connexion mémorisée, sans attendre. Avec <paramref name="compteDemande"/>
        /// (<c>--jouer</c>, étape D1b-207) : ce compte gardé à la place, puis le jeu (<see cref="JouerAvecCompte"/>).
        /// </summary>
        public void Demarrer(string? compteDemande = null)
        {
            // DL-18 (défaut n° 8) : les réglages des mises à jour se lisent dès l'ouverture, pas seulement au clic sur Jouer :
            // un fichier d'à côté abîmé se voit tout de suite dans la barre du bas.
            Distribution.ReglagesDistribution.Charger();
            FichierJson.Illisible += SurIllisible;
            Publier(() => ComptesSurCePc = _comptes.Liste);
            _ = BoucleEtat(_arret.Token);
            if (compteDemande != null) _ = JouerAvecCompte(compteDemande);
            else if (_session.JetonMemorise.Length > 0) _ = Reprendre();
        }

        /// <summary>Un fichier vient d'être trouvé illisible (n'importe quel fil) : la fenêtre se redessine.</summary>
        private void SurIllisible(string chemin) => Publier(() => { });

        public async Task SonderServeur()
        {
            var r = await _client.Etat(_arret.Token).ConfigureAwait(false);
            var refus = r.Ok ? null : _refusTls();
            Publier(() =>
            {
                ServeurEnLigne = r.Ok;
                if (r.Ok) VersionServeur = r.Texte("version");
                CertificatRefuse = refus != null;
                HoteRefuse = refus?.Hote ?? "";
            });
        }

        private async Task BoucleEtat(CancellationToken arret)
        {
            while (!arret.IsCancellationRequested)
            {
                try { await SonderServeur().ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                try { await Task.Delay(_r.IntervalleEtat, arret).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        public Task Reprendre() => Reprendre(_session.JetonMemorise, auDemarrage: true);

        /// <summary>
        /// Entre avec un jeton gardé (démarrage, ou un clic sur un compte de la liste) : <c>reprendre</c>, et les 30 jours
        /// repartent. Refusé (jeton périmé, mot de passe changé, « déconnecter partout », autre PC) : ce compte est oublié.
        /// </summary>
        private async Task Reprendre(string jeton, bool auDemarrage)
        {
            if (jeton.Length == 0) return;
            Publier(() => { Occupe = true; Dire(_t.T("connexion.reprise"), false); });
            var r = await _client.Reprendre(jeton, _session.Appareil, _arret.Token).ConfigureAwait(false);
            if (r.Ok)
            {
                _session.Memoriser(jeton);
                Connecte(r, jeton);
                Publier(() => { if (!auDemarrage || Ecran is EcranId.Connexion or EcranId.Code) Ecran = EcranId.Jouer; });
                await ChargerPersonnages().ConfigureAwait(false);
                return;
            }
            // Le serveur a dit non (jeton périmé, mot de passe changé, autre PC…) : on oublie. Silence ou attente : on garde.
            if (r.Arrivee && r.Motif != ContratLanceur.MotifAttente && r.Motif != ContratLanceur.MotifService)
            {
                if (!auDemarrage || jeton == _jeton) { SessionPerdue(jeton, r.Motif); return; }
                Oublier(jeton);
            }
            Publier(() =>
            {
                Occupe = false;
                ComptesSurCePc = _comptes.Liste;
                if (!auDemarrage) Ecran = EcranId.Connexion;
                Dire(r.Arrivee ? _t.Motif(r.Motif, r.AttenteSecondes) : (auDemarrage ? "" : _t.Motif(r.Motif)), r.Arrivee || !auDemarrage);
            });
        }

        /// <summary>Un clic sur un compte de « Comptes sur ce PC » : entrée directe, sans mot de passe.</summary>
        public Task EntrerAvec(long compte)
        {
            if (Occupe) return Task.CompletedTask;
            var c = _comptes.ParId(compte);
            return c == null ? Task.CompletedTask : Reprendre(c.Jeton, auDemarrage: false);
        }

        /// <summary>
        /// Étape D1b-207 : un raccourci du bureau (<c>--jouer &lt;identifiant&gt;</c>, au démarrage ou relayé par un 2e démarrage).
        /// Le compte gardé sur ce PC qui répond à l'identifiant entre avec sa clé (comme un clic dans « Comptes sur ce PC »),
        /// puis le jeu part comme le bouton JOUER (même chaîne, même entrée directe). Compte pas gardé, clé refusée ou
        /// expirée : l'écran de connexion, avec la raison. Jamais de mot de passe.
        /// </summary>
        public async Task JouerAvecCompte(string identifiant)
        {
            // Le serveur d'à côté peut encore démarrer : sans lui, la clé serait jugée « hors ligne » trop tôt.
            Publier(() => Dire(_t.T("raccourci.enCours", identifiant), false));
            try { await DemarrageServeur.Actuel.Pret.WaitAsync(_arret.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            var c = JouerParRaccourci.Trouver(_comptes.Liste, identifiant);
            if (c == null)
            {
                Publier(() =>
                {
                    ComptesSurCePc = _comptes.Liste;
                    if (Compte == null) Ecran = EcranId.Connexion;
                    Dire(_t.T("raccourci.compteInconnu", identifiant), true);
                });
                return;
            }
            string nom = c.Pseudo.Length > 0 ? c.Pseudo : identifiant;
            // Un jeu d'un autre compte peut tourner : celui-ci s'ouvre à côté. Jamais deux jeux du même compte.
            bool dejaEnJeu = CompteEnJeu(c.Id);
            if (dejaEnJeu || Occupe || Volatile.Read(ref _entretienEnCours) != 0)
            {
                Publier(() => Dire(_t.T(dejaEnJeu ? "raccourci.dejaEnJeu" : "raccourci.occupe", nom), true));
                return;
            }

            if (Compte?.Id != c.Id || _jeton.Length == 0)
            {
                // Un autre compte était ouvert : ses personnages ne doivent pas servir à l'entrée directe de celui-ci.
                if (Compte != null) Publier(() => { Personnages = Array.Empty<Personnage>(); PersonnagesCharges = false; PersonnageChoisi = null; });
                await Reprendre(c.Jeton, auDemarrage: false).ConfigureAwait(false);
                if (_jeton != c.Jeton)
                {
                    // Reprendre a déjà mis la raison (motif du serveur) dans Message : on la reprend, sur le même fil.
                    Publier(() => { Ecran = EcranId.Connexion; Dire(_t.T("raccourci.entreeRatee", nom, Message), true); });
                    return;
                }
            }

            // Sur le fil de l'interface, après l'état du compte et de ses personnages publié par la reprise.
            var fin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _surLeFil(() => Jouer(aCote: true).ContinueWith(_ => fin.TrySetResult(), TaskScheduler.Default));
            await fin.Task.ConfigureAwait(false);
        }

        /// <summary>« Oublier ce compte » : retiré de ce PC, et le serveur oublie son jeton.</summary>
        public async Task OublierCompte(long compte)
        {
            var c = _comptes.ParId(compte);
            if (c == null) return;
            Oublier(c.Jeton);
            Publier(() => ComptesSurCePc = _comptes.Liste);
            await _client.Deconnexion(c.Jeton, _session.Appareil).ConfigureAwait(false);
        }

        private void Oublier(string jeton)
        {
            _comptes.Retirer(jeton);
            if (_session.JetonMemorise == jeton) _session.Oublier();
        }

        // ─── Navigation ─────────────────────────────────────────────────────────────────────

        /// <summary>Ouvre un écran. « Jouer » sans compte ouvre la connexion (« Compte » fusionné dans « Jouer », DL-01).</summary>
        public void Naviguer(EcranId ecran)
        {
            if (ecran == EcranId.Jouer && Compte == null) ecran = Defi.Length > 0 ? EcranId.Code : EcranId.Connexion;
            Publier(() => { Ecran = ecran; if (!Occupe) Dire("", false); });
        }

        // ─── Connexion ──────────────────────────────────────────────────────────────────────

        private bool _rester = true;

        public async Task SeConnecter(string identifiant, string motDePasse, bool rester)
        {
            if (Occupe) return;
            if (identifiant.Trim().Length == 0 || motDePasse.Length == 0)
            {
                Publier(() => Dire(_t.T("connexion.champsVides"), true));
                return;
            }
            _rester = rester;
            Publier(() => { Occupe = true; Dire(_t.T("connexion.enCours"), false); });
            var r = await _client.Connexion(identifiant.Trim(), motDePasse, _session.Appareil, _t.T("appareil.nom"), _arret.Token).ConfigureAwait(false);
            await Suite(r).ConfigureAwait(false);
        }

        public async Task ValiderCode(string code)
        {
            if (Occupe) return;
            if (code.Trim().Length == 0) { Publier(() => Dire(_t.T("code.vide"), true)); return; }
            Publier(() => { Occupe = true; Dire(_t.T("code.enCours"), false); });
            var r = await _client.Code(Defi, code.Trim(), _arret.Token).ConfigureAwait(false);
            await Suite(r).ConfigureAwait(false);
        }

        // ─── « Se connecter avec le site » (DL-10, RF.17, S8.9) ──────────────────────────────

        private CancellationTokenSource? _site;

        /// <summary>
        /// Ouvre le site dans le navigateur ; mot de passe, code « nouveau PC » et 2FA se tapent là-bas. Le launcher
        /// attend le retour sur 127.0.0.1 puis se connecte tout seul, sans fenêtre de confirmation. Le compte est gardé
        /// sur ce PC si le serveur le permet (jamais le staff).
        /// </summary>
        public async Task SeConnecterAvecLeSite()
        {
            if (Occupe) return;
            var annuler = CancellationTokenSource.CreateLinkedTokenSource(_arret.Token);
            Interlocked.Exchange(ref _site, annuler)?.Dispose();
            _rester = true;
            Publier(() => { Occupe = true; AttenteSite = true; Dire(_t.T("site.enCours"), false); });
            var parcours = new ConnexionParLeSite(_client, _navigateur, _r, _t);
            parcours.NavigateurOuvert += () => Publier(() => Dire(_t.T("site.attente"), false));
            ReponseLanceur r;
            try { r = await parcours.Connecter(_session.Appareil, _t.T("appareil.nom"), annuler.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { r = new ReponseLanceur { Arrivee = true, Motif = ConnexionParLeSite.MotifAnnule }; }
            Publier(() => AttenteSite = false);
            if (r.Ok && r.Texte("etat") != ContratLanceur.EtatOk)
                r = new ReponseLanceur { Arrivee = true, Motif = ContratLanceur.MotifReponse }; // le site a déjà fait les codes
            await Suite(r).ConfigureAwait(false);
        }

        /// <summary>« Annuler » pendant l'attente du site : l'écoute se ferme, rien n'est gardé.</summary>
        public void AnnulerSite()
        {
            try { _site?.Cancel(); } catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// Le renvoi au site après trop d'essais (« Mot de passe oublié ? ») : la page d'aide du site
        /// (<see cref="ReglagesLanceur.LienMotDePasseOublie"/> : réglage, serveur, ou site + <c>connexion.chemin_aide</c>,
        /// D1b-224). Sans site connu : faux, l'écran propose alors « Se connecter avec le site ».
        /// </summary>
        public bool OuvrirAideDuSite()
        {
            string lien = _r.LienMotDePasseOublie;
            if (!UI.Accueil.SourceAccueil.LienSur(lien)) return false;
            return _navigateur.Ouvrir(lien);
        }

        /// <summary>Le site est-il connu (bouton « Mot de passe oublié ? » montré) ?</summary>
        public bool SiteConnu => UI.Accueil.SourceAccueil.LienSur(_r.LienMotDePasseOublie);

        public void RetourALaConnexion() => Publier(() => { Defi = ""; RaisonDefi = ""; Ecran = EcranId.Connexion; Dire("", false); });

        /// <summary>Le seuil du renvoi au site (réglage <c>connexion.echecs_avant_site</c>, 3).</summary>
        public int SeuilRenvoiSite => Math.Max(1, _r.Entier("connexion.echecs_avant_site", 3));

        private async Task Suite(ReponseLanceur r)
        {
            if (!r.Ok)
            {
                Publier(() =>
                {
                    Occupe = false; AttenteSite = false;
                    if (r.Motif == ContratLanceur.MotifIdentifiants) EchecsConnexion++;
                    RenvoiSite = EchecsConnexion >= SeuilRenvoiSite || r.Motif == ContratLanceur.MotifAttente;
                    Dire(EchecsConnexion >= SeuilRenvoiSite && r.Motif == ContratLanceur.MotifIdentifiants
                        ? _t.T("connexion.renvoiSite", EchecsConnexion)
                        : _t.Motif(r.Motif, r.AttenteSecondes), true);
                });
                return;
            }
            switch (r.Texte("etat"))
            {
                case ContratLanceur.EtatOk:
                    string jeton = r.Texte("jeton");
                    if (_rester && r.Vrai("memoriser")) _session.Memoriser(jeton); else _session.Oublier();
                    Connecte(r, jeton);
                    Publier(() => { Defi = ""; RaisonDefi = ""; Ecran = EcranId.Jouer; EchecsConnexion = 0; RenvoiSite = false; AttenteSite = false; });
                    await ChargerPersonnages().ConfigureAwait(false);
                    break;
                case ContratLanceur.EtatCodeEmail:
                case ContratLanceur.Etat2fa:
                    string raison = r.Texte("etat") == ContratLanceur.Etat2fa ? ContratLanceur.Etat2fa : r.Texte("raison");
                    Publier(() => { Occupe = false; Defi = r.Texte("defi"); RaisonDefi = raison; Ecran = EcranId.Code; Dire("", false); });
                    break;
                case ContratLanceur.EtatCaptcha:
                    // Pas de captcha dans le launcher (11.13) : le site le montre, on y renvoie.
                    Publier(() => { Occupe = false; RenvoiSite = true; Dire(_t.T("connexion.captcha"), true); });
                    break;
                default:
                    Publier(() => { Occupe = false; Dire(_t.Motif(ContratLanceur.MotifReponse), true); });
                    break;
            }
        }

        private string _jeton = "";

        private void Connecte(ReponseLanceur r, string jeton)
        {
            _jeton = jeton; // tout de suite : le chargement des personnages qui suit en a besoin
            CompteConnecte? compte = null;
            if (r.Corps.ValueKind == JsonValueKind.Object && r.Corps.TryGetProperty("compte", out var c) && c.ValueKind == JsonValueKind.Object)
            {
                compte = new CompteConnecte(
                    c.TryGetProperty("id", out var id) && id.TryGetInt64(out long i) ? i : 0,
                    c.TryGetProperty("pseudo", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "",
                    c.TryGetProperty("role", out var ro) && ro.TryGetInt32(out int rr) ? rr : 0,
                    c.TryGetProperty("deuxFa", out var d) && d.ValueKind == JsonValueKind.True,
                    c.TryGetProperty("login", out var lo) && lo.ValueKind == JsonValueKind.String ? lo.GetString() ?? "" : "");
            }
            if (r.Vrai("memoriser") && _session.JetonMemorise == jeton && compte != null)
                _comptes.Garder(compte.Id, compte.Pseudo, jeton, compte.Login);
            Publier(() =>
            {
                ComptesSurCePc = _comptes.Liste;
                Compte = compte ?? new CompteConnecte(0, "", 0, false);
                Gele = r.Vrai("gele");
                MessageGel = r.Texte("messageGel");
                EmailManquant = r.Vrai("emailManquant");
                Occupe = false;
                Dire("", false);
            });
        }

        public async Task SeDeconnecter()
        {
            string jeton = _jeton;
            _jeton = "";
            _session.Oublier();
            _comptes.Retirer(jeton); // contrat : « le launcher retire aussi le compte de sa liste »
            Publier(() =>
            {
                ComptesSurCePc = _comptes.Liste;
                Compte = null; Personnages = Array.Empty<Personnage>(); PersonnagesCharges = false;
                PersonnageChoisi = null; Ecran = EcranId.Connexion; Dire("", false);
            });
            if (jeton.Length > 0) await _client.Deconnexion(jeton, _session.Appareil).ConfigureAwait(false);
        }

        // ─── Personnages ────────────────────────────────────────────────────────────────────

        public async Task ChargerPersonnages()
        {
            if (_jeton.Length == 0) return;
            var r = await _client.Personnages(_jeton, _session.Appareil, _arret.Token).ConfigureAwait(false);
            var liste = new List<Personnage>();
            if (r.Ok && r.Corps.TryGetProperty("personajes", out var tous) && tous.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in tous.EnumerateArray())
                {
                    liste.Add(new Personnage(
                        p.TryGetProperty("id", out var id) && id.TryGetInt64(out long i) ? i : 0,
                        p.TryGetProperty("nombre", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "",
                        p.TryGetProperty("nivel", out var l) && l.TryGetInt32(out int niv) ? niv : 1,
                        p.TryGetProperty("raza", out var c) && c.TryGetInt32(out int cl) ? cl : 0));
                }
            }
            Publier(() =>
            {
                Personnages = liste;
                PersonnagesCharges = true;
                PersonnagesSurs = r.Ok;
                if (PersonnageChoisi == null && liste.Count > 0) PersonnageChoisi = liste[0].Id;
                if (!r.Ok) Dire(_t.T("jouer.erreur", _t.Motif(r.Motif)), true);
            });
        }

        public void Choisir(long personnage) => Publier(() => PersonnageChoisi = personnage);

        // ─── Le jeu ─────────────────────────────────────────────────────────────────────────

        public void RechercherLeJeu() => Publier(() => Recherche = _chercheur.Chercher());

        public bool ChoisirLeJeu(string chemin)
        {
            bool ok = _chercheur.Choisir(chemin);
            Publier(() =>
            {
                Recherche = _chercheur.Chercher();
                Dire(ok ? _t.T("installation.trouve", EcranBase.CheminLisible(Recherche.Chemin)) : _t.T("installation.invalide"), !ok);
                if (ok && Ecran == EcranId.Installation) Ecran = Compte == null ? EcranId.Accueil : EcranId.Jouer;
            });
            return ok;
        }

        /// <summary>« Jouer » : connexion d'abord, puis la chaîne de lancement, hors du fil de l'interface.</summary>
        public Task Jouer() => Jouer(aCote: false);

        /// <param name="aCote">
        /// Étape D1b-207 (raccourci <c>--jouer</c>) : un jeu d'un autre compte peut déjà tourner, celui-ci s'ouvre à côté.
        /// Le bouton JOUER garde la règle d'avant (rien tant qu'un jeu tourne).
        /// </param>
        private async Task Jouer(bool aCote)
        {
            if (Occupe || Volatile.Read(ref _entretienEnCours) != 0) return;
            if (EnJeu && !(aCote && Compte != null && !CompteEnJeu(Compte.Id))) return;
            Annonce = "";
            if (Compte == null) { Naviguer(EcranId.Jouer); return; }
            long compteDuJeu = Compte.Id;

            var chaine = _chaine();
            chaine.Progres += (nom, _, _) => Publier(() => { EtapeLancement = nom; AvancementEnCours = false; Avancement = null; Dire(_t.T("lancement.etape." + nom), false); });
            var contexte = new ContexteLancement { Jeton = _jeton, Appareil = _session.Appareil, Idioma = _r.Langue };
            // DL-18 (défaut n° 3) : la phrase et la barre de progression d'une étape longue (téléchargement du jeu).
            contexte.Avancement = (phrase, fraction) => Publier(() =>
            {
                if (!Occupe) return; // arrivé après la fin du lancement : plus rien à montrer
                AvancementEnCours = true; Avancement = fraction; Dire(phrase, false);
            });

            Publier(() => { Occupe = true; Dire(_t.T("barre.enCours"), false); });
            var res = await Task.Run(() => chaine.Lancer(contexte, _arret.Token)).ConfigureAwait(false);

            if (!res.Ok)
            {
                // Jeton refusé au moment de jouer (mot de passe changé, « déconnecter partout »…) : ce compte est oublié.
                if (res.Motif == ContratLanceur.MotifSession) { SessionPerdue(contexte.Jeton); return; }
                Publier(() =>
                {
                    Occupe = false; EtapeLancement = ""; AvancementEnCours = false; Avancement = null;
                    if (res.Motif == EtapeClient.MotifIntrouvable) { Recherche = _chercheur.Chercher(); Ecran = EcranId.Installation; }
                    // Une étape peut donner sa propre phrase (DL-12 : le nom du mod refusé) ; sinon la phrase du motif.
                    Dire(UI.Controle.MessageRefus.Lire(contexte) ?? _t.T("lancement.echec", _t.Motif(res.Motif, res.AttenteSecondes)), true);
                });
                return;
            }

            // Recette DL-17 : le jeu a pu être posé par le premier téléchargement pendant ce lancement ; la recherche faite à
            // l'ouverture disait « introuvable » (barre et bouton d'aide) jusqu'à « Chercher à nouveau ».
            var trouve = _chercheur.Chercher();
            Publier(() => { Occupe = false; JeuOuvert(compteDuJeu); EtapeLancement = ""; AvancementEnCours = false; Avancement = null; Recherche = trouve; Dire(_t.T("lancement.reussi"), false); });
            _ = contexte.FinDuJeu.ContinueWith(_ => ApresLeJeu(contexte.Jeton, compteDuJeu), TaskScheduler.Default);
        }

        /// <summary>
        /// Le jeu s'est fermé : on demande au serveur si la connexion vaut toujours (réglage
        /// <c>comptes.verifier_apres_jeu</c>). Un mot de passe changé sort le jeu (A7, côté serveur) et révoque le jeton :
        /// le launcher l'apprend ici, oublie le compte et rouvre la connexion avec la phrase du motif. Sinon, la liste
        /// des personnages est relue (étape D1b-202).
        /// </summary>
        private async Task ApresLeJeu(string jeton, long compte)
        {
            Publier(() => { JeuFerme(compte); Dire("", false); });
            if (jeton.Length == 0 || jeton != _jeton) return;
            if (_r.Oui("comptes.verifier_apres_jeu", true))
            {
                var r = await _client.Reprendre(jeton, _session.Appareil, _arret.Token).ConfigureAwait(false);
                if (r.Arrivee && r.Motif == ContratLanceur.MotifSession) { SessionPerdue(jeton); return; }
            }
            // Étape D1b-202 : un personnage créé (ou monté de niveau) en jeu apparaît dans « Mes personnages ».
            await ChargerPersonnages().ConfigureAwait(false);
        }

        private void SessionPerdue(string jeton, string motif = ContratLanceur.MotifSession)
        {
            Oublier(jeton);
            if (_jeton == jeton) _jeton = "";
            Publier(() =>
            {
                Occupe = false; EtapeLancement = ""; AvancementEnCours = false; Avancement = null;
                lock (_comptesEnJeu) EnJeu = _comptesEnJeu.Count > 0; // les jeux des autres comptes tournent encore
                Personnages = Array.Empty<Personnage>(); PersonnagesCharges = false; PersonnageChoisi = null;
                ComptesSurCePc = _comptes.Liste;
                Ecran = EcranId.Connexion;
                Dire(_t.Motif(motif), true);
                // Last: whoever watches Compte from another thread (the tests) then sees the whole new state.
                Compte = null;
            });
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        private void Dire(string message, bool erreur) { Message = message; MessageEstErreur = erreur; }

        private void Publier(Action a) => _surLeFil(() => { a(); Change?.Invoke(); });

        public void Dispose()
        {
            FichierJson.Illisible -= SurIllisible;
            _arret.Cancel();
            _site?.Dispose();
        }
    }
}
