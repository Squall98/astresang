using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Étape D1b-211 (souhait S7) : deux commandes du staff pour les caractéristiques.
    /// <list type="bullet">
    /// <item><c>.carac &lt;carac&gt; &lt;valeur&gt;</c> met une caractéristique répartie à cette valeur (ex.
    /// <c>.carac vitalité 500</c>), sans toucher au capital ; sans rien, la liste.</item>
    /// <item><c>.capital</c> remet le capital restant au juste compte (le capital du niveau, calculé par
    /// <see cref="Managers.CapitalCaracteristiques"/>, moins ce que coûte la fiche) ; <c>.capital &lt;n&gt;</c>
    /// donne n points (négatif : en retire).</item>
    /// </list>
    /// Même droit que <c>.level</c> (<c>progression.modifier</c>) : la porte des commandes le vérifie et note
    /// chaque usage au journal du staff. La fiche se rafraîchit comme après <c>.level</c> (krb, iun, kub).
    /// Les noms des caractéristiques (français et d'origine) et les phrases sont dans
    /// <c>datos/textes_commandes_staff.json</c>.
    /// </summary>
    internal sealed class CommandesCaracteristiques : IDeclareCommandes
    {
        /// <summary>Les six caractéristiques : identifiant (celui du panel), lecture et écriture dans la session.</summary>
        internal static readonly (string Id, Func<SessionState, int> Lire, Action<SessionState, int> Ecrire)[] Caracs =
        [
            ("vitalite", e => e.StatVitality, (e, v) => e.StatVitality = v),
            ("sagesse", e => e.StatWisdom, (e, v) => e.StatWisdom = v),
            ("force", e => e.StatStrength, (e, v) => e.StatStrength = v),
            ("intelligence", e => e.StatIntelligence, (e, v) => e.StatIntelligence = v),
            ("chance", e => e.StatChance, (e, v) => e.StatChance = v),
            ("agilite", e => e.StatAgility, (e, v) => e.StatAgility = v),
        ];

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            string prog = CommandHandler.CategorieProgression;
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".carac", ".carac", [".caracteristique", ".stat"], prog,
                    TextesCommandesStaff.Get(TextesCommandesStaff.CaracSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.CaracAide), true, ""),
                Admin.Socle.DroitsStaff.ProgressionModifier, CaracAsync);
            yield return new CommandeDeclaree(
                new CommandeCatalogue(".capital", ".capital", [".points"], prog,
                    TextesCommandesStaff.Get(TextesCommandesStaff.CapitalSyntaxe),
                    TextesCommandesStaff.Get(TextesCommandesStaff.CapitalAide), true, ""),
                Admin.Socle.DroitsStaff.ProgressionModifier, CapitalAsync);
        }

        // ─── Les noms ──────────────────────────────────────────────────────────────────────────

        /// <summary>Le nom affiché d'une caractéristique.</summary>
        internal static string Nom(string id) => TextesCommandesStaff.Get(TextesCommandesStaff.CaracNom + id);

        /// <summary>La caractéristique d'un nom tapé (français ou d'origine, accents et majuscules ignorés), ou null.</summary>
        internal static string? Trouver(string tape)
        {
            string cherche = Simple(tape);
            if (cherche.Length == 0) return null;
            foreach (var (id, _, _) in Caracs)
            {
                var noms = TextesCommandesStaff.Get(TextesCommandesStaff.CaracAlias + id)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Append(id).Append(Nom(id));
                if (noms.Any(n => Simple(n) == cherche)) return id;
            }
            return null;
        }

        /// <summary>Sans accents, en minuscules.</summary>
        internal static string Simple(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? "").Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>D1b-236 : le plafond de <c>.carac resistance</c> (en %).</summary>
        internal const int ResistanceStaffMax = 90;

        private static string ListeNoms() => string.Join(", ", Caracs.Select(c => Nom(c.Id)));

        // ─── .carac ────────────────────────────────────────────────────────────────────────────

        /// <summary>Ce que <c>.carac</c> fait, sans réseau (testé tel quel). Vrai : la fiche a changé.</summary>
        internal static (bool Change, string Texte) Carac(SessionState e, string arguments)
        {
            var mots = (arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (mots.Length == 0)
            {
                string lignes = string.Join(", ", Caracs.Select(c =>
                    TextesCommandesStaff.Get(TextesCommandesStaff.CaracLigne, Nom(c.Id), c.Lire(e))));
                return (false, TextesCommandesStaff.Get(TextesCommandesStaff.CaracListe, lignes, e.CharacterRemainingPoints));
            }

            // D1b-236 (DV.209) : « .carac resistance <0 à 90> » : une résistance en % sur les cinq éléments, pour les
            // combats qui suivent ; de la session seulement (rien n'est écrit en base).
            if (Simple(mots[0]) is "resistance" or "resistances" or "res")
            {
                if (mots.Length != 2 || !int.TryParse(mots[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct)
                    || pct < 0 || pct > ResistanceStaffMax)
                    return (false, TextesCommandesStaff.Get(TextesCommandesStaff.CaracResistanceUsage, ResistanceStaffMax));
                int ancienne = e.ResistanceStaff;
                e.ResistanceStaff = pct;
                return (false, TextesCommandesStaff.Get(TextesCommandesStaff.CaracResistanceFait, ancienne, pct));
            }

            int max = Admin.FichesPersonnages.MagasinPersonnages.TopeCaracteristique;
            if (mots.Length != 2 || !long.TryParse(mots[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long valeur)
                || valeur < 0 || valeur > max)
            {
                // « .carac 500 vitalité » se comprend aussi.
                if (mots.Length == 2 && long.TryParse(mots[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v2)
                    && v2 >= 0 && v2 <= max && Trouver(mots[1]) != null)
                    return Carac(e, mots[1] + " " + mots[0]);
                if (mots.Length >= 1 && Trouver(mots[0]) == null && !long.TryParse(mots[0], out _))
                    return (false, TextesCommandesStaff.Get(TextesCommandesStaff.CaracInconnue, mots[0], ListeNoms()));
                return (false, TextesCommandesStaff.Get(TextesCommandesStaff.CaracUsage, max, ListeNoms()));
            }

            string? id = Trouver(mots[0]);
            if (id == null) return (false, TextesCommandesStaff.Get(TextesCommandesStaff.CaracInconnue, mots[0], ListeNoms()));
            var carac = Caracs.First(c => c.Id == id);
            int avant = carac.Lire(e);
            carac.Ecrire(e, (int)valeur);
            return (true, TextesCommandesStaff.Get(TextesCommandesStaff.CaracFait, Nom(id), avant, (int)valeur, e.CharacterRemainingPoints));
        }

        private static async Task CaracAsync(ContexteCommande c)
        {
            var (change, texte) = Carac(SessionContext.State, c.Arguments);
            if (change) await RafraichirAsync(c);
            await c.Repondre(texte);
        }

        // ─── .capital ──────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Ce que <c>.capital</c> fait, sans réseau (testé tel quel). <paramref name="depense"/> : ce que coûte la
        /// fiche, jusqu'au plafond donné (le calcul de <c>.level</c>). Vrai : le capital a changé ou a été recalculé.
        /// </summary>
        internal static (bool Change, string Texte) Capital(SessionState e, string arguments, Func<int, int> depense)
        {
            string arg = (arguments ?? "").Trim();
            int avant = e.CharacterRemainingPoints;
            if (arg.Length == 0)
            {
                int capital = Managers.CapitalCaracteristiques.DuNiveau(e.CharacterLevel);
                int reparti = depense(capital);
                e.CharacterRemainingPoints = Math.Max(0, capital - reparti);
                return (true, TextesCommandesStaff.Get(TextesCommandesStaff.CapitalRecalcule, avant, e.CharacterRemainingPoints,
                    capital, e.CharacterLevel, Math.Min(reparti, capital)));
            }

            if (!long.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                return (false, TextesCommandesStaff.Get(TextesCommandesStaff.CapitalUsage));
            int max = Admin.FichesPersonnages.MagasinPersonnages.TopeCaracteristique;
            e.CharacterRemainingPoints = (int)Math.Clamp(avant + n, 0, max);
            int ecart = e.CharacterRemainingPoints - avant;
            return (true, TextesCommandesStaff.Get(TextesCommandesStaff.CapitalFait, avant, e.CharacterRemainingPoints,
                ecart.ToString("+0;-0;0", CultureInfo.InvariantCulture)));
        }

        private static async Task CapitalAsync(ContexteCommande c)
        {
            var (change, texte) = Capital(SessionContext.State, c.Arguments, CommandHandler.SpentCapital);
            if (change) await RafraichirAsync(c);
            await c.Repondre(texte);
        }

        // ─── Le rafraîchissement ───────────────────────────────────────────────────────────────

        /// <summary>Enregistre, puis la fiche du client comme après <c>.level</c> : krb (capital), iun (pods), kub (fiche).</summary>
        private static async Task RafraichirAsync(ContexteCommande c)
        {
            DatabaseManager.SaveCurrentCharacter();
            if (c.Stream == null) return;
            await NetworkMessage.WriteFrameAsync(c.Stream, StatsHandler.BuildKrbPacket(GameState.CharacterRemainingPoints));
            await NetworkMessage.WriteFrameAsync(c.Stream,
                ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, Managers.PodsPersonnage.Max())));
            await NetworkMessage.WriteFrameAsync(c.Stream, ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            Console.WriteLine($"[Commandes] {c.Commande} {c.Arguments}".TrimEnd() +
                              $" : capital restant {GameState.CharacterRemainingPoints}.");
        }
    }
}
