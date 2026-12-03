using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Managers
{
    /// <summary>Ce qu'un passage de sauvegarde a fait : écrits hors combat, écrits en combat (sur leur carte d'avant), sautés occupés, en erreur.</summary>
    public sealed record BilanSauvegarde(int Sauves, int EnCombat, int Occupes, int Erreurs, long Millisecondes);

    /// <summary>
    /// Les micro-sauvegardes du jeu en ligne (étape D1b-03, décisions 8.3 et S9.26) : toutes les
    /// <c>sauvegardes.micro_minutes</c> minutes (5 par défaut, réglable dans le panel, 0 = jamais), la
    /// ligne de chaque personnage connecté est réécrite depuis la mémoire du serveur. Un plantage, une
    /// coupure de courant ou un serveur tué ne coûtent donc jamais plus que ce délai.
    /// </summary>
    /// <remarks>
    /// <para>Presque tout est déjà écrit au moment où il change (déplacements, combats, objets, quêtes…) :
    /// ceci est le filet qui rattrape le reste (la vie qui remonte avec le temps, tout chemin qui
    /// oublierait d'écrire). Il passe par la routine unique <see cref="DatabaseManager.SauvegarderPersonnage"/>,
    /// comme la sortie du jeu, le bouton « Sauvegarder » du panel et l'arrêt du serveur.</para>
    /// <para>Un personnage en combat est écrit aussi (étape D1b-123), sur la carte d'où il est parti
    /// (<see cref="DatabaseManager.PositionAEcrire"/>), et tout le monde l'est au lancement d'un combat :
    /// un serveur tué en plein combat annule le combat (il ne vit qu'en mémoire), et le personnage revient
    /// tel qu'il y est entré. Seul celui dont la carte de retour n'est pas encore posée (l'instant de
    /// l'entrée) attend le passage suivant. Chaque personnage est écrit avec le tour de sa session
    /// (<see cref="GameSession.UnoCadaVez"/>), comme le panel : jamais au milieu d'un geste du combat
    /// ou du staff ; une session occupée plus de quelques secondes est reprise au passage suivant.</para>
    /// <para>Démarré par le registre des modules (« MicroSauvegardes », après « Database ») ; une ligne
    /// <c>[Sauvegardes]</c> par passage dans le journal du serveur.</para>
    /// </remarks>
    public sealed class MicroSauvegardes : IDeclareReglages, IFournitModules
    {
        public const string Module = "Sauvegardes";
        public const string Minutes = "sauvegardes.micro_minutes";

        /// <summary>Le réglage est relu à ce rythme : un changement dans le panel compte sans redémarrer.</summary>
        internal static readonly TimeSpan Verification = TimeSpan.FromSeconds(15);

        private static readonly TimeSpan PlazoDelTurno = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan PlazoAlApagar = TimeSpan.FromMilliseconds(500);

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(Minutes, Module,
                "Toutes les combien de minutes le serveur enregistre les personnages connectés (position, vie, kamas, niveau…). " +
                "Un plantage ne fait jamais perdre plus que ce délai. 0 = jamais (déconseillé).", 5, 0, 60);
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("MicroSauvegardes",
                "enregistre les personnages connectés toutes les quelques minutes, et à l'arrêt du serveur (D1b-03)",
                Demarrer) { Apres = new[] { "Database" } };
        }

        private static int _demarre;
        private static int _enCours;
        private static int _ecoute;
        private static Timer? _minuteur;
        private static DateTime _derniereUtc = DateTime.UtcNow;

        /// <summary>Le dernier passage (pour le journal et les essais).</summary>
        public static BilanSauvegarde? Dernier { get; private set; }

        /// <summary>Quand a eu lieu le dernier passage (UTC), ou le démarrage s'il n'y en a pas encore eu.</summary>
        public static DateTime DerniereUtc => _derniereUtc;

        private static void Demarrer()
        {
            if (Interlocked.Exchange(ref _demarre, 1) == 1) return;
            _derniereUtc = DateTime.UtcNow;
            EcouterLesCombats();
            _minuteur = new Timer(_ => Tic(DateTime.UtcNow), null, Verification, Verification);

            // Un arrêt propre (bouton, redémarrage planifié, Ctrl+C) écrit tout le monde une dernière fois.
            // Un serveur tué n'a pas cette chance : c'est ce que les micro-sauvegardes couvrent.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => AlArret();

            long minutes = Intervalle();
            Console.WriteLine(minutes > 0
                ? $"[Sauvegardes] Micro-sauvegardes : les personnages connectés sont enregistrés toutes les {minutes} min."
                : "[Sauvegardes] Micro-sauvegardes coupées (réglage à 0).");
        }

        /// <summary>Le délai réglé, en minutes (0 = coupé). Une valeur illisible vaut le défaut.</summary>
        internal static long Intervalle()
        {
            try { return Math.Clamp(ReglagesServeur.Entier(Minutes), 0, 60); }
            catch { return 5; }
        }

        /// <summary>
        /// Une vérification du minuteur : fait un passage si le délai réglé est écoulé depuis le dernier.
        /// Vrai si un passage a eu lieu.
        /// </summary>
        internal static bool Tic(DateTime maintenantUtc)
        {
            long minutes = Intervalle();
            if (minutes <= 0) return false;
            if (maintenantUtc - _derniereUtc < TimeSpan.FromMinutes(minutes)) return false;
            if (Interlocked.Exchange(ref _enCours, 1) == 1) return false;
            try
            {
                _derniereUtc = maintenantUtc;
                var bilan = SauvegarderLesConnectesAsync(PlazoDelTurno).GetAwaiter().GetResult();
                Dernier = bilan;
                if (bilan.Sauves + bilan.EnCombat + bilan.Occupes + bilan.Erreurs > 0)
                    Console.WriteLine($"[Sauvegardes] Micro-sauvegarde : {Decrire(bilan)}.");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sauvegardes] Micro-sauvegarde ratée : {ex.Message}");
                return false;
            }
            finally { Interlocked.Exchange(ref _enCours, 0); }
        }

        internal static string Decrire(BilanSauvegarde b)
        {
            string texte = $"{b.Sauves} personnage(s) enregistré(s)";
            if (b.EnCombat > 0) texte += $", {b.EnCombat} en combat (enregistré sur sa carte d'avant le combat)";
            if (b.Occupes > 0) texte += $", {b.Occupes} occupé(s) (au prochain passage)";
            if (b.Erreurs > 0) texte += $", {b.Erreurs} en erreur";
            return texte + $", {b.Millisecondes} ms";
        }

        /// <summary>Au lancement d'un combat, chaque joueur est écrit tel qu'il y entre (étape D1b-123).</summary>
        internal static void EcouterLesCombats()
        {
            if (Interlocked.Exchange(ref _ecoute, 1) == 1) return;
            Handlers.FightEvents.Empieza += fight =>
            {
                var joueurs = fight.Todos.Select(f => f.Id).ToList();
                // Le bus demande de rendre la main tout de suite : l'écriture part à part.
                _ = Task.Run(() => SauvegarderAuCombatAsync(joueurs, PlazoDelTurno));
            };
        }

        /// <summary>Écrit ceux de ces combattants qui sont des joueurs connectés ; rend combien.</summary>
        internal static async Task<int> SauvegarderAuCombatAsync(IEnumerable<long> combattants, TimeSpan delaiTour)
        {
            var ids = combattants.ToHashSet();
            int ecrits = 0;
            foreach (var session in SessionRegistry.InWorld().Where(s => ids.Contains(s.CharacterId)))
            {
                if (await EcrireAsync(session, delaiTour) is Ecriture.Sauve or Ecriture.EnCombat) ecrits++;
            }
            if (ecrits > 0)
                Console.WriteLine($"[Sauvegardes] Combat lancé : {ecrits} personnage(s) enregistré(s) tels qu'ils y entrent.");
            return ecrits;
        }

        private enum Ecriture { Rien, Sauve, EnCombat, Occupe, Erreur }

        private static async Task<Ecriture> EcrireAsync(GameSession session, TimeSpan delaiTour)
        {
            if (!await session.UnoCadaVez.WaitAsync(delaiTour)) return Ecriture.Occupe;
            try
            {
                // Revu avec le tour : il a pu sortir du jeu (sa sortie l'a écrit).
                if (!session.IsInWorld) return Ecriture.Rien;
                bool enCombat = session.State.IsInFight;
                // L'instant où le combat se monte : pas encore de carte de retour, rien de sûr à écrire.
                if (enCombat && session.State.RoleplayMapId == 0) return Ecriture.Occupe;
                if (!DatabaseManager.SauvegarderPersonnage(session)) return Ecriture.Rien;
                return enCombat ? Ecriture.EnCombat : Ecriture.Sauve;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sauvegardes] {session.State.CharacterName} ({session.CharacterId}) : {ex.Message}");
                return Ecriture.Erreur;
            }
            finally { session.UnoCadaVez.Release(); }
        }

        /// <summary>
        /// Enregistre tous les personnages connectés, en combat compris, chacun avec le tour de sa session.
        /// C'est aussi ce que fait le bouton « Sauvegarder » du panel.
        /// </summary>
        public static async Task<BilanSauvegarde> SauvegarderLesConnectesAsync(TimeSpan delaiTour)
        {
            var chrono = Stopwatch.StartNew();
            int sauves = 0, enCombat = 0, occupes = 0, erreurs = 0;

            var connectes = SessionRegistry.InWorld();
            // Deux sessions pour un même personnage (une reconnexion pas encore nettoyée) : laquelle est à
            // jour ne se devine pas, chacune écrit déjà ses gestes ; on n'en écrit aucune.
            var doublons = connectes.GroupBy(s => s.CharacterId).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

            foreach (var session in connectes)
            {
                if (doublons.Contains(session.CharacterId)) continue;
                switch (await EcrireAsync(session, delaiTour))
                {
                    case Ecriture.Sauve: sauves++; break;
                    case Ecriture.EnCombat: enCombat++; break;
                    case Ecriture.Occupe: occupes++; break;
                    case Ecriture.Erreur: erreurs++; break;
                }
            }

            return new BilanSauvegarde(sauves, enCombat, occupes, erreurs, chrono.ElapsedMilliseconds);
        }

        /// <summary>La dernière écriture, à l'arrêt propre du serveur : vite, sans attendre une session bloquée.</summary>
        internal static void AlArret()
        {
            try
            {
                var bilan = SauvegarderLesConnectesAsync(PlazoAlApagar).GetAwaiter().GetResult();
                Dernier = bilan;
                if (bilan.Sauves + bilan.EnCombat + bilan.Occupes + bilan.Erreurs > 0)
                    Console.WriteLine($"[Sauvegardes] À l'arrêt : {Decrire(bilan)}.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Sauvegardes] À l'arrêt, sauvegarde ratée : {ex.Message}");
            }
        }

        /// <summary>Pour les tests : repart comme au démarrage, dernier passage « maintenant ».</summary>
        internal static void RemettreAZero(DateTime derniereUtc)
        {
            _derniereUtc = derniereUtc;
            Dernier = null;
        }
    }
}
