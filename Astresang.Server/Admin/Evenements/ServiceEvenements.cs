using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.Actualites;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>Ce qu'on rend après un geste sur un événement ou une annonce.</summary>
    public sealed record ResultatEvenement(bool Ok, string Message = "", EvenementServeur? Evenement = null, AnnonceProgrammee? Annonce = null);

    /// <summary>
    /// Le seul outil d'événements (étape DP-33, S2.19, S2.20, cahier 5.10) et son planificateur d'annonces.
    /// <list type="bullet">
    /// <item><b>Lancer maintenant, programmer, arrêter</b> un événement d'un modèle inscrit (<see cref="ModelesEvenements"/>) ;
    /// la liste des événements en cours, programmés et finis.</item>
    /// <item><b>Annoncé</b> (coché par défaut) : en jeu et sur Discord ; s'il est programmé, l'annonce donne la date et un compte
    /// à rebours (en jeu aux paliers du réglage <c>evenements.rebours_minutes</c> ; sur Discord, une heure que Discord fait
    /// défiler seule, <c>&lt;t:…:R&gt;</c>). Décoché = <b>surprise</b> : aucune annonce, rien sur le site.</item>
    /// <item><b>Annonces programmées</b> libres (texte, date, en jeu et/ou Discord), annulables tant qu'elles ne sont pas parties.</item>
    /// </list>
    /// Le planificateur (<see cref="TicAsync"/>, toutes les quelques secondes) commence et finit les événements à l'heure et fait
    /// partir les annonces dues ; tout est gardé dans <c>auth.db</c>, il reprend après un redémarrage. Discord ne part que si le
    /// serveur en a le droit ici (<see cref="EnvoiDiscord.Permis"/>) : sinon le texte prêt est gardé avec l'annonce.
    /// </summary>
    public static class ServiceEvenements
    {
        public const string Planificateur = "planificateur";

        private static Func<DateTime> _maintenant = () => DateTime.UtcNow;
        private static Func<Func<string, string>, Task<int>> _annoncer = AnnonceJoueurs.ATousAsync;
        private static Func<string, string, Task<bool>> _envoyer = EnvoiDiscord.EnvoyerAsync;
        private static Func<bool> _permis = EnvoiDiscord.Permis;
        private static int _tic;
        private static Timer? _minuterie;

        public static MagasinEvenements? Magasin { get; private set; }

        /// <summary>Ce qui serait parti sur Discord si le serveur en avait le droit ici : la preuve sans rien envoyer.</summary>
        public static List<string> NonEnvoyees { get; } = new();

        public static void Brancher(MagasinEvenements? magasin) => Magasin = magasin;

        /// <summary>Pour les tests : un magasin, une heure, de faux joueurs, un faux Discord.</summary>
        internal static void PourLesTests(MagasinEvenements? magasin, Func<DateTime>? maintenant = null,
                                          Func<Func<string, string>, Task<int>>? annoncer = null,
                                          Func<string, string, Task<bool>>? envoyer = null, Func<bool>? permis = null)
        {
            Magasin = magasin;
            _maintenant = maintenant ?? (() => DateTime.UtcNow);
            _annoncer = annoncer ?? AnnonceJoueurs.ATousAsync;
            _envoyer = envoyer ?? EnvoiDiscord.EnvoyerAsync;
            _permis = permis ?? EnvoiDiscord.Permis;
            lock (NonEnvoyees) NonEnvoyees.Clear();
        }

        /// <summary>Fait tourner le planificateur (le serveur) : toutes les <c>evenements.tic_secondes</c> secondes.</summary>
        public static void Demarrer()
        {
            int secondes = (int)Reglage(ReglagesEvenements.TicSecondes, 5);
            _minuterie ??= new Timer(_ =>
            {
                try { TicAsync().GetAwaiter().GetResult(); }
                catch (Exception ex) { Console.WriteLine($"[Événements] Planificateur : {ex.Message}"); }
            }, null, TimeSpan.FromSeconds(secondes), TimeSpan.FromSeconds(secondes));
        }

        private static long Reglage(string cle, long repli)
        {
            try { return ReglagesServeur.Entier(cle); }
            catch (Exception) { return repli; }
        }

        private static bool Oui(string cle, bool repli)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return repli; }
        }

        private static string Valeur(string cle, string repli)
        {
            try { return ReglagesServeur.Valeur(cle); }
            catch (Exception) { return repli; }
        }

        /// <summary>Discord est-il permis ici (le serveur, puis le réglage) ?</summary>
        public static bool DiscordPermis() => _permis() && Oui(ReglagesEvenements.Discord, true);

        // ─── Les heures ─────────────────────────────────────────────────────────────────────

        public static TimeZoneInfo Fuseau()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(Valeur(ReglagesEvenements.Fuseau, "Europe/Paris")); }
            catch (Exception) { return TimeZoneInfo.Local; }
        }

        public static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Fuseau());

        private static readonly string[] FormatsLocaux =
        {
            "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm",
        };

        /// <summary>
        /// Une date tapée dans le panel : « 2026-11-21T21:00 » (champ date et heure du navigateur) ou « 21/11/2026 21:00 », à
        /// l'heure du fuseau du réglage ; une date ISO avec son décalage (« Z », « +01:00 ») est prise telle quelle. Rend l'UTC.
        /// </summary>
        public static bool LireDate(string? texte, out DateTime utc)
        {
            utc = default;
            string t = (texte ?? "").Trim();
            if (t.Length == 0) return false;
            if ((t.EndsWith('Z') || t.Contains('+') || t.LastIndexOf('-') > 9)
                && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var avecDecalage))
            {
                utc = avecDecalage.UtcDateTime;
                return true;
            }
            if (!DateTime.TryParseExact(t, FormatsLocaux, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return false;
            try
            {
                utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Fuseau());
                return true;
            }
            catch (ArgumentException) { return false; }   // heure qui n'existe pas (passage à l'heure d'été)
        }

        /// <summary>L'heure que Discord affiche dans le fuseau de chacun ; <c>R</c> = « dans 2 heures », qui défile seul.</summary>
        public static string HeureDiscord(DateTime utc, char style)
            => $"<t:{new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds()}:{style}>";

        private static string Nettoyer(string? s)
            => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        // ─── Les événements ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// Lance (début vide ou passé de moins d'une minute : tout de suite) ou programme un événement. Annoncé : prépare
        /// l'annonce de départ, le compte à rebours, le début et la fin ; puis fait tout de suite ce qui est dû.
        /// </summary>
        public static async Task<ResultatEvenement> ProgrammerAsync(string? cleModele, string? titre, IReadOnlyDictionary<string, string> parametres,
                                                                   string? debut, long dureeMinutes, bool annonce, string qui)
        {
            if (Magasin is not { } magasin) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurFerme));
            if (ModelesEvenements.Trouver(cleModele) is not { } modele) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurModele));

            string t = Nettoyer(titre);
            long titreMax = Reglage(ReglagesEvenements.TitreMax, 80);
            if (t.Length == 0) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurTitreVide));
            if (t.Length > titreMax) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurTitreLong, titreMax));

            long dureeMax = Reglage(ReglagesEvenements.DureeMaxHeures, 168);
            if (dureeMinutes < 1 || dureeMinutes > dureeMax * 60) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurDuree, dureeMax));

            DateTime maintenant = _maintenant();
            DateTime debutUtc = maintenant;
            if (!string.IsNullOrWhiteSpace(debut))
            {
                if (!LireDate(debut, out debutUtc)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurQuand));
                if (debutUtc < maintenant.AddMinutes(-1)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurPasse));
                long jours = Reglage(ReglagesEvenements.ProgrammerMaxJours, 60);
                if (debutUtc > maintenant.AddDays(jours)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurTropLoin, jours));
                if (debutUtc < maintenant) debutUtc = maintenant;
            }
            DateTime finUtc = debutUtc.AddMinutes(dureeMinutes);

            var (propres, erreur) = modele.Verifier(parametres);
            if (propres == null) return new(false, erreur);

            if (modele.UnSeulALaFois)
            {
                var gene = magasin.Evenements(EtatEvenement.Programme, EtatEvenement.EnCours)
                    .FirstOrDefault(e => e.Modele == modele.Cle && e.Debut < finUtc && debutUtc < e.Fin);
                if (gene != null) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurChevauche, gene.Titre, gene.Id));
            }

            long id = magasin.CreerEvenement(modele.Cle, t, JsonSerializer.Serialize(propres), debutUtc, finUtc, annonce, qui, maintenant);
            if (annonce) PreparerAnnonces(magasin, id, debutUtc, finUtc, maintenant, qui);
            Console.WriteLine($"[Événements] N° {id} « {t} » ({modele.Cle}) {(debutUtc <= maintenant ? "lancé" : "programmé")} par {qui} : "
                              + $"{debutUtc:u} → {finUtc:u}, {(annonce ? "annoncé" : "surprise")}.");
            await TicAsync();
            return new(true, "", magasin.LireEvenement(id));
        }

        private static void PreparerAnnonces(MagasinEvenements magasin, long id, DateTime debut, DateTime fin, DateTime maintenant, string qui)
        {
            var marge = TimeSpan.FromSeconds(30);
            if (debut > maintenant + marge)
            {
                magasin.CreerAnnonce(maintenant, GenreAnnonce.Programme, "", true, true, id, qui, maintenant);
                foreach (int m in ReglagesEvenements.LireMinutes(Valeur(ReglagesEvenements.ReboursMinutes, "60,30,10,5,1")) ?? new List<int>())
                    if (debut.AddMinutes(-m) > maintenant + marge)
                        magasin.CreerAnnonce(debut.AddMinutes(-m), GenreAnnonce.Rebours, "", true, false, id, qui, maintenant);
                foreach (int m in ReglagesEvenements.LireMinutes(Valeur(ReglagesEvenements.RappelDiscordMinutes, "60")) ?? new List<int>())
                    if (debut.AddMinutes(-m) > maintenant + marge)
                        magasin.CreerAnnonce(debut.AddMinutes(-m), GenreAnnonce.Rappel, "", false, true, id, qui, maintenant);
            }
            magasin.CreerAnnonce(debut, GenreAnnonce.Debut, "", true, true, id, qui, maintenant);
            bool finJeu = Oui(ReglagesEvenements.FinEnJeu, true), finDiscord = Oui(ReglagesEvenements.FinDiscord, false);
            if (finJeu || finDiscord) magasin.CreerAnnonce(fin, GenreAnnonce.Fin, "", finJeu, finDiscord, id, qui, maintenant);
        }

        /// <summary>Arrête un événement en cours (il finit tout de suite) ou annule un événement programmé.</summary>
        public static async Task<ResultatEvenement> ArreterAsync(long id, string qui)
        {
            if (Magasin is not { } magasin) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurFerme));
            var e = magasin.LireEvenement(id);
            if (e == null) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurAbsent));
            if (EtatEvenement.Termine(e.Etat)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurFini));
            DateTime maintenant = _maintenant();
            var annonces = magasin.Annonces(id);

            if (e.Etat == EtatEvenement.Programme)
            {
                magasin.ChangerEtat(id, EtatEvenement.Annule, qui: qui, quand: maintenant);
                foreach (var a in annonces.Where(a => a.Etat == EtatAnnonce.Attente)) magasin.Clore(a.Id, EtatAnnonce.Annulee);
                // Déjà annoncé aux joueurs : on leur dit qu'il n'aura pas lieu.
                if (e.Annonce && annonces.Any(a => a.Genre == GenreAnnonce.Programme && a.Etat == EtatAnnonce.Partie))
                    magasin.CreerAnnonce(maintenant, GenreAnnonce.Annule, "", true, true, id, qui, maintenant);
                Console.WriteLine($"[Événements] N° {id} « {e.Titre} » annulé par {qui} avant de commencer.");
            }
            else
            {
                ModelesEvenements.Trouver(e.Modele)?.Terminer(e, maintenant, qui);
                magasin.ChangerEtat(id, EtatEvenement.Arrete, fin: maintenant, qui: qui, quand: maintenant);
                foreach (var a in annonces.Where(a => a.Etat == EtatAnnonce.Attente))
                {
                    if (a.Genre == GenreAnnonce.Fin) magasin.Avancer(a.Id, maintenant);
                    else magasin.Clore(a.Id, EtatAnnonce.Annulee);
                }
                Console.WriteLine($"[Événements] N° {id} « {e.Titre} » arrêté par {qui}.");
            }
            await TicAsync();
            return new(true, "", magasin.LireEvenement(id));
        }

        // ─── Les annonces libres ────────────────────────────────────────────────────────────

        /// <summary>Une annonce écrite par le staff, à une date (vide : tout de suite), en jeu et/ou sur Discord.</summary>
        public static async Task<ResultatEvenement> ProgrammerAnnonceAsync(string? texte, string? quand, bool jeu, bool discord, string qui)
        {
            if (Magasin is not { } magasin) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurFerme));
            string t = (texte ?? "").Replace("\r\n", "\n").Trim();
            long max = Reglage(ReglagesEvenements.AnnonceMax, 500);
            if (t.Length == 0) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurTexteVide));
            if (t.Length > max) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurTexteLong, max));
            if (!jeu && !discord) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurCanal));

            DateTime maintenant = _maintenant(), quandUtc = maintenant;
            if (!string.IsNullOrWhiteSpace(quand))
            {
                if (!LireDate(quand, out quandUtc)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurQuand));
                if (quandUtc < maintenant.AddMinutes(-1)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurPasse));
                long jours = Reglage(ReglagesEvenements.ProgrammerMaxJours, 60);
                if (quandUtc > maintenant.AddDays(jours)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurTropLoin, jours));
                if (quandUtc < maintenant) quandUtc = maintenant;
            }
            long id = magasin.CreerAnnonce(quandUtc, GenreAnnonce.Libre, t, jeu, discord, 0, qui, maintenant);
            Console.WriteLine($"[Événements] Annonce n° {id} programmée par {qui} pour {quandUtc:u} ({(jeu ? "jeu" : "")}{(jeu && discord ? " + " : "")}{(discord ? "Discord" : "")}).");
            await TicAsync();
            return new(true, "", Annonce: magasin.LireAnnonce(id));
        }

        public static ResultatEvenement AnnulerAnnonce(long id)
        {
            if (Magasin is not { } magasin) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurFerme));
            var a = magasin.LireAnnonce(id);
            if (a == null || a.Evenement != 0) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurAnnonceAbsente));
            if (!magasin.Clore(id, EtatAnnonce.Annulee)) return new(false, TextesEvenements.Fr(TextesEvenements.ErreurAnnoncePartie));
            return new(true, "", Annonce: magasin.LireAnnonce(id));
        }

        // ─── Le planificateur ───────────────────────────────────────────────────────────────

        /// <summary>
        /// Un tour : commence les événements dont l'heure est venue (ou les marque « manqués » si le serveur était éteint pendant
        /// toute leur durée), finit ceux qui sont au bout, puis fait partir les annonces dues. Deux tours ne se chevauchent pas.
        /// </summary>
        public static async Task TicAsync()
        {
            if (Magasin is not { } magasin) return;
            if (Interlocked.Exchange(ref _tic, 1) != 0) return;
            try
            {
                DateTime maintenant = _maintenant();
                foreach (var e in magasin.Evenements(EtatEvenement.Programme).Where(e => e.Debut <= maintenant))
                {
                    var modele = ModelesEvenements.Trouver(e.Modele);
                    if (e.Fin <= maintenant || modele == null)
                    {
                        magasin.ChangerEtat(e.Id, EtatEvenement.Manque);
                        Console.WriteLine($"[Événements] N° {e.Id} « {e.Titre} » manqué (serveur éteint pendant sa durée, ou modèle absent).");
                        continue;
                    }
                    modele.Commencer(e, maintenant, Planificateur);
                    magasin.ChangerEtat(e.Id, EtatEvenement.EnCours);
                    Console.WriteLine($"[Événements] N° {e.Id} « {e.Titre} » commence : {modele.Resume("fr", e.LesParametres())}, jusqu'à {e.Fin:u}.");
                }
                foreach (var e in magasin.Evenements(EtatEvenement.EnCours).Where(e => e.Fin <= maintenant))
                {
                    ModelesEvenements.Trouver(e.Modele)?.Terminer(e, maintenant, Planificateur);
                    magasin.ChangerEtat(e.Id, EtatEvenement.Fini);
                    Console.WriteLine($"[Événements] N° {e.Id} « {e.Titre} » terminé.");
                }

                var retard = TimeSpan.FromMinutes(Reglage(ReglagesEvenements.RetardMaxMinutes, 10));
                var dues = magasin.Dues(maintenant);
                // Plusieurs paliers du même compte à rebours dus d'un coup (serveur éteint, lent) : seul le plus récent part.
                var depasses = dues.Where(a => a.Genre is GenreAnnonce.Rebours or GenreAnnonce.Rappel)
                    .GroupBy(a => (a.Evenement, a.Genre)).SelectMany(g => g.OrderBy(a => a.Quand).SkipLast(1)).Select(a => a.Id).ToHashSet();
                foreach (var a in dues)
                {
                    if (depasses.Contains(a.Id))
                    {
                        magasin.Clore(a.Id, EtatAnnonce.Manquee);
                        continue;
                    }
                    EvenementServeur? e = a.Evenement > 0 ? magasin.LireEvenement(a.Evenement) : null;
                    if (a.Evenement > 0 && (e == null || !Encore(a, e)))
                    {
                        magasin.Clore(a.Id, EtatAnnonce.Annulee);
                        continue;
                    }
                    bool enRetard = maintenant - a.Quand > retard;
                    if (enRetard && !(a.Genre == GenreAnnonce.Debut && e?.Etat == EtatEvenement.EnCours))
                    {
                        magasin.Clore(a.Id, EtatAnnonce.Manquee);
                        Console.WriteLine($"[Événements] Annonce n° {a.Id} ({a.Genre}) trop en retard : elle ne part pas.");
                        continue;
                    }
                    await EnvoyerAsync(magasin, a, e, maintenant);
                }

                // Les événements du jeu (D1b-272) : début, fin, renvoi des joueurs d'une zone fermée.
                try { await EvenementsDuJeu.SurveillerAsync(maintenant); }
                catch (Exception ex) { Console.WriteLine($"[Événements] Événements du jeu : {ex.Message}"); }
            }
            finally
            {
                Interlocked.Exchange(ref _tic, 0);
            }
        }

        /// <summary>L'annonce a-t-elle encore un sens pour cet événement ?</summary>
        private static bool Encore(AnnonceProgrammee a, EvenementServeur e) => a.Genre switch
        {
            GenreAnnonce.Programme or GenreAnnonce.Rebours or GenreAnnonce.Rappel => e.Etat == EtatEvenement.Programme,
            GenreAnnonce.Debut => e.Etat == EtatEvenement.EnCours,
            GenreAnnonce.Fin => e.Etat is EtatEvenement.Fini or EtatEvenement.Arrete,
            GenreAnnonce.Annule => e.Etat == EtatEvenement.Annule,
            _ => true,
        };

        private static async Task EnvoyerAsync(MagasinEvenements magasin, AnnonceProgrammee a, EvenementServeur? e, DateTime maintenant)
        {
            int dits = 0;
            string texteJeu = "", etatDiscord = "", texteDiscord = "";
            if (a.Jeu)
            {
                texteJeu = TexteJeu("fr", a, e, maintenant);
                try { dits = await _annoncer(langue => TexteJeu(langue, a, e, maintenant)); }
                catch (Exception ex) { Console.WriteLine($"[Événements] Annonce n° {a.Id} : pas dite en jeu ({ex.Message})."); }
            }
            if (a.Discord)
            {
                texteDiscord = TexteDiscord(a, e, maintenant);
                etatDiscord = await PosterAsync(texteDiscord);
            }
            magasin.NoterEnvoi(a.Id, EtatAnnonce.Partie, maintenant, dits, texteJeu, etatDiscord, texteDiscord);
            Console.WriteLine($"[Événements] Annonce n° {a.Id} ({a.Genre}{(e != null ? $", événement n° {e.Id}" : "")}) : "
                              + $"{(a.Jeu ? $"dite à {dits} joueur(s) en jeu" : "pas en jeu")}, Discord : {(a.Discord ? etatDiscord : "non demandé")}. « {texteJeu}{(a.Jeu ? "" : texteDiscord)} »");
        }

        private static async Task<string> PosterAsync(string texte)
        {
            if (!Oui(ReglagesEvenements.Discord, true)) return EtatDiscord.Coupe;
            if (!_permis())
            {
                lock (NonEnvoyees) NonEnvoyees.Add(texte);
                return EtatDiscord.NonEnvoye;
            }
            return await _envoyer(Secrets.DiscordAnnonces, texte) ? EtatDiscord.Envoye : EtatDiscord.Echec;
        }

        private static string Resume(string? langue, EvenementServeur e)
            => ModelesEvenements.Trouver(e.Modele)?.Resume(langue, e.LesParametres()) ?? "";

        /// <summary>La ligne dite en jeu, dans la langue du joueur.</summary>
        internal static string TexteJeu(string? langue, AnnonceProgrammee a, EvenementServeur? e, DateTime maintenant)
        {
            if (e == null) return TextesEvenements.Get(langue, TextesEvenements.JeuLibre, a.Texte);
            return a.Genre switch
            {
                GenreAnnonce.Programme => TextesEvenements.Get(langue, TextesEvenements.JeuProgramme, e.Titre, Resume(langue, e),
                    TextesReglages.Duree(langue, e.Debut - maintenant), TextesEvenements.Date(langue, Local(e.Debut)),
                    TextesReglages.Duree(langue, e.Fin - e.Debut)),
                GenreAnnonce.Rebours or GenreAnnonce.Rappel => TextesEvenements.Get(langue, TextesEvenements.JeuRebours, e.Titre, Resume(langue, e),
                    TextesReglages.Duree(langue, ResteAnnonce(a, e, maintenant))),
                GenreAnnonce.Debut => TexteDebutJeu(langue, e),
                GenreAnnonce.Fin => TextesEvenements.Get(langue, TextesEvenements.JeuFin, e.Titre),
                GenreAnnonce.Annule => TextesEvenements.Get(langue, TextesEvenements.JeuAnnule, e.Titre, TextesEvenements.Date(langue, Local(e.Debut))),
                _ => TextesEvenements.Get(langue, TextesEvenements.JeuLibre, a.Texte),
            };
        }

        private static string TexteDebutJeu(string? langue, EvenementServeur e)
        {
            DateTime fin = Local(e.Fin);
            bool memeJour = Local(e.Debut).Date == fin.Date;
            return TextesEvenements.Get(langue, memeJour ? TextesEvenements.JeuDebut : TextesEvenements.JeuDebutFinAutreJour,
                e.Titre, Resume(langue, e), memeJour ? TextesEvenements.Heure(langue, fin) : TextesEvenements.Date(langue, fin));
        }

        /// <summary>
        /// Le temps qui reste avant le début, tel qu'on le dit : le palier (« 1 minute ») si l'annonce part à son heure, à un tour
        /// du planificateur près ; le temps vraiment restant si elle part en retard (serveur rallumé entre deux paliers).
        /// </summary>
        internal static TimeSpan ResteAnnonce(AnnonceProgrammee a, EvenementServeur e, DateTime maintenant)
            => maintenant - a.Quand < TimeSpan.FromMinutes(1) ? e.Debut - a.Quand : e.Debut - maintenant;

        /// <summary>Le message Discord (en français), avec les heures que Discord montre dans le fuseau de chacun.</summary>
        internal static string TexteDiscord(AnnonceProgrammee a, EvenementServeur? e, DateTime maintenant)
        {
            if (e == null) return TextesEvenements.Fr(TextesEvenements.DiscordLibre, a.Texte);
            return a.Genre switch
            {
                GenreAnnonce.Programme => TextesEvenements.Fr(TextesEvenements.DiscordProgramme, e.Titre, Resume("fr", e),
                    HeureDiscord(e.Debut, 'R'), HeureDiscord(e.Debut, 'F'), TextesReglages.Duree("fr", e.Fin - e.Debut)),
                GenreAnnonce.Rebours or GenreAnnonce.Rappel => TextesEvenements.Fr(TextesEvenements.DiscordRappel, e.Titre, Resume("fr", e),
                    HeureDiscord(e.Debut, 'R')),
                GenreAnnonce.Debut => TextesEvenements.Fr(TextesEvenements.DiscordDebut, e.Titre, Resume("fr", e), HeureDiscord(e.Fin, Local(e.Debut).Date == Local(e.Fin).Date ? 't' : 'F')),
                GenreAnnonce.Fin => TextesEvenements.Fr(TextesEvenements.DiscordFin, e.Titre),
                GenreAnnonce.Annule => TextesEvenements.Fr(TextesEvenements.DiscordAnnule, e.Titre, HeureDiscord(e.Debut, 'F')),
                _ => TextesEvenements.Fr(TextesEvenements.DiscordLibre, a.Texte),
            };
        }

        // ─── Ce que voient le panel et le site ──────────────────────────────────────────────

        public static object VueModele(IModeleEvenement m) => new
        {
            cle = m.Cle, nom = m.Nom("fr"), description = m.Description("fr"), titreParDefaut = m.TitreParDefaut("fr"),
            droit = m.Droit, unSeulALaFois = m.UnSeulALaFois, champs = m.Champs(),
        };

        public static object VueAnnonce(AnnonceProgrammee a) => new
        {
            a.Id, a.Quand, a.Genre, a.Texte, a.Jeu, a.Discord, a.Evenement, a.Etat, a.CreeLe, a.CreePar, a.PartieLe, a.Dits,
            a.DiscordEtat, a.DiscordTexte, a.TexteJeu,
        };

        public static object VuePanel(EvenementServeur e) => new
        {
            e.Id, e.Modele, modeleNom = ModelesEvenements.Trouver(e.Modele)?.Nom("fr") ?? e.Modele, e.Titre, parametres = e.LesParametres(),
            resume = Resume("fr", e), e.Debut, e.Fin, e.Annonce, e.Etat, e.CreeLe, e.CreePar, e.ArreteLe, e.ArretePar,
            annonces = Magasin?.Annonces(e.Id).OrderBy(a => a.Quand).Select(VueAnnonce).ToList(),
        };

        /// <summary>Ce qui est public : les événements <b>annoncés</b> seulement (une surprise n'y est jamais), rien sur le staff.</summary>
        public static object VuePublique(EvenementServeur e, DateTime maintenant) => new
        {
            e.Id, e.Titre, modele = ModelesEvenements.Trouver(e.Modele)?.Nom("fr") ?? "", resume = Resume("fr", e), e.Debut, e.Fin,
            etat = e.Etat == EtatEvenement.Programme ? "a_venir" : e.Etat == EtatEvenement.EnCours ? "en_cours" : "fini",
        };

        public static List<EvenementServeur> Publics(DateTime maintenant)
        {
            if (Magasin is not { } magasin) return new();
            long jours = Reglage(ReglagesEvenements.SiteJoursFinis, 7);
            return magasin.Evenements(EtatEvenement.Programme, EtatEvenement.EnCours, EtatEvenement.Fini, EtatEvenement.Arrete)
                .Where(e => e.Annonce)
                .Where(e => e.Etat is EtatEvenement.Programme or EtatEvenement.EnCours || e.Fin >= maintenant.AddDays(-jours))
                .ToList();
        }

        public static DateTime Maintenant => _maintenant();
    }
}
