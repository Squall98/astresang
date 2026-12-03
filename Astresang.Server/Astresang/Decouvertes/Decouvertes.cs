using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Decouvertes
{
    /// <summary>Ce qu'un personnage peut avoir découvert ou gagné pour de bon.</summary>
    public enum Genre
    {
        /// <summary>Un zaap, retenu par la carte où il se trouve.</summary>
        Zaap = 1,
        /// <summary>Un titre (id de la table <c>titles</c> du client).</summary>
        Titre = 2,
        /// <summary>Un ornement (id de la table <c>ornaments</c> du client).</summary>
        Ornement = 3,
    }

    /// <summary>
    /// Ce que chaque personnage a découvert ou gagné : ses zaaps, ses titres et ses ornements
    /// (étape D1b-39). Une seule table de <c>world.db</c>, <c>CharacterDiscoveries</c>, une ligne par
    /// découverte, jamais effacée par le jeu.
    ///
    /// Zaaps : à l'officiel (Dofus 2 et 3), un zaap est découvert dès qu'on entre sur sa carte, sans
    /// avoir à cliquer dessus ; un personnage neuf n'en connaît aucun (source : guides Dofus, tutoriel
    /// « zaaps » de dofus-touch.com et dofuswiki, relus par recherche web le 04/11/2026). La carte qui
    /// se charge passe donc par <see cref="SurCarte"/>.
    ///
    /// Les trois réglages « d'office » (<c>zaaps.tous_decouverts</c>, <c>titres.tous_d_office</c>,
    /// <c>ornements.tous_d_office</c>) passent par-dessus : allumés, tout est connu, et rien de ce
    /// qui est retenu ici n'est perdu (on le retrouve en les recoupant).
    /// </summary>
    public static class Decouvertes
    {
        /// <summary>Pour les tests : une autre base (null = world.db).</summary>
        internal static string? Base;

        private static string Conexion => Base ?? DatabaseManager.WorldConnectionString;

        /// <summary>Ce qui est déjà lu de la base, par personnage et par genre.</summary>
        private static readonly ConcurrentDictionary<(long, Genre), HashSet<long>> Cache = new();

        public const string ReglageZaaps = "zaaps.tous_decouverts";
        public const string ReglageTitres = "titres.tous_d_office";
        public const string ReglageOrnements = "ornements.tous_d_office";

        /// <summary>Tous les zaaps sont-ils donnés d'office (réglage allumé) ?</summary>
        public static bool ZaapsDOffice => Reglages.ReglagesServeur.Booleen(ReglageZaaps);

        // ─── Zaaps ─────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Le zaap de cette carte est-il connu de ce personnage ? Toujours vrai si le réglage
        /// <c>zaaps.tous_decouverts</c> est allumé.
        /// </summary>
        public static bool ZaapConnu(long personnage, long carteDuZaap)
            => ZaapsDOffice || Contient(personnage, Genre.Zaap, carteDuZaap);

        /// <summary>
        /// Le personnage vient d'arriver sur cette carte : si elle a un zaap, il est découvert.
        /// Rend vrai la première fois seulement. Retenu même quand le réglage donne tout d'office,
        /// pour qu'on n'ait rien perdu le jour où on le coupe.
        /// </summary>
        public static bool SurCarte(long personnage, long carte)
        {
            if (personnage == 0 || carte <= 0 || !Interactives.HasZaap(carte)) return false;
            bool nouveau = Ajouter(personnage, Genre.Zaap, carte);
            if (nouveau) Console.WriteLine($"[Découvertes] Zaap de la carte {carte} découvert par le personnage {personnage}.");
            return nouveau;
        }

        // ─── Commun ────────────────────────────────────────────────────────────────────────

        public static bool Contient(long personnage, Genre genre, long id)
        {
            if (personnage == 0) return false;
            var ensemble = Lire(personnage, genre);
            lock (ensemble) return ensemble.Contains(id);
        }

        /// <summary>Ce que ce personnage a de ce genre, trié (copie).</summary>
        public static IReadOnlyList<long> De(long personnage, Genre genre)
        {
            if (personnage == 0) return Array.Empty<long>();
            var ensemble = Lire(personnage, genre);
            lock (ensemble) return ensemble.OrderBy(x => x).ToList();
        }

        /// <summary>Retient une découverte. Vrai si elle est nouvelle.</summary>
        public static bool Ajouter(long personnage, Genre genre, long id)
            => Ajouter(personnage, genre, new[] { id }).Count > 0;

        /// <summary>Retient plusieurs découvertes ; rend celles qui sont nouvelles.</summary>
        public static IReadOnlyList<long> Ajouter(long personnage, Genre genre, IEnumerable<long> ids)
        {
            var nouveaux = new List<long>();
            if (personnage == 0) return nouveaux;

            var ensemble = Lire(personnage, genre);
            lock (ensemble)
            {
                foreach (long id in ids)
                {
                    if (id <= 0 || ensemble.Contains(id) || nouveaux.Contains(id)) continue;
                    nouveaux.Add(id);
                }
                if (nouveaux.Count == 0) return nouveaux;

                try
                {
                    using var connexion = new SqliteConnection(Conexion);
                    connexion.Open();
                    Assurer(connexion);
                    using var transaction = connexion.BeginTransaction();
                    foreach (long id in nouveaux)
                    {
                        using var commande = connexion.CreateCommand();
                        commande.Transaction = transaction;
                        commande.CommandText = "INSERT OR IGNORE INTO CharacterDiscoveries (CharacterId, Kind, Id, At) " +
                                               "VALUES ($p, $g, $i, $l);";
                        commande.Parameters.AddWithValue("$p", personnage);
                        commande.Parameters.AddWithValue("$g", (int)genre);
                        commande.Parameters.AddWithValue("$i", id);
                        commande.Parameters.AddWithValue("$l", DateTime.UtcNow.ToString("o"));
                        commande.ExecuteNonQuery();
                    }
                    transaction.Commit();
                }
                catch (Exception ex)
                {
                    // Pas retenu en base : on ne le marque pas non plus en mémoire, il sera retenté.
                    Console.WriteLine($"[Découvertes] Impossible d'écrire {genre} pour le personnage {personnage} : {ex.Message}");
                    return Array.Empty<long>();
                }

                foreach (long id in nouveaux) ensemble.Add(id);
            }
            return nouveaux;
        }

        /// <summary>Oublie ce qui est en mémoire (tests, ou personnage supprimé).</summary>
        public static void Oublier(long personnage)
        {
            foreach (Genre g in Enum.GetValues<Genre>()) Cache.TryRemove((personnage, g), out _);
        }

        /// <summary>Pour les tests : tout oublier.</summary>
        internal static void OublierTout() => Cache.Clear();

        private static HashSet<long> Lire(long personnage, Genre genre)
            => Cache.GetOrAdd((personnage, genre), cle => LireBase(cle.Item1, cle.Item2));

        private static HashSet<long> LireBase(long personnage, Genre genre)
        {
            var ensemble = new HashSet<long>();
            try
            {
                using var connexion = new SqliteConnection(Conexion);
                connexion.Open();
                Assurer(connexion);
                using var commande = connexion.CreateCommand();
                commande.CommandText = "SELECT Id FROM CharacterDiscoveries WHERE CharacterId = $p AND Kind = $g;";
                commande.Parameters.AddWithValue("$p", personnage);
                commande.Parameters.AddWithValue("$g", (int)genre);
                using var lecteur = commande.ExecuteReader();
                while (lecteur.Read()) ensemble.Add(lecteur.GetInt64(0));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Découvertes] Impossible de lire {genre} du personnage {personnage} : {ex.Message}");
            }
            return ensemble;
        }

        private static void Assurer(SqliteConnection connexion)
        {
            using var commande = connexion.CreateCommand();
            commande.CommandText = "CREATE TABLE IF NOT EXISTS CharacterDiscoveries (" +
                                   "CharacterId INTEGER NOT NULL, Kind INTEGER NOT NULL, Id INTEGER NOT NULL, " +
                                   "At TEXT NOT NULL, PRIMARY KEY (CharacterId, Kind, Id));";
            commande.ExecuteNonQuery();
        }
    }
}
