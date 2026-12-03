using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>
    /// « Téléporter les membres du groupe » avec l'accord de chacun (étape D1b-56, reprise de D1b-08).
    /// </summary>
    /// <remarks>
    /// L'officiel demande à chaque membre d'accepter la téléportation. La fenêtre du client pour ça
    /// n'est pas encore trouvée (pistes dans <c>docs/recherche-donjon.md</c>) : en attendant, le
    /// membre reçoit une phrase dans le chat et répond par <c>.venir oui</c> ou <c>.venir non</c>,
    /// dans le délai réglable. Sans réponse, rien ne se passe. Réglage <c>donjon.appel_groupe_accord</c>
    /// coupé : on revient à l'appel direct de D1b-08 (les membres libres viennent tout de suite).
    /// </remarks>
    public static class AppelDuGroupe
    {
        public const string CleAccord = "donjon.appel_groupe_accord";
        public const string CleSecondes = "donjon.appel_groupe_secondes";

        public static PropositionsAppel Propositions { get; } = new();

        public static bool Accord => ReglagesServeur.Booleen(CleAccord);

        public static TimeSpan Delai => TimeSpan.FromSeconds(ReglagesServeur.Entier(CleSecondes));

        /// <summary>
        /// Propose à chacun de venir (une phrase dans son chat). Rend le nombre de membres prévenus.
        /// </summary>
        public static async Task<int> ProposerAsync(GameSession appelant, DungeonManager.Dungeon donjon, IEnumerable<long> membres)
        {
            int prevenus = 0;
            var maintenant = DateTime.Now;
            foreach (long id in membres)
            {
                var s = SessionRegistry.FindByCharacter(id);
                if (s?.Stream == null) continue;
                Propositions.Proposer(new PropositionAppel(id, appelant.State.CharacterId, appelant.State.CharacterName,
                    donjon.Id, donjon.EntranceMapId, maintenant + Delai));
                await DireAsync(s, Textes(s, "proposition", appelant.State.CharacterName, ServiceRechercheDonjon.Nom(donjon, s),
                    (int)Delai.TotalSeconds));
                prevenus++;
            }
            Console.WriteLine($"[Donjon] {donjon.Name} : {appelant.State.CharacterName} propose de faire venir {prevenus} membre(s) du groupe.");
            return prevenus;
        }

        /// <summary><c>.venir oui</c> ou <c>.venir non</c> : rend la phrase pour celui qui répond.</summary>
        public static async Task<string> RepondreAsync(GameSession s, bool oui)
        {
            long moi = s.State.CharacterId;
            var p = Propositions.Prendre(moi, DateTime.Now);
            if (p == null) return Textes(s, "aucune", (int)Delai.TotalSeconds);

            var appelant = SessionRegistry.FindByCharacter(p.Appelant);
            if (!oui)
            {
                Console.WriteLine($"[Donjon] {s.State.CharacterName} refuse de venir à l'entrée ({p.Donjon}).");
                if (appelant != null) await DireAsync(appelant, Textes(appelant, "refuse_appelant", s.State.CharacterName));
                return Textes(s, "refuse");
            }

            var donjon = DungeonManager.Get(p.Donjon);
            bool occupe = !s.IsInWorld || s.State.IsInFight || s.State.FightId != 0 || Dreams.IsDreamMap(s.State.MapId)
                          || donjon == null || (donjon.MinLevel > 0 && s.State.CharacterLevel < donjon.MinLevel);
            if (occupe) return Textes(s, "occupe");
            if (s.MapId == p.Entree) return Textes(s, "arrive", ServiceRechercheDonjon.Nom(donjon!, s));

            int casilla;
            using (SessionContext.Push(s)) casilla = await TeleportHandler.ToMapAsync(s.Stream!, p.Entree);
            if (casilla < 0) return Textes(s, "echec");

            Console.WriteLine($"[Donjon] {donjon!.Name} : {s.State.CharacterName} accepte et arrive à l'entrée (appelé par {p.NomAppelant}).");
            if (appelant != null) await DireAsync(appelant, Textes(appelant, "accepte_appelant", s.State.CharacterName));
            return Textes(s, "arrive", ServiceRechercheDonjon.Nom(donjon, s));
        }

        /// <summary>La phrase de celui qui appelle, une fois les propositions parties.</summary>
        public static string ProposeesTexte(GameSession appelant, int prevenus)
            => prevenus == 0 ? Textes(appelant, "personne") : Textes(appelant, "propositions_envoyees", prevenus, (int)Delai.TotalSeconds);

        private static string Textes(GameSession s, string cle, params object[] args)
            => TextesDonjonsGroupe.Get(s.State.Language, cle, args);

        private static Task DireAsync(GameSession s, string texte)
            => s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
    }

    /// <summary>Une proposition de venir devant une entrée, faite à un membre.</summary>
    public sealed record PropositionAppel(long Membre, long Appelant, string NomAppelant, int Donjon, long Entree, DateTime Echeance);

    /// <summary>Les propositions en attente, une par membre (la dernière remplace la précédente). Sans réseau.</summary>
    public sealed class PropositionsAppel
    {
        private readonly Dictionary<long, PropositionAppel> _attente = new();
        private readonly object _verrou = new();

        public void Proposer(PropositionAppel p)
        {
            lock (_verrou) _attente[p.Membre] = p;
        }

        /// <summary>La proposition de ce membre, retirée ; null s'il n'en a pas ou si elle a expiré.</summary>
        public PropositionAppel? Prendre(long membre, DateTime maintenant)
        {
            lock (_verrou)
            {
                if (!_attente.Remove(membre, out var p)) return null;
                return maintenant <= p.Echeance ? p : null;
            }
        }

        public bool EnAttente(long membre, DateTime maintenant)
        {
            lock (_verrou) return _attente.TryGetValue(membre, out var p) && maintenant <= p.Echeance;
        }
    }

    /// <summary>Les deux réglages de l'accord (module « Clefs », à côté de <c>donjon.appel_groupe</c>).</summary>
    internal sealed class ReglagesAppelDuGroupe : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(AppelDuGroupe.CleAccord, "Clefs",
                "« Téléporter les membres du groupe » demande l'accord de chacun (.venir oui / non, comme l'officiel). Non : les membres libres viennent tout de suite.",
                true);
            yield return Reglage.Nombre(AppelDuGroupe.CleSecondes, "Clefs",
                "Secondes pour accepter de venir devant l'entrée du donjon.", 60, 10, 600);
        }
    }

    /// <summary><c>.venir oui|non</c> : répondre à l'appel du groupe devant un donjon.</summary>
    internal sealed class CommandesAppelDuGroupe : IDeclareCommandes
    {
        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".venir", ".venir", Array.Empty<string>(), CommandHandler.CategorieJoueurs,
                    ".venir [oui | non]",
                    "Répondre au membre du groupe qui propose de te faire venir devant l'entrée d'un donjon (60 s pour accepter).", false, ""),
                null, TraiterAsync);
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            var s = SessionContext.Actual;
            if (s == null || s.CharacterId != c.Personnage || c.Personnage == 0) return;
            string mot = (c.Arguments ?? "").Trim().ToLowerInvariant();
            bool oui = mot is "" or "oui" or "ok" or "accepter" or "si" or "sí" or "yes";
            string texte = await AppelDuGroupe.RepondreAsync(s, oui);
            if (!string.IsNullOrEmpty(texte)) await c.Repondre(texte);
        }
    }

    /// <summary>
    /// La réponse du jeu à l'appel (étape D1b-213) : <c>inq { f1: donjon, f2: celui qui appelle, f3: accepte }</c>
    /// (TeleportBuddiesAnswerRequest). Elle fait la même chose que <c>.venir oui / non</c>, qui reste au chat tant que
    /// le message qui ouvre la fenêtre Oui / Non n'est pas trouvé.
    /// </summary>
    internal sealed class RoutesAppelDuGroupe : IDeclareMessages
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Op.Inq, "donjon : répondre à l'appel du groupe", RepondreAsync);
        }

        /// <summary>Lit <c>inq</c> : (donjon, appelant, accepte). Un booléen faux ne voyage pas : absent = refus.</summary>
        internal static (int Donjon, long Appelant, bool Accepte) Lire(byte[]? inq)
        {
            int donjon = 0;
            long appelant = 0;
            bool accepte = false;
            foreach (var f in ProtoMessage.Parse(inq ?? Array.Empty<byte>()).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) donjon = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) appelant = f.VarIntValue;
                else if (f.FieldNumber == 3) accepte = f.VarIntValue != 0;
            }
            return (donjon, appelant, accepte);
        }

        private static async Task RepondreAsync(ContexteMessage c)
        {
            var (donjon, appelant, accepte) = Lire(ConnectionProtocol.ReadPayload(c.Payload, Op.Inq));
            Console.WriteLine($"[Donjon] {c.Session.State.CharacterName} répond {(accepte ? "oui" : "non")} par la fenêtre " +
                              $"(donjon {donjon}, appel de {appelant}).");
            string texte = await AppelDuGroupe.RepondreAsync(c.Session, accepte);
            if (!string.IsNullOrEmpty(texte))
                await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }
    }

    /// <summary>
    /// Les phrases de l'appel du groupe, dans <c>datos/textes_donjons_groupe.json</c> (« rien en dur ») :
    /// une langue par objet, une phrase par clé, relu quand il change. Ce qui manque prend le français
    /// du fichier, puis la clé elle-même.
    /// </summary>
    public static class TextesDonjonsGroupe
    {
        public const string Fichier = "textes_donjons_groupe.json";

        /// <summary>Le français de repli, si le fichier manque ou perd une clé.</summary>
        private static readonly Dictionary<string, string> Repli = new()
        {
            ["proposition"] = "{0} te propose de venir devant l'entrée de « {1} ». Tape .venir oui pour y aller (ou .venir non), dans les {2} secondes.",
            ["propositions_envoyees"] = "Proposition envoyée à {0} membre(s) de ton groupe : chacun a {1} secondes pour accepter (.venir oui).",
            ["personne"] = "Personne de ton groupe ne peut venir pour l'instant.",
            ["accepte_appelant"] = "{0} accepte et arrive devant l'entrée.",
            ["refuse_appelant"] = "{0} ne vient pas.",
            ["arrive"] = "Te voici devant l'entrée de « {0} ».",
            ["refuse"] = "Tu restes où tu es.",
            ["aucune"] = "Aucune proposition de ton groupe en attente.",
            ["occupe"] = "Tu ne peux pas venir maintenant : la proposition est perdue.",
            ["echec"] = "La téléportation devant l'entrée a échoué.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        public static string Get(string? langue, string cle, params object[] args)
        {
            string l = (langue ?? "fr").ToLowerInvariant();
            string modele = DuFichier(l, cle) ?? DuFichier("fr", cle) ?? (Repli.TryGetValue(cle, out var r) ? r : cle);
            try { return string.Format(modele, args); }
            catch (FormatException) { return modele; }
        }

        private static string? DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrWhiteSpace(phrase)
                ? phrase
                : null;
        }

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String) phrases[p.Name] = p.Value.GetString()!;
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
