using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>Le module : inscrit le bonus de groupe au registre des taux et branche la déconnexion.</summary>
    internal sealed class ModuleRechercheDonjon : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("RechercheDonjon",
                "la recherche de donjon : file Duo / Équipe, 60 s pour accepter, blocage après un refus, entrée en salle 1 et bonus de groupe",
                () =>
                {
                    RegistreTaux.Actuel.Inscrire(BonusGroupeDonjon.Source());
                    ServiceRechercheDonjon.Abonner();
                    Console.WriteLine("[Recherche de donjon] Prête : .recherche, et le bonus de groupe inscrit aux taux.");
                }) { Apres = new[] { "Database" } };
        }
    }

    /// <summary>Les demandes de la fenêtre officielle « Recherche de groupe › Donjons ».</summary>
    internal sealed class RoutesRechercheDonjon : IDeclareMessages
    {
        public RoutesRechercheDonjon() => ServiceRechercheDonjon.Abonner();

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ProtocoleRechercheDonjon.Chercher, "recherche de donjon : lancer la recherche", async c =>
            {
                byte[]? kke = ConnectionProtocol.ReadPayload(c.Payload, c.Type);
                string texte = ProtocoleRechercheDonjon.EstAleatoire(kke)
                    ? "Le mode aléatoire de la recherche de donjon n'est pas encore ouvert : coche un ou plusieurs donjons."
                    : await ServiceRechercheDonjon.InscrireAsync(c.Session, ProtocoleRechercheDonjon.DonjonsDemandes(kke), duo: true, equipe: true);
                await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
            });
            yield return new RouteMessage(ProtocoleRechercheDonjon.Accepter, "recherche de donjon : accepter le groupe trouvé",
                c => RepondreAsync(c, ServiceRechercheDonjon.RepondreAsync(c.Session, true)));
            yield return new RouteMessage(ProtocoleRechercheDonjon.Quitter, "recherche de donjon : quitter (refuser le groupe trouvé)",
                c => RepondreAsync(c, ServiceRechercheDonjon.QuitterAsync(c.Session)));
            yield return new RouteMessage(ProtocoleRechercheDonjon.Annuler, "recherche de donjon : annuler la recherche",
                c => RepondreAsync(c, ServiceRechercheDonjon.QuitterAsync(c.Session)));
        }

        private static async Task RepondreAsync(ContexteMessage c, Task<string> quoi)
        {
            string texte = await quoi;
            if (!string.IsNullOrEmpty(texte))
                await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }
    }

    /// <summary>
    /// <c>.recherche</c> : la recherche de donjon par le chat, pour tous les joueurs (et les bots
    /// d'essai), en attendant que la fenêtre officielle soit vue à l'écran.
    /// </summary>
    internal sealed class CommandesRechercheDonjon : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            ServiceRechercheDonjon.Abonner();
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".recherche", ".recherche", [".rdd"], CommandHandler.CategorieJoueurs,
                    ".recherche [<donjons> [duo|equipe] | oui | non | quitter | liste]",
                    "La recherche de donjon : s'inscrire pour 1 à 10 donjons (numéros séparés par des virgules ; le chef inscrit son groupe), " +
                    "accepter ou refuser le groupe trouvé (60 s, un refus bloque 10 min), quitter la file ; sans mot : où on en est.", false, ""),
                null, TraiterAsync);
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            if (s == null || s.CharacterId != c.Personnage || c.Personnage == 0) { await c.Repondre("En jeu seulement."); return; }

            var mots = (c.Arguments ?? "").Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                          .Select(m => m.Trim().ToLowerInvariant()).ToList();
            string texte;
            if (mots.Count == 0) texte = ServiceRechercheDonjon.Etat(s);
            else if (mots[0] is "oui" or "accepter" or "ok") texte = await ServiceRechercheDonjon.RepondreAsync(s, true);
            else if (mots[0] is "non" or "refuser") texte = await ServiceRechercheDonjon.RepondreAsync(s, false);
            else if (mots[0] is "quitter" or "stop" or "annuler") texte = await ServiceRechercheDonjon.QuitterAsync(s);
            else if (mots[0] is "liste") texte = ServiceRechercheDonjon.Liste(s);
            else
            {
                bool duo = mots.Contains("duo"), equipe = mots.Contains("equipe") || mots.Contains("équipe");
                if (!duo && !equipe) duo = equipe = true;
                var ids = new List<int>();
                foreach (string m in mots.Where(m => m is not ("duo" or "equipe" or "équipe")))
                {
                    if (int.TryParse(m, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) ids.Add(id);
                    else { await c.Repondre($"« {m} » n'est pas un numéro de donjon. .recherche liste donne ceux de ton niveau."); return; }
                }
                texte = await ServiceRechercheDonjon.InscrireAsync(s, ids, duo, equipe);
            }
            if (!string.IsNullOrEmpty(texte)) await c.Repondre(texte);
        }
    }
}
