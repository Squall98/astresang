using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Alignements
{
    internal sealed class ServiceAlignement : IFournitModules
    {
        private static readonly Lazy<DonneesAlignement?> Fichier = new(() =>
        {
            string chemin = Paths.Resolve(DonneesAlignement.Fichier);
            return File.Exists(chemin)
                ? DonneesAlignement.Lire(chemin, (Quests.Book ?? new QuestCatalogue()).All())
                : null;
        });

        internal static DonneesAlignement? Donnees => Fichier.Value;

        /// <summary>Le temps laissé au tour de la session pour se libérer avant de refuser ; raccourci dans les tests.</summary>
        internal static Func<TimeSpan> AttenteDuTour { get; set; } =
            () => TimeSpan.FromSeconds(Math.Max(1, ReglagesServeur.Entier(ReglagesAlignement.AttenteTour)));

        /// <summary>La base du monde ; remplacée dans les tests.</summary>
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        /// <summary>
        /// Relecture D1b-192 (E2) : les étapes dont la récompense est déjà versée parmi ces quêtes, d'après le journal
        /// (toutes celles d'une quête finie, celles d'avant l'étape en cours sinon). Une quête répétable repaie à
        /// chaque tour : elle n'est pas retenue.
        /// </summary>
        internal static int[] EtapesPayees(QuestCatalogue catalogue, QuestLog journal, IEnumerable<int> quetes)
        {
            var payees = new List<int>();
            foreach (int id in quetes)
            {
                if (!journal.Runs.TryGetValue(id, out var cours) || catalogue.Of(id) is not { Repeatable: false } quete) continue;
                foreach (var etape in quete.Steps)
                {
                    if (!cours.Finished && etape.Id == cours.StepId) break;
                    payees.Add(etape.Id);
                }
            }
            return payees.ToArray();
        }

        /// <summary>
        /// Relecture D1b-192 (E2) : cette étape d'une quête de cité a déjà payé ce personnage avant qu'il change de
        /// camp. Une base illisible ne ferme rien : la récompense part comme avant.
        /// </summary>
        internal static bool RecompenseDejaVersee(long personnage, QuestStep etape)
        {
            if (Donnees is not { } data || !data.EstQueteDeCite(etape.QuestId)) return false;
            try
            {
                using var connexion = new SqliteConnection(Chaine());
                connexion.Open();
                return MagasinAlignements.EtapeDejaPayee(connexion, personnage, etape.Id);
            }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Alignements] Trace des récompenses illisible ({ex.SqliteErrorCode}) : l'étape {etape.Id} paie.");
                return false;
            }
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new("Alignements", "les milices, les ordres et l’honneur", () =>
            {
                if (Donnees == null) throw new FileNotFoundException(DonneesAlignement.Fichier);
                HonneurEtAiles.Brancher();
                Agression.Brancher();
                HonneurAgression.Brancher();
            }) { Essentiel = true, Apres = new[] { "Quests" } };
        }

        internal static bool VerifierQuetes => ReglagesServeur.Booleen(Quests.ReglageAlignement);

        internal static void Lier(QuestLog log, SessionState etat)
        {
            log.Alignment = () => VerifierQuetes ? (etat.Alignement.Camp, etat.Alignement.Niveau) : null;
            log.Rank = () => VerifierQuetes ? etat.Alignement.Rang : null;
            log.StartAllowed = quete => PeutPrendre(Donnees, VerifierQuetes, etat.Alignement.Camp, quete, log.Active);
            if (Donnees is { } regles) etat.Alignement = regles.AvecProgression(etat.Alignement, log.Finished);
        }

        internal static bool PeutPrendre(DonneesAlignement? regles, bool verifier, int camp, Quest quete,
            Func<int, bool>? enCours = null)
        {
            int demande = regles?.CampDe(quete) ?? 0;
            return !verifier || demande == 0 || (demande == camp
                && (enCours == null || regles!.ChoixDOrdreDisponible(camp, quete.Id, enCours)));
        }

        internal static bool PeutSupposerLaPhrase(Quest quete, int pnj)
            => VerifierQuetes && ReglagesServeur.Booleen(ReglagesAlignement.PhraseDuCamp)
                && Donnees?.CampDe(quete) > 0 && quete.Givers.Any(g => g.NpcId == pnj && g.MapId > 0);

        internal static async Task QueteTermineeAsync(NetworkStream stream, int quete)
        {
            var etat = SessionContext.State;
            if (Donnees is not { } data || etat.Quests is not { } journal
                || !data.QuetesDuCamp(etat.Alignement.Camp).Contains(quete)) return;

            lock (etat)
            {
                var apres = data.AvecProgression(etat.Alignement, journal.Finished);
                if (apres == etat.Alignement) return;
                etat.Alignement = apres;
            }
            await FicheAsync(stream);
        }

        /// <summary>Ce qu'un changement de camp a écrit : le solde payé, les quêtes oubliées, les objets retirés.</summary>
        internal sealed record Changement(long? Solde, int[] Quetes, List<MagasinObjetsDeQuete.Retrait> Retraits);

        internal static async Task<bool> ChangerAsync(NetworkStream stream, int camp,
            DonneesAlignement.Milice? recrutement = null, int prix = 0)
        {
            var etat = SessionContext.State;
            // D1b-191 : les quêtes de l'ancien camp encore suivies, relevées avant que le journal les oublie.
            int[] suivies = Donnees is { } d0 && etat.Quests != null
                ? QuetesSuivies(etat.Quests, d0.QuetesDuCamp(etat.Alignement.Camp))
                : Array.Empty<int>();
            if (await MuterAsync(SessionContext.Current, camp, recrutement, prix) is not { } fait) return false;
            var (solde, quetes, retraits) = fait;

            foreach (var r in retraits)
                await EcrireAsync(stream, r.Reste == 0
                    ? ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(r.Uid))
                    : Equipment.LeftOf(r.Uid, r.Reste));
            if (retraits.Count > 0)
                await EcrireAsync(stream, ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max(etat))));
            if (solde.HasValue)
                await EcrireAsync(stream, ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(solde.Value)));
            await HonneurEtAiles.RafraichirAsync(stream);
            if (quetes.Length > 0) await Quests.SendJournalAsync(stream);
            foreach (var trame in TramesDeRetraitDuSuivi(suivies)) await EcrireAsync(stream, trame);
            await Quests.SendMarksAsync(stream, etat.MapId);
            return true;
        }

        /// <summary>Les quêtes de l'ancien camp encore en cours, donc dans « Quêtes suivies » du client.</summary>
        internal static int[] QuetesSuivies(QuestLog journal, IEnumerable<int> quetes)
            => quetes.Where(journal.Active).ToArray();

        /// <summary>
        /// Le journal (idr) seul ne retire pas une quête du suivi du client : c'est l'ied {1: quête}, le même
        /// qu'à la fin d'une quête (D1b-150), qui la retire. Sans lui, la quête 55 restait suivie après Morrie (D1b-191).
        /// </summary>
        internal static IEnumerable<byte[]> TramesDeRetraitDuSuivi(IEnumerable<int> quetes)
            => quetes.Select(q => ConnectionProtocol.Push(Op.Ied, QuestProtocol.BuildQuestValidated(q)));

        /// <summary>Le changement de camp lui-même (base et session), sans rien envoyer au jeu.</summary>
        internal static async Task<Changement?> MuterAsync(GameSession session, int camp,
            DonneesAlignement.Milice? recrutement = null, int prix = 0)
        {
            var etat = session.State;
            if (Donnees is not { } data || etat.CharacterId <= 0 || etat.IsInFight || etat.Quests == null) return null;

            // Relecture D1b-192 (E3) : un seul chemin d'écriture du solde. Le tour de la session est celui que prennent
            // les sauvegardes (MicroSauvegardes, panel, console) : sans lui, une sauvegarde préparée avant le paiement
            // pouvait réécrire l'ancien solde après la transaction. Le solde est lu, payé et publié sous ce tour.
            var tour = session.UnoCadaVez;
            if (!await tour.WaitAsync(AttenteDuTour()))
            {
                Console.WriteLine($"[Alignements] Changement de camp du personnage {etat.CharacterId} refusé : sa session est occupée.");
                return null;
            }
            try
            {
                return Muter(etat, data, camp, recrutement, prix);
            }
            finally { tour.Release(); }
        }

        private static Changement? Muter(SessionState etat, DonneesAlignement data, int camp,
            DonneesAlignement.Milice? recrutement, int prix)
        {
            long? solde;
            int[] quetes;
            int[] payees;
            List<MagasinObjetsDeQuete.Retrait> retraits;
            lock (etat)
            {
                var avant = etat.Alignement;
                long maintenant = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (camp == avant.Camp || (camp != 0 && data.DuCamp(camp) == null)) return null;
                if (avant.Camp == 0 && recrutement?.Camp != camp) return null;
                if (avant.Camp != 0)
                {
                    if (!avant.PeutQuitter(maintenant, (int)ReglagesServeur.Entier(ReglagesAlignement.Delai))) return null;
                    if (recrutement != null) return null;
                    if (camp == 0 && data.TarifDe(avant.Niveau)?.Prix != prix) return null;
                    if (camp != 0 && camp != ReglagesServeur.Entier(ReglagesAlignement.CampMinoritaire)) return null;
                }
                if (etat.Kamas < prix) return null;

                solde = prix > 0 ? etat.Kamas - prix : null;
                quetes = data.QuetesDuCamp(avant.Camp);
                // Le journal du camp s'efface : la trace de ce qu'il a déjà payé reste (E2).
                payees = Quests.Book is { } catalogue ? EtapesPayees(catalogue, etat.Quests, quetes) : Array.Empty<int>();
                using var connexion = new SqliteConnection(Chaine());
                connexion.Open();
                var apres = avant.ChangerDeCamp(camp, maintenant);
                var retires = MagasinAlignements.Changer(connexion, etat.CharacterId, avant, apres, recrutement, solde, quetes, payees);
                if (retires == null) return null;
                retraits = retires;

                etat.Quests.Oublier(quetes);
                etat.Alignement = data.AvecProgression(apres, etat.Quests.Finished);
                if (solde.HasValue) etat.Kamas = solde.Value;
                foreach (var retrait in retraits) Equipment.Remove(retrait.Uid, retrait.Quantite);
                return new Changement(solde, quetes, retraits);
            }
        }

        internal static Task FicheAsync(NetworkStream stream)
            => EcrireAsync(stream, ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));

        private static Task EcrireAsync(NetworkStream stream, byte[] trame)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame);
    }
}
