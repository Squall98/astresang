using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Controle
{
    /// <summary>
    /// Les réglages du contrôle des fichiers du jeu (étape DL-12) : <c>Controle/controle.json</c>, embarqué dans l'exe et
    /// recouvert par le fichier du même nom à côté de l'exe (même lecture en deux couches que le reste du launcher).
    /// Chaque valeur garde son repli ici, au cas où la clé manque.
    /// </summary>
    public sealed class ReglagesControle
    {
        public const string Fichier = "controle.json";

        private readonly ReglagesLanceur _r;

        public ReglagesControle(ReglagesLanceur r) => _r = r;

        public static ReglagesControle Charger(string? dossier = null) => new(new ReglagesLanceur(FichierJson.Charger(Fichier, dossier)));

        /// <summary>Des réglages pris dans un texte JSON (tests) : le reste garde ses replis.</summary>
        public static ReglagesControle Depuis(string json)
            => new(new ReglagesLanceur(JsonNode.Parse(json) as JsonObject ?? new JsonObject()));

        /// <summary>Les réglages en cours (chargés une fois ; remplaçables par les tests).</summary>
        public static ReglagesControle Actuels { get; set; } = Charger();

        public bool Actif => _r.Oui("actif", true);

        public string RouteListes => _r.Texte("routes.listes", "v1/controle/listes");
        public string RouteMods => _r.Texte("routes.mods", "v1/controle/mods");
        public string RouteSignal => _r.Texte("routes.signal", "v1/controle/signal");

        /// <summary>Où le launcher garde les listes reçues et les empreintes déjà calculées (jamais dans le dossier du jeu).</summary>
        public string DossierEtat => Environment.ExpandEnvironmentVariables(_r.Texte("etat.dossier", "%LOCALAPPDATA%\\Astresang\\controle"));

        /// <summary>Les dossiers où le chargeur de mods prend ses DLL (relatifs au dossier du jeu).</summary>
        public IReadOnlyList<string> DossiersMods => Ou(_r.Liste("mods.dossiers"), "Mods", "Plugins");
        public string ExtensionMods => _r.Texte("mods.extension", ".dll");
        public int ModsParVerification => Math.Clamp(_r.Entier("mods.par_verification", 100), 1, 1000);

        public int FichiersParSignal => Math.Clamp(_r.Entier("signaux.fichiers_par_signal", 20), 1, 200);

        public bool InterditsActif => _r.Oui("interdits.actif", true);
        public int FichiersMax => Math.Max(1, _r.Entier("interdits.fichiers_max", 200_000));
        public IReadOnlyList<string> ExtensionsEmpreinte => Ou(_r.Liste("interdits.extensions_empreinte"), ".dll", ".exe", ".ct");
        public long TailleMaxEmpreinte => (long)(_r.Nombre("interdits.taille_max_empreinte_mo", 256) * 1024 * 1024);

        public bool FichiersActif => _r.Oui("fichiers.actif", true);
        public bool Reparer => _r.Oui("fichiers.reparer", true);

        /// <summary>
        /// Les fichiers relus à chaque lancement, quoi que disent taille et dates (lot L01, INV-154) : ceux qui portent du
        /// code ou les données du jeu. Motifs « / », <c>**</c>, <c>*</c>.
        /// </summary>
        public IReadOnlyList<string> RelireToujours => Ou(_r.Liste("fichiers.relire_toujours"),
            "**/*.dll", "**/*.exe", "Dofus_Data/il2cpp_data/**", "Dofus_Data/StreamingAssets/Content/Data/**");

        public int FilsDeLecture => Math.Clamp(_r.Entier("fichiers.fils_de_lecture", 8), 1, 32);

        /// <summary>Le test de <see cref="RelireToujours"/>, prêt à servir.</summary>
        public Func<string, bool> ARelireToujours()
        {
            var motifs = RelireToujours.Select(Installation.Desinstallateur.Compiler).ToList();
            return chemin => motifs.Any(m => m.IsMatch(chemin));
        }

        public bool ModulesActif => _r.Oui("modules.actif", true);
        public TimeSpan PremierReleve => _r.Secondes("modules.premier_releve_secondes", 20);
        public int Releves => Math.Clamp(_r.Entier("modules.releves", 3), 0, 100);
        public TimeSpan EntreReleves => _r.Secondes("modules.entre_releves_secondes", 120);

        /// <summary>
        /// Signaler aussi une DLL chargée depuis le dossier du jeu qui n'est ni dans la liste signée ni dans un dossier de
        /// mods. Allumé au lot L01 (INV-363), les 282 modules d'un vrai jeu relus : tous sont dans les listes signées.
        /// Ne juge jamais sans liste signée.
        /// </summary>
        public bool SignalerInconnusDuDossier => _r.Oui("modules.signaler_inconnus_du_dossier", true);
        /// <summary>
        /// Les paquets sans lesquels la liste du jeu est incomplète : il en manque un, aucune DLL du dossier n'est jugée
        /// (sinon tout MelonLoader deviendrait « outil détecté » chez tous les joueurs).
        /// </summary>
        public IReadOnlyList<string> PaquetsRequis => Ou(_r.Liste("modules.paquets_requis"), "client", "chargeur");
        /// <summary>Seulement ce que le chargeur fabrique : tout le reste de MelonLoader et de dotnet est listé.</summary>
        public IReadOnlyList<string> DossiersIgnores => Ou(_r.Liste("modules.dossiers_ignores"), "MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out");

        private static IReadOnlyList<string> Ou(IReadOnlyList<string> lu, params string[] repli) => lu.Count > 0 ? lu : repli;
    }
}
