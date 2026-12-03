using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>
    /// Étape D1b-215 (décision DV.169) : le code PIN <b>obligatoire</b> à l'entrée en jeu. Remplace la proposition
    /// repoussable de D1b-208 (<see cref="PropositionPin"/>, qui ne sert plus que si <c>pin.obligatoire</c> est coupé).
    /// <list type="bullet">
    /// <item><b>Première entrée</b> d'un personnage d'un compte sans PIN : la fenêtre du PIN en jeu s'ouvre en mode
    /// « choisir » (deux fois), sans « plus tard ».</item>
    /// <item><b>Ensuite</b>, à chaque entrée en jeu : mode « saisir », sauf depuis une IP de confiance du compte (le bon PIN
    /// y a été tapé il y a moins de <c>pin.ip_duree_jours</c>, réglage <c>pin.memoriser_ip</c>). PIN faux : la même limite
    /// d'essais et le même gel que partout (<c>pin.essais</c>).</item>
    /// <item><b>On ne joue pas sans</b> : tant que le PIN n'est pas tapé, les gestes du jeu (<c>pin.jeu.gestes_retenus</c> :
    /// marcher, changer de carte, attaquer, cliquer un PNJ ou un élément, zaap, havre-sac…) sont retenus et la fenêtre se
    /// rouvre (au plus une fois toutes les <c>pin.jeu.relance_secondes</c>). Une marche retenue remet le personnage sur sa
    /// case (comme les autres refus de marche). Le chat reste libre (demander de l'aide), et le retour à l'écran des
    /// personnages aussi : rien ne bloque le client.</item>
    /// <item>Le staff suit la même règle. Les actions protégées (<see cref="PinEnJeu.ExigerAsync"/>) ne changent pas.</item>
    /// </list>
    /// Choix prudents : en combat (reconnexion dans un combat), rien n'est retenu, la fenêtre attend la carte d'après ;
    /// base des comptes en panne : le jeu reste jouable (les actions protégées, elles, restent refusées).
    /// Journal : « [PIN] … obligatoire … ».
    /// </summary>
    public static class PinObligatoire
    {
        /// <summary>Les gestes que le verrou peut retenir (les routes existent pour tous ; le réglage choisit lesquels).</summary>
        internal static readonly string[] GestesPossibles =
        {
            Op.Jrw, Op.Jqk, Op.Hqa, Op.Iwo, Op.Iov, Op.Ioy, Op.Kea, Op.Hjc, Op.Jbn, Op.Iyc,
        };

        internal sealed class EtatObligatoire
        {
            public readonly object Verrou = new();
            /// <summary>Le PIN n'est pas encore tapé à cette entrée en jeu : le jeu est retenu.</summary>
            public bool Retenu;
            /// <summary>La fenêtre est à ouvrir à la prochaine carte affichée.</summary>
            public bool AOuvrir;
            public DateTime DerniereOuverture = DateTime.MinValue;
        }

        private static int _branche;

        /// <summary>Branché au démarrage des comptes (<c>ModuleComptes</c>).</summary>
        internal static void Brancher()
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            Accroches.EntreeDansLeMonde += s =>
            {
                try { Decider(s); }
                catch (Exception ex) { Console.WriteLine($"[PIN] PIN obligatoire à l'entrée : {ex.Message}"); }
            };
            Accroches.CarteAffichee += async (s, carte) =>
            {
                try { await SurCarteAsync(s); }
                catch (Exception ex) { Console.WriteLine($"[PIN] PIN obligatoire, fenêtre non ouverte : {ex.Message}"); }
            };
        }

        /// <summary>Le PIN obligatoire est-il en service (PIN actif et <c>pin.obligatoire</c>) ?</summary>
        public static bool Actif()
        {
            try
            {
                var r = ServiceComptes.Actuel?.ReglesDuPin();
                return r != null && r.Actif && r.Obligatoire;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// À l'entrée dans le monde : faut-il le PIN ? Oui : le jeu est retenu dès maintenant et la fenêtre s'ouvrira à la
        /// première carte affichée. Rend l'état trouvé (pour les tests et le journal).
        /// </summary>
        public static EtatPin Decider(GameSession s)
        {
            if (s == null || s.AccountId <= 0) return EtatPin.Libre;
            var d = CodePin.ALaConnexion(PinEnJeu.Contexte(s));
            if (d.Etat is EtatPin.Libre or EtatPin.Indisponible)
            {
                if (d.Etat == EtatPin.Indisponible)
                    Console.WriteLine($"[PIN] Compte {s.AccountId} : PIN obligatoire non vérifiable (base), le jeu reste ouvert.");
                EtatModules.Retirer<EtatObligatoire>(s);
                return d.Etat;
            }
            var e = EtatModules.De<EtatObligatoire>(s);
            lock (e.Verrou) { e.Retenu = true; e.AOuvrir = true; e.DerniereOuverture = DateTime.MinValue; }
            Console.WriteLine($"[PIN] Compte {s.AccountId} : PIN obligatoire à l'entrée en jeu " +
                              (d.Etat == EtatPin.ACreer ? "(à choisir)." : d.Etat == EtatPin.ADemander ? "(à taper, IP inconnue)." : $"({d.Motif})."));
            return d.Etat;
        }

        /// <summary>Le jeu est-il retenu sur cette connexion (PIN obligatoire pas encore tapé) ?</summary>
        public static bool Retenu(GameSession s)
        {
            var e = s == null ? null : EtatModules.SiPresent<EtatObligatoire>(s);
            if (e == null) return false;
            lock (e.Verrou) return e.Retenu;
        }

        /// <summary>Ce geste est-il retenu maintenant ? (condition des routes, doit être rapide)</summary>
        internal static bool Retient(GameSession s, string type)
            => s != null && s.IsInWorld && Retenu(s) && !Occupation.EnCombat(s) && ReglagesPinObligatoire.GesteRetenu(type);

        private static async Task SurCarteAsync(GameSession s)
        {
            var e = EtatModules.SiPresent<EtatObligatoire>(s);
            if (e == null || Occupation.EnCombat(s)) return;
            bool ouvrir;
            lock (e.Verrou)
            {
                ouvrir = e.Retenu && e.AOuvrir;
                if (ouvrir) e.AOuvrir = false;
            }
            if (ouvrir) await OuvrirAsync(s, "carte affichée", forcer: true);
        }

        /// <summary>
        /// Ouvre (ou rouvre) la fenêtre selon l'état du moment : choisir, saisir, ou seulement le message du gel. Sans
        /// <paramref name="forcer"/>, au plus une fois toutes les <c>pin.jeu.relance_secondes</c>.
        /// </summary>
        internal static async Task OuvrirAsync(GameSession s, string raison, bool forcer = false)
        {
            var e = EtatModules.SiPresent<EtatObligatoire>(s);
            if (e == null || !s.TieneCliente) return;
            DateTime maintenant = PinEnJeu.Maintenant();
            lock (e.Verrou)
            {
                if (!e.Retenu) return;
                if (!forcer && (maintenant - e.DerniereOuverture).TotalSeconds < ReglagesPinObligatoire.RelanceSecondes()) return;
                e.DerniereOuverture = maintenant;
            }

            var ctx = PinEnJeu.Contexte(s);
            var d = CodePin.ALaConnexion(ctx);
            string langue = ctx.Langue;
            switch (d.Etat)
            {
                case EtatPin.Libre:
                case EtatPin.Indisponible:
                    Lever(s, d.Etat == EtatPin.Libre ? "plus rien à demander" : "base des comptes en panne");
                    return;
                case EtatPin.Gele:
                    Console.WriteLine($"[PIN] Compte {s.AccountId} : jeu retenu, PIN gelé ({raison}).");
                    await PinEnJeu.DireAsync(s, TextesPinJeu.Get(langue, TextesPinJeu.ObligatoireGele) + " " + d.Message);
                    return;
            }

            var regles = ReglesDuMoment();
            string avis = d.Etat == EtatPin.ACreer
                ? TextesPinJeu.Get(langue, TextesPinJeu.ObligatoireChoisir, regles.LongueurMin, regles.LongueurMax)
                : TextesPinJeu.Get(langue, TextesPinJeu.ObligatoireEntrer);
            Console.WriteLine($"[PIN] Compte {s.AccountId} : fenêtre du PIN obligatoire ({(d.Etat == EtatPin.ACreer ? "choisir" : "saisir")}, {raison}).");
            await PinEnJeu.OuvrirALaConnexionAsync(s, d, avis, () =>
            {
                Lever(s, d.Etat == EtatPin.ACreer ? "PIN choisi" : "bon PIN");
                return Task.CompletedTask;
            });
        }

        /// <summary>Après un PIN faux, refusé ou une fenêtre expirée : si le jeu est retenu, la fenêtre se rouvre.</summary>
        internal static async Task ApresEchecAsync(GameSession s, string raison)
        {
            if (s == null || !Retenu(s)) return;
            var d = CodePin.ALaConnexion(PinEnJeu.Contexte(s));
            if (d.Etat == EtatPin.Gele) return;   // le message du gel vient d'être dit
            await OuvrirAsync(s, raison, forcer: true);
        }

        /// <summary>Le PIN est tapé (ou plus rien à demander) : le jeu est rendu.</summary>
        internal static void Lever(GameSession s, string raison)
        {
            var e = EtatModules.SiPresent<EtatObligatoire>(s);
            if (e == null) return;
            lock (e.Verrou)
            {
                if (!e.Retenu) return;
                e.Retenu = false;
                e.AOuvrir = false;
            }
            Console.WriteLine($"[PIN] Compte {s.AccountId} : PIN obligatoire réglé ({raison}), le jeu est ouvert.");
            try { ActivityJournal.Current.Write("compte.pin_entree", s.AccountId, s.CharacterId, new { raison }); }
            catch (Exception) { }
        }

        /// <summary>
        /// Un geste retenu : rien n'est fait, le joueur le lit, la fenêtre se rouvre. Une marche ou un changement de carte
        /// remet le personnage sur sa case (le jeu a déjà dessiné le pas) ; la fenêtre revient avec la carte rechargée.
        /// </summary>
        internal static async Task RetenirAsync(ContexteMessage c)
        {
            var s = c.Session;
            string langue = s.State.Language;
            Console.WriteLine($"[PIN] Compte {s.AccountId} : {c.Type} retenu, PIN obligatoire pas encore tapé.");
            bool marche = c.Type == Op.Jrw || c.Type == Op.Jqk;
            if (marche && c.Stream != null)
            {
                var e = EtatModules.SiPresent<EtatObligatoire>(s);
                if (e != null) lock (e.Verrou) e.AOuvrir = true;
                await TeleportHandler.ToMapAsync(c.Stream, s.State.MapId, s.State.CellId, casePosee: true);
                return;
            }
            await PinEnJeu.DireAsync(s, TextesPinJeu.Get(langue, TextesPinJeu.ObligatoireRetenu));
            await OuvrirAsync(s, $"geste {c.Type}");
        }

        private static ReglesPin ReglesDuMoment()
        {
            try { return ServiceComptes.Actuel?.ReglesDuPin() ?? new ReglesPin(); }
            catch (Exception) { return new ReglesPin(); }
        }
    }

    /// <summary>D1b-215 : les gestes retenus tant que le PIN obligatoire n'est pas tapé (une route à condition par geste).</summary>
    internal sealed class RoutesPinObligatoire : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            foreach (string type in PinObligatoire.GestesPossibles)
            {
                string t = type;
                yield return new RouteMessage(t, "code PIN obligatoire : geste retenu tant que le PIN n'est pas tapé", PinObligatoire.RetenirAsync)
                { Prend = c => PinObligatoire.Retient(c.Session, t) };
            }
        }
    }

    /// <summary>Les réglages du jeu retenu par le PIN obligatoire (D1b-215), au panel avec ceux du PIN.</summary>
    internal sealed class ReglagesPinObligatoire : IDeclareReglages
    {
        public const string Relance = "pin.jeu.relance_secondes";
        public const string Gestes = "pin.jeu.gestes_retenus";

        /// <summary>Valeur de repli : tous les gestes possibles.</summary>
        internal static readonly string GestesRepli = string.Join(",", PinObligatoire.GestesPossibles);

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Code PIN";
            yield return Reglage.Nombre(Relance, module,
                "Secondes au moins entre deux réouvertures de la fenêtre du PIN obligatoire quand le joueur essaie de jouer sans l'avoir tapé.", 5, 1, 120);
            yield return Reglage.Texte(Gestes, module,
                "Messages du jeu retenus tant que le PIN obligatoire n'est pas tapé, séparés par des virgules (jrw marcher, jqk changer de carte, " +
                "hqa attaquer, iwo élément, iov et ioy PNJ, kea achat, hjc zaap, jbn havre-sac, iyc plan astral). Le chat n'est jamais retenu.", GestesRepli);
        }

        internal static int RelanceSecondes()
        {
            try { return (int)Math.Clamp(ReglagesServeur.Entier(Relance), 1, 120); }
            catch (Exception) { return 5; }
        }

        private static string? _lu;
        private static HashSet<string> _gestes = new(PinObligatoire.GestesPossibles, StringComparer.Ordinal);

        internal static bool GesteRetenu(string type)
        {
            string valeur;
            try { valeur = ReglagesServeur.Valeur(Gestes); }
            catch (Exception) { valeur = GestesRepli; }
            if (!ReferenceEquals(valeur, _lu) && valeur != _lu)
            {
                _gestes = new HashSet<string>(valeur.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                                    .Select(Aiguillage.Nettoyer), StringComparer.Ordinal);
                _lu = valeur;
            }
            return _gestes.Contains(type);
        }
    }
}
