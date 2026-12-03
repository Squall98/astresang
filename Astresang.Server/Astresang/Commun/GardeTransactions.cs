using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>Les façons dont un objet ou des kamas changent de mains.</summary>
    public enum GenreTransaction
    {
        /// <summary>Échange entre deux joueurs (D1b-14).</summary>
        Echange,
        /// <summary>Hôtel des ventes : mise en vente, achat (D1b-13).</summary>
        Hdv,
        /// <summary>Mode marchand : vente sur la carte (D1b-15).</summary>
        ModeMarchand,
        /// <summary>Banque du compte (D1b-14) : même compte, jamais un autre.</summary>
        Banque,
        /// <summary>Coffre de guilde, de maison, percepteur (D1b-17, D1b-18, D1b-37).</summary>
        Coffre,
        /// <summary>Vente à un PNJ marchand (D1b-29) : l'objet sort du jeu.</summary>
        VentePnj,
    }

    /// <summary>Un côté de la transaction : un compte et un de ses personnages (0 = aucun : PNJ, HDV, coffre).</summary>
    public sealed record Partie(long Compte, long Personnage);

    /// <summary>Un objet qui passe : sa ligne, son modèle, combien, et ses effets tels qu'en base.</summary>
    public sealed record ObjetTransfere(long Uid, int Gid, int Quantite, string? Effets);

    /// <summary>
    /// Une transaction à vérifier : qui donne, qui reçoit (null : personne de précis, l'HDV, un PNJ,
    /// un coffre commun), ce qui passe.
    /// </summary>
    public sealed record Transaction(GenreTransaction Genre, Partie De, Partie? Vers, IReadOnlyList<ObjetTransfere> Objets, long Kamas = 0)
    {
        public long VenteHdv { get; init; }
    }

    /// <summary>Pourquoi une transaction est refusée. <see cref="Aucun"/> : permise.</summary>
    public enum MotifRefus { Aucun, Restriction, ObjetLie, CodePin, BaseEnPanne }

    /// <summary>La réponse de la garde.</summary>
    public sealed record VerdictGarde(MotifRefus Motif, string Texte = "", long CompteVise = 0, ObjetTransfere? Objet = null)
    {
        public static readonly VerdictGarde Oui = new(MotifRefus.Aucun);
        public bool Permis => Motif == MotifRefus.Aucun;
    }

    /// <summary>Un objet a changé de propriétaire (publié par <see cref="GardeTransactions.Conclure"/>).</summary>
    public sealed record ChangementProprietaire(GenreTransaction Genre, Partie De, Partie? Vers, ObjetTransfere Objet, DateTime Quand);

    /// <summary>Des kamas ont changé de mains.</summary>
    public sealed record ChangementKamas(GenreTransaction Genre, Partie De, Partie? Vers, long Kamas, DateTime Quand)
    {
        public long VenteHdv { get; init; }
    }

    /// <summary>
    /// La garde des transactions (étape D1b-02) : le point unique par lequel passe tout ce qui fait
    /// changer un objet ou des kamas de propriétaire (échange, HDV, mode marchand, banque, coffres,
    /// vente aux PNJ). Chaque étape qui code une de ces transactions appelle <see cref="Verifier"/>
    /// avant, puis <see cref="Conclure"/> une fois faite.
    ///
    /// <list type="number">
    /// <item><b>Restrictions</b> (DP-07) : compte gelé, délai de 24 h après un changement d'email ou de
    /// mot de passe, gel d'une heure après des codes faux. Échange, HDV et mode marchand sont
    /// contrôlés pour les deux côtés.</item>
    /// <item><b>Objets liés</b> (<see cref="ObjetsLies"/>) : un objet lié au personnage ne le quitte
    /// jamais ; un objet lié au compte reste dans le compte (banque permise) [S6.3].</item>
    /// <item><b>Code PIN</b> (DL-14, <c>Comptes\Pin\PinEnJeu.cs</c>) : demandé à qui donne, dès qu'un objet ou des
    /// kamas quittent son compte ; la fenêtre du PIN s'ouvre chez lui et le texte du refus le dit. Mémorisé ensuite
    /// (RF.14) : le joueur refait son geste et il passe. Banque et vente aux PNJ : jamais de PIN.</item>
    /// </list>
    ///
    /// <see cref="Conclure"/> publie <see cref="ObjetChangeDeProprietaire"/> et <see cref="KamasChangentDeMains"/> :
    /// la frise des actions de DP-27 s'y abonne [S1.18].
    /// </summary>
    public static class GardeTransactions
    {
        /// <summary>Un objet a changé de propriétaire. Abonnés : la frise des actions (DP-27).</summary>
        public static event Action<ChangementProprietaire>? ObjetChangeDeProprietaire;

        /// <summary>Des kamas ont changé de mains.</summary>
        public static event Action<ChangementKamas>? KamasChangentDeMains;

        /// <summary>
        /// Le code PIN (branché par DL-14) : null = pas de PIN demandé, sinon le texte à montrer au joueur.
        /// Par défaut <see cref="Comptes.Pin.PinEnJeu.PourLaGarde"/> ; sans service des comptes, rien n'est demandé.
        /// </summary>
        public static Func<Transaction, string?> DemandePin { get; set; } = PinParDefaut;

        private static string? PinParDefaut(Transaction t) => Comptes.Pin.PinEnJeu.PourLaGarde(t);

        /// <summary>L'horloge (les tests la fixent).</summary>
        internal static Func<DateTime> Maintenant { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// Peut-elle se faire ? <paramref name="langue"/> : celle du joueur qui la demande, pour le texte.
        /// Ne change rien : seul l'appelant fait la transaction.
        /// </summary>
        public static VerdictGarde Verifier(Transaction t, string? langue = null)
        {
            ArgumentNullException.ThrowIfNull(t);
            DateTime maintenant = Maintenant();

            // 1. Les restrictions de chaque compte concerné.
            var action = Action(t.Genre);
            if (action.HasValue)
            {
                foreach (long compte in ComptesControles(t))
                {
                    var v = Restrictions.Verifier(compte, action.Value);
                    if (!v.Permis)
                    {
                        string texte = compte == t.De.Compte
                            ? v.Message(langue, maintenant)
                            : TexteAutre(langue);
                        return Noter(t, new VerdictGarde(MotifRefus.Restriction, texte, compte));
                    }
                }
            }

            // 2. Les objets liés.
            foreach (var objet in t.Objets ?? Array.Empty<ObjetTransfere>())
            {
                Liaison liaison;
                try { liaison = ObjetsLies.De(objet.Gid, objet.Effets, maintenant); }
                catch (Exception ex)
                {
                    // Base en panne : rien ne sort, comme dans Restrictions.
                    Console.WriteLine($"[Garde] Objet {objet.Gid} : {ex.Message}");
                    return Noter(t, new VerdictGarde(MotifRefus.BaseEnPanne, TexteGenerique(langue), t.De.Compte, objet));
                }
                if (!Permis(liaison, t))
                    return Noter(t, new VerdictGarde(MotifRefus.ObjetLie, TexteLie(liaison, langue), t.De.Compte, objet));
            }

            // 3. Le code PIN (DL-14).
            string? pin = null;
            try { pin = DemandePin(t); }
            catch (Exception ex) { Console.WriteLine($"[Garde] Code PIN : {ex.Message}"); pin = TexteGenerique(langue); }
            if (pin != null) return Noter(t, new VerdictGarde(MotifRefus.CodePin, pin, t.De.Compte));

            return VerdictGarde.Oui;
        }

        /// <summary>
        /// La transaction est faite : publie un changement par objet, et un pour les kamas. À appeler
        /// après l'écriture en base, jamais avant.
        /// </summary>
        public static void Conclure(Transaction t)
        {
            ArgumentNullException.ThrowIfNull(t);
            DateTime quand = Maintenant();
            foreach (var objet in t.Objets ?? Array.Empty<ObjetTransfere>())
                Publier(ObjetChangeDeProprietaire, new ChangementProprietaire(t.Genre, t.De, t.Vers, objet, quand));
            if (t.Kamas != 0)
                Publier(KamasChangentDeMains, new ChangementKamas(t.Genre, t.De, t.Vers, t.Kamas, quand) { VenteHdv = t.VenteHdv });
        }

        /// <summary>
        /// Montre le motif d'un refus au joueur, dans sa langue : la ligne d'information que voient les
        /// réponses aux commandes. Rien si c'est permis.
        /// </summary>
        public static async Task DireAuJoueurAsync(NetworkStream stream, VerdictGarde verdict)
        {
            if (verdict.Permis || string.IsNullOrEmpty(verdict.Texte)) return;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(verdict.Texte)));
        }

        /// <summary>L'action que Restrictions contrôle pour ce genre de transaction, ou null.</summary>
        internal static ActionControlee? Action(GenreTransaction genre) => genre switch
        {
            GenreTransaction.Echange => ActionControlee.Echanger,
            GenreTransaction.Hdv => ActionControlee.Hdv,
            GenreTransaction.ModeMarchand => ActionControlee.ModeMarchand,
            // Le coffre de guilde ou de maison fait sortir des objets du compte : comme un échange.
            GenreTransaction.Coffre => ActionControlee.Echanger,
            // Banque (même compte) et vente aux PNJ (l'objet sort du jeu) : rien à contrôler ici.
            _ => null,
        };

        /// <summary>Si un objet de cette liaison peut faire cette transaction.</summary>
        internal static bool Permis(Liaison liaison, Transaction t) => liaison switch
        {
            Liaison.Libre => true,
            // Lié au personnage : il ne le quitte jamais (ni banque, ni coffre) ; le vendre à un PNJ le détruit, c'est permis.
            Liaison.Personnage => t.Genre == GenreTransaction.VentePnj,
            // Lié au compte : seulement vers un personnage du même compte (banque, échange entre ses personnages), ou au PNJ.
            Liaison.Compte => t.Genre switch
            {
                GenreTransaction.Banque or GenreTransaction.VentePnj => true,
                GenreTransaction.Hdv or GenreTransaction.ModeMarchand or GenreTransaction.Coffre => false,
                _ => t.Vers != null && t.Vers.Compte == t.De.Compte && t.De.Compte > 0,
            },
            _ => false,
        };

        private static IEnumerable<long> ComptesControles(Transaction t)
        {
            if (t.De.Compte > 0) yield return t.De.Compte;
            if (t.Vers != null && t.Vers.Compte > 0 && t.Vers.Compte != t.De.Compte) yield return t.Vers.Compte;
        }

        private static VerdictGarde Noter(Transaction t, VerdictGarde v)
        {
            Console.WriteLine($"[Garde] {t.Genre} refusé pour le compte {t.De.Compte} : {v.Motif}" +
                              (v.Objet != null ? $" (objet {v.Objet.Gid})" : "") +
                              (v.CompteVise != t.De.Compte ? $" (compte {v.CompteVise})" : ""));
            try
            {
                ActivityJournal.Current.Write("garde.refus", t.De.Compte, t.De.Personnage,
                    new { genre = t.Genre.ToString(), motif = v.Motif.ToString(), vers = t.Vers?.Compte, objet = v.Objet?.Gid, compte = v.CompteVise });
            }
            catch { }
            return v;
        }

        private static void Publier<T>(Action<T>? abonnes, T valeur)
        {
            if (abonnes == null) return;
            foreach (var abonne in abonnes.GetInvocationList().Cast<Action<T>>())
            {
                try { abonne(valeur); }
                catch (Exception ex) { Console.WriteLine($"[Garde] Un abonné ({abonne.Method.DeclaringType?.Name}) a planté : {ex.Message}"); }
            }
        }

        private static string TexteLie(Liaison liaison, string? langue) => (liaison, langue) switch
        {
            (Liaison.Personnage, "es") => "Este objeto está ligado a tu personaje: no puede salir de él.",
            (Liaison.Personnage, "en") => "This item is bound to your character: it cannot leave it.",
            (Liaison.Personnage, _) => "Cet objet est lié à votre personnage : il ne peut pas le quitter.",
            (_, "es") => "Este objeto está ligado a tu cuenta: no se puede intercambiar ni vender.",
            (_, "en") => "This item is bound to your account: it cannot be traded or sold.",
            _ => "Cet objet est lié à votre compte : il ne s'échange pas et ne se vend pas.",
        };

        /// <summary>L'autre joueur est empêché : on ne dit pas pourquoi (c'est son affaire).</summary>
        private static string TexteAutre(string? langue) => langue switch
        {
            "es" => "El otro jugador no puede hacer esta acción en este momento.",
            "en" => "The other player cannot do this right now.",
            _ => "L'autre joueur ne peut pas faire cette action pour le moment.",
        };

        private static string TexteGenerique(string? langue) => Restrictions.Texte(null, langue, DateTime.UtcNow);

        /// <summary>Pour les tests.</summary>
        internal static void Vider()
        {
            ObjetChangeDeProprietaire = null;
            KamasChangentDeMains = null;
            DemandePin = PinParDefaut;
            Maintenant = () => DateTime.UtcNow;
        }
    }
}
