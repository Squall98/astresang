using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes.Appareils;
using Astresang.Server.Network;
using Astresang.Server.Securite.Monocompte;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Le monocompte au ticket de jeu (étape DL-13) [RF.11, S1.3, S1.4] et la déclaration d'un foyer par les codes
    /// d'appareil. Les règles sont dans <c>Securite\Monocompte</c> ; ici, ce que seuls les comptes savent : les cases du
    /// compte, le lieu de l'IP (VPN, DP-05), et l'historique des connexions où le refus est noté.
    /// </summary>
    public sealed partial class ServiceComptes
    {
        private ServiceMonocompte? _monocompte;

        /// <summary>Les règles du monocompte (réglages du panel, profil du serveur). Remplaçable par les tests.</summary>
        public ServiceMonocompte Monocompte
        {
            get => _monocompte ??= new ServiceMonocompte(horloge: _maintenant);
            set => _monocompte = value;
        }

        /// <summary>Ce que le monocompte lit d'un compte (null : inconnu).</summary>
        internal ProfilMonocompte? LireProfilMonocompte(long compte)
        {
            var c = _m.ParId(compte);
            return c == null ? null : new ProfilMonocompte(c.Id, c.Role, c.Multicompte, c.CompteTest, c.Foyer, c.CompteJoueur, c.Vpn);
        }

        /// <summary>
        /// Le ticket de jeu de ce compte, inscrit au registre des lancements après le VPN et le monocompte. Le point de
        /// contrôle de l'entrée (bannis, gel, ouverture) est passé avant, par l'appelant. Lève <see cref="MonocompteRefuse"/>
        /// (refus noté dans l'historique des connexions du compte), ou les refus du registre (compte déjà ouvert, plafond).
        /// </summary>
        /// <param name="empreintePc">L'empreinte du PC telle que la base la garde (celle de la session du launcher).</param>
        /// <param name="appareil">Ce que le launcher a envoyé (<c>m1.…</c>) : le code d'appareil du message en vient.</param>
        public ClientLaunchRegistry.Launch EnregistrerTicket(long compte, string hash, string idioma, string ip, TimeSpan validite,
                                                             string empreintePc, string appareil)
        {
            var arrivant = LireProfilMonocompte(compte) ?? new ProfilMonocompte(compte);
            string code = EmpreinteMaterielle.Lire(appareil)?.Code ?? "";
            var lieu = Lieu(ip);

            var vpn = Monocompte.JugerVpn(arrivant, ip, lieu.Infos is { } i && (i.Vpn || i.Hebergeur), code, idioma);
            if (!vpn.Permis) throw Refuse(compte, vpn, ip, lieu);

            VerdictMonocompte? refus = null;
            try
            {
                return ClientLaunchRegistry.RegisterTicket(compte, hash, idioma, ip, validite, empreintePc ?? "", enJeu =>
                {
                    var v = Monocompte.Juger(arrivant, ip, empreintePc ?? "", code, idioma, ServiceMonocompte.Depuis(enJeu), LireProfilMonocompte);
                    if (v.Permis) return null;
                    refus = v;
                    return new MonocompteRefuse(v);
                });
            }
            catch (MonocompteRefuse) when (refus != null)
            {
                // Noté hors du verrou du registre : l'historique des connexions est dans la base.
                throw Refuse(compte, refus, ip, lieu);
            }
        }

        private MonocompteRefuse Refuse(long compte, VerdictMonocompte v, string ip,
                                        (string Pays, string Ville, string Operateur, Securite.ListesIp.InfosIp? Infos) lieu)
        {
            try { _m.NoterConnexion(compte, _maintenant(), EspaceSession.Launcher, false, v.Motif, "", ip, lieu.Pays, lieu.Ville, lieu.Operateur); }
            catch (Exception ex) { Console.WriteLine($"[Comptes] Refus du monocompte non noté pour le compte {compte} : {ex.GetType().Name}"); }
            return new MonocompteRefuse(v);
        }

        // ─── Le foyer déclaré par les codes d'appareil [S1.4] ───────────────────────────────

        /// <summary>
        /// Le staff relie les comptes d'un foyer par les codes d'appareil que les joueurs lui ont donnés (« Copier mon code
        /// d'appareil ») : un code par PC, au moins deux PC différents (S1.4). Tous les comptes vus sur ces PC prennent le
        /// même numéro de foyer : le plus petit foyer qu'ils ont déjà, sinon le plus petit numéro de compte. Noté sur chaque
        /// compte. Le panel l'appellera depuis la fiche (route au plan) ; <see cref="ChangerFoyer"/> reste pour un compte seul.
        /// </summary>
        /// <summary>Depuis la fiche d'un compte : un des codes au moins doit être celui d'un PC de ce compte.</summary>
        public ResultatGeste DeclarerFoyer(long compte, IEnumerable<string> codesAppareil, string qui)
            => TraiterFoyer(compte, codesAppareil, qui, _ => true, ecrire: true);

        public ResultatGeste DeclarerFoyer(IEnumerable<string> codesAppareil, string qui)
            => TraiterFoyer(null, codesAppareil, qui, _ => true, ecrire: true);

        internal ResultatGeste TraiterFoyer(long? compte, IEnumerable<string> codesAppareil, string qui,
                                            Func<long, bool> peutAgirSur, bool ecrire)
        {
            var codes = (codesAppareil ?? Array.Empty<string>())
                .Select(c => (c ?? "").Trim().ToUpperInvariant()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (codes.Count < 2) return Non("foyer-codes", TextesMonocompte.Get(null, TextesMonocompte.FoyerCodes));

            // Vérifie la migration des appareils avant de prendre le verrou d'écriture de la base des comptes.
            _ = Materiel.Magasin;
            using var connexion = _m.Ouvrir();
            using var transaction = connexion.BeginTransaction(deferred: !ecrire);
            var comptes = new SortedSet<long>();
            string? inconnu = null;
            foreach (string code in codes)
            {
                var lignes = MagasinAppareils.ParCode(transaction, code);
                if (lignes.Count == 0) inconnu ??= code;
                foreach (var l in lignes) comptes.Add(l.Compte);
            }

            if (compte is { } cible && !comptes.Contains(cible))
                return Non("foyer-codes", TextesMonocompte.Get(null, TextesMonocompte.FoyerCodes));
            if (inconnu != null) return Non("code-inconnu", TextesMonocompte.Get(null, TextesMonocompte.FoyerInconnu, inconnu));
            var lus = comptes.Select(id => MagasinComptes.ParId(transaction, id)).Where(c => c != null).Select(c => c!).ToList();
            if (lus.Count == 0) return Non("code-inconnu", TextesMonocompte.Get(null, TextesMonocompte.FoyerInconnu, codes[0]));
            if (lus.Any(c => !peutAgirSur(c.Id))) return Non("rang", "");
            if (!ecrire) return Neutre;
            long foyer = lus.Where(c => c.Foyer is > 0).Select(c => c.Foyer!.Value).DefaultIfEmpty(lus.Min(c => c.Id)).Min();

            foreach (var c in lus)
                if (!MagasinComptes.Mettre(transaction, c.Id, ("Foyer", foyer)))
                    return Non("code-inconnu", TextesMonocompte.Get(null, TextesMonocompte.FoyerInconnu, codes[0]));
            transaction.Commit();
            foreach (var c in lus)
                Noter(c.Id, "foyer", TextesMonocompte.Get(null, TextesMonocompte.FoyerNote, foyer, qui, string.Join(", ", codes)), "");
            return Oui(new { foyer, comptes = lus.Select(c => c.Id).ToList(), codes });
        }
    }
}
