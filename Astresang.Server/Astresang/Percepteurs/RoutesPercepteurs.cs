using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>
    /// Les messages des percepteurs (étape D1b-18), par l'aiguillage. Tous partagés : chaque route ne
    /// prend le message que s'il parle d'un percepteur (sinon il suit son chemin d'avant).
    /// <list type="bullet">
    /// <item><c>iuu</c> : double clic sur une potion de percepteur (les autres objets : comme avant).</item>
    /// <item><c>iov</c> : « Parler » sur un percepteur (les PNJ et l'HDV : comme avant).</item>
    /// <item><c>kcr</c>, <c>kee</c>, <c>kla</c> : la fenêtre de récolte ouverte.</item>
    /// </list>
    /// Les accroches : la carte affichée (montrer le percepteur), la fin du combat et le partage des
    /// kamas (la collecte).
    /// </summary>
    internal sealed class RoutesPercepteurs : IDeclareMessages
    {
        private static int _abonne;

        public RoutesPercepteurs() => Abonner();

        /// <summary>Une seule fois, même si l'aiguillage refait sa découverte (tests).</summary>
        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            Accroches.CarteAffichee += ServicePercepteurs.SurCarteAfficheeAsync;
            FightEvents.Acaba += CollectePercepteurs.SurFinDeCombat;
            FightEvents.AlRepartir += CollectePercepteurs.SurPartage;
            // Les attaques (D1b-19).
            FightEvents.Acaba += AttaquesPercepteurs.SurFinDeCombat;
            FightEvents.Anula += AttaquesPercepteurs.SurAnnulation;
            FightEvents.AlRepartir += AttaquesPercepteurs.SurPartage;
            // Le premier défenseur pilote le percepteur (D1b-74).
            FightHandler.PiloteDeMonstre = AttaquesPercepteurs.PiloteDe;
        }

        /// <summary>
        /// Le message « Attaquer » du menu du percepteur : <c>hkc</c>, vide (TaxCollectorMenuMaker
        /// .OnAttackTaxCollectorClick → message interne <c>dhd</c> → <c>eoy.bane</c> → <c>hkc</c> ; un
        /// seul percepteur par carte, le jeu ne dit pas lequel).
        /// </summary>
        public const string AttaquerPercepteur = "hkc";

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage("iuu", "percepteur : utiliser une potion de percepteur",
                async c =>
                {
                    string texte = await ServicePercepteurs.PoserAsync(c.Session, ServicePercepteurs.PotionUtilisee(c.Payload));
                    if (!string.IsNullOrEmpty(texte))
                        await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
                })
            { Prend = c => ServicePercepteurs.PotionUtilisee(c.Payload) != 0 };

            yield return new RouteMessage(Op.Iov, "percepteur : parler, récolter",
                c => ServicePercepteurs.ParlerAsync(c.Session, c.Payload))
            { Prend = c => ServicePercepteurs.Clique(c.Payload) != null };

            yield return new RouteMessage(AttaquerPercepteur, "percepteur : attaquer celui de la carte",
                async c =>
                {
                    string texte = await AttaquesPercepteurs.AttaquerAsync(c.Session);
                    if (!string.IsNullOrEmpty(texte))
                        await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
                })
            { Prend = c => MagasinPercepteurs.SurCarte(c.Session.State.MapId) != null };

            yield return new RouteMessage(Op.Kcr, "percepteur : prendre un objet",
                c => ServicePercepteurs.PrendreObjetAsync(c.Session, c.Payload))
            { Prend = c => ServicePercepteurs.FenetreOuverte(c.Session) };
            yield return new RouteMessage(Op.Kee, "percepteur : prendre des kamas",
                c => ServicePercepteurs.PrendreKamasAsync(c.Session, c.Payload))
            { Prend = c => ServicePercepteurs.FenetreOuverte(c.Session) };
            yield return new RouteMessage(Op.Kla, "percepteur : fermer la récolte",
                c => ServicePercepteurs.FermerAsync(c.Session))
            { Prend = c => ServicePercepteurs.FenetreOuverte(c.Session) };
        }
    }

    /// <summary>
    /// <c>.percepteur</c> pour les joueurs (poser, récolter, liste) et <c>.percepteurmj</c> pour le staff
    /// (poser sans potion, retirer, essayer un type de fenêtre).
    /// </summary>
    internal sealed class CommandesPercepteurs : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            RoutesPercepteurs.Abonner();
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".percepteur", ".percepteur", [".perco"], CommandHandler.CategorieJoueurs, ".percepteur [poser | recolter | attaquer | defendre | liste]",
                    "Les percepteurs : poser (avec une potion de percepteur du sac), récolter celui de sa carte, attaquer celui de la carte (une autre guilde), défendre celui de sa guilde qui est attaqué, la liste avec ce qu'ils portent.", false, ""),
                null, JoueurAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".percepteurmj", ".percepteurmj", [".percomj"], CommandHandler.CategorieEssais, ".percepteurmj [poser | retirer | fenetre <genre> | tout]",
                    "Staff : poser un percepteur pour sa guilde sans potion ni rang, retirer celui de la carte (son butin part avec), ouvrir sa fenêtre avec un autre type, la liste de tous.", false, ""),
                "pnj.modifier", StaffAsync);
        }

        private static GameSession? Session(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            return s != null && s.CharacterId == c.Personnage ? s : null;
        }

        private static async Task JoueurAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre("En jeu seulement."); return; }
            string mot = (c.Arguments ?? "").Trim().ToLowerInvariant();
            switch (mot)
            {
                case "poser":
                    await c.Repondre(await ServicePercepteurs.PoserAsync(s));
                    return;
                case "attaquer":
                {
                    string texte = await AttaquesPercepteurs.AttaquerAsync(s);
                    if (!string.IsNullOrEmpty(texte)) await c.Repondre(texte);
                    return;
                }
                case "defendre":
                case "défendre":
                    await c.Repondre(await AttaquesPercepteurs.DefendreAsync(s));
                    return;
                case "recolter":
                case "récolter":
                {
                    var p = MagasinPercepteurs.SurCarte(s.State.MapId);
                    var guilde = Managers.GuildStore.GuildOf(s.CharacterId);
                    if (p == null) { await c.Repondre("Aucun percepteur sur cette carte."); return; }
                    if (guilde == null || !RegleDePose.PeutRecolter(p, guilde.Id, Managers.GuildStore.RankOf(s.CharacterId), s.CharacterId, ReglagesPercepteurs.Actuelles()))
                    {
                        await c.Repondre(ServicePercepteurs.Description(p, c.Langue, false));
                        return;
                    }
                    await c.Repondre(await ServicePercepteurs.RecolterAsync(s, p));
                    return;
                }
                default:
                {
                    var ici = MagasinPercepteurs.SurCarte(s.State.MapId);
                    if (ici != null) await c.Repondre("Ici : " + ServicePercepteurs.Description(ici, c.Langue, false));
                    foreach (var ligne in ServicePercepteurs.Liste(s.CharacterId, c.Langue)) await c.Repondre(ligne);
                    return;
                }
            }
        }

        private static async Task StaffAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre("En jeu seulement."); return; }
            var mots = (c.Arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string mot = mots.Length > 0 ? mots[0].ToLowerInvariant() : "";
            var ici = MagasinPercepteurs.SurCarte(s.State.MapId);
            switch (mot)
            {
                case "poser":
                    await c.Repondre(await ServicePercepteurs.PoserAsync(s, sansPotion: true));
                    return;
                case "retirer":
                    if (ici == null) { await c.Repondre("Aucun percepteur sur cette carte."); return; }
                    MagasinPercepteurs.Retirer(ici.Id);
                    await ServicePercepteurs.EffacerDeLaCarteAsync(s, ici);
                    Console.WriteLine($"[Percepteurs] Staff {s.State.CharacterName} retire le percepteur {ici.Id} de {ici.Carte}.");
                    await c.Repondre($"Percepteur {ici.Id} retiré (son butin part avec lui).");
                    return;
                case "fenetre":
                    if (ici == null) { await c.Repondre("Aucun percepteur sur cette carte."); return; }
                    int genre = mots.Length > 1 && int.TryParse(mots[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int g) ? g : 16;
                    await ServicePercepteurs.OuvrirAsync(s, ici, genre);
                    await c.Repondre($"Fenêtre du percepteur {ici.Id} ouverte avec le type {genre}.");
                    return;
                default:
                    var tous = MagasinPercepteurs.Liste();
                    await c.Repondre($"{tous.Count} percepteur(s) posé(s).");
                    foreach (var p in tous.Take(30))
                        await c.Repondre($"#{p.Id} guilde {p.Guilde} carte {p.Carte} sous-zone {p.SousZone} : {p.Kamas} kamas, posé par {p.PosePar}.");
                    return;
            }
        }
    }
}
