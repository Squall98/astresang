using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Guilde
{
    /// <summary>
    /// Les potions de guilde (étape D1b-306) : changement de nom (1107, Potion 13273 ; 725, la potion « par décision d'un
    /// modérateur » 9903, liée) et d'emblème (1108, Potion 13270). Noms du client : <c>ItemGuildRename</c>,
    /// <c>ItemGuildEmblemChange</c>.
    /// </summary>
    /// <remarks>
    /// <para>Lu dans le client 3.6.10.11 (<c>D1b-306\essais\rea</c>) : <c>jje</c> { f1, f2, f3 : bool } (reçu par
    /// <c>fft.begu</c>) ouvre l'éditeur de guilde en modification, <c>SocialGroupCreatorUi.OpenSocialGroupCreator(modifyName
    /// = f3, modifyEmblem = f1)</c>. L'éditeur (<c>GuildCreatorUI</c>) a trois envois : nom seul, emblème seul, les deux.
    /// Messages du client que le client n'écoute pas, de la bonne forme et sans autre usage au serveur : <c>jhv</c> et
    /// <c>jjd</c> { 1 : nom }, <c>jhz</c> { 1 : emblème <c>lld</c> } ; les deux ensemble : le <c>jjg</c> de la fondation
    /// { 1 : emblème, 2 : nom } (supposée : lequel de jhv/jjd est le nom seul n'est pas lu, les deux sont pris).
    /// Réponse : le <c>jhq</c> de la fondation (0 = réussi, sinon la raison), comme Dofus 2 (supposée).</para>
    /// <para>La potion reste au sac jusqu'à la validation (consommée seulement si le changement se fait). Seul le meneur
    /// (rang 1) peut s'en servir (critère « GM=1 » des potions 13270/13273).</para>
    /// </remarks>
    internal sealed class PotionsGuilde : IDeclareEffetsUsage, IDeclareMessages
    {
        public const int EffetRenommerModerateur = 725;
        public const int EffetRenommer = 1107;
        public const int EffetEmbleme = 1108;

        internal const string OpOuvrirModification = "jje";
        internal const string OpNom = "jhv", OpNomBis = "jjd", OpEmbleme = "jhz", OpLesDeux = "jjg", OpResultat = "jhq";

        public enum Genre { Nom, Embleme }

        /// <summary>Une modification ouverte : ce qu'elle change, et la potion qui la paie.</summary>
        public sealed record Attente(Genre Genre, int Potion);

        /// <summary>Les éditeurs ouverts, par personnage.</summary>
        internal static readonly ConcurrentDictionary<long, Attente> Ouvertes = new();

        public readonly record struct Embleme(int Symbole, int CouleurSymbole, int Fond, int CouleurFond);

        // ── L'usage de la potion ─────────────────────────────────────────────────────────────────

        public IEnumerable<EffetUsage> Effets()
        {
            foreach (var (effet, genre) in new[] { (EffetRenommerModerateur, Genre.Nom), (EffetRenommer, Genre.Nom), (EffetEmbleme, Genre.Embleme) })
            {
                var g = genre;
                yield return new EffetUsage(effet, g == Genre.Nom ? "ouvre le changement de nom de la guilde" : "ouvre le changement d'emblème de la guilde",
                    (e, etat, t) => new Prevision(1, Garde: true),
                    (c, e, n) => OuvrirAsync(c, g))
                {
                    Preparer = (c, effets) =>
                    {
                        long perso = c.Session?.CharacterId ?? SessionContext.State.CharacterId;
                        if (EstMeneur(perso)) return null;
                        Console.WriteLine($"[Guilde] Potion {c.Objet.Template} : le personnage {perso} n'est pas meneur d'une guilde, elle reste au sac.");
                        Dire(c.Session, TextesObjets.Get(c.Session?.State.Language, TextesObjets.GuildePasChef));
                        return MessageJeu.PasLesConditions;
                    },
                };
            }
        }

        /// <summary>Pour les tests : le rang du personnage dans sa guilde (0 : sans guilde).</summary>
        internal static Func<long, int>? RangPourTests { get; set; }

        internal static bool EstMeneur(long perso)
        {
            if (RangPourTests != null) return RangPourTests(perso) == GuildStore.RankLeader;
            return GuildStore.GuildOf(perso) != null && GuildStore.RankOf(perso) == GuildStore.RankLeader;
        }

        /// <summary>Le corps du <c>jje</c> : f1 = l'emblème change, f3 = le nom change.</summary>
        internal static byte[] CorpsOuverture(Genre g)
            => g == Genre.Embleme ? Pb.New().Var(1, 1).Build() : Pb.New().Var(3, 1).Build();

        private static async Task OuvrirAsync(ContexteUsage c, Genre g)
        {
            long perso = c.Session?.CharacterId ?? SessionContext.State.CharacterId;
            Ouvertes[perso] = new Attente(g, c.Objet.Template);
            byte[] trame = ConnectionProtocol.Push(OpOuvrirModification, CorpsOuverture(g));
            if (c.Stream != null) await Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream, trame);
            else if (c.Session != null) await c.Session.SendAsync(trame);
            Console.WriteLine($"[Guilde] Le personnage {perso} ouvre le changement {(g == Genre.Nom ? "de nom" : "d'emblème")} (potion {c.Objet.Template}).");
        }

        private static void Dire(GameSession? s, string texte)
        {
            if (s == null) return;
            try { _ = s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte))); } catch { }
        }

        // ── Ce que renvoie l'éditeur ─────────────────────────────────────────────────────────────

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(OpNom, "guilde : nouveau nom (potion de changement de nom)", NomAsync) { Prend = c => Attend(c, Genre.Nom) };
            yield return new RouteMessage(OpNomBis, "guilde : nouveau nom (potion de changement de nom, autre envoi)", NomAsync) { Prend = c => Attend(c, Genre.Nom) };
            yield return new RouteMessage(OpEmbleme, "guilde : nouvel emblème (potion de changement d'emblème)", EmblemeAsync) { Prend = c => Attend(c, Genre.Embleme) };
            yield return new RouteMessage(OpLesDeux, "guilde : nom et emblème depuis l'éditeur ouvert par une potion", LesDeuxAsync) { Prend = c => Attend(c, null) };
        }

        private static bool Attend(ContexteMessage c, Genre? g)
            => Ouvertes.TryGetValue(c.Session.CharacterId, out var a) && (g == null || a.Genre == g);

        private static byte[] Corps(ContexteMessage c) => ConnectionProtocol.ReadPayload(c.Payload, c.Type) ?? Array.Empty<byte>();

        /// <summary>Lit { 1 : texte } ou { 1 : emblème, 2 : texte } selon le message.</summary>
        internal static (string? Nom, Embleme? Embleme) Lire(byte[] corps, int champNom, int champEmbleme)
        {
            string? nom = null; Embleme? emb = null;
            foreach (var f in ProtoMessage.Parse(corps).Fields)
            {
                if (f.WireType != 2) continue;
                if (f.FieldNumber == champNom) nom = Encoding.UTF8.GetString(f.BytesValue);
                else if (f.FieldNumber == champEmbleme)
                {
                    int s = 0, cs = 0, fd = 0, cf = 0;
                    foreach (var e in ProtoMessage.Parse(f.BytesValue).Fields)
                    {
                        if (e.WireType != 0) continue;
                        if (e.FieldNumber == 1) s = (int)e.VarIntValue;
                        else if (e.FieldNumber == 2) cs = (int)e.VarIntValue;
                        else if (e.FieldNumber == 3) fd = (int)e.VarIntValue;
                        else if (e.FieldNumber == 5) cf = (int)e.VarIntValue;
                    }
                    emb = new Embleme(s, cs, fd, cf);
                }
            }
            return (nom, emb);
        }

        private static Task NomAsync(ContexteMessage c) { var (nom, _) = Lire(Corps(c), 1, 0); return AppliquerAsync(c, nom, null); }
        private static Task EmblemeAsync(ContexteMessage c) { var (_, emb) = Lire(Corps(c), 0, 1); return AppliquerAsync(c, null, emb); }
        private static Task LesDeuxAsync(ContexteMessage c)
        {
            var (nom, emb) = Lire(Corps(c), 2, 1);
            // La potion ne change que ce qu'elle dit : l'autre moitié de l'éditeur est ignorée.
            var a = Ouvertes.TryGetValue(c.Session.CharacterId, out var x) ? x : null;
            return AppliquerAsync(c, a?.Genre == Genre.Nom ? nom : null, a?.Genre == Genre.Embleme ? emb : null);
        }

        /// <summary>La raison du refus d'un nom (clé de <c>CommandTexts</c> de la fondation), ou null s'il est possible.</summary>
        internal static string? RefusDuNom(string? nom, long guildeId, Func<string, GuildStore.Guild?> parNom)
        {
            nom = (nom ?? "").Trim();
            if (!GuildHandler.IsValidGuildName(nom)) return "guild.create.invalidname";
            var autre = parNom(nom);
            if (autre != null && autre.Id != guildeId) return "guild.create.exists";
            return null;
        }

        private static async Task AppliquerAsync(ContexteMessage c, string? nom, Embleme? emb)
        {
            long perso = c.Session.CharacterId;
            if (!Ouvertes.TryRemove(perso, out var attente)) return;
            var guilde = GuildStore.GuildOf(perso);
            string? langue = c.Session.State.Language;
            if (guilde == null || !EstMeneur(perso))
            {
                await c.EnvoyerAsync(ConnectionProtocol.Push(OpResultat, GuildProtocol.BuildCreationRefused(GuildProtocol.CreationRequirementUnmet)));
                Dire(c.Session, TextesObjets.Get(langue, TextesObjets.GuildePasChef));
                return;
            }
            if (attente.Genre == Genre.Nom)
            {
                string? refus = RefusDuNom(nom, guilde.Id, GuildStore.ByName);
                if (refus != null)
                {
                    Console.WriteLine($"[Guilde] Nouveau nom « {nom} » refusé pour la guilde {guilde.Id} ({refus}).");
                    await c.EnvoyerAsync(ConnectionProtocol.Push(OpResultat, GuildProtocol.BuildCreationRefused(GuildHandler.CreationRefusal(refus))));
                    Dire(c.Session, TextesObjets.Get(langue, TextesObjets.GuildeNomRefuse));
                    return;
                }
            }
            else if (emb == null)
            {
                await c.EnvoyerAsync(ConnectionProtocol.Push(OpResultat, GuildProtocol.BuildCreationRefused(GuildProtocol.CreationFailed)));
                return;
            }

            // La potion part d'abord : sans elle, rien ne change.
            if (c.Stream == null || Equipment.HowMany(attente.Potion) < 1 || !await Equipment.TakeAsync(c.Stream, attente.Potion, 1))
            {
                await c.EnvoyerAsync(ConnectionProtocol.Push(OpResultat, GuildProtocol.BuildCreationRefused(GuildProtocol.CreationRequirementUnmet)));
                return;
            }
            if (attente.Genre == Genre.Nom) Renommer(guilde.Id, nom!.Trim());
            else ChangerEmbleme(guilde.Id, emb!.Value);

            await c.EnvoyerAsync(ConnectionProtocol.Push(OpResultat, Array.Empty<byte>()));
            var neuve = GuildStore.ById(guilde.Id) ?? guilde;
            var membres = GuildStore.Members(neuve.Id);
            byte[] tete = ConnectionProtocol.Push(Op.Jhh, XpGuilde.ServiceXpGuilde.Entete(neuve, membres.Count));
            foreach (var m in membres)
            {
                var s = SessionRegistry.FindByCharacter(m.CharacterId);
                if (s == null) continue;
                try
                {
                    await s.SendAsync(tete);
                    if (attente.Genre == Genre.Nom)
                        await s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(
                            TextesObjets.Get(s.State.Language, TextesObjets.GuildeModifiee, neuve.Name))));
                }
                catch { }
            }
            var perso_ = DatabaseManager.GetCharacterById(perso);
            if (perso_ != null)
                await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    perso_, c.Session.State.CellId, c.Session.State.Orientation, c.Session.AccountId)));
            Console.WriteLine(attente.Genre == Genre.Nom
                ? $"[Guilde] La guilde {guilde.Id} « {guilde.Name} » devient « {neuve.Name} » (potion {attente.Potion})."
                : $"[Guilde] La guilde {guilde.Id} change d'emblème : {emb!.Value} (potion {attente.Potion}).");
        }

        // ── La base ──────────────────────────────────────────────────────────────────────────────

        internal static string? ConnexionPourTests { get; set; }

        private static SqliteConnection Ouvrir()
        {
            var cx = new SqliteConnection(ConnexionPourTests ?? GuildStore.ConnectionStringOverride ?? DatabaseManager.WorldConnectionString);
            cx.Open();
            return cx;
        }

        internal static void Renommer(long guildeId, string nom)
        {
            using var cx = Ouvrir();
            using var cmd = cx.CreateCommand();
            cmd.CommandText = "UPDATE Guilds SET Name = $n WHERE Id = $g;";
            cmd.Parameters.AddWithValue("$n", nom);
            cmd.Parameters.AddWithValue("$g", guildeId);
            cmd.ExecuteNonQuery();
        }

        internal static void ChangerEmbleme(long guildeId, Embleme e)
        {
            using var cx = Ouvrir();
            using var cmd = cx.CreateCommand();
            cmd.CommandText = "UPDATE Guilds SET EmblemSymbol = $s, EmblemSymbolColor = $cs, EmblemBackground = $f, EmblemSymbolRgb = $cf WHERE Id = $g;";
            cmd.Parameters.AddWithValue("$s", e.Symbole);
            cmd.Parameters.AddWithValue("$cs", e.CouleurSymbole);
            cmd.Parameters.AddWithValue("$f", e.Fond);
            cmd.Parameters.AddWithValue("$cf", e.CouleurFond);
            cmd.Parameters.AddWithValue("$g", guildeId);
            cmd.ExecuteNonQuery();
        }
    }
}
