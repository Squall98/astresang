using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using Astresang.Server.Network;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Lo que el jugador ha elegido de sus hechizos: qué mitad de cada pareja lleva, y en qué hueco
    /// de la barra puso cada uno.
    ///
    /// Es lo único de los hechizos que no sale de los datos del cliente. Las parejas y los niveles
    /// que pide cada grado son suyos y se leen de ahí (<see cref="SpellTable"/>); esto es del
    /// jugador, y por eso vive en world.db y sobrevive a cerrar el juego.
    /// </summary>
    public static class SpellChoices
    {
        /// <summary>pareja -> hechizo elegido.</summary>
        private static Dictionary<int, int> ChosenStore => SessionContext.State.ChosenSpells;

        /// <summary>hueco de la barra -> hechizo.</summary>
        private static Dictionary<int, int> BarStore => SessionContext.State.SpellBar;

        public static IReadOnlyDictionary<int, int> Chosen => ChosenStore;

        /// <summary>
        /// Les cases de la barre (hueco -> hechizo). Seulement les vraies cases : les sorts que le joueur a retirés de
        /// la barre sont gardés à part (<see cref="Caches"/>), sur des clés négatives de la même table.
        /// </summary>
        public static IReadOnlyDictionary<int, int> Bar
        {
            get
            {
                var cases = new Dictionary<int, int>();
                foreach (var pair in BarStore) if (pair.Key >= 0) cases[pair.Key] = pair.Value;
                return cases;
            }
        }

        /// <summary>
        /// Les sorts que le joueur a retirés de la barre (étape D1b-213) : la barre ne les remet pas toute seule dans
        /// une case libre (<see cref="FightSpellLayout.Build"/>). Un sort reposé sur la barre en sort.
        /// </summary>
        public static IReadOnlyCollection<int> Caches
        {
            get
            {
                var caches = new HashSet<int>();
                foreach (var pair in BarStore) if (pair.Key < 0) caches.Add(pair.Value);
                return caches;
            }
        }

        /// <summary>
        /// La clé d'un sort retiré : négative, une par sort (la clé primaire de <c>CharacterSpellBar</c> est
        /// personnage + case). Les cases du protocole vont de 0 à 48 : rien ne se recoupe.
        /// </summary>
        internal static int CleDeSortRetire(int spellId) => -1 - spellId;

        public static void LoadFrom(long characterId)
        {
            SessionContext.State.SpellChoicesCharacterId = characterId;
            ChosenStore.Clear();
            BarStore.Clear();

            try
            {
                using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();

                var picks = connection.CreateCommand();
                picks.CommandText = "SELECT PairId, SpellId FROM CharacterSpellChoices WHERE CharacterId = $id;";
                picks.Parameters.AddWithValue("$id", characterId);
                using (var reader = picks.ExecuteReader())
                {
                    while (reader.Read()) ChosenStore[reader.GetInt32(0)] = reader.GetInt32(1);
                }

                var bar = connection.CreateCommand();
                bar.CommandText = "SELECT Slot, SpellId FROM CharacterSpellBar WHERE CharacterId = $id;";
                bar.Parameters.AddWithValue("$id", characterId);
                using (var reader = bar.ExecuteReader())
                {
                    while (reader.Read()) BarStore[reader.GetInt32(0)] = reader.GetInt32(1);
                }

                Console.WriteLine($"[Choix de sorts] {ChosenStore.Count} variantes choisies et " +
                                  $"{BarStore.Count} emplacements de barre enregistrés.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Choix de sorts] Impossible de lire les choix : {ex.Message}");
            }
        }

        /// <summary>
        /// Guarda que de esta pareja el personaje lleva este hechizo. Se comprueba que el hechizo
        /// sea de verdad uno de los dos: un id que no lo sea dejaría al personaje sin ese hueco.
        /// </summary>
        public static bool Choose(int spellId)
        {
            var pair = SpellTable.PairOf(spellId);
            if (pair == null) return false;

            ChosenStore[pair.Id] = spellId;
            Write("INSERT INTO CharacterSpellChoices (CharacterId, PairId, SpellId) VALUES ($c, $p, $s) " +
                  "ON CONFLICT(CharacterId, PairId) DO UPDATE SET SpellId = $s;",
                  ("$p", pair.Id), ("$s", spellId));
            return true;
        }

        /// <summary>Le personnage a-t-il appris ce sort auprès d'un PNJ ?</summary>
        public static bool Connait(int spellId) => ChosenStore.ContainsKey(SpellTable.CleDeSortAppris(spellId));

        /// <summary>
        /// Note un sort appris auprès d'un PNJ (étape D1a-53), dans la table des choix : une ligne
        /// à clé négative n'est pas une paire, voir <see cref="SpellTable.CleDeSortAppris"/>. Elle
        /// se lit, se garde et part avec le personnage comme les autres.
        /// </summary>
        public static void Apprendre(int spellId)
        {
            int cle = SpellTable.CleDeSortAppris(spellId);
            ChosenStore[cle] = spellId;
            Write("INSERT INTO CharacterSpellChoices (CharacterId, PairId, SpellId) VALUES ($c, $p, $s) " +
                  "ON CONFLICT(CharacterId, PairId) DO UPDATE SET SpellId = $s;",
                  ("$p", cle), ("$s", spellId));
        }

        /// <summary>Los huecos de la barra que tienen puesto este hechizo.</summary>
        public static List<int> SlotsHolding(int spellId)
        {
            var slots = new List<int>();
            foreach (var pair in BarStore)
            {
                if (pair.Key >= 0 && pair.Value == spellId) slots.Add(pair.Key);
            }
            slots.Sort();
            return slots;
        }

        /// <summary>Recuerda en qué hueco de la barra quedó un hechizo.</summary>
        public static void PutInBar(int slot, int spellId)
        {
            if (spellId == 0)
            {
                BarStore.Remove(slot);
                Write("DELETE FROM CharacterSpellBar WHERE CharacterId = $c AND Slot = $t;",
                      ("$t", slot));
                return;
            }

            BarStore[slot] = spellId;
            Write("INSERT INTO CharacterSpellBar (CharacterId, Slot, SpellId) VALUES ($c, $t, $s) " +
                  "ON CONFLICT(CharacterId, Slot) DO UPDATE SET SpellId = $s;",
                  ("$t", slot), ("$s", spellId));

            // Reposé sur la barre : il n'est plus « retiré » (étape D1b-213).
            if (slot >= 0) Montrer(spellId);
        }

        /// <summary>
        /// Pose un sort dans une case, depuis le grimoire (itz). Celui qui y était et qui n'est plus nulle part sur la
        /// barre devient « retiré » : sans ça, il revenait tout seul dans une case libre à l'entrée suivante.
        /// </summary>
        public static void Placer(int slot, int spellId)
        {
            int avant = BarStore.TryGetValue(slot, out int s) ? s : 0;
            PutInBar(slot, spellId);
            if (avant != 0 && avant != spellId && SlotsHolding(avant).Count == 0) Cacher(avant);
        }

        /// <summary>Note qu'un sort a été retiré de la barre par le joueur (il reste appris).</summary>
        public static void Cacher(int spellId)
        {
            if (spellId == Network.FightProtocol.HechizoCuerpoACuerpo) return;   // le poing revient toujours
            PutInBar(CleDeSortRetire(spellId), spellId);
        }

        /// <summary>Le sort n'est plus « retiré ».</summary>
        public static void Montrer(int spellId)
        {
            int cle = CleDeSortRetire(spellId);
            if (!BarStore.ContainsKey(cle)) return;
            BarStore.Remove(cle);
            Write("DELETE FROM CharacterSpellBar WHERE CharacterId = $c AND Slot = $t;", ("$t", cle));
        }

        /// <summary>
        /// Deja apuntada la barra que se le acaba de mandar al cliente, para que la próxima sesión
        /// la encuentre igual. Solo se escribe la primera vez: si el jugador ya la ha tocado, lo
        /// que manda es lo suyo.
        /// </summary>
        public static void RememberBar(IEnumerable<(int Slot, int SpellId)> slots)
        {
            if (BarStore.Count > 0) return;
            foreach (var (slot, spellId) in slots) PutInBar(slot, spellId);
        }

        private static void Write(string sql, params (string Name, object Value)[] parameters)
        {
            long characterId = SessionContext.State.SpellChoicesCharacterId;
            if (characterId == 0) return;
            try
            {
                using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandText = sql;
                command.Parameters.AddWithValue("$c", characterId);
                foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Choix de sorts] Impossible d'enregistrer : {ex.Message}");
            }
        }
    }
}
