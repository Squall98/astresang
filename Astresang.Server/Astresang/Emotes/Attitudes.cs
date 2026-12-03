using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Emotes
{
    /// <summary>
    /// Les attitudes de chaque personnage (étape D1b-32). Une table de <c>world.db</c>,
    /// <c>CharacterEmotes</c>, une ligne par attitude gagnée (et d'où elle vient), jamais effacée par le jeu.
    ///
    /// À l'officiel (Dofus 2 et 3), un personnage neuf ne connaît que « S'asseoir » (1) ; les autres se
    /// gagnent : succès, objets (effet 10 « Attitude »), donjons (Jongler, salle secrète du Théâtre de
    /// Dramak), ancienneté, boutique (nokazu.com/encyclopedie/dofus2/attitudes et dofuspourlesnoobs.com,
    /// relus par recherche web le 08/11/2026). Le réglage <c>attitudes.depart</c> donne la liste de départ,
    /// <c>attitudes.toutes_d_office</c> les donne toutes par-dessus, sans rien effacer de ce qui est retenu.
    /// </summary>
    public static class Attitudes
    {
        /// <summary>Pour les tests : une autre base (null = world.db).</summary>
        internal static string? Base;

        private static string Conexion => Base ?? DatabaseManager.WorldConnectionString;

        private static readonly ConcurrentDictionary<long, HashSet<int>> Cache = new();

        public const string ReglageDepart = "attitudes.depart";
        public const string ReglageToutes = "attitudes.toutes_d_office";
        public const string DepartOfficiel = "1";

        private static readonly Dictionary<int, Attitude> ParId = CatalogueAttitudes.Toutes.ToDictionary(a => a.Id);

        /// <summary>L'attitude du catalogue, ou null pour un id inconnu.</summary>
        public static Attitude? Fiche(int id) => ParId.TryGetValue(id, out var a) ? a : null;

        /// <summary>La liste de départ lue dans le réglage (« 1 » ; « 1, 2, 9 »…), ids inconnus écartés.</summary>
        public static IReadOnlyList<int> Depart() => LireListe(Lire(() => ReglagesServeur.Valeur(ReglageDepart), DepartOfficiel));

        public static bool ToutesDOffice => Lire(() => ReglagesServeur.Booleen(ReglageToutes), false);

        internal static IReadOnlyList<int> LireListe(string? texte)
        {
            var ids = new List<int>();
            foreach (string morceau in (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(morceau, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && ParId.ContainsKey(id) && !ids.Contains(id))
                    ids.Add(id);
            return ids;
        }

        /// <summary>Ce que le personnage peut jouer : départ, gagnées, et tout le catalogue si le réglage le dit.</summary>
        public static IReadOnlyList<int> Connues(long personnage)
        {
            var toutes = new SortedSet<int>(Depart());
            if (personnage != 0)
            {
                var gagnees = Lire(personnage);
                lock (gagnees) toutes.UnionWith(gagnees);
                // Étape D1b-122 : « Étendard de Guilde » tient à la guilde, elle n'est jamais gagnée.
                toutes.UnionWith(DeLaGuilde(personnage));
            }
            if (ToutesDOffice) toutes.UnionWith(ParId.Keys);
            return toutes.ToList();
        }

        /// <summary>L'attitude des membres d'une guilde (khi 97 à l'entrée, khj 97 au départ), vide sans guilde.</summary>
        private static IEnumerable<int> DeLaGuilde(long personnage)
        {
            try
            {
                int id = GuildProtocol.GuildNotice;
                return ParId.ContainsKey(id) && GuildStore.GuildOf(personnage) != null ? new[] { id } : Array.Empty<int>();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Attitudes] Guilde du personnage {personnage} illisible : {ex.Message}");
                return Array.Empty<int>();
            }
        }

        public static bool Connait(long personnage, int attitude) => attitude > 0 && Connues(personnage).Contains(attitude);

        /// <summary>Les attitudes gagnées et retenues en base (sans le départ ni le réglage d'office).</summary>
        public static IReadOnlyList<int> Gagnees(long personnage)
        {
            if (personnage == 0) return Array.Empty<int>();
            var g = Lire(personnage);
            lock (g) return g.OrderBy(x => x).ToList();
        }

        /// <summary>
        /// Retient des attitudes gagnées ; rend celles qui sont nouvelles pour le joueur (ni de départ,
        /// ni déjà gagnées). Un id hors du catalogue est écarté.
        /// </summary>
        public static IReadOnlyList<int> Ajouter(long personnage, IEnumerable<int> attitudes, string source)
        {
            var nouvelles = new List<int>();
            if (personnage == 0 || attitudes == null) return nouvelles;
            var depart = new HashSet<int>(Depart());
            var gagnees = Lire(personnage);
            var aEcrire = new List<int>();
            lock (gagnees)
            {
                foreach (int id in attitudes.Distinct())
                {
                    if (!ParId.ContainsKey(id) || gagnees.Contains(id)) continue;
                    aEcrire.Add(id);
                }
                if (aEcrire.Count == 0) return nouvelles;
                try
                {
                    using var connexion = new SqliteConnection(Conexion);
                    connexion.Open();
                    Assurer(connexion);
                    using var transaction = connexion.BeginTransaction();
                    foreach (int id in aEcrire)
                    {
                        using var c = connexion.CreateCommand();
                        c.Transaction = transaction;
                        c.CommandText = "INSERT OR IGNORE INTO CharacterEmotes (CharacterId, EmoteId, Source, At) VALUES ($p, $e, $s, $l);";
                        c.Parameters.AddWithValue("$p", personnage);
                        c.Parameters.AddWithValue("$e", id);
                        c.Parameters.AddWithValue("$s", source ?? "");
                        c.Parameters.AddWithValue("$l", DateTime.UtcNow.ToString("o"));
                        c.ExecuteNonQuery();
                    }
                    transaction.Commit();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Attitudes] Impossible d'écrire pour le personnage {personnage} : {ex.Message}");
                    return nouvelles;
                }
                foreach (int id in aEcrire)
                {
                    gagnees.Add(id);
                    if (!depart.Contains(id) && !ToutesDOffice) nouvelles.Add(id);
                }
            }
            Console.WriteLine($"[Attitudes] {source} : attitude(s) {string.Join(", ", aEcrire)} gagnée(s) par le personnage {personnage}.");
            return nouvelles;
        }

        /// <summary>Oublie ce qui est en mémoire (tests, personnage supprimé).</summary>
        public static void Oublier(long personnage) => Cache.TryRemove(personnage, out _);

        internal static void OublierTout() => Cache.Clear();

        private static HashSet<int> Lire(long personnage) => Cache.GetOrAdd(personnage, LireBase);

        private static HashSet<int> LireBase(long personnage)
        {
            var e = new HashSet<int>();
            try
            {
                using var connexion = new SqliteConnection(Conexion);
                connexion.Open();
                Assurer(connexion);
                using var c = connexion.CreateCommand();
                c.CommandText = "SELECT EmoteId FROM CharacterEmotes WHERE CharacterId = $p;";
                c.Parameters.AddWithValue("$p", personnage);
                using var r = c.ExecuteReader();
                while (r.Read()) e.Add(r.GetInt32(0));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Attitudes] Impossible de lire les attitudes du personnage {personnage} : {ex.Message}");
            }
            return e;
        }

        private static void Assurer(SqliteConnection connexion)
        {
            using var c = connexion.CreateCommand();
            c.CommandText = "CREATE TABLE IF NOT EXISTS CharacterEmotes (CharacterId INTEGER NOT NULL, EmoteId INTEGER NOT NULL, " +
                            "Source TEXT NOT NULL DEFAULT '', At TEXT NOT NULL, PRIMARY KEY (CharacterId, EmoteId));";
            c.ExecuteNonQuery();
        }

        private static T Lire<T>(Func<T> f, T defaut)
        {
            try { return f(); } catch { return defaut; }
        }
    }
}
