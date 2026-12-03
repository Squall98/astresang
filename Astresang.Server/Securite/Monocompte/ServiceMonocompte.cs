using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Astresang.Launcher;
using Astresang.Server.Admin.JournauxDuServeur;

namespace Astresang.Server.Securite.Monocompte
{
    /// <summary>Ce que le monocompte sait d'un compte : jamais plus que les cases que le staff coche [RF.11].</summary>
    public sealed record ProfilMonocompte(long Id, int Role = Roles.Jugador, bool Multicompte = false, bool Test = false,
                                          long? Foyer = null, long? CompteJoueur = null, bool Vpn = false)
    {
        /// <summary>Hors du monocompte : « multicompte autorisé », compte de test, staff [RF.11, S1.16, S2.11].</summary>
        public bool Exempte => Multicompte || Test || Roles.AlMenos(Role, Roles.Moderador);
    }

    /// <summary>Un compte en jeu (ou dont le ticket attend le jeu) : son adresse et l'empreinte de son PC.</summary>
    public sealed record EnJeu(long Compte, string Ip, string Appareil);

    /// <summary>Le verdict du monocompte pour un ticket de jeu.</summary>
    public sealed record VerdictMonocompte(bool Permis, string Motif = "", string Message = "", long AutreCompte = 0,
                                           string CodeAppareil = "", bool CoupeEnDeveloppement = false)
    {
        public static readonly VerdictMonocompte Oui = new(true);
    }

    /// <summary>
    /// Un ticket refusé par le monocompte : levé dans le verrou du registre des lancements, rendu par le lien du launcher
    /// (<c>{ code, message, codeAppareil }</c>, HTTP <see cref="Http"/>). Hérite d'<see cref="InvalidOperationException"/>
    /// comme les deux autres refus du registre (« cuenta-ya-abierta », « tope-de-clientes »).
    /// </summary>
    public sealed class MonocompteRefuse : InvalidOperationException
    {
        public VerdictMonocompte Verdict { get; }
        public int Http => Verdict.Motif == ServiceMonocompte.MotifVpn ? 403 : 409;

        public MonocompteRefuse(VerdictMonocompte verdict) : base(verdict.Motif) => Verdict = verdict;
    }

    /// <summary>
    /// Le monocompte (étape DL-13) [RF.11, S1.3, S1.4] : au ticket de jeu (le point de contrôle du launcher, DP-15),
    /// <b>1 compte en jeu par PC</b> et <b>1 par IP</b> ; le deuxième est refusé, le premier reste. Chaque règle a son
    /// réglage (<see cref="ReglagesMonocompte"/>, éteints au départ). Exceptions : « multicompte autorisé », compte de test,
    /// staff (l'un des deux comptes suffit), foyer déclaré pour l'IP (et pour le PC seulement si le réglage le dit), IP
    /// d'opérateur mobile pour l'IP. Les VPN et hébergeurs (listes de DP-05) sont refusés au ticket sauf la case du compte.
    /// La machine virtuelle est refusée avant (DL-09, <c>appareils.vm_refusee</c>) et les bannis par le point de contrôle
    /// (table de DP-21b) : ce service ne les rejuge pas.
    /// <para>Profil développement : rien ne bloque (journal « aurait refusé »), sauf <c>monocompte-local.json</c> [S9.16].</para>
    /// </summary>
    public sealed class ServiceMonocompte
    {
        public const string MotifPc = "monocompte-pc";
        public const string MotifIp = "monocompte-ip";
        public const string MotifVpn = "vpn";

        private const int TopeDejaDit = 4096;

        private readonly Func<ReglesMonocompte> _regles;
        private readonly Func<bool> _applique;
        private readonly Func<string, bool> _ipMobile;
        private readonly Func<DateTime> _maintenant;
        private readonly Action<string, long> _alerter;
        private readonly Action<string, long, object> _journal;
        private readonly ConcurrentDictionary<string, DateTime> _dejaDit = new(StringComparer.Ordinal);

