using System;
using System.Collections.Concurrent;
using System.Linq;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournauxDuServeur;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ChatDuJeu
{
    /// <summary>Qui parle, où, et pour dire quoi.</summary>
    /// <param name="Cible">Pour un message privé : le personnage visé (0 s'il n'est pas connecté).</param>
    public sealed record MessageChat(long Compte, long Personnage, string Nom, int Canal, string Texte, string Langue = "fr",
                                     long Carte = 0, long Cible = 0, string CibleNom = "");

    /// <summary>La réponse : envoyer (peut-être masqué), ou non, avec le mot à dire au joueur.</summary>
    /// <param name="Texte">Ce qui part, filtre passé.</param>
    /// <param name="AuJoueur">Ce qu'on dit à celui qui parle ; vide : rien.</param>
    public sealed record VerdictChat(bool Passe, string Texte, string Etat, string AuJoueur)
    {
        public static VerdictChat Refus(string etat, string auJoueur) => new(false, "", etat, auJoueur);
    }

    /// <summary>
    /// Le seul endroit qui décide si une ligne de chat part (canaux et messages privés) :
    /// 1. ce qui pèse sur le compte (muet, compte gelé : <see cref="Restrictions"/>) [S7.35] ;
    /// 2. l'anti-flood, qui rend muet pour une durée qui monte [C6] ;
    /// 3. les liens, tous bloqués sauf la liste blanche [C7] ;
    /// 4. le filtre de mots, toujours actif [S7.26] ;
    /// puis la ligne va au journal du chat, et une ligne publique à la copie Discord (jamais un privé).
    /// </summary>
    public static class ServiceChat
    {
        public const string SourceFlood = "chat.antiflood";
        public const string DroitLienLibre = "annonces.diffuser";

        public static MagasinChat? Magasin { get; private set; }
        public static CopieDiscordChat? Copie { get; private set; }

        private static readonly CompteurFlood Compteur = new();
        private static readonly ConcurrentDictionary<(long, string), DateTime> DernieresAlertes = new();

        private static Func<DateTime> _horloge = () => DateTime.UtcNow;
        private static Func<long, string, bool> _a = Autorisations.A;
        private static Action<string, string, long, long> _alerter = (s, t, c, p) => AlertesDuStaff.Alerter(s, t, c, p);

        internal static void Brancher(MagasinChat? magasin, CopieDiscordChat? copie)
        {
            Magasin = magasin;
            Copie = copie;
        }

        internal static void PourLesTests(Func<DateTime>? horloge = null, Func<long, string, bool>? a = null,
                                          Action<string, string, long, long>? alerter = null)
        {
            _horloge = horloge ?? (() => DateTime.UtcNow);
            _a = a ?? Autorisations.A;
            _alerter = alerter ?? ((s, t, c, p) => AlertesDuStaff.Alerter(s, t, c, p));
            DernieresAlertes.Clear();
        }

        internal static void OublierFlood(long compte) => Compteur.Oublier(compte);

        public static VerdictChat Examiner(MessageChat m)
        {
            VerdictChat verdict;
            try
            {
                verdict = Decider(m);
            }
            catch (Exception ex)
            {
                // Une panne du contrôle ne coupe pas le chat : la ligne part telle quelle, et on le dit.
                Console.WriteLine($"[Chat] Contrôle en panne ({ex.GetType().Name}) : la ligne part sans filtre.");
                verdict = new VerdictChat(true, m.Texte, EtatMessage.Envoye, "");
            }

            Noter(m, verdict);
            return verdict;
        }

        private static VerdictChat Decider(MessageChat m)
        {
            bool prive = m.Canal == CanauxChat.Prive;
            DateTime maintenant = _horloge();

            // 1. Muet ou gelé : rien ne part, le joueur lit pourquoi.
            if (m.Compte > 0)
            {
                var v = Restrictions.Verifier(m.Compte, ActionControlee.Parler);
                // Un canal public demande aussi « parler en public » : le muet des canaux publics d'une
                // sanction (DP-21) ne ferme que ceux-là.
                if (v.Permis && !prive && CanauxChat.Public(m.Canal))
                    v = Restrictions.Verifier(m.Compte, ActionControlee.ParlerPublic);
                if (!v.Permis)
                {
                    string etat = v.Cause?.Genre == GenreRestriction.CompteGele ? EtatMessage.Gele : EtatMessage.Muet;
                    return VerdictChat.Refus(etat, v.Message(m.Langue, maintenant));
                }
            }

            // 2. L'anti-flood : le message qui fait déborder ne part pas, et rend muet.
            int limite = (int)ReglagesServeur.Entier(ReglagesChat.FloodMessages);
            var fenetre = TimeSpan.FromSeconds(Math.Max(1, ReglagesServeur.Entier(ReglagesChat.FloodSecondes)));
            if (m.Compte > 0 && Compteur.Noter(m.Compte, maintenant, limite, fenetre))
            {
                int minutes = MinutesDeMuet(m.Compte, maintenant);
                Restrictions.Actuel?.Poser(m.Compte, GenreRestriction.Muet, TimeSpan.FromMinutes(minutes),
                    "Anti-flood : trop de messages d'un coup", SourceFlood);
                ActivityJournal.Current.Write("chat.antiflood", m.Compte, m.Personnage, new { minutes, limite, secondes = fenetre.TotalSeconds });
                Alerter(m, "chat.antiflood", $"Anti-flood : {m.Nom} rendu muet {minutes} min ({limite} messages en {fenetre.TotalSeconds:0} s).");
                return VerdictChat.Refus(EtatMessage.Flood, TexteFlood(minutes, m.Langue));
            }

            // 3. Les liens.
            string texte = m.Texte;
            if (ReglagesServeur.Booleen(ReglagesChat.LiensBloques)
                && !(ReglagesServeur.Booleen(ReglagesChat.LiensStaff) && m.Compte > 0 && _a(m.Compte, DroitLienLibre)))
            {
                string? lien = FiltreChat.LienInterdit(texte, ReglagesChat.Liste(ReglagesServeur.Valeur(ReglagesChat.LiensAutorises)));
                if (lien != null)
                {
                    ActivityJournal.Current.Write("chat.lien_bloque", m.Compte, m.Personnage,
                        prive ? new { canal = m.Canal, lien = "(message privé)" } : new { canal = m.Canal, lien });
                    Alerter(m, "chat.lien", prive
                        ? $"Lien bloqué en message privé : {m.Nom} → {m.CibleNom}."
                        : $"Lien bloqué ({CanauxChat.Nom(m.Canal)}) : {m.Nom} : {lien}");
                    return VerdictChat.Refus(EtatMessage.Lien, TexteLien(m.Langue));
                }
            }

            // 4. Le filtre de mots.
            if (ReglagesServeur.Booleen(ReglagesChat.FiltreActif))
            {
                var r = FiltreChat.Filtrer(texte, ReglagesChat.Liste(ReglagesServeur.Valeur(ReglagesChat.FiltreMots)));
                if (r.Touche)
                {
                    bool bloquer = ReglagesServeur.Valeur(ReglagesChat.FiltreAction) == "bloquer";
                    ActivityJournal.Current.Write("chat.mot_filtre", m.Compte, m.Personnage,
                        new { canal = m.Canal, mots = r.Trouves, bloque = bloquer });
                    Alerter(m, "chat.mot", prive
                        ? $"Mot interdit en message privé : {m.Nom} → {m.CibleNom} ({string.Join(", ", r.Trouves)})."
                        : $"Mot interdit ({CanauxChat.Nom(m.Canal)}) : {m.Nom} : {r.Texte} ({string.Join(", ", r.Trouves)})");
                    if (bloquer) return VerdictChat.Refus(EtatMessage.Mot, TexteMot(m.Langue));
                    return new VerdictChat(true, r.Texte, EtatMessage.Masque, "");
                }
            }

            return new VerdictChat(true, texte, EtatMessage.Envoye, "");
        }

        /// <summary>Le palier : un de plus par muet anti-flood récent, le dernier se répète.</summary>
        internal static int MinutesDeMuet(long compte, DateTime maintenant)
        {
            var paliers = ReglagesChat.Paliers(ReglagesServeur.Valeur(ReglagesChat.FloodPaliers));
            var oubli = TimeSpan.FromHours(Math.Max(1, ReglagesServeur.Entier(ReglagesChat.FloodOubliHeures)));
            int deja = 0;
            try
            {
                deja = Restrictions.Actuel?.Toutes(compte, 200)
                    .Count(r => r.Genre == GenreRestriction.Muet && r.Source == SourceFlood && maintenant - r.Debut < oubli) ?? 0;
            }
            catch (Exception) { /* base en panne : premier palier */ }
            return paliers[Math.Min(deja, paliers.Count - 1)];
        }

        /// <summary>La ligne au journal du chat, et à la copie Discord si elle est publique et partie.</summary>
        private static void Noter(MessageChat m, VerdictChat v)
        {
            try
            {
                Magasin?.Deposer(new LigneChat(0, MagasinChat.Date(_horloge()), m.Compte, m.Personnage, m.Nom ?? "", m.Canal,
                    m.Texte ?? "", v.Passe ? v.Texte : "", m.Cible, m.CibleNom ?? "", m.Carte, v.Etat));

                if (!v.Passe || Copie == null || m.Canal == CanauxChat.Prive) return;
                if (!ReglagesServeur.Booleen(ReglagesChat.DiscordCopie)) return;
                if (!ReglagesChat.Destinations(ReglagesServeur.Valeur(ReglagesChat.DiscordCanaux)).TryGetValue(m.Canal, out var dest)) return;
                Copie.Ajouter(dest, m.Canal, m.Nom ?? "", v.Texte);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Chat] Journal du chat : {ex.GetType().Name}");
            }
        }

        /// <summary>Une alerte du staff, au plus une par compte et par genre dans le délai réglé.</summary>
        private static void Alerter(MessageChat m, string sujet, string texte)
        {
            if (!ReglagesServeur.Booleen(ReglagesChat.Alertes)) return;
            DateTime maintenant = _horloge();
            var delai = TimeSpan.FromMinutes(Math.Max(0, ReglagesServeur.Entier(ReglagesChat.AlertesMinutes)));
            var cle = (m.Compte, sujet);
            if (DernieresAlertes.TryGetValue(cle, out var derniere) && maintenant - derniere < delai) return;
            DernieresAlertes[cle] = maintenant;
            _alerter(sujet, texte, m.Compte, m.Personnage);
        }

        // ─── Ce que lit le joueur ───────────────────────────────────────────────────────────

        public static string TexteFlood(int minutes, string? langue) => langue switch
        {
            "es" => $"Demasiados mensajes seguidos: no puedes hablar durante {minutes} min.",
            "en" => $"Too many messages at once: you cannot chat for {minutes} min.",
            _ => $"Trop de messages d'un coup : vous ne pouvez plus parler pendant {minutes} min.",
        };

        public static string TexteLien(string? langue) => langue switch
        {
            "es" => "Los enlaces no están permitidos en el chat. Tu mensaje no se ha enviado.",
            "en" => "Links are not allowed in the chat. Your message was not sent.",
            _ => "Les liens ne sont pas autorisés dans le chat. Votre message n'a pas été envoyé.",
        };

        public static string TexteMot(string? langue) => langue switch
        {
            "es" => "Tu mensaje contiene una palabra prohibida: no se ha enviado.",
            "en" => "Your message contains a forbidden word: it was not sent.",
            _ => "Votre message contient un mot interdit : il n'a pas été envoyé.",
        };
    }
}
