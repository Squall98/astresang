using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Horaires;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>
    /// Attaquer et défendre un percepteur (étape D1b-19).
    /// <list type="number">
    /// <item><b>Attaquer</b> : « Attaquer » dans le menu du percepteur (le jeu envoie <c>hkc</c>, vide :
    /// un seul percepteur par carte) ou <c>.percepteur attaquer</c>. Contrôles : <see cref="RegleAttaque"/>
    /// (pas sa guilde, niveau, horaires, protection, déjà attaqué…). Les membres du groupe de l'attaquant
    /// qui sont sur la carte attaquent avec lui (4 au plus, S10.9).</item>
    /// <item><b>Défendre</b> : la guilde est prévenue (chat) et a <c>percepteurs.defense_attente_s</c>
    /// secondes pour taper <c>.percepteur defendre</c> (4 défenseurs au plus), d'où qu'ils soient. Le
    /// panneau de défense du jeu est dans l'onglet de l'alliance, coupée sur Astresang (IV.21).</item>
    /// <item><b>Le combat</b> : les attaquants contre le percepteur (le monstre 3859 du client, à la
    /// puissance du niveau de sa sous-zone, joué par l'IA) et ses défenseurs ; 45 s de placement.</item>
    /// <item><b>La fin</b> : attaquants vainqueurs, ce que porte le percepteur (objets et kamas) est
    /// partagé au hasard entre eux et arrive dans leur sac ; le percepteur disparaît. Vaincus, le
    /// percepteur reste avec tout, et ces attaquants ne peuvent plus l'attaquer pendant
    /// <c>percepteurs.protection_min</c> minutes (1 h à l'officiel).</item>
    /// </list>
    /// </summary>
    public static class AttaquesPercepteurs
    {
        /// <summary>Le monstre « Percepteur » (Recaudador) des données du client.</summary>
        public const int MonstrePercepteur = 3859;

        /// <summary>L'état du percepteur dans son bloc d'acteur (officiel : 0 récolte, 1 attend de l'aide, 2 en combat).</summary>
        public const int EtatAttente = 1, EtatCombat = 2;

        internal sealed class Attaque
        {
            public long Percepteur { get; init; }
            public long Chef { get; init; }
            public List<long> Attaquants { get; } = new();
            public List<long> Defenseurs { get; } = new();
            public DateTime Debut { get; init; }
            public DateTime FinAttente { get; init; }
            public long Combat { get; set; }
            public int Etat => Combat != 0 ? EtatCombat : EtatAttente;
        }

        private static readonly ConcurrentDictionary<long, Attaque> _attaques = new();
        private static readonly ConcurrentDictionary<long, long> _parCombat = new();
        private static readonly ConcurrentDictionary<(long Perso, long Percepteur), DateTime> _protections = new();
        private static readonly ConcurrentDictionary<(long Combat, long Perso), (Dictionary<int, int> Objets, long Kamas)> _parts = new();

        /// <summary>Les protections ont été relues dans la base depuis le démarrage (ou le dernier oubli).</summary>
        private static int _protectionsLues;

        /// <summary>Pour les tests : on oublie tout (les protections se relisent dans la base).</summary>
        internal static void Oublier()
        {
            _attaques.Clear(); _parCombat.Clear(); _protections.Clear(); _parts.Clear();
            System.Threading.Interlocked.Exchange(ref _protectionsLues, 0);
        }

        /// <summary>Tests et banc d'essai : un combat de percepteur monté à la main.</summary>
        internal static void Inscrire(long fightId, long percepteur, IEnumerable<long> attaquants, IEnumerable<long> defenseurs)
        {
            var a = new Attaque { Percepteur = percepteur, Chef = attaquants.FirstOrDefault(), Debut = DateTime.UtcNow, FinAttente = DateTime.UtcNow, Combat = fightId };
            a.Attaquants.AddRange(attaquants);
            a.Defenseurs.AddRange(defenseurs);
            _attaques[percepteur] = a;
            _parCombat[fightId] = percepteur;
        }

        /// <summary>L'état à montrer dans le bloc de l'acteur (0 au calme).</summary>
        public static int EtatDe(long percepteur) => _attaques.TryGetValue(percepteur, out var a) ? a.Etat : 0;

        public static bool EnAttaque(long percepteur) => _attaques.ContainsKey(percepteur);

        internal static Attaque? AttaqueDe(long percepteur) => _attaques.TryGetValue(percepteur, out var a) ? a : null;

        /// <summary>Le percepteur d'un combat, ou 0.</summary>
        public static long PercepteurDuCombat(long fightId) => _parCombat.TryGetValue(fightId, out long p) ? p : 0;

        /// <summary>Vaincu contre ce percepteur il y a moins de <paramref name="minutes"/> (le réglage du moment).</summary>
        internal static bool Protege(long perso, long percepteur, DateTime maintenant, int minutes = 60)
        {
            RelireProtections();
            return _protections.TryGetValue((perso, percepteur), out var defaite) && defaite.AddMinutes(minutes) > maintenant;
        }

        /// <summary>
        /// Note la défaite, en mémoire et dans la base (table <c>percepteurs_protections</c>) : un
        /// redémarrage du serveur ne l'oublie plus (D1b-74 ; avant, seulement en mémoire).
        /// </summary>
        internal static void Proteger(long perso, long percepteur, DateTime defaite)
        {
            RelireProtections();
            _protections[(perso, percepteur)] = defaite;
            try { MagasinPercepteurs.NoterProtection(perso, percepteur, defaite); }
            catch (Exception ex) { Console.WriteLine($"[Percepteurs] Protection de {perso} non écrite en base : {ex.Message}"); }
        }

        /// <summary>Une fois : les défaites notées en base (les vieilles de plus d'un jour sont oubliées).</summary>
        private static void RelireProtections()
        {
            if (System.Threading.Interlocked.Exchange(ref _protectionsLues, 1) != 0) return;
            try
            {
                foreach (var (perso, percepteur, defaite) in MagasinPercepteurs.Protections(DateTime.UtcNow.AddDays(-1)))
                    _protections.TryAdd((perso, percepteur), defaite);
            }
            catch { /* sans base : la mémoire seule */ }
        }

        // ─── Attaquer ───────────────────────────────────────────────────────────────────────

        /// <summary>« Attaquer » (hkc) ou <c>.percepteur attaquer</c> : rend le texte à dire au joueur (vide : rien).</summary>
        public static async Task<string> AttaquerAsync(GameSession s)
        {
            var r = ReglagesPercepteurs.Combat();
            string langue = s.State.Language;
            var p = MagasinPercepteurs.SurCarte(s.State.MapId);
            var maintenant = DateTime.UtcNow;
            var demande = Demande(s, p, maintenant, r);
            var motif = RegleAttaque.Verifier(demande, r);
            if (motif != MotifRefusAttaque.Aucun || p == null)
            {
                Console.WriteLine($"[Percepteurs] {s.State.CharacterName} n'attaque pas le percepteur {p?.Id} sur {s.State.MapId} : {motif}.");
                return RegleAttaque.Texte(motif, langue, r, demande.Prochaine);
            }

            // Ceux de son groupe qui sont sur la carte et libres, qui peuvent attaquer eux aussi.
            var attaquants = new List<GameSession> { s };
            var groupe = Parties.Of(s.CharacterId);
            if (groupe != null && Parties.IsInParty(s.CharacterId))
            {
                foreach (long membreId in Parties.MembersOf(groupe))
                {
                    if (attaquants.Count >= r.MaxAttaquants) break;
                    if (membreId == s.CharacterId) continue;
                    var autre = SessionRegistry.FindByCharacter(membreId);
                    if (autre?.Stream == null || !autre.IsInWorld || autre.State.MapId != p.Carte) continue;
                    if (RegleAttaque.Verifier(Demande(autre, p, maintenant, r), r) != MotifRefusAttaque.Aucun) continue;
                    attaquants.Add(autre);
                }
            }

            var attaque = new Attaque
            {
                Percepteur = p.Id,
                Chef = s.CharacterId,
                Debut = maintenant,
                FinAttente = maintenant.AddSeconds(r.AttenteDefenseS),
            };
            attaque.Attaquants.AddRange(attaquants.Select(a => a.CharacterId));
            if (!_attaques.TryAdd(p.Id, attaque)) return RegleAttaque.Texte(MotifRefusAttaque.DejaAttaque, langue, r, null);

            var guilde = GuildeDe(p);
            await MontrerEtatAsync(p, guilde);
            string ou = Lieu(p, langue);
            Console.WriteLine($"[Percepteurs] {string.Join(", ", attaquants.Select(a => a.State.CharacterName))} attaque(nt) le percepteur {p.Id} " +
                              $"(guilde {guilde?.Name}) sur {p.Carte} ; combat dans {r.AttenteDefenseS} s.");
            ActivityJournal.Current.Write("percepteur.attaque", s.AccountId, s.CharacterId,
                new { percepteur = p.Id, guilde = p.Guilde, carte = p.Carte, attaquants = attaque.Attaquants });

            // La guilde du percepteur : à elle de venir.
            foreach (var membre in MembresEnLigne(p.Guilde))
                await DireAsync(membre, TexteAlerte(membre.State.Language, ou, r.AttenteDefenseS));
            foreach (var a in attaquants.Skip(1))
                await DireAsync(a, TexteAttaque(a.State.Language, r.AttenteDefenseS));

            long id = p.Id;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (r.AttenteDefenseS > 0) await Task.Delay(TimeSpan.FromSeconds(r.AttenteDefenseS));
                    await LancerCombatAsync(id);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Percepteurs] Le combat du percepteur {id} n'a pas pu commencer : {ex}");
                    await AnnulerAsync(id, "erreur");
                }
            });
            return TexteAttaque(langue, r.AttenteDefenseS);
        }

        private static DemandeAttaque Demande(GameSession s, Percepteur? p, DateTime maintenant, ReglesCombatPercepteur r)
        {
            var guilde = GuildStore.GuildOf(s.CharacterId);
            var plan = r.Horaires;
            bool ouvert = p == null || Horaires.Horaires.EstOuvert(plan, maintenant, p.Id,
                DateTimeOffset.FromUnixTimeMilliseconds(p.PoseLe).UtcDateTime);
            return new DemandeAttaque
            {
                PercepteurSurLaCarte = p != null,
                GuildeAttaquant = guilde?.Id ?? 0,
                GuildePercepteur = p?.Guilde ?? 0,
                Niveau = s.State.CharacterLevel,
                EnCombat = s.State.IsInFight || s.State.FightId != 0 || FightHandler.FightOf(s.CharacterId) != null,
                DejaAttaque = p != null && _attaques.ContainsKey(p.Id),
                Protege = p != null && Protege(s.CharacterId, p.Id, maintenant, r.ProtectionMin),
                DansLesHoraires = ouvert,
                Prochaine = ouvert || p == null ? null : Horaires.Horaires.Prochaine(plan, maintenant, p.Id,
                    DateTimeOffset.FromUnixTimeMilliseconds(p.PoseLe).UtcDateTime),
            };
        }

        // ─── Défendre ───────────────────────────────────────────────────────────────────────

        /// <summary>
        /// <c>.percepteur defendre</c> : rejoindre la défense du percepteur attaqué de sa guilde, pendant
        /// l'attente (on entre au début du combat) ou pendant le placement du combat (on y entre tout
        /// de suite, comme à l'officiel : D1b-74).
        /// </summary>
        public static async Task<string> DefendreAsync(GameSession s, long percepteur = 0)
        {
            string langue = s.State.Language;
            var r = ReglagesPercepteurs.Combat();
            var guilde = GuildStore.GuildOf(s.CharacterId);
            // percepteur : celui du bouton « Défendre » de l'onglet (D1b-221) ; 0 = celui qui attend depuis le plus longtemps.
            var attaque = guilde == null ? null : _attaques.Values
                .Where(a => percepteur == 0 || a.Percepteur == percepteur)
                .Where(a => MagasinPercepteurs.ParId(a.Percepteur)?.Guilde == guilde.Id)
                .Where(a => a.Combat == 0 || FightHandler.CombatePorId(a.Combat)?.State == FightState.Placement)
                .OrderBy(a => a.FinAttente).FirstOrDefault();
            if (attaque == null)
            {
                bool tropTard = guilde != null && _attaques.Values.Any(a => a.Combat != 0 && MagasinPercepteurs.ParId(a.Percepteur)?.Guilde == guilde.Id);
                return TextesPercepteurs.Get(langue, tropTard ? "combat_commence" : "aucune_attente");
            }
            if (s.State.IsInFight || FightHandler.FightOf(s.CharacterId) != null) return TextesPercepteurs.Get(langue, "pas_en_combat");

            MotifDefense motif;
            lock (attaque)
            {
                motif = VerifierDefense(attaque, s.CharacterId, r.MaxDefenseurs);
                if (motif == MotifDefense.Aucun) attaque.Defenseurs.Add(s.CharacterId);
            }
            if (motif != MotifDefense.Aucun) return TexteDefense(motif, langue);

            if (attaque.Combat == 0)
            {
                int reste = Math.Max(0, (int)(attaque.FinAttente - DateTime.UtcNow).TotalSeconds);
                Console.WriteLine($"[Percepteurs] {s.State.CharacterName} défend le percepteur {attaque.Percepteur} ({attaque.Defenseurs.Count}/{r.MaxDefenseurs}).");
                return TextesPercepteurs.Get(langue, "defendra", reste);
            }

            // Le combat est en placement : il y entre tout de suite, du côté du percepteur.
            var combat = FightHandler.CombatePorId(attaque.Combat);
            bool entre = combat != null && await FightHandler.RejoindreLePlacementAsync(s, combat, azul: false);
            if (!entre)
            {
                lock (attaque) attaque.Defenseurs.Remove(s.CharacterId);
                return TextesPercepteurs.Get(langue, "combat_commence");
            }
            Console.WriteLine($"[Percepteurs] {s.State.CharacterName} entre dans le placement du combat #{attaque.Combat} pour défendre le percepteur {attaque.Percepteur}.");
            if (combat != null && PiloteDe(combat, combat.Rojo.FirstOrDefault(f => f.IsMonster && f.MonsterId == MonstrePercepteur)) == s.CharacterId)
                await DireAsync(s, TextesPercepteurs.Get(langue, "pilote"));
            return TextesPercepteurs.Get(langue, "defend_placement");
        }

        /// <summary>Pourquoi on ne peut pas défendre cette attaque (code pur, testé).</summary>
        internal static MotifDefense VerifierDefense(Attaque a, long perso, int maxDefenseurs)
        {
            if (a.Defenseurs.Contains(perso)) return MotifDefense.DejaDefenseur;
            if (a.Attaquants.Contains(perso)) return MotifDefense.Attaquant;
            if (a.Defenseurs.Count >= maxDefenseurs) return MotifDefense.Complete;
            return MotifDefense.Aucun;
        }

        internal static string TexteDefense(MotifDefense motif, string? langue) => motif switch
        {
            MotifDefense.DejaDefenseur => TextesPercepteurs.Get(langue, "deja_defenseur"),
            MotifDefense.Attaquant => TextesPercepteurs.Get(langue, "attaquant"),
            MotifDefense.Complete => TextesPercepteurs.Get(langue, "defense_complete"),
            _ => "",
        };

        // ─── Le pilote ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Qui pilote le percepteur de ce combat : le premier défenseur (dans l'ordre où ils sont
        /// venus) encore vivant, dans le combat et connecté ; 0 (l'IA le joue) sans défenseur, pour un
        /// autre combattant, ou si le réglage <c>percepteurs.combat_pilote</c> est coupé. Accroche
        /// <see cref="FightHandler.PiloteDeMonstre"/>.
        /// </summary>
        internal static long PiloteDe(FightInstance fight, Fighter? f)
        {
            if (fight == null || f == null || !f.IsMonster || f.EsInvocado || f.MonsterId != MonstrePercepteur) return 0;
            if (!_parCombat.TryGetValue(fight.FightId, out long id) || !_attaques.TryGetValue(id, out var a)) return 0;
            if (!ReglagesPercepteurs.Combat().Pilote) return 0;
            List<long> defenseurs;
            lock (a) defenseurs = a.Defenseurs.ToList();
            return ChoisirPilote(defenseurs, x => fight.EstaDentro(x) && fight.Buscar(x) is { IsAlive: true, IsMonster: false }
                                                  && SessionRegistry.FindByCharacter(x)?.Stream != null);
        }

        /// <summary>Le premier défenseur jouable, ou 0 (code pur, testé).</summary>
        internal static long ChoisirPilote(IEnumerable<long> defenseurs, Func<long, bool> jouable)
            => defenseurs.FirstOrDefault(jouable);

        // ─── Le combat ──────────────────────────────────────────────────────────────────────

        internal static async Task LancerCombatAsync(long id)
        {
            if (!_attaques.TryGetValue(id, out var attaque) || attaque.Combat != 0) return;
            var p = MagasinPercepteurs.ParId(id);
            if (p == null) { _attaques.TryRemove(id, out _); return; }
            var r = ReglagesPercepteurs.Combat();

            List<long> idsA, idsD;
            lock (attaque) { idsA = attaque.Attaquants.ToList(); idsD = attaque.Defenseurs.ToList(); }

            // Les attaquants doivent encore être là (sur la carte, libres) ; les défenseurs, en jeu et libres.
            var attaquants = idsA.Select(SessionRegistry.FindByCharacter)
                .Where(x => x?.Stream != null && x.IsInWorld && x.State.MapId == p.Carte && !Occupe(x)).Cast<GameSession>().ToList();
            var guilde = GuildeDe(p);
            var defenseurs = idsD.Select(SessionRegistry.FindByCharacter)
                .Where(x => x?.Stream != null && x.IsInWorld && !Occupe(x) && GuildStore.GuildOf(x.CharacterId)?.Id == p.Guilde)
                .Cast<GameSession>().Take(r.MaxDefenseurs).ToList();
            if (attaquants.Count == 0)
            {
                await AnnulerAsync(id, "plus d'attaquant sur la carte");
                return;
            }

            var chef = attaquants.FirstOrDefault(a => a.CharacterId == attaque.Chef) ?? attaquants[0];
            attaquants.Remove(chef);
            attaquants.Insert(0, chef);
            int niveau = NiveauDuPercepteur(p, r);

            // Avec le tour de l'attaquant : rien d'autre de lui ne passe pendant qu'on le met en combat.
            if (!await chef.UnoCadaVez.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                await AnnulerAsync(id, "attaquant occupé");
                return;
            }
            FightInstance? combat;
            try
            {
                combat = await FightHandler.InitiateTaxCollectorFightAsync(attaquants, defenseurs,
                    f => Combattant(f, niveau, r), p.Carte, p.IdSurCarte);
            }
            finally
            {
                chef.UnoCadaVez.Release();
            }
            if (combat == null)
            {
                await AnnulerAsync(id, "combat refusé par le moteur");
                return;
            }
            // Seuls ceux qui sont vraiment entrés comptent : les autres peuvent encore venir pendant le placement.
            lock (attaque)
            {
                attaque.Defenseurs.Clear();
                attaque.Defenseurs.AddRange(defenseurs.Select(d => d.CharacterId));
            }
            attaque.Combat = combat.FightId;
            _parCombat[combat.FightId] = id;
            await MontrerEtatAsync(p, guilde);
            Console.WriteLine($"[Percepteurs] Combat #{combat.FightId} : percepteur {id} (niveau {niveau}) contre " +
                              $"{attaquants.Count} attaquant(s), {defenseurs.Count} défenseur(s).");

            // Le pilote (premier défenseur) est prévenu ; les autres membres en ligne peuvent encore entrer.
            long pilote = PiloteDe(combat, combat.Rojo.FirstOrDefault(f => f.IsMonster && f.MonsterId == MonstrePercepteur));
            var sesPilote = pilote == 0 ? null : SessionRegistry.FindByCharacter(pilote);
            if (sesPilote != null) await DireAsync(sesPilote, TextesPercepteurs.Get(sesPilote.State.Language, "pilote"));
            if (defenseurs.Count < r.MaxDefenseurs)
                foreach (var membre in MembresEnLigne(p.Guilde).Where(m => !combat.EstaDentro(m.CharacterId)))
                    await DireAsync(membre, TextesPercepteurs.Get(membre.State.Language, "alerte_placement", Lieu(p, membre.State.Language)));
        }

        /// <summary>
        /// Déjà en combat. Étape D1b-212 : par le « occupé » commun (<see cref="Commun.Occupation.EnCombat"/>) ; une
        /// fenêtre ouverte n'empêche pas d'entrer au combat du percepteur (elle se ferme au départ de la carte).
        /// </summary>
        private static bool Occupe(GameSession s) => Commun.Occupation.EnCombat(s);

        /// <summary>
        /// Le niveau du percepteur en combat, selon <c>percepteurs.combat_niveau_source</c> : celui de sa
        /// sous-zone (départ, D1b-19), celui de sa guilde (« guilde » : l'officiel d'avant les alliances,
        /// où la vie et les caractéristiques suivaient le niveau de la guilde) ou le plus haut des deux.
        /// </summary>
        internal static int NiveauDuPercepteur(Percepteur p, ReglesCombatPercepteur r)
        {
            int zone = 0, guilde = 0;
            try { zone = ServicePercepteurs.NiveauSousZone(p.SousZone); } catch { /* sans base */ }
            try { guilde = GuildeDe(p)?.Level ?? 0; } catch { /* sans base */ }
            return Niveau(r.NiveauSource, zone, guilde, r.NiveauMin);
        }

        /// <summary>Le niveau retenu (code pur, testé) : « zone », « guilde » ou « plus_haut » ; inconnu = zone.</summary>
        internal static int Niveau(string? source, int zone, int guilde, int minimum)
        {
            int n = (source ?? "").Trim().ToLowerInvariant() switch
            {
                "guilde" => guilde,
                "plus_haut" => Math.Max(zone, guilde),
                _ => zone,
            };
            return Math.Clamp(Math.Max(n, minimum), 1, 200);
        }

        /// <summary>
        /// Le percepteur en combat : le monstre 3859 (ses sorts, ses résistances, son IA), ramené à son
        /// niveau : PV = niveau × <c>vie_par_niveau</c>, caractéristiques × niveau / 200 (le monstre du
        /// client est niveau 200), 6 PA et 5 PM (officiel), le tout × la puissance du réglage.
        /// </summary>
        internal static Fighter Combattant(FightInstance fight, int niveau, ReglesCombatPercepteur r)
        {
            var donnees = MobSpawnManager.GetMonsterData(MonstrePercepteur);
            int caseRouge = fight.RedPlacementCells.Count > 0 ? fight.RedPlacementCells[0] : 0;
            var f = FightHandler.BuildMonsterFighter(new MobSpawnManager.MobMember { Monster = donnees, GradeIndex = 0 },
                                                    fight.SiguienteIdDeInvocado(), caseRouge);
            Adapter(f, niveau, r);
            return f;
        }

        /// <summary>Ramène le combattant du percepteur à son niveau (code pur, testé).</summary>
        internal static void Adapter(Fighter f, int niveau, ReglesCombatPercepteur r)
        {
            double k = niveau / 200.0 * r.PuissancePourcent / 100.0;
            f.Level = niveau;
            f.MaxHP = f.CurrentHP = Math.Max(1, (int)Math.Round(niveau * (long)r.VieParNiveau * r.PuissancePourcent / 100.0));
            f.MaxAP = f.CurrentAP = r.Pa;
            f.MaxMP = f.CurrentMP = r.Pm;
            f.Strength = (int)(f.Strength * k);
            f.Intelligence = (int)(f.Intelligence * k);
            f.Chance = (int)(f.Chance * k);
            f.Agility = (int)(f.Agility * k);
            f.Initiative = (int)(f.Initiative * k);
            foreach (int cle in new[] { EffectEngine.EsquivaPA, EffectEngine.EsquivaPM, EffectEngine.RetiraPA, EffectEngine.RetiraPM })
                if (f.Otras.TryGetValue(cle, out int v)) f.Otras[cle] = (int)(v * k);
            f.XpReward = 0;
        }

        // ─── La fin ─────────────────────────────────────────────────────────────────────────

        /// <summary>FightEvents.Acaba : le partage, ou la protection.</summary>
        internal static void SurFinDeCombat(FightInstance fight, bool azulGana)
        {
            if (!_parCombat.TryRemove(fight.FightId, out long id)) return;
            _attaques.TryRemove(id, out _);
            var p = MagasinPercepteurs.ParId(id);
            if (p == null) return;
            var r = ReglagesPercepteurs.Combat();
            var guilde = GuildeDe(p);
            var attaquants = fight.Azul.Where(f => !f.IsMonster && !f.EsInvocado && fight.EstaDentro(f.Id)).Select(f => f.Id).ToList();

            if (azulGana && attaquants.Count > 0)
            {
                var objets = MagasinPercepteurs.Objets(p.Id);
                var parts = Partager(objets, p.Kamas, attaquants, fight.Dado.Derivado());
                if (!MagasinPercepteurs.Retirer(p.Id)) return;
                foreach (var (perso, part) in parts) _parts[(fight.FightId, perso)] = part;
                Console.WriteLine($"[Percepteurs] Combat #{fight.FightId} : le percepteur {p.Id} (guilde {guilde?.Name}) est vaincu ; " +
                                  $"{objets.Values.Sum()} objet(s) et {p.Kamas} kamas partagés entre {attaquants.Count} attaquant(s) : " +
                                  string.Join(" ; ", parts.Select(kv => $"{kv.Key} : {kv.Value.Objets.Values.Sum()} objet(s), {kv.Value.Kamas} kamas")));
                ActivityJournal.Current.Write("percepteur.vaincu", 0, attaquants[0],
                    new { percepteur = p.Id, guilde = p.Guilde, combat = fight.FightId, attaquants, objets = objets.Values.Sum(), kamas = p.Kamas });
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await ServicePercepteurs.EffacerDeLaCarteAsync(null, p);
                        foreach (var m in MembresEnLigne(p.Guilde))
                            await DireAsync(m, TexteFin(m.State.Language, false, Lieu(p, m.State.Language)));
                    }
                    catch (Exception ex) { Console.WriteLine($"[Percepteurs] Fin du combat #{fight.FightId} : {ex.Message}"); }
                });
                return;
            }

            // Défendu : il reste, avec tout ce qu'il porte ; ses attaquants le laissent tranquille un moment.
            var jusqua = DateTime.UtcNow;   // l'heure de la défaite : la durée est lue au moment de l'attaque
            foreach (long a in fight.Azul.Where(f => !f.IsMonster && !f.EsInvocado).Select(f => f.Id)) Proteger(a, p.Id, jusqua);
            Console.WriteLine($"[Percepteurs] Combat #{fight.FightId} : le percepteur {p.Id} (guilde {guilde?.Name}) est défendu ; " +
                              $"ses {attaquants.Count} attaquant(s) ne peuvent plus l'attaquer avant {r.ProtectionMin} min.");
            ActivityJournal.Current.Write("percepteur.defendu", 0, 0, new { percepteur = p.Id, guilde = p.Guilde, combat = fight.FightId });
            _ = Task.Run(async () =>
            {
                try
                {
                    await MontrerEtatAsync(p, guilde);
                    foreach (var m in MembresEnLigne(p.Guilde))
                        await DireAsync(m, TexteFin(m.State.Language, true, Lieu(p, m.State.Language)));
                }
                catch (Exception ex) { Console.WriteLine($"[Percepteurs] Fin du combat #{fight.FightId} : {ex.Message}"); }
            });
        }

        /// <summary>FightEvents.Anula : le staff annule, le percepteur revient au calme.</summary>
        internal static void SurAnnulation(FightInstance fight)
        {
            if (!_parCombat.TryRemove(fight.FightId, out long id)) return;
            _ = AnnulerAsync(id, "combat annulé");
        }

        /// <summary>FightEvents.AlRepartir : la part de chaque attaquant vainqueur.</summary>
        internal static void SurPartage(Reparto reparto)
        {
            if (!reparto.Gano || !_parts.TryRemove((reparto.Combate.FightId, reparto.Personaje), out var part)) return;
            foreach (var kv in part.Objets)
                reparto.Objetos[kv.Key] = (reparto.Objetos.TryGetValue(kv.Key, out int q) ? q : 0) + kv.Value;
            reparto.Kamas += part.Kamas;
        }

        /// <summary>
        /// Partage au hasard (officiel : « partagé aléatoirement entre les attaquants ») : chaque objet
        /// va à un attaquant tiré au sort, unité par unité ; les kamas en parts égales, le reste au
        /// hasard. Rien ne se perd. Code pur.
        /// </summary>
        public static Dictionary<long, (Dictionary<int, int> Objets, long Kamas)> Partager(
            IReadOnlyDictionary<int, int> objets, long kamas, IReadOnlyList<long> attaquants, Random hasard)
        {
            var parts = attaquants.Distinct().ToDictionary(a => a, _ => (Objets: new Dictionary<int, int>(), Kamas: 0L));
            if (parts.Count == 0) return parts;
            var ordre = parts.Keys.ToList();
            foreach (var kv in objets.OrderBy(kv => kv.Key))
            {
                for (int i = 0; i < kv.Value; i++)
                {
                    var o = parts[ordre[hasard.Next(ordre.Count)]].Objets;
                    o[kv.Key] = (o.TryGetValue(kv.Key, out int q) ? q : 0) + 1;
                }
            }
            long chacun = Math.Max(0, kamas) / ordre.Count, reste = Math.Max(0, kamas) % ordre.Count;
            foreach (var a in ordre) parts[a] = (parts[a].Objets, chacun);
            for (long i = 0; i < reste; i++)
            {
                var a = ordre[hasard.Next(ordre.Count)];
                parts[a] = (parts[a].Objets, parts[a].Kamas + 1);
            }
            return parts;
        }

        internal static async Task AnnulerAsync(long id, string pourquoi)
        {
            if (!_attaques.TryRemove(id, out var attaque)) return;
            if (attaque.Combat != 0) _parCombat.TryRemove(attaque.Combat, out _);
            var p = MagasinPercepteurs.ParId(id);
            Console.WriteLine($"[Percepteurs] Attaque du percepteur {id} annulée : {pourquoi}.");
            if (p == null) return;
            await MontrerEtatAsync(p, GuildeDe(p));
            foreach (long a in attaque.Attaquants)
            {
                var s = SessionRegistry.FindByCharacter(a);
                if (s != null)
                    await DireAsync(s, TextesPercepteurs.Get(s.State.Language, "annulee"));
            }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        /// <summary>Remontre le percepteur à ceux de sa carte, avec son état du moment.</summary>
        private static Task MontrerEtatAsync(Percepteur p, GuildStore.Guild? guilde)
            => MagasinPercepteurs.ParId(p.Id) == null
                ? Task.CompletedTask
                : SessionRegistry.BroadcastToMapAsync(p.Carte, ProtocolePercepteurs.Apparait(p, guilde));

        private static IEnumerable<GameSession> MembresEnLigne(long guilde)
        {
            List<GuildStore.Member> membres;
            try { membres = GuildStore.Members(guilde); }
            catch { yield break; }
            foreach (var m in membres)
            {
                var s = SessionRegistry.FindByCharacter(m.CharacterId);
                if (s?.Stream != null && s.IsInWorld) yield return s;
            }
        }

        private static GuildStore.Guild? GuildeDe(Percepteur p)
        {
            try { return GuildStore.AllGuilds().FirstOrDefault(g => g.Id == p.Guilde); }
            catch { return null; }
        }

        private static string Lieu(Percepteur p, string? langue)
        {
            string zone = "", pos = "";
            try
            {
                zone = DatabaseManager.GetSubAreaName(p.SousZone, langue);
                var info = MapManager.GetMapInfo(p.Carte);
                if (info != null) pos = $" [{info.PosX},{info.PosY}]";
            }
            catch { /* sans base */ }
            return zone + pos;
        }

        private static Task DireAsync(GameSession s, string texte)
        {
            if (string.IsNullOrEmpty(texte) || s.Stream == null) return Task.CompletedTask;
            try { return s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte))); }
            catch { return Task.CompletedTask; }
        }

        internal static string TexteAlerte(string? langue, string ou, int secondes) => TextesPercepteurs.Get(langue, "alerte", ou, secondes);

        internal static string TexteAttaque(string? langue, int secondes)
            => secondes > 0 ? TextesPercepteurs.Get(langue, "attaque_lancee", secondes) : TextesPercepteurs.Get(langue, "attaque_lancee_sans_attente");

        internal static string TexteFin(string? langue, bool defendu, string ou) => TextesPercepteurs.Get(langue, defendu ? "fin_defendu" : "fin_vaincu", ou);
    }

    // ─── Les règles d'une attaque (code pur) ────────────────────────────────────────────────

    /// <summary>Pourquoi on ne peut pas rejoindre une défense (D1b-74).</summary>
    public enum MotifDefense { Aucun, DejaDefenseur, Attaquant, Complete }

    public enum MotifRefusAttaque
    {
        Aucun, Inactif, PasDePercepteur, SaGuilde, NiveauTropBas, EnCombat, DejaAttaque, Protege, HorsHoraires,
    }

    public sealed record DemandeAttaque
    {
        public bool PercepteurSurLaCarte { get; init; }
        public long GuildeAttaquant { get; init; }
        public long GuildePercepteur { get; init; }
        public int Niveau { get; init; }
        public bool EnCombat { get; init; }
        public bool DejaAttaque { get; init; }
        public bool Protege { get; init; }
        public bool DansLesHoraires { get; init; } = true;
        public Creneau? Prochaine { get; init; }
    }

    public static class RegleAttaque
    {
        public static MotifRefusAttaque Verifier(DemandeAttaque d, ReglesCombatPercepteur r)
        {
            if (!r.AttaquesActives) return MotifRefusAttaque.Inactif;
            if (!d.PercepteurSurLaCarte) return MotifRefusAttaque.PasDePercepteur;
            if (d.GuildeAttaquant != 0 && d.GuildeAttaquant == d.GuildePercepteur) return MotifRefusAttaque.SaGuilde;
            if (d.EnCombat) return MotifRefusAttaque.EnCombat;
            if (d.Niveau < r.NiveauMinAttaque) return MotifRefusAttaque.NiveauTropBas;
            if (d.DejaAttaque) return MotifRefusAttaque.DejaAttaque;
            if (d.Protege) return MotifRefusAttaque.Protege;
            if (!d.DansLesHoraires) return MotifRefusAttaque.HorsHoraires;
            return MotifRefusAttaque.Aucun;
        }

        public static string Texte(MotifRefusAttaque motif, string? langue, ReglesCombatPercepteur r, Creneau? prochaine)
        {
            string quand = prochaine == null ? "" : TextesPercepteurs.Get(langue, "prochaine", Horaires.Horaires.Texte(prochaine, langue));
            return motif switch
            {
                MotifRefusAttaque.Aucun => "",
                MotifRefusAttaque.Inactif => TextesPercepteurs.Get(langue, "refus_inactif"),
                MotifRefusAttaque.PasDePercepteur => TextesPercepteurs.Get(langue, "refus_pas_de_percepteur"),
                MotifRefusAttaque.SaGuilde => TextesPercepteurs.Get(langue, "refus_sa_guilde"),
                MotifRefusAttaque.NiveauTropBas => TextesPercepteurs.Get(langue, "refus_niveau", r.NiveauMinAttaque),
                MotifRefusAttaque.EnCombat => TextesPercepteurs.Get(langue, "pas_en_combat"),
                MotifRefusAttaque.DejaAttaque => TextesPercepteurs.Get(langue, "refus_deja_attaque"),
                MotifRefusAttaque.Protege => TextesPercepteurs.Get(langue, "refus_protege", r.ProtectionMin),
                MotifRefusAttaque.HorsHoraires => TextesPercepteurs.Get(langue, "refus_horaires", quand),
                _ => motif.ToString(),
            };
        }
    }

    /// <summary>Les réglages des attaques à un moment donné (départ : officiel, puis prudent).</summary>
    public sealed record ReglesCombatPercepteur
    {
        public bool AttaquesActives { get; init; } = true;
        public PlanHoraire Horaires { get; init; } = PlanHoraire.Toujours;
        public int NiveauMinAttaque { get; init; } = 50;
        public int AttenteDefenseS { get; init; } = 45;
        public int MaxAttaquants { get; init; } = 4;
        public int MaxDefenseurs { get; init; } = 4;
        public int ProtectionMin { get; init; } = 60;
        public int NiveauMin { get; init; } = 10;
        public int VieParNiveau { get; init; } = 50;
        public int PuissancePourcent { get; init; } = 100;
        public int Pa { get; init; } = 6;
        public int Pm { get; init; } = 5;
        /// <summary>Le premier défenseur pilote le percepteur (officiel) ; non : l'IA le joue toujours (D1b-74).</summary>
        public bool Pilote { get; init; } = true;
        /// <summary>D'où vient son niveau : « zone » (sous-zone), « guilde », « plus_haut » (D1b-74).</summary>
        public string NiveauSource { get; init; } = "zone";
    }
}
