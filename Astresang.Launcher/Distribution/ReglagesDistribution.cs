using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Astresang.Manifeste;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Distribution
{
    /// <summary>
    /// Les réglages des mises à jour signées (étape DL-08) : <c>Distribution/distribution.json</c> embarqué, recouvert par
    /// le fichier du même nom à côté de l'exe (clé par clé, comme <see cref="ReglagesLanceur"/>). Chaque lecture garde sa
    /// valeur de repli dans le code.
    /// </summary>
    public sealed class ReglagesDistribution
    {
        public const string Fichier = "distribution.json";
        public const string FichierCles = "cles-publiques.json";

        private readonly ReglagesLanceur _r;

        public ReglagesDistribution(ReglagesLanceur r) => _r = r;

        public static ReglagesDistribution Charger(string? dossier = null) => new(new ReglagesLanceur(FichierJson.Charger(Fichier, dossier)));
        internal static ReglagesDistribution Embarques() => new(new ReglagesLanceur(FichierJson.Embarque(Fichier)));

        /// <summary>Les adresses du dépôt pour la toute première lecture ; ensuite, celles de la liste signée [S8.4].</summary>
        public IReadOnlyList<string> Adresses
        {
            get
            {
                var l = _r.Liste("depot.adresses");
                // L01 : le paquet joueur porte l'adresse donnée à sa publication.
                return l.Count == 0 && Installation.PaquetJoueur.AdresseDepot.Length > 0 ? new[] { Installation.PaquetJoueur.AdresseDepot } : l;
            }
        }

        /// <summary>Morceaux d'adresse jamais contactés, même si une liste les donne [S8.1, règle 6].</summary>
        public IReadOnlyList<string> AdressesInterdites
        {
            get
            {
                var l = _r.Liste("depot.adresses_interdites");
                return l.Count > 0 ? l : new[] { "ankama", "cytrus" };
            }
        }

        public int Paralleles => Math.Clamp(_r.Entier("telechargement.paralleles", 4), 1, 16);
        public int Tentatives => Math.Clamp(_r.Entier("telechargement.tentatives", 4), 1, 20);
        public TimeSpan AttenteEntreEssais => _r.Secondes("telechargement.attente_entre_essais_secondes", 2);
        public TimeSpan DelaiListe => _r.Secondes("telechargement.delai_liste_secondes", 30);
        public TimeSpan DelaiSilence => _r.Secondes("telechargement.delai_silence_secondes", 60);
        // DL-08b : attente qui double entre deux essais d'un fichier, puis reprise des fichiers ratés à la fin.
        public TimeSpan AttenteMax => _r.Secondes("telechargement.attente_max_secondes", 30);
        public int Reprises => Math.Clamp(_r.Entier("telechargement.reprises", 2), 0, 10);
        public TimeSpan AttenteReprise => _r.Secondes("telechargement.attente_reprise_secondes", 15);
        public int ArretApresEchecs => Math.Clamp(_r.Entier("telechargement.arret_apres_echecs_d_affilee", 12), 0, 1000);
        public long MargeOctets => (long)(_r.Nombre("place.marge_mo", 256) * 1024 * 1024);
        public TimeSpan ToleranceFutur => TimeSpan.FromMinutes(_r.Nombre("listes.tolerance_futur_minutes", 10));
        public int EssaisSignature => Math.Clamp(_r.Entier("listes.essais_signature", 2), 1, 5);
        public string AgentHttp => _r.Texte("telechargement.agent", "Astresang-Launcher");

        /// <summary>Les paquets toujours installés dans le dossier du jeu.</summary>
        public IReadOnlyList<string> PaquetsDeBase
        {
            get
            {
                var l = _r.Liste("paquets.base");
                return l.Count > 0 ? l : new[] { "chargeur", "client", "mod" };
            }
        }

        public string PaquetLauncher => _r.Texte("paquets.launcher", "launcher");
        public string PaquetHd => _r.Texte("paquets.hd", "hd");
        public string Paquet4k => _r.Texte("paquets.4k", "4k");

        /// <summary>Où le launcher garde l'anti-rejeu et l'état de chaque installation (jamais dans le dossier du jeu).</summary>
        public string DossierEtat => Environment.ExpandEnvironmentVariables(_r.Texte("etat.dossier", "%LOCALAPPDATA%\\Astresang\\mises-a-jour"));

        public string ExeDuJeu => _r.Texte("jeu.exe", "Dofus.exe");

        /// <summary>DL-18 : la variable d'environnement qui donne au jeu les versions des paquets posés (vide : aucune).</summary>
        public string VariableVersions => _r.Texte("jeu.variable_versions", "ASTRESANG_VERSIONS_PAQUETS");

        /// <summary>DL-18 : l'intervalle minimal entre deux phrases de progression dans la barre du bas.</summary>
        public TimeSpan IntervalleProgression => TimeSpan.FromMilliseconds(Math.Clamp(_r.Nombre("progression.intervalle_ms", 250), 0, 5000));

        public string ArgumentApresMaj => _r.Texte("auto_maj.argument", "--apres-mise-a-jour");
        public string SuffixePrecedent => _r.Texte("auto_maj.suffixe_precedent", ".precedent");
        public string DossierPreparation => _r.Texte("auto_maj.dossier_preparation", "mise-a-jour");
        public TimeSpan AttenteAncien => _r.Secondes("auto_maj.attente_ancien_secondes", 30);

        // ─── La bascule gardée du launcher (S8.17, lot L01)

        public string SuffixeAnnule => _r.Texte("auto_maj.suffixe_annule", ".annule");
        public string DossierBascule => _r.Texte("bascule.dossier", ".bascule");
        public string ArgumentGardien => _r.Texte("bascule.argument_gardien", "--garder-mise-a-jour");
        public string ArgumentSousGardien => _r.Texte("bascule.argument_sous_gardien", "--sous-gardien");
        public int EssaisBascule => Math.Clamp(_r.Entier("bascule.essais", 2), 1, 10);
        public int EssaisRetour => Math.Clamp(_r.Entier("bascule.essais_retour", 20), 1, 200);
        public TimeSpan AttenteConfirmation => _r.Secondes("bascule.attente_confirmation_secondes", 90);
        public TimeSpan ConfirmerApres => _r.Secondes("bascule.confirmer_apres_secondes", 8);
        public TimeSpan SondeBascule => TimeSpan.FromMilliseconds(Math.Clamp(_r.Nombre("bascule.sonde_ms", 250), 50, 5000));

        /// <summary>Lot L01 : le temps laissé à la lecture de l'adresse du serveur au démarrage (INV-153).</summary>
        public TimeSpan DelaiRelais => _r.Secondes("relais.delai_secondes", 3);

        // ─── Étape D1b-207 : « --jouer <compte> » (raccourcis du bureau) ───────────────────

        /// <summary>L'argument qui entre avec un compte gardé sur ce PC puis lance le jeu.</summary>
        public string ArgumentJouer => _r.Texte("raccourcis.argument_jouer", "--jouer");

        /// <summary>Le canal local par lequel un 2e démarrage passe sa demande au launcher déjà ouvert.</summary>
        public string CanalJouer => _r.Texte("raccourcis.canal", "AstresangLauncherJouer");

        public TimeSpan DelaiRelaisJouer => TimeSpan.FromMilliseconds(Math.Clamp(_r.Nombre("raccourcis.delai_relais_ms", 2000), 100, 30000));

        /// <summary>Un identifiant plus long est refusé (rien n'entre).</summary>
        public int LongueurMaxCompte => Math.Clamp(_r.Entier("raccourcis.longueur_max_compte", 64), 1, 256);

        // ─── Retour arrière (S8.17, DL-15) ───────────────────────────────────────────────

        /// <summary>Les paquets dont la version précédente est gardée avant chaque mise à jour (le mod au départ).</summary>
        public IReadOnlyList<string> PaquetsGardes
        {
            get
            {
                var l = _r.Liste("retour_arriere.paquets_gardes");
                return l.Count > 0 ? l : new[] { "mod" };
            }
        }

        public bool RetourArriereActif => _r.Oui("retour_arriere.actif", true);
        public int LancementsRates => Math.Clamp(_r.Entier("retour_arriere.lancements_rates", 2), 1, 20);
        public int LancementsGardes => Math.Clamp(_r.Entier("retour_arriere.lancements_gardes", 20), 1, 500);
        public string DossierPrecedent => _r.Texte("retour_arriere.dossier", "precedent");

        /// <summary>
        /// Le trousseau de confiance [S8.3] : celui embarqué dans l'exe ; tant qu'il est vide (vraies clés pas encore
        /// faites, DL-06), celui de <c>cles-publiques.json</c> à côté de l'exe (essais). Aucun : null, rien ne s'installe.
        /// </summary>
        public static Trousseau? ChargerTrousseau(string? dossier = null)
        {
            var embarque = FichierJson.Embarque(FichierCles);
            if (embarque["cles"] is System.Text.Json.Nodes.JsonArray { Count: > 0 })
                return Trousseau.Charger(Encoding.UTF8.GetBytes(embarque.ToJsonString()));
            string chemin = Path.Combine(dossier ?? AppContext.BaseDirectory, FichierCles);
            if (!File.Exists(chemin)) return null;
            try { return Trousseau.ChargerFichier(chemin); }
            catch (ManifesteException) { return null; }
        }
    }
}
