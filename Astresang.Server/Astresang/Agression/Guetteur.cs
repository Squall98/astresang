using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Content;

namespace Astresang.Server.Ajouts.Agression
{
    /// <summary>
    /// Le guet des monstres agressifs (étape D1b-34) : chaque fois qu'un personnage s'arrête quelque part (fin
    /// d'une marche, arrivée sur une carte), on regarde si un groupe de la carte le voit ; si oui, un réveil
    /// part, du temps de la marche plus le délai du monstre. Au réveil, s'il n'a pas bougé (aucune marche,
    /// aucune carte depuis), s'il n'est ni en combat ni occupé (échange, banque, HDV, PNJ) et que le groupe
    /// le voit toujours, le groupe lance le combat, comme si le joueur l'avait attaqué : les membres de son
    /// groupe sur la carte entrent avec lui (étape D1b-07).
    /// </summary>
    /// <remarks>
    /// Passer à travers le champ de vision sans s'y arrêter ne déclenche rien, comme l'officiel (le délai).
    /// Le serveur ne voit que la fin d'une marche : un personnage qui s'arrête juste à côté puis repart avant
    /// la fin du délai n'est pas attaqué.
    /// <para>Étape D1b-55 : l'alerte s'affiche au-dessus du groupe pendant le délai, et une veille regarde de
    /// nouveau le personnage arrêté (sortie de dialogue, groupe qui sort de combat). Les groupes ne se déplacent
    /// pas sur ce serveur (docs/world.md § 5.6) : seul un groupe qui apparaît peut encore faire entrer un
    /// personnage immobile dans un champ de vision, et il relance son guet (étape D1b-110,
    /// <see cref="SurGroupePose"/>).</para>
    /// </remarks>
    public static class Guetteur
    {
        /// <summary>Un numéro par personnage, qui avance à chaque arrêt : un réveil plus ancien ne fait rien.</summary>
        private static readonly ConcurrentDictionary<long, long> Arrets = new();

        /// <summary>Combien de combats les monstres ont lancés d'eux-mêmes depuis le démarrage.</summary>
        public static int Attaques => _attaques;
        private static int _attaques;

        private static int _abonne;

        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            Accroches.CarteAffichee += SurCarteAfficheeAsync;
            MobSpawnManager.GroupePose += SurGroupePose;   // étape D1b-110
            Console.WriteLine($"[Agression] Guet branché ({(Agression.Actif ? "allumé" : "coupé")}).");
        }

        /// <summary>
        /// L'alerte affichée pour chaque personnage : à quel arrêt elle appartient et quel groupe la porte
        /// (étape D1b-55). Un nouvel arrêt la retire tout de suite, avant que l'ancienne veille ne s'en aperçoive.
        /// </summary>
        private static readonly ConcurrentDictionary<long, (long Numero, long Groupe)> Alertes = new();

        /// <summary>Combien de veilles tournent en ce moment.</summary>
        public static int Veilles => _veilles;
        private static int _veilles;

