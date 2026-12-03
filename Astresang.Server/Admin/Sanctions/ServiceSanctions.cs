using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>Ce que le staff demande : quel type, sur quel compte, pourquoi.</summary>
    /// <param name="Combat">Le numéro du combat en cause (journal des combats), ou 0.</param>
    public sealed record DemandeSanction(long Compte, string Type, string Motif, long ParCompte, string ParNom,
                                         long Combat = 0, long Personnage = 0);

    /// <summary>Ce que le barème propose : la marche suivante, et pourquoi. Jamais posé tout seul [S2.13].</summary>
    public sealed record PropositionBareme(TypeSanction? Type, string Raison, int NiveauAtteint, int Comptees);

    /// <summary>
    /// Les sanctions du jeu (cahier 5.6, étape DP-21) : poser une sanction de l'échelle (ou d'un type créé
    /// dans le panel), la lever, proposer la marche suivante, et faire peser le malus de gains.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Le muet passe par <see cref="Restrictions"/> (le chat le lit déjà, DP-19).</item>
    /// <item>Le malus est une source du registre des taux, couche <see cref="CoucheTaux.Malus"/> : la même
    /// formule que tout le reste, et <c>.taux</c> le montre au joueur.</item>
    /// <item>Il se décompte par le bus du combat (<see cref="FightEvents.AlRepartir"/>), un par combat
    /// gagné contre des monstres : celui qui ne joue pas ne peut pas l'user en perdant exprès.</item>
    /// <item>Un type à bannissement passe par <see cref="ServiceBannissements"/> (DP-21b) : la sanction et sa ligne dans la table des bannissements.</item>
    /// </list>
    /// Rien n'est automatique : seul un membre du staff pose une sanction [S5.68].
    /// </remarks>
    public static class ServiceSanctions
    {
        public const string NomSourceTaux = "sanctions";

        public static MagasinSanctions? Magasin { get; private set; }

        private static readonly object Verrou = new();

        /// <summary>Les malus en cours par compte (lus une fois, tenus à jour à chaque geste et chaque combat).</summary>
        private static readonly ConcurrentDictionary<long, List<Sanction>> Malus = new();

        /// <summary>Le compte de chaque personnage déjà vu (un personnage ne change pas de compte).</summary>
        private static readonly ConcurrentDictionary<long, long> Comptes = new();

        private static Func<DateTime> _horloge = () => DateTime.UtcNow;
        private static Func<long, long> _compteDe = CompteDuMonde;
        private static Action<long, Func<string, string>> _avertirCompte = AvertirEnJeu;
        private static Action<long, Func<string, string>> _avertirPersonnage = AvertirPersonnageEnJeu;

        internal static void Brancher(MagasinSanctions? magasin)
        {
            Magasin = magasin;
            Malus.Clear();
        }

        /// <summary>Pour les tests : leur horloge, leurs comptes, ce qu'on dit aux joueurs.</summary>
        internal static void PourLesTests(MagasinSanctions? magasin, Func<DateTime>? horloge = null, Func<long, long>? compteDe = null,
                                          Action<long, Func<string, string>>? avertirCompte = null,
                                          Action<long, Func<string, string>>? avertirPersonnage = null)
        {
            Brancher(magasin);
            Comptes.Clear();
            _horloge = horloge ?? (() => DateTime.UtcNow);
            _compteDe = compteDe ?? CompteDuMonde;
            _avertirCompte = avertirCompte ?? AvertirEnJeu;
            _avertirPersonnage = avertirPersonnage ?? AvertirPersonnageEnJeu;
        }

        /// <summary>La source du registre des taux : le facteur du malus pour ce personnage et ce gain (1 = rien).</summary>
        public static SourceTaux SourceTaux() => new(NomSourceTaux, CoucheTaux.Malus,
            (gain, c) => c.Personnage > 0 ? FacteurPour(c.Personnage, gain) : 1m);

        /// <summary>
        /// Le facteur des gains de ce personnage : le malus le plus fort qui touche ce gain (deux malus ne se
        /// multiplient pas : ils se décomptent ensemble, le plus lourd s'applique).
        /// </summary>
        public static decimal FacteurPour(long personnage, GainTaux gain)
        {
            if (Magasin == null) return 1m;
            try
            {
                long compte = CompteDe(personnage);
                if (compte <= 0) return 1m;
                decimal facteur = 1m;
                foreach (var s in MalusDe(compte))
                    if (s.MalusActif && TypeSanction.Gains(s.Gains).Contains(gain))
                        facteur = Math.Min(facteur, s.Facteur);
                return facteur;
            }
            catch (Exception ex)
            {
                // Une base en panne ne coupe pas les gains : on ne peut pas savoir, on ne retire rien.
                Console.WriteLine($"[Sanctions] Malus du personnage {personnage} : {ex.Message}");
                return 1m;
            }
        }

        private static List<Sanction> MalusDe(long compte)
            => Malus.GetOrAdd(compte, c => Magasin?.MalusActifs(c) ?? new List<Sanction>());

        internal static long CompteDe(long personnage)
        {
            if (Comptes.TryGetValue(personnage, out long connu)) return connu;
            long compte = _compteDe(personnage);
            if (compte > 0) Comptes[personnage] = compte;
            return compte;
        }

        private static long CompteDuMonde(long personnage)
        {
            var session = Network.SessionRegistry.FindByCharacter(personnage);
            if (session != null && session.AccountId > 0) return session.AccountId;
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT AccountId FROM Characters WHERE Id = $p;";
            q.Parameters.AddWithValue("$p", personnage);
            return q.ExecuteScalar() is long n ? n : 0;
        }

        // ─── Poser, lever ───────────────────────────────────────────────────────────────────

        /// <summary>Pose une sanction. Le motif est obligatoire : il est montré au joueur et gardé sur sa fiche.</summary>
        public static ResultatSanction Appliquer(DemandeSanction d)
        {
            var magasin = Magasin;
            if (magasin == null) return ResultatSanction.Non("base", "Les sanctions ne sont pas ouvertes sur ce serveur.");
            if (d.Compte <= 0) return ResultatSanction.Non("compte", "Quel compte ?");
            string motif = (d.Motif ?? "").Trim();
            if (motif.Length is < 3 or > 500) return ResultatSanction.Non("motif", "Le motif est obligatoire (3 à 500 caractères) : le joueur le lira.");

            var type = magasin.Type((d.Type ?? "").Trim());
            if (type == null) return ResultatSanction.Non("type", "Ce type de sanction n'existe pas.");
            if (!type.Actif) return ResultatSanction.Non("type", "Ce type de sanction est éteint.");
            // Un bannissement (DP-21b) : le compte seul, avec la durée du type. IP, PC et comptes liés : ServiceBannissements.Bannir.
            if (type.EstUnBannissement)
            {
                var ban = ServiceBannissements.Bannir(new DemandeBannissement(d.Compte, motif, d.ParCompte, d.ParNom ?? "", type.Code,
                    Combat: d.Combat, Personnage: d.Personnage));
                if (!ban.Ok) return ResultatSanction.Non(ban.Motif, ban.Message);
                lock (Verrou) Malus.TryRemove(d.Compte, out _);
                return ResultatSanction.Oui(ban.Sanctions[0]);
            }

            DateTime maintenant = _horloge();
            int muet = Math.Max(type.MuetMinutes, type.MuetPublicMinutes);
            var s = new Sanction
            {
                Compte = d.Compte, Type = type.Code, Nom = type.Nom, Niveau = type.Niveau, Debut = maintenant,
                FinMuet = muet > 0 ? maintenant.AddMinutes(muet) : null,
                GainsGardes = type.AUnMalus ? type.GainsGardes : 100,
                Gains = type.AUnMalus ? type.MalusGains : "",
                CombatsTotal = type.AUnMalus ? type.MalusCombats : 0,
                CombatsRestants = type.AUnMalus ? type.MalusCombats : 0,
                Emissaire = type.InterditEmissaire, BanJours = type.BanJours, Motif = motif,
                ParCompte = d.ParCompte, ParNom = d.ParNom ?? "", Combat = Math.Max(0, d.Combat), Personnage = Math.Max(0, d.Personnage),
            };

            lock (Verrou)
            {
                s = magasin.Ajouter(s);
                Malus.TryRemove(d.Compte, out _);
            }

            // Le muet : par les restrictions, que le chat lit déjà. La source dit d'où il vient.
            string source = "sanction:" + s.Id;
            if (type.MuetMinutes > 0)
                Restrictions.Actuel?.Poser(d.Compte, GenreRestriction.Muet, TimeSpan.FromMinutes(type.MuetMinutes), motif, source);
            if (type.MuetPublicMinutes > 0)
                Restrictions.Actuel?.Poser(d.Compte, GenreRestriction.MuetPublic, TimeSpan.FromMinutes(type.MuetPublicMinutes), motif, source);

            // Le combat en cause ne part plus des archives tant que la sanction dure [RF.20].
            if (s.Combat > 0)
            {
                try { JournalCombats.Magasin?.LierSanction(s.Combat, s.MalusActif || s.Emissaire ? null : s.FinMuet); }
                catch (Exception ex) { Console.WriteLine($"[Sanctions] Combat {s.Combat} non lié : {ex.Message}"); }
            }

            ActivityJournal.Current.Write("sanction.posee", d.Compte, s.Personnage,
                new { id = s.Id, type = s.Type, niveau = s.Niveau, s.CombatsTotal, s.Emissaire, fin = s.FinMuet, par = d.ParCompte });
            var copie = s;
            bool publicSeulement = type.MuetMinutes == 0 && type.MuetPublicMinutes > 0;
            _avertirCompte(d.Compte, langue => TextesSanctions.Posee(copie, langue, publicSeulement));
            return ResultatSanction.Oui(s);
        }

        /// <summary>Lève une sanction : elle s'arrête tout de suite. <paramref name="annuler"/> : c'était une erreur, le barème l'oublie.</summary>
        public static ResultatSanction Lever(long id, string qui, string motif, bool annuler)
        {
            var magasin = Magasin;
            if (magasin == null) return ResultatSanction.Non("base", "Les sanctions ne sont pas ouvertes sur ce serveur.");
            motif = (motif ?? "").Trim();
            if (motif.Length is < 3 or > 500) return ResultatSanction.Non("motif", "Dites pourquoi (3 à 500 caractères).");
            var s = magasin.Lire(id);
            if (s == null) return ResultatSanction.Non("sanction", "Cette sanction n'existe pas.");
            if (s.LeveeLe != null) return ResultatSanction.Non("deja", "Cette sanction est déjà levée.");

            DateTime maintenant = _horloge();
            lock (Verrou)
            {
                if (!magasin.Lever(id, qui, motif, annuler, maintenant))
                    return ResultatSanction.Non("deja", "Cette sanction est déjà levée.");
                Malus.TryRemove(s.Compte, out _);
            }

            // Le muet qu'elle avait posé, s'il court encore. Un autre muet du même genre (anti-flood, autre sanction) part
            // avec, comme avant ; jamais une attente de l'IA, que le staff tranche à part (D1b-130).
            if (s.FinMuet is { } fin && fin > maintenant && Restrictions.Actuel is { } r)
            {
                var t = magasin.Type(s.Type);
                if (t == null || t.MuetMinutes > 0) r.Lever(s.Compte, GenreRestriction.Muet, qui, saufIA: true);
                if (t == null || t.MuetPublicMinutes > 0) r.Lever(s.Compte, GenreRestriction.MuetPublic, qui, saufIA: true);
            }

            // Le bannissement qu'elle avait posé (compte, IP, PC) part avec elle (DP-21b).
            if (s.BanJours != 0)
            {
                try { ServiceBannissements.Magasin?.LeverDeLaSanction(id, qui, motif, maintenant); }
                catch (Exception ex) { Console.WriteLine($"[Sanctions] Bannissements de la sanction {id} non levés : {ex.Message}"); }
            }

            ActivityJournal.Current.Write("sanction.levee", s.Compte, s.Personnage, new { id, annuler, qui });
            var levee = magasin.Lire(id)!;
            _avertirCompte(s.Compte, langue => TextesSanctions.Levee(levee, langue));
            return ResultatSanction.Oui(levee);
        }

        // ─── Le barème ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// La marche suivante pour ce compte [S2.13] : le type actif au niveau juste au-dessus du plus haut déjà
        /// reçu ces derniers jours (réglable) ; rien reçu : le premier ; tout en haut : le dernier. Les sanctions
        /// annulées (erreurs) ne comptent pas, les bannissements pas encore posables non plus. Une proposition :
        /// le staff valide ou choisit autre chose.
        /// </summary>
        public static PropositionBareme Proposer(long compte)
        {
            var magasin = Magasin;
            if (magasin == null) return new PropositionBareme(null, "Les sanctions ne sont pas ouvertes sur ce serveur.", 0, 0);
            int jours = (int)Math.Max(1, ReglagesServeur.Entier(ReglagesSanctions.BaremeJours));
            return Proposer(magasin.Types(), magasin.DuCompte(compte, 500), _horloge(), jours);
        }

        internal static PropositionBareme Proposer(IReadOnlyList<TypeSanction> types, IReadOnlyList<Sanction> historique,
                                                   DateTime maintenant, int jours)
        {
            var actifs = types.Where(t => t.Actif).OrderBy(t => t.Niveau).ThenBy(t => t.Code).ToList();
            if (actifs.Count == 0) return new PropositionBareme(null, "Aucun type de sanction actif.", 0, 0);

            var comptees = historique.Where(s => !s.Annulee && s.Debut >= maintenant.AddDays(-jours)).ToList();
            if (comptees.Count == 0)
                return new PropositionBareme(actifs[0], $"Aucune sanction ces {jours} derniers jours : la première marche.", 0, 0);

            var plusHaute = comptees.OrderByDescending(s => s.Niveau).ThenByDescending(s => s.Id).First();
            var suivante = actifs.FirstOrDefault(t => t.Niveau > plusHaute.Niveau);
            if (suivante == null)
                return new PropositionBareme(actifs[^1],
                    $"Déjà au plus haut de l'échelle (« {plusHaute.Nom} » le {plusHaute.Debut.ToLocalTime():dd/MM/yyyy}).",
                    plusHaute.Niveau, comptees.Count);
            return new PropositionBareme(suivante,
                $"{comptees.Count} sanction(s) ces {jours} derniers jours, la plus lourde : « {plusHaute.Nom} » " +
                $"(niveau {plusHaute.Niveau}, le {plusHaute.Debut.ToLocalTime():dd/MM/yyyy}). Marche suivante proposée.",
                plusHaute.Niveau, comptees.Count);
        }

        // ─── Le décompte ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Branché sur <see cref="FightEvents.AlRepartir"/> : un combat gagné contre des monstres use d'un combat
        /// chaque malus du compte (les gains, eux, sont déjà divisés par la couche du registre).
        /// </summary>
        internal static void ApresRepartir(Reparto r)
        {
            var regles = r.Combate?.Reglas;
            if (!r.Gano || regles == null || !regles.ReparteBotin || regles.PagaElKoliseo) return;
            CombatGagne(r.Personaje);
        }

        /// <summary>Use d'un combat les malus du compte de ce personnage, et le lui dit.</summary>
        internal static void CombatGagne(long personnage)
        {
            var magasin = Magasin;
            if (magasin == null || personnage <= 0) return;
            long compte = CompteDe(personnage);
            if (compte <= 0) return;

            var dits = new List<Sanction>();
            lock (Verrou)
            {
                var malus = MalusDe(compte);
                if (malus.Count == 0) return;
                var nouveaux = new List<Sanction>();
                foreach (var s in malus)
                {
                    if (!s.MalusActif) continue;
                    var apres = s with { CombatsRestants = s.CombatsRestants - 1 };
                    magasin.ChangerCombatsRestants(s.Id, apres.CombatsRestants);
                    dits.Add(apres);
                    if (apres.MalusActif) nouveaux.Add(apres);
                }
                Malus[compte] = nouveaux;
            }

            foreach (var s in dits)
            {
                if (s.CombatsRestants == 0)
                    ActivityJournal.Current.Write("sanction.malus_fini", compte, personnage, new { id = s.Id });
                var copie = s;
                _avertirPersonnage(personnage, langue => TextesSanctions.Decompte(copie, langue));
            }
        }

        // ─── L'Émissaire (phase 3) ─────────────────────────────────────────────────────────

        /// <summary>Pour l'inscription à l'Émissaire, quand il existera : ce compte est-il interdit de cette venue ?</summary>
        public static bool EmissaireInterdit(long compte) => Magasin?.EmissaireInterdit(compte) ?? false;

        /// <summary>Pour la fin d'une venue de l'Émissaire : les interdictions de ce compte sont faites.</summary>
        public static int EmissairePasse(long compte) => Magasin?.EmissairePasse(compte) ?? 0;

        // ─── Le rappel à l'entrée en jeu (DP-42) ─────────────────────────────────────────────

        /// <summary>
        /// Ce que lit le joueur en entrant dans le monde : une ligne par sanction en cours de son compte, avec chaque effet
        /// qui pèse encore et ce qui en reste (muet partout ou des canaux publics : le temps ; malus de gains : facteur,
        /// gains touchés, combats restants sur le total ; Émissaire). Les bannissements ne sont pas rappelés (DP-43 : un
        /// banni n'entre pas). Vide si rien ne pèse, ou si le rappel ou l'avertissement du joueur est coupé.
        /// </summary>
        public static IReadOnlyList<string> LignesDuRappel(long compte, string? langue)
        {
            var magasin = Magasin;
            if (magasin == null || compte <= 0) return Array.Empty<string>();
            // À chaque entrée en jeu, la base redevient la vérité pour les malus de ce compte (D1b-253) : une sanction
            // changée hors du service (page SQL « Écriture de la base » du panel, préparation d'un essai) ne garde plus
            // en mémoire l'ancien décompte, qui se serait usé à sa place au combat suivant.
            lock (Verrou) Malus.TryRemove(compte, out _);
            if (!ReglagesServeur.Booleen(ReglagesSanctions.RappelConnexion) || !ReglagesServeur.Booleen(ReglagesSanctions.AvertirJoueur))
                return Array.Empty<string>();
            try
            {
                DateTime maintenant = _horloge();
                var enCours = magasin.DuCompte(compte, 500)
                    .Where(s => s.LeveeLe == null && s.BanJours == 0 && s.EnCours(maintenant))
                    .OrderBy(s => s.Id).ToList();
                if (enCours.Count == 0) return Array.Empty<string>();

                // Le muet qui pèse vraiment : la restriction posée par cette sanction (un muet du même genre levé ailleurs
                // part avec elle). Sans magasin de restrictions (outils), la fin du muet gardée sur la sanction.
                var restrictions = Restrictions.Actuel?.Actives(compte);
                var lignes = new List<string>();
                foreach (var s in enCours)
                {
                    List<(GenreRestriction, DateTime?)> muets;
                    if (restrictions != null)
                        muets = restrictions.Where(r => r.Source == "sanction:" + s.Id
                                                        && r.Genre is GenreRestriction.Muet or GenreRestriction.MuetPublic)
                                            .Select(r => (r.Genre, r.Fin)).ToList();
                    else if (s.FinMuet is { } fin && fin > maintenant)
                    {
                        var t = magasin.Type(s.Type);
                        var genre = t != null && t.MuetMinutes == 0 && t.MuetPublicMinutes > 0 ? GenreRestriction.MuetPublic : GenreRestriction.Muet;
                        muets = new() { (genre, fin) };
                    }
                    else muets = new();

                    if (TextesSanctions.Rappel(s, muets, maintenant, langue) is { } ligne) lignes.Add(ligne);
                }
                return lignes;
            }
            catch (Exception ex)
            {
                // Une base en panne ne bloque pas l'entrée en jeu : pas de rappel, c'est tout.
                Console.WriteLine($"[Sanctions] Rappel du compte {compte} : {ex.Message}");
                return Array.Empty<string>();
            }
        }

        /// <summary>Branché sur <c>Accroches.EntreeDansLeMonde</c> : le rappel, dans la langue du joueur, dans l'ordre.</summary>
        internal static void AEntreeDansLeMonde(Network.GameSession session)
        {
            if (session == null || session.AccountId <= 0) return;
            var lignes = LignesDuRappel(session.AccountId, session.State.Language ?? "fr");
            if (lignes.Count == 0) return;
            _ = Task.Run(async () =>
            {
                foreach (string ligne in lignes)
                {
                    try
                    {
                        await session.SendAsync(Network.ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn,
                            Network.ConnectionProtocol.BuildNotice(ligne)));
                    }
                    catch (Exception ex) { Console.WriteLine($"[Sanctions] Rappel au joueur non parti : {ex.Message}"); return; }
                }
            });
        }

        // ─── Dire au joueur ─────────────────────────────────────────────────────────────────

        private static void AvertirEnJeu(long compte, Func<string, string> texte)
        {
            if (!ReglagesServeur.Booleen(ReglagesSanctions.AvertirJoueur)) return;
            foreach (var session in Network.SessionRegistry.InWorld().Where(s => s.AccountId == compte))
                Envoyer(session, texte);
        }

        private static void AvertirPersonnageEnJeu(long personnage, Func<string, string> texte)
        {
            if (!ReglagesServeur.Booleen(ReglagesSanctions.AvertirJoueur)) return;
            if (Network.SessionRegistry.FindByCharacter(personnage) is { } session) Envoyer(session, texte);
        }

        private static void Envoyer(Network.GameSession session, Func<string, string> texte)
        {
            string ligne = texte(session.State.Language ?? "fr");
            _ = Task.Run(async () =>
            {
                try
                {
                    await session.SendAsync(Network.ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn,
                        Network.ConnectionProtocol.BuildNotice(ligne)));
                }
                catch (Exception ex) { Console.WriteLine($"[Sanctions] Message au joueur non parti : {ex.Message}"); }
            });
        }
    }

    /// <summary>Le résultat d'un geste : la sanction, ou le motif du refus (un code stable et un texte).</summary>
    public sealed record ResultatSanction(bool Ok, string Motif, string Message, Sanction? Sanction)
    {
        public static ResultatSanction Oui(Sanction s) => new(true, "", "", s);
        public static ResultatSanction Non(string motif, string message) => new(false, motif, message, null);
    }
}
