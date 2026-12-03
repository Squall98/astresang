using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.SignalementsDuJeu;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>
    /// Le module du bot Discord (étape DP-24) : la table des liens Discord dans <c>auth.db</c>, la clé du bot
    /// (<c>astresang/bot-serveur</c>), et sa porte sur 127.0.0.1 (port admin + <c>discord_bot.decalage_port</c>).
    /// En développement, le serveur crée lui-même la clé (personne ne la voit) ; en production elle doit être rangée,
    /// sinon la porte reste fermée et le jeu tourne quand même.
    /// </summary>
    internal sealed class ModuleDiscord : IFournitModules
    {
        private const int Essais = 15;

        internal static MagasinLiensDiscord? Liens { get; private set; }
        internal static EcouteurBot? Ecouteur { get; private set; }

        /// <summary>Les bots vus et les demandes de modules du PanelBot (DP-24b).</summary>
        internal static EtatBots? Bots { get; private set; }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("DiscordBot",
                "la porte du bot Discord (127.0.0.1) : /bug relayé au panel, signalements venus de Discord, lien Discord du compte, sanctions Discord et modules des bots",
                Demarrer) { Apres = new[] { "Database", "Comptes", "Signalements" } };
        }

        /// <summary>Pour les tests : les liens et l'état des bots que voient les routes du panel (null : rien de branché).</summary>
        internal static void PourLesTests(MagasinLiensDiscord? liens, EtatBots? bots)
        {
            Liens = liens;
            Bots = bots;
        }

        private static void Demarrer()
        {
            Liens = new MagasinLiensDiscord(Paths.AuthConnectionString);
            Console.WriteLine($"[Discord] {Liens.CompterLiens()} compte(s) lié(s) à Discord.");
            // DP-24b : les sanctions Discord (séparées de celles du jeu, S7.23) et l'état des bots pour le PanelBot.
            var sanctions = new MagasinSanctionsDiscord(Paths.AuthConnectionString);
            ServiceSanctionsDiscord.Brancher(sanctions);
            Bots = new EtatBots(Paths.AuthConnectionString);
            int attente = sanctions.Compter(EtatSanctionDiscord.Attente) + sanctions.Compter(EtatSanctionDiscord.Lever);
            if (attente > 0) Console.WriteLine($"[Discord] {attente} sanction(s) Discord attendent le bot.");

            bool peutCreer = ReglagesServeur.Actuel.Profil == Profil.Developpement;
            try
            {
                Secrets.LireOuCreer(ReglagesDiscord.NomCle, peutCreer, out bool cree);
                if (cree) Console.WriteLine($"[Discord] Clé du bot créée dans {Secrets.Source.Nom}.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Discord] Pas de clé du bot, sa porte reste fermée : {ex.Message}");
                return;
            }

            var porte = new PorteBot(() => Secrets.Lire(ReglagesDiscord.NomCle), new RelaisPanelHttp(), () => Liens);
            int port = Instancia.Actual.PuertoAdmin + (int)ReglagesServeur.Entier(ReglagesDiscord.DecalagePort);
            Ecouteur = new EcouteurBot(port, porte);
            _ = OuvrirAsync(Ecouteur);
        }

        private static async Task OuvrirAsync(EcouteurBot ecouteur)
        {
            for (int essai = 1; essai <= Essais; essai++)
            {
                try
                {
                    ecouteur.Demarrer();
                    Console.WriteLine($"[Discord] Porte du bot à l'écoute sur 127.0.0.1:{ecouteur.Port} (/bot/v1).");
                    return;
                }
                catch (Exception ex)
                {
                    if (essai == Essais)
                        Console.WriteLine($"[Discord] Port {ecouteur.Port} impossible à ouvrir : {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }
        }
    }
}
