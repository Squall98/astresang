using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Le module des missions de guilde (étape D1b-280) : lit les données, ouvre les tables, et vérifie chaque minute si
    /// le mardi est passé (remise à zéro de la semaine). Aucune ligne dans le socle.
    /// </summary>
    internal sealed class ModuleMissionsGuilde : IFournitModules
    {
        private static int _demarre;
        private static Timer? _minute;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Missions de guilde",
                "réserve de la semaine, relance, remise à zéro du mardi (D1b-280) ; objectifs en combat, jalons, XP de guilde, onglet Missions (D1b-281) ; " +
                "objets, quêtes, songes, anomalies et événements, guildatons et récompenses de la semaine au coffre (D1b-282)", Demarrer) { Apres = new[] { "Guilde" } };
        }

        internal static void Demarrer()
        {
            if (Interlocked.Exchange(ref _demarre, 1) != 0) return;
            ObjectifsMissionsGuilde.Abonner();
            FenetreMissionsGuilde.Abonner();
            var regles = ReglagesMissionsGuilde.Actuelles();
            var d = DonneesMissionsGuilde.Actuelles();
            try { using var c = MagasinMissionsGuilde.Ouvrir(); }
            catch (Exception e) { Console.WriteLine($"[Missions] Tables non ouvertes : {e.Message}"); }
            var maintenant = ServiceMissionsGuilde.Maintenant;
            ServiceMissionsGuilde.SemaineVue(SemaineMissions.Cle(maintenant, regles.MardiHeure));
            _minute = new Timer(_ =>
            {
                try { ServiceMissionsGuilde.VerifierLaSemaine(); }
                catch (Exception e) { Console.WriteLine($"[Missions] Remise du mardi : {e.Message}"); }
            }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            Console.WriteLine($"[Missions] Prêtes : {d.Missions.Count} missions, réserve de {regles.TailleReserve}, semaine du " +
                              $"{SemaineMissions.Cle(maintenant, regles.MardiHeure)}, prochaine remise le " +
                              $"{SemaineMissions.ProchaineRemise(maintenant, regles.MardiHeure):yyyy-MM-dd HH:mm}" +
                              (regles.Actif ? "." : " (coupées)."));
        }
    }

    /// <summary>
    /// <c>.missions</c> (joueurs) : la réserve de la semaine de sa guilde, la relance, le palier, les rangs et catégories.
    /// <c>.missionsessai</c> (staff) : avancer l'horloge des missions pour essayer la remise à zéro du mardi.
    /// </summary>
    /// <remarks>
    /// La fenêtre du jeu (onglet Missions) passe par les messages <c>GuildMission*</c> / <c>GuildWeekly*</c> relevés par
    /// D1b-271 ; ces commandes font la même chose et servent au bot testeur.
    /// </remarks>
    internal sealed class CommandesMissionsGuilde : IDeclareCommandes
    {
        public const string DroitEssai = "evenements.gerer";   // serveur.regler demande une nouvelle authentification

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".missions", ".missions", [".guildmissions"], CommandHandler.CategorieJoueurs,
                    ".missions [relancer <place> | palier <1-5> | rangs 1,2,3 | categories 1,2,5 | inscrire <place> | recompenses]",
                    "Missions de guilde : la réserve de la semaine (sans mot) ; relancer une mission, choisir le palier de la semaine suivante, les rangs et catégories cochés (selon les droits du rang) ; s'inscrire à une mission ; réclamer ses guildatons des semaines passées.",
                    false, ""),
                null, JoueurAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".missionsessai", ".missionsessai", [".guildmissionstest"], CommandHandler.CategorieEssais,
                    ".missionsessai [avancer <jours> | remettre | points <n> | mission <place> <n°> | anomalie zone <niveau> | anomalie etat <n> | anomalie gardien | anomalie fin | songe <intensité> [palier] [final] [épreuve] | evenement <n°> ouvrir|fermer]",
                    "Staff : avancer l'horloge des missions de guilde de quelques jours pour essayer la remise à zéro du mardi ; remettre = heure réelle ; points = ajouter des points d'activité à la jauge de sa guilde (jalons compris) ; mission = poser une mission à une place de la réserve ; anomalie = sa sous-zone sous anomalie (niveau du territoire), un état (élixir 3385…), un gardien d'anomalie battu, ou tout retirer (essais, en attendant D1b-274) ; songe = un combat de songe gagné (intensité, palier, fin, épreuve) pour la guilde ; evenement = ouvrir ou fermer un événement (n° du critère Sc, en attendant D1b-272) ; sans mot : l'heure des missions.",
                    false, ""),
                DroitEssai, EssaiAsync);
        }

        private static async Task JoueurAsync(ContexteCommande c)
        {
            long perso = c.Personnage;
            if (perso == 0) { await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "en_jeu_seulement")); return; }
            var mots = (c.Arguments ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            string verbe = mots.Length > 0 ? mots[0].ToLowerInvariant() : "";
            string reste = mots.Length > 1 ? mots[1] : "";
            ServiceMissionsGuilde.Resultat r;
            switch (verbe)
            {
                case "":
                    var g = Astresang.Server.Managers.GuildStore.MemberOf(perso);
                    if (!ReglagesMissionsGuilde.Actuelles().Actif) { await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "coupe")); return; }
                    if (g == null) { await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "sans_guilde")); return; }
                    var etat = ServiceMissionsGuilde.SemaineDe(g.GuildId);
                    Console.WriteLine($"[Missions] Le personnage {perso} ouvre la réserve de la guilde {g.GuildId} ({etat.Reserve.Count} missions).");
                    foreach (string l in Decrire(etat, c.Langue)) await c.Repondre(l);
                    int jetons = RecompensesMissionsGuilde.JetonsDeLaSemaine(g.GuildId, etat.Semaine, perso);
                    int aRemettre = RecompensesMissionsGuilde.ARemettre(perso);
                    await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "guildatons", jetons, ServiceMissionsGuilde.Regles().PlafondGuildatons, aRemettre));
                    return;
                case "relancer":
                case "reroll":
                    int.TryParse(reste.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int place);
                    r = ServiceMissionsGuilde.Relancer(perso, place);
                    if (r.Refus == null)
                    {
                        var p = r.Etat!.Reserve.First(x => x.Place == place);
                        await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "relancee", place, p.Mission.Nom));
                    }
                    break;
                case "recompenses":
                case "récompenses":
                case "rewards":
                    int n = await RecompensesMissionsGuilde.ReclamerAsync(perso);
                    await c.Repondre(TextesMissionsGuilde.Get(c.Langue, n > 0 ? "recompenses_remises" : "recompenses_aucune", n));
                    return;
                case "inscrire":
                case "desinscrire":
                case "désinscrire":
                    r = ServiceMissionsGuilde.Inscrire(perso, reste, verbe == "inscrire");
                    if (r.Refus == null)
                    {
                        await c.Repondre(TextesMissionsGuilde.Get(c.Langue, verbe == "inscrire" ? "inscrit" : "desinscrit", r.Detail ?? ""));
                        if (Astresang.Server.Managers.GuildStore.MemberOf(perso) is { } mg) _ = FenetreMissionsGuilde.RafraichirAsync(mg.GuildId);
                    }
                    break;
                case "palier":
                    int.TryParse(reste.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int palier);
                    r = ServiceMissionsGuilde.ChoisirPalier(perso, palier);
                    if (r.Refus == null) await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "palier_choisi", palier));
                    break;
                case "rangs":
                case "categories":
                case "catégories":
                    var actuel = ActuelDe(perso);
                    var liste = ReglesMissionsGuilde.Liste(reste);
                    r = verbe == "rangs"
                        ? ServiceMissionsGuilde.ChoisirRangsEtCategories(perso, liste, actuel?.Categories ?? Array.Empty<int>())
                        : ServiceMissionsGuilde.ChoisirRangsEtCategories(perso, actuel?.Rangs ?? Array.Empty<int>(), liste);
                    if (r.Refus == null)
                        await c.Repondre(TextesMissionsGuilde.Get(c.Langue, r.Detail == "retiree" ? "choix_retire" : "choix_suivant"));
                    break;
                default:
                    await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "aide"));
                    return;
            }
            if (r.Refus != null) await c.Repondre(Refus(r, c.Langue));
        }

        private static ServiceMissionsGuilde.Etat? ActuelDe(long perso)
        {
            var g = Astresang.Server.Managers.GuildStore.MemberOf(perso);
            return g == null ? null : ServiceMissionsGuilde.SemaineDe(g.GuildId);
        }

        internal static string Refus(ServiceMissionsGuilde.Resultat r, string? langue)
        {
            var regles = ReglagesMissionsGuilde.Actuelles();
            return r.Refus switch
            {
                "rangs_invalides" => TextesMissionsGuilde.Get(langue, "rangs_invalides", regles.RangsMin),
                "categories_invalides" => TextesMissionsGuilde.Get(langue, "categories_invalides", regles.CategoriesMin,
                    ReglesMissionsGuilde.Texte(regles.CategoriesTirables())),
                "place_invalide" => TextesMissionsGuilde.Get(langue, "place_invalide", r.Etat?.Reserve.Count ?? 0),
                "kamas_insuffisants" => TextesMissionsGuilde.Get(langue, "kamas_insuffisants", r.Etat?.CoutRelance ?? 0),
                _ => TextesMissionsGuilde.Get(langue, r.Refus!),
            };
        }

        /// <summary>Les lignes que <c>.missions</c> affiche.</summary>
        internal static IEnumerable<string> Decrire(ServiceMissionsGuilde.Etat e, string? langue)
        {
            var d = DonneesMissionsGuilde.Actuelles();
            yield return TextesMissionsGuilde.Get(langue, "entete", e.Semaine, e.Palier, e.Points, e.JaugePleine, e.CoutRelance,
                e.ProchaineRemise.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            yield return TextesMissionsGuilde.Get(langue, "choix", ReglesMissionsGuilde.Texte(e.Rangs), ReglesMissionsGuilde.Texte(e.Categories),
                e.PalierSuivant is int s ? TextesMissionsGuilde.Get(langue, "palier_suivant", s) : "");
            foreach (var (place, m, faite) in e.Reserve)
                yield return TextesMissionsGuilde.Get(langue, "ligne", place, m.Nom, m.Rang,
                    d.Supercategories.TryGetValue(m.Supercategorie, out var n) ? n : m.Supercategorie.ToString(CultureInfo.InvariantCulture),
                    m.Points, m.Jetons, faite ? TextesMissionsGuilde.Get(langue, "faite") : "");
            foreach (var (m, faite) in e.Speciales)
                yield return TextesMissionsGuilde.Get(langue, "ligne_evenement", m.Id, m.Nom, m.Rang, m.Points, m.Jetons,
                    faite ? TextesMissionsGuilde.Get(langue, "faite") : "");
        }

        private static async Task EssaiAsync(ContexteCommande c)
        {
            var mots = (c.Arguments ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (mots.Length >= 2 && (mots[0].Equals("points", StringComparison.OrdinalIgnoreCase) || mots[0].Equals("mission", StringComparison.OrdinalIgnoreCase)
                                     || mots[0].Equals("songe", StringComparison.OrdinalIgnoreCase)))
            {
                await EssaiGuildeAsync(c, mots);
                return;
            }
            if (mots.Length >= 2 && (mots[0].Equals("anomalie", StringComparison.OrdinalIgnoreCase) || mots[0].Equals("evenement", StringComparison.OrdinalIgnoreCase)
                                     || mots[0].Equals("événement", StringComparison.OrdinalIgnoreCase)))
            {
                await EssaiAccrochesAsync(c, mots);
                return;
            }
            if (mots.Length >= 1 && mots[0].Equals("remettre", StringComparison.OrdinalIgnoreCase))
            {
                // Revenir à l'heure réelle n'est pas une remise : la semaine (déjà ouverte) se reprend telle quelle.
                ServiceMissionsGuilde.Decalage = TimeSpan.Zero;
                ServiceMissionsGuilde.SemaineVue(SemaineMissions.Cle(ServiceMissionsGuilde.Maintenant, ReglagesMissionsGuilde.Actuelles().MardiHeure));
            }
            else if (mots.Length >= 2 && mots[0].Equals("avancer", StringComparison.OrdinalIgnoreCase)
                     && double.TryParse(mots[1].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double jours))
                ServiceMissionsGuilde.Decalage += TimeSpan.FromDays(Math.Clamp(jours, -60, 60));
            int rouvertes = ServiceMissionsGuilde.VerifierLaSemaine();
            var regles = ReglagesMissionsGuilde.Actuelles();
            var t = ServiceMissionsGuilde.Maintenant;
            string ligne = $"Heure des missions : {t:yyyy-MM-dd HH:mm} (décalage {ServiceMissionsGuilde.Decalage.TotalDays:0.##} j), semaine du " +
                           $"{SemaineMissions.Cle(t, regles.MardiHeure)}, prochaine remise le {SemaineMissions.ProchaineRemise(t, regles.MardiHeure):yyyy-MM-dd HH:mm}" +
                           (rouvertes > 0 ? $" ; remise faite pour {rouvertes} guilde(s)." : ".");
            Console.WriteLine($"[Missions] Essai : {ligne}");
            await c.Repondre(ligne);
        }

        /// <summary>
        /// Les accroches des systèmes pas encore intégrés (D1b-282) : <c>anomalie zone &lt;niveau&gt;</c> (sa sous-zone sous anomalie),
        /// <c>anomalie etat &lt;n&gt;</c> (un état : élixir uchronique 3383 à 3385), <c>anomalie gardien</c> (un gardien battu),
        /// <c>anomalie fin</c> (tout retirer), <c>evenement &lt;n°&gt; ouvrir|fermer</c>.
        /// </summary>
        private static async Task EssaiAccrochesAsync(ContexteCommande c, string[] mots)
        {
            static int N(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
            string ligne;
            if (mots[0].StartsWith("anomalie", StringComparison.OrdinalIgnoreCase))
            {
                long carte = Astresang.Server.Network.SessionRegistry.FindByCharacter(c.Personnage)?.State.MapId ?? 0;
                int sz = AccrochesMissionsGuilde.SousZoneDe(carte);
                switch (mots[1].ToLowerInvariant())
                {
                    case "zone":
                        int niveau = mots.Length >= 3 ? N(mots[2]) : 200;
                        AccrochesMissionsGuilde.PoserAnomalieDEssai(sz, niveau);
                        ligne = $"Sous-zone {sz} (carte {carte}) sous anomalie d'essai, territoire de niveau {niveau}.";
                        break;
                    case "etat":
                    case "état":
                        int etat = mots.Length >= 3 ? N(mots[2]) : 3385;
                        AccrochesMissionsGuilde.PoserEtatDEssai(c.Personnage, etat);
                        ligne = $"État d'essai {etat} posé sur le personnage {c.Personnage}.";
                        break;
                    case "gardien":
                        var a = AccrochesMissionsGuilde.GardienDAnomalieBattu(c.Personnage, carte, mots.Length >= 3 ? N(mots[2]) : 0);
                        ligne = $"Gardien d'anomalie battu (essai) : {a.Count} objectif(s) avancé(s).";
                        break;
                    default:
                        AccrochesMissionsGuilde.OublierLesEssais();
                        ligne = "Anomalies et états d'essai retirés.";
                        break;
                }
            }
            else
            {
                int ev = N(mots[1]);
                bool ouvrir = !(mots.Length >= 3 && mots[2].StartsWith("ferm", StringComparison.OrdinalIgnoreCase));
                if (ouvrir) AccrochesMissionsGuilde.OuvrirEvenement(ev); else AccrochesMissionsGuilde.FermerEvenement(ev);
                ligne = $"Événement {ev} {(ouvrir ? "ouvert" : "fermé")} ; ouverts : {string.Join(", ", AccrochesMissionsGuilde.EvenementsOuverts())}.";
            }
            Console.WriteLine($"[Missions] Essai : {ligne}");
            await c.Repondre(ligne);
        }

        /// <summary><c>songe &lt;intensité&gt; [palier] [final] [épreuve]</c> → le fait d'un combat de songe gagné (essai).</summary>
        internal static FaitMission EssaiSonge(string[] mots)
        {
            static int N(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
            int intensite = mots.Length >= 2 ? Math.Clamp(N(mots[1]), 1, 6) : 1;
            int palier = mots.Length >= 3 ? Math.Max(0, N(mots[2])) : 1;
            bool final = mots.Length >= 4 && (mots[3] == "1" || mots[3].StartsWith("fin", StringComparison.OrdinalIgnoreCase));
            int epreuve = mots.Length >= 5 ? Math.Max(0, N(mots[4])) : 0;
            return new FaitMission { Genre = GenreFait.Songe, SongeIntensite = intensite, SongePalier = palier, SongeFinal = final, SongeEpreuve = epreuve };
        }

        /// <summary>
        /// <c>.missionsessai points &lt;n&gt;</c> : des points d'activité pour sa guilde (les jalons passés paient leur XP) ;
        /// <c>.missionsessai mission &lt;place&gt; &lt;n°&gt;</c> : pose cette mission à cette place (essai d'un objectif précis).
        /// </summary>
        private static async Task EssaiGuildeAsync(ContexteCommande c, string[] mots)
        {
            var g = Astresang.Server.Managers.GuildStore.MemberOf(c.Personnage);
            if (g == null) { await c.Repondre(TextesMissionsGuilde.Get(c.Langue, "sans_guilde")); return; }
            static int N(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
            string ligne;
            if (mots[0].Equals("songe", StringComparison.OrdinalIgnoreCase))
            {
                // Un combat de songe gagné, comme FaitDeSonge le tire d'une vraie salle : intensité, palier fini, fin du rêve, épreuve.
                var fait = EssaiSonge(mots);
                var a = ObjectifsMissionsGuilde.Compter(g.GuildId, c.Personnage, fait, "songe d'essai");
                ligne = $"Songe d'essai (intensité {fait.SongeIntensite}, palier {fait.SongePalier}{(fait.SongeFinal ? ", fin du rêve" : "")}" +
                        $"{(fait.SongeEpreuve > 0 ? $", épreuve {fait.SongeEpreuve}" : "")}) : {a.Count} objectif(s) avancé(s).";
            }
            else if (mots[0].Equals("points", StringComparison.OrdinalIgnoreCase))
            {
                var jalons = ObjectifsMissionsGuilde.GagnerPoints(g.GuildId, Math.Clamp(N(mots[1]), 0, 1_000_000), c.Personnage);
                var e = ServiceMissionsGuilde.SemaineDe(g.GuildId);
                ligne = $"Jauge de la guilde : {e.Points} / {e.JaugePleine} (palier {e.Palier}) ; {jalons.Count} jalon(s) atteint(s).";
            }
            else
            {
                int place = mots.Length >= 3 ? N(mots[1]) : 0, mission = mots.Length >= 3 ? N(mots[2]) : 0;
                var d = ServiceMissionsGuilde.Donnees();
                var e = ServiceMissionsGuilde.SemaineDe(g.GuildId);
                if (!d.Missions.ContainsKey(mission) || e.Reserve.All(p => p.Place != place))
                {
                    await c.Repondre($"Usage : .missionsessai mission <place 1-{e.Reserve.Count}> <n° de mission>");
                    return;
                }
                lock (MagasinMissionsGuilde.Verrou)
                {
                    using var cx = MagasinMissionsGuilde.Ouvrir();
                    MagasinMissionsGuilde.Poser(cx, g.GuildId, e.Semaine, place, mission);
                }
                ligne = $"Place {place} : mission {mission} « {d.Missions[mission].Nom} ».";
                _ = FenetreMissionsGuilde.RafraichirAsync(g.GuildId);
            }
            Console.WriteLine($"[Missions] Essai (guilde {g.GuildId}) : {ligne}");
            await c.Repondre(ligne);
        }
    }
}