        /// <param name="applique">Vrai si les refus s'appliquent (production, ou <c>monocompte-local.json</c>) : <see cref="MonocompteLocal.Applique()"/>.</param>
        /// <param name="ipMobile">L'adresse est celle d'un opérateur mobile (liste des bannissements, DP-43).</param>
        public ServiceMonocompte(Func<ReglesMonocompte>? regles = null, Func<bool>? applique = null, Func<string, bool>? ipMobile = null,
                                 Func<DateTime>? horloge = null, Action<string, long>? alerter = null, Action<string, long, object>? journal = null)
        {
            _regles = regles ?? ReglagesMonocompte.Actuelles;
            _applique = applique ?? MonocompteLocal.Applique;
            _ipMobile = ipMobile ?? IpMobile;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
            _alerter = alerter ?? ((texte, compte) => AlertesDuStaff.Alerter("monocompte", texte, compte));
            _journal = journal ?? ((quoi, compte, details) => ActivityJournal.Current.Write(quoi, compte, details: details));
        }

        /// <summary>L'adresse sous sa forme normale (IPv4 dans IPv6 ramenée à l'IPv4), vide si ce n'en est pas une.</summary>
        public static string IpNormale(string? ip) => Admin.SanctionsDuJeu.MagasinBannissements.IpNormale(ip);

