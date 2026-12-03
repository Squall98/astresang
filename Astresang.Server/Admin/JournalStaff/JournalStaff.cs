using Astresang.Core.Securite;
using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;

namespace Astresang.Server.Admin.JournalDuStaff
{
    /// <summary>
    /// Le point d'entrée du journal du staff : tout le serveur note ici chaque geste du staff, en
    /// une ligne, et les dons qui méritent une alerte partent sur le Discord du staff [S2.15, D2].
    /// </summary>
    public static class JournalStaff
    {
        public const string OriginePanel = "panel";
        public const string OrigineLanceur = "lanceur";
        public const string OrigineJeu = "jeu";

        /// <summary>Une commande du jeu lancée depuis la console du panel (DP-13) : un geste de MJ, dans son onglet.</summary>
        public const string OrigineConsole = "console";

        private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

        /// <summary>La base du serveur qui tourne, ou null (outils, tests d'autres modules).</summary>
        public static MagasinJournalStaff? Magasin { get; private set; }

        private static Func<DateTime> _maintenant = () => DateTime.UtcNow;
        private static Func<string, Task<bool>> _envoyerAlerte = texte => EnvoiDiscord.EnvoyerAsync(Secrets.DiscordAlertes, texte);
        private static Func<bool> _alertesPermises = EnvoiDiscord.Permis;
        private static Func<long, bool> _estTest = DatabaseManager.IsTestAccount;
        private static Func<long, long, bool> _lies = (a, b) =>
            (Comptes.ServiceComptes.Actuel?.Magasin is { } comptes
             && Droits.ComptesLies.Lies(comptes.Conexion, a, b)) // même PC (empreinte ou code d'appareil), foyer, staff et joueur, IP hors 4G (DP-26)
            || AlertesStaff.MemeAdresse(
                DatabaseManager.GetCharactersByAccountId(a).Select(c => DatabaseManager.ReadLastVisit(c.Id)?.Ip ?? ""),
                DatabaseManager.GetCharactersByAccountId(b).Select(c => DatabaseManager.ReadLastVisit(c.Id)?.Ip ?? ""));

        internal static void Brancher(MagasinJournalStaff? magasin) => Magasin = magasin;

        /// <summary>Pour les tests : l'horloge, l'envoi et ce qu'on sait des comptes (null : ne change pas).</summary>
        internal static void PourLesTests(Func<DateTime>? horloge = null, Func<string, Task<bool>>? envoyer = null,
                                          Func<bool>? permis = null, Func<long, bool>? estTest = null,
                                          Func<long, long, bool>? lies = null)
        {
            _maintenant = horloge ?? _maintenant;
            _envoyerAlerte = envoyer ?? _envoyerAlerte;
            _alertesPermises = permis ?? _alertesPermises;
            _estTest = estTest ?? _estTest;
            _lies = lies ?? _lies;
        }

        /// <summary>
        /// Note un geste. Faux seulement si la base est là et que l'écriture a raté : le geste
        /// demandé ne doit alors pas se faire. Sans base (outils, tests), il se dit à la console.
        /// </summary>
        /// <param name="details">Des champs choisis par l'appelant : jamais un corps de requête, un jeton ni une adresse.</param>
        public static bool Noter(string origine, long compte, string nom, string action, string cible = "", object? details = null)
        {
            var magasin = Magasin;
            nom = MasquageJournal.Texte(nom);
            cible = MasquageJournal.Texte(cible);
            string texte;
            try { texte = details == null ? "{}" : JsonSerializer.Serialize(details, Json); }
            catch (Exception ex) { texte = JsonSerializer.Serialize(new { erreurJournal = ex.GetType().Name }); }

            ActivityJournal.Current.Write("staff." + action, compte, details: new { origine, cible });
            if (magasin == null)
            {
                Console.WriteLine($"[Journal du staff] Pas de base : {origine}, compte {compte}, {action} {cible}".TrimEnd());
                return true;
            }

            try
            {
                magasin.Ajouter(_maintenant(), origine, compte, nom ?? "", action, cible ?? "", texte);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Journal du staff] Écriture impossible ({action}) : {ex.Message}");
                return false;
            }
        }

        // ─── Les commandes du jeu ───────────────────────────────────────────────────────────

