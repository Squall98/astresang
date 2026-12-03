using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Lancement
{
    /// <summary>Ce dont les étapes par défaut ont besoin (remplaçable pièce par pièce dans les tests).</summary>
    public sealed class ServicesLancement
    {
        public ClientLanceur Client { get; init; } = new();
        public ChercheurClient Chercheur { get; init; } = new();
        public IDemarreurJeu Demarreur { get; init; } = new DemarreurWindows(
            ReglagesLanceur.Actuels.MaximiserApres, ReglagesLanceur.Actuels.MaximiserAttenteMax, ReglagesLanceur.Actuels.SondeFenetreJeu);

        /// <summary>La surface de travail de l'écran (sans la barre des tâches), donnée au jeu au démarrage.</summary>
        public Func<(int Largeur, int Hauteur)> Ecran { get; init; } = () => (ReglagesLanceur.Actuels.LargeurEcranRepli, ReglagesLanceur.Actuels.HauteurEcranRepli);

        /// <summary>Les drapeaux des packs HD/4K pour ce jeu (vide si aucun n'est installé et vérifié).</summary>
        public Func<string, string> DrapeauxPacks { get; init; } = DrapeauxDesPacks;

        /// <summary>Les empreintes TLS acceptées pour le chat (D1a-28) : celles du profil, comme l'ancienne fenêtre.</summary>
        public Func<string[]> EmpreintesTls { get; init; } = () => UI.LauncherPreferences.EmpreintesTls;

        /// <summary>
        /// Le serveur d'à côté qui démarre peut-être encore (fenêtre ouverte tout de suite, DL-16) : attendu au plus
        /// <c>serveur.attente_avant_jouer_secondes</c> avant de lui demander son état.
        /// </summary>
        public Func<DemarrageServeur> Demarrage { get; init; } = () => DemarrageServeur.Actuel;

        /// <summary>Les réglages du lancement rapide (DL-16).</summary>
        public ReglagesRapides Rapides { get; init; } = ReglagesRapides.Actuels;

        /// <summary>Le préchauffage du jeu au clic (DL-16, L0) : (raison, dossier du jeu). Ne bloque jamais.</summary>
        public Action<string, string> Prechauffer { get; init; } = (raison, dossier) => Precalentado.Lanzar(raison, dossier);

        private static string DrapeauxDesPacks(string cheminClient)
        {
            try
            {
                return Packs.TexturePackService.ForClient(cheminClient)
                    .LaunchFlags(UI.LauncherPreferences.PackHd, UI.LauncherPreferences.Pack4k);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Launcher] Packs HD/4K illisibles, jeu lancé sans : {ex.Message}");
                return "";
            }
        }
    }

    /// <summary>Les six étapes du lancement, dans l'ordre, et leurs noms stables.</summary>
    public static class EtapesParDefaut
    {
        public const string Serveur = "serveur";
        public const string Client = "client";
        public const string Ticket = "ticket";
        public const string Arguments = "arguments";
        public const string Demarrage = "demarrage";
        public const string Surveillance = "surveillance";

        public static ChaineLancement Chaine(ServicesLancement s) => new ChaineLancement()
            .Ajouter(new EtapeServeur(s))
            .Ajouter(new EtapeClient(s))
            .Ajouter(new EtapeTicket(s))
            .Ajouter(new EtapeArguments(s))
            .Ajouter(new EtapeDemarrage(s))
            .Ajouter(new EtapeSurveillance(s));
    }

    /// <summary>
    /// Le serveur doit répondre AVANT de lancer : le mod du jeu décide une seule fois, au démarrage, s'il parle à
    /// ce serveur, en sondant le port HAAPI ; s'il n'y a personne, il part vers les serveurs officiels sans erreur.
    /// </summary>
    public sealed class EtapeServeur : IEtapeLancement
    {
        private readonly ServicesLancement _s;
        public EtapeServeur(ServicesLancement s) => _s = s;
        public string Nom => EtapesParDefaut.Serveur;

        public async Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            // DL-16 : « Jouer » cliqué pendant que le serveur d'à côté démarre encore : on l'attend (borné) plutôt que
            // de répondre « injoignable » à quelques secondes près.
            await _s.Demarrage().Attendre(_s.Rapides.AttenteAvantJouer, annuler).ConfigureAwait(false);
            var r = await _s.Client.Etat(annuler).ConfigureAwait(false);
            return r.Ok ? ResultatEtape.Suite() : ResultatEtape.Refus(r.Arrivee ? r.Motif : ContratLanceur.MotifInjoignable);
        }
    }

    /// <summary>Trouve <c>Dofus.exe</c> (<see cref="ChercheurClient"/>).</summary>
    public sealed class EtapeClient : IEtapeLancement
    {
        public const string MotifIntrouvable = "client-introuvable";
        private readonly ServicesLancement _s;
        public EtapeClient(ServicesLancement s) => _s = s;
        public string Nom => EtapesParDefaut.Client;

        public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            var r = _s.Chercheur.Chercher();
            if (!r.Trouve) return Task.FromResult(ResultatEtape.Refus(MotifIntrouvable));
            c.CheminClient = r.Chemin;

            // DL-16 (L0) : le launcher est peut-être ouvert depuis longtemps (l'antivirus oublie ce qu'il a vu après ses
            // mises à jour) : on repréchauffe, en parallèle du démarrage du jeu, qui charge ses DLL l'une après l'autre.
            // Déjà tout vu : quelques dixièmes, en arrière-plan.
            if (_s.Rapides.PrechauffageAuClic) _s.Prechauffer("jouer", Path.GetDirectoryName(r.Chemin) ?? "");
            return Task.FromResult(ResultatEtape.Suite());
        }
    }

    /// <summary>
    /// Le ticket de jeu de 60 s, à usage unique, demandé avec le jeton de CE PC [B2]. Si une étape suivante échoue,
    /// le compte est rendu tout de suite (<c>fin</c>) au lieu d'attendre que le ticket périme.
    /// </summary>
    public sealed class EtapeTicket : IEtapeDefaisable
    {
        private readonly ServicesLancement _s;
        public EtapeTicket(ServicesLancement s) => _s = s;
        public string Nom => EtapesParDefaut.Ticket;

        public async Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            var r = await _s.Client.Ticket(c.Jeton, c.Appareil, c.Idioma, annuler).ConfigureAwait(false);
            if (!r.Ok) return ResultatEtape.Refus(r.Motif, r.AttenteSecondes);

            c.Instance = (int)r.Nombre("instancia");
            c.Hash = r.Texte("hash");
            c.Compte = r.Nombre("compte");
            c.Role = (int)r.Nombre("role");
            c.Gele = r.Vrai("gele");
            c.MessageGel = r.Texte("messageGel");
            return c.Hash.Length == 0 ? ResultatEtape.Refus(ContratLanceur.MotifReponse) : ResultatEtape.Suite();
        }

        public Task Defaire(ContexteLancement c) => _s.Client.Fin(c.Jeton, c.Appareil);
    }

    /// <summary>
    /// La ligne de commande et les variables du jeu, exactement comme l'ancienne fenêtre
    /// (<see cref="LauncherService.ClientArguments(int,int,int,string,string,string)"/>) : ports de cette copie,
    /// ticket (<c>--hash</c>, <c>ZAAP_HASH</c>), empreinte TLS pour le chat (D1a-28), rôle.
    /// </summary>
    public sealed class EtapeArguments : IEtapeLancement
    {
        private readonly ServicesLancement _s;
        public EtapeArguments(ServicesLancement s) => _s = s;
        public string Nom => EtapesParDefaut.Arguments;

        public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            var (largeur, hauteur) = _s.Ecran();
            c.Arguments = LauncherService.ClientArguments(largeur, hauteur, c.Instance, c.Hash, c.Idioma, _s.DrapeauxPacks(c.CheminClient));
            foreach (var (cle, valeur) in Variables(c, _s.EmpreintesTls())) c.Environnement[cle] = valeur;
            return Task.FromResult(ResultatEtape.Suite());
        }

        /// <summary>Les variables d'environnement du jeu (lues par le Zaap et par le mod AstresangFix).</summary>
        public static (string, string)[] Variables(ContexteLancement c, string[] empreintesTls)
        {
            var inv = CultureInfo.InvariantCulture;
            return new[]
            {
                ("ZAAP_PORT", Instancia.Actual.PuertoZaap.ToString(inv)),
                ("ASTRESANG_HAAPI_PORT", Instancia.Actual.PuertoHaapi.ToString(inv)),
                ("ASTRESANG_GAME_PORT", Instancia.Actual.PuertoJuego.ToString(inv)),
                ("ASTRESANG_TLS_PIN", string.Join(",", empreintesTls)),
                ("ZAAP_HASH", c.Hash),
                ("ZAAP_GAME", "dofus"),
                ("ZAAP_RELEASE", "dofus3"),
                ("ZAAP_INSTANCE_ID", c.Instance.ToString(inv)),
                ("ZAAP_CAN_AUTH", "true"),
                ("ASTRESANG_ACCOUNT_ROLE", c.Role.ToString(inv)),
            };
        }
    }

    /// <summary>Démarre le jeu dans la minute du ticket.</summary>
    public sealed class EtapeDemarrage : IEtapeLancement
    {
        public const string MotifDemarrage = "demarrage";
        private readonly ServicesLancement _s;
        public EtapeDemarrage(ServicesLancement s) => _s = s;
        public string Nom => EtapesParDefaut.Demarrage;

        public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            IProcessusJeu? p;
            try { p = _s.Demarreur.Demarrer(c.CheminClient, c.Arguments, Path.GetDirectoryName(c.CheminClient) ?? "", c.Environnement); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Launcher] Le jeu n'a pas démarré : {ex.Message}");
                p = null;
            }
            if (p == null) return Task.FromResult(ResultatEtape.Refus(MotifDemarrage));
            c.Processus = p;
            Console.WriteLine($"[Launcher] Jeu {c.Instance} lancé pour le compte {c.Compte} (PID {p.Id}).");
            return Task.FromResult(ResultatEtape.Suite());
        }
    }

    /// <summary>À la fermeture du jeu, le compte est rendu au serveur tout de suite (<c>fin</c>).</summary>
    public sealed class EtapeSurveillance : IEtapeLancement
    {
        private readonly ServicesLancement _s;
        public EtapeSurveillance(ServicesLancement s) => _s = s;
        public string Nom => EtapesParDefaut.Surveillance;

        public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            if (c.Processus == null) return Task.FromResult(ResultatEtape.Suite());
            c.FinDuJeu = Rendre(c);
            return Task.FromResult(ResultatEtape.Suite());
        }

        private async Task Rendre(ContexteLancement c)
        {
            await c.Processus!.Fin.ConfigureAwait(false);
            try { await _s.Client.Fin(c.Jeton, c.Appareil).ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[Launcher] « fin » non envoyé : {ex.Message}"); }
        }
    }
}
