using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Fights;
using Astresang.World.Quests;

namespace Astresang.Server.Ajouts.AvisRecherche
{
    /// <summary>
    /// Les avis de recherche en jeu (étape D1b-38) : chaque recherché se montre sur une carte de sa
    /// zone ; on prend son avis (la quête officielle « On recherche X », par <c>.avis</c> ou par une
    /// affiche de milice déclarée dans <c>datos/avis_recherche.json</c>) ; le battre ferme
    /// « Localiser et neutraliser » (liaison du moteur des quêtes) ; arriver ensuite sur la carte de
    /// la milice le livre, et la quête donne sa prime (ses objets : avis-jetons, kamas de glace…).
    /// Battu, il revient au bout de <c>avis.reapparition_minutes</c> si un chasseur de l'avis était
    /// dans le combat, sinon au bout de <c>avis.reapparition_sans_chasseur_minutes</c> (officiel : tout de suite).
    /// </summary>
    public static class ServiceAvis
    {
        public const string CleActif = "avis.actif";
        public const string CleRetour = "avis.reapparition_minutes";
        public const string CleRetourSansChasseur = "avis.reapparition_sans_chasseur_minutes";
        public const string ClePosition = "avis.montrer_position";
        public const string CleLignes = "avis.lignes_liste";
        public const string CleAffiches = "avis.affiches";
        public const string CleDroitPrendre = "avis.droit_prendre";

        /// <summary>Le droit qui garde <c>.avis prendre</c> au staff (étape D1b-104) : celui qui modifie les quêtes.</summary>
        public const string DroitPrendreDeDepart = "quetes.modifier";

        /// <summary>Où est un recherché : sa carte et son groupe, ou l'heure où il revient.</summary>
        public sealed class Apparition
        {
            public int Monstre { get; init; }
            public CarteAvis? Carte { get; set; }
            public long Groupe { get; set; }
            public DateTime? RevientA { get; set; }
        }

        private static readonly ConcurrentDictionary<int, Apparition> Apparitions = new();
        private static readonly Random Hasard = new();
        private static int _demarre;

        public static CatalogueAvis Catalogue => CatalogueAvis.Actuel;

        public static bool Actif => ReglagesServeur.Actuel.Booleen(CleActif);

        /// <summary>Où en est ce recherché (null : jamais posé).</summary>
        public static Apparition? Ou(int monstre) => Apparitions.TryGetValue(monstre, out var a) ? a : null;

