using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Le suivi des objectifs des missions de guilde (étape D1b-281, élargi par D1b-282) : un fait de jeu (combat gagné, objet
    /// obtenu, quête finie, songe, gardien d'anomalie) fait avancer les objectifs de la réserve de la semaine de la guilde, et
    /// les missions d'événement ouvertes ; une mission dont tous les objectifs sont faits est « faite », donne ses points
    /// d'activité à la jauge et ses guildatons à ceux qui l'ont faite ; chaque jalon que la jauge passe donne son XP de guilde
    /// (colonne <c>xp</c> du client) et ses reconnaissances, une fois par semaine.
    /// </summary>
    /// <remarks>
    /// Sources : <see cref="FightEvents.AlRepartir"/> (combats, songes : la salle du rêve en cours), <see cref="Accroches.ObjetAjoute"/>
    /// (objets), <c>QuestLog.QuestCompleted</c> (quêtes), <see cref="AccrochesMissionsGuilde"/> (anomalies, événements).
    /// Un combat compte une fois par guilde, même si plusieurs membres y étaient ; chacun d'eux est noté participant.
    /// </remarks>
    public static class ObjectifsMissionsGuilde
    {
        private static int _abonne;

        /// <summary>Ce qu'un combat a déjà compté pour chaque guilde : les missions avancées (pour noter les autres membres).</summary>
        private sealed class Compte_ { public HashSet<int> Missions { get; } = new(); }

        private static readonly ConditionalWeakTable<FightInstance, Dictionary<long, Compte_>> _comptees = new();

        /// <summary>Après un changement de la réserve (objectif, mission faite) : la fenêtre des membres qui la regardent.</summary>
        internal static event Action<long>? ReserveChangee;

        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            FightEvents.AlRepartir += SurPartage;
            Accroches.ObjetAjoute += SurObjet;
            Astresang.World.Quests.QuestLog.QuestCompleted += SurQuete;
        }

        /// <summary>Ce que demande un objectif : sa quantité (au moins 1).</summary>
        public static int Cible(DonneesMissionsGuilde.Objectif o) => FaitsMissionsGuilde.Cible(o);

        /// <summary>Vrai si ce monstre battu sur cette carte compte pour cet objectif (sans critère : D1b-281).</summary>
        public static bool Compte(DonneesMissionsGuilde.Objectif o, int monstre, long carte, bool carteDeDonjon)
        {
            if (o.Monstre > 0)
                return monstre == o.Monstre && (!o.EnDonjon || carteDeDonjon || (o.Carte != 0 && carte == o.Carte));
            if (o.MonstresFamille.Count > 0)
                return o.MonstresFamille.Contains(monstre) && (!o.EnDonjon || carteDeDonjon);
            return false;
        }

        /// <summary>Un objectif que le serveur sait suivre.</summary>
        public static bool Suivi(DonneesMissionsGuilde.Objectif o) => FaitsMissionsGuilde.Suivi(o);

        // ─── Les sources ─────────────────────────────────────────────────────────

        private static void SurPartage(Reparto reparto)
        {
            try
            {
                var fight = reparto.Combate;
                if (!reparto.Gano || fight == null || !fight.Reglas.EnfrenteHayMonstruos || fight.EstUnRejeu) return;
                var regles = ServiceMissionsGuilde.Regles();
                if (!regles.Actif || !regles.SuiviObjectifs) return;
                var membre = GuildStore.MemberOf(reparto.Personaje);
                if (membre == null) return;
                Compte_? deja = null;
                lock (_comptees)
                {
                    var parGuilde = _comptees.GetOrCreateValue(fight);
                    if (parGuilde.TryGetValue(membre.GuildId, out var c)) deja = c;
                    else parGuilde[membre.GuildId] = new Compte_();
                }
                if (deja != null)
                {
                    // Un autre membre de la même guilde dans le même combat : participant des missions déjà avancées.
                    Participer(membre.GuildId, reparto.Personaje, deja.Missions);
                    return;
                }
                var battus = fight.Enemigos(reparto.Personaje)
                    .Where(m => m.IsMonster && !m.IsAlive && !m.EsInvocado && !m.EsIlusion && m.MonsterId > 0)
                    .Select(m => new MonstreBattu(m.MonsterId, m.Level, Dreams.IsBoss(m.MonsterId))).ToList();
                if (battus.Count == 0) return;
                long carte = fight.RoleplayMapId != 0 ? fight.RoleplayMapId : fight.MapId;
                bool donjon = carte != 0 && DungeonManager.OfRoom(carte) != null;
                var (sousAnomalie, niveau) = AccrochesMissionsGuilde.AnomalieDe(reparto.Personaje, carte);
                var fait = new FaitMission
                {
                    Monstres = battus, Carte = carte, SousZone = AccrochesMissionsGuilde.SousZoneDe(carte), Donjon = donjon,
                    SousAnomalie = sousAnomalie, NiveauAnomalie = niveau, Etats = AccrochesMissionsGuilde.EtatsDe(reparto.Personaje),
                };
                var avancees = new List<Avancee>(Compter(membre.GuildId, reparto.Personaje, fait, $"combat #{fight.FightId}"));
                var songe = FaitDeSonge(reparto.Personaje, carte, fait);
                if (songe != null) avancees.AddRange(Compter(membre.GuildId, reparto.Personaje, songe, $"songe, combat #{fight.FightId}"));
                lock (_comptees)
                {
                    if (_comptees.TryGetValue(fight, out var pg) && pg.TryGetValue(membre.GuildId, out var c))
                        foreach (var a in avancees) c.Missions.Add(a.Mission);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Missions] Suivi des objectifs en panne (combat du personnage {reparto.Personaje}) : {e.Message}");
            }
        }

        /// <summary>
        /// Un combat gagné dans une salle de songe (D1b-282) : l'intensité, le palier terminé (la dernière rangée de combats de
        /// la tranche, ou une tranche plus loin), l'épreuve et la fin du rêve. Null hors d'un songe.
        /// </summary>
        internal static FaitMission? FaitDeSonge(long personnage, long carte, FaitMission combat)
        {
            if (carte == 0 || !Dreams.IsDreamMap(carte) || Dreams.De(personnage) is not { } songe) return null;
            var sala = songe.SalaActual;
            if (sala == null) return null;
            int palier;
            if (sala.EsFinal) palier = 99;
            else
            {
                int derniere = songe.Salas.Where(s => s.Franja == sala.Franja && s.Miembros.Count > 0 && !s.EsFinal)
                                          .Select(s => s.Fila).DefaultIfEmpty(sala.Fila).Max();
                palier = sala.Fila >= derniere ? sala.Franja : sala.Franja - 1;
            }
            return combat with
            {
                Genre = GenreFait.Songe, SongeIntensite = songe.Dificultad, SongePalier = palier, SongeEpreuve = songe.Trial,
                SongeFinal = sala.EsFinal,
            };
        }

        private static void SurObjet(ObjetAjoute o)
        {
            try
            {
                var regles = ServiceMissionsGuilde.Regles();
                if (!regles.Actif || !regles.SuiviObjectifs || o.Gid == regles.ObjetGuildaton) return;
                if (!ObjetVise(o.Gid)) return;
                var membre = GuildStore.MemberOf(o.Personnage);
                if (membre == null) return;
                long carte = SessionRegistry.FindByCharacter(o.Personnage)?.State.MapId ?? 0;
                var (sous, niveau) = AccrochesMissionsGuilde.AnomalieDe(o.Personnage, carte);
                Compter(membre.GuildId, o.Personnage, new FaitMission
                {
                    Genre = GenreFait.Objet, Objet = o.Gid, Quantite = o.Quantite, Carte = carte,
                    SousZone = AccrochesMissionsGuilde.SousZoneDe(carte), SousAnomalie = sous, NiveauAnomalie = niveau,
                    Etats = AccrochesMissionsGuilde.EtatsDe(o.Personnage),
                }, $"objet {o.Gid} x{o.Quantite}");
            }
            catch (Exception e) { Console.WriteLine($"[Missions] Suivi des objets en panne (personnage {o.Personnage}) : {e.Message}"); }
        }

        /// <summary>Un objet qu'au moins un objectif demande (pour ne pas ouvrir la base à chaque butin).</summary>
        private static bool ObjetVise(int gid) => ServiceMissionsGuilde.Donnees().Objectifs.Values.Any(x => x.Objet == gid);

        private static void SurQuete(int quete)
        {
            try
            {
                var regles = ServiceMissionsGuilde.Regles();
                if (!regles.Actif || !regles.SuiviObjectifs) return;
                if (!ServiceMissionsGuilde.Donnees().Objectifs.Values.Any(x => x.QuetesAFinir.Contains(quete))) return;
                long perso = SessionContext.State.CharacterId;
                var membre = perso == 0 ? null : GuildStore.MemberOf(perso);
                if (membre == null) return;
                Compter(membre.GuildId, perso, new FaitMission { Genre = GenreFait.Quete, Quete = quete }, $"quête {quete}");
            }
            catch (Exception e) { Console.WriteLine($"[Missions] Suivi des quêtes en panne (quête {quete}) : {e.Message}"); }
        }

        // ─── Le compte ───────────────────────────────────────────────────────────

        /// <summary>Une avancée d'objectif : de combien, et où en est l'objectif.</summary>
        public sealed record Avancee(int Mission, string Nom, int Objectif, int Plus, int Compte, int Cible, bool MissionFaite);

        /// <summary>Les monstres battus d'un combat (D1b-281) : un fait « combat » sans sous-zone ni anomalie.</summary>
        public static IReadOnlyList<Avancee> Compter(long guilde, long personnage, IReadOnlyList<int> battus, long carte, bool donjon,
                                                     string origine = "")
            => Compter(guilde, personnage, FaitMission.Combat(battus, carte, donjon), origine);

        /// <summary>
        /// Compte ce fait pour la réserve de la semaine de la guilde et ses missions d'événement ; rend ce qui a avancé. Une
        /// mission finie donne ses points d'activité (et les jalons qu'ils passent) et ses guildatons.
        /// </summary>
        public static IReadOnlyList<Avancee> Compter(long guilde, long personnage, FaitMission fait, string origine = "")
        {
            var d = ServiceMissionsGuilde.Donnees();
            var etat = ServiceMissionsGuilde.SemaineDe(guilde);
            var avancees = new List<Avancee>();
            var finies = new List<DonneesMissionsGuilde.Mission>();
            var aSuivre = etat.Reserve.Where(p => !p.Faite).Select(p => (p.Mission, Speciale: false))
                .Concat(etat.Speciales.Where(s => !s.Faite).Select(s => (s.Mission, Speciale: true))).ToList();
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var t = c.BeginTransaction();
                var progres = MagasinMissionsGuilde.Progres(c, guilde, etat.Semaine, t);
                foreach (var (mission, speciale) in aSuivre)
                {
                    var objectifs = mission.Objectifs.Where(d.Objectifs.ContainsKey).Select(o => d.Objectifs[o]).ToList();
                    if (objectifs.Count == 0) continue;
                    bool bouge = false;
                    foreach (var o in objectifs)
                    {
                        int cible = Cible(o);
                        int avant = progres.TryGetValue(o.Id, out int n) ? n : 0;
                        if (avant >= cible || !Suivi(o)) continue;
                        int plus = FaitsMissionsGuilde.Avance(o, fait);
                        if (plus <= 0) continue;
                        int apres = Math.Min(cible, avant + plus);
                        progres[o.Id] = apres;
                        MagasinMissionsGuilde.EcrireProgres(c, guilde, etat.Semaine, o.Id, apres, t);
                        avancees.Add(new Avancee(mission.Id, mission.Nom, o.Id, apres - avant, apres, cible, false));
                        bouge = true;
                    }
                    if (!bouge) continue;
                    MagasinMissionsGuilde.AjouterParticipant(c, guilde, etat.Semaine, mission.Id, personnage, t);
                    if (objectifs.All(o => (progres.TryGetValue(o.Id, out int k) ? k : 0) >= Cible(o)))
                    {
                        if (speciale) MagasinMissionsGuilde.MarquerSpecialeFaite(c, guilde, etat.Semaine, mission.Id, t);
                        else MagasinMissionsGuilde.MarquerFaite(c, guilde, etat.Semaine, mission.Id, t);
                        finies.Add(mission);
                        for (int i = 0; i < avancees.Count; i++)
                            if (avancees[i].Mission == mission.Id) avancees[i] = avancees[i] with { MissionFaite = true };
                    }
                }
                t.Commit();
            }
            foreach (var a in avancees)
                Console.WriteLine($"[Missions] Guilde {guilde} : objectif +{a.Plus} ({a.Compte}/{a.Cible}) de la mission {a.Mission} « {a.Nom} » " +
                                  $"(objectif {a.Objectif}, personnage {personnage}{(origine.Length > 0 ? ", " + origine : "")}).");
            foreach (var m in finies)
            {
                Console.WriteLine($"[Missions] Guilde {guilde} : mission {m.Id} « {m.Nom} » faite : +{m.Points} points d'activité.");
                RecompensesMissionsGuilde.DonnerJetons(guilde, etat.Semaine, m);
                GagnerPoints(guilde, m.Points, personnage);
            }
            if (avancees.Count > 0) ReserveChangee?.Invoke(guilde);
            if (finies.Count > 0) Succes.ServiceSucces.Signaler(Astresang.World.Achievements.AchievementCounters.GuildMissions);   // D1b-297 : succès NC, tous les participants
            return avancees;
        }

        /// <summary>Note ce personnage participant de ces missions (même combat, même guilde) ; ses guildatons si elles sont faites.</summary>
        private static void Participer(long guilde, long personnage, IReadOnlyCollection<int> missions)
        {
            if (missions.Count == 0) return;
            var d = ServiceMissionsGuilde.Donnees();
            var etat = ServiceMissionsGuilde.SemaineDe(guilde);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                foreach (int m in missions) MagasinMissionsGuilde.AjouterParticipant(c, guilde, etat.Semaine, m, personnage);
            }
            var faites = etat.Reserve.Where(p => p.Faite).Select(p => p.Mission.Id)
                             .Concat(etat.Speciales.Where(s => s.Faite).Select(s => s.Mission.Id)).ToHashSet();
            foreach (int m in missions.Where(faites.Contains))
                if (d.Missions.TryGetValue(m, out var mission)) RecompensesMissionsGuilde.DonnerJetons(guilde, etat.Semaine, mission);
        }

        /// <summary>Un jalon atteint et ce qu'il a donné.</summary>
        public sealed record JalonAtteint(DonneesMissionsGuilde.Jalon Jalon, long Xp, long XpGuilde, int NiveauGuilde);

        /// <summary>
        /// Ajoute des points d'activité à la jauge (plafonnée) puis paie chaque jalon passé, une fois par semaine : XP de guilde
        /// (<see cref="MagasinXpGuilde"/>, qui recalcule le niveau) et reconnaissances (notées avec le jalon, versées au coffre
        /// à la remise du mardi : <see cref="RecompensesMissionsGuilde"/>).
        /// </summary>
        public static IReadOnlyList<JalonAtteint> GagnerPoints(long guilde, long points, long personnage)
        {
            var d = ServiceMissionsGuilde.Donnees();
            var regles = ServiceMissionsGuilde.Regles();
            long apres = ServiceMissionsGuilde.AjouterPoints(guilde, points);
            var etat = ServiceMissionsGuilde.SemaineDe(guilde);
            Console.WriteLine($"[Missions] Guilde {guilde} : jauge {apres}/{etat.JaugePleine} (palier {etat.Palier}, +{points}).");
            var atteints = new List<JalonAtteint>();
            foreach (var j in d.JalonsDu(etat.Palier).Where(j => j.Points <= apres))
            {
                long xp = (long)j.Xp * Math.Max(0, regles.MultiplicateurXp);
                bool nouveau;
                lock (MagasinMissionsGuilde.Verrou)
                {
                    using var c = MagasinMissionsGuilde.Ouvrir();
                    using var t = c.BeginTransaction();
                    nouveau = MagasinMissionsGuilde.NoterJalon(c, guilde, etat.Semaine, j, xp, personnage, ServiceMissionsGuilde.Maintenant, t);
                    t.Commit();
                }
                if (!nouveau) continue;
                var don = xp > 0 ? MagasinXpGuilde.Ajouter(guilde, personnage, xp, ReglagesXpGuilde.Actuelles()) : default;
                atteints.Add(new JalonAtteint(j, xp, don.XpGuilde, don.NiveauApres));
                Console.WriteLine($"[Missions] Guilde {guilde} : jalon {j.Niveau} atteint (palier {j.Palier}, {j.Points} points) : " +
                                  $"+{xp} XP de guilde (XP {don.XpGuilde}, niveau {don.NiveauApres}), +{j.Reconnaissance} reconnaissances.");
                if (don.NiveauApres > don.NiveauAvant) _ = ServiceXpGuilde.AnnoncerNiveauAsync(guilde);
            }
            ReserveChangee?.Invoke(guilde);
            return atteints;
        }

        /// <summary>Le compte de chaque objectif de la semaine en cours de la guilde.</summary>
        public static Dictionary<int, int> ProgresDe(long guilde, string semaine)
        {
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                return MagasinMissionsGuilde.Progres(c, guilde, semaine);
            }
        }

        /// <summary>Les reconnaissances gagnées par la guilde par ses jalons.</summary>
        public static long ReconnaissancesDe(long guilde)
        {
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                return MagasinMissionsGuilde.Reconnaissances(c, guilde);
            }
        }
    }
}
