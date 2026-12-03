using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Les messages du coffre de guilde (étape D1b-17), par l'aiguillage. <c>kcr</c>, <c>kee</c> et
    /// <c>kla</c> sont partagés (banque, échange, HDV, percepteur…) : chaque route ne les prend que si
    /// le coffre de guilde est ouvert.
    /// </summary>
    internal sealed class RoutesCoffreGuilde : IDeclareMessages
    {
        private static int _abonne;

        public RoutesCoffreGuilde() => Abonner();

        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            // Quitter le monde ferme le coffre (l'état de la connexion est oublié avec elle).
            Accroches.SortieDuMonde += s =>
            {
                long guilde = EtatModules.SiPresent<EtatCoffre>(s)?.Guilde ?? 0;
                EtatModules.Retirer<EtatCoffre>(s);
                // Étape D1b-122 : les autres ne le voient plus dans « qui regarde le coffre ».
                if (guilde > 0) _ = Task.Run(() => CoffreGuilde.NeRegardePlusAsync(s, guilde));
            };
            Accroches.CarteAffichee += (session, carte) =>
            {
                if (EtatModules.SiPresent<AttenteFermetureBanque>(session) is { } attente && attente.Carte != carte)
                    EtatModules.Retirer<AttenteFermetureBanque>(session);
                return Task.CompletedTask;
            };
        }

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Kcr, "coffre de guilde : déposer ou retirer un objet", c => CoffreGuilde.DeplacerAsync(c.Session, c.Payload))
            { Prend = c => CoffreGuilde.EstOuvert(c.Session) };
            // Pas de kamas dans le coffre de guilde (comme l'officiel) : pris et ignoré, pour qu'ils n'aillent nulle part ailleurs.
            yield return new RouteMessage(Op.Kee, "coffre de guilde : kamas (refusés)", c =>
            {
                Console.WriteLine($"[Coffre de guilde] {c.Session.State.CharacterName} : kamas refusés (le coffre de guilde ne prend que des objets).");
                return Task.CompletedTask;
            })
            { Prend = c => CoffreGuilde.EstOuvert(c.Session) };
            yield return new RouteMessage(Op.Kla, "coffre de guilde : fermer", c => CoffreGuilde.FermerOuOuvrirApresBanqueAsync(c.Session))
            { Prend = c => CoffreGuilde.EstOuvert(c.Session) || CoffreGuilde.AttendFermetureBanque(c.Session) };
            // Clic sur un onglet (mesuré en jeu : jll { f2: numéro }) : le serveur renvoie l'onglet demandé.
            yield return new RouteMessage(ProtocoleCoffreGuilde.ChoisirOnglet, "coffre de guilde : changer d'onglet", async c =>
            {
                byte[]? jll = ConnectionProtocol.ReadPayload(c.Payload, ProtocoleCoffreGuilde.ChoisirOnglet);
                int onglet = jll == null ? 0 : (int)Banque.Champs.Var(jll, 2);
                if (onglet <= 0) return;
                string texte = await CoffreGuilde.OuvrirAsync(c.Session, onglet);
                if (!string.IsNullOrEmpty(texte))
                    await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
            })
            { Prend = c => CoffreGuilde.EstOuvert(c.Session) };
            // Étape D1b-73 (lus dans le client avec REA) : déplacer un objet d'un onglet à l'autre, et
            // modifier un onglet (nom, icône, types acceptés).
            yield return new RouteMessage(ProtocoleCoffreGuilde.DeplacerEntreOnglets, "coffre de guilde : déplacer un objet d'un onglet à l'autre",
                c => CoffreGuilde.DeplacerEntreOngletsAsync(c.Session, c.Payload))
            { Prend = c => CoffreGuilde.EstOuvert(c.Session) };
            yield return new RouteMessage(ProtocoleCoffreGuilde.ModifierOnglet, "coffre de guilde : modifier un onglet", async c =>
            {
                var m = ProtocoleCoffreGuilde.LireModification(ConnectionProtocol.ReadPayload(c.Payload, ProtocoleCoffreGuilde.ModifierOnglet));
                if (m == null) return;
                string texte = await CoffreGuilde.ModifierOngletAsync(c.Session, m);
                if (!string.IsNullOrEmpty(texte))
                    await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
            })
            { Prend = c => CoffreGuilde.EstOuvert(c.Session) };
        }
    }

    /// <summary><c>.coffre</c> : ouvrir le coffre de sa guilde (un onglet), en voir les ressources et le journal.</summary>
    internal sealed class CommandesCoffreGuilde : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            RoutesCoffreGuilde.Abonner();
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".coffre", ".coffre", [".cofre", ".chest"], CommandHandler.CategorieJoueurs, ".coffre [1-4 | journal]",
                    "Le coffre de sa guilde : l'ouvrir (sur un onglet), les 20 derniers dépôts et retraits.", false, ""),
                null, JoueurAsync);
        }

        private static GameSession? Session(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            return s != null && s.CharacterId == c.Personnage ? s : null;
        }

        private static async Task JoueurAsync(ContexteCommande c)
        {
            var s = Session(c);
            if (s == null) { await c.Repondre(CoffreGuilde.Texte(c.Langue, "en_jeu_seulement")); return; }
            string mot = (c.Arguments ?? "").Trim().ToLowerInvariant();
            var guilde = Managers.GuildStore.GuildOf(s.CharacterId);
            switch (mot)
            {
                case "journal":
                {
                    if (guilde == null) { await c.Repondre(CoffreGuilde.Texte(c.Langue, "sans_guilde")); return; }
                    var acces = CoffreGuilde.AccesDe(guilde.Id, s.CharacterId);
                    var lignes = StockCoffreGuilde.Actuel.Journal(guilde.Id, 20)
                        .Where(l => acces.Consulter(l.Onglet)).ToList();
                    if (lignes.Count == 0) { await c.Repondre(CoffreGuilde.Texte(c.Langue, "journal_vide")); return; }
                    foreach (var l in lignes)
                        await c.Repondre(CoffreGuilde.Texte(c.Langue, "journal_ligne", l.Quand.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture), l.Onglet,
                            acces.NomDansLeJournal ? l.Nom + " " : "",
                            l.Vers > 0 ? CoffreGuilde.Texte(c.Langue, "journal_deplace", l.Vers)
                                       : CoffreGuilde.Texte(c.Langue, l.Depot ? "journal_depose" : "journal_retire"), l.Quantite, l.Gid));
                    return;
                }
                case "ressources" when ReglagesCoffreGuilde.RessourcesVisibles():
                {
                    if (guilde == null) { await c.Repondre(CoffreGuilde.Texte(c.Langue, "sans_guilde")); return; }
                    var soldes = RessourcesGuilde.Actuel.Soldes(guilde.Id);
                    await c.Repondre(soldes.Count == 0 ? CoffreGuilde.Texte(c.Langue, "ressources_aucune")
                        : CoffreGuilde.Texte(c.Langue, "ressources_liste", string.Join(", ", soldes.Select(p => $"{p.Key} {p.Value.ToString("N0", CultureInfo.GetCultureInfo("fr-FR"))}"))));
                    return;
                }
                default:
                {
                    int onglet = int.TryParse(mot, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
                    string texte = await CoffreGuilde.OuvrirAsync(s, onglet);
                    if (!string.IsNullOrEmpty(texte)) await c.Repondre(texte);
                    return;
                }
            }
        }
    }

    /// <summary>Les réglages du coffre de guilde (étape D1b-17), dans le panel.</summary>
    internal sealed class ReglagesCoffreGuilde : IDeclareReglages
    {
        public const string Module = "Coffre de guilde";
        public const string Actif = "coffre_guilde.actif";
        public const string NombreOnglets = "coffre_guilde.onglets";
        public const string CasesParOnglet = "coffre_guilde.cases";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module, "Les guildes peuvent ouvrir leur coffre (non : il ne s'ouvre plus ; rien n'est perdu).", true);
            yield return Reglage.Nombre(NombreOnglets, Module, "Onglets ouverts dans le coffre de chaque guilde (1 à 4 ; le jeu en a 4, gratuits sur les serveurs classiques).", 4, 1, 4);
            yield return Reglage.Nombre(CasesParOnglet, Module, "Cases par onglet (officiel : 100) ; un objet identique déjà là ne prend pas de case de plus.", 100, 1, 10_000);
            yield return Reglage.Texte(NiveauxDesOnglets, Module, "Niveau de guilde qui ouvre chaque onglet, dans l'ordre (officiel : 1,3,7,11 ; « 1,1,1,1 » : tout ouvert). Un onglet fermé garde ses objets : on peut seulement les retirer.", NiveauxCoffre.Officiel);
            yield return Reglage.OuiNon(ALaBanque, Module, "Le coffre ne s'ouvre qu'après avoir parlé à un banquier, sur sa carte (comme l'officiel, départ D1b-237 ; non : « .coffre » partout).", true);
            yield return Reglage.OuiNon(RessourcesReglage, Module, "« .coffre ressources » montre la réserve de kamas, Osatons et ogrines de la guilde (contenu de saison, rien ne l'alimente en V1 ; non : la commande ne la montre pas).", false);
            yield return Reglage.Nombre(NomMaxReglage, Module, "Longueur maximale du nom d'un onglet.", 30, 1, 100);
            yield return Reglage.Nombre(ApresBanqueReglage, Module, TextesCoffreGuilde.Get("fr", "reglage.apres_banque"), ApresBanqueParDefaut, 1, 5_000);
            yield return Reglage.Nombre(AttenteBanqueReglage, Module, TextesCoffreGuilde.Get("fr", "reglage.attente_banque"), AttenteBanqueParDefaut, 1, 60_000);
            yield return Reglage.Nombre(JournalReglage, Module, "Lignes de l'onglet « Coffre » du journal de guilde (officiel : les 50 dernières).", 50, 1, 500);
        }

        public const string NiveauxDesOnglets = "coffre_guilde.niveaux_onglets";
        public const string ALaBanque = "coffre_guilde.seulement_a_la_banque";
        /// <summary>D1b-237 : les ressources de guilde sont pour une saison, cachées en V1.</summary>
        public const string RessourcesReglage = "coffre_guilde.ressources_visibles";
        public const string NomMaxReglage = "coffre_guilde.nom_max";
        public const string JournalReglage = "coffre_guilde.journal_lignes";

        public const string ApresBanqueReglage = "coffre_guilde.apres_banque_ms";
        public const string AttenteBanqueReglage = "coffre_guilde.attente_banque_ms";
        private const long ApresBanqueParDefaut = 600;
        private static readonly int AttenteBanqueParDefaut = LireAttenteBanque();

        internal static int ApresBanqueMs() => (int)Math.Clamp(Lire(() => ReglagesServeur.Entier(ApresBanqueReglage), ApresBanqueParDefaut), 1, 5_000);
        internal static int AttenteBanqueMs() => Math.Max(ApresBanqueMs(),
            (int)Lire(() => ReglagesServeur.Entier(AttenteBanqueReglage), (long)AttenteBanqueParDefaut));

        private static int LireAttenteBanque()
        {
            const int repli = 5_000;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Astresang.Launcher.Paths.Resolve("coffre_guilde.json")));
                return doc.RootElement.TryGetProperty(AttenteBanqueReglage, out var limite)
                    && limite.TryGetInt32(out int ms) && ms is >= 1 and <= 60_000 ? ms : repli;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return repli;
            }
        }

        internal static int LignesDuJournal() => (int)Math.Clamp(Lire(() => ReglagesServeur.Entier(JournalReglage), 50L), 1, 500);

        internal static string NiveauxOnglets() => Lire(() => ReglagesServeur.Valeur(NiveauxDesOnglets), NiveauxCoffre.Officiel);
        internal static bool RessourcesVisibles() => Lire(() => ReglagesServeur.Booleen(RessourcesReglage), false);
        internal static bool SeulementALaBanque() => Lire(() => ReglagesServeur.Booleen(ALaBanque), true);
        internal static int NomMax() => (int)Math.Clamp(Lire(() => ReglagesServeur.Entier(NomMaxReglage), 30L), 1, 100);

        private static T Lire<T>(Func<T> f, T defaut)
        {
            try { return f(); } catch { return defaut; }
        }

        internal static bool EstActif() => Lire(() => ReglagesServeur.Booleen(Actif), true);
        internal static int Onglets() => (int)Math.Clamp(Lire(() => ReglagesServeur.Entier(NombreOnglets), 4L), 1, DroitsCoffre.NombreOnglets);
        internal static int Cases() => (int)Math.Clamp(Lire(() => ReglagesServeur.Entier(CasesParOnglet), 100L), 1, 10_000);
    }
}
