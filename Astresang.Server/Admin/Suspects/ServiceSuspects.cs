using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Admin.Droits;

namespace Astresang.Server.Admin.Suspects
{
    /// <summary>Une ligne du badge : un critère, ses points, ce qui le prouve en mots simples, les comptes en cause.</summary>
    public sealed record PreuveSuspect(string Critere, int Points, string Texte, IReadOnlyList<long> Comptes, DateTime? Derniere);

    /// <summary>Le score d'un compte : total, couleur du badge (vert, orange, rouge) et ses « logs » (une ligne par critère).</summary>
    public sealed record ScoreSuspect(long Compte, string Pseudo, int Score, string Couleur, IReadOnlyList<PreuveSuspect> Preuves,
                                      bool Test, bool Multicompte, bool VpnAutorise, long? Foyer);

    /// <summary>
    /// Le score des comptes suspects (étape DP-26) [S1.3b, S2.12, V.11, cahier 3.2 et 5.5]. Chaque critère compte une fois
    /// par compte, avec les points réglés au panel (<c>suspects.*</c>) :
    /// <list type="bullet">
    /// <item><b>empreinte vue</b> : un PC du compte (empreinte ou code d'appareil) vu sur un autre compte ;</item>
    /// <item><b>IP vue</b> : une IP de connexion réussie partagée avec un autre compte, hors IP locales, privées et
    /// d'opérateurs mobiles, hors foyer déclaré [S1.4] ;</item>
    /// <item><b>connexions qui se relaient</b> : sur une même IP, le compte et un autre se succèdent plusieurs fois en peu
    /// de temps (hors foyer) ;</item>
    /// <item><b>VPN ou hébergeur</b> : une connexion depuis un VPN ou un hébergeur (listes de DP-05), refusée ou non,
    /// sauf la case « VPN autorisé » ;</item>
    /// <item><b>deuxième compte</b> : une tentative refusée (ou qui l'aurait été, en développement) d'un deuxième compte en
    /// jeu sur le même PC (DL-13) ;</item>
    /// <item><b>groupe ou combat</b>, <b>échanges</b> : avec un compte déjà proche (PC, IP, relais ; réglable), hors foyer.</item>
    /// </list>
    /// Le compte joueur et le compte staff d'un même membre du staff ne se comptent jamais l'un l'autre.
    /// <b>Rien d'automatique</b> : le score n'empêche rien ; au passage au rouge, une alerte du staff (panel et Discord
    /// selon leurs interrupteurs), une seule fois tant qu'il reste rouge. Les comptes de test et « multicompte autorisé »
    /// ont leur score mais ne déclenchent pas d'alerte.
    /// </summary>
    public sealed class ServiceSuspects
    {
        public const string Vert = "vert", Orange = "orange", Rouge = "rouge";
        public const string CritereEmpreinte = "empreinte", CritereIp = "ip", CritereAlternees = "alternees", CritereVpn = "vpn",
                            CritereDeuxiemeCompte = "deuxieme_compte", CritereCommun = "commun", CritereEchanges = "echanges";

        public static ServiceSuspects? Actuel { get; private set; }

        private readonly MagasinSuspects _m;
        private readonly Func<ReglesSuspects> _regles;
        private readonly Func<string, bool> _vpn;
        private readonly Func<string, bool> _ipMuette;
        private readonly Func<DateTime> _maintenant;
        private readonly Action<string, long> _alerter;
        private readonly object _verrouVerifier = new();

        public MagasinSuspects Magasin => _m;