        /// <summary>Les réseaux mobiles du fichier (DP-43) et ceux du réglage <c>bannissements.ip_mobiles</c>.</summary>
        public static bool IpMobile(string ip)
        {
            if (!IPAddress.TryParse(IpNormale(ip), out var a)) return false;
            if (Admin.SanctionsDuJeu.ReseauxMobiles.Contient(a)) return true;
            string liste;
            try { liste = Reglages.ReglagesServeur.Valeur("bannissements.ip_mobiles"); }
            catch (Exception) { return false; }
            foreach (string morceau in (liste ?? "").Split(new[] { ',', ';', ' ', '\n' },
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (morceau.Contains('/') ? IPNetwork.TryParse(morceau, out var reseau) && reseau.Contains(a)
                                          : IPAddress.TryParse(morceau, out var seule) && seule.Equals(a))
                    return true;
            }
            return false;
        }

        // ─── VPN ────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Le VPN au ticket de jeu [S1.17, S8.11] : la connexion le refuse déjà (<c>comptes.vpn_bloque_site</c>), mais un
        /// jeton de 30 jours rentre sans repasser par elle. <paramref name="vpnOuHebergeur"/> : ce que disent les listes.
        /// </summary>
        public VerdictMonocompte JugerVpn(ProfilMonocompte arrivant, string ip, bool vpnOuHebergeur, string codeAppareil, string idioma)
        {
            if (!vpnOuHebergeur || arrivant.Vpn) return VerdictMonocompte.Oui;
            var r = _regles();
            if (!r.VpnRefuse) return VerdictMonocompte.Oui;
            var refus = new VerdictMonocompte(false, MotifVpn, TextesMonocompte.Get(idioma, TextesMonocompte.JoueurVpn), 0, codeAppareil);
            return Conclure(r, arrivant.Id, refus, ip, TextesMonocompte.Get(null, TextesMonocompte.AlerteVpn, arrivant.Id, ip));
        }

        // ─── 1 par PC, 1 par IP ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Le deuxième compte : <paramref name="arrivant"/> demande un ticket depuis <paramref name="ip"/> et le PC
        /// <paramref name="appareil"/> (l'empreinte que la base garde), alors que <paramref name="enJeu"/> sont déjà là.
        /// <paramref name="profilDe"/> lit les cases d'un compte déjà en jeu (null : inconnu, compté comme un joueur).
        /// </summary>
        public VerdictMonocompte Juger(ProfilMonocompte arrivant, string ip, string appareil, string codeAppareil, string idioma,
                                       IEnumerable<EnJeu> enJeu, Func<long, ProfilMonocompte?> profilDe)
        {
            var r = _regles();
            if ((!r.ParPc && !r.ParIp) || arrivant.Exempte) return VerdictMonocompte.Oui;

            string monIp = IpNormale(ip);
            bool mobile = r.ParIp && monIp.Length > 0 && _ipMobile(monIp);
            long autrePc = 0, autreIp = 0;
            foreach (var autre in enJeu)
            {
                if (autre.Compte == arrivant.Id) continue;
                var p = profilDe(autre.Compte) ?? new ProfilMonocompte(autre.Compte);
                if (p.Exempte || p.CompteJoueur == arrivant.Id || arrivant.CompteJoueur == p.Id) continue;
                bool memeFoyer = arrivant.Foyer is long f && f > 0 && p.Foyer == f;

                if (r.ParPc && autrePc == 0 && appareil.Length > 0 && string.Equals(autre.Appareil, appareil, StringComparison.Ordinal)
                    && !(r.FoyerMemePc && memeFoyer))
                    autrePc = autre.Compte;
                if (r.ParIp && autreIp == 0 && monIp.Length > 0 && !mobile && !memeFoyer && IpNormale(autre.Ip) == monIp)
                    autreIp = autre.Compte;
            }

            if (autrePc != 0)
            {
                var refus = new VerdictMonocompte(false, MotifPc, Phrase(idioma, TextesMonocompte.JoueurPc, TextesMonocompte.JoueurPcSansCode, codeAppareil),
                                                  autrePc, codeAppareil);
                return Conclure(r, arrivant.Id, refus, monIp, TextesMonocompte.Get(null, TextesMonocompte.AlertePc, arrivant.Id, autrePc, Code(codeAppareil)));
            }
            if (autreIp != 0)
            {
                var refus = new VerdictMonocompte(false, MotifIp, Phrase(idioma, TextesMonocompte.JoueurIp, TextesMonocompte.JoueurIpSansCode, codeAppareil),
                                                  autreIp, codeAppareil);
                return Conclure(r, arrivant.Id, refus, monIp, TextesMonocompte.Get(null, TextesMonocompte.AlerteIp, arrivant.Id, autreIp, Code(codeAppareil)));
            }
            return VerdictMonocompte.Oui;
        }

        private static string Code(string code) => code.Length > 0 ? code : "?";

        private static string Phrase(string idioma, string avecCode, string sansCode, string code)
            => code.Length > 0 ? TextesMonocompte.Get(idioma, avecCode, code) : TextesMonocompte.Get(idioma, sansCode);

        /// <summary>
        /// Le refus est journalisé (et le staff prévenu) ; en développement sans <c>monocompte-local.json</c>, il est
        /// seulement noté et le ticket passe [S9.16].
        /// </summary>
        private VerdictMonocompte Conclure(ReglesMonocompte r, long compte, VerdictMonocompte refus, string ip, string alerte)
        {
            bool applique;
            try { applique = _applique(); }
            catch (Exception) { applique = true; }

            var details = new { motif = refus.Motif, autre = refus.AutreCompte, ip, code = refus.CodeAppareil, applique };
            if (!applique)
            {
                Ecrire("monocompte.aurait_refuse", compte, details);
                Console.WriteLine($"[Monocompte] Développement : le compte {compte} aurait été refusé ({refus.Motif}) ; rien n'est bloqué.");
                return VerdictMonocompte.Oui with { CoupeEnDeveloppement = true, Motif = refus.Motif, AutreCompte = refus.AutreCompte };
            }

            Ecrire("monocompte.refus", compte, details);
            Console.WriteLine($"[Monocompte] Ticket du compte {compte} refusé ({refus.Motif}, déjà en jeu : {refus.AutreCompte}).");
            if (r.Alertes && PremiereFois(refus.Motif + ":" + compte, r))
            {
                try { _alerter(alerte, compte); }
                catch (Exception ex) { Console.WriteLine($"[Monocompte] Alerte du staff impossible : {ex.GetType().Name}"); }
            }
            return refus;
        }

        private void Ecrire(string quoi, long compte, object details)
        {
            try { _journal(quoi, compte, details); }
            catch (Exception ex) { Console.WriteLine($"[Monocompte] Journal impossible : {ex.GetType().Name}"); }
        }

        private bool PremiereFois(string cle, ReglesMonocompte r)
        {
            DateTime maintenant = _maintenant();
            if (_dejaDit.TryGetValue(cle, out var dit) && maintenant - dit < TimeSpan.FromMinutes(Math.Max(1, r.AlerteRepetitionMinutes))) return false;
            if (_dejaDit.Count >= TopeDejaDit) _dejaDit.Clear();
            _dejaDit[cle] = maintenant;
            return true;
        }

        /// <summary>Les comptes en jeu d'une liste de lancements (pour <see cref="Juger"/>).</summary>
        public static IEnumerable<EnJeu> Depuis(IEnumerable<Network.ClientLaunchRegistry.Launch> lancements)
            => lancements.Select(l => new EnJeu(l.AccountId, l.Ip, l.Appareil));
    }
}
