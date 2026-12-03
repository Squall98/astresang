using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.ModerationIA
{
    /// <summary>
    /// Le module de la MJ-IA (étape D4-24) : ouvre <c>bases\moderation_ia.db</c> et la porte de l'IA sur 127.0.0.1. La clé du moteur
    /// (<c>astresang/ia-serveur</c>) est créée par le serveur lui-même en développement (personne ne la voit) ; en production elle
    /// doit être rangée, sinon la porte reste fermée et le jeu tourne quand même. La MJ-IA reste éteinte tant que le réglage
    /// <c>moderation_ia.actif</c> n'est pas allumé dans le panel.
    /// </summary>
    internal sealed class ModuleModerationIA : IFournitModules
    {
        private const int Essais = 15;

        internal static EcouteurIA? Ecouteur { get; private set; }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("ModerationIA",
                "la MJ-IA (bases\\moderation_ia.db) et sa porte sur 127.0.0.1 : messages douteux donnés au moteur, décisions appliquées (muet, attente, gel ; jamais de ban)",
                Demarrer) { Apres = new[] { "Database", "Comptes", "Chat", "Signalements", "DiscordBot" } };
        }

        /// <summary>Où est la base de la MJ-IA : à côté de celle du chat (dossier des bases du serveur ou de la copie d'essai).</summary>
        internal static string CheminBase()
            => Path.Combine(Path.GetDirectoryName(Paths.JournauxDb) ?? Paths.DatabaseDir, "moderation_ia.db");

        private static void Demarrer()
        {
            var magasin = new MagasinModerationIA(CheminBase());
            ModerationApi.Brancher(magasin);
            var resume = magasin.Resume();
            Console.WriteLine($"[MJ-IA] {magasin.Chemin} : {resume.GetValueOrDefault("decisions")} décision(s), {resume.GetValueOrDefault("aValider")} à valider ; " +
                              (ReglagesModerationIA.EstActive() ? "ALLUMÉE." : "éteinte (réglage moderation_ia.actif)."));

            bool peutCreer = ReglagesServeur.Actuel.Profil == Profil.Developpement;
            try
            {
                Secrets.LireOuCreer(ReglagesModerationIA.NomCle, peutCreer, out bool cree);
                if (cree) Console.WriteLine($"[MJ-IA] Clé du moteur créée dans {Secrets.Source.Nom}.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MJ-IA] Pas de clé du moteur, sa porte reste fermée : {ex.Message}");
                return;
            }

            var porte = new PorteIA(() => Secrets.Lire(ReglagesModerationIA.NomCle), () => Secrets.Lire(ReglagesDiscord.NomCle));
            int port = Instancia.Actual.PuertoAdmin + ReglagesModerationIA.Nombre(ReglagesModerationIA.DecalagePort, 11);
            Ecouteur = new EcouteurIA(port, porte);
            _ = OuvrirAsync(Ecouteur);
        }

        private static async Task OuvrirAsync(EcouteurIA ecouteur)
        {
            for (int essai = 1; essai <= Essais; essai++)
            {
                try
                {
                    ecouteur.Demarrer();
                    Console.WriteLine($"[MJ-IA] Porte de l'IA à l'écoute sur 127.0.0.1:{ecouteur.Port} (/ia/v1).");
                    return;
                }
                catch (Exception ex)
                {
                    if (essai == Essais)
                        Console.WriteLine($"[MJ-IA] Port {ecouteur.Port} impossible à ouvrir : {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }
        }
    }
}