        /// <summary>L'heure, en millisecondes Unix (celle que le client compare pour l'alerte).</summary>
        internal static Func<long> Horloge { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>Le personnage de la session courante vient de lancer une marche acceptée (<c>jrw</c>).</summary>
        public static async Task ApresMarcheAsync(IReadOnlyList<long> chemin)
        {
            try
            {
                var s = SessionContext.Current;
                await ProgrammerAsync(s, Agression.DureeMarcheMs(chemin), memeCarte: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Agression] Guet après une marche : {ex.Message}");
            }
        }

        public static Task SurCarteAfficheeAsync(GameSession session, long carte)
            => ProgrammerAsync(session, 0, memeCarte: false);

        /// <summary>
        /// L'arrêt dont la veille tourne encore, par personnage (étape D1b-110) : une veille finie (plus aucun
        /// groupe capable sur la carte, après un <c>.vider</c> par exemple) n'y est plus.
        /// </summary>
        private static readonly ConcurrentDictionary<long, long> EnVeille = new();

        /// <summary>
        /// Un groupe vient d'être posé sur cette carte (repousse, <c>.monstre</c>, <c>.repeupler</c>, quête,
        /// rêve) : chaque personnage qui s'y tient immobile, sans veille en cours, est regardé de nouveau comme
        /// s'il venait de s'arrêter (étape D1b-110 ; l'officiel : un groupe agressif qui apparaît près d'un
        /// joueur l'attaque). Celui dont la veille tourne encore n'est pas touché : elle verra le groupe à son
        /// prochain réveil, sans remettre à zéro le délai d'une alerte déjà affichée.
        /// </summary>
        /// <remarks>Appelé sous le verrou des groupes : rien ne s'y attend, le travail part à côté.</remarks>
        internal static void SurGroupePose(long carte)
        {
            if (carte <= 0 || !Agression.Actif) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    // L'annonce part sous le verrou, avant le jsn que l'appelant envoie (INV-353, étape D1b-132) :
                    // sans cette attente, l'alerte arrivait parfois au-dessus d'un groupe que le jeu n'a pas encore.
                    await Task.Delay(Agression.ApresPoseMs);
                    foreach (var s in SessionRegistry.InWorld())
                    {
                        if (ARelancer(s, carte)) await ProgrammerAsync(s, 0, memeCarte: true);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Agression] Guet après un groupe posé sur la carte {carte} : {ex.Message}");
                }
            });
        }

        /// <summary>Ce personnage est-il sur cette carte, hors combat, sans veille en cours ?</summary>
        internal static bool ARelancer(GameSession s, long carte)
            => s.Stream != null && s.IsInWorld && s.HasCharacter && s.State.MapId == carte && !s.State.IsInFight
               && !VeilleEnCours(s.CharacterId);

        /// <summary>La veille de son dernier arrêt tourne-t-elle encore ?</summary>
        internal static bool VeilleEnCours(long perso)
            => Arrets.TryGetValue(perso, out long n) && EnVeille.TryGetValue(perso, out long v) && v == n;

        private static async Task ProgrammerAsync(GameSession? s, int marcheMs, bool memeCarte)
        {
            if (s == null || s.Stream == null || !s.HasCharacter) return;
            long perso = s.CharacterId;
            long numero = Arrets.AddOrUpdate(perso, 1, (_, n) => n + 1);

            // Il bouge : l'alerte d'avant s'en va (sur une autre carte, le groupe a disparu avec elle).
            if (Alertes.TryRemove(perso, out var ancienne) && memeCarte)
                await EnvoyerAsync(s, Agression.OpFinAlerte, Agression.FinAlerte(ancienne.Groupe));

            if (!Agression.Actif || s.State.IsInFight) return;

            long carte = s.State.MapId;
            int cellule = s.State.CellId;
            bool utile;
            using (SessionContext.Push(s)) utile = PeutMenacerIci(s);
            if (!utile) return;

            EnVeille[perso] = numero;
            _ = Task.Run(async () =>
            {
                Interlocked.Increment(ref _veilles);
                try
                {
                    await VeillerAsync(s, numero, carte, cellule, marcheMs);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Agression] Le réveil du guet a planté : {ex.Message}");
                }
                finally
                {
                    EnVeille.TryRemove(new KeyValuePair<long, long>(perso, numero));
                    Interlocked.Decrement(ref _veilles);
                }
            });
        }

        /// <summary>
        /// La veille d'un arrêt (étape D1b-55) : tant que le personnage reste là, on regarde de nouveau tous
        /// les <c>agression.veille_ms</c> ; un groupe qui le voit met son alerte, puis attaque au bout de son
        /// délai s'il le voit toujours et que le personnage n'est pas occupé. Couvre ce que le seul guet à
        /// l'arrêt ratait : sortir d'un dialogue, d'un échange ou de la banque sans bouger, un groupe qui sort
        /// de combat, un personnage qui perd son immunité sur place.
        /// </summary>
        private static async Task VeillerAsync(GameSession s, long numero, long carte, int cellule, int marcheMs)
        {
            long perso = s.CharacterId;
            long? alerte = null;
            long attaqueA = 0;
            try
            {
                if (marcheMs > 0) await Task.Delay(marcheMs);
                while (Encore(s, numero, carte, cellule))
                {
                    Agression.Menace? menace;
                    bool occupe, peut;
                    using (SessionContext.Push(s))
                    {
                        menace = Evaluer(s);
                        occupe = Occupe(s);
                        peut = PeutMenacerIci(s);
                    }
                    long maintenant = Horloge();
                    var pas = Agression.Decider(menace, occupe, alerte, attaqueA, maintenant, peut, Agression.VeilleMs);

                    if (pas.RetirerAlerte && alerte != null)
                    {
                        await RetirerAsync(s, perso, numero, alerte.Value);
                        alerte = null;
                    }

                    switch (pas.Geste)
                    {
                        case Agression.Geste.Arreter:
                            return;

                        case Agression.Geste.Alerter:
                            alerte = menace!.Groupe.MobId;
                            attaqueA = maintenant + menace.DelaiMs;
                            Program.LogDebug($"[Agression] {s.State.CharacterName} (niveau {s.State.CharacterLevel}) est vu par le groupe " +
                                             $"{alerte} à {menace.Distance} case(s), carte {carte} : attaque dans {menace.DelaiMs} ms s'il reste.");
                            Alertes[perso] = (numero, alerte.Value);
                            if (Agression.AlerteActive)
                            {
                                await EnvoyerAsync(s, Agression.OpAlerte, Agression.Alerte(alerte.Value, perso, maintenant, attaqueA));
                                Console.WriteLine($"[Agression] Alerte du groupe {alerte} au-dessus de {s.State.CharacterName}, attaque dans {menace.DelaiMs} ms.");
                            }
                            break;

                        case Agression.Geste.Attaquer:
                            if (await DeclencherAsync(s, numero, carte, cellule))
                            {
                                Alertes.TryRemove(new KeyValuePair<long, (long, long)>(perso, (numero, alerte!.Value)));
                                alerte = null;
                                return;
                            }
                            // Rien n'est parti (il a bougé, s'est occupé, un autre combat a pris le groupe) : on regarde de nouveau.
                            if (Agression.VeilleMs <= 0) return;
                            await Task.Delay(Agression.VeilleMs);
                            continue;
                    }
                    if (pas.AttenteMs > 0) await Task.Delay(pas.AttenteMs);
                }
            }
            finally
            {
                if (alerte != null) await RetirerAsync(s, perso, numero, alerte.Value);
            }
        }

        /// <summary>Retire l'alerte de cet arrêt, si c'est toujours la sienne (un nouvel arrêt l'a peut-être déjà fait).</summary>
        private static async Task RetirerAsync(GameSession s, long perso, long numero, long groupe)
        {
            if (!Alertes.TryRemove(new KeyValuePair<long, (long, long)>(perso, (numero, groupe)))) return;
            if (s.State.IsInFight || !s.IsInWorld) return;
            await EnvoyerAsync(s, Agression.OpFinAlerte, Agression.FinAlerte(groupe));
        }

        private static async Task EnvoyerAsync(GameSession s, string op, byte[] message)
        {
            if (!Agression.AlerteActive || s.Stream == null) return;
            try
            {
                await s.SendAsync(ConnectionProtocol.Push(op, message));
            }
            catch (Exception ex)
            {
                Program.LogDebug($"[Agression] Alerte non envoyée ({op}) : {ex.Message}");
            }
        }

        /// <summary>Un groupe de cette carte pourrait-il un jour l'attaquer ? (Sinon, pas de veille.)</summary>
        private static bool PeutMenacerIci(GameSession s)
        {
            long carte = s.State.MapId;
            if (carte <= 0 || Kanojedo.IsDojo(carte)) return false;
            if (!Agression.Donjons && DungeonManager.IsRoom(carte)) return false;
            return Agression.PeutMenacer(MobSpawnManager.GetMobsForMap(carte), s.State.CharacterLevel, Agression.FicheDe);
        }

        private static async Task<bool> DeclencherAsync(GameSession s, long numero, long carte, int cellule)
        {
            if (!Encore(s, numero, carte, cellule)) return false;
            if (!await s.UnoCadaVez.WaitAsync(TimeSpan.FromSeconds(10))) return false;
            try
            {
                using var _ = SessionContext.Push(s);
                if (!Encore(s, numero, carte, cellule)) return false;
                if (Occupe(s)) return false;
                var menace = Evaluer(s);
                if (menace == null || s.Stream == null) return false;

                Interlocked.Increment(ref _attaques);
                Console.WriteLine($"[Agression] Le groupe {menace.Groupe.MobId} attaque {s.State.CharacterName} " +
                                  $"(niveau {s.State.CharacterLevel}) sur la carte {carte}, case {cellule}.");
                await FightHandler.InitiateFightFromMobCollision(s.Stream, menace.Groupe, carte, menace.Groupe.MobId);
                return true;
            }
            finally
            {
                s.UnoCadaVez.Release();
            }
        }

        /// <summary>Le personnage est-il toujours là, arrêté au même endroit, hors combat ?</summary>
        private static bool Encore(GameSession s, long numero, long carte, int cellule)
            => Agression.Actif && s.Stream != null && s.IsInWorld && s.HasCharacter
               && Arrets.TryGetValue(s.CharacterId, out long n) && n == numero
               && s.State.MapId == carte && s.State.CellId == cellule && !s.State.IsInFight;

        /// <summary>
        /// Une fenêtre ouverte protège (l'officiel : le dialogue) : PNJ, boutique, échange, banque, HDV, coffres,
        /// atelier, zaap… Étape D1b-212 : le seul « occupé » du serveur, <see cref="Commun.Occupation"/>.
        /// </summary>
        internal static bool Occupe(GameSession s) => Commun.Occupation.Occupe(s);

        /// <summary>Le groupe qui attaque la session courante, là où elle est (session poussée).</summary>
        internal static Agression.Menace? Evaluer(GameSession s)
        {
            long carte = s.State.MapId;
            if (carte <= 0 || Kanojedo.IsDojo(carte)) return null;
            if (!Agression.Donjons && DungeonManager.IsRoom(carte)) return null;
            var groupes = MobSpawnManager.GetMobsForMap(carte);
            if (groupes.Count == 0) return null;

            var faits = new FaitsDuPersonnage(carte);
            var raid = GuildRaidManager.ResolverFor(s.CharacterId);
            Criterion.Resolver repondre = c =>
            {
                var a = ConditionsDuButin.Repondre(c, faits);
                return a == Answer.Unknown ? raid(c) : a;
            };
            var enCombat = SessionRegistry.InWorld()
                .Where(x => x.State.IsInFight).Select(x => x.State.CurrentFightMobId).ToHashSet();

            return Agression.Choisir(groupes, s.State.CellId, s.State.CharacterLevel, Agression.FicheDe,
                critere => Agression.Immunise(critere, repondre), g => enCombat.Contains(g.MobId), Agression.DelaiForce);
        }

        /// <summary>Pour les tests : oublier les arrêts du personnage d'essai déconnecté.</summary>
        internal static void Oublier(long perso)
        {
            Arrets.TryRemove(perso, out _);
            Alertes.TryRemove(perso, out _);
            EnVeille.TryRemove(perso, out _);
        }

        /// <summary>Ce que les critères d'immunité demandent, lu depuis la session courante.</summary>
        private sealed class FaitsDuPersonnage : IFaitsDuButin
        {
            private readonly Astresang.World.Quests.QuestLog? _quetes = Quests.Log;
            private Dictionary<int, int>? _sac;

            public FaitsDuPersonnage(long carte) { Carte = carte; }

            public int Niveau => GameState.CharacterLevel;
            public long Carte { get; }
            public int SousZone => DatabaseManager.SubAreaOfMap(Carte);
            public bool MonstreBoss => false;

            public int Quantite(int objet)
            {
                _sac ??= GameState.GetInventoryCopy()
                    .GroupBy(i => i.ItemId)
                    .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
                return _sac.TryGetValue(objet, out int n) ? n : 0;
            }

            public bool QueteFinie(int quete) => _quetes?.Finished(quete) ?? false;
            public bool QueteEnCours(int quete) => _quetes?.Active(quete) ?? false;
            public bool ObjectifFait(int objectif) => _quetes?.ObjectiveDone(objectif) ?? false;
            public bool ObjectifOuvert(int objectif) => _quetes?.ObjectiveOpen(objectif) ?? false;
            public bool SuccesObtenu(int succes) => Achievements.Log?.Has(succes) ?? false;
            public int NiveauMetier(int metier) => SessionContext.State.JobLevel(metier);
            public bool ArmeDeChasse => false;
        }
    }

    /// <summary>Branche le guet au démarrage, une fois les données du monde chargées.</summary>
    internal sealed class ModuleAgression : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Agression",
                "les monstres agressifs : un groupe attaque le personnage qui reste dans son champ de vision",
                Guetteur.Abonner) { Apres = new[] { "Database" } };
        }
    }
}
