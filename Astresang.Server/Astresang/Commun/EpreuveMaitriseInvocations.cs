using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>
    /// Étape D1b-235 (DV.210) : l'épreuve de Marissa Domaseau qui fait gagner la paire commune
    /// « Maîtrise des Invocations » (18646), comme à l'officiel. Données et sources :
    /// <c>datos/epreuve_maitrise_invocations.json</c>.
    /// </summary>
    /// <remarks>
    /// <para>Le parcours : Abrazolargo Sixgarras (4326, [2,-15]) téléporte sur l'Îlot sacré (arbre écrit de
    /// <c>content/npcs/dialogues.json</c>) ; Marissa (PNJ 7584) propose le duel ; « j'accepte l'épreuve » lance
    /// le combat contre le monstre 8021, où le joueur n'a QUE les deux sorts de l'épreuve (30851, 30852) ; le
    /// Pentacle de contrôle (24053) tombe du butin ; la stèle de la carte apprend le sort et prend le Pentacle.</para>
    /// <para>Les sorts de l'épreuve ne vivent que dans la session (<see cref="SessionState.EpreuveInvocations"/>),
    /// jamais en base : ils ne sont donnés qu'en combat, et la marque tombe à la fin du combat, gagné, perdu ou
    /// annulé.</para>
    /// </remarks>
    public static class EpreuveMaitriseInvocations
    {
        public sealed record SortDuCombat(int Sort, int Grade);

        public sealed class Donnees
        {
            public int Sort { get; init; }
            public int Pnj { get; init; }
            public long Carte { get; init; }
            public long PhraseDuel { get; init; }
            public long PhraseReussie { get; init; }
            public long PhraseApres { get; init; }
            public long ReponseAccepter { get; init; }
            public long ReponseAttendre { get; init; }
            public long ReponseStele { get; init; }
            public IReadOnlyList<long> ReponsesAstrub { get; init; } = Array.Empty<long>();
            public long RetourAstrub { get; init; }
            public int Monstre { get; init; }
            public int Pentacle { get; init; }
            public int SteleElement { get; init; }
            public int SteleCase { get; init; }
            public int SteleGfx { get; init; }
            public IReadOnlyList<SortDuCombat> SortsDuCombat { get; init; } = Array.Empty<SortDuCombat>();
        }

        /// <summary>Ce que Marissa dit, selon où en est le personnage.</summary>
        public enum Etape { Duel, Reussie, Apres }

        private static readonly Lazy<Donnees?> _donnees = new(() => Lire(Fichier()));

        /// <summary>Les données ; fichier absent ou illisible : rien (l'épreuve n'existe pas, et le serveur le dit).</summary>
        public static Donnees? Actuelles => _donnees.Value;

        internal static string Fichier()
            => Path.Combine(Astresang.Launcher.Paths.Root, "datos", "epreuve_maitrise_invocations.json");

        internal static Donnees? Lire(string fichier)
        {
            if (!File.Exists(fichier)) return null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
                var r = doc.RootElement;
                var phrases = r.GetProperty("phrases");
                var reponses = r.GetProperty("reponses");
                var stele = r.GetProperty("stele");
                return new Donnees
                {
                    Sort = r.GetProperty("sort").GetInt32(),
                    Pnj = r.GetProperty("pnj").GetInt32(),
                    Carte = r.GetProperty("carte").GetInt64(),
                    PhraseDuel = phrases.GetProperty("duel").GetInt64(),
                    PhraseReussie = phrases.GetProperty("reussie").GetInt64(),
                    PhraseApres = phrases.GetProperty("apres").GetInt64(),
                    ReponseAccepter = reponses.GetProperty("accepter").GetInt64(),
                    ReponseAttendre = reponses.GetProperty("attendre").GetInt64(),
                    ReponseStele = reponses.GetProperty("stele").GetInt64(),
                    ReponsesAstrub = reponses.GetProperty("astrub").EnumerateArray().Select(x => x.GetInt64()).ToList(),
                    RetourAstrub = r.GetProperty("retour_astrub").GetInt64(),
                    Monstre = r.GetProperty("monstre").GetInt32(),
                    Pentacle = r.GetProperty("pentacle").GetInt32(),
                    SteleElement = stele.GetProperty("element").GetInt32(),
                    SteleCase = stele.GetProperty("case").GetInt32(),
                    SteleGfx = stele.GetProperty("gfx").GetInt32(),
                    SortsDuCombat = r.GetProperty("sorts_du_combat").EnumerateArray()
                        .Select(s => new SortDuCombat(s.GetProperty("sort").GetInt32(), s.GetProperty("grade").GetInt32())).ToList(),
                };
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException or FormatException)
            {
                Console.WriteLine($"[Épreuve des invocations] epreuve_maitrise_invocations.json illisible, pas d'épreuve : {ex.Message}");
                return null;
            }
        }

        // ── Ce qui se décide sans réseau (les tests le prennent ici) ─────────────────────────────

        /// <summary>La phrase de Marissa : sort déjà su, Pentacle en poche (épreuve gagnée), ou le duel.</summary>
        internal static Etape EtapeDe(bool sortConnu, int pentaclesDansLeSac)
            => sortConnu ? Etape.Apres : pentaclesDansLeSac > 0 ? Etape.Reussie : Etape.Duel;

        /// <summary>La phrase et ses réponses, pour une étape.</summary>
        internal static (long Phrase, long[] Reponses) Dialogue(Donnees d, Etape etape)
        {
            long astrub(int i) => d.ReponsesAstrub.Count > i ? d.ReponsesAstrub[i] : d.ReponsesAstrub.LastOrDefault();
            return etape switch
            {
                Etape.Duel => (d.PhraseDuel, new[] { d.ReponseAccepter, d.ReponseAttendre, astrub(0) }.Where(x => x != 0).ToArray()),
                Etape.Reussie => (d.PhraseReussie, new[] { d.ReponseStele, astrub(1) }.Where(x => x != 0).ToArray()),
                _ => (d.PhraseApres, new[] { astrub(2) }.Where(x => x != 0).ToArray()),
            };
        }

        /// <summary>
        /// Les sorts du combat d'épreuve, ou null : seulement en combat, et seulement pour qui a accepté le duel.
        /// Ils remplacent tous les sorts du personnage (le guide : « vous possédez seulement 2 sorts »).
        /// </summary>
        internal static IReadOnlyList<SortDuCombat>? SortsEnCombat(SessionState etat, Donnees? d)
            => d != null && etat.EpreuveInvocations && etat.IsInFight && d.SortsDuCombat.Count > 0 ? d.SortsDuCombat : null;

        /// <summary>Les sorts du combat d'épreuve de la session en cours, ou null.</summary>
        public static IReadOnlyList<SortDuCombat>? SortsEnCombat() => SortsEnCombat(SessionContext.State, Actuelles);

        /// <summary>Le grade imposé d'un sort de l'épreuve (sinon le grade se lit au niveau, et 30851 prendrait son grade 3).</summary>
        public static int? GradeImpose(int sort)
        {
            var sorts = SortsEnCombat();
            if (sorts == null) return null;
            foreach (var s in sorts) if (s.Sort == sort) return s.Grade;
            return null;
        }

        /// <summary>
        /// La fin d'un combat : la marque de l'épreuve tombe pour chacun de ses joueurs, gagné ou perdu (les sorts
        /// prêtés partent avec elle). Rend le nombre de personnages concernés.
        /// </summary>
        internal static int OublierLesSorts(IEnumerable<SessionState> etats)
        {
            int n = 0;
            foreach (var e in etats)
            {
                if (!e.EpreuveInvocations) continue;
                e.EpreuveInvocations = false;
                n++;
            }
            return n;
        }

        /// <summary>
        /// Dans le duel : l'arme du personnage est refusée (le guide : « vous possédez seulement 2 sorts ») ; un
        /// sort d'invocation n'est lancé que si sa condition d'états tient (30854, « Vaguelette » du Pichon Bleu,
        /// porte <c>HS=2130</c> dans SpellLevels.StatesCriterion : il ne tape que contrôlé, l'état 2130 étant posé
        /// par l'effet 950 de 30852).
        /// </summary>
        internal static bool LancementRefuse(int sort, bool lanceurEstInvoque, bool conditionDEtatsTenue)
            => lanceurEstInvoque ? !conditionDEtatsTenue : sort == 0;

        /// <summary>
        /// La stèle : n'apprend le sort qu'à qui a le Pentacle et ne connaît pas encore la paire.
        /// </summary>
        internal static bool SteleApprend(bool sortConnu, int pentaclesDansLeSac) => !sortConnu && pentaclesDansLeSac > 0;

        // ── Le jeu ─────────────────────────────────────────────────────────────────────────────

        private static bool Connu(int sort) => SortsCommunsElements.Connu(sort);

        /// <summary>L'ouverture du dialogue de Marissa : sa phrase selon l'étape. Rend vrai si c'était elle.</summary>
        internal static async Task<bool> OuvrirAsync(NetworkStream stream, Npcs.Spawn npc, long carte)
        {
            var d = Actuelles;
            var etat = SessionContext.State;
            if (d == null || npc.NpcId != d.Pnj || etat.CharacterId <= 0 || etat.IsInFight) return false;

            var etape = EtapeDe(Connu(d.Sort), Equipment.HowMany(d.Pentacle));
            var (phrase, reponses) = Dialogue(d, etape);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Ioc, ConnectionProtocol.BuildNpcDialog(carte, npc.ContextualId)));
            etat.OpenDialogueNpcId = npc.NpcId;
            etat.OpenDialogueMapId = carte;
            etat.OpenDialogueMessage = phrase;
            await NpcHandler.PreguntarAsync(stream, phrase, reponses);
            Console.WriteLine($"[Épreuve des invocations] Marissa parle au personnage {etat.CharacterId} : étape {etape}, phrase {phrase}.");
            return true;
        }

        /// <summary>Une réponse à Marissa : vrai si c'était elle (le dialogue est alors traité ici).</summary>
        internal static async Task<bool> RepondreAsync(NetworkStream stream, SessionState etat, long reponse)
        {
            var d = Actuelles;
            if (d == null || etat.OpenDialogueNpcId != d.Pnj) return false;

            if (reponse == d.ReponseAccepter && etat.OpenDialogueMessage == d.PhraseDuel)
            {
                await NpcHandler.CloseAsync(stream);
                await LancerAsync(stream, d, etat);
                return true;
            }
            if (d.ReponsesAstrub.Contains(reponse))
            {
                await NpcHandler.CloseAsync(stream);
                await WorldMoveHandler.TeleportAsync(stream, d.RetourAstrub);
                Console.WriteLine($"[Épreuve des invocations] Le personnage {etat.CharacterId} retourne à Astrub (carte {d.RetourAstrub}).");
                return true;
            }
            if (reponse == d.ReponseAttendre || reponse == d.ReponseStele)
            {
                await NpcHandler.CloseAsync(stream);
                return true;
            }
            return false;
        }

        /// <summary>Le duel : Marissa (monstre 8021) seule, groupe hors carte, les sorts de l'épreuve marqués dans la session.</summary>
        private static async Task LancerAsync(NetworkStream stream, Donnees d, SessionState etat)
        {
            if (etat.IsInFight) return;
            if (Connu(d.Sort))
            {
                Console.WriteLine($"[Épreuve des invocations] Le personnage {etat.CharacterId} connaît déjà le sort {d.Sort} : pas de duel.");
                return;
            }
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (d.Monstre, 0) });
            if (groupe == null)
            {
                Console.WriteLine($"[Épreuve des invocations] Monstre {d.Monstre} inconnu : pas de duel.");
                return;
            }

            etat.EpreuveInvocations = true;
            Console.WriteLine($"[Épreuve des invocations] Duel lancé pour le personnage {etat.CharacterId} : " +
                              $"sorts du combat {string.Join(", ", d.SortsDuCombat.Select(s => s.Sort))}.");
            try
            {
                await FightHandler.InitiateFightFromMobCollision(stream, groupe, etat.MapId);
            }
            finally
            {
                // Le combat n'a pas pu s'ouvrir : la marque ne doit pas attendre le prochain.
                if (!etat.IsInFight) etat.EpreuveInvocations = false;
            }
        }

        /// <summary>La stèle de l'Îlot sacré : avec le Pentacle, le sort s'apprend et le Pentacle part.</summary>
        public static async Task SteleAsync(NetworkStream stream, long carte, int element)
        {
            var d = Actuelles;
            if (d == null || carte != d.Carte || element != d.SteleElement) return;
            long perso = SessionContext.State.CharacterId;

            if (!SteleApprend(Connu(d.Sort), Equipment.HowMany(d.Pentacle)))
            {
                Console.WriteLine($"[Épreuve des invocations] Stèle : le personnage {perso} connaît déjà le sort ou n'a pas le Pentacle.");
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(1, 1, Array.Empty<string>())));
                return;
            }
            if (!await Equipment.TakeAsync(stream, d.Pentacle, 1))
            {
                Console.WriteLine($"[Épreuve des invocations] Stèle : le Pentacle {d.Pentacle} n'a pas pu être pris.");
                return;
            }

            SpellChoices.Apprendre(d.Sort);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Hms, ConnectionProtocol.BuildSpellList(GameState.Breed,
                    GameState.CharacterLevel, SessionContext.Current.AccountId)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Itg, ConnectionProtocol.BuildSpellBar(GameState.Breed, GameState.CharacterLevel)));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(SortsApprenables.MessageAppris,
                    d.Sort.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            Console.WriteLine($"[Épreuve des invocations] Stèle : sort {d.Sort} appris par le personnage {perso}, Pentacle pris.");
        }

        /// <summary>La fin d'un combat (gagné, perdu) ou son annulation : les sorts de l'épreuve partent.</summary>
        internal static void AuFinDuCombat(FightInstance combat)
        {
            var etats = new List<SessionState>();
            foreach (var f in combat.Todos)
            {
                if (f == null || f.IsMonster || f.EsInvocado || f.EsIlusion) continue;
                var s = SessionRegistry.FindByCharacter(f.Id);
                if (s != null) etats.Add(s.State);
            }
            int n = OublierLesSorts(etats);
            if (n > 0)
                Console.WriteLine($"[Épreuve des invocations] Combat #{combat.FightId} fini : sorts de l'épreuve retirés à {n} personnage(s).");
        }
    }

    /// <summary>Le module de <see cref="EpreuveMaitriseInvocations"/> : la fin des combats écoutée.</summary>
    internal sealed class ModuleEpreuveMaitriseInvocations : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("EpreuveInvocations",
                "l'épreuve de Marissa qui fait gagner Maîtrise des Invocations (D1b-235, DV.210)", Demarrer);
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            FightEvents.Acaba += (f, _) => EpreuveMaitriseInvocations.AuFinDuCombat(f);
            FightEvents.Anula += EpreuveMaitriseInvocations.AuFinDuCombat;
            var d = EpreuveMaitriseInvocations.Actuelles;
            Console.WriteLine(d == null
                ? "[Épreuve des invocations] Pas de fichier epreuve_maitrise_invocations.json : pas d'épreuve."
                : $"[Épreuve des invocations] PNJ {d.Pnj} sur la carte {d.Carte}, stèle {d.SteleElement}, sort {d.Sort}.");
        }
    }
}
