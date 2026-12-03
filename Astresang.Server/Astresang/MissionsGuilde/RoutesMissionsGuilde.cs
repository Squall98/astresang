using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les messages de l'onglet Missions que le jeu envoie (relevés par REA, étape D1b-271,
    /// <c>docs/opcodes-v1-systemes.md</c>), branchés sur le service des missions (étape D1b-280).
    /// </summary>
    /// <remarks>
    /// Ouvrir l'onglet (<c>jfv</c>) abonne le joueur aux mises à jour et lui pousse la jauge (<c>jff</c>) et la réserve
    /// (<c>jei</c>) ; <c>jeu</c> reçoit la réserve en réponse (étape D1b-281, champs lus par REA : <see cref="FenetreMissionsGuilde"/>).
    /// <c>jey</c> enregistre le palier ; <c>jgg</c> les rangs et catégories (réponse <c>jgq</c>) ; <c>jgr</c> (options) reçoit
    /// <c>jgl</c> ; <c>jeq</c> relance et rafraîchit. <c>jfp</c> reste à <c>GuildHandler</c> (réponse <c>jff</c> sans activité,
    /// envoyée avant celle-ci). <c>jez</c> (date de remise, texte) n'est pas envoyé : son format n'est pas établi.
    /// </remarks>
    internal sealed class RoutesMissionsGuilde : IDeclareMessages
    {
        public const string Ouvrir = "jfv", Fermer = "jfw", Reserve = "jeu", OuvrirSuite = "jga", Palier = "jey",
                            Configuration = "jgg", Relance = "jeq", Options = "jgr", Recompenses = "jfy", Inscription = "jej";

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Ouvrir, "missions de guilde : ouvrir l'onglet", c => OngletAsync(c, "ouvre l'onglet", true));
            yield return new RouteMessage(Reserve, "missions de guilde : demander la réserve", c => OngletAsync(c, "demande la réserve", false));
            yield return new RouteMessage(OuvrirSuite, "missions de guilde : 4e demande à l'ouverture de l'onglet", c => Task.CompletedTask);
            yield return new RouteMessage(Fermer, "missions de guilde : fermer l'onglet", c =>
            {
                FenetreMissionsGuilde.NeRegardePlus(c.Session.CharacterId);
                Console.WriteLine($"[Missions] Le personnage {c.Session.CharacterId} ferme l'onglet Missions.");
                return Task.CompletedTask;
            });
            yield return new RouteMessage(Options, "missions de guilde : ouvrir les options (rangs et catégories)", OptionsAsync);
            yield return new RouteMessage(Palier, "missions de guilde : palier de la semaine suivante", PalierAsync);
            yield return new RouteMessage(Configuration, "missions de guilde : rangs et catégories", ConfigurationAsync);
            yield return new RouteMessage(Relance, "missions de guilde : relancer une mission", RelanceAsync);
            yield return new RouteMessage(Recompenses, "missions de guilde : réclamer les récompenses de la semaine", RecompensesAsync);
            yield return new RouteMessage(Inscription, "missions de guilde : s'inscrire à une mission (ou se désinscrire)", InscriptionAsync);
        }

        private static IEnumerable<ProtoField> Champs(ContexteMessage c)
        {
            byte[]? p = ConnectionProtocol.ReadPayload(c.Payload, c.Type);
            return p == null ? Enumerable.Empty<ProtoField>() : ProtoMessage.Parse(p).Fields;
        }

        private static async Task OngletAsync(ContexteMessage c, string quoi, bool abonner)
        {
            long perso = c.Session.CharacterId;
            var membre = GuildStore.MemberOf(perso);
            if (membre == null || !ReglagesMissionsGuilde.Actuelles().Actif) return;
            var e = ServiceMissionsGuilde.SemaineDe(membre.GuildId);
            if (abonner) FenetreMissionsGuilde.Regarde(perso, membre.GuildId);
            var trames = FenetreMissionsGuilde.Trames(membre.GuildId, push: abonner, requete: ConnectionProtocol.RequestId(c.Payload), perso);
            foreach (var t in trames) await c.EnvoyerAsync(t);
            Console.WriteLine($"[Missions] Le personnage {perso} {quoi} (guilde {membre.GuildId}, semaine du {e.Semaine}, " +
                              $"palier {e.Palier}, jauge {e.Points}/{e.JaugePleine}, {e.Reserve.Count} missions) : jff et jei envoyés.");
        }

        private static async Task OptionsAsync(ContexteMessage c)
        {
            var membre = GuildStore.MemberOf(c.Session.CharacterId);
            if (membre == null || !ReglagesMissionsGuilde.Actuelles().Actif) return;
            var e = ServiceMissionsGuilde.SemaineDe(membre.GuildId);
            await c.EnvoyerAsync(ConnectionProtocol.Answer(FenetreMissionsGuilde.Configuration, FenetreMissionsGuilde.CorpsConfiguration(e),
                                                           ConnectionProtocol.RequestId(c.Payload)));
        }

        private static Task PalierAsync(ContexteMessage c)
        {
            int palier = (int)(Champs(c).FirstOrDefault(f => f.FieldNumber == 1 && f.WireType == 0)?.VarIntValue ?? 0);
            var r = ServiceMissionsGuilde.ChoisirPalier(c.Session.CharacterId, palier);
            if (r.Refus != null) Console.WriteLine($"[Missions] Palier {palier} refusé au personnage {c.Session.CharacterId} : {r.Refus}.");
            return Task.CompletedTask;
        }

        /// <summary><c>jgg { 1: jgs { 1: rangs, 2: catégories } }</c> (ordre des deux listes supposé).</summary>
        private static async Task ConfigurationAsync(ContexteMessage c)
        {
            var jgs = Champs(c).FirstOrDefault(f => f.FieldNumber == 1 && f.WireType == 2);
            var (rangs, cats) = jgs == null ? (new List<int>(), new List<int>()) : LireJgs(jgs.BytesValue);
            var r = ServiceMissionsGuilde.ChoisirRangsEtCategories(c.Session.CharacterId, rangs, cats);
            if (r.Refus != null)
                Console.WriteLine($"[Missions] Rangs {ReglesMissionsGuilde.Texte(rangs)} et catégories {ReglesMissionsGuilde.Texte(cats)} " +
                                  $"refusés au personnage {c.Session.CharacterId} : {r.Refus}.");
            var membre = GuildStore.MemberOf(c.Session.CharacterId);
            if (membre == null) return;
            var e = r.Etat ?? ServiceMissionsGuilde.SemaineDe(membre.GuildId);
            await c.EnvoyerAsync(ConnectionProtocol.Answer(FenetreMissionsGuilde.ConfigurationEnregistree,
                                                           FenetreMissionsGuilde.CorpsConfigurationEnregistree(e), ConnectionProtocol.RequestId(c.Payload)));
            if (r.Refus == null) await FenetreMissionsGuilde.RafraichirAsync(membre.GuildId);
        }

        internal static (List<int> Rangs, List<int> Categories) LireJgs(byte[] jgs)
        {
            var rangs = new List<int>();
            var cats = new List<int>();
            foreach (var f in ProtoMessage.Parse(jgs).Fields)
            {
                var liste = f.FieldNumber == 1 ? rangs : f.FieldNumber == 2 ? cats : null;
                if (liste == null) continue;
                if (f.WireType == 0) liste.Add((int)f.VarIntValue);
                else if (f.WireType == 2) liste.AddRange(Deplier(f.BytesValue).Select(v => (int)v));
            }
            return (rangs, cats);
        }

        /// <summary>
        /// <c>jeq { 2: id de la mission }</c> : l'id que le serveur donne dans la carte de mission (<c>jdx</c> 1 : le
        /// n° de la mission, D1b-281) ; la place (1 à 12) est encore acceptée (commandes, bot).
        /// </summary>
        private static Task RelanceAsync(ContexteMessage c)
        {
            long perso = c.Session.CharacterId;
            var champ = Champs(c).FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
            string id = champ == null ? "" : Encoding.UTF8.GetString(champ.BytesValue);
            var membre = GuildStore.MemberOf(perso);
            if (membre == null) return Task.CompletedTask;
            int place = PlaceDe(ServiceMissionsGuilde.SemaineDe(membre.GuildId), id);
            var r = ServiceMissionsGuilde.Relancer(perso, place);
            if (r.Refus != null) Console.WriteLine($"[Missions] Relance « {id} » refusée au personnage {perso} : {r.Refus}.");
            else _ = FenetreMissionsGuilde.RafraichirAsync(membre.GuildId);
            return Task.CompletedTask;
        }

        /// <summary>
        /// <c>jfy</c> (vide, bouton de la fenêtre des récompenses de la semaine) : les guildatons des semaines finies vont au sac
        /// (D1b-282). La réponse <c>jfz</c>/<c>jgc</c> n'est pas envoyée : ses champs ne sont pas établis ; un message le dit.
        /// </summary>
        private static async Task RecompensesAsync(ContexteMessage c)
        {
            long perso = c.Session.CharacterId;
            int n = await RecompensesMissionsGuilde.ReclamerAsync(perso);
            Console.WriteLine($"[Missions] Le personnage {perso} réclame les récompenses de la semaine (jfy) : {n} guildaton(s).");
            await c.EnvoyerAsync(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn, ConnectionProtocol.BuildNotice(
                TextesMissionsGuilde.Get(c.Session.State.Language, n > 0 ? "recompenses_remises" : "recompenses_aucune", n))));
        }

        /// <summary><c>jej { 1: s'inscrire (vrai) ou non, 2: id de la mission }</c> (<c>GuildMissionCard.OnSubscribeMission</c>).</summary>
        private static Task InscriptionAsync(ContexteMessage c)
        {
            long perso = c.Session.CharacterId;
            var champs = Champs(c).ToList();
            bool oui = champs.FirstOrDefault(f => f.FieldNumber == 1 && f.WireType == 0)?.VarIntValue != 0;
            var champ = champs.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
            string id = champ == null ? "" : Encoding.UTF8.GetString(champ.BytesValue);
            var r = ServiceMissionsGuilde.Inscrire(perso, id, oui);
            if (r.Refus != null) Console.WriteLine($"[Missions] Inscription « {id} » refusée au personnage {perso} : {r.Refus}.");
            else if (GuildStore.MemberOf(perso) is { } m) _ = FenetreMissionsGuilde.RafraichirAsync(m.GuildId);
            return Task.CompletedTask;
        }

        internal static int PlaceDe(ServiceMissionsGuilde.Etat e, string id)
        {
            if (!int.TryParse(id.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return 0;
            var parMission = e.Reserve.FirstOrDefault(p => p.Mission.Id == n);
            if (parMission.Mission != null) return parMission.Place;
            return e.Reserve.Any(p => p.Place == n) ? n : 0;
        }

        private static List<long> Deplier(byte[] bytes)
        {
            var res = new List<long>();
            int i = 0;
            while (i < bytes.Length)
            {
                long v = 0;
                int dec = 0;
                while (i < bytes.Length)
                {
                    byte b = bytes[i++];
                    v |= (long)(b & 0x7F) << dec;
                    if ((b & 0x80) == 0) break;
                    dec += 7;
                }
                res.Add(v);
            }
            return res;
        }
    }
}
