using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Installation
{
    /// <summary>
    /// Astresang (étape DL-11) : les réglages de <c>Installation/installation.json</c> (embarqué, recouvert clé par clé par
    /// le fichier du même nom à côté de l'exe). Chaque lecture garde sa valeur de repli ici.
    /// </summary>
    public sealed class ReglagesInstallation
    {
        public const string Fichier = "installation.json";

        private readonly JsonObject _racine;
        private readonly ReglagesLanceur _r;

        public ReglagesInstallation(JsonObject racine)
        {
            _racine = racine;
            _r = new ReglagesLanceur(racine);
        }

        public static ReglagesInstallation Charger(string? dossier = null) => new(FichierJson.Charger(Fichier, dossier));

        public string DossierParDefaut => Environment.ExpandEnvironmentVariables(_r.Texte("installation.dossier_par_defaut", "%LOCALAPPDATA%\\Programs\\Astresang"));
        public string Exe => _r.Texte("installation.exe", "Astresang.exe");
        public string SousDossierJeu => _r.Texte("installation.sous_dossier_jeu", "jeu");
        public string Repere => _r.Texte("installation.repere", "astresang-installation.json");
        public string NomAffiche => _r.Texte("installation.nom_affiche", "Astresang");
        public string Editeur => _r.Texte("installation.editeur", "Astresang");
        public string CleDesinstallation => _r.Texte("installation.cle_desinstallation", "Astresang");
        /// <summary>Écrire dans Windows (registre du joueur, raccourcis). Coupé : rien n'y est écrit ni retiré (essais).</summary>
        public bool InscrireWindows => _r.Oui("installation.inscrire_windows", true);
        /// <summary>Qui voit l'écran « Où installer » : « paquet-joueur », « toujours » ou « jamais » (lot L01).</summary>
        public string Proposer => _r.Texte("installation.proposer", "paquet-joueur");
        public string SousDossierChoisi => _r.Texte("installation.sous_dossier_choisi", "Astresang");
        public double PlaceJeuGo => _r.Nombre("installation.place_jeu_go", 14);
        public bool RaccourciMenu => _r.Oui("installation.raccourci_menu_demarrer", true);
        public bool RaccourciBureau => _r.Oui("installation.raccourci_bureau", true);
        public string NomRaccourci => _r.Texte("installation.nom_raccourci", "Astresang");

        /// <summary>Fichiers d'à côté de l'exe téléchargé recopiés à côté de l'exe installé (bêta : dépôt et clés d'essai).</summary>
        public IReadOnlyList<string> RecopierACote
        {
            get
            {
                var l = _r.Liste("installation.recopier_a_cote");
                return l.Count > 0 ? l : new[] { "distribution.json", "cles-publiques.json", "installation.json" };
            }
        }

        public IReadOnlyList<string> DossiersRefuses
        {
            get
            {
                var l = _r.Liste("installation.dossiers_refuses");
                if (l.Count == 0) l = new[] { "%ProgramFiles%", "%ProgramFiles(x86)%", "%ProgramW6432%", "%SystemRoot%" };
                return l.Select(Environment.ExpandEnvironmentVariables).Where(d => d.Length > 0 && !d.Contains('%')).ToList();
            }
        }

        public string ArgumentDesinstaller => _r.Texte("desinstallation.argument", "--desinstaller");
        public string ArgumentSuite => _r.Texte("desinstallation.argument_suite", "--desinstaller-suite");
        public TimeSpan AttenteAncien => _r.Secondes("desinstallation.attente_ancien_secondes", 30);

        public IReadOnlyList<string> Fabriques
        {
            get
            {
                var l = _r.Liste("desinstallation.fabriques");
                return l.Count > 0 ? l : new[] { "UserData/Loader.cfg", "UserData/MelonPreferences.cfg", "MelonLoader/Latest.log", "MelonLoader/Logs/**" };
            }
        }

        public IReadOnlyList<string> ACoteDuLauncher
        {
            get
            {
                var l = _r.Liste("desinstallation.a_cote_du_launcher");
                return l.Count > 0 ? l : new[] { "*.precedent", "*.annule", "mise-a-jour/**", "distribution.json", "cles-publiques.json", "installation.json", "journal.txt", "licences/**" };
            }
        }

        public string FichierLoader => _r.Texte("chargeur.fichier", "UserData/Loader.cfg");
        public string Hostfxr => _r.Texte("chargeur.hostfxr", "dotnet/host/fxr/6.0.36/hostfxr.dll");
        public string DllRequise => _r.Texte("chargeur.dll_requise", "version.dll");

        /// <summary>Les réglages posés dans <c>Loader.cfg</c> : « section.clé » → valeur (booléen, nombre ou texte).</summary>
        public IReadOnlyDictionary<string, JsonNode?> ReglagesLoader
        {
            get
            {
                if (FichierJson.Lire(_racine, "chargeur.reglages") is JsonObject o && o.Count > 0)
                    return o.ToDictionary(kv => kv.Key, kv => kv.Value?.DeepClone(), StringComparer.Ordinal);
                return new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["loader.disable"] = false,
                    ["loader.disable_start_screen"] = true,
                    ["console.hide_console"] = true,
                    ["unityengine.force_offline_generation"] = true,
                    ["unityengine.force_regeneration"] = false,
                };
            }
        }
    }
}
