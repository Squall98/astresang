using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>Une sanction Discord demandée par le staff (panel) : le compte de jeu, ce qu'on fait, combien de temps, pourquoi.</summary>
    public sealed record DemandeSanctionDiscord(long Compte, string Genre, int Minutes, string Motif, long ParCompte, string ParNom,
                                                long Bannissement = 0, DateTime? FinLe = null);

    public sealed record ResultatSanctionDiscord(bool Ok, string Motif, string Message, SanctionDiscord? Sanction = null)
    {
        public static ResultatSanctionDiscord Non(string motif, string cle, params object[] v)
            => new(false, motif, TextesDiscord.Get("fr", cle, v));
    }

    /// <summary>Ce que donne « bannir des deux côtés » sur Discord : les sanctions posées, et les comptes sans lien Discord.</summary>
    public sealed record ResultatDeuxCotes(IReadOnlyList<SanctionDiscord> Posees, IReadOnlyList<long> SansLien, string Message);

    /// <summary>
    /// Les sanctions Discord (étape DP-24b, décision S7.23) : séparées de celles du jeu, sur la même fiche du compte. Le staff
    /// les pose depuis le panel (le compte doit avoir lié son Discord, décision 2.7) ; le bot Sentinelle les applique à son
    /// tour suivant (<c>POST /bot/v1/tour</c>) et dit s'il a pu. Un cas grave : « bannir des deux côtés » pose le bannissement
    /// du jeu et le ban Discord en une action (<see cref="BannirAvecLeJeu"/>).
    /// </summary>
    public static class ServiceSanctionsDiscord
    {
        /// <summary>La plus longue exclusion que Discord accepte : 28 jours.</summary>
        public const int ExclusionMaxDiscord = 40320;
        public const int MotifMax = 500;

        private static MagasinSanctionsDiscord? _magasin;
        private static Func<MagasinLiensDiscord?> _liens = () => ModuleDiscord.Liens;
        private static Func<DateTime> _horloge = () => DateTime.UtcNow;

        public static MagasinSanctionsDiscord? Magasin => _magasin;

        internal static void Brancher(MagasinSanctionsDiscord? magasin) => _magasin = magasin;

        /// <summary>Pour les tests : un magasin, des liens et une horloge à eux (null : tout débrancher).</summary>
        internal static void PourLesTests(MagasinSanctionsDiscord? magasin, Func<MagasinLiensDiscord?>? liens = null, Func<DateTime>? horloge = null)
        {
            _magasin = magasin;
            _liens = liens ?? (() => ModuleDiscord.Liens);
            _horloge = horloge ?? (() => DateTime.UtcNow);
        }

        internal static DateTime Maintenant => _horloge();

        private static int Reglage(string cle, int repli)
        {
            try { return (int)ReglagesServeur.Entier(cle); }
            catch (Exception) { return repli; }
        }

        public static int ExclusionMax => Math.Clamp(Reglage(ReglagesDiscord.ExclusionMinutesMax, ExclusionMaxDiscord), 1, ExclusionMaxDiscord);
        public static int EssaisMax => Math.Max(1, Reglage(ReglagesDiscord.EssaisSanction, 3));

        /// <summary>Pose une sanction Discord sur le compte Discord lié à ce compte de jeu.</summary>
        public static ResultatSanctionDiscord Poser(DemandeSanctionDiscord d)
        {
            if (_magasin is not { } magasin) return ResultatSanctionDiscord.Non("sanctions", TextesDiscord.SanctionsFermees);
            if (_liens() is not { } liens) return ResultatSanctionDiscord.Non("liens", TextesDiscord.LiensFermes);
            if (MagasinSanctionsDiscord.Genre(d.Genre) is not { } genre) return ResultatSanctionDiscord.Non("genre", TextesDiscord.SanctionGenre);
            string motif = PorteBot.Long(d.Motif, MotifMax);
            if (motif.Length < 3) return ResultatSanctionDiscord.Non("motif", TextesDiscord.SanctionMotif);

            string? discord = liens.Discord(d.Compte);
            if (discord == null) return ResultatSanctionDiscord.Non("lien", TextesDiscord.SanctionSansLien, d.Compte);

            var maintenant = _horloge();
            int minutes;
            DateTime? fin;
            switch (genre)
            {
                case GenreSanctionDiscord.Ban:
                    minutes = d.Minutes <= 0 ? -1 : d.Minutes;
                    fin = d.FinLe ?? (minutes > 0 ? maintenant.AddMinutes(minutes) : null);
                    break;
                case GenreSanctionDiscord.Exclusion:
                    if (d.Minutes <= 0 || d.Minutes > ExclusionMax)
                        return ResultatSanctionDiscord.Non("minutes", TextesDiscord.SanctionDuree, ExclusionMax);
                    minutes = d.Minutes;
                    fin = maintenant.AddMinutes(minutes);
                    break;
                default:
                    minutes = 0;
                    fin = null;
                    break;
            }

            // Un ban déjà en cours sur ce compte Discord : pas deux fois.
            if (genre == GenreSanctionDiscord.Ban
                && magasin.DuCompte(d.Compte).Any(s => s.Genre == GenreSanctionDiscord.Ban && s.DiscordId == discord && s.EnCours(maintenant)))
                return ResultatSanctionDiscord.Non("deja", TextesDiscord.SanctionDeja);

            var s = new SanctionDiscord
            {
                Compte = d.Compte, DiscordId = discord, Genre = genre, Minutes = minutes, Motif = motif, ParCompte = d.ParCompte,
                ParNom = d.ParNom, CreeLe = maintenant, FinLe = fin, Bannissement = d.Bannissement, Etat = EtatSanctionDiscord.Attente,
            };
            long id = magasin.Ajouter(s);
            Console.WriteLine($"[Discord] Sanction Discord n° {id} ({MagasinSanctionsDiscord.Nom(genre)}) posée sur le compte {d.Compte} par {d.ParNom} : le bot l'applique à son prochain tour.");
            return new ResultatSanctionDiscord(true, "", TextesDiscord.Get("fr", TextesDiscord.SanctionPosee), magasin.Lire(id));
        }

        /// <summary>
        /// Lève une sanction Discord : pas encore appliquée, elle est annulée ; appliquée, le bot la défait à son tour suivant.
        /// Une expulsion ne se lève pas (la personne peut revenir avec une invitation).
        /// </summary>
        public static ResultatSanctionDiscord Lever(long id, string par, string motif)
        {
            if (_magasin is not { } magasin) return ResultatSanctionDiscord.Non("sanctions", TextesDiscord.SanctionsFermees);
            var s = magasin.Lire(id);
            if (s == null) return ResultatSanctionDiscord.Non("sanction", TextesDiscord.SanctionIntrouvable);
            string m = PorteBot.Long(motif, MotifMax);
            if (m.Length < 3) return ResultatSanctionDiscord.Non("motif", TextesDiscord.SanctionMotif);
            var maintenant = _horloge();

            bool fait = s.Etat switch
            {
                EtatSanctionDiscord.Attente => magasin.Changer(id, s.Etat, EtatSanctionDiscord.Annulee, s.Essais, null, s.Message, maintenant, par, m),
                EtatSanctionDiscord.Faite when s.Genre != GenreSanctionDiscord.Expulsion && (s.FinLe == null || s.FinLe > maintenant)
                    => magasin.Changer(id, s.Etat, EtatSanctionDiscord.Lever, 0, null, s.Message, null, par, m),
                _ => false,
            };
            if (!fait) return ResultatSanctionDiscord.Non("deja", TextesDiscord.SanctionPasLevable);
            Console.WriteLine($"[Discord] Sanction Discord n° {id} levée par {par}.");
            return new ResultatSanctionDiscord(true, "", TextesDiscord.Get("fr", TextesDiscord.SanctionLevee), magasin.Lire(id));
        }

        /// <summary>
        /// « Bannir des deux côtés » (S7.23) : après le bannissement du jeu, un ban Discord pour chaque compte banni qui a lié son
        /// Discord (le compte visé et ses comptes liés cochés), de la même durée. Un compte sans lien est seulement dit.
        /// </summary>
        public static ResultatDeuxCotes BannirAvecLeJeu(IEnumerable<Bannissement> bannissements, string motif, long parCompte, string parNom)
        {
            var posees = new List<SanctionDiscord>();
            var sansLien = new List<long>();
            foreach (var b in bannissements.Where(b => b.Genre == GenreBan.Compte && b.Compte > 0).GroupBy(b => b.Compte).Select(g => g.First()))
            {
                int minutes = b.Fin is { } f ? Math.Max(1, (int)Math.Ceiling((f - b.Debut).TotalMinutes)) : -1;
                var r = Poser(new DemandeSanctionDiscord(b.Compte, "ban", minutes, motif.Length >= 3 ? motif : b.Motif, parCompte, parNom, b.Id, b.Fin));
                if (r.Ok && r.Sanction != null) posees.Add(r.Sanction);
                else if (r.Motif == "lien") sansLien.Add(b.Compte);
                else Console.WriteLine($"[Discord] Ban Discord du compte {b.Compte} pas posé : {r.Message}");
            }
            string message = TextesDiscord.Get("fr", TextesDiscord.DeuxCotes, posees.Count, sansLien.Count);
            return new ResultatDeuxCotes(posees, sansLien, message);
        }

        /// <summary>Ce que le bot doit faire maintenant : les bans à durée finis passent d'abord « à lever ».</summary>
        public static IReadOnlyList<SanctionDiscord> Taches(int combien)
        {
            if (_magasin is not { } magasin) return Array.Empty<SanctionDiscord>();
            int finis = magasin.LeverLesBansFinis(_horloge(), TextesDiscord.Get("fr", TextesDiscord.FinDuTemps));
            if (finis > 0) Console.WriteLine($"[Discord] {finis} ban(s) Discord arrivé(s) à leur fin : le bot va les lever.");
            return magasin.AFaire(combien);
        }

        /// <summary>
        /// Ce que le bot a fait d'une tâche. Réussi : appliquée (ou levée). Raté : on retentera au tour suivant, jusqu'à
        /// <c>discord_bot.essais_sanction</c> fois, puis « échec » avec le message du bot. « absent » (la personne n'est plus sur
        /// le Discord) termine tout de suite : une exclusion ou une expulsion n'a plus d'objet, une levée non plus.
        /// </summary>
        public static ResultatSanctionDiscord Rapporter(long id, string action, bool ok, string message, bool absent)
        {
            if (_magasin is not { } magasin) return ResultatSanctionDiscord.Non("sanctions", TextesDiscord.SanctionsFermees);
            var s = magasin.Lire(id);
            if (s == null) return ResultatSanctionDiscord.Non("sanction", TextesDiscord.SanctionIntrouvable);
            string attendu = action == "lever" ? EtatSanctionDiscord.Lever : EtatSanctionDiscord.Attente;
            if (s.Etat != attendu) return ResultatSanctionDiscord.Non("etat", TextesDiscord.SanctionEtat);

            var maintenant = _horloge();
            string m = PorteBot.Court(message, 300);
            bool change;
            if (ok)
                change = action == "lever"
                    ? magasin.Changer(id, attendu, EtatSanctionDiscord.Levee, s.Essais, null, m, maintenant)
                    : magasin.Changer(id, attendu, EtatSanctionDiscord.Faite, s.Essais + 1, maintenant, m);
            else if (absent && action == "lever")
                change = magasin.Changer(id, attendu, EtatSanctionDiscord.Levee, s.Essais + 1, null, m, maintenant);
            else
            {
                int essais = s.Essais + 1;
                bool fini = absent || essais >= EssaisMax;
                change = magasin.Changer(id, attendu, fini ? EtatSanctionDiscord.Echec : attendu, essais, null, m);
            }
            if (!change) return ResultatSanctionDiscord.Non("etat", TextesDiscord.SanctionEtat);
            var apres = magasin.Lire(id)!;
            Console.WriteLine($"[Discord] Sanction Discord n° {id} ({action}) : {(ok ? "faite" : "ratée")} par le bot → {apres.Etat}{(m.Length > 0 ? " (" + m + ")" : "")}.");
            return new ResultatSanctionDiscord(true, "", apres.Etat, apres);
        }

        /// <summary>Ce que le panel et le PanelBot montrent d'une sanction Discord.</summary>
        internal static object Vue(SanctionDiscord s, DateTime maintenant) => new
        {
            s.Id, s.Compte, discordId = s.DiscordId, genre = MagasinSanctionsDiscord.Nom(s.Genre), s.Minutes, s.Motif, s.ParNom,
            creeLe = s.CreeLe, finLe = s.FinLe, s.Bannissement, s.Etat, s.Essais, faiteLe = s.FaiteLe, s.Message,
            leveeLe = s.LeveeLe, s.LeveePar, s.MotifLevee, enCours = s.EnCours(maintenant),
            levable = s.Genre != GenreSanctionDiscord.Expulsion
                      && (s.Etat == EtatSanctionDiscord.Attente || (s.Etat == EtatSanctionDiscord.Faite && (s.FinLe == null || s.FinLe > maintenant))),
            etatTexte = TextesDiscord.Get("fr", "sanction.etat." + s.Etat),
        };

        /// <summary>Ce que le bot reçoit pour une tâche : jamais le nom du staff ni le compte de jeu.</summary>
        internal static object Tache(SanctionDiscord s) => new
        {
            s.Id,
            action = s.Etat == EtatSanctionDiscord.Lever ? "lever" : "appliquer",
            genre = MagasinSanctionsDiscord.Nom(s.Genre),
            discordId = s.DiscordId,
            s.Minutes,
            finLe = s.FinLe,
            motif = s.Etat == EtatSanctionDiscord.Lever ? s.MotifLevee : s.Motif,
        };
    }
}
