using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>
    /// Les ligues du Kolizéum (étape D1b-278) : la cote de chaque personnage, par mode et par saison, bouge à la
    /// fin de chaque combat de Kolizéum. Branché par <see cref="FightEvents.Acaba"/> : FightHandler n'est pas
    /// touché. La fiche se lit par <c>.ligue</c> et, depuis D1b-279, dans la fenêtre du jeu (<c>lty</c>, voir
    /// <see cref="MessageLigue"/>) : à l'ouverture de la fenêtre, au retour du Kolizéum et en fin de combat.
    /// D1b-279 ajoute aussi les saisons et leurs récompenses (<see cref="SaisonsLigues"/>, commande staff
    /// <c>.finsaison</c>) et l'appariement par cote (<see cref="KoliseoQueue"/>, réglé d'ici).
    /// </summary>
    internal sealed class ServiceLigues : IFournitModules, IDeclareCommandes
    {
        private static readonly ConditionalWeakTable<FightInstance, object> GagnesParLeStaff = new();
        private static readonly object Verrou = new();

        private static readonly Lazy<DonneesLigues?> Fichier = new(() =>
        {
            string chemin = Paths.Resolve(DonneesLigues.Fichier);
            return File.Exists(chemin) ? DonneesLigues.Lire(chemin) : null;
        });

        private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Textes = new(() =>
        {
            string fichier = Paths.Resolve("textes_ligues.json");
            return File.Exists(fichier)
                ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(fichier)) ?? new()
                : new();
        });

        internal static DonneesLigues? Donnees => Fichier.Value;

        /// <summary>La base du monde ; remplacée dans les tests.</summary>
        internal static Func<string> Chaine { get; set; } = () => DatabaseManager.WorldConnectionString;

        /// <summary>L'heure ; remplacée dans les tests.</summary>
        internal static Func<DateTime> Maintenant { get; set; } = () => DateTime.UtcNow;

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Ligues", "cotes, ligues et saisons du Kolizéum", Demarrer)
            {
                Apres = ["Database"],
            };
        }

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new(new CommandeCatalogue(".ligue", ".ligue", [".league", ".cote"], CommandHandler.CategorieJoueurs,
                ".ligue", "La fiche de classement du Kolizéum : cote, ligue, rang, victoires et défaites de la saison.", false, ""),
                null, FicheAsync);
            yield return new(new CommandeCatalogue(".finsaison", ".finsaison", [".endseason"], CommandHandler.CategorieJoueurs,
                ".finsaison", "Clôt la saison du Kolizéum en cours : récompense de fin de saison pour chacun, puis nouvelle saison.", true, ""),
                Admin.Socle.DroitsStaff.ProgressionModifier, FinSaisonAsync);
        }

        private static Timer? _horloge;
        private static int _tourne;

        private static void Demarrer()
        {
            var donnees = Donnees ?? throw new FileNotFoundException(DonneesLigues.Fichier);
            using (var connexion = new SqliteConnection(Chaine()))
            {
                connexion.Open();
                MagasinLigues.Initialiser(connexion);
            }
            FightEvents.GanaElStaff -= NoterStaff;
            FightEvents.GanaElStaff += NoterStaff;
            FightEvents.Acaba -= AuFin;
            FightEvents.Acaba += AuFin;
            KoliseoHandler.FicheLigue = EnvoyerFicheAsync;
            WorldEntry.FicheLigue = p => ReglagesServeur.Booleen(ReglagesLigues.Actif) ? FicheDuJeu(p) : null;   // D1b-279b : au login
            KoliseoQueue.Cote = CoteDuMode;
            ReglerFile();
            _horloge?.Dispose();
            _horloge = new Timer(_ => _ = TicAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            var saison = SaisonCourante(donnees);
            Console.WriteLine($"[Ligues] {donnees.Ligues.Count} ligues, {donnees.Saisons.Count} saisons ; " +
                              $"saison {saison?.Id} ({saison?.Nom}).");
        }

        private static void NoterStaff(FightInstance combat, int _) => GagnesParLeStaff.GetValue(combat, _ => new object());

        internal static DonneesLigues.Saison? SaisonCourante(DonneesLigues donnees)
        {
            using var connexion = new SqliteConnection(Chaine());
            connexion.Open();
            MagasinLigues.Initialiser(connexion);
            return SaisonCourante(donnees, connexion);
        }

        internal static DonneesLigues.Saison? SaisonCourante(DonneesLigues donnees, SqliteConnection connexion)
            => SaisonsLigues.Effective(donnees, MagasinLigues.SaisonsCloses(connexion), Maintenant(),
                (int)ReglagesServeur.Entier(ReglagesLigues.DureeSaison), (int)ReglagesServeur.Entier(ReglagesLigues.Saison));

        internal static ParametresRecompense ParametresFin() => new(
            (int)ReglagesServeur.Entier(ReglagesLigues.RecompenseObjet),
            (int)ReglagesServeur.Entier(ReglagesLigues.RecompenseParPalier),
            ReglagesServeur.Booleen(ReglagesLigues.RecompenseOrnement),
            (int)ReglagesServeur.Entier(ReglagesLigues.DureeSaison));

        // ─── Appariement (D1b-279) ───────────────────────────────────────────────────────────────

        /// <summary>Les réglages de l'appariement, recopiés dans la file (à chaque tour d'horloge).</summary>
        private static void ReglerFile()
        {
            KoliseoQueue.EcartDepart = (int)ReglagesServeur.Entier(ReglagesLigues.EcartDepart);
            KoliseoQueue.EcartParMinute = (int)ReglagesServeur.Entier(ReglagesLigues.EcartParMinute);
            KoliseoQueue.AttenteMax = (int)ReglagesServeur.Entier(ReglagesLigues.AttenteMax);
        }

        /// <summary>La cote d'un personnage dans un mode d'arène (indice lsg 0..2 → 1..3 par camp), saison en cours.</summary>
        internal static int CoteDuMode(long personnage, int indiceMode)
        {
            var donnees = Donnees;
            int depart = (int)ReglagesServeur.Entier(ReglagesLigues.Depart);
            if (donnees == null) return depart;
            using var connexion = new SqliteConnection(Chaine());
            connexion.Open();
            MagasinLigues.Initialiser(connexion);
            var saison = SaisonCourante(donnees, connexion);
            if (saison == null) return depart;
            return MagasinLigues.Lire(connexion, personnage, Math.Clamp(indiceMode + 1, 1, 3), saison.Id)?.Cote ?? depart;
        }

        /// <summary>Toutes les 30 s : appariement réessayé, saisons à clore, récompenses à remettre.</summary>
        private static async Task TicAsync()
        {
            if (Interlocked.Exchange(ref _tourne, 1) == 1) return;
            try
            {
                ReglerFile();
                await KoliseoHandler.RetryMatchesAsync();
                if (!ReglagesServeur.Booleen(ReglagesLigues.Actif)) return;
                var donnees = Donnees;
                if (donnees == null) return;
                List<int> aClore;
                using (var connexion = new SqliteConnection(Chaine()))
                {
                    connexion.Open();
                    MagasinLigues.Initialiser(connexion);
                    aClore = SaisonsLigues.AClore(donnees, MagasinLigues.SaisonsCloses(connexion),
                        MagasinLigues.SaisonsJouees(connexion), SaisonCourante(donnees, connexion), Maintenant());
                }
                foreach (int saison in aClore) CloreSaison(saison, forcee: false);
                await RemettreAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Ligues] Tour d'horloge en erreur : {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _tourne, 0);
            }
        }

        // ─── Fin de saison et récompenses (D1b-279) ─────────────────────────────────────────────

        /// <summary>Clôt une saison (écrit les récompenses à remettre). Rend leur nombre (0 : déjà close).</summary>
        internal static int CloreSaison(int saison, bool forcee)
        {
            var donnees = Donnees ?? throw new FileNotFoundException(DonneesLigues.Fichier);
            List<MagasinLigues.RecompenseSaison> ecrites;
            lock (Verrou)
            {
                using var connexion = new SqliteConnection(Chaine());
                connexion.Open();
                ecrites = SaisonsLigues.Clore(connexion, donnees, saison, ParametresFin(),
                    new DateTimeOffset(Maintenant()).ToUnixTimeSeconds(), forcee);
            }
            Console.WriteLine($"[Ligues] Saison {saison} close{(forcee ? " (fin forcée)" : "")} : {ecrites.Count} récompense(s) à remettre.");
            foreach (var r in ecrites)
                Console.WriteLine($"[Ligues] Récompense de la saison {r.Saison} pour {r.Personnage} : " +
                                  $"{donnees.ParId(r.Ligue)?.Nom}, {r.Quantite} × objet {r.Objet}" +
                                  (r.Ornement > 0 ? $", ornement {r.Ornement}" : "") + ".");
            return ecrites.Count;
        }

        /// <summary>Met des objets au sac d'un personnage hors jeu (dans la base) ; remplacé dans les tests.</summary>
        internal static Action<long, int, int> DonnerHorsJeu { get; set; } = (perso, objet, quantite)
            => DatabaseManager.AddItemsToInventory(perso, new Dictionary<int, int> { [objet] = quantite });

        /// <summary>Retient l'ornement gagné ; remplacé dans les tests.</summary>
        internal static Action<long, int, int> DonnerOrnement { get; set; } = (perso, ornement, saison)
            => Decouvertes.GainsTitres.Retenir(perso, Array.Empty<int>(), new[] { ornement }, $"fin de la saison {saison} du Kolizéum");

        /// <summary>Remet au sac les récompenses en attente : en jeu par la session, sinon dans la base.</summary>
        /// <remarks>
        /// En jeu, le geste passe par <see cref="Admin.FichesPersonnages.EnJeu"/> (le verrou de la session, l'objet montré
        /// tout de suite) ; un joueur en combat garde sa récompense pour le tour suivant.
        /// </remarks>
        internal static async Task<int> RemettreAsync()
        {
            List<MagasinLigues.RecompenseSaison> attente;
            using (var connexion = new SqliteConnection(Chaine()))
            {
                connexion.Open();
                MagasinLigues.Initialiser(connexion);
                attente = MagasinLigues.RecompensesEnAttente(connexion);
            }
            int remises = 0;
            foreach (var r in attente)
            {
                bool enJeu = false;
                if (r.Quantite > 0)
                {
                    var geste = await Admin.FichesPersonnages.EnJeu.Faire(r.Personnage,
                        new Admin.FichesPersonnages.OrdrePersonnage("objet") { Gid = r.Objet, Quantite = r.Quantite });
                    if (geste != null && !geste.Ok)
                    {
                        Program.LogDebug($"[Ligues] Récompense de {r.Personnage} remise à plus tard : {geste.Message}");
                        continue;
                    }
                    enJeu = geste != null;
                    if (geste == null) DonnerHorsJeu(r.Personnage, r.Objet, r.Quantite);
                }
                if (r.Ornement > 0) DonnerOrnement(r.Personnage, r.Ornement, r.Saison);
                using (var connexion = new SqliteConnection(Chaine()))
                {
                    connexion.Open();
                    MagasinLigues.MarquerRemise(connexion, r.Personnage, r.Saison, new DateTimeOffset(Maintenant()).ToUnixTimeSeconds());
                }
                remises++;
                Console.WriteLine($"[Ligues] Récompense de la saison {r.Saison} remise à {r.Personnage} " +
                                  $"({(enJeu ? "en jeu" : "dans la base")}) : {r.Quantite} × objet {r.Objet}.");
                var session = SessionRegistry.FindByCharacter(r.Personnage);
                if (session != null)
                {
                    string langue = session.State.Language ?? "fr";
                    string ligue = Donnees?.ParId(r.Ligue)?.Nom ?? "?";
                    string texte = string.Format(Texte(langue, "recompense"), r.Saison, ligue, r.Quantite);
                    try { await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte))); }
                    catch (Exception ex) { Program.LogDebug($"[Ligues] Récompense non annoncée à {r.Personnage} : {ex.Message}"); }
                }
            }
            return remises;
        }

        private static async Task FinSaisonAsync(ContexteCommande c)
        {
            var donnees = Donnees;
            var saison = donnees == null ? null : SaisonCourante(donnees);
            if (donnees == null || saison == null) { await c.Repondre(Texte(c.Langue, "indisponible")); return; }
            int n = CloreSaison(saison.Id, forcee: true);
            int remises = await RemettreAsync();
            var suivante = SaisonCourante(donnees);
            await c.Repondre(string.Format(Texte(c.Langue, "fin_saison"), saison.Nom, n, remises, suivante?.Nom ?? "?"));
        }

        // ─── La fiche du jeu (lty, D1b-279) ─────────────────────────────────────────────────────

        /// <summary>Le lty d'un personnage pour la saison en cours ; null si les ligues sont indisponibles.</summary>
        internal static byte[]? FicheDuJeu(long personnage)
        {
            var donnees = Donnees;
            if (donnees == null) return null;
            using var connexion = new SqliteConnection(Chaine());
            connexion.Open();
            MagasinLigues.Initialiser(connexion);
            var saison = SaisonCourante(donnees, connexion);
            if (saison == null) return null;
            var lignes = MagasinLigues.DuPersonnage(connexion, personnage, saison.Id)
                .Select(c => new MessageLigue.Ligne(c, MagasinLigues.Rang(connexion, c.Mode, c.Saison, c.Cote)))
                .ToList();
            int jour = CalculLigues.Jour(new DateTimeOffset(Maintenant()).ToUnixTimeSeconds());
            return MessageLigue.Construire(donnees, saison.Fin, lignes, jour);
        }

        /// <summary>Envoie la fiche (lty) sur un flux : fenêtre ouverte, retour du Kolizéum.</summary>
        internal static async Task EnvoyerFicheAsync(NetworkStream stream, long personnage)
        {
            if (personnage == 0 || !ReglagesServeur.Booleen(ReglagesLigues.Actif)) return;
            byte[]? lty;
            try { lty = FicheDuJeu(personnage); }
            catch (Exception ex) { Console.WriteLine($"[Ligues] Fiche du jeu illisible pour {personnage} : {ex.Message}"); return; }
            if (lty == null) return;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Lty, lty));
            Console.WriteLine($"[Ligues] Fiche du jeu (lty, {lty.Length} octets) envoyée à {personnage}.");
        }

        internal static ParametresCote Parametres() => new(
            (int)ReglagesServeur.Entier(ReglagesLigues.Depart),
            (int)ReglagesServeur.Entier(ReglagesLigues.FacteurK),
            (int)ReglagesServeur.Entier(ReglagesLigues.Plancher));

        /// <summary>Les personnes d'un camp (ni monstres, ni invoqués).</summary>
        internal static List<(long Id, string Nom)> Joueurs(IEnumerable<Fighter> camp)
            => camp.Where(f => !f.IsMonster && !f.EsInvocado && f.Id > 0)
                   .GroupBy(f => f.Id).Select(g => (g.Key, g.First().Name ?? "")).ToList();

        private static void AuFin(FightInstance combat, bool bleuGagne)
        {
            if (combat.Reglas != FightRules.Koliseo || combat.EstUnRejeu) return;
            if (!ReglagesServeur.Booleen(ReglagesLigues.Actif)) return;
            if (GagnesParLeStaff.TryGetValue(combat, out _))
            {
                Console.WriteLine($"[Kolizéum] Combat {combat.FightId} gagné par le staff : cotes inchangées.");
                return;
            }
            var bleus = Joueurs(combat.Azul);
            var rouges = Joueurs(combat.Rojo);
            // Le fil du combat n'attend pas la base (FightEvents) : l'écriture part à côté.
            _ = Task.Run(() => FinDeCombatAsync(combat.FightId, bleus, rouges, bleuGagne));
        }

        internal static async Task FinDeCombatAsync(long combat, List<(long Id, string Nom)> bleus,
            List<(long Id, string Nom)> rouges, bool bleuGagne)
        {
            List<ChangementCote> changements;
            try
            {
                changements = Enregistrer(bleus, rouges, bleuGagne);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Kolizéum] Cotes du combat {combat} non écrites : {ex.Message}");
                return;
            }

            foreach (var c in changements)
            {
                Console.WriteLine($"[Kolizéum] cote {c.Avant} → {c.Apres} : {c.Nom} ({c.Personnage}), " +
                                  $"{(c.Gagne ? "gagné" : "perdu")}, {c.Mode} contre {c.Mode}, saison {c.Saison}, " +
                                  $"{c.LigueAvant.Nom}{(c.LigueApres.Id != c.LigueAvant.Id ? " → " + c.LigueApres.Nom : "")}.");
            }

            // D1b-279 : la fiche du jeu suit la nouvelle cote (lty), à chaque joueur encore connecté.
            foreach (var c in changements)
            {
                var session = SessionRegistry.FindByCharacter(c.Personnage);
                if (session == null) continue;
                try
                {
                    var lty = FicheDuJeu(c.Personnage);
                    if (lty != null)
                    {
                        await session.SendAsync(ConnectionProtocol.Push(Op.Lty, lty));
                        Console.WriteLine($"[Ligues] Fiche du jeu (lty, {lty.Length} octets) envoyée à {c.Personnage} en fin de combat.");
                    }
                }
                catch (Exception ex) { Program.LogDebug($"[Ligues] Fiche du jeu non envoyée à {c.Personnage} : {ex.Message}"); }
            }

            if (!ReglagesServeur.Booleen(ReglagesLigues.Avertir)) return;
            foreach (var c in changements)
            {
                var session = SessionRegistry.FindByCharacter(c.Personnage);
                if (session == null) continue;
                string langue = session.State.Language ?? "fr";
                string texte = string.Format(Texte(langue, "fin_combat"), c.Avant, c.Apres, c.LigueApres.Nom, c.Mode);
                try { await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte))); }
                catch (Exception ex) { Program.LogDebug($"[Kolizéum] Cote non annoncée à {c.Personnage} : {ex.Message}"); }
            }
        }

        internal static List<ChangementCote> Enregistrer(List<(long Id, string Nom)> bleus, List<(long Id, string Nom)> rouges,
                                                        bool bleuGagne)
        {
            var donnees = Donnees ?? throw new FileNotFoundException(DonneesLigues.Fichier);
            lock (Verrou)
            {
                using var connexion = new SqliteConnection(Chaine());
                connexion.Open();
                MagasinLigues.Initialiser(connexion);
                var saison = SaisonCourante(donnees, connexion) ?? throw new InvalidDataException("Aucune saison de Kolizéum.");
                var changements = CalculLigues.Appliquer(connexion, donnees, saison.Id, bleus, rouges, bleuGagne, Parametres(),
                    new DateTimeOffset(Maintenant()).ToUnixTimeSeconds());
                foreach (var (id, _) in bleus.Concat(rouges))
                    Succes.ServiceSucces.Signaler(Astresang.World.Achievements.AchievementCounters.League, id);   // D1b-297 : succès lB
                return changements;
            }
        }

        internal static string Texte(string langue, string cle)
        {
            if (!Textes.Value.TryGetValue(cle, out var traductions)) return cle;
            return traductions.GetValueOrDefault(langue) ?? traductions.GetValueOrDefault("fr") ?? cle;
        }

        /// <summary>Les lignes de la fiche de classement d'un personnage, pour la saison en cours.</summary>
        internal static List<string> Fiche(long personnage, string langue)
        {
            var lignes = new List<string>();
            var donnees = Donnees;
            var saison = donnees == null ? null : SaisonCourante(donnees);
            if (donnees == null || saison == null) { lignes.Add(Texte(langue, "indisponible")); return lignes; }

            using var connexion = new SqliteConnection(Chaine());
            connexion.Open();
            MagasinLigues.Initialiser(connexion);
            saison = SaisonCourante(donnees, connexion) ?? saison;
            var cotes = MagasinLigues.DuPersonnage(connexion, personnage, saison.Id);
            lignes.Add(string.Format(Texte(langue, "titre"), saison.Nom));
            if (cotes.Count == 0) { lignes.Add(Texte(langue, "aucune")); return lignes; }
            foreach (var c in cotes)
            {
                string ligue = donnees.ParId(c.Ligue)?.Nom ?? "?";
                int rang = MagasinLigues.Rang(connexion, c.Mode, c.Saison, c.Cote);
                lignes.Add(string.Format(Texte(langue, "ligne"), c.Mode, c.Cote, ligue, rang, c.Victoires, c.Defaites, c.Meilleure));
            }
            return lignes;
        }

        private static async Task FicheAsync(ContexteCommande c)
        {
            List<string> lignes;
            try { lignes = Fiche(c.Personnage, c.Langue); }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Ligues] Fiche illisible ({ex.SqliteErrorCode}).");
                lignes = new List<string> { Texte(c.Langue, "indisponible") };
            }
            await c.Repondre(string.Join("\n", lignes));
            Console.WriteLine($"[Ligues] Fiche envoyée à {c.Personnage} ({lignes.Count} ligne(s)).");
        }
    }
}