        /// <summary>Le module : liaisons des quêtes, recherchés posés, combats et cartes écoutés.</summary>
        public static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _demarre, 1) == 1) return;
            var catalogue = Catalogue;

            int liees = 0;
            bool affiches = ReglagesServeur.Actuel.Booleen(CleAffiches);
            foreach (var l in ReglesAvis.Liaisons(catalogue, o => Quests.Bindings.Of(o) != null, affiches))
            {
                Quests.Bindings.Add(l);
                liees++;
            }

            FightEvents.Acaba += AuFinDuCombat;
            Accroches.CarteAffichee += CarteAfficheeAsync;

            int poses = 0;
            if (Actif)
                foreach (int monstre in catalogue.Monstres)
                    if (Poser(monstre, annoncer: false) != null) poses++;

            Console.WriteLine($"[AvisRecherche] {catalogue.Tous.Count} avis, {liees} liaison(s) de quête " +
                              $"({(affiches ? catalogue.Affiches.Count : 0)} affiche(s) de milice), " +
                              $"{poses} recherché(s) posé(s) sur {catalogue.Monstres.Count()}" + (Actif ? "." : " (avis coupés)."));
        }

        /// <summary>Une carte où poser un recherché : pas une salle de donjon, pas vetée, avec de la place.</summary>
        internal static bool CarteUtilisable(long carte)
            => carte != 0 && !MobSpawnManager.IsVetoed(carte) && !DungeonManager.IsRoom(carte)
               && MobSpawnManager.GetInnerWalkableCells(carte).Count > 0;

        /// <summary>Pose le recherché sur une carte de sa zone. Rend son apparition, ou null s'il n'a nulle part où aller.</summary>
        public static Apparition? Poser(int monstre, bool annoncer = true)
        {
            var avis = Catalogue.DuMonstre(monstre);
            if (avis.Count == 0) return null;
            var cartes = avis.SelectMany(a => a.Cartes).GroupBy(c => c.Carte).Select(g => g.First()).ToList();
            CarteAvis? carte;
            lock (Hasard) carte = ReglesAvis.ChoisirCarte(cartes, CarteUtilisable, Hasard);
            if (carte == null)
            {
                Program.LogDebug($"[AvisRecherche] Le recherché {monstre} n'a aucune carte où se montrer.");
                return null;
            }
            var groupe = MobSpawnManager.SpawnNamed(carte.Carte, monstre, 1);
            if (groupe == null)
            {
                Console.WriteLine($"[AvisRecherche] Le recherché {monstre} n'a pas pu être posé sur la carte {carte.Carte}.");
                return null;
            }
            var app = Apparitions.AddOrUpdate(monstre, _ => new Apparition { Monstre = monstre }, (_, a) => a);
            app.Carte = carte;
            app.Groupe = groupe.MobId;
            app.RevientA = null;
            Program.LogDebug($"[AvisRecherche] Le recherché {monstre} se montre en [{carte.X},{carte.Y}] (carte {carte.Carte}, groupe #{groupe.MobId}).");
            if (annoncer)
            {
                _ = SessionRegistry.BroadcastToMapAsync(carte.Carte,
                    ConnectionProtocol.Push(Op.Jsn, Pb.New().Msg(1, ConnectionProtocol.MobGroupActor(groupe)).Build()));
            }
            return app;
        }

        /// <summary>Le recherché de ce groupe, ou 0.</summary>
        internal static int RechercheDuGroupe(long groupe)
            => groupe == 0 ? 0 : Apparitions.Values.FirstOrDefault(a => a.Groupe == groupe)?.Monstre ?? 0;

        /// <summary>
        /// Fin d'un combat : si c'était un recherché et qu'il a été battu, on prévient ses chasseurs et on
        /// le fait revenir plus tard. Appelé avant le partage de chacun : les objectifs ne sont pas encore fermés.
        /// </summary>
        private static void AuFinDuCombat(FightInstance combat, bool gagne)
        {
            int monstre = RechercheDuGroupe(combat.DefenderLeaderId);
            if (monstre == 0 || !gagne) return;
            var app = Apparitions[monstre];
            app.Groupe = 0;

            bool unChasseur = false;
            foreach (var f in combat.Azul.Where(f => !f.EsInvocado && !f.EsIlusion))
            {
                var session = SessionRegistry.FindByCharacter(f.Id);
                var log = session?.State.Quests;
                if (session == null || log == null) continue;
                foreach (var avis in Catalogue.DuMonstre(monstre))
                {
                    if (!ReglesAvis.Chasse(log, avis)) continue;
                    unChasseur = true;
                    string texte = avis.CarteLivraison == 0
                        ? TextesAvis.Get(session.State.Language, "capture_livre", avis.Nom)
                        : TextesAvis.Get(session.State.Language, "capture", avis.Nom, avis.LivraisonX, avis.LivraisonY);
                    _ = session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
                    Console.WriteLine($"[AvisRecherche] Perso {f.Id} neutralise le recherché {monstre} (avis {avis.Quete}).");
                }
            }

            var r = ReglagesServeur.Actuel;
            var delai = ReglesAvis.DelaiRetour(unChasseur, r.Entier(CleRetour), r.Entier(CleRetourSansChasseur));
            app.RevientA = DateTime.UtcNow + delai;
            Console.WriteLine($"[AvisRecherche] Le recherché {monstre} est battu ({(unChasseur ? "par un chasseur" : "sans chasseur")}) : " +
                              $"retour dans {delai.TotalMinutes:0} min.");
            _ = Task.Run(async () =>
            {
                try
                {
                    if (delai > TimeSpan.Zero) await Task.Delay(delai);
                    if (Actif) Poser(monstre);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[AvisRecherche] Le retour du recherché {monstre} a échoué : {ex.Message}");
                }
            });
        }

        /// <summary>Arrivée sur une carte : livre les recherchés capturés si c'est la carte de leur milice.</summary>
        private static async Task CarteAfficheeAsync(GameSession session, long carte)
        {
            var log = session.State.Quests;
            if (log == null || session.Stream == null) return;
            foreach (var avis in Catalogue.Tous)
            {
                if (!ReglesAvis.LivreIci(log, avis, carte)) continue;
                await Quests.TickAsync(session.Stream, avis.Quete, avis.ObjectifLivraison);
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn,
                    ConnectionProtocol.BuildNotice(TextesAvis.Get(session.State.Language, "livre", avis.Nom))));
                Console.WriteLine($"[AvisRecherche] Perso {session.CharacterId} livre {avis.Nom} (avis {avis.Quete}) sur la carte {carte}.");
            }
        }

        // ─── La commande .avis ─────────────────────────────────────────────

        /// <summary>Les lignes de <c>.avis</c> : les avis en cours et où sont les recherchés.</summary>
        internal static List<string> LignesEnCours(QuestLog log, string? langue, DateTime maintenant, bool position)
        {
            var lignes = new List<string>();
            var enCours = ReglesAvis.EnCours(log, Catalogue);
            if (enCours.Count == 0) lignes.Add(TextesAvis.Get(langue, "aucun_en_cours"));
            else
            {
                lignes.Add(TextesAvis.Get(langue, "titre_en_cours", enCours.Count));
                foreach (var a in enCours)
                {
                    if (ReglesAvis.Etat(log, a) == EtatAvis.ALivrer)
                    {
                        lignes.Add(TextesAvis.Get(langue, "a_livrer", a.Quete, a.Nom, a.LivraisonX, a.LivraisonY));
                        continue;
                    }
                    lignes.Add(TextesAvis.Get(langue, "a_capturer", a.Quete, a.Nom, a.Niveau, Zones(a, langue), Presence(a.Monstre, langue, maintenant, position)));
                }
            }
            lignes.Add(TextesAvis.Get(langue, "aide"));
            return lignes;
        }

        internal static string Zones(Avis a, string? langue)
            => a.Zones.Count > 0 ? string.Join(", ", a.Zones) : TextesAvis.Get(langue, "zone_inconnue");

        internal static string Presence(int monstre, string? langue, DateTime maintenant, bool position)
        {
            var app = Ou(monstre);
            if (app == null || (app.Groupe == 0 && app.RevientA == null)) return TextesAvis.Get(langue, "introuvable");
            if (app.Groupe != 0 && app.Carte != null)
                return position ? TextesAvis.Get(langue, "present_position", app.Carte.X, app.Carte.Y) : TextesAvis.Get(langue, "present");
            int minutes = (int)Math.Ceiling(Math.Max(0, ((app.RevientA ?? maintenant) - maintenant).TotalMinutes));
            return TextesAvis.Get(langue, "cache", minutes);
        }

        /// <summary>Les lignes de <c>.avis liste [page]</c>.</summary>
        internal static List<string> LignesListe(QuestLog log, string? langue, int page, int parPage)
        {
            var lignes = new List<string>();
            var dispo = ReglesAvis.Disponibles(log, Catalogue);
            if (dispo.Count == 0) { lignes.Add(TextesAvis.Get(langue, "liste_vide")); return lignes; }
            parPage = Math.Max(1, parPage);
            page = Math.Max(1, page);
            lignes.Add(TextesAvis.Get(langue, "titre_liste", dispo.Count));
            foreach (var a in dispo.Skip((page - 1) * parPage).Take(parPage))
                lignes.Add(TextesAvis.Get(langue, "ligne_liste", a.Quete, a.Nom, a.Niveau, Zones(a, langue)));
            int reste = dispo.Count - page * parPage;
            if (reste > 0) lignes.Add(TextesAvis.Get(langue, "liste_plus", reste, page + 1));
            return lignes;
        }

        internal static async Task TraiterCommandeAsync(ContexteCommande c)
        {
            var session = SessionRegistry.FindByCharacter(c.Personnage);
            var log = session?.State.Quests;
            if (session == null || log == null || c.Stream == null) { await c.Repondre(TextesAvis.Get(c.Langue, "en_jeu")); return; }
            if (!Actif) { await c.Repondre(TextesAvis.Get(c.Langue, "coupe")); return; }

            var r = ReglagesServeur.Actuel;
            var mots = (c.Arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string verbe = mots.Length > 0 ? mots[0].ToLowerInvariant() : "";

            if (verbe is "liste" or "list" or "lista")
            {
                int page = mots.Length > 1 && int.TryParse(mots[1], out int p) ? p : 1;
                await c.Repondre(string.Join("\n", LignesListe(log, c.Langue, page, (int)r.Entier(CleLignes))));
                return;
            }

            string? numero = verbe is "prendre" or "take" or "coger" ? (mots.Length > 1 ? mots[1] : null)
                           : int.TryParse(verbe, out _) ? verbe : null;
            if (numero != null)
            {
                int quete = int.TryParse(numero, out int q) ? q : 0;
                var avis = Catalogue.DeLaQuete(quete);
                if (avis == null) { await c.Repondre(TextesAvis.Get(c.Langue, "inconnu", numero)); return; }
                var affichesDeLAvis = r.Booleen(CleAffiches) ? Catalogue.AffichesDe(avis.Quete) : Array.Empty<AfficheAvis>();
                if (!ReglesAvis.PeutPrendreParCommande(r.Valeur(CleDroitPrendre), affichesDeLAvis.Count > 0,
                                                       d => Admin.Droits.Autorisations.A(c.Compte, d)))
                {
                    var ou = string.Join(", ", affichesDeLAvis.Select(f => $"[{f.X},{f.Y}]").Distinct());
                    await c.Repondre(TextesAvis.Get(c.Langue, "prendre_staff", ou));
                    return;
                }
                bool pris = ReglesAvis.Etat(log, avis) == EtatAvis.Libre && await Quests.StartAsync(c.Stream, avis.Quete);
                await c.Repondre(pris
                    ? TextesAvis.Get(c.Langue, "pris", avis.Nom, Zones(avis, c.Langue)) + " " + Presence(avis.Monstre, c.Langue, DateTime.UtcNow, r.Booleen(ClePosition))
                    : TextesAvis.Get(c.Langue, "pas_pris"));
                if (pris) Console.WriteLine($"[AvisRecherche] Perso {c.Personnage} prend l'avis {avis.Quete} ({avis.Nom}).");
                return;
            }

            await c.Repondre(string.Join("\n", LignesEnCours(log, c.Langue, DateTime.UtcNow, r.Booleen(ClePosition))));
        }

        /// <summary>Pour les tests : oublie les recherchés posés.</summary>
        internal static void Vider() => Apparitions.Clear();

        /// <summary>Pour les tests : déclare un recherché comme posé (ou caché jusqu'à une heure).</summary>
        internal static void Declarer(int monstre, CarteAvis? carte, long groupe, DateTime? revientA)
            => Apparitions[monstre] = new Apparition { Monstre = monstre, Carte = carte, Groupe = groupe, RevientA = revientA };
    }

    /// <summary>Les réglages des avis de recherche, dans le panel (module « Monstres »).</summary>
    internal sealed class ReglagesAvis : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ServiceAvis.CleActif, "Monstres",
                "Avis de recherche : les recherchés se montrent dans leur zone et .avis donne leurs avis. Non : plus de recherchés posés.", true);
            yield return Reglage.Nombre(ServiceAvis.CleRetour, "Monstres",
                "Avis de recherche : minutes avant qu'un recherché battu par un chasseur revienne (officiel : « plusieurs heures »).", 180, 0, 10080);
            yield return Reglage.Nombre(ServiceAvis.CleRetourSansChasseur, "Monstres",
                "Avis de recherche : minutes avant qu'un recherché battu sans chasseur de son avis revienne (officiel : tout de suite).", 0, 0, 10080);
            yield return Reglage.OuiNon(ServiceAvis.ClePosition, "Monstres",
                "Avis de recherche : .avis donne la position exacte du recherché (sinon seulement s'il est dans sa zone).", false);
            yield return Reglage.OuiNon(ServiceAvis.CleAffiches, "Monstres",
                "Avis de recherche : cliquer l'affiche d'un recherché dans la salle de la milice donne son avis, comme l'officiel (au prochain démarrage). Non : seulement par .avis prendre.", true);
            yield return Reglage.OuiNon(DocumentAvis.CleDocument, "Monstres",
                "Avis de recherche : cliquer l'affiche montre d'abord le document de l'avis, et son bouton « Se mettre en quête » donne l'avis, comme l'officiel. Non : le clic donne l'avis tout de suite.", true);
            yield return Reglage.Texte(ServiceAvis.CleDroitPrendre, "Monstres",
                "Avis de recherche : droit qu'il faut pour prendre un avis par « .avis prendre <n°> » quand il a une affiche (vide : tout le monde).",
                ServiceAvis.DroitPrendreDeDepart);
            yield return Reglage.Nombre(ServiceAvis.CleLignes, "Monstres",
                "Avis de recherche : avis montrés par page de « .avis liste ».", 15, 1, 100);
        }
    }

    /// <summary>Le module, au démarrage : après les groupes de monstres et les quêtes.</summary>
    internal sealed class ModuleAvis : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("AvisRecherche",
                "les avis de recherche : recherchés posés dans leur zone, prise par .avis, capture et prime",
                ServiceAvis.Demarrer) { Apres = new[] { "MobSpawn", "Quests" } };
        }
    }

    /// <summary><c>.avis</c> : ses avis en cours, la liste des avis à prendre, prendre un avis.</summary>
    internal sealed class CommandesAvis : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".avis", ".avis", [".wanted", ".aviso"], CommandHandler.CategorieJoueurs, ".avis [liste [page] | prendre <n°>]",
                    "Avis de recherche : vos avis en cours et où sont les recherchés ; « liste » : les avis que vous pouvez prendre ; « prendre <n°> » : prendre un avis.",
                    false, ""),
                null, ServiceAvis.TraiterCommandeAsync);
        }
    }
}
