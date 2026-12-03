using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Emotes
{
    /// <summary>
    /// Les attitudes en jeu (étape D1b-32), branchées par le socle 1b, sans une ligne dans
    /// <c>GameNodeProxy</c> :
    ///   - khl (le joueur clique une attitude) : si elle est connue, hors combat et hors recharge, toute
    ///     la carte la voit jouer (<see cref="ProtocoleEmotes.Joue"/>) ;
    ///   - entrée en jeu : rattrapage des attitudes des succès déjà réclamés, puis la liste khn ;
    ///   - objet à l'effet 10 « Attitude » : l'attitude est apprise (parchemins d'attitude) ;
    ///   - salle secrète du Théâtre de Dramak (carte 118229250, ouverte par les 5 leviers) : Jongler ;
    ///   - arrivée sur une carte : les attitudes que les autres y tiennent encore (assis, jongle, aura…),
    ///     <see cref="AttitudesTenues"/> (étape D1b-72).
    /// </summary>
    internal sealed class ModuleAttitudes : IDeclareMessages, IFournitModules, IDeclareReglages, IDeclareEffetsUsage
    {
        public const string Module = "Attitudes";
        public const string ReglageActif = "attitudes.actives";

        /// <summary>L'effet d'objet « Attitude #3 » : DiceNum = l'attitude apprise (279 objets de world.db).</summary>
        public const int EffetAttitude = 10;

        /// <summary>Jongler, et la carte de la salle secrète de Dramak (passage ouvert par les leviers, D1a-38).</summary>
        public const int Jongler = 29;
        public const long SalleSecreteDramak = 118229250;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(ReglageActif, Module,
                "Les joueurs jouent leurs attitudes (s'asseoir, saluer…) et la carte les voit. Non : rien ne se passe au clic, comme avant.", true);
            yield return Reglage.Texte(Attitudes.ReglageDepart, Module,
                "Attitudes connues d'un personnage neuf, ids séparés par des virgules (officiel : 1, « S'asseoir » ; les autres se gagnent).",
                Attitudes.DepartOfficiel);
            yield return Reglage.OuiNon(Attitudes.ReglageToutes, Module,
                "Toutes les attitudes du catalogue données d'office. Officiel : coupé, les attitudes se gagnent (succès, objets, donjons).", false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "les attitudes se gagnent ; allumé, chacun les a toutes",
            };
        }

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ProtocoleEmotes.Demande, "jouer une attitude (vue par toute la carte)",
                m => JouerAsync(m.Session, ProtocoleEmotes.LireDemande(ConnectionProtocol.ReadPayload(m.Payload, m.Type))));
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage(Module,
                "attitudes : les jouer devant la carte, la liste du personnage, les gagner (succès, objets, Dramak) (D1b-32)",
                Demarrer) { Apres = new[] { "Database" } };
        }

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(EffetAttitude, "apprend une attitude",
                (e, etat, t) => Attitudes.Fiche((int)e.DiceNum) is null ? Prevision.Rien(MessageJeu.PasLesConditions) : new Prevision(e.DiceNum),
                async (c, e, n) =>
                {
                    if (c.Session == null) return;
                    await GainsAttitudes.DonnerAsync(c.Session, new[] { (int)n }, $"objet {c.Objet.Template}");
                });
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            Accroches.EntreeDansLeMonde += s =>
            {
                if (!PremiereEntree(s)) return;
                _ = Task.Run(async () =>
                {
                    try { await EntreeAsync(s); }
                    catch (Exception ex) { Console.WriteLine($"[Attitudes] Entrée : {ex.Message}"); }
                });
            };
            Accroches.CarteAffichee += CarteAfficheeAsync;
            Accroches.SortieDuMonde += s => AttitudesTenues.Oublier(s.CharacterId);
            Console.WriteLine($"[Attitudes] Prêt : {CatalogueAttitudes.Toutes.Length} attitudes au catalogue, " +
                              $"{RecompensesDeSucces().Count} succès qui en donnent.");
        }

        private sealed class DejaEntre { public int Fait; }

        private static bool PremiereEntree(GameSession s)
            => System.Threading.Interlocked.Exchange(ref EtatModules.De<DejaEntre>(s).Fait, 1) == 0;

        // ─── Entrée en jeu ────────────────────────────────────────────────────────────────────

        internal static async Task EntreeAsync(GameSession s)
        {
            long perso = s.CharacterId;
            if (perso == 0) return;
            RattraperSucces(perso);
            var connues = Attitudes.Connues(perso);
            byte[] liste = ProtocoleEmotes.ConstruireListe(connues);
            await s.SendAsync(ConnectionProtocol.Push(ProtocoleEmotes.Liste, liste));
            Console.WriteLine($"[Attitudes] {s.State.CharacterName} : {connues.Count} attitude(s) connue(s).");
        }

        /// <summary>Les succès réclamés qui promettent des attitudes : retenues sans bruit (rattrapage).</summary>
        internal static int RattraperSucces(long perso)
        {
            var recompenses = RecompensesDeSucces();
            if (recompenses.Count == 0) return 0;
            int n = 0;
            List<(int Achievement, bool Claimed)> faits;
            try { faits = DatabaseManager.LoadAchievements(perso); }
            catch (Exception ex) { Console.WriteLine($"[Attitudes] Succès du personnage {perso} illisibles : {ex.Message}"); return 0; }
            foreach (var (succes, reclame) in faits)
            {
                if (!reclame || !recompenses.TryGetValue(succes, out var attitudes)) continue;
                n += GainsAttitudes.Retenir(perso, attitudes, $"succès {succes}");
            }
            return n;
        }

        private static Dictionary<int, int[]>? _recompenses;

        /// <summary>
        /// Succès → attitudes promises, lus dans <c>datos/achievements_3.6.10.10.json</c> (9 succès,
        /// aucun avec un critère sur la récompense).
        /// </summary>
        internal static Dictionary<int, int[]> RecompensesDeSucces()
        {
            if (_recompenses != null) return _recompenses;
            var d = new Dictionary<int, int[]>();
            try
            {
                string chemin = Astresang.Launcher.Paths.AchievementsJson;
                if (File.Exists(chemin))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                    if (doc.RootElement.TryGetProperty("rewards", out var rewards))
                    {
                        foreach (var r in rewards.EnumerateObject())
                        {
                            var v = r.Value;
                            if (!v.TryGetProperty("emotes", out var em) || em.ValueKind != JsonValueKind.Array) continue;
                            if (v.TryGetProperty("criterion", out var crit) && crit.ValueKind == JsonValueKind.String && crit.GetString()!.Length > 0) continue;
                            int succes = v.GetProperty("achievement").GetInt32();
                            var ids = em.EnumerateArray().Select(x => x.GetInt32()).ToArray();
                            d[succes] = d.TryGetValue(succes, out var deja) ? deja.Concat(ids).Distinct().ToArray() : ids;
                        }
                    }
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Attitudes] Récompenses des succès illisibles : {ex.Message}"); }
            return _recompenses = d;
        }

        // ─── Jouer une attitude ───────────────────────────────────────────────────────────────

        private static readonly ConcurrentDictionary<long, DateTime> Derniere = new();

        /// <summary>Pourquoi une attitude n'est pas jouée (null : elle l'est).</summary>
        internal static string? Refus(long perso, int attitude, bool enCombat, DateTime maintenant, DateTime? precedente)
        {
            if (attitude <= 0 || Attitudes.Fiche(attitude) is null) return "inconnue du jeu";
            if (enCombat) return "en combat";
            if (!Attitudes.Connait(perso, attitude)) return "pas apprise";
            if (precedente is { } p && (maintenant - p).TotalMilliseconds < 500) return "trop vite";
            return null;
        }

        internal static async Task JouerAsync(GameSession s, int attitude)
        {
            bool actif;
            try { actif = ReglagesServeur.Booleen(ReglageActif); } catch { actif = true; }
            if (!actif) return;
            long perso = s.CharacterId;
            var maintenant = DateTime.UtcNow;
            string? refus = Refus(perso, attitude, s.State.IsInFight || s.State.FightId != 0, maintenant,
                                  Derniere.TryGetValue(perso, out var p) ? p : null);
            if (refus != null)
            {
                Console.WriteLine($"[Attitudes] {s.State.CharacterName} : attitude {attitude} refusée ({refus}).");
                return;
            }
            Derniere[perso] = maintenant;
            long debut = new DateTimeOffset(maintenant).ToUnixTimeMilliseconds();
            var fiche = Attitudes.Fiche(attitude)!;
            AttitudesTenues.Noter(perso, fiche, s.MapId, s.State.CellId, debut);
            byte[] trame = ConnectionProtocol.Push(ProtocoleEmotes.Joue,
                ProtocoleEmotes.ConstruireJoue(attitude, fiche.Animation, perso, debut));
            int n = await SessionRegistry.BroadcastToMapAsync(s.MapId, trame);
            Console.WriteLine($"[Attitudes] {s.State.CharacterName} joue « {fiche.Nom} » ({attitude}), vu par {n} joueur(s).");
        }

        // ─── Jongler : la salle secrète de Dramak ──────────────────────────────────────────────

        private static async Task CarteAfficheeAsync(GameSession s, long carte)
        {
            try { await AttitudesTenues.MontrerAArrivantAsync(s, carte); }
            catch (Exception ex) { Console.WriteLine($"[Attitudes] Attitudes tenues sur {carte} : {ex.Message}"); }
            if (carte != SalleSecreteDramak) return;
            await GainsAttitudes.DonnerAsync(s, new[] { Jongler }, "salle secrète du Théâtre de Dramak");
        }
    }
}
