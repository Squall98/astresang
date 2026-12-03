using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Launcher.Lancement
{
    /// <summary>Ce qu'une étape a donné : la suite, ou un refus avec son motif (clé <c>motifs.*</c>).</summary>
    public sealed record ResultatEtape(bool Ok, string Motif = "", int? AttenteSecondes = null)
    {
        public static ResultatEtape Suite() => new(true);
        public static ResultatEtape Refus(string motif, int? attenteSecondes = null) => new(false, motif, attenteSecondes);
    }

    /// <summary>
    /// Une étape du lancement. Son <see cref="Nom"/> est stable : c'est par lui qu'on branche une étape avant ou
    /// après (DL-12 posera le contrôle des fichiers avant « demarrage ») et que l'écran trouve son texte
    /// (<c>lancement.etape.&lt;nom&gt;</c>).
    /// </summary>
    public interface IEtapeLancement
    {
        string Nom { get; }
        Task<ResultatEtape> Executer(ContexteLancement contexte, CancellationToken annuler);
    }

    /// <summary>Une étape qui sait défaire ce qu'elle a fait si une étape suivante échoue (le ticket rend le compte).</summary>
    public interface IEtapeDefaisable : IEtapeLancement
    {
        Task Defaire(ContexteLancement contexte);
    }

    /// <summary>Ce qui circule d'une étape à l'autre.</summary>
    public sealed class ContexteLancement
    {
        public string Jeton { get; init; } = "";
        public string Appareil { get; init; } = "";
        public string Idioma { get; init; } = "fr";

        public string CheminClient { get; set; } = "";
        public long Compte { get; set; }
        public int Instance { get; set; }
        public string Hash { get; set; } = "";
        public int Role { get; set; }
        public bool Gele { get; set; }
        public string MessageGel { get; set; } = "";
        public string Arguments { get; set; } = "";
        public Dictionary<string, string> Environnement { get; } = new(StringComparer.Ordinal);
        public IProcessusJeu? Processus { get; set; }

        /// <summary>Se termine quand le jeu se ferme (posé par l'étape « surveillance »).</summary>
        public Task FinDuJeu { get; set; } = Task.CompletedTask;

        /// <summary>
        /// DL-18 (défaut n° 3 de la recette DL-17) : une étape longue dit où elle en est (phrase déjà traduite, fraction de
        /// 0 à 1 ou null si inconnue) ; la fenêtre la montre dans sa barre du bas. Null : personne n'écoute.
        /// </summary>
        public Action<string, double?>? Avancement { get; set; }

        /// <summary>Pour les étapes branchées plus tard : leurs propres valeurs, sans toucher à cette classe.</summary>
        public Dictionary<string, object> Extra { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Le résultat d'un lancement entier.</summary>
    public sealed record ResultatLancement(bool Ok, string EtapeEchouee = "", string Motif = "", int? AttenteSecondes = null);

    /// <summary>
    /// Le lancement découpé en étapes branchables (étape DL-02) : une liste ordonnée d'<see cref="IEtapeLancement"/>,
    /// jouées l'une après l'autre ; la première qui refuse arrête tout, et les étapes déjà faites qui savent se
    /// défaire le font (dans l'ordre inverse). Une nouvelle étape se branche par son nom, sans toucher aux autres.
    /// </summary>
    public sealed class ChaineLancement
    {
        private readonly List<IEtapeLancement> _etapes = new();

        /// <summary>Le motif d'une étape arrêtée par un disque plein (texte <c>motifs.disque-plein</c>).</summary>
        public const string MotifDisquePlein = "disque-plein";

        /// <summary>
        /// Disque plein (ERROR_DISK_FULL 0x70, ERROR_HANDLE_DISK_FULL 0x27), même enveloppé dans une autre exception.
        /// </summary>
        internal static bool DisquePlein(Exception? ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
                if (e is System.IO.IOException && (e.HResult & 0xFFFF) is 0x70 or 0x27) return true;
            return false;
        }

        /// <summary>Appelé avant chaque étape : (nom, rang à partir de 0, nombre d'étapes).</summary>
        public event Action<string, int, int>? Progres;

        public IReadOnlyList<string> Noms
        {
            get { var n = new List<string>(); foreach (var e in _etapes) n.Add(e.Nom); return n; }
        }

        public ChaineLancement Ajouter(IEtapeLancement etape) { Verifier(etape); _etapes.Add(etape); return this; }

        public ChaineLancement InsererAvant(string nom, IEtapeLancement etape) { Verifier(etape); _etapes.Insert(Rang(nom), etape); return this; }

        public ChaineLancement InsererApres(string nom, IEtapeLancement etape) { Verifier(etape); _etapes.Insert(Rang(nom) + 1, etape); return this; }

        public ChaineLancement Remplacer(string nom, IEtapeLancement etape) { _etapes[Rang(nom)] = etape; return this; }

        public bool Retirer(string nom) => _etapes.RemoveAll(e => e.Nom == nom) > 0;

        public async Task<ResultatLancement> Lancer(ContexteLancement contexte, CancellationToken annuler = default)
        {
            var faites = new List<IEtapeLancement>();
            for (int i = 0; i < _etapes.Count; i++)
            {
                var etape = _etapes[i];
                Progres?.Invoke(etape.Nom, i, _etapes.Count);

                ResultatEtape r;
                try
                {
                    annuler.ThrowIfCancellationRequested();
                    r = await etape.Executer(contexte, annuler).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    r = ResultatEtape.Refus("annule");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Launcher] Étape « {etape.Nom} » : {ex.Message}");
                    // D1b-183 : disque plein, le joueur lisait « Une erreur est survenue (mise-a-jour) » ; il lit maintenant quoi faire.
                    r = ResultatEtape.Refus(DisquePlein(ex) ? MotifDisquePlein : etape.Nom);
                }

                if (!r.Ok)
                {
                    for (int j = faites.Count - 1; j >= 0; j--)
                    {
                        if (faites[j] is not IEtapeDefaisable d) continue;
                        try { await d.Defaire(contexte).ConfigureAwait(false); }
                        catch (Exception ex) { Console.WriteLine($"[Launcher] Défaire « {d.Nom} » : {ex.Message}"); }
                    }
                    return new ResultatLancement(false, etape.Nom, r.Motif, r.AttenteSecondes);
                }
                faites.Add(etape);
            }
            return new ResultatLancement(true);
        }

        private int Rang(string nom)
        {
            int i = _etapes.FindIndex(e => e.Nom == nom);
            if (i < 0) throw new ArgumentException($"Aucune étape « {nom} » dans le lancement.", nameof(nom));
            return i;
        }

        private void Verifier(IEtapeLancement etape)
        {
            if (string.IsNullOrWhiteSpace(etape.Nom)) throw new ArgumentException("Une étape a besoin d'un nom.", nameof(etape));
            if (_etapes.Exists(e => e.Nom == etape.Nom)) throw new ArgumentException($"L'étape « {etape.Nom} » est déjà dans le lancement.", nameof(etape));
        }
    }
}
