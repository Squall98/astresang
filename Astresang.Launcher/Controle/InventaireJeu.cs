using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Manifeste;

namespace Astresang.Launcher.Controle
{
    /// <summary>
    /// Les empreintes déjà calculées sur ce PC (chemin, taille, date) : un fichier qui n'a pas bougé n'est pas relu au
    /// lancement suivant. Gardé hors du dossier du jeu, dans le dossier d'état du contrôle.
    /// </summary>
    public sealed class CacheEmpreintes
    {
        private sealed record Connue(long Taille, long Date, string Empreinte);

        private readonly Dictionary<string, Connue> _connues;
        private readonly string? _chemin;
        private bool _change;

        private CacheEmpreintes(Dictionary<string, Connue> connues, string? chemin) { _connues = connues; _chemin = chemin; }

        /// <summary>Un cache en mémoire seulement (tests).</summary>
        public static CacheEmpreintes EnMemoire() => new(new(StringComparer.OrdinalIgnoreCase), null);

        public static CacheEmpreintes Charger(string dossierEtat)
        {
            string chemin = Path.Combine(dossierEtat, "empreintes.json");
            try
            {
                if (File.Exists(chemin)
                    && JsonSerializer.Deserialize<Dictionary<string, Connue>>(File.ReadAllText(chemin)) is { } lu)
                    return new CacheEmpreintes(new Dictionary<string, Connue>(lu, StringComparer.OrdinalIgnoreCase), chemin);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            return new CacheEmpreintes(new(StringComparer.OrdinalIgnoreCase), chemin);
        }

        /// <summary>Combien de fichiers ont vraiment été relus (pour le compte rendu et les tests).</summary>
        public int Relus { get; private set; }

        public string De(string chemin)
        {
            var info = new FileInfo(chemin);
            if (!info.Exists) return "";
            string cle = Path.GetFullPath(chemin);
            if (_connues.TryGetValue(cle, out var c) && c.Taille == info.Length && c.Date == info.LastWriteTimeUtc.Ticks) return c.Empreinte;
            string e;
            try { e = Empreinte.DeFichier(chemin); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
            Relus++;
            _connues[cle] = new Connue(info.Length, info.LastWriteTimeUtc.Ticks, e);
            _change = true;
            return e;
        }

        public void Sauver()
        {
            if (_chemin == null || !_change) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_chemin)!);
                File.WriteAllText(_chemin + ".tmp", JsonSerializer.Serialize(_connues));
                File.Move(_chemin + ".tmp", _chemin, overwrite: true);
                _change = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Launcher] Contrôle : empreintes non gardées : {ex.Message}");
            }
        }
    }

    /// <summary>Un fichier du dossier du jeu : chemin complet (reste sur le PC) et nom seul (le seul qui part au serveur).</summary>
    public sealed record FichierDuJeu(string Chemin, string Relatif)
    {
        public string Nom => Path.GetFileName(Chemin);
    }

    /// <summary>
    /// Ce que le launcher regarde dans le dossier du jeu, et rien d'autre [S8.13, R2] : les DLL des dossiers de mods, et les
    /// noms des fichiers du dossier (pour la liste des fichiers interdits). Une empreinte n'est calculée que si une ligne
    /// de la liste la demande.
    /// </summary>
    public sealed class InventaireJeu
    {
        private readonly ReglagesControle _r;
        private readonly CacheEmpreintes _cache;

        public InventaireJeu(ReglagesControle reglages, CacheEmpreintes cache)
        {
            _r = reglages;
            _cache = cache;
        }

        public CacheEmpreintes Cache => _cache;

        /// <summary>Les DLL posées directement dans les dossiers de mods (le chargeur ne prend pas les sous-dossiers).</summary>
        public List<(FichierDuJeu Fichier, string Empreinte)> Mods(string racine)
        {
            var r = new List<(FichierDuJeu, string)>();
            foreach (string d in _r.DossiersMods)
            {
                string dossier = Path.Combine(racine, d);
                if (!Directory.Exists(dossier)) continue;
                IEnumerable<string> fichiers;
                try { fichiers = Directory.EnumerateFiles(dossier, "*", SearchOption.TopDirectoryOnly).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (string f in fichiers.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (!f.EndsWith(_r.ExtensionMods, StringComparison.OrdinalIgnoreCase)) continue;
                    r.Add((new FichierDuJeu(f, Path.GetRelativePath(racine, f)), _cache.De(f)));
                }
            }
            return r;
        }

        /// <summary>Les fichiers du dossier du jeu qu'une ligne des interdits touche (au plus <see cref="ReglagesControle.FichiersMax"/> fichiers parcourus).</summary>
        public List<(FichierDuJeu Fichier, string Empreinte, LigneControle Ligne)> Interdits(string racine, ListesRecues listes)
        {
            var r = new List<(FichierDuJeu, string, LigneControle)>();
            if (listes.FichiersInterdits.Count == 0 || !Directory.Exists(racine)) return r;
            int vus = 0;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string f in Directory.EnumerateFiles(racine, "*", options))
            {
                if (++vus > _r.FichiersMax) { Console.WriteLine($"[Launcher] Contrôle : plus de {_r.FichiersMax} fichiers, la suite n'est pas regardée."); break; }
                string nom = Path.GetFileName(f);
                string empreinte = "";
                // Une empreinte seulement si une ligne la demande pour ce nom (« * » : seulement les extensions réglées).
                bool demande = listes.DemandeEmpreinte(nom, _r.ExtensionsEmpreinte);
                var ligne = listes.Interdit(nom, () =>
                {
                    if (!demande) return "";
                    long taille;
                    try { taille = new FileInfo(f).Length; } catch (IOException) { return ""; }
                    return taille <= _r.TailleMaxEmpreinte ? empreinte = _cache.De(f) : "";
                });
                if (ligne != null) r.Add((new FichierDuJeu(f, Path.GetRelativePath(racine, f)), empreinte, ligne));
            }
            return r;
        }
    }
}
