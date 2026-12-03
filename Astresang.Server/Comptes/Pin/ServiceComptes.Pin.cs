using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Astresang.Server.Admin;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes.Pin;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Le code PIN côté compte (étape DP-29, cahier 3.4, décisions RF.14, RF.15, S1.5) : le seul endroit où il
    /// se vérifie. Le jeu (DL-14) demande <see cref="PinRequis"/> avant une action protégée, puis
    /// <see cref="VerifierPin"/> ou <see cref="CreerPin"/> ; le site passe par <see cref="RoutesPin"/>.
    /// Mode d'emploi : <c>docs\pin.md</c>.
    ///
    /// Les règles : demandé à la première action protégée, puis mémorisé 30 jours sur ce PC et cette connexion
    /// (même pays, même opérateur) ; redemandé sur un autre PC, un autre pays ou opérateur, après un changement
    /// de mot de passe, d'email ou de PIN, après « déconnecter partout » ou « Ce n'est pas moi » ; toujours
    /// pour supprimer un personnage ; à chaque connexion au jeu avec la case « toujours me demander le PIN ».
    /// 3 PIN faux : gel 1 h des actions à risque (<see cref="Restrictions"/>), email avec « C'est moi :
    /// débloquer » et « Ce n'est pas moi », ligne à l'historique, alerte du staff.
    /// </summary>
    public sealed partial class ServiceComptes
    {
        internal const string ButPinOublie = "pin_oublie";
        internal const string ButPinDebloquer = "pin_debloquer";

        /// <summary>Les actions qui demandent le PIN [S1.5]. Sans PIN : se balader, parler, combattre.</summary>
        public static readonly ActionControlee[] ActionsProtegees =
        {
            ActionControlee.Echanger, ActionControlee.Hdv, ActionControlee.ModeMarchand, ActionControlee.JeterDetruire,
            ActionControlee.SupprimerPersonnage, ActionControlee.DepenserOgrines,
        };

        private MagasinPin? _pins;
        private byte[]? _clePin;

        /// <summary>Les règles du PIN ; les tests en donnent d'autres.</summary>
        internal Func<ReglesPin> ReglesDuPin { get; set; } = ReglagesPin.Actuelles;

        public MagasinPin Pins => _pins ??= new MagasinPin(_m.Conexion);

        private byte[] ClePin => _clePin ??= HKDF.DeriveKey(HashAlgorithmName.SHA256, _cleCodes, 32, info: Encoding.UTF8.GetBytes("astresang comptes pin"));

        /// <summary>
        /// L'empreinte du PIN : HMAC-SHA-256 avec une clé tirée de celle des comptes (coffre Windows), le numéro du
        /// compte et un sel. Un PIN n'a que quelques chiffres : sans la clé, la base volée ne permet pas de les essayer.
        /// </summary>
        private string EmpreintePin(long compte, string sel, string pin)
            => Convert.ToHexStringLower(HMACSHA256.HashData(ClePin, Encoding.UTF8.GetBytes($"{compte}:{sel}:{pin}")));

        /// <summary>
        /// D1b-215 : ce que la base garde d'une IP de confiance, HMAC avec la clé du PIN et le numéro du compte (jamais
        /// l'IP en clair). Vide pour une IP inconnue.
        /// </summary>
        private string EmpreinteIp(long compte, string? ip)
        {
            string i = (ip ?? "").Trim();
            return i.Length == 0 ? "" : Convert.ToHexStringLower(HMACSHA256.HashData(ClePin, Encoding.UTF8.GetBytes($"ip:{compte}:{i}")));
        }

        private bool PinBon(PinLu lu, string pin)
            => lu.Defini && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(EmpreintePin(lu.Compte, lu.Sel, (pin ?? "").Trim())), Encoding.ASCII.GetBytes(lu.Empreinte!));

        /// <summary>Ce qui fait un bon PIN : que des chiffres, la bonne longueur, ni 0000 ni 1234.</summary>
        public static string? RefusFormePin(ReglesPin r, string? pin, string? langue = "fr")
        {
            string p = (pin ?? "").Trim();
            if (p.Length < r.LongueurMin || p.Length > r.LongueurMax || !p.All(ch => ch is >= '0' and <= '9'))
                return TextesPin.Get(langue, TextesPin.Forme, r.LongueurMin, r.LongueurMax);
            if (p.All(ch => ch == p[0])) return TextesPin.Get(langue, TextesPin.TousPareils);
            bool monte = true, descend = true;
            for (int i = 1; i < p.Length; i++)
            {
                if (p[i] - p[i - 1] != 1) monte = false;
                if (p[i - 1] - p[i] != 1) descend = false;
            }
            return monte || descend ? TextesPin.Get(langue, TextesPin.Suite) : null;
        }

        private ResultatGeste? RefusNouveauPin(ReglesPin r, string pin, string confirmation, string? langue = "fr")
        {
            string? forme = RefusFormePin(r, pin, langue);
            if (forme != null) return Non("pin-forme", forme);
            if ((pin ?? "").Trim() != (confirmation ?? "").Trim()) return Non("pin-confirmation", TextesPin.Get(langue, TextesPin.Confirmation));
            return null;
        }

        private void PoserPin(long compte, string pin, bool seulementSiAbsent, out bool ecrit)
        {
            string sel = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            ecrit = Pins.Ecrire(compte, EmpreintePin(compte, sel, pin.Trim()), sel, _maintenant(), seulementSiAbsent);
        }

        private Restriction? GelDuPin(long compte) => _restrictions.Actives(compte).FirstOrDefault(x => x.Genre == GenreRestriction.GelRisque);

        // ─── Pour le jeu (DL-14) ────────────────────────────────────────────────────────────

        /// <summary>
        /// Faut-il le PIN pour cette action, ici et maintenant ? Le jeu l'appelle avant chaque action protégée.
        /// Libre : rien à demander ; ADemander : <see cref="VerifierPin"/> ; ACreer : le compte n'a pas encore de
        /// PIN, <see cref="CreerPin"/> ; Gele : actions à risque bloquées, le message le dit ; Indisponible : la base
        /// ne répond pas, on ne laisse rien sortir.
        /// </summary>
        public DemandePin PinRequis(ContextePin ctx, ActionControlee action)
        {
            var rp = ReglesDuPin();
            if (!rp.Actif || !ActionsProtegees.Contains(action)) return DemandePin.Libre;
            try
            {
                var gel = GelDuPin(ctx.Compte);
                if (gel != null) return new DemandePin(EtatPin.Gele, "gele", Restrictions.Texte(gel, ctx.Langue, _maintenant()));

                var lu = Pins.Lire(ctx.Compte);
                if (lu == null || !lu.Defini)
                    return new DemandePin(EtatPin.ACreer, "pas-de-pin", TextesPin.Get(ctx.Langue, TextesPin.AChoisir));
                if (action == ActionControlee.SupprimerPersonnage)
                    return new DemandePin(EtatPin.ADemander, "toujours", TextesPin.Get(ctx.Langue, TextesPin.Toujours));
                return Memorise(ctx, lu, rp) ? DemandePin.Libre : new DemandePin(EtatPin.ADemander, "pin", TextesPin.Get(ctx.Langue, TextesPin.Entrer));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] PIN du compte {ctx.Compte} : {ex.Message}");
                return new DemandePin(EtatPin.Indisponible, "indisponible", TextesPin.Get(ctx.Langue, TextesPin.Indisponible));
            }
        }

        /// <summary>
        /// D1b-215 (DV.169) : faut-il le PIN à cette entrée en jeu ? Libre : PIN coupé, pas obligatoire, ou IP de
        /// confiance ; ACreer : le compte n'a pas de PIN, il le choisit maintenant (on ne joue pas sans) ; ADemander : le
        /// taper ; Gele : PIN faux de trop, le message le dit ; Indisponible : la base ne répond pas. Le staff suit la même
        /// règle. L'IP de confiance ne vaut plus après un changement de PIN, de mot de passe, d'email, « déconnecter
        /// partout », ni avec la case « toujours me demander le PIN ».
        /// </summary>
        public DemandePin PinALaConnexion(ContextePin ctx)
        {
            var rp = ReglesDuPin();
            if (!rp.Actif || !rp.Obligatoire) return DemandePin.Libre;
            try
            {
                var gel = GelDuPin(ctx.Compte);
                if (gel != null) return new DemandePin(EtatPin.Gele, "gele", Restrictions.Texte(gel, ctx.Langue, _maintenant()));
                var lu = Pins.Lire(ctx.Compte);
                if (lu == null || !lu.Defini)
                    return new DemandePin(EtatPin.ACreer, "pas-de-pin", TextesPin.Get(ctx.Langue, TextesPin.AChoisir));
                if (IpDeConfiance(ctx, lu, rp)) return DemandePin.Libre;
                return new DemandePin(EtatPin.ADemander, "entree", TextesPin.Get(ctx.Langue, TextesPin.Entrer));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] PIN à l'entrée en jeu du compte {ctx.Compte} : {ex.Message}");
                return new DemandePin(EtatPin.Indisponible, "indisponible", TextesPin.Get(ctx.Langue, TextesPin.Indisponible));
            }
        }

        private bool IpDeConfiance(ContextePin ctx, PinLu lu, ReglesPin rp)
        {
            if (!rp.MemoriserIp || rp.IpDureeJours <= 0 || lu.ToujoursDemander) return false;
            string ip = EmpreinteIp(ctx.Compte, ctx.Ip);
            if (ip.Length == 0) return false;
            var dates = Pins.Dates(ctx.Compte);
            DateTime maintenant = _maintenant();
            // Le réglage du moment compte aussi pour les IP déjà notées (baisser 30 jours à 7 vaut tout de suite).
            DateTime depuis = new[] { lu.DefiniLe, dates.MotDePasseChangeLe, dates.EmailChangeLe, dates.ToutDeconnecteLe,
                                      maintenant - TimeSpan.FromDays(rp.IpDureeJours) }
                .Where(d => d.HasValue).Select(d => d!.Value).DefaultIfEmpty(DateTime.MinValue).Max();
            return Pins.IpDeConfiance(ctx.Compte, ip, depuis, maintenant);
        }

        /// <summary>D1b-215 : le bon PIN vient d'être tapé ou choisi en jeu depuis cette IP, elle devient de confiance.</summary>
        private void NoterIpDeConfiance(ContextePin ctx, ReglesPin rp)
        {
            if (!rp.MemoriserIp || rp.IpDureeJours <= 0) return;
            string ip = EmpreinteIp(ctx.Compte, ctx.Ip);
            if (ip.Length == 0) return;
            try
            {
                DateTime maintenant = _maintenant();
                Pins.NoterIp(ctx.Compte, ip, maintenant, maintenant + TimeSpan.FromDays(rp.IpDureeJours));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] IP de confiance du compte {ctx.Compte} non notée : {ex.Message}");
            }
        }

        /// <summary>
        /// PC partagé (la case), PC sans empreinte ou mémorisation coupée : le PIN ne vaut que pour cette connexion au jeu.
        /// </summary>
        private static bool CetteConnexionSeulement(ContextePin ctx, PinLu? lu, ReglesPin rp)
            => lu?.ToujoursDemander == true || string.IsNullOrWhiteSpace(ctx.Appareil) || rp.MemorisationJours <= 0;

        /// <summary>Le PIN est-il mémorisé pour ce PC, cette connexion, depuis le dernier changement qui compte ?</summary>
        private bool Memorise(ContextePin ctx, PinLu lu, ReglesPin rp)
        {
            var dates = Pins.Dates(ctx.Compte);
            DateTime maintenant = _maintenant();
            bool cetteConnexion = CetteConnexionSeulement(ctx, lu, rp);
            if (cetteConnexion && string.IsNullOrWhiteSpace(ctx.SessionJeu)) return false;

            // Le réglage du moment compte aussi pour les PC déjà mémorisés (DP-45) : baisser 30 jours à 7 vaut tout de suite.
            DateTime fenetre = cetteConnexion
                ? maintenant - TimeSpan.FromHours(Math.Max(1, rp.MemorisationConnexionHeures))
                : maintenant - TimeSpan.FromDays(rp.MemorisationJours);
            DateTime depuis = new[] { lu.DefiniLe, dates.MotDePasseChangeLe, dates.EmailChangeLe, dates.ToutDeconnecteLe, fenetre }
                .Where(d => d.HasValue).Select(d => d!.Value).DefaultIfEmpty(DateTime.MinValue).Max();

            var lieu = Lieu(ctx.Ip);
            return Pins.Memorise(ctx.Compte, ctx.Appareil ?? "", lieu.Pays, lieu.Operateur, cetteConnexion ? ctx.SessionJeu : null, depuis, maintenant);
        }

        private void Memoriser(ContextePin ctx, ReglesPin rp)
        {
            var lu = Pins.Lire(ctx.Compte);
            bool cetteConnexion = CetteConnexionSeulement(ctx, lu, rp);
            if (cetteConnexion && string.IsNullOrWhiteSpace(ctx.SessionJeu)) return;
            var lieu = Lieu(ctx.Ip);
            DateTime maintenant = _maintenant();
            // Pour une seule connexion (PC partagé, PC inconnu), la ligne ne vit qu'un jour (réglable) : décocher la case
            // ensuite ne fait pas de ce PC un PC reconnu pour 30 jours (DP-45).
            TimeSpan duree = cetteConnexion ? TimeSpan.FromHours(Math.Max(1, rp.MemorisationConnexionHeures)) : TimeSpan.FromDays(rp.MemorisationJours);
            Pins.Memoriser(ctx.Compte, ctx.Appareil ?? "", lieu.Pays, lieu.Operateur, ctx.SessionJeu ?? "", maintenant, maintenant + duree);
        }

        /// <summary>
        /// Le joueur a tapé son PIN. Bon : il est mémorisé pour ce PC et cette connexion. Faux : un essai de moins ;
        /// au dernier, gel des actions à risque, email, alerte du staff. Pendant un gel, aucun essai n'est compté.
        /// </summary>
        public ResultatPin VerifierPin(ContextePin ctx, string pin)
        {
            var rp = ReglesDuPin();
            var gel = GelDuPin(ctx.Compte);
            if (gel != null) return ResultatPin.Non("gele", Restrictions.Texte(gel, ctx.Langue, _maintenant()), gel.Fin);

            var lu = Pins.Lire(ctx.Compte);
            if (lu == null || !lu.Defini) return ResultatPin.Non("pas-de-pin", TextesPin.Get(ctx.Langue, TextesPin.PasDePin));
            if (string.IsNullOrWhiteSpace(pin)) return ResultatPin.Non("pin-vide", TextesPin.Get(ctx.Langue, TextesPin.Vide));

            if (!PinBon(lu, pin)) return Echec(rp, ctx.Compte, ctx.Ip, "jeu", ctx.Langue);

            Pins.RemettreEssais(ctx.Compte);
            Memoriser(ctx, rp);
            NoterIpDeConfiance(ctx, rp);
            ActivityJournal.Current.Write("compte.pin_ok", ctx.Compte);
            return ResultatPin.Bien;
        }

        /// <summary>Un PIN faux : compté ; au dernier essai, le gel. Le texte dit combien il en reste.</summary>
        private ResultatPin Echec(ReglesPin rp, long compte, string ip, string ou, string? langue = "fr")
        {
            DateTime maintenant = _maintenant();
            int faux = Pins.NoterEchec(compte, maintenant, TimeSpan.FromHours(rp.OubliEssaisHeures));
            ActivityJournal.Current.Write("compte.pin_faux", compte, details: new { faux, ou });
            if (faux < rp.Essais)
            {
                int reste = rp.Essais - faux;
                return ResultatPin.Non("pin-faux", reste == 1 ? TextesPin.Get(langue, TextesPin.FauxUn) : TextesPin.Get(langue, TextesPin.FauxPlusieurs, reste), restants: reste);
            }

            var gel = GelerPin(rp, compte, ip, faux);
            // L'heure d'après le gel : avec celle d'avant, « 60 min » s'écrivait « 2 h » (arrondi au-dessus).
            return ResultatPin.Non("gele", Restrictions.Texte(gel, langue, _maintenant()), gel.Fin);
        }

        /// <summary>
        /// Les PIN faux de trop [RF.15] : actions à risque gelées (le jeu reste jouable), email d'alerte avec
        /// « C'est moi : débloquer » et « Ce n'est pas moi », ligne à l'historique, staff prévenu (compte, date,
        /// heure, IP, pays) [S1.7]. Les essais repartent de zéro : à la fin du gel, le joueur peut réessayer.
        /// </summary>
        private Restriction GelerPin(ReglesPin rp, long compte, string ip, int faux)
        {
            var r = _regles();
            DateTime maintenant = _maintenant();
            var gel = _restrictions.Poser(compte, GenreRestriction.GelRisque, TimeSpan.FromMinutes(r.GelMinutes), "PIN faux", "pin");
            Pins.RemettreEssais(compte);
            var lieu = Lieu(ip);
            Noter(compte, "pin_gele", faux.ToString(), ip);

            var c = _m.ParId(compte);
            if (c != null)
            {
                string debloquer = CreerLien(r, compte, ButPinDebloquer, "compte/pin-debloquer", TimeSpan.FromHours(rp.LienDeblocageHeures));
                Envoyer(r, compte, TextesPin.Gele, c.Email, TextesPin.PourGele(maintenant, faux, r.GelMinutes, lieu.Ville, lieu.Pays,
                    debloquer, rp.LienDeblocageHeures, LienPasMoi(r, compte)), alerte: true);
            }
            string ou = string.Join(", ", new[] { lieu.Ville, lieu.Pays }.Where(s => s.Length > 0));
            _alerteStaff(TextesPin.Get("fr", TextesPin.AlerteStaff, r.GelMinutes, faux, compte,
                c != null ? $" ({c.Login})" : "",
                maintenant.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture),
                maintenant.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                ip.Length > 0 ? ip : TextesPin.Get("fr", TextesPin.IpInconnue),
                ou.Length > 0 ? $", {ou}" : ""));
            return gel;
        }

        /// <summary>
        /// Le premier PIN du compte, choisi en jeu (cahier 3.4 : « créé à la première connexion »). Refusé si le
        /// compte en a déjà un : le changer passe par l'ancien, ou par l'email (« PIN oublié »).
        /// </summary>
        public ResultatPin CreerPin(ContextePin ctx, string pin, string confirmation)
        {
            var rp = ReglesDuPin();
            var refus = RefusNouveauPin(rp, pin, confirmation, ctx.Langue);
            if (refus != null) return ResultatPin.Non(refus.Motif, refus.Message);
            PoserPin(ctx.Compte, pin, seulementSiAbsent: true, out bool ecrit);
            if (!ecrit) return ResultatPin.Non("pin-existe", TextesPin.Get(ctx.Langue, TextesPin.Existe));
            Noter(ctx.Compte, "pin_cree", "jeu", ctx.Ip);
            Memoriser(ctx, rp);
            NoterIpDeConfiance(ctx, rp);
            return ResultatPin.Bien;
        }

        /// <summary>« Ce n'est pas moi » : le PIN est retiré avec tout le reste, le joueur en choisira un nouveau [S1.14].</summary>
        internal void RetirerPinApresPasMoi(long compte, string ip)
        {
            try
            {
                bool avait = Pins.Effacer(compte, _maintenant());
                Pins.Oublier(compte);
                if (avait) Noter(compte, "pin_retire", "pas moi", ip);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] PIN après « Ce n'est pas moi » sur le compte {compte} : {ex.Message}");
            }
        }

        // ─── Pour le site (RoutesPin) ───────────────────────────────────────────────────────

        public object EtatPinSite(long compte)
        {
            var rp = ReglesDuPin();
            var lu = Pins.Lire(compte);
            var gel = GelDuPin(compte);
            return new
            {
                actif = rp.Actif,
                defini = lu?.Defini == true,
                definiLe = lu?.DefiniLe,
                toujoursDemander = lu?.ToujoursDemander == true,
                gele = gel != null,
                geleJusque = gel?.Fin,
                messageGel = gel == null ? "" : Restrictions.Texte(gel, "fr", _maintenant()),
                pcMemorises = Pins.NombreMemorises(compte, _maintenant()),
                // D1b-215 : le PIN obligatoire à l'entrée en jeu et les IP de confiance.
                obligatoire = rp.Obligatoire,
                ipsDeConfiance = Pins.NombreIps(compte, _maintenant()),
                ipDureeJours = rp.MemoriserIp ? rp.IpDureeJours : 0,
                memorisationJours = rp.MemorisationJours,
                longueurMin = rp.LongueurMin,
                longueurMax = rp.LongueurMax,
                // Ce que la page dit des règles (DP-45 : plus de « 3 », « une heure », « 30 minutes » écrits en dur au site).
                essais = rp.Essais,
                gelMinutes = _regles().GelMinutes,
                lienOubliMinutes = rp.LienOubliMinutes,
                longueurMaxPossible = ReglagesPin.LongueurBorneMax,
            };
        }

        /// <summary>Le premier PIN, choisi sur le site : le mot de passe (et la 2FA) le protègent, comme les autres gestes sensibles.</summary>
        public ResultatGeste CreerPinSite(long compte, string pin, string confirmation, string motDePasse, string code2fa, string ip)
        {
            var rp = ReglesDuPin();
            var c = _m.ParId(compte);
            if (c == null) return Non("session", TextesPin.Get("fr", TextesPin.Session));
            var refus = RefusNouveauPin(rp, pin, confirmation);
            if (refus != null) return refus;
            var sensible = ActionSensible(c, motDePasse, code2fa, out _);
            if (sensible != null) return sensible;
            PoserPin(compte, pin, seulementSiAbsent: true, out bool ecrit);
            if (!ecrit) return Non("pin-existe", TextesPin.Get("fr", TextesPin.Existe));
            Noter(compte, "pin_cree", "site", ip);
            return Neutre;
        }

        /// <summary>Changer son PIN avec l'ancien. Un ancien faux compte comme un essai raté, gel compris.</summary>
        public ResultatGeste ChangerPin(long compte, string actuel, string nouveau, string confirmation, string ip)
        {
            var rp = ReglesDuPin();
            var gel = GelDuPin(compte);
            if (gel != null) return Non("gele", Restrictions.Texte(gel, "fr", _maintenant()));
            var lu = Pins.Lire(compte);
            if (lu == null || !lu.Defini) return Non("pas-de-pin", TextesPin.Get("fr", TextesPin.PasDePin));
            var refus = RefusNouveauPin(rp, nouveau, confirmation);
            if (refus != null) return refus;
            if (!PinBon(lu, actuel))
            {
                var e = Echec(rp, compte, ip, "site");
                return Non(e.Motif, e.Message);
            }

            PoserPin(compte, nouveau, seulementSiAbsent: false, out _);
            Noter(compte, "pin_change", "site", ip);
            var r = _regles();
            var c = _m.ParId(compte);
            Envoyer(r, compte, TextesPin.Change, c?.Email, TextesPin.PourChange(_maintenant(), TextesPin.Get("fr", TextesPin.ChangeDepuisSite), LienPasMoi(r, compte)), alerte: true);
            return Neutre;
        }

        /// <summary>La case « toujours me demander le PIN » (PC partagé) : cochée, les PC mémorisés sont oubliés.</summary>
        public ResultatGeste ChangerToujoursDemander(long compte, bool valeur, string ip)
        {
            Pins.ChangerToujoursDemander(compte, valeur);
            if (valeur) Pins.Oublier(compte);
            Noter(compte, valeur ? "pin_toujours" : "pin_memorise", "", ip);
            return Neutre;
        }

        /// <summary>
        /// « PIN oublié » depuis l'espace joueur : un lien par email pour en choisir un nouveau [S1.7]. Seulement si le
        /// compte a un PIN (DP-45) : le premier PIN se choisit avec le mot de passe (et la 2FA), jamais par un simple lien.
        /// </summary>
        public ResultatGeste PinOublie(long compte, string ip = "")
        {
            var rp = ReglesDuPin();
            var r = _regles();
            var c = _m.ParId(compte);
            if (c == null) return Non("session", TextesPin.Get("fr", TextesPin.Session));
            var lu = Pins.Lire(compte);
            if (lu == null || !lu.Defini) return Non("pas-de-pin", TextesPin.Get("fr", TextesPin.PasDePin));
            if (string.IsNullOrEmpty(c.Email)) return Non("email-manquant", TextesPin.Get("fr", TextesPin.EmailManquant));
            if (_m.EmailsDepuis(compte, _maintenant() - TimeSpan.FromHours(1)) >= r.EmailsParHeure)
                return Non("trop-d-emails", TextesPin.Get("fr", TextesPin.TropDEmails));
            string lien = CreerLien(r, compte, ButPinOublie, "compte/nouveau-pin", TimeSpan.FromMinutes(rp.LienOubliMinutes));
            Envoyer(r, compte, TextesPin.Oublie, c.Email, TextesPin.PourOublie(lien, rp.LienOubliMinutes));
            Noter(compte, "pin_oublie", "", ip ?? "");
            return Neutre;
        }

        /// <summary>
        /// Le lien d'un email : « PIN oublié » ou « C'est moi : débloquer ». Un nouveau PIN ; avec le second, le gel
        /// des actions à risque est levé aussi [S1.7]. Les PC mémorisés repartent de zéro (le PIN a changé).
        /// </summary>
        public ResultatGeste ReinitialiserPin(string jeton, string pin, string confirmation, string ip)
        {
            var rp = ReglesDuPin();
            var refus = RefusNouveauPin(rp, pin, confirmation);
            if (refus != null) return refus;

            string empreinte = Empreinte(jeton ?? "");
            DateTime maintenant = _maintenant();
            string? but = _m.JetonValide(empreinte, ButPinDebloquer, maintenant) ? ButPinDebloquer
                        : _m.JetonValide(empreinte, ButPinOublie, maintenant) ? ButPinOublie : null;
            if (but == null) return LienMort();
            var lu = _m.ConsommerJeton(empreinte, but, maintenant);
            if (lu == null) return LienMort();
            long compte = lu.Value.Compte;
            var c = _m.ParId(compte);
            if (c == null) return LienMort();

            PoserPin(compte, pin, seulementSiAbsent: false, out _);
            Pins.Oublier(compte);
            bool debloque = but == ButPinDebloquer && _restrictions.Lever(compte, GenreRestriction.GelRisque, "joueur : c'est moi") > 0;
            Noter(compte, but == ButPinDebloquer ? "pin_debloque" : "pin_reinitialise", "", ip);

            var r = _regles();
            Envoyer(r, compte, TextesPin.Change, c.Email, TextesPin.PourChange(maintenant, TextesPin.Get("fr", TextesPin.ChangeParLien), LienPasMoi(r, compte)), alerte: true);
            return Oui(new { bien = true, debloque, deblocage = but == ButPinDebloquer });
        }
    }
}

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>Ce que le jeu doit faire avant une action protégée.</summary>
    public enum EtatPin
    {
        /// <summary>Rien à demander : action non protégée, PIN coupé, ou déjà mémorisé ici.</summary>
        Libre,

        /// <summary>Demander le PIN, puis <c>VerifierPin</c>.</summary>
        ADemander,

        /// <summary>Le compte n'a pas encore de PIN : le faire choisir (<c>CreerPin</c>), deux fois.</summary>
        ACreer,

        /// <summary>Actions à risque gelées après des PIN ou des codes faux : le message dit pour combien de temps.</summary>
        Gele,

        /// <summary>La base ne répond pas : refuser l'action, le jeu continue.</summary>
        Indisponible,
    }

    /// <summary>
    /// Qui demande, d'où. <paramref name="Appareil"/> : l'empreinte du PC telle que la session du launcher la garde
    /// (<c>SessionLue.Appareil</c>) ; vide si on ne la connaît pas, alors le PIN ne vaut que pour cette connexion.
    /// <paramref name="SessionJeu"/> : ce qui distingue cette connexion au jeu de la suivante (un numéro de session).
    /// <paramref name="Langue"/> : la langue du client (« fr », « en », « es ») pour les messages rendus au jeu (DP-45).
    /// </summary>
    public sealed record ContextePin(long Compte, string Appareil = "", string Ip = "", string SessionJeu = "", string Langue = "fr");

    public sealed record DemandePin(EtatPin Etat, string Motif = "", string Message = "")
    {
        public static readonly DemandePin Libre = new(EtatPin.Libre);
    }

    /// <summary>
    /// La réponse à un PIN tapé. Motifs : <c>pin-faux</c> (avec <paramref name="EssaisRestants"/>), <c>gele</c>
    /// (avec <paramref name="GeleJusque"/>), <c>pas-de-pin</c>, <c>pin-vide</c>, <c>pin-forme</c>,
    /// <c>pin-confirmation</c>, <c>pin-existe</c>. Le message est en français et sert de clé de traduction.
    /// </summary>
    public sealed record ResultatPin(bool Ok, string Motif = "", string Message = "", int EssaisRestants = 0, DateTime? GeleJusque = null)
    {
        public static readonly ResultatPin Bien = new(true);

        public static ResultatPin Non(string motif, string message, DateTime? geleJusque = null, int restants = 0)
            => new(false, motif, message, restants, geleJusque);
    }

    /// <summary>
    /// Le raccourci du jeu (DL-14), comme <c>Restrictions.Verifier</c> : sans service des comptes (outils, tests qui
    /// n'en parlent pas), rien n'est demandé.
    /// </summary>
    public static class CodePin
    {
        public static DemandePin Requis(ContextePin ctx, ActionControlee action)
            => ServiceComptes.Actuel?.PinRequis(ctx, action) ?? DemandePin.Libre;

        public static ResultatPin Verifier(ContextePin ctx, string pin)
            => ServiceComptes.Actuel?.VerifierPin(ctx, pin) ?? ResultatPin.Bien;

        public static ResultatPin Creer(ContextePin ctx, string pin, string confirmation)
            => ServiceComptes.Actuel?.CreerPin(ctx, pin, confirmation) ?? ResultatPin.Bien;

        /// <summary>D1b-215 : le PIN à l'entrée en jeu (obligatoire). Sans service des comptes, rien n'est demandé.</summary>
        public static DemandePin ALaConnexion(ContextePin ctx)
            => ServiceComptes.Actuel?.PinALaConnexion(ctx) ?? DemandePin.Libre;
    }
}
