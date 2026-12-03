using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// Les enclos (étape D1b-293, refonte de l'élevage 3.5) : six enclos par personnage, ouverts selon le métier d'éleveur,
    /// six jauges remplies par les objets d'élevage (type 326), deux actives au plus, qui se vident tick après tick dans les
    /// montures de l'enclos (sérénité, endurance, maturité, amour, XP).
    /// </summary>
    internal static class ServiceEnclos
    {
        /// <summary>Le métier d'éleveur (compétences 423 à 428 « ouvrir l'enclos »).</summary>
        public const int MetierEleveur = 79;

        private static readonly ConcurrentDictionary<long, int> Ouverts = new();
        private static readonly ConcurrentDictionary<(long, int), DateTime> DernierJournal = new();
        private static readonly object Verrou = new();
        private static Timer? _minuterie;
        private static int _demarre;

        /// <summary>Pour les tests : l'heure (millisecondes depuis 1970, UTC).</summary>
        internal static Func<long> Maintenant { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>Pour les tests : le niveau d'éleveur sans base de personnages.</summary>
        internal static Func<long, int>? NiveauForce { get; set; }

        internal static void Demarrer()
        {
            if (Interlocked.Exchange(ref _demarre, 1) != 0) return;
            var r = ReglagesEnclos.Actuelles();
            var pas = TimeSpan.FromSeconds(Math.Max(1, r.TickSecondes));
            _minuterie = new Timer(_ => Tick(), null, pas, pas);
            Console.WriteLine($"[Montures] Enclos prêts : tick de {r.TickSecondes} s, {r.Places} places, {r.ActivesMax} jauges actives au plus.");
        }

        // ── Ouvrir ─────────────────────────────────────────────────────────────────────────────────

        /// <summary>L'enclos ouvert par le personnage dans la fenêtre d'élevage (1 s'il n'en a ouvert aucun).</summary>
        internal static int Ouvert(long perso) => Ouverts.TryGetValue(perso, out int n) ? n : 1;

        internal static void Fermer(long perso) => Ouverts.TryRemove(perso, out _);

        /// <summary>Le niveau d'éleveur du personnage (métier 79), 1 s'il ne l'a pas.</summary>
        internal static int NiveauEleveur(long perso)
        {
            if (NiveauForce != null) return NiveauForce(perso);
            try
            {
                using var c = MagasinMontures.Ouvrir();
                var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT Experience FROM CharacterJobs WHERE CharacterId = $p AND JobId = $j;";
                cmd.Parameters.AddWithValue("$p", perso);
                cmd.Parameters.AddWithValue("$j", MetierEleveur);
                return cmd.ExecuteScalar() is long xp ? JobExperience.LevelOf(xp) : 1;
            }
            catch { return 1; }
        }

        /// <summary>Les six enclos : ouverts ou non pour ce personnage.</summary>
        internal static SortedDictionary<int, bool> Accessibles(long perso)
        {
            var r = ReglagesEnclos.Actuelles();
            int niveau = NiveauEleveur(perso);
            var d = new SortedDictionary<int, bool>();
            foreach (var e in DonneesEnclos.Actuelles.Enclos) d[e.Id] = r.Accessible(e.Id, niveau);
            return d;
        }

        /// <summary>Ouvre un enclos dans la fenêtre : il devient celui où vont les montures déplacées.</summary>
        internal static (EtatEnclos? Etat, List<Monture> Montures, RefusEnclos Refus) Ouvrir(long perso, int numero)
        {
            if (DonneesEnclos.Actuelles.EnclosDe(numero) == null) return (null, new(), RefusEnclos.Inconnu);
            if (!ReglagesEnclos.Actuelles().Accessible(numero, NiveauEleveur(perso))) return (null, new(), RefusEnclos.Ferme);
            Ouverts[perso] = numero;
            var a = AJour(perso, numero);
            Console.WriteLine($"[Montures] Enclos {numero} ouvert par le personnage {perso} : jauges {Jauges(a.Enclos)}, " +
                              $"actives {string.Join("+", a.Enclos.Actives)}, {a.Montures.Count} monture(s).");
            return (a.Enclos, a.Montures, RefusEnclos.Aucun);
        }

        internal static string Jauges(EtatEnclos e) => string.Join(" ", e.Valeurs.Select((v, i) => $"{i + 1}={v}"));

        // ── Le temps ──────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// L'enclos remis à l'heure : les ticks écoulés depuis le dernier compté sont joués (montures et jauges écrites).
        /// Sans jauge active, l'horloge avance sans rien jouer.
        /// </summary>
        internal static ReglesEnclos.Avancee AJour(long perso, int numero)
        {
            lock (Verrou)
            {
                var r = ReglagesEnclos.Actuelles();
                long maintenant = Maintenant();
                var e = MagasinEnclos.Lire(perso, numero);
                var montures = MagasinMontures.DeLEnclos(perso, numero);
                long pas = Math.Max(1, r.TickSecondes) * 1000L;
                bool compte = e.Actives.Count > 0 && e.DernierTick > 0 && maintenant > e.DernierTick;
                long ticks = compte ? r.TicksEntre(e.DernierTick, maintenant) : 0;
                var a = ReglesEnclos.Avancer(e, montures, ticks);
                // Les ticks entiers écoulés sont consommés (même au-delà du rattrapage) ; sans jauge active, l'horloge suit.
                long dernier = compte ? e.DernierTick + (maintenant - e.DernierTick) / pas * pas : maintenant;
                var apres = a.Enclos with { DernierTick = dernier };
                if (a.AChange) MagasinEnclos.EcrireAvancee(apres, a.Montures);
                else if (apres.DernierTick != e.DernierTick) MagasinEnclos.Ecrire(apres);
                if (a.AChange) Journal(perso, numero, a, ticks);
                return a with { Enclos = apres };
            }
        }

        private static void Journal(long perso, int numero, ReglesEnclos.Avancee a, long ticks)
        {
            var cle = (perso, numero);
            var now = DateTime.UtcNow;
            if (ticks <= 1 && DernierJournal.TryGetValue(cle, out var d) && (now - d).TotalSeconds < 60) return;
            DernierJournal[cle] = now;
            string donne = string.Join(", ", a.Donne.Select((v, i) => (v, i)).Where(x => x.v > 0).Select(x => $"jauge {x.i + 1} −{x.v}"));
            string mont = string.Join(" ; ", a.Montures.Select(m => $"n° {m.Id} sér {m.Serenite} end {m.Endurance} mat {m.Maturite} am {m.Amour} niv {m.Niveau} xp {m.Xp}"));
            Console.WriteLine($"[Montures] Enclos {numero} du personnage {perso} : {a.Ticks} tick(s), {donne} → jauges {Jauges(a.Enclos)} ; {mont}.");
        }

        /// <summary>Le tick du serveur : chaque enclos qui a une jauge active avance ; la fenêtre ouverte est rafraîchie.</summary>
        internal static void Tick()
        {
            List<(long Personnage, int Numero)> actifs;
            try { actifs = MagasinEnclos.Actifs(); }
            catch (Exception e) { Console.WriteLine($"[Montures] Tick des enclos impossible : {e.Message}"); return; }
            foreach (var (perso, numero) in actifs)
            {
                try
                {
                    var a = AJour(perso, numero);
                    if (a.AChange && Ouverts.TryGetValue(perso, out int ouvert) && ouvert == numero)
                        _ = PousserAsync(perso, a.Enclos, a.Montures);
                }
                catch (Exception e) { Console.WriteLine($"[Montures] Enclos {numero} du personnage {perso} : tick impossible ({e.Message})."); }
            }
        }

        /// <summary>La fenêtre de l'enclos rafraîchie chez le joueur (<c>hua</c> : jauges, jauges actives, montures).</summary>
        internal static async Task PousserAsync(long perso, EtatEnclos e, List<Monture> montures)
        {
            var s = SessionRegistry.FindByCharacter(perso);
            if (s == null) return;
            try { await s.SendAsync(ConnectionProtocol.Push(EnclosHandler.OpInfo, EnclosHandler.Info(e, montures).Build())); }
            catch (Exception x) { Console.WriteLine($"[Montures] Enclos {e.Numero} non rafraîchi chez {perso} : {x.Message}"); }
        }

        // ── Jauges actives ────────────────────────────────────────────────────────────────────────

        internal static (EtatEnclos Etat, RefusEnclos Refus) Activer(long perso, int numero, int jauge, bool activer)
        {
            lock (Verrou)
            {
                var a = AJour(perso, numero);
                var e = a.Enclos;
                var r = ReglagesEnclos.Actuelles();
                RefusEnclos refus;
                if (activer)
                {
                    refus = r.PeutActiver(e, jauge);
                    if (refus == RefusEnclos.Aucun) e = e with { Actives = e.Actives.Append(jauge).ToList(), DernierTick = Maintenant() };
                }
                else
                {
                    refus = e.Actives.Contains(jauge) ? RefusEnclos.Aucun : RefusEnclos.PasActive;
                    if (refus == RefusEnclos.Aucun) e = e with { Actives = e.Actives.Where(x => x != jauge).ToList() };
                }
                if (refus == RefusEnclos.Aucun)
                {
                    MagasinEnclos.Ecrire(e);
                    Console.WriteLine($"[Montures] Enclos {numero} du personnage {perso} : jauge {jauge} {(activer ? "activée" : "désactivée")}, actives {string.Join("+", e.Actives)}.");
                }
                else Console.WriteLine($"[Montures] Enclos {numero} du personnage {perso} : jauge {jauge} non {(activer ? "activée" : "désactivée")} ({refus}).");
                return (e, refus);
            }
        }

        // ── Objets d'élevage (extraits) ──────────────────────────────────────────────────────────

        /// <summary>Le résultat d'un remplissage : l'enclos, les objets pris (uid → quantité), le refus, et les montures.</summary>
        internal sealed record ResultatRemplir(EtatEnclos Etat, Dictionary<long, int> Utilises, RefusEnclos Refus, List<Monture> Montures);

        /// <summary>
        /// Des objets d'élevage du sac (uid → quantité) versés dans les jauges de l'enclos ouvert. <paramref name="simuler"/> :
        /// rien n'est pris ni écrit (fenêtre de remplissage). Sinon les objets quittent le sac (et le jeu le voit).
        /// </summary>
        internal static async Task<ResultatRemplir> RemplirAsync(GameSession session, int numero, IReadOnlyDictionary<long, int> demande, bool simuler)
        {
            long perso = session.State.CharacterId;
            var objets = new List<(long Uid, int Gid, int Quantite)>();
            foreach (var (uid, quantite) in demande)
            {
                var o = Equipment.ByUid(uid) ?? Equipment.All.Where(x => x.Template == uid && !Equipment.IsWorn(x.Position)).OrderBy(x => x.Uid).FirstOrDefault();
                if (o == null || Equipment.IsWorn(o.Position) || quantite <= 0) continue;
                objets.Add((o.Uid, o.Template, Math.Min(quantite, o.Quantity)));
            }
            ReglesEnclos.Remplissage rem;
            List<Monture> montures;
            lock (Verrou)
            {
                var a = AJour(perso, numero);
                montures = a.Montures;
                rem = ReglesEnclos.Remplir(a.Enclos, objets);
                if (objets.Count == 0) rem = rem with { Refus = RefusEnclos.PasAssez };
                if (simuler || rem.Utilises.Count == 0) return new(rem.Enclos, rem.Utilises, rem.Refus, montures);
                foreach (var (uid, n) in rem.Utilises.ToList())
                {
                    if (!DatabaseManager.DestroyCharacterItem(perso, uid, n)) { rem.Utilises.Remove(uid); continue; }
                    Equipment.Remove(uid, n);
                }
                if (rem.Utilises.Count == 0) return new(a.Enclos, rem.Utilises, RefusEnclos.PasAssez, montures);
                // Seuls les objets vraiment pris comptent.
                var pris = objets.Where(o => rem.Utilises.ContainsKey(o.Uid)).Select(o => (o.Uid, o.Gid, rem.Utilises[o.Uid])).ToList();
                rem = ReglesEnclos.Remplir(a.Enclos, pris);
                var etat = rem.Enclos.Actives.Count > 0 && rem.Enclos.DernierTick <= 0 ? rem.Enclos with { DernierTick = Maintenant() } : rem.Enclos;
                MagasinEnclos.Ecrire(etat);
                rem = rem with { Enclos = etat };
            }
            await Task.CompletedTask;
            Console.WriteLine($"[Montures] Enclos {numero} du personnage {perso} : objets d'élevage versés " +
                              string.Join(", ", rem.Utilises.Select(kv => $"{objets.First(o => o.Uid == kv.Key).Gid}×{kv.Value}")) +
                              $" → jauges {Jauges(rem.Enclos)}.");
            return new(rem.Enclos, rem.Utilises, RefusEnclos.Aucun, montures);
        }

        // ── Montures qui entrent ou sortent ──────────────────────────────────────────────────────

        /// <summary>L'enclos peut-il prendre une monture de plus ? (remis à l'heure d'abord, pour ne pas donner le passé à la nouvelle).</summary>
        internal static RefusEnclos PeutRecevoir(long perso, int numero)
        {
            if (DonneesEnclos.Actuelles.EnclosDe(numero) == null) return RefusEnclos.Inconnu;
            var r = ReglagesEnclos.Actuelles();
            if (!r.Accessible(numero, NiveauEleveur(perso))) return RefusEnclos.Ferme;
            var a = AJour(perso, numero);
            return a.Montures.Count >= r.Places ? RefusEnclos.Pleine : RefusEnclos.Aucun;
        }

        /// <summary>Une monture va quitter un enclos : ce qu'elle y a gagné jusqu'ici est d'abord compté.</summary>
        internal static Monture? AvantDeSortir(Monture m)
        {
            if (m.Lieu != LieuMonture.Enclos) return m;
            try
            {
                AJour(m.Personnage, m.Enclos ?? 1);
                return MagasinMontures.Lire(m.Id);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Montures] Enclos {m.Enclos ?? 1} : monture n° {m.Id} non remise à l'heure ({e.Message}).");
                return m;
            }
        }

        /// <summary>L'état d'un enclos en texte (commande <c>.enclos</c>).</summary>
        internal static string Texte(long perso, string? langue, int numero)
        {
            var acc = Accessibles(perso);
            if (!acc.TryGetValue(numero, out bool ouvert)) return TextesMontures.Get(langue, "enclos.inconnu", numero);
            if (!ouvert) return TextesMontures.Get(langue, "enclos.ferme", numero, DonneesEnclos.Actuelles.EnclosDe(numero)!.NiveauMetier);
            var a = AJour(perso, numero);
            string jauges = string.Join(", ", DonneesEnclos.Toutes.Select(j =>
                TextesMontures.Get(langue, "jauge." + j) + " " + a.Enclos.Valeur(j).ToString("N0", Fr) + (a.Enclos.Actives.Contains(j) ? " *" : "")));
            var lignes = a.Montures.Select(m => TextesMontures.Get(langue, "enclos.monture", m.Id, m.Nom ?? "", m.Niveau, m.Serenite, m.Endurance, m.Maturite, m.Amour));
            return TextesMontures.Get(langue, "enclos.titre", numero, a.Montures.Count, ReglagesEnclos.Actuelles().Places) + "\n" + jauges +
                   (a.Montures.Count > 0 ? "\n" + string.Join("\n", lignes) : "");
        }

        private static readonly System.Globalization.CultureInfo Fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
    }
}
