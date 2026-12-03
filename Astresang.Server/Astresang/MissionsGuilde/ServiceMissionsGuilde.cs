using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Guilde;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les missions de guilde (étape D1b-280) : la réserve de la semaine, le choix des rangs, catégories et palier, la
    /// relance payante et la remise à zéro du mardi. Le suivi des objectifs, les jalons et l'XP viennent au lot M3, les
    /// récompenses et les succès au lot M4 : ils s'appuient sur <see cref="AjouterPoints"/> et <see cref="MarquerFaite"/>.
    /// </summary>
    public static class ServiceMissionsGuilde
    {
        /// <summary>Droit de rang « Gérer les missions » (client, <c>GuildRights</c> 39) : choisir et relancer.</summary>
        public const int DroitGererLesMissions = 39;
        /// <summary>Droit de rang « Gérer le palier d'activité » (client, <c>GuildRights</c> 40).</summary>
        public const int DroitGererLePalier = 40;

        /// <summary>L'heure du serveur ; les tests la remplacent.</summary>
        internal static Func<DateTime> Horloge { get; set; } = () => DateTime.Now;

        /// <summary>Décalage de l'horloge des missions pour les essais du staff (<c>.missionsessai avancer</c>).</summary>
        internal static TimeSpan Decalage { get; set; } = TimeSpan.Zero;

        public static DateTime Maintenant => Horloge() + Decalage;

        /// <summary>Pour les tests : lire d'autres données.</summary>
        internal static Func<DonneesMissionsGuilde> Donnees { get; set; } = DonneesMissionsGuilde.Actuelles;

        /// <summary>Pour les tests : d'autres règles.</summary>
        internal static Func<ReglesMissionsGuilde> Regles { get; set; } = ReglagesMissionsGuilde.Actuelles;

        /// <summary>Ce que voit une guilde : la semaine, la réserve, ses choix, la prochaine remise.</summary>
        public sealed record Etat(long Guilde, string Semaine, int Palier, long Points, long JaugePleine, int Relances,
                                  IReadOnlyList<(int Place, DonneesMissionsGuilde.Mission Mission, bool Faite)> Reserve,
                                  IReadOnlyList<int> Rangs, IReadOnlyList<int> Categories, int? PalierSuivant, bool Choisi,
                                  int CoutRelance, DateTime ProchaineRemise)
        {
            /// <summary>Les missions d'événement ouvertes cette semaine (D1b-282), en plus de la réserve.</summary>
            public IReadOnlyList<(DonneesMissionsGuilde.Mission Mission, bool Faite)> Speciales { get; init; }
                = Array.Empty<(DonneesMissionsGuilde.Mission, bool)>();
        }

        // ─── La semaine ──────────────────────────────────────────────────────────

        /// <summary>
        /// La semaine en cours de la guilde : si elle n'existe pas encore (première fois, ou mardi passé), elle s'ouvre —
        /// palier choisi pour elle, réserve tirée sans les missions relancées la semaine d'avant.
        /// </summary>
        public static Etat SemaineDe(long guilde) => SemaineDe(guilde, Maintenant);

        internal static Etat SemaineDe(long guilde, DateTime maintenant)
        {
            var etat = SemaineSansVersement(guilde, maintenant, out bool ouverte);
            if (ouverte)
            {
                // D1b-282 : la semaine d'avant est finie, ses récompenses partent (une fois).
                try { RecompensesMissionsGuilde.VerserSemaine(guilde, SemaineMissions.Precedente(etat.Semaine)); }
                catch (Exception e) { Console.WriteLine($"[Missions] Guilde {guilde} : récompenses de la semaine non versées ({e.Message})."); }
            }
            return etat;
        }

        private static Etat SemaineSansVersement(long guilde, DateTime maintenant, out bool ouverte)
        {
            ouverte = false;
            var regles = Regles();
            var d = Donnees();
            string cle = SemaineMissions.Cle(maintenant, regles.MardiHeure);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                var choix = MagasinMissionsGuilde.LireChoix(c, guilde) ?? ChoixDeDepart(guilde, regles);
                var semaine = MagasinMissionsGuilde.LireSemaine(c, guilde, cle);
                if (semaine == null)
                {
                    using var t = c.BeginTransaction();
                    int palier = d.PalierOuProche(choix.PalierSuivant ?? choix.Palier).Id;
                    choix = choix with { Palier = palier, PalierSuivant = null };
                    MagasinMissionsGuilde.EcrireChoix(c, choix, t);
                    var exclues = MagasinMissionsGuilde.Relancees(c, guilde, new[] { SemaineMissions.Precedente(cle) }, t);
                    var tirees = TirageMissions.Tirer(d, choix.Rangs, choix.Categories, regles.TailleReserve, exclues,
                                                      new Random(TirageMissions.Graine(guilde, cle)));
                    MagasinMissionsGuilde.EcrireSemaine(c, guilde, cle, palier, tirees, t);
                    t.Commit();
                    semaine = MagasinMissionsGuilde.LireSemaine(c, guilde, cle)!;
                    ouverte = true;
                    Console.WriteLine($"[Missions] Guilde {guilde} : semaine du {cle} ouverte, palier {palier}, {tirees.Count} missions tirées " +
                                      $"(rangs {ReglesMissionsGuilde.Texte(choix.Rangs)}, catégories {ReglesMissionsGuilde.Texte(choix.Categories)}) : " +
                                      $"{string.Join(", ", tirees)}.");
                }
                return Construire(c, d, regles, choix, semaine, maintenant);
            }
        }

        private static MagasinMissionsGuilde.Choix ChoixDeDepart(long guilde, ReglesMissionsGuilde regles)
            // Avant tout choix : tous les rangs et toutes les catégories tirables, pour qu'une guilde ait des missions
            // sans passer par l'écran (choix fait seul, D1b-280 ; l'officiel attend le premier choix des préférences).
            => new(guilde, new[] { 1, 2, 3, 4, 5 }, regles.CategoriesTirables(), regles.PalierDepart, null, false);

        private static Etat Construire(Microsoft.Data.Sqlite.SqliteConnection c, DonneesMissionsGuilde d, ReglesMissionsGuilde regles,
                                       MagasinMissionsGuilde.Choix choix, MagasinMissionsGuilde.Semaine s, DateTime maintenant)
        {
            var speciales = new List<(DonneesMissionsGuilde.Mission, bool)>();
            if (regles.MissionsEvenements && AccrochesMissionsGuilde.EvenementsOuverts().Count > 0)
            {
                var faites = MagasinMissionsGuilde.SpecialesFaites(c, s.Guilde, s.Cle);
                speciales = Speciales(d, choix.Rangs).Select(m => (m, faites.Contains(m.Id))).ToList();
            }
            var reserve = s.Reserve.Where(p => d.Missions.ContainsKey(p.Mission))
                           .Select(p => (p.Numero, d.Missions[p.Mission], p.Faite)).ToList();
            int cout = regles.RelancePayante ? d.PalierOuProche(s.Palier).Relance : 0;
            return new Etat(s.Guilde, s.Cle, s.Palier, s.Points, d.JaugePleine(s.Palier), s.Relances, reserve, choix.Rangs,
                            choix.Categories, choix.PalierSuivant, choix.Choisi, cout,
                            SemaineMissions.ProchaineRemise(maintenant, regles.MardiHeure)) { Speciales = speciales };
        }

        /// <summary>
        /// Les missions d'événement ouvertes (D1b-282) : supercatégorie 6, dont l'événement (<c>Sc=…</c>) est ouvert, aux rangs
        /// cochés par la guilde (tous si aucune ne leur va).
        /// </summary>
        public static IReadOnlyList<DonneesMissionsGuilde.Mission> Speciales(DonneesMissionsGuilde d, IReadOnlyList<int> rangs)
        {
            var ouvertes = d.Missions.Values
                .Where(m => FaitsMissionsGuilde.MissionDEvenementOuverte(d, m, AccrochesMissionsGuilde.EvenementOuvert))
                .OrderBy(m => m.Rang).ThenBy(m => m.Id).ToList();
            var auxRangs = ouvertes.Where(m => rangs.Contains(m.Rang)).ToList();
            return auxRangs.Count > 0 ? auxRangs : ouvertes;
        }

        // ─── Les choix de la guilde ──────────────────────────────────────────────

        /// <summary>Résultat d'un geste : la clé du refus (null si fait) et l'état après.</summary>
        public sealed record Resultat(string? Refus, Etat? Etat, string? Detail = null);

        /// <summary>
        /// Les rangs et catégories cochés (droit « Gérer les missions »). Le tout premier choix retire la réserve de la
        /// semaine tout de suite (officiel : 12 missions « au premier choix des préférences »), tant qu'aucune n'est faite
        /// ni relancée ; ensuite, le choix vaut pour la semaine suivante.
        /// </summary>
        public static Resultat ChoisirRangsEtCategories(long personnage, IReadOnlyList<int> rangs, IReadOnlyList<int> categories)
        {
            var g = GuildeAvecDroit(personnage, DroitGererLesMissions, out string? refus);
            if (g == 0) return new Resultat(refus, null);
            var regles = Regles();
            var d = Donnees();
            var r = rangs.Distinct().OrderBy(x => x).ToList();
            var cats = categories.Distinct().OrderBy(x => x).ToList();
            string? faux = TirageMissions.Verifier(regles, r, cats, d);
            if (faux != null) return new Resultat(faux, null);

            var maintenant = Maintenant;
            var avant = SemaineDe(g, maintenant);   // la semaine existe (et la ligne de choix aussi)
            bool retirer;
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var t = c.BeginTransaction();
                var choix = MagasinMissionsGuilde.LireChoix(c, g, t)!;
                retirer = !choix.Choisi && avant.Relances == 0 && avant.Reserve.All(p => !p.Faite);
                MagasinMissionsGuilde.EcrireChoix(c, choix with { Rangs = r, Categories = cats, Choisi = true }, t);
                if (retirer)
                {
                    var exclues = MagasinMissionsGuilde.Relancees(c, g, new[] { SemaineMissions.Precedente(avant.Semaine) }, t);
                    var tirees = TirageMissions.Tirer(d, r, cats, regles.TailleReserve, exclues,
                                                      new Random(TirageMissions.Graine(g, avant.Semaine, 1)));
                    MagasinMissionsGuilde.EcrireSemaine(c, g, avant.Semaine, avant.Palier, tirees, t);
                    Console.WriteLine($"[Missions] Guilde {g} : premier choix (rangs {ReglesMissionsGuilde.Texte(r)}, catégories " +
                                      $"{ReglesMissionsGuilde.Texte(cats)}), réserve retirée : {string.Join(", ", tirees)}.");
                }
                else
                {
                    Console.WriteLine($"[Missions] Guilde {g} : rangs {ReglesMissionsGuilde.Texte(r)}, catégories {ReglesMissionsGuilde.Texte(cats)} " +
                                      "pour la semaine suivante.");
                }
                t.Commit();
            }
            return new Resultat(null, SemaineDe(g, maintenant), retirer ? "retiree" : "semaine_suivante");
        }

        /// <summary>Le palier de la semaine suivante (droit « Gérer le palier d'activité ») ; officiel : jamais la semaine en cours.</summary>
        public static Resultat ChoisirPalier(long personnage, int palier)
        {
            var g = GuildeAvecDroit(personnage, DroitGererLePalier, out string? refus);
            if (g == 0) return new Resultat(refus, null);
            var d = Donnees();
            if (!d.Paliers.ContainsKey(palier)) return new Resultat("palier_invalide", null);
            var maintenant = Maintenant;
            SemaineDe(g, maintenant);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                var choix = MagasinMissionsGuilde.LireChoix(c, g)!;
                MagasinMissionsGuilde.EcrireChoix(c, choix with { PalierSuivant = palier });
            }
            Console.WriteLine($"[Missions] Guilde {g} : palier {palier} choisi pour la semaine suivante.");
            return new Resultat(null, SemaineDe(g, maintenant));
        }

        // ─── La relance ──────────────────────────────────────────────────────────

        /// <summary>
        /// Relance la mission d'une place (droit « Gérer les missions ») : même rang, même catégorie, payée en kamas de
        /// guilde selon le palier de la semaine. Une mission faite se relance aussi (officiel).
        /// </summary>
        public static Resultat Relancer(long personnage, int place)
        {
            var g = GuildeAvecDroit(personnage, DroitGererLesMissions, out string? refus);
            if (g == 0) return new Resultat(refus, null);
            return RelancerPour(g, place, Maintenant);
        }

        internal static Resultat RelancerPour(long guilde, int place, DateTime maintenant)
        {
            var d = Donnees();
            var etat = SemaineDe(guilde, maintenant);
            var p = etat.Reserve.FirstOrDefault(x => x.Place == place);
            if (p.Mission == null) return new Resultat("place_invalide", etat);

            int? nouvelle;
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                var exclues = MagasinMissionsGuilde.Relancees(c, guilde, new[] { etat.Semaine, SemaineMissions.Precedente(etat.Semaine) });
                nouvelle = TirageMissions.Relancer(d, p.Mission.Id, etat.Reserve.Select(x => x.Mission.Id).ToList(), exclues,
                                                  new Random(TirageMissions.Graine(guilde, etat.Semaine, 1000 + etat.Relances)));
                if (nouvelle == null) return new Resultat("plus_de_mission", etat);
                if (etat.CoutRelance > 0 && !GuildStore.SpendGuildKamas(guilde, etat.CoutRelance))
                    return new Resultat("kamas_insuffisants", etat);
                using var t = c.BeginTransaction();
                MagasinMissionsGuilde.Remplacer(c, guilde, etat.Semaine, place, p.Mission.Id, nouvelle.Value, t);
                t.Commit();
            }
            Console.WriteLine($"[Missions] Guilde {guilde} : place {place} relancée ({p.Mission.Id} {p.Mission.Nom} → {nouvelle} " +
                              $"{d.Missions[nouvelle.Value].Nom}), {etat.CoutRelance} kamas de guilde.");
            return new Resultat(null, SemaineDe(guilde, maintenant));
        }

        // ─── L'inscription (étape D1b-282) ────────────────────────────────────────

        /// <summary>
        /// Un membre s'inscrit à une mission de la réserve ou d'événement (ou s'en retire) : il est montré sur la carte et reçoit
        /// les guildatons de la mission quand elle est faite, même sans l'avoir fait avancer. <paramref name="id"/> : le n° de la
        /// mission (l'id de la carte) ou sa place.
        /// </summary>
        public static Resultat Inscrire(long personnage, string id, bool oui)
        {
            if (!Regles().Actif) return new Resultat("coupe", null);
            var membre = GuildStore.MemberOf(personnage);
            if (membre == null) return new Resultat("sans_guilde", null);
            var e = SemaineDe(membre.GuildId);
            int.TryParse((id ?? "").Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n);
            var m = e.Reserve.Select(p => p.Mission).Concat(e.Speciales.Select(x => x.Mission)).FirstOrDefault(x => x.Id == n)
                    ?? e.Reserve.FirstOrDefault(p => p.Place == n).Mission;
            if (m == null) return new Resultat("place_invalide", e);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                MagasinMissionsGuilde.Inscrire(c, membre.GuildId, e.Semaine, m.Id, personnage, oui);
            }
            Console.WriteLine($"[Missions] Guilde {membre.GuildId} : le personnage {personnage} {(oui ? "s'inscrit à" : "se retire de")} la mission {m.Id} « {m.Nom} ».");
            return new Resultat(null, e, m.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // ─── Pour les lots suivants (M3, M4) ─────────────────────────────────────

        /// <summary>Ajoute des points d'activité à la jauge de la semaine (plafonnée à la jauge pleine du palier).</summary>
        public static long AjouterPoints(long guilde, long points)
        {
            var etat = SemaineDe(guilde);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var t = c.BeginTransaction();
                long apres = MagasinMissionsGuilde.AjouterPoints(c, guilde, etat.Semaine, points, etat.JaugePleine, t);
                t.Commit();
                return apres;
            }
        }

        /// <summary>Note une mission de la réserve comme faite cette semaine.</summary>
        public static void MarquerFaite(long guilde, int mission)
        {
            var etat = SemaineDe(guilde);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var t = c.BeginTransaction();
                MagasinMissionsGuilde.MarquerFaite(c, guilde, etat.Semaine, mission, t);
                t.Commit();
            }
            Succes.ServiceSucces.Signaler(Astresang.World.Achievements.AchievementCounters.GuildMissions);   // D1b-297 : succès NC
        }

        // ─── La remise à zéro du mardi ───────────────────────────────────────────

        private static string? _derniereSemaine;

        /// <summary>
        /// Appelée chaque minute (et par <c>.missionsessai</c>) : quand la semaine change, ouvre la nouvelle semaine de
        /// chaque guilde qui a des missions. Rend le nombre de guildes rouvertes (0 si rien n'a changé).
        /// </summary>
        public static int VerifierLaSemaine()
        {
            var regles = Regles();
            if (!regles.Actif) return 0;
            var maintenant = Maintenant;
            string cle = SemaineMissions.Cle(maintenant, regles.MardiHeure);
            string? avant = _derniereSemaine;
            _derniereSemaine = cle;
            if (avant == null || avant == cle) return 0;
            List<long> guildes;
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                guildes = MagasinMissionsGuilde.GuildesSuivies(c);
            }
            Console.WriteLine($"[Missions] Remise à zéro du mardi : semaine du {cle} (avant : {avant}), {guildes.Count} guilde(s).");
            foreach (long g in guildes)
            {
                try { SemaineDe(g, maintenant); }
                catch (Exception e) { Console.WriteLine($"[Missions] Guilde {g} : semaine non ouverte ({e.Message})."); }
            }
            return guildes.Count;
        }

        /// <summary>Pour les tests et le démarrage : oublier la dernière semaine vue (ou la fixer).</summary>
        internal static void SemaineVue(string? cle) => _derniereSemaine = cle;

        // ─── Droits ──────────────────────────────────────────────────────────────

        /// <summary>La guilde de ce personnage s'il a ce droit de rang (le meneur les a tous), sinon 0 et la clé du refus.</summary>
        internal static long GuildeAvecDroit(long personnage, int droit, out string? refus)
        {
            refus = null;
            if (!Regles().Actif) { refus = "coupe"; return 0; }
            var membre = GuildStore.MemberOf(personnage);
            if (membre == null) { refus = "sans_guilde"; return 0; }
            var place = new PlaceDansLaGuilde(personnage, membre.Rank, GuildStore.Ranks(membre.GuildId));
            if (!place.A(droit)) { refus = "sans_droit"; return 0; }
            return membre.GuildId;
        }
    }
}
