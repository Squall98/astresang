using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Admin.JournauxDuServeur;
using Astresang.Server.Admin.SignalementsDuJeu;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.ModerationIA
{
    /// <summary>Ce que le moteur de l'IA renvoie pour un message (<c>POST /ia/v1/decision</c>).</summary>
    public sealed record DemandeDecisionIA(long Message, string Statut, string Categorie, double Confiance, int Minutes, string Motif,
                                           string Modele, string Raison);

    public sealed record ResultatIA(bool Ok, string Motif, string Message, DecisionIA? Decision = null, IReadOnlyList<string>? Faits = null)
    {
        public static ResultatIA Non(string motif, string cle, params object[] v) => new(false, motif, TextesModerationIA.Get("fr", cle, v));
    }

    /// <summary>
    /// La MJ-IA côté serveur (étape D4-24, décisions RF.21, S7.26, S7.33, S7.35, S7.36) : ce que le serveur donne à l'IA, et ce qu'il
    /// fait de ses décisions, seulement avec ce qui existe déjà : le muet et le gel de <see cref="Restrictions"/>, les alertes du staff,
    /// et des gestes Discord que le bot applique (supprimer, exclure, lever). <b>Jamais de bannissement</b> : aucune action ne le permet.
    /// <list type="bullet">
    /// <item>Lecture (S7.26) : les lignes publiques du chat que le filtre classique a trouvées douteuses (états réglés) ou qui
    /// contiennent un mot douteux ; les messages joints à un signalement (privés compris) ; les messages douteux de Discord
    /// envoyés par le bot. Un message privé non signalé n'est jamais lu.</item>
    /// <item>Niveau : recalculé ici depuis la catégorie, avec les niveaux du panel ; actions : celles du panel pour ce niveau.</item>
    /// <item>Chacun chez soi (S7.35) : faute en jeu = bloqué en jeu, faute sur Discord = bloqué sur Discord ; au niveau 3, les deux
    /// si le compte est lié.</item>
    /// <item>Pas de levée automatique (S7.36) : une mise en attente ou un gel tient jusqu'à ce que le staff lève (page « Décisions de l'IA »).</item>
    /// </list>
    /// </summary>
    public static class ModerationApi
    {
        public const string SujetAlerte = "mjia.alerte";
        public const string SujetUrgent = "mjia.urgent";
        public const string Nom = "MJ-IA";
        public const int EssaisDiscord = 3;
        public const int TexteMax = 1000;

        public static readonly string[] ActionsPermises = { "masquer", "muet", "mise_en_attente", "gel_compte", "alerte_staff", "alerte_urgente" };
        public static readonly string[] Statuts = { "decide", "rien", "incertain", "plafond", "modele_absent", "erreur", "ignore" };

        private static MagasinModerationIA? _magasin;
        private static readonly object VerrouDécisions = new();
        private static Func<DateTime> _horloge = () => DateTime.UtcNow;
        private static Action<string, string, long, long> _alerter = (s, t, c, p) => AlertesDuStaff.Alerter(s, t, c, p);
        private static Func<long, string?> _discordDuCompte = c => ModuleDiscord.Liens?.Discord(c);
        private static Func<string, long> _compteDuDiscord = d => ModuleDiscord.Liens?.Compte(d) ?? 0;
        private static Func<string?> _cheminChat = () => ServiceChat.Magasin?.Chemin;
        private static Func<IReadOnlyList<Signalement>> _signalements = () => ServiceSignalements.Magasin?.Derniers(200) ?? new List<Signalement>();
        private static Func<long, IReadOnlyList<MessageJoint>> _joints = s => ServiceSignalements.Magasin?.Messages(s) ?? new List<MessageJoint>();

        public static MagasinModerationIA? Magasin => _magasin;

        internal static void Brancher(MagasinModerationIA? magasin) => _magasin = magasin;

        internal static void PourLesTests(MagasinModerationIA? magasin, Func<DateTime>? horloge = null,
                                          Action<string, string, long, long>? alerter = null, Func<long, string?>? discordDuCompte = null,
                                          Func<string, long>? compteDuDiscord = null, Func<string?>? cheminChat = null,
                                          Func<IReadOnlyList<Signalement>>? signalements = null,
                                          Func<long, IReadOnlyList<MessageJoint>>? joints = null)
        {
            _magasin = magasin;
            _horloge = horloge ?? (() => DateTime.UtcNow);
            _alerter = alerter ?? ((s, t, c, p) => AlertesDuStaff.Alerter(s, t, c, p));
            _discordDuCompte = discordDuCompte ?? (c => ModuleDiscord.Liens?.Discord(c));
            _compteDuDiscord = compteDuDiscord ?? (d => ModuleDiscord.Liens?.Compte(d) ?? 0);
            _cheminChat = cheminChat ?? (() => ServiceChat.Magasin?.Chemin);
            _signalements = signalements ?? (() => ServiceSignalements.Magasin?.Derniers(200) ?? new List<Signalement>());
            _joints = joints ?? (s => ServiceSignalements.Magasin?.Messages(s) ?? new List<MessageJoint>());
        }

        internal static DateTime Maintenant => _horloge();

        // ─── Ce que lit l'IA ────────────────────────────────────────────────────────────────

        private static readonly Regex Telephone = new(@"\b0[1-9](?:[ .-]?\d\d){4}\b|\+\d{2}[ .-]?\d(?:[ .-]?\d\d){4}", RegexOptions.Compiled);

        /// <summary>Minuscules, sans accents : la forme où l'on cherche les mots douteux.</summary>
        internal static string Replier(string? texte)
        {
            var d = (texte ?? "").Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString().Replace('’', '\'');
        }

        /// <summary>Une ligne que le filtre a laissé passer est douteuse si elle a un mot douteux ou un numéro de téléphone.</summary>
        internal static bool Douteuse(string texte, IReadOnlyCollection<string> mots)
        {
            string t = Replier(texte);
            return Telephone.IsMatch(t) || mots.Any(m => m.Length > 0 && t.Contains(m, StringComparison.Ordinal));
        }

        /// <summary>
        /// Met dans la file ce qui est nouveau depuis le dernier tour : lignes douteuses du chat public, messages des signalements.
        /// Au tout premier tour, la lecture part de maintenant (rien de l'historique n'est jugé après coup).
        /// </summary>
        public static int Remplir()
        {
            if (_magasin is not { } magasin) return 0;
            int ajoutes = 0;
            DateTime maintenant = _horloge();
            try { ajoutes += RemplirDuChat(magasin, maintenant); }
            catch (Exception ex) { Console.WriteLine($"[MJ-IA] Lecture du chat : {ex.GetType().Name} {ex.Message}"); }
            if (ReglagesModerationIA.Oui(ReglagesModerationIA.PrivesSignales, true))
            {
                try { ajoutes += RemplirDesSignalements(magasin, maintenant); }
                catch (Exception ex) { Console.WriteLine($"[MJ-IA] Lecture des signalements : {ex.GetType().Name} {ex.Message}"); }
            }
            return ajoutes;
        }

        private static int RemplirDuChat(MagasinModerationIA magasin, DateTime maintenant)
        {
            string? chemin = _cheminChat();
            if (string.IsNullOrEmpty(chemin) || !System.IO.File.Exists(chemin)) return 0;
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = chemin, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            long curseur = magasin.Curseur("chat");
            if (curseur < 0)
            {
                using var max = c.CreateCommand();
                max.CommandText = "SELECT COALESCE(MAX(N), 0) FROM Messages;";
                magasin.Curseur("chat", (long)max.ExecuteScalar()!);
                return 0;
            }
            var etats = ReglagesModerationIA.Etats();
            var mots = ReglagesModerationIA.Mots();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT N, Compte, Personnage, Nom, Canal, Texte, Etat FROM Messages WHERE N > $n ORDER BY N LIMIT 500;";
            q.Parameters.AddWithValue("$n", curseur);
            int ajoutes = 0;
            long dernier = curseur;
            using var l = q.ExecuteReader();
            while (l.Read())
            {
                long n = l.GetInt64(0);
                dernier = n;
                int canal = l.GetInt32(4);
                if (canal == CanauxChat.Prive) continue;   // un message privé n'est lu que signalé (S7.26)
                string texte = l.GetString(5), etat = l.GetString(6);
                bool douteuse = etats.Contains(etat) || (etat == EtatMessage.Envoye && Douteuse(texte, mots));
                if (!douteuse) continue;
                var m = new MessageIA(0, "", "jeu", "chat:" + n, l.GetInt64(1), l.GetInt64(2), l.GetString(3), "", "", "", canal, false, false,
                    Couper(texte), etat == EtatMessage.Envoye ? "douteux" : etat, "fr", EtatFileIA.Attente);
                if (magasin.Ajouter(m, maintenant) > 0) ajoutes++;
            }
            magasin.Curseur("chat", dernier);
            return ajoutes;
        }

        private static int RemplirDesSignalements(MagasinModerationIA magasin, DateTime maintenant)
        {
            long curseur = magasin.Curseur("signalements");
            var tous = _signalements().OrderBy(s => s.Id).ToList();
            if (curseur < 0)
            {
                magasin.Curseur("signalements", tous.Count > 0 ? tous[^1].Id : 0);
                return 0;
            }
            int ajoutes = 0;
            long dernier = curseur;
            foreach (var s in tous.Where(s => s.Id > curseur))
            {
                dernier = s.Id;
                foreach (var j in _joints(s.Id).Where(j => j.Compte == s.CompteCible && j.Compte > 0))
                {
                    var m = new MessageIA(0, "", "signalement", "chat:" + j.N, j.Compte, s.PersonnageCible, j.Nom, "", "", "", j.Canal, j.Prive, true,
                        Couper(j.Texte), "signale", "fr", EtatFileIA.Attente);
                    if (magasin.Ajouter(m, maintenant) > 0) ajoutes++;
                }
            }
            magasin.Curseur("signalements", dernier);
            return ajoutes;
        }

        /// <summary>Un message douteux de Discord envoyé par le bot (salon public). 0 si l'IA est éteinte ou s'il y est déjà.</summary>
        public static long DepuisDiscord(string discordId, string pseudo, string salon, string messageDiscord, string texte, string langue)
        {
            if (_magasin is not { } magasin || !ReglagesModerationIA.EstActive()) return 0;
            if (string.IsNullOrWhiteSpace(discordId) || string.IsNullOrWhiteSpace(texte) || string.IsNullOrWhiteSpace(messageDiscord)) return 0;
            long compte = 0;
            try { compte = _compteDuDiscord(discordId); } catch (Exception) { }
            var m = new MessageIA(0, "", "discord", "discord:" + messageDiscord, compte, 0, pseudo, discordId, salon, messageDiscord, 0, false, false,
                Couper(texte), "douteux", string.IsNullOrWhiteSpace(langue) ? "fr" : langue, EtatFileIA.Attente);
            return magasin.Ajouter(m, _horloge());
        }

        private static string Couper(string? t)
        {
            var s = (t ?? "").Trim();
            return s.Length > TexteMax ? s[..TexteMax] : s;
        }

        // ─── Ce que fait le serveur d'une décision ──────────────────────────────────────────

        public static int NiveauDe(string categorie)
        {
            int n = 0;
            foreach (var (cle, cats) in ReglagesModerationIA.Niveaux())
                if (int.TryParse(cle, out int v) && v is >= 1 and <= 3 && cats.Contains(categorie)) n = Math.Max(n, v);
            return n;
        }

        /// <summary>Les actions d'un niveau d'après le panel, sans rien hors de la liste fermée (jamais de ban).</summary>
        public static List<string> ActionsDe(int niveau)
        {
            if (niveau <= 0) return new List<string>();
            var voulues = ReglagesModerationIA.Actions().TryGetValue(niveau.ToString(CultureInfo.InvariantCulture), out var l) ? l : new List<string>();
            var r = voulues.Where(a => ActionsPermises.Contains(a)).Distinct().ToList();
            if (niveau >= 2 && !r.Contains("mise_en_attente")) r.Add("mise_en_attente");
            if (niveau == 3 && !r.Contains("gel_compte")) r.Add("gel_compte");
            return r;
        }

        public static ResultatIA Recevoir(DemandeDecisionIA d)
        {
            if (_magasin is not { } magasin) return ResultatIA.Non("fermee", TextesModerationIA.Fermee);
            if (!ReglagesModerationIA.EstActive()) return ResultatIA.Non("eteinte", TextesModerationIA.Eteinte);
            if (magasin.Message(d.Message) is not { } m) return ResultatIA.Non("message", TextesModerationIA.MessageIntrouvable);
            if (m.Etat == EtatFileIA.Decide) return ResultatIA.Non("deja", TextesModerationIA.DejaDecide);

            string statut = Statuts.Contains((d.Statut ?? "").Trim().ToLowerInvariant()) ? d.Statut!.Trim().ToLowerInvariant() : "erreur";
            string categorie = Court(d.Categorie, 40).ToLowerInvariant();
            int niveau = 0;
            List<string> actions = new();
            int minutes = 0;
            if (statut == "decide")
            {
                niveau = NiveauDe(categorie);
                if (niveau == 0) statut = "rien";
                else
                {
                    actions = ActionsDe(niveau);
                    if (actions.Contains("muet"))
                    {
                        int min = Math.Max(1, ReglagesModerationIA.Nombre(ReglagesModerationIA.MuetMin, 10));
                        int max = Math.Max(min, ReglagesModerationIA.Nombre(ReglagesModerationIA.MuetMax, 60));
                        minutes = Math.Clamp(d.Minutes <= 0 ? min : d.Minutes, min, max);
                    }
                }
            }
            string motif = Court(d.Motif, 300);
            if (motif.Length < 3 && niveau > 0) motif = $"{Nom}, niveau {niveau} : {categorie}.";

            var maintenant = _horloge();
            var dec = new DecisionIA(0, MagasinModerationIA.Date(maintenant), m.Id, m.Source, m.Compte, m.DiscordId, m.Nom, m.Texte, m.Prive, niveau,
                categorie.Length > 0 ? categorie : "aucune", Math.Round(Math.Clamp(d.Confiance, 0, 1), 3), string.Join(",", actions), minutes, motif,
                Court(d.Modele, 60), statut, Court(d.Raison, 300), "", "", "", "", "", "", "");
            long id;
            List<string> faits;
            lock (VerrouDécisions)
            {
                id = magasin.AjouterDecision(dec);
                if (id == 0) return ResultatIA.Non("deja", TextesModerationIA.DejaDecide);
                dec = dec with { Id = id };
                faits = niveau > 0 ? Appliquer(magasin, dec, m) : new List<string>();
                magasin.Appliquees(id, string.Join(" ; ", faits));
            }
            ActivityJournal.Current.Write("mjia.decision", m.Compte, m.Personnage,
                new { decision = id, niveau, categorie, statut, source = m.Source, faits });
            if (niveau > 0)
                Console.WriteLine($"[MJ-IA] Décision n° {id} : niveau {niveau} ({categorie}) pour {Qui(m)} : {string.Join(" ; ", faits)}.");
            return new ResultatIA(true, "", TextesModerationIA.Get("fr", TextesModerationIA.Enregistree, id, niveau), magasin.Decision(id), faits);
        }

        private static string Qui(MessageIA m) => m.Compte > 0 ? $"le compte {m.Compte} ({m.Nom})" : $"Discord {m.DiscordId} ({m.Nom})";

        private static List<string> Appliquer(MagasinModerationIA magasin, DecisionIA d, MessageIA m)
        {
            var faits = new List<string>();
            var acts = d.Actions.Split(',', StringSplitOptions.RemoveEmptyEntries);
            string source = Restrictions.SourceDecision(d.Id);
            DateTime maintenant = _horloge();
            bool enJeu = m.Source is "jeu" or "signalement";
            bool deuxCotes = d.Niveau == 3 && ReglagesModerationIA.Oui(ReglagesModerationIA.DeuxCotesNiveau3, true);
            bool agirJeu = (enJeu || deuxCotes) && m.Compte > 0;
            string? discord = enJeu ? (deuxCotes ? SansErreur(() => _discordDuCompte(m.Compte)) : null) : m.DiscordId;
            bool agirDiscord = !string.IsNullOrEmpty(discord);
            bool attente = acts.Contains("mise_en_attente");

            foreach (var a in acts)
            {
                switch (a)
                {
                    case "masquer":
                        if (enJeu) faits.Add(TextesModerationIA.Get("fr", m.EtatFiltre is "douteux" or "signale" ? TextesModerationIA.DejaParti : TextesModerationIA.MasqueDejaFait));
                        else if (!string.IsNullOrEmpty(m.MessageDiscord))
                        {
                            magasin.AjouterTache(new TacheDiscordIA(0, d.Id, GenreTacheIA.Supprimer, m.DiscordId, m.Salon, m.MessageDiscord, 0, d.Motif, "", 0, ""), maintenant);
                            faits.Add("Discord : message à supprimer");
                        }
                        break;
                    case "muet" when !attente:
                        if (agirJeu && Poser(m.Compte, GenreRestriction.Muet, TimeSpan.FromMinutes(d.Minutes), d.Motif, source))
                            faits.Add($"jeu : muet {d.Minutes} min");
                        if (agirDiscord && !enJeu) Exclure(magasin, d, discord!, d.Minutes, maintenant, faits);
                        break;
                    case "mise_en_attente":
                        if (agirJeu && Poser(m.Compte, GenreRestriction.Muet, null, d.Motif, source))
                            faits.Add("jeu : mis en attente (muet partout, sans durée)");
                        if (agirDiscord)
                            Exclure(magasin, d, discord!, ReglagesModerationIA.Nombre(ReglagesModerationIA.DiscordAttenteMinutes, 40320), maintenant, faits);
                        break;
                    case "gel_compte":
                        if (agirJeu && Poser(m.Compte, GenreRestriction.CompteGele, null, d.Motif, source))
                            faits.Add("jeu : compte gelé");
                        break;
                    case "alerte_staff":
                        _alerter(SujetAlerte, TextesModerationIA.Get("fr", TextesModerationIA.AlerteGrave, d.Niveau, d.Categorie, Qui(m), Extrait(m.Texte, m.Prive), d.Id),
                            m.Compte, m.Personnage);
                        faits.Add("alerte au staff");
                        break;
                    case "alerte_urgente":
                        _alerter(SujetUrgent, TextesModerationIA.Get("fr", TextesModerationIA.AlerteUrgente, d.Categorie, Qui(m), Extrait(m.Texte, m.Prive), d.Id),
                            m.Compte, m.Personnage);
                        faits.Add("alerte urgente au staff");
                        break;
                }
            }
            if (deuxCotes && enJeu && !agirDiscord) faits.Add("Discord : " + TextesModerationIA.Get("fr", TextesModerationIA.DiscordAbsent));
            return faits;
        }

        /// <summary>L'extrait d'une alerte : jamais le texte d'un message privé (le staff le lit dans le panel, avec son droit).</summary>
        private static string Extrait(string texte, bool prive) => prive ? "(message privé signalé)" : (texte.Length > 140 ? texte[..140] + "…" : texte);

        private static void Exclure(MagasinModerationIA magasin, DecisionIA d, string discord, int minutes, DateTime maintenant, List<string> faits)
        {
            int m = Math.Clamp(minutes, 1, ServiceSanctionsDiscord.ExclusionMaxDiscord);
            // Le motif tel quel : le bot y ajoute lui-même « MJ-IA d'Astresang : » (ia.json › raison_exclusion).
            magasin.AjouterTache(new TacheDiscordIA(0, d.Id, GenreTacheIA.Exclure, discord, "", "", m, d.Motif, "", 0, ""), maintenant);
            faits.Add($"Discord : exclusion {m} min");
        }

        private static bool Poser(long compte, GenreRestriction genre, TimeSpan? duree, string motif, string source)
        {
            if (Restrictions.Actuel is not { } r) return false;
            try
            {
                r.Poser(compte, genre, duree, motif, source);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MJ-IA] Restriction {genre} sur le compte {compte} impossible : {ex.Message}");
                return false;
            }
        }

        private static string? SansErreur(Func<string?> lire)
        {
            try { return lire(); }
            catch (Exception) { return null; }
        }

        // ─── Ce que fait le staff (pas de levée automatique, S7.36) ─────────────────────────

        /// <summary>Lève ce qu'une décision a posé : muet ou attente, gel, exclusion Discord.</summary>
        public static ResultatIA Lever(long id, string par, string motif)
        {
            lock (VerrouDécisions) return LeverDecision(id, par, motif);
        }

        private static IEnumerable<Restriction> RestrictionsAppliquees(DecisionIA d)
        {
            var faits = d.Appliquees.Split(" ; ", StringSplitOptions.RemoveEmptyEntries);
            var debut = Restrictions.LireDate(d.Quand);
            var source = Restrictions.SourceDecision(d.Id);
            if (faits.Any(f => f.StartsWith("jeu : mis en attente", StringComparison.Ordinal)))
                yield return new Restriction(0, d.Compte, GenreRestriction.Muet, debut, null, d.Motif, source);
            else if (faits.Any(f => f.StartsWith("jeu : muet ", StringComparison.Ordinal)))
                yield return new Restriction(0, d.Compte, GenreRestriction.Muet, debut, debut.AddMinutes(d.Minutes), d.Motif, source);
            if (faits.Contains("jeu : compte gelé"))
                yield return new Restriction(0, d.Compte, GenreRestriction.CompteGele, debut, null, d.Motif, source);
        }

        private static ResultatIA LeverDecision(long id, string par, string motif)
        {
            if (_magasin is not { } magasin) return ResultatIA.Non("fermee", TextesModerationIA.Fermee);
            if (magasin.Decision(id) is not { } d) return ResultatIA.Non("decision", TextesModerationIA.DecisionIntrouvable);
            if (d.LeveeLe.Length > 0) return ResultatIA.Non("deja", TextesModerationIA.DejaLevee);
            var faits = new List<string>();
            long compte = d.Compte;
            if (compte > 0)
            {
                var attendues = magasin.NonLevees(compte).SelectMany(RestrictionsAppliquees).ToList();
                try
                {
                    if (Restrictions.Actuel is { } r)
                    {
                        var ambigue = r.ReconcilierEtLever(compte, Restrictions.SourceDecision(id), attendues, par, out var levees);
                        if (ambigue != null)
                            return ResultatIA.Non("restriction-ambigue", TextesModerationIA.RestrictionAmbigue, compte, ambigue.Source, ambigue.Genre);
                        if (levees.Contains(GenreRestriction.Muet)) faits.Add("jeu : muet levé");
                        if (levees.Contains(GenreRestriction.CompteGele)) faits.Add("jeu : gel levé");
                    }
                    else if (attendues.Count > 0)
                        return ResultatIA.Non("restriction-indisponible", TextesModerationIA.RestrictionIndisponible);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MJ-IA] Levée sur le compte {compte} : {ex.GetType().Name}");
                    return ResultatIA.Non("restriction-indisponible", TextesModerationIA.RestrictionIndisponible);
                }
            }
            DateTime maintenant = _horloge();
            var taches = magasin.TachesDe(id);
            var leviers = taches.Where(t => t.Genre == GenreTacheIA.Lever).Select(t => t.DiscordId).ToHashSet();
            foreach (var t in taches.Where(t => t.Genre == GenreTacheIA.Exclure && t.Etat != "echec").Select(t => t.DiscordId).Distinct())
            {
                if (leviers.Contains(t)) continue;
                magasin.AjouterTache(new TacheDiscordIA(0, id, GenreTacheIA.Lever, t, "", "", 0,
                    TextesModerationIA.Get("fr", TextesModerationIA.MotifLevee, id), "", 0, ""), maintenant);
                faits.Add("Discord : exclusion à lever");
            }
            magasin.Lever(id, par, maintenant);
            ActivityJournal.Current.Write("mjia.levee", compte, 0, new { decision = id, par, motif, faits });
            return new ResultatIA(true, "", TextesModerationIA.Get("fr", TextesModerationIA.Levee, id), magasin.Decision(id), faits);
        }

        /// <summary>« Elle avait raison » ou « elle s'est trompée » (la page « Décisions de l'IA ») ; une erreur lève aussi ce qui a été posé.</summary>
        public static ResultatIA Juger(long id, string verdict, string par, string note)
        {
            lock (VerrouDécisions) return JugerDecision(id, verdict, par, note);
        }

        private static ResultatIA JugerDecision(long id, string verdict, string par, string note)
        {
            if (_magasin is not { } magasin) return ResultatIA.Non("fermee", TextesModerationIA.Fermee);
            if (magasin.Decision(id) is not { } d) return ResultatIA.Non("decision", TextesModerationIA.DecisionIntrouvable);
            string v = (verdict ?? "").Trim().ToLowerInvariant();
            if (v != "raison" && v != "erreur") return ResultatIA.Non("verdict", TextesModerationIA.VerdictInconnu);
            if (!magasin.Juger(id, v, par, Court(note, 500), _horloge())) return ResultatIA.Non("deja", TextesModerationIA.DejaDecide);
            var faits = new List<string>();
            if (v == "erreur" && d.Niveau > 0 && d.LeveeLe.Length == 0)
            {
                var l = LeverDecision(id, par, "erreur de l'IA");
                if (!l.Ok) return l;
                if (l.Faits != null) faits.AddRange(l.Faits);
            }
            ActivityJournal.Current.Write("mjia.verdict", d.Compte, 0, new { decision = id, verdict = v, par });
            return new ResultatIA(true, "", TextesModerationIA.Get("fr", TextesModerationIA.Jugee, id), magasin.Decision(id), faits);
        }

        internal static string Court(string? s, int max)
        {
            var t = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            return t.Length > max ? t[..max] : t;
        }
    }
}
