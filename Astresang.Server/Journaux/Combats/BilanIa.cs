using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Astresang.World.Maps;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>Ce qu'un monstre a fait d'un essai, lu dans le journal du combat.</summary>
    public sealed class BilanMonstre
    {
        public int Monstre { get; set; }
        public string Nom { get; set; } = "";
        public string Essai { get; set; } = "";
        public long Combat { get; set; }
        public int Niveau { get; set; }
        public int PaMax { get; set; }
        public int PmMax { get; set; }
        public int Tours { get; set; }

        /// <summary>Tours sans sort ni marche, alors qu'il avait de quoi payer un de ses sorts.</summary>
        public int ToursSansRien { get; set; }

        /// <summary>Tours sans aucun sort.</summary>
        public int ToursSansSort { get; set; }

        /// <summary>Le plus de sorts lancés en un tour (le tope du moteur est à 20).</summary>
        public int SortsParTourMax { get; set; }

        /// <summary>Sorts offensifs lancés ; 0 sur tout l'essai, c'est un monstre qui ne frappe pas.</summary>
        public int CoupsLances { get; set; }

        /// <summary>Coups qui n'ont rien changé à personne (ni vie, ni bouclier), par sort.</summary>
        public Dictionary<int, int> CoupsSansEffet { get; set; } = new();

        /// <summary>La vie perdue par les monstres pendant ses tours : le joueur de l'essai ne frappe pas.</summary>
        public int VieDesSiensPerdue { get; set; }
        public int MortsDesSiens { get; set; }

        /// <summary>Le plus de vie enlevée au joueur en un de ses tours, et par combien de coups : un sort qui se relance tout seul se voit ici.</summary>
        public int PireTourContreLeJoueur { get; set; }
        public int PV_JoueurFin { get; set; }

        /// <summary>La distance au joueur au premier et au dernier tour.</summary>
        public int DistanceDebut { get; set; }
        public int DistanceFin { get; set; }

        public Dictionary<int, int> Lances { get; set; } = new();

        /// <summary>Ses sorts jamais lancés, avec leur sorte (coup, armé, mécanique…).</summary>
        public Dictionary<int, string> JamaisLances { get; set; } = new();

        /// <summary>Ses sorts que la tactique ne voit pas du tout : pas de données.</summary>
        public List<int> SansDonnees { get; set; } = new();

        /// <summary>
        /// Ses sorts que les données du client ne connaissent pas du tout (aucun niveau de sort) : la fiche
        /// du monstre les nomme, aucun combat ne peut les lancer, ce n'est pas au moteur (étape D1b-233o :
        /// le 460 du monstre 397, le 14059 du 2452). Notés à part, ils ne font plus un « sort-sans-donnees ».
        /// </summary>
        public List<int> AbsentsDesDonnees { get; set; } = new();
        public string Erreur { get; set; } = "";
    }

    public static partial class BancRejeu
    {
        /// <summary>Où écrire le journal de chaque essai du relevé, pour le lire : rien par défaut.</summary>
        public static string? DossierDesJournaux { get; set; }

        /// <summary>
        /// Le relevé des monstres qui jouent mal (étape D1a-29b) : chaque monstre joue contre un joueur
        /// très solide qui ne frappe jamais, pendant un nombre fixe de rondes. Tout ce qu'il ne fait pas
        /// se voit alors : tours perdus, sorts jamais lancés, coups sans effet, et la vie que les
        /// monstres perdent ne peut venir que d'eux-mêmes. Trois essais : le joueur reste loin et ne
        /// bouge pas (« loin ») ; le joueur vient au contact, monstres à mi-vie (« contact ») ; le joueur
        /// vient et frappe, petits coups, sur des monstres à la vie gonflée (« frappe ») : les phases
        /// et les sorts qui attendent un coup reçu ne partent qu'avec lui.
        /// Le dé est fixé par le numéro du monstre, pour comparer deux versions du moteur.
        /// </summary>
        public static async Task<List<BilanMonstre>> BilanIaAsync(IEnumerable<int> monstres, int rondes = 12)
        {
            var bilans = new List<BilanMonstre>();
            foreach (int monstre in monstres)
            {
                // Ce qui plante le programme (une pile qui déborde) ne laisse que ça pour savoir qui.
                Console.Error.WriteLine(monstre);
                foreach (string essai in new[] { "loin", "contact", "frappe" })
                {
                    try
                    {
                        bilans.AddRange(await EssaiIaAsync(monstre, essai, rondes));
                    }
                    catch (Exception ex)
                    {
                        bilans.Add(new BilanMonstre { Monstre = monstre, Essai = essai, Erreur = ex.ToString() });
                    }
                }
            }
            return bilans;
        }

        /// <summary>
        /// L'essai du Supervizœuf (D1a-25) : quatre Zœufs posés contre lui, le joueur les achève. La
        /// mécanique du guide doit le rendre vulnérable au quatrième, et sa phase 2 doit partir (double,
        /// bouclier, bébés qui le rejoignent). Rend ce que le moteur en a fait, en clair.
        /// </summary>
        public static async Task<List<string>> EssaiZoeufsAsync(int rondes = 8)
        {
            var dit = new List<string>();
            const int Boss = 8052, Zoeuf = 8054, Vulnerable = 6275, Invulnerable = 56;
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (Boss, 5), (Zoeuf, 5), (Zoeuf, 5), (Zoeuf, 5), (Zoeuf, 5) });
            if (groupe == null) { dit.Add("groupe impossible à composer"); return dit; }

            long carte = 143138823, id = 900000 + ++_essais;
            var combat = new FightInstance(id, carte, MapManager.ResolveArenaMapId(carte));
            var suelo = MapManager.GetFightWalkable(combat.ArenaMapId)?.ToList() ?? new List<int>();
            combat.GeneratePlacementCells(suelo);
            var joueur = JoueurSolide(id * 10 + 1);
            joueur.Range = 60;
            joueur.MaxAP = joueur.CurrentAP = 60;
            joueur.Strength = joueur.Intelligence = joueur.Agility = 60000;
            joueur.SpellIds.Clear();
            joueur.SpellIds.Add(SortDeLoin);
            combat.AddPlayer(joueur);

            long suivant = -1;
            Fighter? boss = null;
            foreach (var m in groupe.Members)
            {
                int cell = combat.RedPlacementCells[combat.Rojo.Count % combat.RedPlacementCells.Count];
                var f = FightHandler.BuildMonsterFighter(m, suivant--, cell);
                if (f.MonsterId == Boss) boss = f;
                combat.AddMonster(f);
            }
            if (boss == null) { dit.Add("pas de boss"); return dit; }
            // Contre lui : les cases qui l'entourent au plus près, tout le reste du plateau étant libre.
            boss.CellId = suelo.OrderBy(c => MapGeometry.Distance(c, suelo[suelo.Count / 2])).First();
            var pres = suelo.Where(c => c != boss.CellId).OrderBy(c => MapGeometry.Distance(c, boss.CellId)).ToList();
            int n = 0;
            foreach (var z in combat.Rojo.Where(f => f.MonsterId == Zoeuf)) z.CellId = pres[n++];
            joueur.CellId = pres[pres.Count - 1];
            combat.StartFight();

            var places = new List<Place>();
            bool fini = false;
            Action<FightInstance, bool> aLaFin = (f, _) => { if (f == combat) { fini = true; Lacher(places); } };
            Action<FightInstance> aLAnnulation = f => { if (f == combat) { fini = true; Lacher(places); } };
            FightEvents.Acaba += aLaFin;
            FightEvents.Anula += aLAnnulation;
            try
            {
                places.Add(await Place.AsseoirAsync(joueur, combat));
                FightHandler.RejeuInstaller(combat);
                combat.Dado = new DadoDeCombate(Boss);
                await PasifsEtConduitesAsync(combat, places);
                // Posés et non invoqués : ils reçoivent à la main ce qu'une invocation hérite.
                foreach (var z in combat.Rojo.Where(f => f.MonsterId == Zoeuf)) z.Buffs.PonerEstado(combat.SaisonDeOsavora);
                FightEvents.AvisarEmpieza(combat);

                string Etat() => $"ronde {combat.RoundNumber} : boss {boss.CurrentHP}/{boss.MaxHP}, invulnérable {boss.Buffs.TieneEstado(Invulnerable)}, phase 2 {boss.Buffs.TieneEstado(Vulnerable)}, " +
                                $"Zœuf'd {string.Join("/", new[] { 6276, 6277, 6278, 6279 }.Where(boss.Buffs.TieneEstado))}, saisons {string.Join("/", new[] { 6245, 6246, 6247, 6306 }.Where(boss.Buffs.TieneEstado))}, " +
                                $"Zœufs {combat.Rojo.Count(f => f.MonsterId == Zoeuf && f.IsAlive)}, combattants {combat.Rojo.Count(f => f.IsAlive)}";
                dit.Add(Etat());

                int gardeFou = rondes * 200;
                while (!fini && combat.RoundNumber <= rondes && gardeFou-- > 0)
                {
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
                    var joue = combat.CurrentFighter!;
                    if (joue.IsMonster && !joue.EsInvocado) break;
                    foreach (var z in combat.Rojo.Where(f => f.MonsterId == Zoeuf && f.IsAlive && !f.EsIlusion).ToList())
                    {
                        if (combat.CurrentFighter != joue || combat.FinPendiente != 0) break;
                        joue.CurrentAP = joue.MaxAP;
                        int cell = z.CellId;
                        await DansLaPlaceDe(places, joue.Id, () =>
                            FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(cell, SortDeLoin)));
                        dit.Add($"coup sur le Zœuf {z.Id} (case {cell}) : vivant {z.IsAlive} ; " + Etat());
                    }
                    if (combat.CurrentFighter == joue && combat.FinPendiente == 0 && !combat.TurnAwaitingConfirmation)
                    {
                        dit.Add(Etat());
                        await DansLaPlaceDe(places, joue.Id, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
                    }
                }
                dit.Add("fin : " + Etat() + $", fini {fini}, joueur {joueur.CurrentHP}");
            }
            finally
            {
                FightEvents.Acaba -= aLaFin;
                FightEvents.Anula -= aLAnnulation;
                combat.CancelTurnTimer();
                FightHandler.RejeuRetirer(combat);
                Lacher(places);
                foreach (var p in places) p.Dispose();
            }
            return dit;
        }

        /// <summary>Tous les monstres qui ont au moins un sort.</summary>
        public static List<int> TousLesMonstres()
        {
            var ids = new List<int>();
            using var c = new Microsoft.Data.Sqlite.SqliteConnection(Astresang.Launcher.Paths.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id FROM MonsterTemplates ORDER BY Id";
            using var r = q.ExecuteReader();
            while (r.Read()) ids.Add(r.GetInt32(0));
            return ids;
        }

        /// <summary>Les boss de donjon, ceux de l'auto-test.</summary>
        public static List<int> LesBoss()
        {
            var boss = new SortedSet<int>();
            using var c = new Microsoft.Data.Sqlite.SqliteConnection(Astresang.Launcher.Paths.WorldConnectionString);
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
            return boss.ToList();
        }

        private static async Task<List<BilanMonstre>> EssaiIaAsync(int monstre, string essai, int rondes, int? gradeDemande = null)
        {
            bool contact = essai != "loin", frappe = essai == "frappe";
            MobSpawnManager.MobGroup? groupe = null;
            // Hors balayage, le bilan historique choisit le grade supérieur.
            foreach (int grade in gradeDemande is int demande ? new[] { demande } : new[] { 5, 4, 3, 2, 1 })
            {
                groupe = MobSpawnManager.ComposeOffMap(new[] { (monstre, grade) });
                if (groupe != null) break;
            }
            if (groupe == null) return new List<BilanMonstre>();

            long carte = 143138823;
            long id = 900000 + ++_essais;
            var combat = new FightInstance(id, carte, MapManager.ResolveArenaMapId(carte));
            combat.GeneratePlacementCells(MapManager.GetFightWalkable(combat.ArenaMapId)?.ToList() ?? new List<int>());
            var joueur = JoueurSolide(id * 10 + 1);
            if (frappe)
            {
                joueur.Strength = joueur.Intelligence = joueur.Agility = 100;
                // D1b-308 : les sorts du joueur d'essai (161, 163, 164) n'existent pas dans la world.db du client
                // 3.6.10.11 (aucune ligne SpellLevels) : il « frappait » sans jamais rien enlever, et un monstre qui
                // ne s'éveille qu'une fois touché (Zarbivores : Alertado sur VE) restait sans rien faire. Un vrai
                // sort de dégâts de près, au grade le plus bas : il frappe, peu.
                joueur.SpellIds.Clear();
                joueur.SpellGrades.Clear();
                joueur.SpellIds.Add(SortDePres);
                joueur.SpellGrades[SortDePres] = 1;
            }
            combat.AddPlayer(joueur);

            long suivant = -1;
            foreach (var m in groupe.Members)
            {
                int cell = combat.RedPlacementCells[combat.Rojo.Count % combat.RedPlacementCells.Count];
                var f = FightHandler.BuildMonsterFighter(m, suivant--, cell);
                if (frappe) f.MaxHP = f.CurrentHP = Math.Max(f.MaxHP, 40_000);
                else if (contact) f.CurrentHP = Math.Max(1, f.MaxHP / 2);
                combat.AddMonster(f);
            }
            combat.StartFight();

            var places = new List<Place>();
            bool fini = false;
            Action<FightInstance, bool> aLaFin = (f, _) => { if (f == combat) { fini = true; Lacher(places); } };
            Action<FightInstance> aLAnnulation = f => { if (f == combat) { fini = true; Lacher(places); } };
            FightEvents.Acaba += aLaFin;
            FightEvents.Anula += aLAnnulation;
            long numero;
            try
            {
                places.Add(await Place.AsseoirAsync(joueur, combat));
                FightHandler.RejeuInstaller(combat);
                await PasifsEtConduitesAsync(combat, places);
                combat.Dado = new DadoDeCombate(monstre);
                FightEvents.AvisarEmpieza(combat);
                numero = JournalCombats.NumeroDe(combat);

                var hasard = new Random(monstre);
                int gardeFou = rondes * 200;
                while (!fini && combat.RoundNumber <= rondes && gardeFou-- > 0)
                {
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

                    var joue = combat.CurrentFighter!;
                    if (joue.IsMonster && !joue.EsInvocado) break; // Le moteur attend, sur un monstre : ça ne devrait pas arriver.
                    if (contact && joue.CurrentMP > 0)
                    {
                        var cible = combat.Enemigos(joue.Id).Where(f => f.IsAlive)
                            .OrderBy(f => MapGeometry.Distance(joue.CellId, f.CellId)).FirstOrDefault();
                        if (cible != null && MapGeometry.Distance(joue.CellId, cible.CellId) > 1)
                        {
                            var chemin = FightHandler.RejeuCaseVers(combat, joue, cible.CellId, hasard);
                            if (chemin.Count > 1)
                            {
                                await DansLaPlaceDe(places, joue.Id, () =>
                                    FightHandler.WalkAsync(SessionContext.Current.Stream!, TrameDeMarche(combat.MapId, chemin)));
                            }
                        }
                    }
                    for (int i = 0; frappe && i < 2 && joue.IsAlive && combat.CurrentFighter == joue && combat.FinPendiente == 0; i++)
                    {
                        var cible = combat.Enemigos(joue.Id).Where(f => f.IsAlive)
                            .OrderBy(f => MapGeometry.Distance(joue.CellId, f.CellId)).FirstOrDefault();
                        if (cible == null || joue.SpellIds.Count == 0) break;
                        int cell = cible.CellId, sort = joue.SpellIds[hasard.Next(joue.SpellIds.Count)];
                        await DansLaPlaceDe(places, joue.Id, () =>
                            FightHandler.CastAsync(SessionContext.Current.Stream!, TrameDeSort(cell, sort)));
                    }
                    if (combat.CurrentFighter == joue && combat.FinPendiente == 0 && !combat.TurnAwaitingConfirmation)
                    {
                        await DansLaPlaceDe(places, joue.Id, () => FightHandler.PassTurnAsync(SessionContext.Current.Stream!));
                    }
                }
            }
            finally
            {
                FightEvents.Acaba -= aLaFin;
                FightEvents.Anula -= aLAnnulation;
                combat.CancelTurnTimer();
                FightHandler.RejeuRetirer(combat);
                Lacher(places);
                foreach (var p in places) p.Dispose();
            }

            return LireLeJournal(combat, numero, essai, joueur, gradeDemande.HasValue ? -1 : null);
        }

        /// <summary>Ce que le journal dit de chaque monstre : ses tours, ses sorts, et ce qu'ils ont changé.</summary>
        private static List<BilanMonstre> LireLeJournal(FightInstance combat, long numero, string essai, Fighter joueur,
            long? principal = null)
        {
            var lignes = JournalCombats.Magasin!.Journal(numero);
            if (DossierDesJournaux != null)
            {
                int monstre = combat.Todos.Concat(combat.Muertos).First(f => f.IsMonster).MonsterId;
                EcrireTrace(numero, $"{monstre}-{essai}.txt");
            }
            var fiches = combat.Todos.Concat(combat.Muertos).GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First());
            var parMonstre = new Dictionary<int, BilanMonstre>();
            int caseJoueur = joueur.CasillaAlEmpezarCombate;
            if (caseJoueur < 0) caseJoueur = joueur.CellId;

            BilanMonstre? Bilan(long qui)
            {
                if (principal.HasValue && qui != principal.Value) return null;
                if (!fiches.TryGetValue(qui, out var f) || !f.IsMonster) return null;
                if (parMonstre.TryGetValue(f.MonsterId, out var b)) return b;
                b = new BilanMonstre
                {
                    Monstre = f.MonsterId, Nom = f.Name ?? "", Essai = essai, Combat = numero, Niveau = f.Level,
                    PaMax = f.MaxAP, PmMax = f.MaxMP, DistanceDebut = -1,
                };
                parMonstre[f.MonsterId] = b;
                return b;
            }

            var tactiques = new Dictionary<int, List<MonsterTactics.Spell>>();
            List<MonsterTactics.Spell> Tactique(Fighter f)
            {
                if (!tactiques.TryGetValue(f.MonsterId, out var t)) tactiques[f.MonsterId] = t = FightHandler.TacticsOf(f);
                return t;
            }

            long dansSonTour = 0;
            int sorts = 0, marches = 0, contreLeJoueur = 0;
            for (int i = 0; i < lignes.Count; i++)
            {
                var l = lignes[i];
                var bilan = l.Qui != 0 ? Bilan(l.Qui) : null;
                using var document = JsonDocument.Parse(l.Donnees);
                var d = document.RootElement;
                switch (l.Genre)
                {
                    case "tour":
                        dansSonTour = bilan != null ? l.Qui : 0;
                        sorts = marches = contreLeJoueur = 0;
                        if (l.Qui == joueur.Id) caseJoueur = d.GetProperty("case").GetInt32();
                        if (bilan != null)
                        {
                            bilan.Tours++;
                            int ici = d.GetProperty("case").GetInt32();
                            int distance = MapGeometry.Distance(ici, caseJoueur);
                            if (bilan.DistanceDebut < 0) bilan.DistanceDebut = distance;
                            bilan.DistanceFin = distance;
                        }
                        break;

                    case "deplacement":
                        if (l.Qui == joueur.Id && d.TryGetProperty("a", out var a)) caseJoueur = a.GetInt32();
                        if (l.Qui == dansSonTour) marches++;
                        break;

                    case "sort":
                        if (l.Qui == dansSonTour) sorts++;
                        if (bilan == null) break;
                        int sort = d.GetProperty("sort").GetInt32();
                        bilan.Lances[sort] = bilan.Lances.GetValueOrDefault(sort) + 1;
                        var fiche = fiches[l.Qui];
                        var tactique = Tactique(fiche).FirstOrDefault(s => s.Id == sort);
                        if (tactique != null && tactique.Offensive)
                        {
                            bilan.CoupsLances++;
                            // Ce que le sort a changé se note juste avant l'action suivante, après ses arrivées.
                            int suite = i + 1;
                            while (suite < lignes.Count && lignes[suite].Genre is "arrivee" or "depart") suite++;
                            bool aChange = suite < lignes.Count && lignes[suite].Genre == "effets" &&
                                           ChangeUneVie(lignes[suite].Donnees);
                            if (!aChange && tactique.Damage > 0)
                                bilan.CoupsSansEffet[sort] = bilan.CoupsSansEffet.GetValueOrDefault(sort) + 1;
                        }
                        break;

                    case "effets":
                        BilanMonstre? acteur = dansSonTour != 0 ? Bilan(dansSonTour) : null;
                        foreach (var c in d.EnumerateArray())
                        {
                            long quiChange = c.GetProperty("id").GetInt64();
                            if (quiChange == joueur.Id && c.TryGetProperty("case", out var cells))
                                caseJoueur = cells[1].GetInt32();
                            if (acteur == null) continue;
                            if (quiChange == joueur.Id && c.TryGetProperty("pv", out var dej))
                            {
                                contreLeJoueur += Math.Max(0, dej[0].GetInt32() - dej[1].GetInt32());
                                acteur.PireTourContreLeJoueur = Math.Max(acteur.PireTourContreLeJoueur, contreLeJoueur);
                            }
                            if (!fiches.TryGetValue(quiChange, out var change) || !change.IsMonster) continue;
                            if (c.TryGetProperty("pv", out var pv))
                                acteur.VieDesSiensPerdue += Math.Max(0, pv[0].GetInt32() - pv[1].GetInt32());
                            if (c.TryGetProperty("mort", out _)) acteur.MortsDesSiens++;
                        }
                        break;

                    case "fin_tour":
                        if (bilan != null && l.Qui == dansSonTour)
                        {
                            bilan.SortsParTourMax = Math.Max(bilan.SortsParTourMax, sorts);
                            if (sorts == 0)
                            {
                                bilan.ToursSansSort++;
                                var f = fiches[l.Qui];
                                int pa = d.GetProperty("pa").GetInt32();
                                if (marches == 0 && Tactique(f).Any(s => s.Cost <= pa)) bilan.ToursSansRien++;
                            }
                        }
                        dansSonTour = 0;
                        break;
                }
            }

            foreach (var b in parMonstre.Values)
            {
                var f = fiches.Values.First(x => x.IsMonster && x.MonsterId == b.Monstre);
                b.PV_JoueurFin = joueur.CurrentHP;
                foreach (var s in Tactique(f))
                {
                    if (!b.Lances.ContainsKey(s.Id)) b.JamaisLances[s.Id] = SorteDe(s, f);
                }
                var vus = Tactique(f).Select(s => s.Id).ToHashSet();
                var (sansDonnees, absents) = TrierLesSortsSansTactique(f.SpellIds, vus, SortConnuDesDonnees);
                b.SansDonnees.AddRange(sansDonnees);
                b.AbsentsDesDonnees.AddRange(absents);
            }
            return parMonstre.Values.ToList();
        }

        /// <summary>
        /// Étape D1b-233o : les sorts d'un monstre que la tactique ne voit pas, en deux : ceux que les données
        /// connaissent (un vrai trou : niveau, grade ou coût illisible) et ceux qu'elles ne connaissent pas du tout.
        /// </summary>
        internal static (List<int> SansDonnees, List<int> Absents) TrierLesSortsSansTactique(
            IEnumerable<int> sorts, ISet<int> vus, Func<int, bool> connu)
        {
            var sansDonnees = new List<int>();
            var absents = new List<int>();
            foreach (int s in sorts)
            {
                if (vus.Contains(s)) continue;
                (connu(s) ? sansDonnees : absents).Add(s);
            }
            return (sansDonnees, absents);
        }

        /// <summary>Si les données ont au moins un niveau de ce sort (table SpellLevels). Vrai si la base ne répond pas : un doute reste un KO.</summary>
        internal static bool SortConnuDesDonnees(int sort)
        {
            try
            {
                using var conn = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT 1 FROM SpellLevels WHERE SpellId = $s LIMIT 1;";
                cmd.Parameters.AddWithValue("$s", sort);
                return cmd.ExecuteScalar() != null;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static void EcrireTrace(long numero, string nom)
            => System.IO.File.WriteAllLines(System.IO.Path.Combine(DossierDesJournaux!, nom),
                JournalCombats.Magasin!.Journal(numero).Where(l => l.Genre != "debut")
                    .Select(l => $"{l.Ronde} {l.Genre} {l.Qui} {l.Donnees}"));

        private static bool ChangeUneVie(string effets)
        {
            using var document = JsonDocument.Parse(effets);
            foreach (var c in document.RootElement.EnumerateArray())
            {
                if (c.TryGetProperty("pv", out _) || c.TryGetProperty("bouclier", out _) || c.TryGetProperty("mort", out _)) return true;
            }
            return false;
        }

        /// <summary>Pourquoi un sort peut ne jamais partir : ce qu'il est aux yeux de la tactique.</summary>
        private static string SorteDe(MonsterTactics.Spell s, Fighter f)
        {
            string sorte = s.Cost > f.MaxAP ? "trop cher"
                         : !SpellCriteria.Allows(f, s.Id, s.Grade) ? "condition"
                         : f.Recarga.TryGetValue(s.Id, out int attente) && attente > 0 ? "recharge"
                         : s.Armed ? "armé"
                         : s.Damage > 0 ? "coup"
                         : s.Removal > 0 ? "retrait"
                         : s.Summons ? "invocation"
                         : s.Heal > 0 ? "soin"
                         : s.Buff > 0 ? "bonus"
                         : s.Utility > 0 ? "mécanique"
                         : "rien à peser";
            return $"{sorte} ({s.Cost} PA, portée {s.MinRange}-{s.MaxRange})";
        }
    }
}
