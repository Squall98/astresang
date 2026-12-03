using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Core.Securite;

namespace Astresang.Launcher.Rapports
{
    /// <summary>
    /// Le petit journal du launcher (étape DL-15) : ce qu'il écrit sur la console (étapes du lancement, refus, mises à
    /// jour) et ce que notent les rapports, gardé dans <c>launcher.journal</c> (les <c>launcher.lignes_gardees</c>
    /// dernières lignes). Il part, nettoyé, avec le bouton « Le jeu ne se lance pas ? ». Pour y recopier la console :
    /// <see cref="RecopierLaConsole"/> au démarrage du launcher (une ligne dans <c>Program.cs</c>, hors zone DL-15).
    /// </summary>
    public sealed class JournalLanceur
    {
        private static TextWriter? _sortieRecopiee;
        private static TextWriter? _erreurRecopiee;
        private readonly object _verrou = new();
        private readonly string _chemin;
        private readonly int _garder;

        public JournalLanceur(string chemin, int lignesGardees)
        {
            _chemin = chemin;
            _garder = Math.Max(10, lignesGardees);
        }

        public static JournalLanceur Actuel { get; set; } = Depuis(ReglagesRapports.Charger());

        public static JournalLanceur Depuis(ReglagesRapports r) => new(r.JournalLanceur, r.LignesLanceurGardees);

        public string Chemin => _chemin;

        public Func<DateTime> Horloge { get; init; } = () => DateTime.Now;

        public void Noter(string ligne)
        {
            if (string.IsNullOrWhiteSpace(ligne)) return;
            string l = Horloge().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " | "
                + MasquageJournal.Texte(ligne).Replace('\r', ' ').Replace('\n', ' ');
            lock (_verrou)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_chemin)!);
                    File.AppendAllText(_chemin, l + "\n", Encoding.UTF8);
                    // Rogné de temps en temps (pas à chaque ligne) : au-delà de 2 fois la taille gardée.
                    var info = new FileInfo(_chemin);
                    if (info.Length > 200L * _garder)
                    {
                        var toutes = File.ReadAllLines(_chemin, Encoding.UTF8);
                        if (toutes.Length > _garder)
                            File.WriteAllLines(_chemin, toutes.Skip(toutes.Length - _garder).Select(ligne => MasquageJournal.Texte(ligne)), Encoding.UTF8);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        public IReadOnlyList<string> Dernieres(int n)
        {
            lock (_verrou)
            {
                try
                {
                    if (n <= 0 || !File.Exists(_chemin)) return Array.Empty<string>();
                    var toutes = File.ReadAllLines(_chemin, Encoding.UTF8);
                    return toutes.Skip(Math.Max(0, toutes.Length - n)).Select(l => MasquageJournal.Texte(l)).ToList();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
            }
        }

        /// <summary>Masque chaque ligne avant de l'afficher et de la recopier dans le journal.</summary>
        public void RecopierLaConsole()
        {
            if (Console.Out != _sortieRecopiee)
            {
                Console.SetOut(new Recopie(Console.Out, this));
                _sortieRecopiee = Console.Out;
            }
            if (Console.Error != _erreurRecopiee)
            {
                Console.SetError(new Recopie(Console.Error, this));
                _erreurRecopiee = Console.Error;
            }
        }

        private sealed class Recopie : TextWriter
        {
            private readonly TextWriter _avant;
            private readonly JournalLanceur _j;
            private readonly StringBuilder _ligne = new();

            public Recopie(TextWriter avant, JournalLanceur j) { _avant = avant; _j = j; }

            public override Encoding Encoding => _avant.Encoding;

            public override void Write(char c) => Garder(c);

            public override void Write(string? s)
            {
                if (s == null) return;
                foreach (char c in s) Garder(c);
            }

            public override void WriteLine(string? s)
            {
                Write(s);
                Garder('\n');
            }

            private void Garder(char c)
            {
                if (c == '\n')
                {
                    string propre = MasquageJournal.Texte(_ligne.ToString());
                    _ligne.Clear();
                    _avant.WriteLine(propre);
                    _j.Noter(propre);
                }
                else if (c != '\r') _ligne.Append(c);
            }
        }
    }
}
