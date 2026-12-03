using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Maisons
{
    /// <summary>
    /// Les messages des maisons (étape D1b-37), par l'aiguillage. Les codes propres aux maisons
    /// (izv, jal, jan, izq, khv, jao) sont pris toujours ; kcr, kee et kla, partagés, seulement si la
    /// fenêtre de la maison (achat, vente, code, coffre) est ouverte.
    /// </summary>
    internal sealed class RoutesMaisons : IDeclareMessages, IFournitModules
    {
        private static int _abonne;

        public RoutesMaisons() => Abonner();

        internal static void Abonner()
        {
            // Les maisons de la carte dans le jss (sans elles la fenêtre d'achat plante chez le client).
            Accroches.AjouterComplementCarte("maisons", Maisons.ComplementCarte);
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            Accroches.SortieDuMonde += s => EtatModules.Retirer<EtatMaison>(s);
            // La liste « Mes maisons » du compte (jaa), comme l'officiel à l'entrée dans le monde.
            Accroches.EntreeDansLeMonde += s =>
            {
                if (!ReglagesMaisons.EstActif()) return;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Maisons.EnvoyerListeAsync(s);
                        Console.WriteLine($"[Maisons] Liste des maisons du compte {s.AccountId} envoyée (jaa).");
                        // Étape D1b-221 : l'onglet Maisons de la fenêtre de guilde (jjs), seulement dans une guilde.
                        if (Maisons.GuildeDe(s.CharacterId) > 0)
                        {
                            await Maisons.EnvoyerMaisonsDeGuildeAsync(s);
                            Console.WriteLine($"[Maisons] Maisons de la guilde envoyées à {s.CharacterId} (jjs).");
                        }
                    }
                    catch (Exception ex) { Console.WriteLine($"[Maisons] Liste du compte non envoyée : {ex.Message}"); }
                });
            };
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Maisons", "initialiser le stockage des maisons et migrer les codes",
                () => _ = StockMaisons.Actuel) { Apres = ["Database", "Secrets"], Essentiel = true };
        }

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ProtocoleMaisons.DemandePlaque, "maison : plaque (fenêtre d'achat ou de vente)", c => Maisons.PlaqueAsync(c.Session, c.Payload));
            yield return new RouteMessage(ProtocoleMaisons.Acheter, "maison : acheter", c => Maisons.AcheterAsync(c.Session, c.Payload));
            yield return new RouteMessage(ProtocoleMaisons.Vendre, "maison : mettre en vente ou retirer de la vente", c => Maisons.VendreAsync(c.Session, c.Payload));
            yield return new RouteMessage(ProtocoleMaisons.ChangerCode, "maison : changer le code", c =>
                Maisons.CodeAsync(c.Session, c.Stream, ProtocoleMaisons.Texte(ConnectionProtocol.ReadPayload(c.Payload, ProtocoleMaisons.ChangerCode), 1), changer: true));
            yield return new RouteMessage(ProtocoleMaisons.UtiliserCode, "maison : entrer avec le code", c =>
                Maisons.CodeAsync(c.Session, c.Stream, ProtocoleMaisons.Texte(ConnectionProtocol.ReadPayload(c.Payload, ProtocoleMaisons.UtiliserCode), 1), changer: false));
            yield return new RouteMessage(ProtocoleMaisons.CodeSaisi, "maison : entrer avec le code (saisie)", c =>
                Maisons.CodeAsync(c.Session, c.Stream, ProtocoleMaisons.Texte(ConnectionProtocol.ReadPayload(c.Payload, ProtocoleMaisons.CodeSaisi), 1), changer: false));
            yield return new RouteMessage(ProtocoleMaisons.DroitsGuilde, "maison : droits de guilde", c => Maisons.DroitsGuildeAsync(c.Session, c.Payload));

            yield return new RouteMessage(Op.Kcr, "coffre de maison : déposer ou retirer un objet", c => Maisons.DeplacerAsync(c.Session, c.Payload))
            { Prend = c => Maisons.CoffreOuvert(c.Session) };
            yield return new RouteMessage(Op.Kee, "coffre de maison : kamas (refusés)", c =>
            {
                Console.WriteLine($"[Maisons] {c.Session.State.CharacterName} : kamas refusés (le coffre de maison ne prend que des objets).");
                return Task.CompletedTask;
            })
            { Prend = c => Maisons.CoffreOuvert(c.Session) };
            yield return new RouteMessage(Op.Kla, "coffre de maison : fermer", c => Maisons.FermerCoffreAsync(c.Session))
            { Prend = c => Maisons.CoffreOuvert(c.Session) };
            yield return new RouteMessage(Op.Kla, "maison : fermer la fenêtre d'achat, de vente ou du code", c => Maisons.FermerDialogueAsync(c.Session))
            { Prend = c => Maisons.DialogueOuvert(c.Session) };
        }
    }

    /// <summary><c>.maison</c> : la liste de ses maisons ; <c>.maison guilde</c> / <c>.maison seul</c> pour partager celle où l'on est.</summary>
    internal sealed class CommandesMaisons : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            RoutesMaisons.Abonner();
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".maison", ".maison", [".casa", ".house"], CommandHandler.CategorieJoueurs, ".maison [guilde | seul]",
                    "Ses maisons (prix de vente, code, partage) ; dans sa maison : la partager avec sa guilde (entrer et coffre) ou arrêter.", false, ""),
                null, JoueurAsync);
        }

        private static async Task JoueurAsync(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            if (s == null || s.CharacterId != c.Personnage) { await c.Repondre(TextesMaisons.Get(c.Langue, "en_jeu_seulement")); return; }
            string mot = (c.Arguments ?? "").Trim().ToLowerInvariant();
            if (mot is "guilde" or "gremio" or "guild" or "seul" or "solo" or "alone")
            {
                var ici = Maisons.MaisonDeLInterieur(s);
                if (ici == null) { await c.Repondre(TextesMaisons.Get(c.Langue, "pas_dans_une_maison")); return; }
                bool partager = mot is "guilde" or "gremio" or "guild";
                await Maisons.PartagerAsync(s, ici.Instance, partager, Maisons.DroitsParDefaut);
                return;
            }
            var lignes = Maisons.Lignes(s).ToList();
            if (lignes.Count == 0) { await c.Repondre(TextesMaisons.Get(c.Langue, "aucune")); return; }
            foreach (var l in lignes) await c.Repondre(l);
        }
    }
}