        /// <param name="vpn">Si une IP est un VPN ou un hébergeur (listes de DP-05).</param>
        /// <param name="ipMuette">Si une IP ne dit rien de la personne (locale, privée, mobile) : <see cref="ComptesLies.IpMuette"/>.</param>
        /// <param name="alerter">L'alerte du staff (texte, compte) : <c>AlertesDuStaff.Alerter("suspects", …)</c> par défaut.</param>
        public ServiceSuspects(MagasinSuspects magasin, Func<ReglesSuspects>? regles = null, Func<string, bool>? vpn = null,
                               Func<string, bool>? ipMuette = null, Func<DateTime>? horloge = null, Action<string, long>? alerter = null)
        {
            _m = magasin;
            _regles = regles ?? ReglagesSuspects.Actuelles;
            _vpn = vpn ?? (_ => false);
            _ipMuette = ipMuette ?? (ip => ComptesLies.IpMuette(ip));
            _maintenant = horloge ?? (() => DateTime.UtcNow);
            _alerter = alerter ?? ((texte, compte) => JournauxDuServeur.AlertesDuStaff.Alerter("suspects", texte, compte));
        }

        /// <summary>Branche le service du serveur, et les traces de jeu sur les comptes liés (échanges, groupes et combats).</summary>
        public static void Brancher(ServiceSuspects? service)
        {
            Actuel = service;
            if (service == null)
            {
                ComptesLies.Echanges = null;
                ComptesLies.Combats = null;
                return;
            }
            ComptesLies.Echanges = (compte, depuis) => service._m.Echanges(compte, depuis);
            ComptesLies.Combats = (compte, depuis) =>
            {
                int h = service._regles().CombatHeures;
                var d = service._m.Combats(compte, depuis, h);
                foreach (var (autre, fois) in service._m.Groupes(compte, depuis, h)) d[autre] = d.GetValueOrDefault(autre) + fois;
                return d;
            };
        }

        public static string Couleur(int score, ReglesSuspects r)
            => score >= r.SeuilRouge ? Rouge : score >= r.SeuilOrange ? Orange : Vert;

        // ─── Le score d'un compte ───────────────────────────────────────────────────────────

