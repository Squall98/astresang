using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Lancement
{
    /// <summary>Un dossier du jeu à préchauffer (<c>prechauffage.dossiers</c>).</summary>
    public sealed record DossierPrechauffe(string Chemin, string Motif, bool SousDossiers);

    /// <summary>
    /// Les réglages du lancement rapide (étape DL-16) : <c>Lancement\lancement-rapide.json</c>, embarqué dans l'exe et
    /// recouvrable par un fichier du même nom à côté de lui ; chaque valeur garde un repli ici.
    /// </summary>
    public sealed class ReglagesRapides
    {
        public const string Fichier = "lancement-rapide.json";

        private readonly JsonObject _racine;

        public ReglagesRapides(JsonObject racine) => _racine = racine;

        /// <summary>Les réglages lus au démarrage (remplaçables dans les tests).</summary>
        public static ReglagesRapides Actuels { get; set; } = Charger();

        public static ReglagesRapides Charger(string? dossier = null) => new(FichierJson.Charger(Fichier, dossier));

        private JsonNode? Lire(string cle) => FichierJson.Lire(_racine, cle);

        private bool Oui(string cle, bool repli)
        {
            try { return Lire(cle) is JsonValue v && v.TryGetValue(out bool b) ? b : repli; }
            catch { return repli; }
        }

        private double Nombre(string cle, double repli)
        {
            try { return Lire(cle) is JsonValue v && v.TryGetValue(out double d) ? d : repli; }
            catch { return repli; }
        }

        private string Texte(string cle, string repli)
        {
            try { return Lire(cle) is JsonValue v && v.TryGetValue(out string? s) && s != null ? s : repli; }
            catch { return repli; }
        }

        // ─── L0 : préchauffage ──────────────────────────────────────────────────────────────

        public bool Prechauffage => Oui("prechauffage.actif", true);
        public bool PrechauffageAuDemarrage => Oui("prechauffage.au_demarrage", true);
        public bool PrechauffageAuClic => Oui("prechauffage.au_clic", true);
        public int FilsPrechauffage => Math.Clamp((int)Math.Round(Nombre("prechauffage.fils", 32)), 1, 64);

        /// <summary>Les dossiers à préchauffer ; la liste de la mission 7 (16/10) si le réglage manque.</summary>
        public IReadOnlyList<DossierPrechauffe> DossiersPrechauffes
        {
            get
            {
                var liste = new List<DossierPrechauffe>();
                if (Lire("prechauffage.dossiers") is JsonArray tableau)
                {
                    foreach (var n in tableau)
                    {
                        if (n is not JsonObject o) continue;
                        string chemin = o["chemin"] is JsonValue c && c.TryGetValue(out string? sc) ? sc ?? "" : "";
                        string motif = o["motif"] is JsonValue m && m.TryGetValue(out string? sm) && !string.IsNullOrWhiteSpace(sm) ? sm! : "*.dll";
                        bool sous = o["sous_dossiers"] is JsonValue s && s.TryGetValue(out bool b) && b;
                        liste.Add(new DossierPrechauffe(chemin, motif, sous));
                    }
                    return liste;
                }
                return DossiersParDefaut;
            }
        }

        /// <summary>Repli : la liste prouvée le 16/10 (mission 7), sans le .NET portable arrivé après.</summary>
        public static readonly IReadOnlyList<DossierPrechauffe> DossiersParDefaut = new[]
        {
            new DossierPrechauffe("", "*.dll", false),
            new DossierPrechauffe("", "*.exe", false),
            new DossierPrechauffe("Dofus_Data/Plugins", "*.dll", true),
            new DossierPrechauffe("MelonLoader/net6", "*.dll", true),
            new DossierPrechauffe("MelonLoader/Il2CppAssemblies", "*.dll", false),
            new DossierPrechauffe("MelonLoader/Dependencies", "*.dll", false),
            new DossierPrechauffe("MelonLoader/Dependencies/SupportModules", "*.dll", false),
            new DossierPrechauffe("MelonLoader/Dependencies/Il2CppAssemblyGenerator", "*.dll", false),
            new DossierPrechauffe("Mods", "*.dll", false),
            new DossierPrechauffe("Plugins", "*.dll", false),
            new DossierPrechauffe("UserLibs", "*.dll", false),
        };

        // ─── L3 : fenêtre tout de suite ─────────────────────────────────────────────────────

        /// <summary>La fenêtre s'ouvre-t-elle sans attendre le serveur d'à côté ?</summary>
        public bool FenetreImmediate(bool nouvelle)
            => nouvelle ? Oui("fenetre.immediate_nouvelle", false) : Oui("fenetre.immediate_ancienne", true);

        // ─── L2 : sondes courtes ────────────────────────────────────────────────────────────

        public string VerrouServeur => Texte("serveur.verrou", "AstresangServidor");
        public TimeSpan SondeConnexion => TimeSpan.FromMilliseconds(Math.Clamp(Nombre("serveur.sonde_connexion_ms", 300), 50, 5000));
        public TimeSpan AttenteEntreSondes => TimeSpan.FromMilliseconds(Math.Clamp(Nombre("serveur.attente_entre_sondes_ms", 100), 10, 5000));
        public TimeSpan AttenteAvantJouer => TimeSpan.FromSeconds(Math.Clamp(Nombre("serveur.attente_avant_jouer_secondes", 90), 0, 600));

        // ─── F1 : sortie du jeu ─────────────────────────────────────────────────────────────

        /// <summary>Ce qui s'ajoute à la ligne de commande du jeu (<c>--quitfix</c>), vide pour rien.</summary>
        public string ArgumentsEnPlus => Texte("jeu.arguments_en_plus", "--quitfix").Trim();

        // ─── Journal ────────────────────────────────────────────────────────────────────────

        public string FichierJournal => Texte("journal.fichier", "lanzador.log");
        public long TailleMaxJournal => (long)Math.Max(16, Nombre("journal.taille_max_ko", 512)) * 1024;
    }

    /// <summary>
    /// Le démarrage du serveur d'à côté, en arrière-plan (L3) : la fenêtre s'ouvre tout de suite, et ce qui a besoin du
    /// serveur (comptes mémorisés, « Jouer ») attend <see cref="Pret"/> au lieu de conclure « hors ligne » trop tôt.
    /// </summary>
    public sealed class DemarrageServeur
    {
        private readonly TaskCompletionSource _pret = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _commence;

        /// <summary>Celui du launcher. Au départ déjà « prêt » : rien à attendre tant que personne n'a rien lancé.</summary>
        public static DemarrageServeur Actuel { get; set; } = DejaPret();

        /// <summary>Un démarrage sans rien à attendre (serveur distant, tests).</summary>
        public static DemarrageServeur DejaPret()
        {
            var d = new DemarrageServeur();
            d._commence = 1;
            d._pret.TrySetResult();
            return d;
        }

        /// <summary>Se termine quand la recherche ou le démarrage du serveur est fini (qu'il réponde ou non).</summary>
        public Task Pret => _pret.Task;

        public bool EstPret => _pret.Task.IsCompleted;

        /// <summary>Le temps entre <see cref="Commencer"/> et la fin du travail (mesures).</summary>
        public TimeSpan Duree { get; private set; }

        /// <summary>Lance <paramref name="travail"/> en arrière-plan et rend la main tout de suite. Une seule fois.</summary>
        public void Commencer(Func<Task> travail)
        {
            if (Interlocked.Exchange(ref _commence, 1) != 0) return;
            var chrono = Stopwatch.StartNew();
            _ = Task.Run(async () =>
            {
                try { await travail().ConfigureAwait(false); }
                catch (Exception ex) { Precalentado.Registro.Escribir(Socle.TextesLanceur.Actuels.Journal("demarrageServeurErreur", ex.Message)); }
                finally
                {
                    Duree = chrono.Elapsed;
                    _pret.TrySetResult();
                }
            });
        }

        /// <summary>Fait <paramref name="travail"/> tout de suite, sans arrière-plan (fenêtre qui attend le serveur).</summary>
        public async Task Faire(Func<Task> travail)
        {
            if (Interlocked.Exchange(ref _commence, 1) != 0) { await Pret.ConfigureAwait(false); return; }
            var chrono = Stopwatch.StartNew();
            try { await travail().ConfigureAwait(false); }
            finally
            {
                Duree = chrono.Elapsed;
                _pret.TrySetResult();
            }
        }

        /// <summary>Attend <see cref="Pret"/> au plus <paramref name="max"/> ; vrai s'il l'est.</summary>
        public async Task<bool> Attendre(TimeSpan max, CancellationToken annuler = default)
        {
            if (EstPret) return true;
            try
            {
                await Pret.WaitAsync(max, annuler).ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException) { return false; }
        }

        /// <summary>
        /// Le processus du serveur de CETTE copie existe-t-il ? Son verrou (<c>Contract.CogerElSitio</c>) est pris dès
        /// son démarrage, bien avant qu'il réponde : quelques millisecondes au lieu d'une sonde HTTP.
        /// </summary>
        public static bool ProcessusDuServeur(string verrou)
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                if (Mutex.TryOpenExisting(@"Local\" + Instancia.Actual.Candado(verrou), out var m))
                {
                    m.Dispose();
                    return true;
                }
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                // Il existe mais ne s'ouvre pas (autre utilisateur) : il y a bien un serveur.
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
