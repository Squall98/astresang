using Astresang.Launcher;
using System;
using System.Linq;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Ce que fait le démarrage du serveur avec les réglages, avant tout module : lire le profil,
    /// ouvrir <c>bases\reglages.db</c>, dire ce qui est dangereux, et en production refuser de
    /// démarrer si un réglage l'est [S9.16].
    /// </summary>
    public static class ChargementReglages
    {
        /// <summary>D'où vient le profil (fichier, ou pourquoi sans fichier).</summary>
        public static string OrigineDuProfil { get; private set; } = "";

        /// <summary>
        /// L'argument du serveur qui change un réglage avant le contrôle de démarrage (relecture D1b-184) :
        /// <c>--reglage comptes.launcher_ancien_chemin=false</c> (ou <c>--reglage=clé=valeur</c>). C'est la marche
        /// à suivre donnée par le refus de démarrer : en production, le panel ne s'ouvre pas sur un serveur arrêté.
        /// La valeur passe par <see cref="ServiceReglages.Changer"/> : historique, et refus d'une valeur dangereuse
        /// en production (la protection reste).
        /// </summary>
        public const string Argument = "--reglage";

        /// <summary>Qui a changé le réglage, dans l'historique.</summary>
        public const string QuiLigneDeCommande = "ligne de commande";

        /// <summary>Le nom de l'exécutable du serveur, pour la commande du refus.</summary>
        internal static string NomDuServeur()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe) && !System.IO.Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                    && !System.IO.Path.GetFileNameWithoutExtension(exe).StartsWith("testhost", StringComparison.OrdinalIgnoreCase))
                    return System.IO.Path.GetFileName(exe);
            }
            catch { }
            return NomDuServeurParDefaut;
        }

        /// <summary>Le nom publié du serveur (repli quand le processus est dotnet ou un hôte de tests).</summary>
        public const string NomDuServeurParDefaut = "Astresang Server.exe";

        /// <summary>
        /// Applique les <c>--reglage clé=valeur</c> de la ligne de commande ; rend une ligne de journal par argument.
        /// </summary>
        public static System.Collections.Generic.List<string> AppliquerArguments(ServiceReglages s, System.Collections.Generic.IEnumerable<string> arguments)
        {
            var lignes = new System.Collections.Generic.List<string>();
            var liste = arguments?.ToList() ?? new System.Collections.Generic.List<string>();
            for (int i = 0; i < liste.Count; i++)
            {
                string a = liste[i] ?? "";
                string? paire = null;
                if (a.Equals(Argument, StringComparison.OrdinalIgnoreCase))
                    paire = i + 1 < liste.Count ? liste[++i] : "";
                else if (a.StartsWith(Argument + "=", StringComparison.OrdinalIgnoreCase))
                    paire = a.Substring(Argument.Length + 1);
                if (paire == null) continue;

                int egal = paire.IndexOf('=');
                if (egal <= 0)
                {
                    lignes.Add(TextesReglages.Get(null, "argument.forme", Argument, paire));
                    continue;
                }
                string cle = paire.Substring(0, egal).Trim(), valeur = paire.Substring(egal + 1).Trim();
                var r = s.Changer(cle, valeur, QuiLigneDeCommande, Argument);
                lignes.Add(r.Ok
                    ? TextesReglages.Get(null, "argument.applique", Argument, r.Cle, r.Apres ?? s.Definition(r.Cle).Defaut,
                                         r.AuRedemarrage ? "au prochain démarrage" : "tout de suite")
                    : TextesReglages.Get(null, "argument.refus", Argument, r.Erreur));
            }
            return lignes;
        }

        public static ServiceReglages Charger(bool ecouteToutLeReseau)
            => Charger(ecouteToutLeReseau, Environment.GetCommandLineArgs().Skip(1));

        public static ServiceReglages Charger(bool ecouteToutLeReseau, System.Collections.Generic.IEnumerable<string> arguments)
        {
            Profil profil = ProfilServeur.Lire(Paths.Root, ecouteToutLeReseau, out string origine);
            OrigineDuProfil = origine;
            var s = ReglagesServeur.Initialiser(Paths.DatabaseDir, profil);

            Console.ForegroundColor = profil == Profil.Production ? ConsoleColor.Green : ConsoleColor.Yellow;
            Console.WriteLine($"[Réglages] Profil {ProfilServeur.Nom(profil)} ({origine}).");
            Console.ResetColor();
            Console.WriteLine($"[Réglages] {s.Catalogue.Count} réglages, {s.Catalogue.Count(r => s.EstChange(r.Cle))} changés " +
                              $"({ReglagesServeur.NomDeLaBase}).");
            foreach (string ignoree in s.Ignorees)
                Console.WriteLine($"[Réglages] Valeur ignorée (réglage inconnu ou valeur qui ne va plus) : {ignoree}.");

            foreach (string ligne in AppliquerArguments(s, arguments)) Console.WriteLine(ligne);

            var dangereux = s.Dangereux();
            if (dangereux.Count > 0 && profil == Profil.Developpement)
            {
                Console.WriteLine($"[Réglages] {dangereux.Count} réglage(s) refusé(s) en production : " +
                                  string.Join(", ", dangereux.Select(d => $"{d.Reglage.Cle} = {d.Valeur}")) + ".");
            }

            s.VerifierAuDemarrage();
            return s;
        }
    }
}