        /// <summary>
        /// Une commande du staff écrite en jeu [D2]. Une ligne d'appel dans <c>CommandHandler</c>,
        /// après la vérification du droit ; les commandes ouvertes à tous ne laissent rien.
        /// Ne bloque jamais le jeu : si le journal est en panne, la console le dit.
        /// </summary>
        /// <param name="droit">Le droit demandé. Null : la commande est ouverte à tous.</param>
        /// <param name="validePar">Le deuxième membre du staff, si la commande en demandait un.</param>
        public static void Commande(long compte, string? droit, string personnage, string commande, string arguments, string validePar = "")
        {
            if (droit == null) return;
            try
            {
                string args = arguments ?? "";
                Noter(OrigineJeu, compte, personnage, "commande", "", new
                {
                    commande,
                    droit,
                    arguments = args.Length > 500 ? args[..500] : args,
                    validePar = validePar.Length > 0 ? validePar : null,
                });
                if (DonDeLaCommande(compte, personnage, commande, args) is DonStaff don) Don(don);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Journal du staff] {commande} : {ex.Message}");
            }
        }

        /// <summary>
        /// Une commande refusée à un membre du staff : un geste tenté, qui se note. Pas celle d'un joueur :
        /// n'importe qui remplirait la chaîne, et elle reste au journal d'activité.
        /// </summary>
        public static void RefusCommande(long compte, int niveau, string personnage, string commande, string arguments, string droit)
        {
            if (niveau <= Roles.Jugador) return;
            try
            {
                string args = arguments ?? "";
                Noter(OrigineJeu, compte, personnage, "refus.commande", "", new { commande, droit, niveau, arguments = args.Length > 500 ? args[..500] : args });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Journal du staff] {commande} : {ex.Message}");
            }
        }

        /// <summary>Ce que donne une commande du jeu : elles agissent toutes sur le personnage qui les écrit.</summary>
        internal static DonStaff? DonDeLaCommande(long compte, string personnage, string commande, string arguments)
        {
            var morceaux = (arguments ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            long Nombre(int i) => i < morceaux.Length
                && long.TryParse(morceaux[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0;

            switch (commande.ToLowerInvariant())
            {
                case ".kamas":
                    return Nombre(0) > 0 ? new DonStaff(compte, personnage, compte, personnage, Nombre(0), 0, 0, OrigineJeu) : null;
                case ".item":
                    if (Nombre(0) <= 0) return null;
                    long quantite = morceaux.Length > 1 ? Nombre(1) : 1;
                    return quantite > 0 ? new DonStaff(compte, personnage, compte, personnage, 0, Nombre(0), quantite, OrigineJeu) : null;
                case ".itemset":
                    return morceaux.Length > 0 ? new DonStaff(compte, personnage, compte, personnage, 0, 0, 1, OrigineJeu) : null;
                default:
                    return null;
            }
        }

        // ─── Les dons et leurs alertes ──────────────────────────────────────────────────────

        internal static ReglesAlertes ReglesActuelles() => new(
            ReglagesServeur.Entier(ReglagesJournalStaff.SeuilKamas),
            ReglagesServeur.Entier(ReglagesJournalStaff.SeuilObjets),
            ReglagesServeur.Entier(ReglagesJournalStaff.Fondateur));

        /// <summary>
        /// Un don du staff : décide s'il faut alerter, le note, et l'envoie sans faire attendre le
        /// geste. Le geste lui-même est déjà noté par l'appelant.
        /// </summary>
        public static void Don(DonStaff don)
        {
            string? motif = AlertesStaff.Motif(don, ReglesActuelles(), _estTest, _lies);
            if (motif == null) return;

            string texte = AlertesStaff.Texte(don, motif);
            Noter(don.Origine, don.Staff, don.NomStaff, "alerte.don", don.NomCible, new { motif, don.Kamas, don.Gid, don.Quantite });

            if (!_alertesPermises())
            {
                Console.WriteLine("[Journal du staff] Alerte non envoyée (Discord coupé ici) : " + texte);
                return;
            }
            _ = EnvoyerAlerteAsync(texte);
        }

        /// <summary>Trois essais, puis la console le dit : l'alerte reste dans le journal.</summary>
        private static async Task EnvoyerAlerteAsync(string texte)
        {
            for (int essai = 0; essai < 3; essai++)
            {
                try { if (await _envoyerAlerte(texte)) return; }
                catch (Exception ex) { Console.WriteLine($"[Journal du staff] Alerte : {ex.GetType().Name}"); }
                await Task.Delay(TimeSpan.FromSeconds(5 * (essai + 1)));
            }
            Console.WriteLine("[Journal du staff] Alerte non envoyée après 3 essais : " + texte);
        }
    }
}
