using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Achievements;
using Astresang.World.Fights;
using Astresang.World.Quests;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>
    /// Ce qui réveille les succès (étape D1b-135). Jusque-là, seule une fin de quête en donnait.
    ///
    ///   carte affichée   la sous-zone est découverte ; niveau, métiers, sac et objectifs de quête sont rejugés.
    ///                    À la première carte de la connexion, tout le catalogue, une fois.
    ///   combat gagné     <see cref="ComptageCombat"/>, au partage des gains ; l'annonce part au retour sur la carte.
    ///   niveau, métier   tout de suite (<c>Experiencia.GanarAsync</c>, <c>WorkshopHandler.SendLevelUpAsync</c>).
    ///   atelier          fabriqué, brisé.
    ///   quête finie      le nombre de fois (QF), puis <c>Achievements.AfterQuestAsync</c>.
    ///
    /// Aucune lecture de base sur ces chemins : les compteurs sont lus une fois, à l'entrée en jeu, et une
    /// écriture n'a lieu que quand un compteur bouge.
    /// </summary>
    internal static class ServiceSucces
    {
        internal const string Module = "Succes";
        internal const string CleTypeDeServeur = "succes.type_serveur";

        /// <summary>Le type « Classique » de ServerGameTypes (client 3.6.10.11).</summary>
        internal const int ServeurClassique = 0;

        /// <summary>Le plus grand type de ServerGameTypes : 5, Temporis.</summary>
        internal const int DernierTypeDeServeur = 5;

        internal static int TypeDeServeur() => (int)ReglagesServeur.Entier(CleTypeDeServeur);

        /// <summary>Ce qui peut avoir changé d'une carte à l'autre sans qu'un événement le dise.</summary>
        private static readonly AchievementSignal[] ALaCarte =
        {
            new("PJ"), new("METIERS"), new("PO"), new("HD"), new("Pm"), new("Qo"), new("Pa"), new("Pr"), // PL : SuiviSucces.NiveauAChange
        };

        internal static void Demarrer()
        {
            // Un module qui lève arrête le serveur : sans succès, on joue quand même.
            if (!PreparerLaBase(() => MagasinSucces.Actuel)) return;

            Accroches.CarteAffichee -= CarteAfficheeAsync;
            Accroches.CarteAffichee += CarteAfficheeAsync;
            Accroches.ObjetAjoute -= ObjetArrive;
            Accroches.ObjetAjoute += ObjetArrive;
            FightEvents.AlRepartir -= CombatFini;
            FightEvents.AlRepartir += CombatFini;
            QuestLog.QuestCompleted -= QueteFinie;
            QuestLog.QuestCompleted += QueteFinie;
            Accroches.PnjParle -= PnjParleAsync;
            Accroches.PnjParle += PnjParleAsync;
        }

        /// <summary>Les sous-zones des halls de guilde (client 3.6.10.11, SubAreas 1112 à 1118 : « Hall de guilde … »).</summary>
        internal static readonly HashSet<int> SousZonesDesHalls = new() { 1112, 1113, 1114, 1115, 1116, 1117, 1118 };

        /// <summary>
        /// Étape D1b-310 : un PNJ à qui l'on parle, retenu seulement si un succès l'attend (objectif « Parler à … »,
        /// BI du client remplacé par PARLER dans datos/succes_supplements.json).
        /// </summary>
        private static async Task PnjParleAsync(GameSession session, int pnj, long carte)
        {
            var book = Achievements.Book;
            var suivi = session == null ? null : Suivi(session.State);
            if (book == null || suivi == null || session!.Stream == null) return;
            var signal = new AchievementSignal(AchievementCounters.TalkedTo, pnj);
            if (book.WaitingOn(signal).Count == 0 || !suivi.UneFois(AchievementCounters.TalkedTo, pnj)) return;
            Console.WriteLine($"[Succès] Le personnage {suivi.Personnage} a parlé au PNJ {pnj} qu'un succès attend.");
            using (SessionContext.Push(session)) await Achievements.ReveillerAsync(session.Stream, signal);
        }

        internal static SuiviSucces? Suivi(SessionState etat) => etat.Achievements?.Character as SuiviSucces;

        internal static bool PreparerLaBase(Func<MagasinSucces> magasinDuServeur)
        {
            try
            {
                var magasin = magasinDuServeur();
                magasin.CreerTables();
                int anciens = magasin.InscrireLesAnciens();
                if (anciens > 0) Console.WriteLine($"[Succès] {anciens} succès d'avant inscrits au registre des comptes.");
                return true;
            }
            catch (Exception ex)
            {
                PannesSucces.Noter("démarrage, les succès restent coupés", ex);
                return false;
            }
        }

        private static async Task CarteAfficheeAsync(GameSession session, long carte)
        {
            var suivi = Suivi(session.State);
            if (suivi == null || session.Stream == null) return;

            using (SessionContext.Push(session))
            {
                if (MapManager.Maps.TryGetValue(carte, out var info))
                {
                    suivi.Decouvrir(info.SubAreaId);
                    // Étape D1b-310 : le hall de sa guilde (HP=1,1 du client), supposé : un hall visité par un membre
                    // d'une guilde est le sien (le hall est propre à chaque guilde).
                    if (SousZonesDesHalls.Contains(info.SubAreaId) && !suivi.DejaVu(AchievementCounters.GuildHall, 1)
                        && GuildStore.GuildOf(suivi.Personnage) != null)
                        suivi.UneFois(AchievementCounters.GuildHall, 1);
                }
                // Une carte qu'un succès attend (BI du client remplacé par CARTE) : retenue la première fois.
                if (carte > 0 && carte <= int.MaxValue && Achievements.Book is { } book
                    && book.WaitingOn(new AchievementSignal(AchievementCounters.MapSeen, (int)carte)).Count > 0)
                    suivi.UneFois(AchievementCounters.MapSeen, (int)carte);
                await Achievements.ReveillerAsync(session.Stream, ALaCarte);
            }
        }

        private static void ObjetArrive(ObjetAjoute objet)
        {
            var book = Achievements.Book;
            if (book == null) return;

            bool aObtenir = book.Supplement.ItemsToObtain.Contains(objet.Gid);
            if (!aObtenir && book.WaitingOn(new AchievementSignal("PO", objet.Gid)).Count == 0) return;

            var session = SessionRegistry.FindByCharacter(objet.Personnage);
            var suivi = session == null ? null : Suivi(session.State);
            if (suivi == null) return;

            if (aObtenir)
                suivi.Ajouter(new Dictionary<(string, int), long> { [(AchievementCounters.Obtained, objet.Gid)] = objet.Quantite });
            suivi.ARevoir(new AchievementSignal("PO", objet.Gid));
        }

        /// <summary>
        /// Un système ajouté (élevage, missions de guilde, ligues ; étape D1b-297) a fait bouger un de ses compteurs :
        /// le suivi du personnage (ou de chaque personnage en jeu, <paramref name="personnage"/> à 0) relira ce code et
        /// rejugera ses succès au prochain réveil (carte, combat…). Ne lève jamais.
        /// </summary>
        internal static void Signaler(string code, long personnage = 0)
        {
            try
            {
                IReadOnlyList<GameSession> sessions = personnage > 0
                    ? (SessionRegistry.FindByCharacter(personnage) is { } une ? new[] { une } : Array.Empty<GameSession>())
                    : SessionRegistry.InWorld();
                foreach (var session in sessions)
                {
                    var suivi = Suivi(session.State);
                    if (suivi == null) continue;
                    suivi.Oublier(code);
                    suivi.ARevoir(new AchievementSignal(code));
                }
            }
            catch (Exception ex)
            {
                PannesSucces.Noter($"signal {code}", ex);
            }
        }

        /// <summary>
        /// Une monture sauvage capturée (étape D1b-313) : compte comme « obtenue » (HD) pour les succès « capturer »,
        /// même si elle va droit à l'étable sans passer par le sac. Ne lève jamais.
        /// </summary>
        internal static void Capture(long personnage, int objet)
        {
            try
            {
                var session = SessionRegistry.FindByCharacter(personnage);
                var suivi = session == null ? null : Suivi(session.State);
                if (suivi == null) return;
                suivi.Ajouter(new Dictionary<(string, int), long> { [(AchievementCounters.Obtained, objet)] = 1 });
                suivi.ARevoir(new AchievementSignal(AchievementCounters.Obtained, objet));
            }
            catch (Exception ex)
            {
                PannesSucces.Noter($"capture {objet}", ex);
            }
        }

        private static void QueteFinie(int quete)
        {
            var suivi = Suivi(SessionContext.State);
            suivi?.Ajouter(new Dictionary<(string, int), long> { [(AchievementCounters.QuestRepeated, quete)] = 1 });
            // D1b-313 : une formation des Justiciers finie entraîne une recrue (succès 1030, supposée).
            if (suivi != null && RecruesJusticiers.Actuelles?.Entrainee(quete, m => suivi.DejaVu(AchievementCounters.Recruit, m)) is int recrue
                && suivi.UneFois(AchievementCounters.Recruit, recrue))
            {
                suivi.ARevoir(new AchievementSignal(AchievementCounters.Recruit, recrue));
                Console.WriteLine($"[Succès] Le personnage {suivi.Personnage} a entraîné la recrue {recrue} (quête {quete}).");
            }
        }

        /// <summary>
        /// Le partage des gains : le seul point de chaque combat qui passe par chaque joueur, défis jugés,
        /// avant son expérience.
        /// </summary>
        private static void CombatFini(Reparto reparto)
        {
            var fight = reparto.Combate;
            if (!reparto.Gano || fight == null || !fight.Reglas.EnfrenteHayMonstruos || !fight.Reglas.ReparteBotin) return;

            var etat = SessionContext.State.CharacterId == reparto.Personaje
                ? SessionContext.State
                : SessionRegistry.FindByCharacter(reparto.Personaje)?.State;
            if (etat == null) return;

            var suivi = Suivi(etat);
            suivi?.Ajouter(ComptageCombat.Compter(Victoire(fight, etat.CharacterId, etat.CharacterLevel)));
        }

        internal static VictoireSucces Victoire(FightInstance fight, long personnage, int niveau)
        {
            var battus = fight.Rojo.Where(m => m.IsMonster && !m.IsAlive && !m.EsInvocado && !m.EsIlusion && m.MonsterId > 0).ToList();

            // ChallengesBroken reçoit tous les défis une fois jugés ; les ratés seuls sont dans RetosFallidos.
            var rates = fight.RetosFallidos;
            var reussis = rates == null
                ? new List<int>()
                : fight.ChallengesFixed.Select(defi => defi.Id).Where(id => !rates.Contains(id)).Distinct().ToList();

            long carte = fight.RoleplayMapId;
            int intensite = 0, gardiens = 0;
            if (carte != 0 && Dreams.De(personnage) is { } songe && Dreams.IsDreamMap(carte))
            {
                intensite = songe.Dificultad;
                gardiens = battus.Count(m => Dreams.IsBoss(m.MonsterId));
            }

            // D1b-302 : un lieu de boss hors donjon (Grozilla et Grasmera dans le Cratère Minus de Vulkania,
            // D1b-273) compte comme la salle du boss pour « EM>…,d » comme pour ses défis.
            var ids = battus.Select(m => m.MonsterId).ToList();
            bool enDonjon = carte != 0 && (DungeonManager.IsRoom(carte) || SallesDeBossHorsDonjon.LieuDe(carte, ids) != null);
            return new VictoireSucces(ids, reussis,
                                      enDonjon,
                                      fight.NiveauGroupeAuDepart ?? battus.Sum(m => m.Level), niveau, intensite, gardiens);
        }

        // ─── Les ateliers ─────────────────────────────────────────────────────

        /// <summary>Appelé au milieu de l'atelier : ne lève jamais.</summary>
        internal static Task FabriqueAsync(NetworkStream stream, int objet, int combien)
            => NoterAsync(stream, "fabrication", () => new Dictionary<(string, int), long>
            {
                [(AchievementCounters.Crafted, AchievementCounters.Any)] = combien,
                [(AchievementCounters.Crafted, objet)] = combien,
            });

        /// <summary>
        /// Étape D1b-310 : un cadeau emballé (.emballer, D1b-306) compte comme ce cadeau fabriqué (EC>13007,… : « Fabriquer
        /// 1 Cadeau de Nowel Écarlate », supposé (web) : à l'officiel il sort de l'atelier d'emballage). Pas « un objet
        /// quelconque » fabriqué. Ne lève jamais.
        /// </summary>
        internal static Task EmballeAsync(NetworkStream stream, int cadeau)
            => NoterAsync(stream, "emballage", () => new Dictionary<(string, int), long> { [(AchievementCounters.Crafted, cadeau)] = 1 });

        /// <summary>Appelé à la fin du concasseur : ne lève jamais.</summary>
        internal static Task BriseAsync(NetworkStream stream, IReadOnlyDictionary<int, int> brises, long runes)
            => NoterAsync(stream, "brisage", () =>
            {
                var ajouts = new Dictionary<(string, int), long>();
                foreach (var (objet, combien) in brises) ajouts[(AchievementCounters.Broken, objet)] = combien;
                if (runes > 0) ajouts[(AchievementCounters.Runes, AchievementCounters.Any)] = runes;
                return ajouts;
            });

        /// <summary>Un objet utilisé depuis le sac (critère EI, étape D1b-255) : ne lève jamais.</summary>
        internal static Task UtiliseAsync(NetworkStream? stream, int objet)
            => stream == null ? Task.CompletedTask : NoterAsync(stream, "objet utilisé", () => new Dictionary<(string, int), long>
            {
                [(AchievementCounters.Used, objet)] = 1,
            });

        private static async Task NoterAsync(NetworkStream stream, string moment,
                                             Func<IReadOnlyDictionary<(string, int), long>> quoi)
        {
            try
            {
                var suivi = Suivi(SessionContext.State);
                if (suivi != null && suivi.Ajouter(quoi())) await Achievements.ReveillerAsync(stream);
            }
            catch (Exception ex)
            {
                PannesSucces.Noter(moment, ex);
            }
        }
    }

    /// <summary>Le module, au démarrage : après la base (ses tables) et le catalogue des succès.</summary>
    internal sealed class ModuleSucces : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage(ServiceSucces.Module,
                "les succès : réveil au niveau, au combat, à la carte et aux ateliers, compteurs, registre par compte",
                ServiceSucces.Demarrer) { Apres = new[] { "Database", "Achievements" } };
        }
    }

    /// <summary>Les réglages des succès.</summary>
    internal sealed class ReglagesSucces : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(ServiceSucces.CleTypeDeServeur, ServiceSucces.Module,
                "Succès : type de ce serveur pour le critère SC du jeu (0 classique, 1 héroïque, 4 épique, 5 Temporis). " +
                "Les catégories Temporis (niveaux Omega, archimonstres…) ne se gagnent qu'en 5.",
                ServiceSucces.ServeurClassique, ServiceSucces.ServeurClassique, ServiceSucces.DernierTypeDeServeur);
        }
    }
}
