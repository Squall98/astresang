using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Google.Protobuf;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>Ce qu'a donné le rejeu d'un combat.</summary>
    public sealed class ResultatRejeu
    {
        public long Combat { get; init; }
        public string Genre { get; init; } = "";
        public bool Identique { get; set; }

        /// <summary>Le mot du résumé quand tout va bien (un contrôle ne dit pas « identique »).</summary>
        public string Verdict { get; init; } = "IDENTIQUE";

        /// <summary>Lignes du journal comparées (les gains, écrits après la fin, n'en sont pas).</summary>
        public int Lignes { get; set; }
        public int Actions { get; set; }
        public string Gagnant { get; set; } = "";

        /// <summary>Le premier écart, en français ; vide si tout est pareil.</summary>
        public string Ecart { get; set; } = "";
        public int LigneEcart { get; set; } = -1;
        public string Attendu { get; set; } = "";
        public string Obtenu { get; set; } = "";
    }

    /// <summary>
    /// Le banc de rejeu (étape D1a-16) : rejoue un combat noté, sans client, avec le vrai moteur.
    /// </summary>
    /// <remarks>
    /// Il remet le combat tel qu'il était à son premier tour (<see cref="PhotoCombat"/>) avec la
    /// même graine, puis redonne au moteur ce que les joueurs ont fait, et seulement ça : marches,
    /// sorts, fins de tour, abandon, gestes du staff. Tout le reste, les monstres, les dés, les
    /// effets, c'est le moteur qui le refait. Le combat rejoué s'écrit dans un journal à part, et
    /// on compare les deux ligne par ligne : mêmes cases, mêmes dégâts, même vainqueur.
    ///
    /// À quoi ça sert : un monstre qui joue mal, un sort qui fait n'importe quoi, on rejoue le
    /// combat autant de fois qu'il faut, avec des traces en plus, sans remettre personne en jeu ;
    /// et après une correction, l'écart montre ce qu'elle change.
    ///
    /// Ce n'est pas rejoué : ce qui suit la fin (gains, butin), et le tirage des défis, qui ne
    /// décide de rien dans le combat. Un combat d'une version plus ancienne du moteur peut
    /// s'écarter : c'est alors la version qui a changé, pas le combat.
    ///
    /// Toujours sur une copie des bases : le moteur écrit (voir <c>Astresang.Rejeu</c>).
    /// </remarks>
    public static partial class BancRejeu
    {
        /// <summary>Ce que les joueurs ont fait : tout ce que le banc doit redonner au moteur.</summary>
        private static readonly HashSet<string> GestesDuJoueur = new HashSet<string>
        {
            "deplacement", "sort", "fin_tour", "abandon", "staff_gagne", "annule",
        };

        /// <summary>
        /// Lance le serveur sans le réseau, journal des combats dans un dossier à part : les modules
        /// de toujours, dans leur ordre. Ne s'appelle qu'une fois, depuis une copie des bases.
        /// </summary>
        public static void DemarrerLeMoteur(string dossierDuJournal, bool balayageDeSorts = false)
        {
            FightHandler.SansControleDuJoueur = true;
            var reglages = Reglages.ChargementReglages.Charger(false);
            // Le balayage des sorts démarre les données du monde et le moteur. Les modules de
            // comptes, de certificats et de services externes appartiennent au démarrage du serveur.
            var modules = balayageDeSorts
                ? new Reglages.Demarrage.ModulesExistants().Modules().ToList()
                : Reglages.Demarrage.RegistreDemarrage.Decouvrir(typeof(BancRejeu).Assembly);
            Reglages.Demarrage.RegistreDemarrage.ToutDemarrer(modules, reglages);

            // Le balayage des sorts observe directement FightEvents et écrit son propre JSONL.
            if (balayageDeSorts)
            {
                JournalCombats.Debrancher();
                return;
            }
            BrancherLeJournal(new MagasinCombats(Path.Combine(dossierDuJournal, "combats.db"),
                                                 Path.Combine(dossierDuJournal, "archives")));
        }

        /// <summary>Le balayage hors ligne charge les données du combat sans ouvrir les services du serveur.</summary>
        public static IDisposable DemarrerLeBancDesMonstres(string dossierDuJournal)
        {
            FightHandler.SansControleDuJoueur = true;
            Reglages.ChargementReglages.Charger(false);
            DatabaseManager.Initialize();
            MapManager.Initialize();
            MobSpawnManager.EnsureMonsterData();
            SpellTable.Initialize();
            EffectTable.Initialize();
            EffectFields.Initialize();
            // Cada turno escribe muchas líneas. El journal es de trabajo y la salida persistente es el JSONL.
            var connexion = new SqliteConnectionStringBuilder
            {
                DataSource = "balayage-" + Guid.NewGuid().ToString("N"),
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
            }.ToString();
            var ancre = new SqliteConnection(connexion);
            try
            {
                ancre.Open();
                BrancherLeJournal(new MagasinCombats(Path.Combine(dossierDuJournal, "combats.db"),
                    Path.Combine(dossierDuJournal, "archives"), connexion, horloge: null));
                return ancre;
            }
            catch
            {
                ancre.Dispose();
                throw;
            }
        }

        /// <summary>Le journal du banc dans un dossier (banc des sorts de D1b-174).</summary>
        private static void BrancherLeJournal(string dossierDuJournal)
            => BrancherLeJournal(new MagasinCombats(Path.Combine(dossierDuJournal, "combats.db"),
                                                   Path.Combine(dossierDuJournal, "archives")));

        private static void BrancherLeJournal(MagasinCombats magasin)
        {
            JournalCombats.Debrancher();
            JournalCombats.Brancher(magasin, new EcrivainCombats(direct: true));
        }

        /// <summary>Rejoue un combat lu dans <paramref name="source"/>. Le journal doit être branché sur le banc.</summary>
        public static async Task<ResultatRejeu> RejouerAsync(MagasinCombats source, long numero, int? autreGraine = null)
        {
            var resume = source.Lire(numero);
            if (resume == null) return new ResultatRejeu { Combat = numero, Ecart = "Ce combat n'est pas dans ce journal." };

            var original = source.Journal(numero).Where(e => e.Genre != "gains").ToList();
            var r = new ResultatRejeu { Combat = numero, Genre = resume.Genre, Lignes = original.Count };

            var debut = original.FirstOrDefault(e => e.Genre == "debut");
            var donnees = debut == null ? null : JsonNode.Parse(debut.Donnees)?.AsObject();
            if (donnees == null || !donnees.ContainsKey("photo"))
            {
                r.Ecart = "Ce combat a été noté avant le banc de rejeu : ni graine ni photo.";
                return r;
            }

            var combat = PhotoCombat.Remettre(donnees["photo"]!.AsObject());
            combat.Dado = new DadoDeCombate(autreGraine ?? donnees["graine"]!.GetValue<int>());

            var bancs = new List<Place>();
            bool fini = false;
            Action<FightInstance, bool> aLaFin = (f, _) => { if (f == combat) { fini = true; Lacher(bancs); } };
            Action<FightInstance> aLAnnulation = f => { if (f == combat) { fini = true; Lacher(bancs); } };
            FightEvents.Acaba += aLaFin;
            FightEvents.Anula += aLAnnulation;
            try
            {
                foreach (var f in combat.Todos.Where(f => !f.IsMonster && !f.EsInvocado && f.Id > 0))
                {
                    bancs.Add(await Place.AsseoirAsync(f, combat));
                }
                RemettreLesVagues(combat, donnees["vagues"]);
                FightHandler.RejeuInstaller(combat);

                // La ligne « debut » du rejeu : si la photo a tout remis, elle est la même que l'autre.
                FightEvents.AvisarEmpieza(combat);
                long copie = JournalCombats.NumeroDe(combat);
                await JouerAsync(combat, bancs, original, copie, () => fini, r);

                // Avec une autre graine, la ligne « debut » diffère forcément : on regarde ce qui suit.
                Comparer(original, JournalCombats.Magasin!.Journal(copie).Where(e => e.Genre != "gains").ToList(), r,
                         depuis: autreGraine == null ? 0 : 1);
                r.Gagnant = JournalCombats.Magasin!.Lire(copie)?.Gagnant ?? "";
                return r;
            }
            finally
            {
                FightEvents.Acaba -= aLaFin;
                FightEvents.Anula -= aLAnnulation;
                combat.CancelTurnTimer();
                FightHandler.RejeuRetirer(combat);
                Lacher(bancs);
                foreach (var p in bancs) p.Dispose();
            }
        }

        /// <summary>
        /// Le déroulé. Le moteur ne s'arrête que quand il attend quelqu'un : la confirmation d'un
        /// tour (le jwz du client), ou le geste d'un joueur. Le tour d'un monstre, lui, se joue tout
        /// seul pendant la confirmation.
        /// </summary>
        private static async Task JouerAsync(FightInstance combat, List<Place> places, List<Evenement> original,
                                             long copie, Func<bool> fini, ResultatRejeu r)
        {
            var journal = JournalCombats.Magasin!;
            int gardeFou = (original.Count + 10) * 3;

            while (!fini() && gardeFou-- > 0)
            {
                int faites = journal.Journal(copie).Count(e => e.Genre != "gains");
                if (faites >= original.Count) break;

                // Ce qui reste à faire dans l'original : le prochain geste d'un joueur.
                var geste = original.Skip(faites).FirstOrDefault(e => GestesDuJoueur.Contains(e.Genre) && Jouable(combat, e));

                if (combat.FinPendiente != 0)
                {
                    await DansLaPlaceDe(places, null, () => FightHandler.RejeuFinirSiPendienteAsync(combat));
                    continue;
                }

                // Un abandon ou un geste du staff n'attend pas qu'un tour s'ouvre, s'il est arrivé
                // avant ; s'il y a un tour de noté devant lui, ce tour d'abord.
                bool sansAttendre = geste != null && geste.Genre is "abandon" or "staff_gagne" or "annule"
                                    && !original.Skip(faites).TakeWhile(e => e != geste).Any(e => e.Genre == "tour");
                if (combat.TurnAwaitingConfirmation && !sansAttendre)
                {
                    await DansLaPlaceDe(places, null, async () =>
                    {
                        var s = SessionContext.Current;
                        await FightHandler.ConfirmAsync(s.Stream!);
                    });
                    continue;
                }

                if (geste == null)
                {
                    r.Ecart = "Le moteur attend un joueur, et le journal d'origine n'a plus de geste à lui donner.";
                    return;
                }

                await RedonnerAsync(combat, places, geste, r);
                r.Actions++;
                if (r.Ecart.Length > 0) return;

                int apres = journal.Journal(copie).Count(e => e.Genre != "gains");
                if (apres <= faites)
                {
                    r.Ecart = $"Le moteur a refusé un geste du joueur (ligne {geste.N}, {geste.Genre}) : il ne s'est rien passé.";
                    return;
                }
            }
            if (gardeFou <= 0) r.Ecart = "Le rejeu tourne en rond : arrêté.";
        }

        /// <summary>Une ligne de ce genre est-elle un geste à redonner (et pas ce qu'un monstre a fait seul) ?</summary>
        private static bool Jouable(FightInstance combat, Evenement e)
        {
            if (e.Genre is "abandon" or "staff_gagne" or "annule") return true;
            var quien = combat.Buscar(e.Qui);
            if (quien == null) return false;
            return !quien.IsMonster || (quien.EsInvocado && !quien.PlaysOnItsOwn && combat.Buscar(quien.Invocador) is { IsMonster: false });
        }

        private static async Task RedonnerAsync(FightInstance combat, List<Place> places, Evenement geste, ResultatRejeu r)
        {
            var d = JsonDocument.Parse(geste.Donnees).RootElement;
            switch (geste.Genre)
            {
                case "deplacement":
                    int[] chemin = d.GetProperty("chemin").EnumerateArray().Select(x => x.GetInt32()).ToArray();
                    await DansLaPlaceDe(places, geste.Qui, () =>
                        FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
                    break;

                case "sort":
                    // Confus, c'est ce qu'il a visé qu'on redonne : le moteur le tournera à nouveau.
                    int cell = d.TryGetProperty("visee", out var visee) ? visee.GetInt32() : d.GetProperty("case").GetInt32();
                    int sort = d.GetProperty("sort").GetInt32();
                    await DansLaPlaceDe(places, geste.Qui, () =>
                        FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(cell, sort)));
                    break;

                case "fin_tour":
                    await DansLaPlaceDe(places, geste.Qui, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
                    break;

                case "abandon":
                    long qui = geste.Qui;
                    if (d.GetProperty("dehors").GetBoolean())
                        await DansLaPlaceDe(places, qui, () => FightHandler.AbandonFromOutsideAsync(combat, qui));
                    else
                        await DansLaPlaceDe(places, qui, () => FightHandler.AbandonAsync(SessionContext.Current.Stream!));
                    break;

                case "staff_gagne":
                    string? refus = await FightHandler.GanarPorElStaffAsync(
                        combat, d.GetProperty("camp").GetString() == "rouge" ? FightInstance.Rojos : FightInstance.Azules);
                    if (refus != null) r.Ecart = $"« .gagner » refusé : {refus}.";
                    break;

                case "annule":
                    string? non = await FightHandler.AnularPorElStaffAsync(combat);
                    if (non != null) r.Ecart = $"« .annuler » refusé : {non}.";
                    break;
            }
        }

        /// <summary>Fait quelque chose dans la session de celui qui joue ce combattant (son invocateur pour une invocation).</summary>
        private static async Task DansLaPlaceDe(List<Place> places, long? combattant, Func<Task> quoi)
        {
            var place = places[0];
            if (combattant != null)
            {
                var combat = FightHandler.CombatePorId(places[0].Combat.FightId);
                var f = combat?.Buscar(combattant.Value);
                long personne = f != null && f.EsInvocado ? f.Invocador : combattant.Value;
                place = places.FirstOrDefault(p => p.Personnage == personne) ?? place;
            }
            using (SessionContext.Push(place.Session))
            {
                await quoi();
            }
        }

        private static void RemettreLesVagues(FightInstance combat, JsonNode? vagues)
        {
            if (vagues == null) return;
            var quete = (string?)vagues["quete"];
            var donjon = quete != null ? Vagues.QueteDeCle(quete)?.LesVagues : Vagues.DeLaCarte(combat.RoleplayMapId);
            if (donjon == null) return;
            Vagues.Commencer(combat.FightId, donjon, vagues["joueurs"]!.GetValue<int>());
            var enCours = Vagues.De(combat.FightId)!;
            enCours.Prochaine = vagues["prochaine"]!.GetValue<int>();
            foreach (var p in vagues["proteges"]!.AsArray())
            {
                enCours.Proteges[p![0]!.GetValue<long>()] = (int)p[1]!.GetValue<long>();
            }
        }

        private static void Lacher(List<Place> places)
        {
            // Plus de sessions dans le combat : le moteur saute les écrans de fin et les gains.
            foreach (var p in places) p.Lever();
        }

        // ─── L'auto-test : le banc se contrôle lui-même, sans client ────────────

        /// <summary>
        /// Joue de vrais combats avec le vrai moteur, joueurs simulés, puis les rejoue : solo contre
        /// des monstres, défi fini par un abandon, combat annulé par le staff. Si un de ces rejeux
        /// s'écarte, c'est qu'un bout du moteur tire son hasard ailleurs que dans le dé du combat, ou
        /// dépend de l'heure : à corriger avant de se fier au banc.
        /// </summary>
        public static async Task<List<ResultatRejeu>> AutotestAsync()
        {
            var resultats = new List<ResultatRejeu>();
            var monstres = new[] { (101, 2), (101, 2), (101, 2) };

            long solo = await JouerUnEssaiAsync(monstres, null, duel: false, abandon: false, annuler: false);
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!, solo));
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!,
                await JouerUnEssaiAsync(Array.Empty<(int, int)>(), null, duel: true, abandon: true, annuler: false)));
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!,
                await JouerUnEssaiAsync(monstres, null, duel: false, abandon: false, annuler: true)));

            // Un donjon à vagues : le hasard des vagues et leur avancement passent aussi par la photo.
            var (carte, donjon) = Vagues.ParCarte.First();
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!,
                await JouerUnEssaiAsync(Vagues.Tirer(donjon, 1, 1, new Random(1)).ToArray(), carte,
                                        duel: false, abandon: false, annuler: false)));

            // À plusieurs (étape D1b-07) : quatre joueurs contre un groupe, puis quatre dont un
            // abandonne en plein combat (il s'en va seul, les autres continuent).
            var groupe = new[] { (101, 2), (101, 2), (101, 2), (101, 2), (101, 2), (101, 2) };
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!,
                await JouerUnEssaiAsync(groupe, null, duel: false, abandon: false, annuler: false, solide: true, auBout: true, joueurs: 4)));
            string finAQuatre = _fin;
            long unPart = await JouerUnEssaiAsync(groupe, null, duel: false, abandon: true, annuler: false, solide: true, auBout: true, joueurs: 4);
            string finUnPart = _fin, depart = _depart;
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!, unPart));
            bool parti = depart.StartsWith("parti");
            resultats.Add(new ResultatRejeu
            {
                Combat = unPart,
                Genre = $"contrôle : à 4 joueurs, {finAQuatre} ; un abandonne : {depart}, {finUnPart}",
                Verdict = parti ? "PARTI SEUL, les autres continuent" : "RESTÉ DANS LE COMBAT",
                Identique = parti,
                Ecart = parti ? "" : "Le joueur qui abandonne à plusieurs est resté dans le combat.",
            });

            // L'attaque d'un percepteur (étape D1b-19) : deux attaquants contre le percepteur de
            // niveau 20 et un défenseur (victoire des attaquants), puis un attaquant contre le
            // percepteur de niveau 200 à 300 % et deux défenseurs (défaite). L'IA joue le percepteur,
            // les défenseurs jouent comme des joueurs.
            var reglesPerco = new Ajouts.Percepteurs.ReglesCombatPercepteur();
            long victoire = await JouerUnEssaiAsync(Array.Empty<(int, int)>(), null, duel: false, abandon: false, annuler: false,
                solide: true, auBout: true, joueurs: 2,
                percepteur: c => Ajouts.Percepteurs.AttaquesPercepteurs.Combattant(c, 20, reglesPerco), defenseurs: 1);
            string finVictoire = _fin;
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!, victoire));
            long defaite = await JouerUnEssaiAsync(Array.Empty<(int, int)>(), null, duel: false, abandon: false, annuler: false,
                solide: false, auBout: false, joueurs: 1,
                percepteur: c => Ajouts.Percepteurs.AttaquesPercepteurs.Combattant(c, 200, reglesPerco with { PuissancePourcent = 300 }), defenseurs: 2);
            string finDefaite = _fin + (_azulDebout ? ", attaquant encore debout" : ", attaquant vaincu");
            resultats.Add(await RejouerAsync(JournalCombats.Magasin!, defaite));
            bool bonsFinals = finVictoire.StartsWith("gagné") && finDefaite.EndsWith("attaquant vaincu");
            resultats.Add(new ResultatRejeu
            {
                Combat = defaite,
                Genre = $"contrôle : percepteur, 2 attaquants contre lui et 1 défenseur : {finVictoire} ; 1 attaquant contre lui et 2 défenseurs : {finDefaite}",
                Verdict = bonsFinals ? "VICTOIRE PUIS DÉFAITE, comme il se doit" : "FIN INATTENDUE",
                Identique = bonsFinals,
                Ecart = bonsFinals ? "" : "Le percepteur n'a pas été battu puis vainqueur comme prévu.",
            });

            // Et le banc voit-il quelque chose ? Avec d'autres dés, le même combat doit s'écarter.
            var controle = await RejouerAsync(JournalCombats.Magasin!, solo, unchecked((int)0x5EED));
            resultats.Add(new ResultatRejeu
            {
                Combat = solo,
                Genre = "contrôle : autre graine",
                Verdict = "ÉCART VU, comme il se doit",
                Identique = !controle.Identique,
                Lignes = controle.Lignes,
                Actions = controle.Actions,
                Gagnant = controle.Gagnant,
                Ecart = controle.Identique ? "Avec une autre graine, le combat n'a pas changé : le banc ne voit rien." : "",
            });
            return resultats;
        }

        /// <summary>
        /// Un combat par boss de donjon, à un joueur solide contre le boss : c'est là qu'il y a le
        /// plus d'effets différents, et donc le plus de chances d'attraper un effet qui ne passe
        /// pas par le dé du combat.
        /// </summary>
        public static async Task<List<ResultatRejeu>> AutotestBossAsync()
        {
            var boss = new SortedSet<int>();
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection(Astresang.Launcher.Paths.WorldConnectionString))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT Bosses FROM Dungeons WHERE Bosses IS NOT NULL AND Bosses <> ''";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(r.GetString(0), @"\d+"))
                    {
                        boss.Add(int.Parse(m.Value));
                    }
                }
            }

            var resultats = new List<ResultatRejeu>();
            foreach (int b in boss)
            {
                long n = await JouerUnEssaiAsync(new[] { (b, 1) }, null, duel: false, abandon: false, annuler: false);
                if (n == 0) continue;
                var r = await RejouerAsync(JournalCombats.Magasin!, n);
                resultats.Add(new ResultatRejeu
                {
                    Combat = r.Combat, Genre = $"boss {b}", Identique = r.Identique, Lignes = r.Lignes, Actions = r.Actions,
                    Gagnant = r.Gagnant, Ecart = r.Ecart, LigneEcart = r.LigneEcart, Attendu = r.Attendu, Obtenu = r.Obtenu,
                });
            }
            return resultats;
        }

        /// <summary>
        /// Les combats à vagues des quêtes (étape D1a-35), chacun monté avec sa vague 1 et ses vagues
        /// comptées, joué par un joueur d'essai solide jusqu'à l'arrivée de la dernière vague (ou
        /// la fin du combat, 2 000 tours au plus), puis rejoué. Le genre dit combien de vagues sont arrivées.
        /// </summary>
        /// <remarks>
        /// <paramref name="auBout"/> (D1a-35b) : joué jusqu'à la fin du combat par le joueur des donjons,
        /// pour trier sans le jeu ce qui se gagne et ce qui bloque ; <paramref name="seule"/> : une seule quête.
        /// </remarks>
        public static async Task<List<ResultatRejeu>> AutotestQuetesAsync(bool auBout = false, int? seule = null)
        {
            var resultats = new List<ResultatRejeu>();
            foreach (var q in Vagues.DesQuetes.Where(c => seule == null || c.Quete == seule))
            {
                var premiere = Vagues.Tirer(q.LesVagues, 1, 1, new Random(q.Quete));
                // Sur la carte du combat quand elle est connue ; jamais sur celle d'un donjon à vagues
                // (la carte par défaut du banc en est une), qui donnerait ses vagues au rejeu.
                long? carte = q.Carte != 0 && Vagues.DeLaCarte(q.Carte) == null ? q.Carte : null;
                long n = premiere.Count == 0 ? 0
                    : await JouerUnEssaiAsync(premiere, carte, duel: false, abandon: false, annuler: false,
                                              vagues: q.LesVagues, solide: true, auBout: auBout);
                string genre = $"quête {q.Quete} {q.Id}, {_vaguesVenues}/{q.LesVagues.Liste.Count} vagues" + (auBout ? $" : {_fin}" : "");
                if (auBout) Console.Error.WriteLine(genre);
                if (auBout && n != 0 && _fin.StartsWith("PAS GAGNÉ"))
                {
                    resultats.Add(new ResultatRejeu { Combat = n, Genre = genre, Identique = true, Verdict = "pas rejoué" });
                    continue;
                }
                if (n == 0)
                {
                    resultats.Add(new ResultatRejeu { Genre = $"quête {q.Quete} {q.Id}", Ecart = "pas monté : aucun monstre connu" });
                    continue;
                }
                var r = await RejouerAsync(JournalCombats.Magasin!, n);
                resultats.Add(new ResultatRejeu
                {
                    Combat = r.Combat, Genre = genre, Identique = r.Identique, Lignes = r.Lignes, Actions = r.Actions,
                    Gagnant = r.Gagnant, Ecart = r.Ecart, LigneEcart = r.LigneEcart, Attendu = r.Attendu, Obtenu = r.Obtenu,
                });
            }
            return resultats;
        }

        /// <summary>
        /// Les donjons à vagues (étape D1a-33), chacun monté dans sa salle avec sa vague 1, joué par un
        /// joueur d'essai solide qui évite ce qui est invulnérable, jusqu'à la fin du combat
        /// (ronde <see cref="RondesDUnDonjon"/> au plus), puis rejoué s'il est gagné. Le genre dit s'il
        /// l'est, combien de vagues sont arrivées, et qui reste debout sinon.
        /// </summary>
        public static async Task<List<ResultatRejeu>> AutotestDonjonsAsync(int? seul = null)
        {
            var resultats = new List<ResultatRejeu>();
            foreach (var (carte, d) in Vagues.ParCarte.Where(p => seul == null || p.Value.Id == seul).OrderBy(p => p.Value.Id))
            {
                var premiere = Vagues.Tirer(d, 1, 1, new Random(d.Id));
                long n = premiere.Count == 0 ? 0
                    : await JouerUnEssaiAsync(premiere, carte, duel: false, abandon: false, annuler: false,
                                              vagues: d, solide: true, auBout: true);
                string genre = $"donjon {d.Id} {d.Nom}, {_vaguesVenues}/{d.Liste.Count} vagues : {_fin}";
                Console.Error.WriteLine(genre);
                if (n == 0)
                {
                    resultats.Add(new ResultatRejeu { Genre = $"donjon {d.Id} {d.Nom}", Ecart = "pas monté : aucun monstre connu" });
                    continue;
                }
                // Un combat qui n'a pas pu finir n'a rien de plus à montrer, et il coûte cher à rejouer.
                if (_fin.StartsWith("PAS GAGNÉ"))
                {
                    resultats.Add(new ResultatRejeu { Combat = n, Genre = genre, Identique = true, Verdict = "pas rejoué" });
                    continue;
                }
                var r = await RejouerAsync(JournalCombats.Magasin!, n);
                resultats.Add(new ResultatRejeu
                {
                    Combat = r.Combat, Genre = genre, Identique = r.Identique, Lignes = r.Lignes, Actions = r.Actions,
                    Gagnant = r.Gagnant, Ecart = r.Ecart, LigneEcart = r.LigneEcart, Attendu = r.Attendu, Obtenu = r.Obtenu,
                });
            }
            return resultats;
        }

        /// <summary>
        /// Chaque salle de combat d'un donjon du parcours (étape D1a-38), avec son vrai groupe pour un
        /// joueur seul, jouée jusqu'au bout par le joueur des donjons. Le genre dit si elle se gagne et
        /// qui reste debout sinon : un boss qu'une mécanique rend impossible se voit ici en une seconde.
        /// </summary>
        public static async Task<List<ResultatRejeu>> AutotestSallesAsync(int? seul = null)
        {
            var resultats = new List<ResultatRejeu>();
            int[] lot = seul != null ? new[] { seul.Value } : new[] { 47, 48, 138, 13, 25, 32, 33, 142, 6, 72, 37, 4, 126, 139, 22, 31, 104, 141, 73, 84, 99, 103, 106, 107, 109, 114, 117, 118, 119, 120, 121, 135, 136, 140 };
            foreach (int id in lot)
            {
                var donjon = DungeonManager.Get(id);
                if (donjon == null) continue;
                for (int i = 0; i < donjon.Rooms.Count; i++)
                {
                    long salle = donjon.Rooms[i];
                    var groupe = MobSpawnManager.RecomposeDungeonRoom(salle);
                    if (groupe == null)
                    {
                        resultats.Add(new ResultatRejeu { Genre = $"donjon {id} salle {i + 1} ({salle})", Ecart = "aucun groupe" });
                        continue;
                    }
                    var monstres = MobSpawnManager.MembersFor(groupe, 1)
                        .Select(m => (m.Monster!.Id, m.GradeIndex)).ToList(); // 0-based, comme Componer (D1a-40 : le +1 jouait chaque salle un grade trop haut)
                    long n = await JouerUnEssaiAsync(monstres, salle, duel: false, abandon: false, annuler: false,
                                                     solide: true, auBout: true);
                    string genre = $"donjon {id} {donjon.Name} salle {i + 1}/{donjon.Rooms.Count} ({salle}), "
                                 + $"{string.Join('+', monstres.Select(m => m.Id))} : {_fin}";
                    Console.Error.WriteLine(genre);
                    resultats.Add(new ResultatRejeu { Combat = n, Genre = genre, Identique = true, Verdict = "pas rejoué" });
                }
            }
            return resultats;
        }

        /// <summary>Au-delà de cette ronde, un donjon est tenu pour impossible à finir : quelque chose ne se débloque jamais.</summary>
        private const int RondesDUnDonjon = 60;

        private static int _essais;

        /// <summary>Comment a fini le dernier essai jusqu'au bout : la ronde, et qui reste debout.</summary>
        private static string _fin = "";

        /// <summary>Si le camp des joueurs (bleu) avait encore quelqu'un debout à la fin du dernier essai (D1b-19).</summary>
        private static bool _azulDebout;

        /// <summary>Ce qu'a fait l'abandon du dernier essai à plusieurs (D1b-07).</summary>
        private static string _depart = "";

        /// <summary>Combien de vagues le dernier essai à vagues a vu arriver, la 1 comprise.</summary>
        private static int _vaguesVenues;

        private static async Task<long> JouerUnEssaiAsync(IReadOnlyList<(int, int)> monstres, long? surLaCarte,
                                                          bool duel, bool abandon, bool annuler, Vagues.Donjon? vagues = null,
                                                          bool solide = false, bool auBout = false, int joueurs = 1,
                                                          Func<FightInstance, Fighter>? percepteur = null, int defenseurs = 0,
                                                          ManoeuvreMonstre? manoeuvre = null, int? graine = null,
                                                          ResultatBalayage? balayage = null)
        {
            long carte = surLaCarte ?? 143138823;
            long id = 900000 + ++_essais;
            var combat = new FightInstance(id, carte, MapManager.ResolveArenaMapId(carte));
            if (duel) combat.Reglas = FightRules.Desafio;
            if (percepteur != null) combat.Reglas = FightRules.Percepteur;
            combat.GeneratePlacementCells(MapManager.GetFightWalkable(combat.ArenaMapId)?.ToList() ?? new List<int>());
            combat.AddPlayer(auBout ? JoueurDeDonjon(id * 10 + 1) : solide ? JoueurSolide(id * 10 + 1) : JoueurDEssai(id * 10 + 1));
            if (duel) combat.AddOpponent(JoueurDEssai(id * 10 + 2));
            // Les autres joueurs d'un combat à plusieurs (D1b-07), du même camp.
            for (int j = 2; j <= joueurs; j++) combat.AddPlayer(auBout ? JoueurDeDonjon(id * 10 + j) : solide ? JoueurSolide(id * 10 + j) : JoueurDEssai(id * 10 + j));
            if (manoeuvre is { Sort: > 0 })
            {
                foreach (var joueur in combat.Azul)
                {
                    if (!joueur.SpellIds.Contains(manoeuvre.Sort)) joueur.SpellIds.Add(manoeuvre.Sort);
                    joueur.SpellGrades[manoeuvre.Sort] = manoeuvre.Grade;
                }
            }

            long suivant = -1;
            // L'attaque d'un percepteur (étape D1b-19) : le percepteur d'abord, puis ses défenseurs.
            if (percepteur != null)
            {
                combat.AddMonster(percepteur(combat));
                suivant = combat.SiguienteIdDeInvocado();
                for (int j = 1; j <= defenseurs; j++) combat.AddOpponent(JoueurDEssai(id * 10 + 4 + j));
            }
            var groupe = monstres.Count == 0 ? null : MobSpawnManager.ComposeOffMap(monstres);
            if (monstres.Count > 0 && groupe == null) return 0;
            if (groupe != null)
            {
                foreach (var m in groupe.Members)
                {
                    int cell = combat.RedPlacementCells[combat.Rojo.Count % combat.RedPlacementCells.Count];
                    combat.AddMonster(FightHandler.BuildMonsterFighter(m, suivant--, cell));
                }
            }
            // Aide d'essai (D1b-159, --etat-joueur) : les joueurs du banc commencent avec ces états, tout le combat.
            // D1b-236 : plus celui que la manœuvre du boss demande (l'état que le donjon donne au joueur).
            var etatsDuJoueur = manoeuvre is { EtatJoueur: > 0 } ? EtatsDuJoueur.Append(manoeuvre.EtatJoueur).ToList() : EtatsDuJoueur;
            foreach (var joueur in combat.Azul.Where(f => !f.IsMonster))
                foreach (int etat in etatsDuJoueur)
                    joueur.Buffs.Poner(new Buff
                    {
                        EffectId = Astresang.World.Combat.EffectSupport.AddState, Estado = etat,
                        CaducaEnRonda = -1, Dispellable = 3, Quien = joueur.Id, EmpiezaEnRonda = 1, MaxStacks = -1,
                    }, combat.SiguienteEmbrujo);
            foreach (var joueur in combat.Azul.Where(f => !f.IsMonster))
                foreach (int etat in etatsDuJoueur) joueur.Buffs.PonerEstado(etat);
            // D1b-309 : le joueur qui doit s'écarter d'un boss a la fuite d'un personnage (un dixième de son agilité,
            // comme celle des monstres) ; à 0, le moindre monstre collé lui prenait tous ses PM.
            if (AdesRegles(manoeuvre))
                foreach (var joueur in combat.Azul.Where(f => !f.IsMonster))
                {
                    joueur.Otras[Astresang.World.Fights.Placaje.Huida] = joueur.Agility / 10;
                    // D1b-309d : le joueur qui retire des PA a le retrait de 1 000 de sagesse (un dixième) ; à 0,
                    // l'esquive PA d'un Cascasaure (35) lui faisait rater neuf retraits sur dix.
                    if (manoeuvre!.RetraitPA > 0) joueur.Otras[EffectEngine.RetiraPA] = 100;
                }
            var plan = vagues ?? (surLaCarte != null ? Vagues.DeLaCarte(carte) : null);
            var enCours = plan != null ? Vagues.Commencer(id, plan, 1) : null;
            FightHandler.AlEmpezarLasVagues(combat);
            _vaguesVenues = 1;
            combat.StartFight();

            var places = new List<Place>();
            bool fini = false;
            var boss = balayage != null ? combat.Rojo.FirstOrDefault() : null;
            bool aPorteEtat56 = false;
            void ObserverEtat56()
            {
                if (boss == null || !boss.IsAlive || balayage == null) return;
                if (boss.Buffs.TieneEstado(Vagues.EtatInvulnerable)) aPorteEtat56 = true;
                else if (aPorteEtat56) balayage.RondeEtat56Leve ??= combat.RoundNumber;
            }
            Action<FightInstance, bool> aLaFin = (f, _) => { if (f == combat) { fini = true; Lacher(places); } };
            Action<FightInstance> aLAnnulation = f => { if (f == combat) { fini = true; Lacher(places); } };
            string coup = "";
            Action<FightInstance, PerdidaDeVida> aLaPerte = (f, p) =>
            {
                if (f == combat && f.Buscar(p.Quien) is { IsMonster: false, IsAlive: false })
                    coup = $", tué par {f.Buscar(p.Autor)?.MonsterId} (sort {p.Hechizo}, effet {p.Efecto})";
            };
            FightEvents.Acaba += aLaFin;
            FightEvents.Anula += aLAnnulation;
            FightEvents.PierdeVida += aLaPerte;
            try
            {
                foreach (var f in combat.Todos.Where(f => !f.IsMonster)) places.Add(await Place.AsseoirAsync(f, combat));
                FightHandler.RejeuInstaller(combat);
                await PasifsEtConduitesAsync(combat, places, graine);
                ObserverEtat56();
                FightEvents.AvisarEmpieza(combat);
                long numero = JournalCombats.NumeroDe(combat);

                var hasard = new Random(graine ?? unchecked((int)numero));
                int tours = 0, aVide = 0;
                string bloque = "";
                while (!fini && (auBout ? combat.RoundNumber <= RondesDUnDonjon : tours < (solide ? 2000 : 40)))
                {
                    ObserverEtat56();
                    if ((NAvancePlus(combat) ?? (aVide > PassesAVide ? EtatDuCombat(combat) : null)) is { } etat)
                    {
                        bloque = $", BLOQUÉ ({etat})";
                        break;
                    }
                    aVide++;
                    if (combat.FinPendiente != 0)
                    {
                        await DansLaPlaceDe(places, null, () => FightHandler.RejeuFinirSiPendienteAsync(combat));
                        continue;
                    }
                    if (combat.TurnAwaitingConfirmation)
                    {
                        await DansLaPlaceDe(places, null, () => FightHandler.ConfirmAsync(SessionContext.Current.Stream!));
                        continue;
                    }

                    tours++;
                    aVide = 0;
                    var joue = combat.CurrentFighter!;
                    if (annuler && combat.RoundNumber >= 3)
                    {
                        await FightHandler.AnularPorElStaffAsync(combat);
                        break;
                    }
                    if (abandon && joueurs > 1)
                    {
                        // À plusieurs, un seul abandonne, le dernier assis, et une seule fois : les
                        // autres continuent le combat sans lui (D1b-07).
                        abandon = false;
                        long partant = places[^1].Personnage;
                        await DansLaPlaceDe(places, partant, () => FightHandler.AbandonAsync(SessionContext.Current.Stream!));
                        _depart = combat.EstaDentro(partant) ? "LE JOUEUR N'EST PAS PARTI" : "parti seul, ronde " + combat.RoundNumber;
                        continue;
                    }
                    if (abandon && combat.RoundNumber >= 3)
                    {
                        await DansLaPlaceDe(places, joue.Id, () => FightHandler.AbandonAsync(SessionContext.Current.Stream!));
                        continue;
                    }
                    if (manoeuvre != null && boss is { IsAlive: true } && !joue.IsMonster
                        && await JouerLaManoeuvreAsync(combat, joue, boss, manoeuvre, places))
                    {
                        ObserverEtat56();
                        if (boss.Buffs.TieneEstado(Vagues.EtatInvulnerable) || SpellStates.KeepsFromDealingDamage(joue))
                        {
                            if (combat.CurrentFighter == joue && combat.FinPendiente == 0 && !combat.TurnAwaitingConfirmation)
                                await DansLaPlaceDe(places, joue.Id, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
                            continue;
                        }
                    }
                    if (AdesRegles(manoeuvre) && !joue.IsMonster)
                    {
                        if (combat.CurrentFighter == joue && combat.FinPendiente == 0 && !combat.TurnAwaitingConfirmation)
                            await JouerUnTourAvecReglesAsync(combat, joue, boss, places, manoeuvre!);
                    }
                    else if (combat.CurrentFighter == joue && combat.FinPendiente == 0 && !combat.TurnAwaitingConfirmation)
                        await JouerUnTourDEssaiAsync(combat, joue, places, hasard, manoeuvre?.Geste == "telefrag",
                            manoeuvre?.Epargner, manoeuvre?.Geste == "contact");
                    if (enCours != null) _vaguesVenues = Math.Max(_vaguesVenues, enCours.Prochaine - 1);
                    // Le joueur solide ne meurt pas : une fois la dernière vague arrivée, l'essai a
                    // montré ce qu'il devait montrer.
                    if (solide && !auBout && enCours != null && enCours.Finie) break;
                }
                if (enCours != null) _vaguesVenues = Math.Max(_vaguesVenues, enCours.Prochaine - 1);
                _azulDebout = combat.SigueVivo(FightInstance.Azules);
                _fin = (Gagne(combat) ? "gagné" : "PAS GAGNÉ") + $" à la ronde {combat.RoundNumber}" + bloque +
                       coup + (combat.SigueVivo(FightInstance.Rojos)
                           ? ", debout : " + string.Join(", ", combat.Rojo.Where(f => f.IsAlive).Take(6)
                                 .Select(f => $"{f.MonsterId} {f.CurrentHP}/{f.MaxHP} [{string.Join(' ', f.Buffs.Estados)}]"))
                           : "");
                if (balayage != null && DossierDesJournaux != null)
                    EcrireTrace(numero, $"{boss?.MonsterId}-victoire.txt");
                return numero;
            }
            finally
            {
                FightEvents.Acaba -= aLaFin;
                FightEvents.Anula -= aLAnnulation;
                FightEvents.PierdeVida -= aLaPerte;
                combat.CancelTurnTimer();
                FightHandler.RejeuRetirer(combat);
                Lacher(places);
                foreach (var p in places) p.Dispose();
            }
        }

        /// <summary>
        /// Si l'essai est gagné, comme le journal le dit : les bleus debout, plus un rouge. Ne regarder que les
        /// monstres appelait « gagné » un joueur mort avec le dernier (Solar ; D1b-120, point 0.1).
        /// </summary>
        internal static bool Gagne(FightInstance combat)
            => combat.SigueVivo(FightInstance.Azules) && !combat.SigueVivo(FightInstance.Rojos);

        /// <summary>Pourquoi l'essai ne peut plus avancer, ou null (D1b-120, point 0.2).</summary>
        internal static string? NAvancePlus(FightInstance combat)
            => combat.State == FightState.Ongoing || combat.FinPendiente != 0 ? null : EtatDuCombat(combat);

        /// <summary>Tant de confirmations ou d'attentes de suite sans un tour joué : la boucle tourne à vide.</summary>
        private const int PassesAVide = 10_000;

        /// <summary>Où en est un combat qui n'avance plus, en clair.</summary>
        private static string EtatDuCombat(FightInstance combat)
            => $"état {combat.State}, ronde {combat.RoundNumber}, au tour de {combat.CurrentFighter?.Id}, " +
               $"rouges debout {string.Join(' ', combat.Rojo.Where(f => f.IsAlive).Select(f => $"{f.Id}:{f.MonsterId}"))}";

        /// <summary>
        /// Ce que le vrai départ d'un combat fait avant sa photo : les passifs et le sort de comportement
        /// de chaque monstre (étape D1a-29b). Sans ça, un essai du banc jouait des boss sans leurs
        /// mécaniques : Solar n'avait jamais son état de phase, donc aucun sort, et les lignes armées
        /// par le comportement ne partaient pas. Par réflexion : FightHandler n'a pas de porte pour ça.
        /// </summary>
        private static async Task PasifsEtConduitesAsync(FightInstance combat, List<Place> places, int? graine = null)
        {
            if (graine is int semilla) combat.Dado = new DadoDeCombate(semilla);
            var cascade = typeof(FightHandler).GetMethod("CascadaDePasivosAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            await DansLaPlaceDe(places, null, () =>
                (Task)cascade.Invoke(null, new object[] { SessionContext.Current.Stream!, combat })!);

            // Un dé neuf juste avant la photo, comme StartFightAsync : ce qui précède y est déjà, et
            // sinon le rejeu reprendrait à zéro un dé que la cascade a entamé.
            combat.Dado = graine is int releve ? new DadoDeCombate(releve) : DadoDeCombate.Nuevo();
        }

        /// <summary>Un tour de joueur simulé : il s'approche de l'ennemi le plus proche et tire tant qu'il peut.</summary>
        private static async Task JouerUnTourDEssaiAsync(FightInstance combat, Fighter joue, List<Place> places,
            Random hasard, bool corrigerVisee = false, int[]? epargner = null, bool auContact = false)
        {
            // D1b-186 : les monstres que le geste du boss demande de laisser en vie (les totems de Darkli
            // Moon, dont l'aura retire à Moon 200 % de résistance dans leur élément) ne sont pas visés.
            bool Visable(Fighter f) => f.IsAlive && (epargner == null || !epargner.Contains(f.MonsterId));
            // Le Supervizœuf (étape D1a-67) : invulnérable tant que 4 Zœufs n'ont pas explosé contre
            // lui (guide). Tant qu'il l'est, le joueur se tient contre lui (les Kabombz qui le frappent
            // pondent leurs Zœufs à côté) et n'achève que les Zœufs à 2 cases de lui ; il ne tue rien
            // d'autre : un Zœuf meurt avec son Kabombz. Vulnérable, le joueur reprend son jeu.
            var superviseur = combat.Enemigos(joue.Id).FirstOrDefault(f => f.IsAlive && f.MonsterId == Supervizoeuf
                                                                       && f.Buffs.TieneEstado(Vagues.EtatInvulnerable));
            Fighter? Cible() => superviseur != null
                ? combat.Enemigos(joue.Id).Where(f => f.IsAlive && OeufsDuSupervizoeuf.Contains(f.MonsterId)
                        && Astresang.World.Maps.MapGeometry.Distance(f.CellId, superviseur.CellId) <= PresDuSupervizoeuf)
                    .OrderBy(f => Astresang.World.Maps.MapGeometry.Distance(f.CellId, superviseur.CellId)).FirstOrDefault()
                : combat.Enemigos(joue.Id).Where(Visable)
                    .OrderBy(f => f.Buffs.TieneEstado(Vagues.EtatInvulnerable) ? 1 : 0)
                    .ThenBy(f => Astresang.World.Maps.MapGeometry.Distance(joue.CellId, f.CellId)).FirstOrDefault();

            var cible = Cible();
            // Celle qui rend pacifiste au contact : le guide dit de rester hors de sa portée.
            var aFuir = combat.Enemigos(joue.Id).FirstOrDefault(f => f.IsAlive && f.MonsterId == MonstreAFuir);
            if (aFuir != null && joue.CurrentMP > 0)
            {
                var chemin = FightHandler.RejeuCaseLoinDe(combat, joue, aFuir.CellId);
                if (chemin.Count > 1)
                {
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
                }
            }
            else if ((superviseur ?? cible) != null && joue.CurrentMP > 0)
            {
                var chemin = FightHandler.RejeuCaseVers(combat, joue, (superviseur ?? cible)!.CellId, hasard);
                if (chemin.Count > 1)
                {
                    await DansLaPlaceDe(places, joue.Id, () =>
                        FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
                }
            }

            bool quatreElements = joue.SpellIds.Contains(SortsDesQuatreElements[0]);
            int lancers = quatreElements ? SortsDesQuatreElements.Length * 2 : 4;
            for (int i = 0; i < lancers && joue.IsAlive && combat.CurrentFighter == joue; i++)
            {
                cible = Cible();
                if (cible == null || joue.SpellIds.Count == 0) break;
                // D1b-186 : le geste « contact » frappe toujours au corps à corps (le Tanukui San recule de
                // deux cases quand on le frappe au contact, et sort ainsi de son aura qui le rend invulnérable).
                if (auContact && joue.CurrentMP > 0
                    && Astresang.World.Maps.MapGeometry.Distance(joue.CellId, cible.CellId) > 1)
                    await MarcherPourLaManoeuvreAsync(combat, joue, places,
                        Astresang.World.Maps.MapGeometry.GetNeighbors(cible.CellId), null);
                int cell = corrigerVisee ? CorrigerLaVisee(combat, joue, cible.CellId) : cible.CellId;
                if (cell < 0) break;
                int sort = joue.SpellIds[hasard.Next(joue.SpellIds.Count)];
                if (quatreElements) sort = SortsDesQuatreElements[i % SortsDesQuatreElements.Length];
                await DansLaPlaceDe(places, joue.Id, () =>
                    FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(cell, sort)));
                if (combat.FinPendiente != 0) return;
            }

            if (combat.CurrentFighter == joue && combat.FinPendiente == 0 && !combat.TurnAwaitingConfirmation)
            {
                await DansLaPlaceDe(places, joue.Id, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
            }
        }

        private static Fighter JoueurDEssai(long id) => new Fighter
        {
            Id = id, Name = "Essai" + id, Level = 100, Initiative = 1000 - (int)(id % 10),
            MaxHP = 4000, CurrentHP = 4000, MaxAP = 8, CurrentAP = 8, MaxMP = 4, CurrentMP = 4,
            Intelligence = 100, Agility = 100, Strength = 100, Chance = 100,
            SpellIds = { 161, 163, 164 },
            SpellGrades = { [161] = 3, [163] = 3, [164] = 3 },
        };

        /// <summary>
        /// Le joueur d'essai des combats de quête : assez solide pour tenir et vider chaque vague,
        /// pour que toutes arrivent (comme le personnage renforcé des essais en jeu de D1a-31).
        /// </summary>
        private static Fighter JoueurSolide(long id)
        {
            var f = JoueurDEssai(id);
            f.Level = 200;
            f.MaxHP = f.CurrentHP = 3_000_000;
            f.Strength = f.Intelligence = f.Agility = f.Chance = 6000;
            f.MaxAP = f.CurrentAP = 12;
            f.MaxMP = f.CurrentMP = 6;
            return f;
        }

        /// <summary>Ilyzaelle : sa Lance de l'effroi rend pacifiste jusqu'à 4 cases.</summary>
        private const int MonstreAFuir = 4967;

        /// <summary>
        /// Le Supervizœuf et ses Zœufs (de Balebz, Kamikabz, Quadrabz, Toubibz) : un Zœuf achevé à
        /// <see cref="PresDuSupervizoeuf"/> cases de lui au plus lui pose un « Zœuf'd » (étape D1a-67).
        /// </summary>
        private const int Supervizoeuf = 8052, PresDuSupervizoeuf = 2;
        private static readonly int[] OeufsDuSupervizoeuf = { 8053, 8054, 8055, 8056 };

        /// <summary>Deux sorts de dégâts sans limite de lancers ni ligne de vue : de 1 à 8 cases, et de 6 à 63.</summary>
        private const int SortDePres = 623, SortDeLoin = 31594;

        /// <summary>
        /// Un sort de dégâts par élément, à toute portée, sans limite de lancers ni ligne de vue (terre,
        /// air, feu, eau). Le Pataugerme du Ventre de la Baleine ne meurt que frappé dans les quatre à
        /// chaque tour (étape D1a-39). D1b-186 : et un sort neutre (11219 grade 2, une cible), car la bière
        /// des tonneaux du Gourlo (938) ne lui retire que sa résistance neutre de 200 %.
        /// </summary>
        private static readonly int[] SortsDesQuatreElements = { 23665, 21948, 15880, 24908, 11219 };

        /// <summary>
        /// Le joueur d'essai des donjons à vagues (D1a-33) : le joueur solide, avec des sorts qui
        /// existent dans la base et qui frappent, pour que le combat puisse se gagner.
        /// </summary>
        /// <summary>
        /// Aide d'essai (D1b-159) : des états que les joueurs du banc portent dès le début (<c>--etat-joueur n</c>).
        /// Pour l'Autel de 165 : 6158, l'état que la Déchireuse cherche pour ne pas tuer d'un coup et se faire
        /// délocker (30919 grade 4) ; sans lui, le joueur du banc, qui ne sait pas se cacher, meurt ronde 2.
        /// </summary>
        public static List<int> EtatsDuJoueur { get; } = new();

        private static Fighter JoueurDeDonjon(long id)
        {
            var f = JoueurSolide(id);
            f.SpellIds.Clear();
            f.SpellGrades.Clear();
            f.SpellIds.AddRange(SortsDesQuatreElements);
            f.SpellGrades[23665] = 3;
            f.SpellGrades[21948] = 1;
            f.SpellGrades[15880] = 2;
            f.SpellGrades[24908] = 1;
            f.SpellGrades[11219] = 2;
            f.MaxHP = f.CurrentHP = 30_000_000;
            // Assez fort pour finir avant les morts à retardement (Lévitrof, Mort en sursis, Étourderie
            // mortelle) et assez de PA pour jouer malgré les retraits : ce banc prouve que le combat
            // peut se finir, pas qu'il est équilibré.
            f.Strength = f.Intelligence = f.Agility = f.Chance = 60000;
            f.MaxAP = f.CurrentAP = 40;
            f.MaxMP = f.CurrentMP = 12;
            return f;
        }

        // ─── Ce que le client aurait envoyé ─────────────────────────────────────

        /// <summary>Un jrw : la carte et le chemin, chaque case pour un coin.</summary>
        internal static byte[] TrameDeMarche(long carte, IEnumerable<int> chemin)
        {
            using var paquet = new MemoryStream();
            using (var o = new CodedOutputStream(paquet, leaveOpen: true))
            {
                foreach (int c in chemin) o.WriteInt64(c);
            }
            using var corps = new MemoryStream();
            using (var o = new CodedOutputStream(corps, leaveOpen: true))
            {
                o.WriteTag(1, WireFormat.WireType.Varint);
                o.WriteInt64(carte);
                o.WriteTag(2, WireFormat.WireType.LengthDelimited);
                o.WriteBytes(ByteString.CopyFrom(paquet.ToArray()));
            }
            return NetworkEnvelope.BuildGameNodePacket(Op.Uri(Op.Jrw), corps.ToArray());
        }

        /// <summary>Un jwh : la case et le sort.</summary>
        internal static byte[] TrameDeSort(int cell, int sort)
        {
            using var corps = new MemoryStream();
            using (var o = new CodedOutputStream(corps, leaveOpen: true))
            {
                o.WriteTag(1, WireFormat.WireType.Varint);
                o.WriteInt32(cell);
                o.WriteTag(4, WireFormat.WireType.Varint);
                o.WriteInt32(sort);
            }
            return NetworkEnvelope.BuildGameNodePacket(Op.Uri(Op.Jwh), corps.ToArray());
        }

        // ─── La comparaison ─────────────────────────────────────────────────────

        /// <summary>Remplit le résultat : tout pareil, ou la première ligne qui diffère.</summary>
        internal static void Comparer(IReadOnlyList<Evenement> original, IReadOnlyList<Evenement> rejoue, ResultatRejeu r,
                                      int depuis = 0)
        {
            int n = Math.Min(original.Count, rejoue.Count);
            for (int i = depuis; i < n; i++)
            {
                var a = original[i];
                var b = rejoue[i];
                if (a.Genre == b.Genre && a.Qui == b.Qui && a.Ronde == b.Ronde && a.Donnees == b.Donnees) continue;

                if (r.Ecart.Length == 0) r.Ecart = $"Première différence à la ligne {i} (ronde {a.Ronde}).";
                r.LigneEcart = i;
                r.Attendu = Texte(a);
                r.Obtenu = Texte(b);
                r.Identique = false;
                return;
            }

            if (original.Count != rejoue.Count)
            {
                if (r.Ecart.Length == 0) r.Ecart = $"L'original a {original.Count} lignes, le rejeu {rejoue.Count}.";
                r.LigneEcart = n;
                r.Attendu = n < original.Count ? Texte(original[n]) : "(rien)";
                r.Obtenu = n < rejoue.Count ? Texte(rejoue[n]) : "(rien)";
                r.Identique = false;
                return;
            }

            r.Identique = r.Ecart.Length == 0;
        }

        private static string Texte(Evenement e)
        {
            string d = e.Donnees.Length > 600 ? e.Donnees.Substring(0, 600) + "…" : e.Donnees;
            return $"ronde {e.Ronde}, {e.Genre}, qui {e.Qui} : {d}";
        }

        // ─── Une place : un joueur sans client ──────────────────────────────────

        /// <summary>
        /// Une session comme celle d'un joueur connecté, avec un vrai socket (le moteur écrit dans un
        /// NetworkStream) dont un fil jette tout ce qui arrive de l'autre côté.
        /// </summary>
        private sealed class Place : IDisposable
        {
            private readonly TcpClient _serveur, _client;
            private bool _assis = true;

            private Place(TcpClient serveur, TcpClient client, GameSession session, FightInstance combat)
            {
                _serveur = serveur;
                _client = client;
                Session = session;
                Combat = combat;
            }

            public GameSession Session { get; }
            public FightInstance Combat { get; }
            public long Personnage => Session.State.CharacterId;

            public static async Task<Place> AsseoirAsync(Fighter f, FightInstance combat)
            {
                var ecoute = new TcpListener(IPAddress.Loopback, 0);
                ecoute.Start();
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
                var serveur = await ecoute.AcceptTcpClientAsync();
                ecoute.Stop();

                _ = client.GetStream().CopyToAsync(Stream.Null);

                var session = new GameSession(serveur.GetStream());
                var etat = session.State;
                etat.CharacterId = f.Id;
                etat.CharacterName = f.Name ?? "";
                etat.CharacterLevel = f.Level;
                etat.MapId = combat.MapId;
                etat.CellId = f.CellId;
                etat.RoleplayMapId = combat.RoleplayMapId;
                etat.IsInFight = true;
                etat.FightId = combat.FightId;
                SessionRegistry.Register(session);
                return new Place(serveur, client, session, combat);
            }

            public void Lever()
            {
                if (!_assis) return;
                _assis = false;
                SessionRegistry.Unregister(Session);
            }

            public void Dispose()
            {
                _serveur.Dispose();
                _client.Dispose();
            }
        }
    }
}
