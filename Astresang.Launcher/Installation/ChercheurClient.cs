using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Installation
{
    /// <summary>D'où vient un emplacement essayé (clé de texte <c>installation.source.*</c>).</summary>
    public enum SourceClient { Choix, ACote, Reglage }

    /// <summary>Un endroit regardé, et ce qu'on y a vu.</summary>
    public sealed record EssaiClient(SourceClient Source, string Chemin, bool Valide);

    /// <summary>Le résultat d'une recherche du jeu.</summary>
    public sealed class ResultatRecherche
    {
        public string Chemin { get; init; } = "";
        public SourceClient? Source { get; init; }
        public IReadOnlyList<EssaiClient> Essais { get; init; } = Array.Empty<EssaiClient>();
        public bool Trouve => Chemin.Length > 0;
    }

    /// <summary>
    /// Trouve <c>Dofus.exe</c> (étape DL-02, rangé dans <c>Installation/</c>). Dans l'ordre : le fichier choisi par le
    /// joueur (préférence <c>cliente</c>, celle de l'ancienne fenêtre), le dossier du jeu à côté du launcher
    /// (<see cref="Paths.ClientDir"/>), puis les dossiers du réglage <c>installation.dossiers</c>. Un endroit ne vaut
    /// que si l'exe existe et, sauf réglage contraire, son dossier <c>Dofus_Data</c> à côté (un exe seul n'est pas le jeu).
    /// La première installation et les mises à jour viendront ici (DL-08, DL-11).
    /// </summary>
    public sealed class ChercheurClient
    {
        public const string CleChoix = "cliente";

        private readonly IMagasinPreferences _magasin;
        private readonly ReglagesLanceur _reglages;
        private readonly Func<string> _aCote;

        public ChercheurClient(IMagasinPreferences? magasin = null, ReglagesLanceur? reglages = null, Func<string>? dossierACote = null)
        {
            _magasin = magasin ?? new PreferencesDuProfil();
            _reglages = reglages ?? ReglagesLanceur.Actuels;
            // DL-11 : un launcher installé a son jeu dans le dossier noté par son repère (« jeu\ » à côté de lui).
            _aCote = dossierACote ?? (() => RepereInstallation.JeuACote() is { Length: > 0 } jeu ? jeu : Paths.ClientDir);
        }

        /// <summary>Cherche le jeu, sans rien écrire.</summary>
        public ResultatRecherche Chercher()
        {
            var essais = new List<EssaiClient>();

            string choix = _magasin.Lire(CleChoix).Trim();
            if (choix.Length > 0) essais.Add(new EssaiClient(SourceClient.Choix, choix, EstLeJeu(choix)));

            string aCote = SansErreur(() => _aCote());
            if (aCote.Length > 0) Ajouter(essais, SourceClient.ACote, Path.Combine(aCote, _reglages.ExeDuJeu));

            foreach (string dossier in _reglages.DossiersDuJeu)
                Ajouter(essais, SourceClient.Reglage, Path.Combine(Environment.ExpandEnvironmentVariables(dossier), _reglages.ExeDuJeu));

            foreach (var e in essais)
                if (e.Valide) return new ResultatRecherche { Chemin = e.Chemin, Source = e.Source, Essais = essais };
            return new ResultatRecherche { Essais = essais };
        }

        /// <summary>Retient le fichier choisi par le joueur, s'il est bien le jeu.</summary>
        public bool Choisir(string chemin)
        {
            if (!EstLeJeu(chemin)) return false;
            _magasin.Ecrire(CleChoix, Path.GetFullPath(chemin));
            return true;
        }

        /// <summary>Si ce fichier est le jeu : le bon nom d'exe, présent, avec son dossier de données à côté.</summary>
        public bool EstLeJeu(string chemin)
        {
            if (string.IsNullOrWhiteSpace(chemin)) return false;
            try
            {
                if (!File.Exists(chemin)) return false;
                if (!string.Equals(Path.GetFileName(chemin), _reglages.ExeDuJeu, StringComparison.OrdinalIgnoreCase)) return false;
                if (!_reglages.ExigerDossierDonnees) return true;
                string dossier = Path.GetDirectoryName(Path.GetFullPath(chemin)) ?? "";
                return Directory.Exists(Path.Combine(dossier, _reglages.DossierDonneesDuJeu));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private void Ajouter(List<EssaiClient> essais, SourceClient source, string chemin)
        {
            foreach (var e in essais) if (string.Equals(e.Chemin, chemin, StringComparison.OrdinalIgnoreCase)) return;
            essais.Add(new EssaiClient(source, chemin, EstLeJeu(chemin)));
        }

        private static string SansErreur(Func<string> lire)
        {
            try { return lire() ?? ""; }
            catch (Exception) { return ""; }
        }
    }
}
