using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>
    /// Le code PIN en jeu (étape DL-14, décisions RF.14, S1.5, cahier 3.4) : la fenêtre du PIN et son branchement sur
    /// les actions protégées. Le PIN lui-même (vérifier, mémoriser, geler) reste dans <see cref="ServiceComptes"/>
    /// (DP-29, <c>docs\pin.md</c>) ; ici, seulement le chemin du jeu.
    ///
    /// <list type="bullet">
    /// <item><b>La fenêtre</b> : celle du client pour les codes de maison et de coffre (<c>PasswordPopup</c>, chiffres
    /// masqués, 8 au plus), ouverte par <c>kia</c> ; le client rend le code par <c>khv</c> (entrer) ou <c>izq</c>
    /// (choisir), le serveur répond <c>khu</c> (bon ou faux). Une ligne d'information dit ce qui est demandé (« Entrez
    /// votre code PIN », « Choisissez votre code PIN »). Aucun mod nécessaire.</item>
    /// <item><b>Qui demande</b> : <see cref="ExigerAsync"/> dans les gestes du jeu (détruire, poubelle, supprimer un
    /// personnage) ; <see cref="PourLaGarde"/> pour tout ce qui passe par <see cref="GardeTransactions"/> (échange, HDV,
    /// mode marchand, coffres, maisons, percepteurs) dès qu'un objet ou des kamas quittent le compte.</item>
    /// <item><b>D'où</b> : l'empreinte du PC vient du ticket du launcher (<see cref="ClientLaunchRegistry.Launch.Appareil"/>),
    /// l'IP aussi ; la connexion au jeu, de la session ; la langue, du client.</item>
    /// <item><b>Après le bon PIN</b> : le geste reprend tout seul quand on sait le refaire (détruire, poubelle, fenêtre
    /// de suppression) ; sinon le joueur le refait, et le PIN est déjà mémorisé.</item>
    /// <item><b>Suppression d'un personnage</b> : toujours le PIN ; le bon PIN donne une seule suppression, pour ce
    /// personnage, pendant <c>pin.jeu.suppression_secondes</c>.</item>
    /// </list>
    /// Journal : « [PIN] … ».
    /// </summary>
    public static class PinEnJeu
    {
        /// <summary>Ce que la fenêtre attend.</summary>
        internal enum Attente { Rien, Entrer, Choisir, Confirmer }

        /// <summary>L'état du PIN pour une connexion (fenêtre ouverte, suppression permise).</summary>
        internal sealed class EtatPinJeu
        {
            public readonly object Verrou = new();
            public Attente Mode;
            public ActionControlee Action;
            public Func<Task>? Reprendre;
            public string Premier = "";
            public DateTime Jusque;
            // La fenêtre de suppression d'un personnage (correctif DL-17) : ce qu'elle attend, pour quel personnage, jusqu'à quand.
            public Attente SupMode;
            public long SupPersonnage;
            public string SupPremier = "";
            public DateTime SupJusque;
        }

        /// <summary>
        /// La question mise dans la fenêtre de suppression du client (<c>kvn</c> f2, avec f3 vrai : un champ de réponse).
        /// </summary>
        public sealed record QuestionSuppression(string Texte);

        /// <summary>
        /// Après la confirmation (<c>kvu</c>) : permise ou non ; si non, <see cref="Redemander"/> rouvre la fenêtre avec le
        /// motif (PIN faux, à confirmer…), seul endroit où le joueur peut le lire à l'écran des personnages.
        /// </summary>
        public sealed record VerdictSuppression(bool Permise, QuestionSuppression? Redemander);

        /// <summary>La fenêtre du client ne prend pas plus de 8 chiffres (<c>PasswordPopup</c>, docs\maisons.md).</summary>
        public const int ChiffresMaxFenetre = 8;

        /// <summary>L'horloge (les tests la fixent).</summary>
        internal static Func<DateTime> Maintenant { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// D'où vient ce compte : l'empreinte du PC et l'IP du ticket du launcher. Les tests en donnent d'autres.
        /// </summary>
        internal static Func<long, (string Appareil, string Ip)> Lancement { get; set; } = LancementDuRegistre;

        private static (string, string) LancementDuRegistre(long compte)
            => ClientLaunchRegistry.TryGetByAccount(compte, out var l) && l != null ? (l.Appareil ?? "", l.Ip ?? "") : ("", "");

        /// <summary>Le contexte du PIN pour cette connexion au jeu.</summary>
        public static ContextePin Contexte(GameSession s)
        {
            var (appareil, ip) = Lancement(s.AccountId);
            // D1b-215 : sans ticket du launcher (IP inconnue), l'IP de la connexion au jeu.
            if (string.IsNullOrWhiteSpace(ip)) ip = s.State.ClientIp ?? "";
            return new ContextePin(s.AccountId, appareil, ip, s.Id.ToString("N"), Langue(s.State.Language));
        }

        private static string Langue(string? l) => l is "en" or "es" ? l : "fr";

        // ─── Les gestes du jeu ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Avant une action protégée. Vrai : rien à demander, l'appelant continue. Faux : la fenêtre du PIN est ouverte
        /// (ou l'action est refusée, gel ou base en panne, le motif est dit) ; l'appelant s'arrête sans rien changer.
        /// <paramref name="reprendre"/> : refait le geste après le bon PIN (null : le joueur le refait).
        /// </summary>
        public static async Task<bool> ExigerAsync(GameSession? s, ActionControlee action, Func<Task>? reprendre)
        {
            if (s == null || s.AccountId <= 0) return true;   // les gestes refusent déjà un compte non résolu
            var d = CodePin.Requis(Contexte(s), action);
            switch (d.Etat)
            {
                case EtatPin.Libre:
                    return true;
                case EtatPin.ADemander:
                case EtatPin.ACreer:
                    if (!s.TieneCliente) { Console.WriteLine($"[PIN] Compte {s.AccountId} : {action} refusé, pas de fenêtre possible."); return false; }
                    await OuvrirAsync(s, d, action, reprendre, avecAvis: true);
                    return false;
                default:
                    Console.WriteLine($"[PIN] Compte {s.AccountId} : {action} refusé ({d.Motif}).");
                    await AvisAsync(s, d.Message);
                    return false;
            }
        }

        /// <summary>
        /// L'appel de <see cref="GardeTransactions"/> (son étape 3) : null si rien à demander, sinon le texte du refus,
        /// que l'appelant montre déjà au joueur. Le PIN n'est demandé qu'à qui donne (<see cref="Transaction.De"/>), et
        /// seulement si un objet ou des kamas quittent son compte ; banque et vente aux PNJ : jamais. Sans connexion au
        /// jeu pour ce compte (outils, staff), rien n'est demandé.
        /// </summary>
        public static string? PourLaGarde(Transaction t)
        {
            var action = GardeTransactions.Action(t.Genre);
            if (action == null || t.De.Compte <= 0) return null;
            bool sort = (t.Objets?.Count ?? 0) > 0 || t.Kamas > 0;
            if (!sort) return null;
            var s = SessionDe(t.De);
            if (s == null) return null;

            var d = CodePin.Requis(Contexte(s), action.Value);
            switch (d.Etat)
            {
                case EtatPin.Libre:
                    return null;
                case EtatPin.ADemander:
                case EtatPin.ACreer:
                    if (!s.TieneCliente) return TextesPinJeu.Get(s.State.Language, TextesPinJeu.SansFenetre);
                    // L'appelant dit déjà le texte : la fenêtre s'ouvre sans seconde ligne.
                    var ouverture = OuvrirAsync(s, d, action.Value, null, avecAvis: false);
                    _ = ouverture.ContinueWith(x => Console.WriteLine($"[PIN] Fenêtre non ouverte : {x.Exception?.GetBaseException().Message}"),
                                               TaskContinuationOptions.OnlyOnFaulted);
                    return d.Message;
                default:
                    Console.WriteLine($"[PIN] Compte {t.De.Compte} : {t.Genre} refusé ({d.Motif}).");
                    return d.Message;
            }
        }

        /// <summary>La connexion au jeu de celui qui donne : celle de ce message si c'est lui, sinon celle de son personnage.</summary>
        private static GameSession? SessionDe(Partie p)
        {
            var ici = SessionContext.Actual;
            if (ici != null && ici.AccountId == p.Compte && (p.Personnage <= 0 || ici.CharacterId == p.Personnage)) return ici;
            if (p.Personnage <= 0) return null;
            var s = SessionRegistry.FindByCharacter(p.Personnage);
            return s != null && s.AccountId == p.Compte ? s : null;
        }

        // ─── La suppression d'un personnage ─────────────────────────────────────────────────

        // Correctif DL-17 : à l'écran des personnages, la fenêtre des codes de maison (kia) n'existe pas (le client ne
        // l'écoute que dans le monde). Le PIN se tape donc dans la fenêtre de suppression elle-même : sa « question
        // secrète » (kvn f2/f3) ; la confirmation (kvu f2) en rend l'empreinte (EmpreinteSuppression).

        /// <summary>
        /// Au clic sur la corbeille (<c>kwa</c>) : la question à poser dans la fenêtre de suppression, ou null si le PIN
        /// n'est pas demandé (coupé, pas de service des comptes). Toujours demandé sinon, même mémorisé (RF.14). Sans PIN :
        /// le joueur le choisit ici (deux fois). Gel ou base en panne : la question dit pourquoi, et rien ne passera.
        /// </summary>
        public static QuestionSuppression? PreparerSuppression(GameSession? s, long compte, long personnage)
        {
            var ctx = s != null && s.AccountId == compte ? Contexte(s) : new ContextePin(compte);
            var d = CodePin.Requis(ctx, ActionControlee.SupprimerPersonnage);
            if (d.Etat == EtatPin.Libre) return null;
            string langue = ctx.Langue;
            if (s == null) return new QuestionSuppression(TextesPinJeu.Get(langue, TextesPinJeu.SansFenetre));

            var (mode, texte) = d.Etat switch
            {
                EtatPin.ADemander => (Attente.Entrer, TextesPinJeu.Get(langue, TextesPinJeu.SuppressionQuestion)),
                EtatPin.ACreer => (Attente.Choisir, TextesPinJeu.Get(langue, TextesPinJeu.SuppressionChoisir, Regles().LongueurMin, Regles().LongueurMax)),
                _ => (Attente.Rien, d.Message),
            };
            var e = EtatModules.De<EtatPinJeu>(s);
            lock (e.Verrou)
            {
                e.SupMode = mode;
                e.SupPersonnage = personnage;
                e.SupPremier = "";
                e.SupJusque = Maintenant() + TimeSpan.FromSeconds(ReglagesPinJeu.SuppressionSecondes());
            }
            Console.WriteLine($"[PIN] Compte {compte} : suppression de {personnage}, " +
                              (mode == Attente.Choisir ? "PIN à choisir dans la fenêtre de suppression."
                             : mode == Attente.Entrer ? "PIN demandé dans la fenêtre de suppression."
                             : $"refusée ({d.Motif})."));
            return new QuestionSuppression(texte);
        }

        /// <summary>
        /// La confirmation (<c>kvu</c>) : <paramref name="empreinte"/> est son champ 2. Permise seulement après le bon PIN tapé
        /// dans la fenêtre ouverte pour CE personnage, une fois, dans le délai (<c>pin.jeu.suppression_secondes</c>) ; ou si
        /// le PIN n'est pas demandé. Un PIN faux compte comme partout (3 : gel).
        /// </summary>
        public static async Task<VerdictSuppression> ConfirmerSuppressionAsync(GameSession? s, long compte, long personnage, string? empreinte)
        {
            var ctx = s != null && s.AccountId == compte ? Contexte(s) : new ContextePin(compte);
            if (CodePin.Requis(ctx, ActionControlee.SupprimerPersonnage).Etat == EtatPin.Libre) return new VerdictSuppression(true, null);
            if (s == null) return new VerdictSuppression(false, null);
            string langue = ctx.Langue;

            var e = EtatModules.De<EtatPinJeu>(s);
            Attente mode;
            string premier;
            lock (e.Verrou)
            {
                mode = e.SupPersonnage == personnage && personnage > 0 && Maintenant() <= e.SupJusque ? e.SupMode : Attente.Rien;
                premier = e.SupPremier;
                bool garder = mode == Attente.Choisir;   // seul « choisir » attend une seconde saisie
                e.SupMode = Attente.Rien;                // une seule confirmation par fenêtre
                e.SupPremier = "";
                if (!garder) e.SupPersonnage = 0;
            }
            if (mode == Attente.Rien)
            {
                Console.WriteLine($"[PIN] Compte {compte} : suppression de {personnage} refusée (pas de fenêtre du PIN ouverte pour lui).");
                var q = PreparerSuppression(s, compte, personnage);
                return new VerdictSuppression(false, q == null ? null : new QuestionSuppression(TextesPinJeu.Get(langue, TextesPinJeu.Expire) + " " + q.Texte));
            }

            var regles = Regles();
            string? pin = await Task.Run(() => EmpreinteSuppression.Trouver(personnage, empreinte, regles.LongueurMin, regles.LongueurMax)).ConfigureAwait(false);

            if (mode == Attente.Choisir)
            {
                string? refus = pin == null ? TextesPinJeu.Get(langue, TextesPinJeu.SuppressionIllisible)
                              : ServiceComptes.RefusFormePin(regles, pin, langue);
                if (refus != null)
                {
                    Rouvrir(e, Attente.Choisir, personnage, "");
                    return new VerdictSuppression(false, new QuestionSuppression(refus + " " +
                        TextesPinJeu.Get(langue, TextesPinJeu.SuppressionChoisir, regles.LongueurMin, regles.LongueurMax)));
                }
                Rouvrir(e, Attente.Confirmer, personnage, pin!);
                Console.WriteLine($"[PIN] Compte {compte} : suppression de {personnage}, PIN choisi, à confirmer.");
                return new VerdictSuppression(false, new QuestionSuppression(TextesPinJeu.Get(langue, TextesPinJeu.SuppressionConfirmer)));
            }

            if (mode == Attente.Confirmer)
            {
                var c = CodePin.Creer(ctx, premier, pin ?? "");
                Console.WriteLine($"[PIN] Compte {compte} : suppression de {personnage}, PIN {(c.Ok ? "créé" : $"non créé ({c.Motif})")}.");
                if (c.Ok) return new VerdictSuppression(true, null);   // tapé deux fois à l'instant : la suppression passe
                Rouvrir(e, Attente.Choisir, personnage, "");
                return new VerdictSuppression(false, new QuestionSuppression(c.Message + " " +
                    TextesPinJeu.Get(langue, TextesPinJeu.SuppressionChoisir, regles.LongueurMin, regles.LongueurMax)));
            }

            // Entrer. Une empreinte qui ne colle à aucun PIN possible compte comme un PIN faux (jamais comme « rien tapé »).
            var r = CodePin.Verifier(ctx, pin ?? "?");
            Console.WriteLine($"[PIN] Compte {compte} : suppression de {personnage}, PIN " +
                              (r.Ok ? "bon." : $"refusé ({r.Motif}{(r.EssaisRestants > 0 ? $", encore {r.EssaisRestants}" : "")}){(pin == null ? " (empreinte sans PIN possible)" : "")}."));
            if (r.Ok) return new VerdictSuppression(true, null);
            if (r.Motif == "pin-faux" && r.EssaisRestants > 0)
            {
                Rouvrir(e, Attente.Entrer, personnage, "");
                return new VerdictSuppression(false, new QuestionSuppression(r.Message + " " + TextesPinJeu.Get(langue, TextesPinJeu.SuppressionQuestion)));
            }
            return new VerdictSuppression(false, new QuestionSuppression(r.Message));   // gel : la fenêtre le dit, rien ne passera
        }

        /// <summary>
        /// Le personnage dont la fenêtre de suppression attend le PIN sur cette connexion (0 : aucune). Vu en jeu (recette
        /// DL-17b) : quand le serveur rouvre la fenêtre (PIN à confirmer, PIN faux), le client renvoie <c>kvu</c> sans le
        /// numéro du personnage (il l'avait oublié en recevant la liste) ; la suppression reprend alors celui-ci.
        /// </summary>
        public static long SuppressionEnAttente(GameSession? s)
        {
            if (s == null) return 0;
            var e = EtatModules.SiPresent<EtatPinJeu>(s);
            if (e == null) return 0;
            lock (e.Verrou)
                return e.SupMode != Attente.Rien && Maintenant() <= e.SupJusque ? e.SupPersonnage : 0;
        }

        private static void Rouvrir(EtatPinJeu e, Attente mode, long personnage, string premier)
        {
            lock (e.Verrou)
            {
                e.SupMode = mode;
                e.SupPersonnage = personnage;
                e.SupPremier = premier;
                e.SupJusque = Maintenant() + TimeSpan.FromSeconds(ReglagesPinJeu.SuppressionSecondes());
            }
        }

        private static ReglesPin Regles()
        {
            try { return ServiceComptes.Actuel?.ReglesDuPin() ?? ReglagesPin.Actuelles(); }
            catch (Exception) { return new ReglesPin(); }
        }

        // ─── La fenêtre ─────────────────────────────────────────────────────────────────────

        /// <summary>Une fenêtre du PIN attend-elle un code sur cette connexion ?</summary>
        public static bool FenetreOuverte(GameSession s)
        {
            var e = EtatModules.SiPresent<EtatPinJeu>(s);
            if (e == null) return false;
            lock (e.Verrou) return e.Mode != Attente.Rien;
        }

        private static async Task OuvrirAsync(GameSession s, DemandePin d, ActionControlee action, Func<Task>? reprendre, bool avecAvis)
        {
            var mode = d.Etat == EtatPin.ACreer ? Attente.Choisir : Attente.Entrer;
            var e = EtatModules.De<EtatPinJeu>(s);
            lock (e.Verrou)
            {
                e.Mode = mode;
                e.Action = action;
                e.Reprendre = reprendre;
                e.Premier = "";
                e.Jusque = Maintenant() + TimeSpan.FromSeconds(ReglagesPinJeu.FenetreSecondes());
            }
            Console.WriteLine($"[PIN] Compte {s.AccountId} : {(mode == Attente.Choisir ? "PIN à choisir" : "PIN demandé")} pour {action}" +
                              (d.Motif == "toujours" ? " (toujours pour une suppression)." : "."));
            if (avecAvis) await AvisAsync(s, d.Message);
            await FenetreAsync(s, mode);
        }

        /// <summary>
        /// D1b-208 : la fenêtre « choisir » ouverte par la proposition à la connexion (<see cref="PropositionPin"/>).
        /// Rien à reprendre : après le PIN choisi, pas de « refaites votre action ».
        /// </summary>
        internal static async Task OuvrirPourProposerAsync(GameSession s, DemandePin d, string avis)
        {
            await AvisAsync(s, avis);
            await OuvrirAsync(s, d, ActionControlee.Hdv, () => Task.CompletedTask, avecAvis: false);
        }

        /// <summary>
        /// D1b-215 (DV.169) : la fenêtre du PIN obligatoire à l'entrée en jeu (<see cref="PinObligatoire"/>), « choisir »
        /// (deux fois) ou « saisir ». <paramref name="reprendre"/> lève le verrou après le bon PIN.
        /// </summary>
        internal static async Task OuvrirALaConnexionAsync(GameSession s, DemandePin d, string avis, Func<Task> reprendre)
        {
            await AvisAsync(s, avis);
            await OuvrirAsync(s, d, ActionControlee.Hdv, reprendre, avecAvis: false);
        }

        /// <summary>D1b-215 : une ligne d'information au joueur (la même que celles du PIN).</summary>
        internal static Task DireAsync(GameSession s, string texte) => AvisAsync(s, texte);

        private static Task FenetreAsync(GameSession s, Attente mode)
            => s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.FenetreCode,
                ProtocoleMaisons.Code(mode == Attente.Entrer ? ProtocoleMaisons.CodeEntrer : ProtocoleMaisons.CodeChanger, ChiffresFenetre())));

        /// <summary>Les cases de la fenêtre : le PIN le plus long permis, sans dépasser ce que la fenêtre du client prend.</summary>
        internal static int ChiffresFenetre()
        {
            int max = 6;
            try { max = ServiceComptes.Actuel?.ReglesDuPin().LongueurMax ?? ReglagesPin.Actuelles().LongueurMax; }
            catch (Exception) { }
            return Math.Clamp(max, 1, ChiffresMaxFenetre);
        }

        /// <summary>
        /// Le code tapé dans la fenêtre (khv ou izq : le sens vient de ce que la fenêtre attendait). Bon : <c>khu</c> bon, le
        /// geste reprend. Faux : <c>khu</c> faux et le message (essais qui restent, ou le gel) ; le joueur refait son geste.
        /// </summary>
        internal static async Task CodeTapeAsync(GameSession s, string? code)
        {
            var e = EtatModules.SiPresent<EtatPinJeu>(s);
            if (e == null) return;
            Attente mode;
            Func<Task>? reprendre;
            string premier;
            ActionControlee action;
            lock (e.Verrou)
            {
                mode = e.Mode;
                if (mode == Attente.Rien) return;
                reprendre = e.Reprendre;
                premier = e.Premier;
                action = e.Action;
                bool perime = Maintenant() > e.Jusque;
                // Un code ne sert qu'une fois : la fenêtre est fermée avant de le vérifier (deux khv d'affilée ne comptent pas double).
                e.Mode = Attente.Rien;
                e.Reprendre = null;
                e.Premier = "";
                if (perime)
                {
                    mode = Attente.Rien;
                }
                else if (mode == Attente.Choisir)
                {
                    e.Premier = (code ?? "").Trim();
                }
            }
            string langue = s.State.Language;
            if (mode == Attente.Rien)
            {
                await ReponseAsync(s, bon: false);
                await AvisAsync(s, TextesPinJeu.Get(langue, TextesPinJeu.Expire));
                await PinObligatoire.ApresEchecAsync(s, "fenêtre expirée");   // D1b-215 : le PIN obligatoire se redemande
                return;
            }

            var ctx = Contexte(s);
            if (mode == Attente.Choisir)
            {
                var regles = ServiceComptes.Actuel?.ReglesDuPin() ?? new ReglesPin();
                string? refus = ServiceComptes.RefusFormePin(regles, code, ctx.Langue);
                if (refus != null)
                {
                    lock (e.Verrou) e.Premier = "";
                    await ReponseAsync(s, bon: false);
                    await AvisAsync(s, refus);
                    await PinObligatoire.ApresEchecAsync(s, "PIN refusé (forme)");
                    return;
                }
                // Le même code une seconde fois : la fenêtre se rouvre pour la confirmation.
                lock (e.Verrou)
                {
                    e.Mode = Attente.Confirmer;
                    e.Action = action;
                    e.Reprendre = reprendre;
                    e.Jusque = Maintenant() + TimeSpan.FromSeconds(ReglagesPinJeu.FenetreSecondes());
                }
                await AvisAsync(s, TextesPinJeu.Get(langue, TextesPinJeu.Confirmer));
                await FenetreAsync(s, Attente.Choisir);
                return;
            }

            ResultatPin r = mode == Attente.Confirmer ? CodePin.Creer(ctx, premier, code ?? "") : CodePin.Verifier(ctx, code ?? "");
            Console.WriteLine($"[PIN] Compte {s.AccountId} : {(mode == Attente.Confirmer ? "PIN choisi" : "PIN tapé")} pour {action}, " +
                              (r.Ok ? "bon." : $"refusé ({r.Motif}{(r.EssaisRestants > 0 ? $", encore {r.EssaisRestants}" : "")})."));
            await ReponseAsync(s, r.Ok);
            if (!r.Ok)
            {
                await AvisAsync(s, r.Message);
                await PinObligatoire.ApresEchecAsync(s, $"PIN refusé ({r.Motif})");
                return;
            }

            string ok = mode == Attente.Confirmer ? TextesPinJeu.Get(langue, TextesPinJeu.Cree)
                      : TextesPinJeu.Get(langue, reprendre != null ? TextesPinJeu.Accepte : TextesPinJeu.AccepteRefaire);
            if (mode == Attente.Confirmer && reprendre == null) ok += " " + TextesPinJeu.Get(langue, TextesPinJeu.AccepteRefaire);
            await AvisAsync(s, ok);
            if (reprendre == null) return;
            try { await reprendre(); }
            catch (Exception ex) { Console.WriteLine($"[PIN] Compte {s.AccountId} : le geste {action} n'a pas repris : {ex.Message}"); }
        }

        private static Task ReponseAsync(GameSession s, bool bon)
            => s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.ResultatCode,
                ProtocoleMaisons.ReponseCode(bon ? ProtocoleMaisons.CodeBon : ProtocoleMaisons.CodeFaux)));

        private static async Task AvisAsync(GameSession s, string texte)
        {
            if (string.IsNullOrEmpty(texte)) return;
            try { await s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte))); }
            catch (Exception ex) { Program.LogDebug($"[PIN] Avis non envoyé : {ex.Message}"); }
        }

        /// <summary>Pour les tests.</summary>
        internal static void Vider()
        {
            Maintenant = () => DateTime.UtcNow;
            Lancement = LancementDuRegistre;
        }
    }

    /// <summary>
    /// Les codes tapés dans la fenêtre du PIN (DL-14) : <c>khw</c> (« Saisie du code », vu en jeu le 21/11), <c>khv</c> et <c>izq</c>, pris seulement quand une fenêtre du PIN
    /// attend sur cette connexion (sinon ils vont aux maisons, comme avant). Aussi à l'écran des personnages (suppression).
    /// </summary>
    internal sealed class RoutesPinEnJeu : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ProtocoleMaisons.UtiliserCode, "code PIN : le code tapé", c =>
                PinEnJeu.CodeTapeAsync(c.Session, ProtocoleMaisons.Texte(ConnectionProtocol.ReadPayload(c.Payload, ProtocoleMaisons.UtiliserCode), 1)))
            { Prend = c => PinEnJeu.FenetreOuverte(c.Session), DansLeMonde = false };
            yield return new RouteMessage(ProtocoleMaisons.CodeSaisi, "code PIN : le code tapé (saisie)", c =>
                PinEnJeu.CodeTapeAsync(c.Session, ProtocoleMaisons.Texte(ConnectionProtocol.ReadPayload(c.Payload, ProtocoleMaisons.CodeSaisi), 1)))
            { Prend = c => PinEnJeu.FenetreOuverte(c.Session), DansLeMonde = false };
            yield return new RouteMessage(ProtocoleMaisons.ChangerCode, "code PIN : le code choisi", c =>
                PinEnJeu.CodeTapeAsync(c.Session, ProtocoleMaisons.Texte(ConnectionProtocol.ReadPayload(c.Payload, ProtocoleMaisons.ChangerCode), 1)))
            { Prend = c => PinEnJeu.FenetreOuverte(c.Session), DansLeMonde = false };
        }
    }

    /// <summary>Les réglages de la fenêtre du PIN en jeu (DL-14), au panel avec ceux du PIN.</summary>
    internal sealed class ReglagesPinJeu : IDeclareReglages
    {
        public const string Fenetre = "pin.jeu.fenetre_secondes";
        public const string Suppression = "pin.jeu.suppression_secondes";

        public IEnumerable<Reglage> Declarer()
        {
            const string module = "Code PIN";
            yield return Reglage.Nombre(Fenetre, module,
                "Secondes pendant lesquelles la fenêtre du code PIN en jeu attend le code (après : refaire l'action).", 120, 10, 900);
            yield return Reglage.Nombre(Suppression, module,
                "Secondes pendant lesquelles un bon code PIN permet de confirmer la suppression d'un personnage (une seule).", 120, 10, 900);
        }

        internal static int FenetreSecondes() => Lire(Fenetre, 120);

        internal static int SuppressionSecondes() => Lire(Suppression, 120);

        private static int Lire(string cle, int repli)
        {
            try { return (int)Math.Clamp(ReglagesServeur.Entier(cle), 10, 900); }
            catch (Exception) { return repli; }
        }
    }
}