        public ScoreSuspect Calculer(long compte)
        {
            var r = _regles();
            var c = _m.Compte(compte);
            if (c == null) return new ScoreSuspect(compte, "", 0, Vert, Array.Empty<PreuveSuspect>(), false, false, false, null);

            var maintenant = _maintenant();
            var depuis = maintenant.AddDays(-Math.Max(1, r.FenetreJours));
            var infos = new Dictionary<long, CompteSuspect?>();
            CompteSuspect? Autre(long id) => infos.TryGetValue(id, out var x) ? x : infos[id] = _m.Compte(id);
            bool MemeMembreDuStaff(long id) => c.CompteJoueur == id || Autre(id)?.CompteJoueur == compte;
            bool MemeFoyer(long id) => c.Foyer is long f && f > 0 && Autre(id)?.Foyer == f;

            var preuves = new List<PreuveSuspect>();
            void Ajouter(string critere, int points, string texte, IEnumerable<long> comptes, DateTime? derniere)
            {
                if (points <= 0) return;
                preuves.Add(new PreuveSuspect(critere, points, texte, comptes.OrderBy(x => x).ToList(), derniere));
            }

            // Même PC (le foyer n'en dispense pas : un foyer, c'est un PC chacun).
            var pc = _m.MemePc(compte).Keys.Where(id => !MemeMembreDuStaff(id)).ToHashSet();
            if (pc.Count > 0)
                Ajouter(CritereEmpreinte, r.PointsEmpreinte, TextesSuspects.Get("critere.empreinte", Noms(pc, Autre)), pc, null);

            // Même IP, et connexions qui se relaient.
            var connexions = _m.Connexions(compte, depuis);
            var ips = connexions.Where(x => x.Reussie && !_ipMuette(x.Ip)).Select(x => x.Ip).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var surIps = _m.ConnexionsSurIps(ips, depuis).Where(x => x.Espace != "panel").ToList();
            var ip = surIps.Select(x => x.Compte).Where(id => id != compte && !MemeMembreDuStaff(id) && !MemeFoyer(id)).ToHashSet();
            if (ip.Count > 0)
                Ajouter(CritereIp, r.PointsIp, TextesSuspects.Get("critere.ip", Noms(ip, Autre)), ip, surIps.Where(x => ip.Contains(x.Compte)).Max(x => (DateTime?)x.Quand));

            var relais = new Dictionary<long, int>();
            DateTime? dernierRelais = null;
            foreach (var parIp in surIps.GroupBy(x => x.Ip, StringComparer.OrdinalIgnoreCase))
            {
                var suite = parIp.OrderBy(x => x.Quand).ToList();
                for (int i = 1; i < suite.Count; i++)
                {
                    var (a, b) = (suite[i - 1], suite[i]);
                    if (a.Compte == b.Compte || (a.Compte != compte && b.Compte != compte)) continue;
                    if ((b.Quand - a.Quand).TotalMinutes > r.AlternanceMinutes) continue;
                    long autre = a.Compte == compte ? b.Compte : a.Compte;
                    if (MemeMembreDuStaff(autre) || MemeFoyer(autre)) continue;
                    relais[autre] = relais.GetValueOrDefault(autre) + 1;
                    if (dernierRelais == null || b.Quand > dernierRelais) dernierRelais = b.Quand;
                }
            }
            var alternes = relais.Where(kv => kv.Value >= Math.Max(1, r.AlternancesMin)).Select(kv => kv.Key).ToHashSet();
            if (alternes.Count > 0)
                Ajouter(CritereAlternees, r.PointsAlternees,
                    TextesSuspects.Get("critere.alternees", Noms(alternes, Autre), alternes.Sum(a => relais[a]), r.AlternanceMinutes), alternes, dernierRelais);

            // VPN ou hébergeur : refus notés « vpn », et connexions réussies depuis une IP des listes.
            if (!c.VpnAutorise)
            {
                var parVpn = connexions.Where(x => x.Motif == "vpn" || (x.Reussie && _vpn(x.Ip))).ToList();
                if (parVpn.Count > 0)
                    Ajouter(CritereVpn, r.PointsVpn, TextesSuspects.Get("critere.vpn", parVpn.Count, Date(parVpn.Max(x => x.Quand))),
                        Array.Empty<long>(), parVpn.Max(x => x.Quand));
            }

            // Tentative d'un deuxième compte sur le même PC : l'historique des connexions et le journal (« aurait refusé » en développement).
            var refusHisto = connexions.Where(x => x.Motif == Securite.Monocompte.ServiceMonocompte.MotifPc).ToList();
            var refusJournal = _m.RefusMonocompte(compte, depuis).Where(x => x.Motif == Securite.Monocompte.ServiceMonocompte.MotifPc).ToList();
            int tentatives = Math.Max(refusHisto.Count, refusJournal.Count);
            if (tentatives > 0)
            {
                var derniere = refusHisto.Select(x => x.Quand).Concat(refusJournal.Select(x => x.Quand)).Max();
                var autres = refusJournal.Select(x => x.Autre).Where(x => x > 0 && x != compte).ToHashSet();
                Ajouter(CritereDeuxiemeCompte, r.PointsDeuxiemeCompte, TextesSuspects.Get("critere.deuxieme_compte", tentatives, Date(derniere)), autres, derniere);
            }

            // Groupe ou combat, échanges : avec un compte proche (réglable), jamais le foyer ni l'autre compte du staff.
            var proches = pc.Concat(ip).Concat(alternes).ToHashSet();
            bool Retenu(long id) => id != compte && !MemeMembreDuStaff(id) && !MemeFoyer(id) && (!r.CommunSeulementProches || proches.Contains(id));
            int h = Math.Max(1, r.CombatHeures);
            var commun = new Dictionary<long, int>();
            foreach (var (autre, fois) in _m.Combats(compte, depuis, h).Concat(_m.Groupes(compte, depuis, h)))
                if (Retenu(autre)) commun[autre] = commun.GetValueOrDefault(autre) + fois;
            if (commun.Count > 0)
                Ajouter(CritereCommun, r.PointsCommun, TextesSuspects.Get("critere.commun", NomsFois(commun, Autre)), commun.Keys, null);
            var echanges = _m.Echanges(compte, depuis).Where(kv => Retenu(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            if (echanges.Count > 0)
                Ajouter(CritereEchanges, r.PointsEchanges, TextesSuspects.Get("critere.echanges", NomsFois(echanges, Autre)), echanges.Keys, null);

            int score = preuves.Sum(p => p.Points);
            return new ScoreSuspect(compte, c.Pseudo, score, Couleur(score, r), preuves, c.Test, c.Multicompte, c.VpnAutorise, c.Foyer);
        }

        // ─── Tous les comptes ───────────────────────────────────────────────────────────────

        /// <summary>Les comptes qui ont au moins un point, du plus suspect au moins suspect.</summary>
        public List<ScoreSuspect> Liste(int combien = 200)
        {
            var r = _regles();
            var depuis = _maintenant().AddDays(-Math.Max(1, r.FenetreJours));
            var ids = _m.Candidats(depuis);
            foreach (var (compte, ips) in _m.IpsReussies(depuis))
                if (ips.Any(SansErreur(_vpn))) ids.Add(compte);
            return ids.Select(Calculer).Where(s => s.Score > 0)
                .OrderByDescending(s => s.Score).ThenBy(s => s.Compte)
                .Take(Math.Clamp(combien, 1, 5000)).ToList();
        }

        /// <summary>
        /// Refait le calcul de tous les comptes et alerte le staff pour chaque compte qui vient de passer au rouge (une
        /// fois tant qu'il y reste ; s'il redescend puis remonte, une nouvelle alerte). Rend les comptes alertés.
        /// </summary>
        public List<ScoreSuspect> Verifier()
        {
            lock (_verrouVerifier)
            {
                var r = _regles();
                var alertes = new List<ScoreSuspect>();
                var vus = new HashSet<long>();
                foreach (var s in Liste(5000))
                {
                    vus.Add(s.Compte);
                    string avant = _m.DerniereCouleur(s.Compte);
                    if (s.Couleur == Rouge && avant != Rouge && r.AlerteRouge && !s.Test && !s.Multicompte)
                    {
                        string raisons = string.Join(" ", s.Preuves.Select(p => p.Texte));
                        try
                        {
                            _alerter(TextesSuspects.Get("alerte.rouge", Nom(s.Compte, s.Pseudo), s.Score, r.SeuilRouge, raisons), s.Compte);
                            alertes.Add(s);
                        }
                        catch (Exception ex) { Console.WriteLine($"[Suspects] Alerte du staff impossible : {ex.GetType().Name}"); }
                    }
                    if (avant != s.Couleur) _m.NoterCouleur(s.Compte, s.Couleur, s.Score, _maintenant());
                }
                return alertes;
            }
        }

        // ─── Mots ───────────────────────────────────────────────────────────────────────────

        private static Func<string, bool> SansErreur(Func<string, bool> f) => x =>
        {
            try { return f(x); }
            catch (Exception) { return false; }
        };

        private static string Date(DateTime d) => d.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

        private static string Nom(long id, string pseudo) => TextesSuspects.Get("compte", id, pseudo.Length > 0 ? pseudo : "?");

        private static string Noms(IEnumerable<long> ids, Func<long, CompteSuspect?> autre)
        {
            var l = ids.OrderBy(x => x).ToList();
            string s = string.Join(", ", l.Take(5).Select(id => Nom(id, autre(id)?.Pseudo ?? "")));
            return l.Count > 5 ? s + $" (+{l.Count - 5})" : s;
        }

        private static string NomsFois(Dictionary<long, int> d, Func<long, CompteSuspect?> autre)
        {
            var l = d.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).ToList();
            string s = string.Join(", ", l.Take(5).Select(kv => TextesSuspects.Get("fois", Nom(kv.Key, autre(kv.Key)?.Pseudo ?? ""), kv.Value)));
            return l.Count > 5 ? s + $" (+{l.Count - 5})" : s;
        }
    }
}
