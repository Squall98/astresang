using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.SanctionsDuJeu
{
    /// <summary>
    /// Ce que le staff demande : bannir ce compte (et, s'il le coche, ses IP, ses PC et ses comptes liés).
    /// </summary>
    /// <param name="Type">Le type de sanction (un type à bannissement) ; vide : temporaire, ou définitif si <paramref name="Minutes"/> vaut -1.</param>
    /// <param name="Minutes">La durée du compte : 0 = celle du type, -1 = définitif, sinon des minutes.</param>
    /// <param name="IpJours">La durée des IP (30 jours au plus) ; 0 = celle du compte, bornée à 30 jours.</param>
    /// <param name="PcMinutes">La durée des PC : 0 = celle du compte, -1 = définitif, sinon des minutes.</param>
    /// <param name="Site">Les IP sont refusées aussi par le site [S1.7].</param>
    public sealed record DemandeBannissement(long Compte, string Motif, long ParCompte, string ParNom, string Type = "", int Minutes = 0,
                                             IReadOnlyList<string>? Ips = null, int IpJours = 0, IReadOnlyList<string>? Pcs = null,
                                             int PcMinutes = 0, bool Site = true, IReadOnlyList<long>? ComptesLies = null,
                                             long Combat = 0, long Personnage = 0);

    /// <summary>Ce qui a été posé : une sanction par compte, et les lignes de la table des bannissements.</summary>
    public sealed record ResultatBannissement(bool Ok, string Motif, string Message, IReadOnlyList<Sanction> Sanctions,
                                              IReadOnlyList<Bannissement> Bannissements)
    {
        public static ResultatBannissement Non(string motif, string message) => new(false, motif, message, [], []);
    }

    /// <summary>
    /// Les bannissements (cahier 5.6, étape DP-21b) : compte, IP et PC dans une seule table
    /// (<see cref="MagasinBannissements"/>), posés depuis le panel, refusés au point de contrôle de l'entrée.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Un bannissement de compte est aussi une <see cref="Sanction"/> de l'échelle (types 5 et 6, ou un type créé) :
    /// il compte dans le barème et figure dans l'historique de la fiche [S2.13].</item>
    /// <item>PC : durée au choix, définitif possible ; IP : 30 jours au plus, jamais une IP d'opérateur mobile, ni une
    /// IP locale, ni une IP partagée par beaucoup de PC (on bannit alors les PC) [C10, S2.10].</item>
    /// <item>Multicompte prouvé : les comptes liés cochés par le staff sont bannis dans la même action [S2.14, RF.11].</item>
    /// <item>Le compte banni est sorti du jeu tout de suite ; il garde le site, pour lire sa sanction et la contester [S7.31].</item>
    /// </list>
    /// </remarks>
    public static class ServiceBannissements
    {
        public const int IpJoursMax = 30;

        public static MagasinBannissements? Magasin { get; private set; }

        private static Func<DateTime> _horloge = () => DateTime.UtcNow;
        private static Action<long> _sortirDuJeu = SortirDuJeu;

        internal static void Brancher(MagasinBannissements? magasin) => Magasin = magasin;

        /// <summary>Pour les tests : leur horloge et ce que veut dire « sortir du jeu ».</summary>
        internal static void PourLesTests(MagasinBannissements? magasin, Func<DateTime>? horloge = null, Action<long>? sortirDuJeu = null)
        {
            Magasin = magasin;
            _horloge = horloge ?? (() => DateTime.UtcNow);
            _sortirDuJeu = sortirDuJeu ?? SortirDuJeu;
        }

        private static void SortirDuJeu(long compte)
        {
            try { Comptes.ServiceComptes.Actuel?.CouperJeu(compte); }
            catch (Exception ex) { Console.WriteLine($"[Bannissements] Compte {compte} pas sorti du jeu : {ex.Message}"); }
        }

        // ─── Les IP qu'on ne bannit pas ─────────────────────────────────────────────────────

        /// <summary>
        /// Pourquoi on ne bannit pas cette IP, ou vide. Une IP d'opérateur mobile (liste du réglage
        /// <c>bannissements.ip_mobiles</c>) est partagée par des milliers d'inconnus ; une IP locale serait celle
        /// du site ou d'un relais ; une IP par où sont passés beaucoup de PC est probablement partagée : on bannit
        /// alors les PC.
        /// </summary>
        public static string RefusIp(string ip)
        {
            string normale = MagasinBannissements.IpNormale(ip);
            if (normale.Length == 0) return "Ce n'est pas une adresse IP.";
            var a = IPAddress.Parse(normale);
            if (IPAddress.IsLoopback(a) || EstPrivee(a))
                return "Adresse locale ou privée : elle ne désigne pas un joueur. Bannissez son PC.";
            if (EstMobile(a)) return "Adresse d'un opérateur mobile : jamais bannie (des milliers de joueurs la partagent). Bannissez son PC.";
            int seuil = (int)Math.Max(2, ReglagesServeur.Entier(ReglagesBannissements.IpPartageePcs));
            int pcs = Magasin?.PcsSurIp(normale) ?? 0;
            if (pcs >= seuil) return $"Adresse probablement partagée ({pcs} PC différents) : bannissez les PC plutôt que l'adresse.";
            return "";
        }

        /// <summary>Les IP probablement partagées, sans les locales ni celles déjà dans les listes mobiles.</summary>
        public static List<(string Ip, int Pcs)> SuggestionsIpPartagees()
        {
            if (Magasin is not { } magasin) return new List<(string, int)>();
            int seuil = (int)Math.Max(2, ReglagesServeur.Entier(ReglagesBannissements.IpPartageePcs));
            return magasin.IpsPartagees(seuil).Where(x =>
            {
                var a = IPAddress.Parse(x.Ip);
                return !IPAddress.IsLoopback(a) && !EstPrivee(a) && !EstMobile(a);
            }).ToList();
        }

        private static bool EstPrivee(IPAddress a)
        {
            if (a.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = a.GetAddressBytes();
                return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                       || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127) || b[0] == 0;
            }
            return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal;
        }

        private static bool EstMobile(IPAddress a)
        {
            if (ReseauxMobiles.Contient(a)) return true;
            foreach (string morceau in ReglagesServeur.Valeur(ReglagesBannissements.IpMobiles)
                         .Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (morceau.Contains('/') ? IPNetwork.TryParse(morceau, out var reseau) && reseau.Contains(a)
                                          : IPAddress.TryParse(morceau, out var seule) && seule.Equals(a))
                    return true;
            }
            return false;
        }

        // ─── Bannir ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Bannit, tout ou rien : chaque IP, chaque PC et chaque compte lié est vérifié avant d'écrire la première ligne.
        /// <paramref name="peutAgirSur"/> : le staff n'agit que sur un rang plus bas (comptes liés compris) [S2.23].
        /// </summary>
        public static ResultatBannissement Bannir(DemandeBannissement d, Func<long, bool>? peutAgirSur = null)
        {
            var magasin = Magasin;
            var sanctions = ServiceSanctions.Magasin;
            if (magasin == null || sanctions == null) return ResultatBannissement.Non("base", "Les bannissements ne sont pas ouverts sur ce serveur.");
            if (d.Compte <= 0) return ResultatBannissement.Non("compte", "Quel compte ?");
            string motif = (d.Motif ?? "").Trim();
            if (motif.Length is < 3 or > 500) return ResultatBannissement.Non("motif", "Le motif est obligatoire (3 à 500 caractères) : le joueur le lira.");

            // Le type : celui demandé, sinon le bannissement de l'échelle qui va avec la durée.
            string code = (d.Type ?? "").Trim();
            if (code.Length == 0) code = d.Minutes < 0 ? "ban_definitif" : "ban_temporaire";
            var type = sanctions.Type(code);
            if (type == null) return ResultatBannissement.Non("type", "Ce type de sanction n'existe pas.");
            if (!type.Actif) return ResultatBannissement.Non("type", "Ce type de sanction est éteint.");
            if (!type.EstUnBannissement) return ResultatBannissement.Non("type", "Ce type de sanction ne bannit pas : posez-le comme une sanction.");

            // Les durées. Compte : celle demandée, sinon celle du type. -1 : définitif.
            int minutes = d.Minutes != 0 ? d.Minutes : type.BanJours < 0 ? -1 : type.BanJours * 1440;
            if (minutes < -1 || minutes > 3650 * 1440) return ResultatBannissement.Non("duree", "Durée : -1 (définitif) ou de 1 minute à 10 ans.");
            int pcMinutes = d.PcMinutes != 0 ? d.PcMinutes : minutes;
            if (pcMinutes < -1 || pcMinutes > 3650 * 1440) return ResultatBannissement.Non("duree", "Durée des PC : -1 (définitif) ou de 1 minute à 10 ans.");
            int ipJours = d.IpJours != 0 ? d.IpJours : minutes < 0 ? IpJoursMax : Math.Max(1, (int)Math.Ceiling(minutes / 1440.0));
            if (d.IpJours < 0 || d.IpJours > IpJoursMax) return ResultatBannissement.Non("duree-ip", $"Une IP se bannit {IpJoursMax} jours au plus.");
            ipJours = Math.Min(ipJours, IpJoursMax);

            // Les IP : jamais mobiles, locales ou partagées.
            var ips = new List<string>();
            foreach (string brute in d.Ips ?? Array.Empty<string>())
            {
                string ip = MagasinBannissements.IpNormale(brute);
                string refus = ip.Length == 0 ? $"« {brute} » n'est pas une adresse IP." : RefusIp(ip);
                if (refus.Length > 0) return ResultatBannissement.Non("ip", ip.Length > 0 ? $"{ip} : {refus}" : refus);
                if (!ips.Contains(ip)) ips.Add(ip);
            }

            // Les comptes liés : cochés par le staff, jamais au-dessus de son rang.
            var comptes = new List<long> { d.Compte };
            foreach (long lie in d.ComptesLies ?? Array.Empty<long>())
            {
                if (lie <= 0 || comptes.Contains(lie)) continue;
                if (peutAgirSur != null && !peutAgirSur(lie))
                    return ResultatBannissement.Non("rang", $"Le compte n° {lie} est d'un rang égal ou plus haut : il ne se bannit pas ici.");
                comptes.Add(lie);
            }

            // Les PC : seulement ceux vus sur l'un de ces comptes (on ne bannit pas une empreinte inventée).
            var pcs = new List<(string Empreinte, long Compte)>();
            foreach (string brute in d.Pcs ?? Array.Empty<string>())
            {
                string e = (brute ?? "").Trim().ToLowerInvariant();
                long de = comptes.FirstOrDefault(c => magasin.PcVuSur(c, e));
                if (de == 0) return ResultatBannissement.Non("pc", "Ce PC n'a jamais été vu sur ce compte ni sur les comptes cochés.");
                if (pcs.All(p => p.Empreinte != e)) pcs.Add((e, de));
            }

            DateTime maintenant = _horloge();
            DateTime? fin = minutes < 0 ? null : maintenant.AddMinutes(minutes);
            DateTime? finPc = pcMinutes < 0 ? null : maintenant.AddMinutes(pcMinutes);
            DateTime finIp = maintenant.AddDays(ipJours);
            string nomsPc(string e) => magasin.Traces(d.Compte, _ => "", 100).Pcs.FirstOrDefault(p => p.Cible == e)?.Nom ?? "";

            var posees = new List<Sanction>();
            var lignes = new List<Bannissement>();
            foreach (long compte in comptes)
            {
                string pourquoi = compte == d.Compte ? motif : $"{motif} (compte lié au compte n° {d.Compte})";
                var s = sanctions.Ajouter(new Sanction
                {
                    Compte = compte, Type = type.Code, Nom = type.Nom, Niveau = type.Niveau, Debut = maintenant,
                    BanJours = minutes < 0 ? -1 : Math.Max(1, (int)Math.Ceiling(minutes / 1440.0)), FinBan = fin,
                    Motif = pourquoi, ParCompte = d.ParCompte, ParNom = d.ParNom ?? "",
                    Combat = compte == d.Compte ? Math.Max(0, d.Combat) : 0, Personnage = compte == d.Compte ? Math.Max(0, d.Personnage) : 0,
                });
                posees.Add(s);
                lignes.Add(magasin.Ajouter(new Bannissement
                {
                    Genre = GenreBan.Compte, Cible = compte.ToString(CultureInfo.InvariantCulture), Compte = compte, Sanction = s.Id,
                    Debut = maintenant, Fin = fin, Motif = pourquoi, ParCompte = d.ParCompte, ParNom = d.ParNom ?? "",
                }));
            }

            long premiere = posees[0].Id;
            foreach (string ip in ips)
                lignes.Add(magasin.Ajouter(new Bannissement
                {
                    Genre = GenreBan.Ip, Cible = ip, Compte = d.Compte, Sanction = premiere, Debut = maintenant, Fin = finIp,
                    Site = d.Site, Motif = motif, ParCompte = d.ParCompte, ParNom = d.ParNom ?? "",
                }));
            foreach (var (empreinte, de) in pcs)
                lignes.Add(magasin.Ajouter(new Bannissement
                {
                    Genre = GenreBan.Pc, Cible = empreinte, Compte = de, Sanction = premiere, Debut = maintenant, Fin = finPc,
                    Motif = motif, NomCible = nomsPc(empreinte), ParCompte = d.ParCompte, ParNom = d.ParNom ?? "",
                }));

            // Le combat en cause reste dans les journaux tant que la sanction dure [RF.20].
            if (posees[0].Combat > 0)
            {
                try { Journaux.Combats.JournalCombats.Magasin?.LierSanction(posees[0].Combat, fin); }
                catch (Exception ex) { Console.WriteLine($"[Bannissements] Combat {posees[0].Combat} non lié : {ex.Message}"); }
            }

            foreach (var s in posees)
            {
                ActivityJournal.Current.Write("sanction.bannissement", s.Compte, s.Personnage,
                    new { id = s.Id, type = s.Type, fin, ips = ips.Count, pcs = pcs.Count, par = d.ParCompte });
                _sortirDuJeu(s.Compte);
            }
            return new ResultatBannissement(true, "", "", posees, lignes);
        }

        /// <summary>Lève un bannissement (une ligne : un compte, une IP ou un PC).</summary>
        public static ResultatBannissement Lever(long id, string qui, string motif)
        {
            var magasin = Magasin;
            if (magasin == null) return ResultatBannissement.Non("base", "Les bannissements ne sont pas ouverts sur ce serveur.");
            motif = (motif ?? "").Trim();
            if (motif.Length is < 3 or > 500) return ResultatBannissement.Non("motif", "Dites pourquoi (3 à 500 caractères).");
            var b = magasin.Lire(id);
            if (b == null) return ResultatBannissement.Non("bannissement", "Ce bannissement n'existe pas.");
            if (!magasin.Lever(id, qui, motif, _horloge())) return ResultatBannissement.Non("deja", "Ce bannissement est déjà levé.");
            ActivityJournal.Current.Write("sanction.bannissement_leve", b.Compte, details: new { id, genre = MagasinBannissements.Nom(b.Genre), qui });
            return new ResultatBannissement(true, "", "", [], [magasin.Lire(id)!]);
        }

        /// <summary>Le bannissement en cours de ce compte (pas ses IP ni ses PC), ou null : pour le site et la fiche.</summary>
        public static Bannissement? DuCompte(long compte)
            => Magasin?.Actif(GenreBan.Compte, compte.ToString(CultureInfo.InvariantCulture), _horloge());
    }

    /// <summary>Ce que lit celui qui est refusé. Le motif du staff n'est montré qu'au compte banni, pas à qui partage une IP ou un PC.</summary>
    public static class TextesBannissements
    {
        public const string MotifCompte = "banni";
        public const string MotifIp = "banni-ip";
        public const string MotifPc = "banni-pc";

        public static string Motif(Bannissement b) => b.Genre switch
        {
            GenreBan.Ip => MotifIp,
            GenreBan.Pc => MotifPc,
            _ => MotifCompte,
        };

        /// <summary>La date et l'heure, à l'heure du serveur.</summary>
        public static string Date(DateTime d) => d.ToLocalTime().ToString("dd/MM/yyyy à HH:mm", CultureInfo.GetCultureInfo("fr-FR"));

        private static string Jusqua(Bannissement b) => b.Fin is { } f ? "jusqu'au " + Date(f) : "définitivement";

        /// <summary>Le refus de l'entrée (launcher, jeu, site).</summary>
        public static string Refus(Bannissement b) => b.Genre switch
        {
            GenreBan.Ip => $"Cette adresse IP est bannie {Jusqua(b)}.",
            GenreBan.Pc => $"Ce PC est banni {Jusqua(b)}.",
            _ => $"Ce compte est banni {Jusqua(b)}. Motif : {Phrase(b.Motif)} Vous pouvez contester cette sanction sur le site, dans votre compte.",
        };

        /// <summary>Ce que le site montre au compte banni, connecté.</summary>
        public static string SurLeSite(Bannissement b)
            => $"Votre compte est banni du jeu {Jusqua(b)}. Motif : {Phrase(b.Motif)}";

        /// <summary>Le motif du staff, terminé par un point s'il n'en a pas.</summary>
        private static string Phrase(string motif)
        {
            motif = (motif ?? "").Trim();
            return motif.Length == 0 || ".!?…".Contains(motif[^1]) ? motif : motif + ".";
        }
    }
}
