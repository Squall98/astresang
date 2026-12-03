using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.JournauxDuServeur;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.SignalementsDuJeu
{
    /// <summary>Ce qu'envoie un joueur, d'où qu'il vienne (jeu, site, Discord) : le même formulaire [7.4, S4.26].</summary>
    /// <param name="Cible">Le nom du personnage signalé, tel que le joueur l'a tapé.</param>
    /// <param name="PersonnageCible">Le personnage visé quand on le connaît déjà (clic droit du mod, fin de combat) : prioritaire sur le nom.</param>
    public sealed record DemandeSignalement(string Source, string Lieu, long CompteAuteur, long PersonnageAuteur, string NomAuteur,
                                            string Cible, string Raison, long Carte = 0, long Combat = 0, long PersonnageCible = 0);

    /// <summary>Le personnage trouvé, et le compte à qui il est.</summary>
    public sealed record PersonnageSignale(long Personnage, long Compte, string Nom);

    public sealed record ResultatSignalement(bool Ok, string Motif, string Message, long Id = 0, int Restants = 0, int Messages = 0)
    {
        public static ResultatSignalement Non(string motif, string message) => new(false, motif, message);
    }

    public sealed record ResultatJugement(bool Ok, string Motif, string Message, Signalement? Signalement = null, Sanction? Sanction = null);

    /// <summary>
    /// Les signalements des joueurs (étape DP-22, cahier 5.7 et 10.2) : un joueur en signale un autre depuis le jeu
    /// (<c>.signaler</c>, puis les boutons du mod en DL-05), le site ou Discord ; les derniers messages du chat partent avec,
    /// copiés tels quels ; 3 par jour au plus ; le staff les juge (fondé, non fondé, abusif) et peut sanctionner d'un geste.
    /// Le score de fiabilité des deux côtés se calcule à partir de ces jugements, pour le staff seulement [S5.68].
    /// Rien d'automatique : seul le staff juge et sanctionne.
    /// </summary>
    public static class ServiceSignalements
    {
        public const int RaisonMin = 3;
        public const int RaisonMax = 2000;

        public static MagasinSignalements? Magasin { get; private set; }

        private static Func<DateTime> _horloge = () => DateTime.UtcNow;
        private static Func<string, PersonnageSignale?> _chercherNom = PersonnageDuNom;
        private static Func<long, PersonnageSignale?> _chercherId = PersonnageDuNumero;
        private static Func<long, IReadOnlyCollection<long>> _persosDe = PersonnagesDuCompte;
        private static Action<string, long, long> _alerter = (texte, compte, perso) => AlertesDuStaff.Alerter("signalement", texte, compte, perso);

        internal static void Brancher(MagasinSignalements? magasin) => Magasin = magasin;

        /// <summary>Pour les tests : leur horloge, leurs personnages, leurs alertes.</summary>
        internal static void PourLesTests(MagasinSignalements? magasin, Func<DateTime>? horloge = null,
                                          Func<string, PersonnageSignale?>? chercherNom = null, Func<long, PersonnageSignale?>? chercherId = null,
                                          Func<long, IReadOnlyCollection<long>>? persosDe = null, Action<string, long, long>? alerter = null)
        {
            Magasin = magasin;
            _horloge = horloge ?? (() => DateTime.UtcNow);
            _chercherNom = chercherNom ?? PersonnageDuNom;
            _chercherId = chercherId ?? PersonnageDuNumero;
            _persosDe = persosDe ?? PersonnagesDuCompte;
            _alerter = alerter ?? ((texte, compte, perso) => AlertesDuStaff.Alerter("signalement", texte, compte, perso));
        }

        // ─── Envoyer ────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Enregistre un signalement : le personnage visé doit exister et être à un autre compte ; 3 par 24 heures au plus
        /// (réglable), le même joueur une seule fois tant que le premier n'est pas jugé ; les derniers messages du chat
        /// des deux comptes sont copiés avec lui. Le texte rendu est celui que lit le joueur.
        /// </summary>
        public static ResultatSignalement Deposer(DemandeSignalement d, string? langue = "fr")
        {
            if (Magasin is not { } magasin) return ResultatSignalement.Non("signalements", Textes.Ferme(langue));
            if (d.CompteAuteur <= 0) return ResultatSignalement.Non("session", Textes.Ferme(langue));

            string raison = Nettoyer(d.Raison);
            if (raison.Length < RaisonMin) return ResultatSignalement.Non("raison", Textes.RaisonManquante(langue));
            if (raison.Length > RaisonMax) raison = raison[..RaisonMax];

            PersonnageSignale? cible = null;
            try
            {
                cible = d.PersonnageCible > 0 ? _chercherId(d.PersonnageCible) : null;
                if (cible == null && !string.IsNullOrWhiteSpace(d.Cible)) cible = _chercherNom(d.Cible.Trim());
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
            {
                Console.WriteLine($"[Signalements] Recherche du personnage : {ex.Message}");
            }
            if (cible == null) return ResultatSignalement.Non("joueur", Textes.Inconnu(d.Cible, langue));
            if (cible.Compte == d.CompteAuteur) return ResultatSignalement.Non("soi", Textes.Soi(langue));

            DateTime maintenant = _horloge();
            DateTime jour = maintenant.AddHours(-24);
            // Le même joueur une seule fois tant que le premier signalement n'est pas jugé, même plus de 24 h après (DP-44).
            if (magasin.Ouvert(d.CompteAuteur, cible.Compte, DateTime.MinValue) is { } deja)
                return ResultatSignalement.Non("deja", Textes.Deja(cible.Nom, deja.Id, langue));

            int max = (int)Math.Max(1, ReglagesServeur.Entier(ReglagesSignalements.ParJour));
            int envoyes = magasin.EnvoyesDepuis(d.CompteAuteur, jour);
            if (envoyes >= max) return ResultatSignalement.Non("limite", Textes.Limite(max, langue));

            string lieu = LieuSignalement.Tous.Contains(d.Lieu) ? d.Lieu : LieuSignalement.Autre;
            string source = d.Source is SourceSignalement.Site or SourceSignalement.Discord ? d.Source : SourceSignalement.Jeu;
            var messages = Joindre(d.CompteAuteur, cible.Compte, maintenant);
            var s = new Signalement(0, maintenant, source, lieu, d.CompteAuteur, d.PersonnageAuteur, Nettoyer(d.NomAuteur),
                cible.Compte, cible.Personnage, cible.Nom, raison, d.Carte, d.Combat, EtatSignalement.Nouveau, "", "", 0, null, 0);
            long id = magasin.Ajouter(s, messages);
            int restants = Math.Max(0, max - envoyes - 1);

            Console.WriteLine($"[Signalements] n° {id} ({source}, {lieu}) : compte {d.CompteAuteur} signale {cible.Nom} (compte {cible.Compte}), " +
                              $"{messages.Count} message(s) joint(s).");
            if (ReglagesServeur.Booleen(ReglagesSignalements.Alerte))
            {
                string extrait = raison.Length > 140 ? raison[..140] + "…" : raison;
                string qui = s.NomAuteur.Length > 0 ? s.NomAuteur : TextesSignalements.Get("fr", TextesSignalements.AlerteCompte, d.CompteAuteur);
                _alerter(TextesSignalements.Get("fr", TextesSignalements.Alerte, id, NomSource(source), qui, cible.Nom, extrait),
                         d.CompteAuteur, d.PersonnageAuteur);
            }
            return new ResultatSignalement(true, "", Textes.Envoye(id, cible.Nom, messages.Count, restants, langue), id, restants, messages.Count);
        }

        private static string Nettoyer(string? texte)
            => new string((texte ?? "").Where(c => !char.IsControl(c) || c == '\n').ToArray()).Trim();

        public static string NomSource(string source)
            => TextesSignalements.Get("fr", TextesSignalements.NomSource(source is SourceSignalement.Site or SourceSignalement.Discord ? source : SourceSignalement.Jeu));

        /// <summary>
        /// La porte des boutons « Signaler » du mod (DL-05) : fin de combat, clic droit sur un pseudo du chat, joueur croisé
        /// dans le monde. Le mod connaît déjà le personnage visé (<paramref name="personnageCible"/>) : pas de nom à taper.
        /// Contrat (DL-05 l'appelle depuis le handler de son message, le compte et le personnage étant ceux de la session) :
        /// <list type="bullet">
        /// <item><paramref name="lieu"/> : <c>combat</c>, <c>chat</c> ou <c>monde</c> (<see cref="LieuSignalement"/>) ; tout autre lieu est refusé (motif <c>lieu</c>) ;</item>
        /// <item><paramref name="combat"/> : le numéro du combat pour <c>combat</c> (0 sinon) ; <paramref name="carte"/> : la carte du joueur ;</item>
        /// <item>mêmes règles que <c>.signaler</c> : raison de 3 caractères au moins, pas soi-même, une fois par joueur tant que
        /// ce n'est pas jugé, 3 par 24 h (tous moyens), messages du chat joints ; le texte rendu est celui à montrer au joueur.</item>
        /// </list>
        /// </summary>
        public static ResultatSignalement DepuisLeMod(long compte, long personnage, string nomAuteur, long personnageCible, string lieu,
                                                      string raison, long carte = 0, long combat = 0, string? langue = "fr")
        {
            if (lieu is not (LieuSignalement.Combat or LieuSignalement.Chat or LieuSignalement.Monde))
                return ResultatSignalement.Non("lieu", Textes.LieuRefuse(langue));
            if (personnageCible <= 0) return ResultatSignalement.Non("joueur", Textes.Inconnu("", langue));
            return Deposer(new DemandeSignalement(SourceSignalement.Jeu, lieu, compte, personnage, nomAuteur, "", raison, carte,
                lieu == LieuSignalement.Combat ? combat : 0, personnageCible), langue);
        }

        /// <summary>
        /// Les derniers messages des deux comptes (canaux, guilde, groupe, combat…), et leurs messages privés entre eux,
        /// sur les dernières heures réglées ; les plus récents d'abord retenus, rendus dans l'ordre du temps.
        /// </summary>
        internal static List<MessageJoint> Joindre(long auteur, long cible, DateTime maintenant)
        {
            int combien = (int)ReglagesServeur.Entier(ReglagesSignalements.MessagesJoints);
            if (combien <= 0 || ServiceChat.Magasin is not { } chat) return new List<MessageJoint>();
            string depuis = MagasinChat.Date(maintenant.AddHours(-Math.Max(1, ReglagesServeur.Entier(ReglagesSignalements.MessagesHeures))));
            try
            {
                var lignes = new List<LigneChat>();
                foreach (long compte in new[] { auteur, cible })
                    lignes.AddRange(chat.Chercher(new FiltreLignesChat(Prives: false, Compte: compte, Depuis: depuis, Combien: combien)));

                var persosAuteur = _persosDe(auteur);
                var persosCible = _persosDe(cible);
                // Les privés : ceux que chacun a envoyés à l'autre (une recherche par compte qui parle ; celui qui
                // n'a jamais parlé n'est pas retrouvé par ce qu'il a reçu).
                foreach (long compte in new[] { auteur, cible })
                    lignes.AddRange(chat.Chercher(new FiltreLignesChat(Prives: true, Compte: compte, Depuis: depuis, Combien: 200))
                        .Where(l => (l.Compte == auteur && persosCible.Contains(l.Cible)) || (l.Compte == cible && persosAuteur.Contains(l.Cible))));

                return lignes.GroupBy(l => l.N).Select(g => g.First())
                    .OrderByDescending(l => l.N).Take(combien).OrderBy(l => l.N)
                    .Select(l => new MessageJoint(l.N, l.Quand, l.Compte, l.Nom, l.Canal, l.Texte, l.CibleNom, l.Etat))
                    .ToList();
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
            {
                // Un journal du chat illisible n'empêche pas de signaler : le staff le verra sans messages.
                Console.WriteLine($"[Signalements] Messages du chat non joints : {ex.Message}");
                return new List<MessageJoint>();
            }
        }

        // ─── Score de fiabilité ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Le score de fiabilité, en % (S5.68), des deux côtés, à partir des seuls jugements du staff :
        /// <list type="bullet">
        /// <item>celui qui signale : sur ses signalements jugés, la part de fondés ; un abusif pèse comme deux non fondés ;</item>
        /// <item>celui qui est signalé : sur les signalements jugés contre lui, la part de fondés.</item>
        /// </list>
        /// On part de 50 % (un fondé et un non fondé « fictifs ») : un seul jugement ne fait pas basculer le score.
        /// </summary>
        public static int Score(BilanSignalements b, bool commeAuteur)
        {
            double fondes = b.Fondes + 1;
            double total = b.Fondes + b.NonFondes + (commeAuteur ? 2 * b.Abusifs : b.Abusifs) + 2;
            return (int)Math.Round(100 * fondes / total, MidpointRounding.AwayFromZero);
        }

        /// <summary>Ce que le panel montre d'un compte, comme auteur ou comme cible.</summary>
        public static object Fiabilite(long compte, bool commeAuteur)
        {
            if (Magasin is not { } magasin || compte <= 0) return new { compte, juges = 0, score = (int?)null, recul = false };
            var b = magasin.Bilan(compte, commeAuteur);
            int recul = (int)Math.Max(1, ReglagesServeur.Entier(ReglagesSignalements.ReculMinimum));
            bool assez = b.Juges >= recul;
            int score = Score(b, commeAuteur);
            bool peuFiable = commeAuteur && assez && score < ReglagesServeur.Entier(ReglagesSignalements.SeuilPeuFiable);
            int signaleurs = commeAuteur ? 0 : magasin.SignaleursDistincts(compte, _horloge().AddDays(-30));
            return new
            {
                compte,
                fondes = b.Fondes,
                nonFondes = b.NonFondes,
                abusifs = b.Abusifs,
                enAttente = b.EnAttente,
                juges = b.Juges,
                score = assez ? score : (int?)null,
                recul = assez,
                peuFiable,
                signaleurs30j = signaleurs,
            };
        }

        // ─── Juger ──────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Le jugement du staff, une seule fois : fondé, non fondé ou abusif. Fondé, il peut poser une sanction dans le
        /// même geste (le type de l'échelle, souvent la marche que propose le barème) : si elle est refusée, rien n'est jugé.
        /// </summary>
        public static ResultatJugement Juger(long id, string decision, string note, long staff, string nomStaff, string typeSanction = "", string motifSanction = "")
        {
            if (Magasin is not { } magasin) return new ResultatJugement(false, "signalements", TextesSignalements.Get("fr", TextesSignalements.JugerFerme));
            var s = magasin.Lire(id);
            if (s == null) return new ResultatJugement(false, "signalement", TextesSignalements.Get("fr", TextesSignalements.JugerAbsent));
            if (s.Traite) return new ResultatJugement(false, "deja", TextesSignalements.Get("fr", TextesSignalements.JugerDeja, EtatSignalement.Nom(s.Etat).ToLowerInvariant(), s.TraitePar));
            decision = (decision ?? "").Trim();
            if (!EtatSignalement.Decisions.Contains(decision)) return new ResultatJugement(false, "decision", TextesSignalements.Get("fr", TextesSignalements.JugerDecision));
            note = (note ?? "").Trim();
            if (note.Length > 1000) note = note[..1000];
            typeSanction = (typeSanction ?? "").Trim();

            Sanction? sanction = null;
            if (typeSanction.Length > 0)
            {
                if (decision != EtatSignalement.Fonde)
                    return new ResultatJugement(false, "decision", TextesSignalements.Get("fr", TextesSignalements.JugerSeulFonde));
                string motif = (motifSanction ?? "").Trim();
                // Par défaut, un motif neutre : le texte de celui qui signale n'est jamais montré au joueur sanctionné (DP-44).
                if (motif.Length == 0) motif = TextesSignalements.Get("fr", TextesSignalements.MotifParDefaut, id);
                if (motif.Length > 500) motif = motif[..499] + "…";
                var r = ServiceSanctions.Appliquer(new DemandeSanction(s.CompteCible, typeSanction, motif, staff, nomStaff, s.Combat, s.PersonnageCible));
                if (!r.Ok) return new ResultatJugement(false, r.Motif, r.Message);
                sanction = r.Sanction;
            }

            if (!magasin.Juger(id, decision, note, nomStaff, staff, _horloge(), sanction?.Id ?? 0))
            {
                // Jugé entre-temps par un autre membre du staff : la sanction posée reste (elle se lève dans le panel), le dire.
                var autre = magasin.Lire(id);
                if (sanction != null) magasin.RelierSanction(id, sanction.Id);
                return new ResultatJugement(false, "deja",
                    TextesSignalements.Get("fr", TextesSignalements.JugerConcurrent, autre?.TraitePar ?? "")
                    + (sanction != null ? TextesSignalements.Get("fr", TextesSignalements.JugerSanctionQuandMeme, sanction.Id) : ""));
            }
            Console.WriteLine($"[Signalements] n° {id} jugé {decision} par {nomStaff}" + (sanction != null ? $", sanction n° {sanction.Id} ({typeSanction})." : "."));
            return new ResultatJugement(true, "", "", magasin.Lire(id), sanction);
        }

        // ─── Vues ───────────────────────────────────────────────────────────────────────────

        /// <summary>Une ligne de la liste du panel, avec la fiabilité des deux côtés.</summary>
        public static object Vue(Signalement s, MagasinSignalements magasin) => new
        {
            id = s.Id,
            quand = s.Quand,
            source = s.Source,
            lieu = s.Lieu,
            nomLieu = LieuSignalement.Nom(s.Lieu),
            auteur = new { compte = s.CompteAuteur, personnage = s.PersonnageAuteur, nom = s.NomAuteur, fiabilite = Fiabilite(s.CompteAuteur, true) },
            cible = new { compte = s.CompteCible, personnage = s.PersonnageCible, nom = s.NomCible, fiabilite = Fiabilite(s.CompteCible, false) },
            raison = s.Raison,
            carte = s.Carte,
            combat = s.Combat,
            etat = s.Etat,
            nomEtat = EtatSignalement.Nom(s.Etat),
            note = s.Note,
            traitePar = s.TraitePar,
            traiteLe = s.TraiteLe,
            sanction = s.Sanction,
            messages = magasin.CompterMessages(s.Id),
        };

        /// <summary>Ce que le joueur lit de ses signalements : jamais le jugement en détail, ni la sanction, ni la note du staff.</summary>
        public static object PourLeJoueur(long compte)
        {
            if (Magasin is not { } magasin) return new { ouvert = false, signalements = Array.Empty<object>(), restants = 0, parJour = 0 };
            int max = (int)Math.Max(1, ReglagesServeur.Entier(ReglagesSignalements.ParJour));
            int envoyes = magasin.EnvoyesDepuis(compte, _horloge().AddHours(-24));
            return new
            {
                ouvert = true,
                parJour = max,
                restants = Math.Max(0, max - envoyes),
                signalements = magasin.DeLAuteur(compte, 50).Select(s => new
                {
                    id = s.Id,
                    quand = s.Quand,
                    cible = s.NomCible,
                    raison = s.Raison,
                    source = s.Source,
                    etat = s.Etat == EtatSignalement.Nouveau ? "recu" : s.Etat == EtatSignalement.Fonde ? "retenu" : "non_retenu",
                }).ToList(),
            };
        }

        // ─── Le monde ───────────────────────────────────────────────────────────────────────

        private static PersonnageSignale? PersonnageDuNom(string nom)
        {
            if (string.IsNullOrWhiteSpace(nom) || nom.Length > 40) return null;
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, AccountId, Name FROM Characters WHERE Name = $n COLLATE NOCASE LIMIT 1;";
            q.Parameters.AddWithValue("$n", nom.Trim());
            using var r = q.ExecuteReader();
            return r.Read() ? new PersonnageSignale(r.GetInt64(0), r.GetInt64(1), r.GetString(2)) : null;
        }

        private static PersonnageSignale? PersonnageDuNumero(long id)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, AccountId, Name FROM Characters WHERE Id = $i LIMIT 1;";
            q.Parameters.AddWithValue("$i", id);
            using var r = q.ExecuteReader();
            return r.Read() ? new PersonnageSignale(r.GetInt64(0), r.GetInt64(1), r.GetString(2)) : null;
        }

        private static IReadOnlyCollection<long> PersonnagesDuCompte(long compte)
        {
            try { return DatabaseManager.GetCharactersByAccountId(compte).Select(p => p.Id).ToHashSet(); }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException) { return Array.Empty<long>(); }
        }

        // ─── Ce que lit le joueur ───────────────────────────────────────────────────────────

        /// <summary>
        /// Les textes du joueur, dans les trois langues du serveur, au vouvoiement comme les autres : lus dans
        /// <c>datos	extes_signalements.json</c> (<see cref="TextesSignalements"/>), avec une phrase de repli dans le code.
        /// </summary>
        public static class Textes
        {
            public static string Usage(string? langue) => TextesSignalements.Get(langue, TextesSignalements.Usage);
            public static string Ferme(string? langue) => TextesSignalements.Get(langue, TextesSignalements.Ferme);
            public static string RaisonManquante(string? langue) => TextesSignalements.Get(langue, TextesSignalements.RaisonManquante);
            public static string Inconnu(string? nom, string? langue) => TextesSignalements.Get(langue, TextesSignalements.Inconnu, nom ?? "");
            public static string Soi(string? langue) => TextesSignalements.Get(langue, TextesSignalements.Soi);
            public static string Deja(string nom, long id, string? langue) => TextesSignalements.Get(langue, TextesSignalements.Deja, nom, id);
            public static string Limite(int max, string? langue) => TextesSignalements.Get(langue, TextesSignalements.Limite, max);
            public static string Envoye(long id, string nom, int messages, int restants, string? langue)
                => TextesSignalements.Get(langue, TextesSignalements.Envoye, id, nom, messages, restants);
            public static string LieuRefuse(string? langue) => TextesSignalements.Get(langue, TextesSignalements.LieuRefuse);
        }
    }
}
