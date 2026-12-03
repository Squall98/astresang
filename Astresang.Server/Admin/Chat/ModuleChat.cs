using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Admin.ChatDuJeu
{
    /// <summary>
    /// Le module du chat : ouvre <c>bases\chat.db</c> (à côté de <c>journaux.db</c>) et lance la copie
    /// Discord. Coupé (« module.chat.actif »), le chat garde ses contrôles (muet, gel, anti-flood,
    /// liens, mots) mais n'écrit plus de journal et ne recopie rien.
    /// </summary>
    internal sealed class ModuleChat : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Chat",
                "le journal du chat (bases\\chat.db) et la copie des canaux publics sur Discord",
                Demarrer) { Apres = new[] { "Database", "Comptes", "JournalStaff" } };
        }

        /// <summary>Où est la base du chat : dans le dossier des bases du serveur (ou de la copie d'essai).</summary>
        internal static string CheminBase()
            => Path.Combine(Path.GetDirectoryName(Paths.JournauxDb) ?? Paths.DatabaseDir, "chat.db");

        private static void Demarrer()
        {
            var magasin = new MagasinChat(CheminBase());
            var copie = new CopieDiscordChat(EnvoiDiscord.EnvoyerAsync, EnvoiDiscord.Permis);
            ServiceChat.Brancher(magasin, copie);

            long secondes = Math.Max(2, ReglagesServeur.Entier(ReglagesChat.DiscordSecondes));
            copie.Demarrer(TimeSpan.FromSeconds(secondes));
            AppDomain.CurrentDomain.ProcessExit += (_, _) => magasin.Vider(TimeSpan.FromSeconds(2));

            Console.WriteLine($"[Chat] {magasin.Chemin} : {magasin.Compter()} ligne(s) ; copie Discord " +
                              (EnvoiDiscord.Permis() ? "branchée" : "coupée ici (rien ne part, la console montre ce qui partirait)") + ".");
        }
    }
}
