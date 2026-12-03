using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// The two replies a dungeon guardian offers: the keyring, and the loose key.
    /// </summary>
    /// <remarks>
    /// The guardian was showing one option, "No.", because with no authored tree the server falls
    /// back to the last reply in the template. Mawy Ingals, who guards the Granero del Girasol
    /// Hambriento, declares nineteen of them, and two are the ones that matter:
    ///
    /// <code>
    ///    6615  Utilizar el manojo de llaves.
    ///    2802  Darle la llave y entrar.
    ///    8870  Retomar la Mazmorra de los Campos donde la dejaste.
    ///   11162  Teletransportar a los miembros del grupo.
    ///   20907  No.                                    &lt;-- the only one that was shown
    /// </code>
    ///
    /// <b>The ids cannot be written down and do not need to be.</b> They are per NPC -- 121
    /// different ones across the game for the keyring alone -- but the WORDING is fixed, so each
    /// guardian's own reply is found by matching the text the client itself would draw. Nothing
    /// here is hardcoded per dungeon.
    ///
    /// <b>The one inference, named as one.</b> Some guardians declare the same wording twice,
    /// because they also guard the Expedición version of their dungeon -- Mawy has 2802 and 74100,
    /// both "Darle la llave y entrar". Every reply belonging to that newer generation is numbered
    /// above <see cref="Expedition"/>: 29 of them, and not one base-dungeon reply is. Dropping
    /// those leaves 104 of the 119 guardians with exactly one reply of each kind. The other 15
    /// guard several base dungeons at once and the data does not say which reply opens which; they
    /// get the lowest, and a line in the log saying so.
    /// </remarks>
    public static class DungeonDoor
    {
        /// <summary>What the client draws for the reply that spends the keyring.</summary>
        public const string KeyringWording = "Utilizar el manojo de llaves";

        /// <summary>And for the one that hands over the dungeon's own key.</summary>
        public const string KeyWording = "Darle la llave y entrar";

        /// <summary>
        /// And for the one that takes the player back to the room reached: "Retomar la Mazmorra de
        /// los Campos donde la dejaste." (étape D1a-23). The dungeon's name sits in the middle, so it
        /// is matched by its two ends.
        /// </summary>
        public const string ResumeWording = "Retomar %donde l_ dejaste%";

        /// <summary>
        /// Les autres façons de dire « donner la clef » (étape D1b-44) : « Darle la llave. » chez
        /// Martalo (Eliocalypse), Na'Hama (Kabahal) et 24 autres gardiens, « Darle la llave del
        /// Tofullinero Real. », « … para entrar. », « … y atravesar las puertas. »… 31 gardiens qui
        /// prennent le trousseau n'avaient ainsi aucune réplique « clef » : pendant la recharge du
        /// trousseau, la clef du sac ne pouvait pas servir. Lue seulement quand le gardien n'a pas
        /// la phrase habituelle ET qu'il propose le trousseau (sinon ce n'est pas un gardien de donjon :
        /// « Darle la llave al capitán. »).
        /// </summary>
        public const string LooseKeyWording = "Darle la llave";

        /// <summary>
        /// Et « Retomar … donde la habías dejado. » (Martalo, Man Hytas), même règle (étape D1b-44).
        /// </summary>
        public const string LooseResumeWording = "Retomar %donde %dejad%";

        /// <summary>
        /// « Teletransportar a los miembros del grupo. » (étape D1b-08) : le gardien fait venir les
        /// membres du groupe devant l'entrée, comme l'officiel. 124 textes la portent.
        /// </summary>
        public const string GroupWording = "Teletransportar a los miembros";

        /// <summary>
        /// Reply ids at or above this belong to the Expedición generation, not the base dungeon.
        /// </summary>
        /// <remarks>
        /// Measured, not chosen: of the 119 guardians, 29 replies with these two wordings sit above
        /// 74000 and every one of them is an Expedición; none of the base ones reaches it.
        /// </remarks>
        public const long Expedition = 74000;

        /// <summary>
        /// Où cette génération finit (étape D1b-121). Les donjons sortis après les Expéditions
        /// numérotent leurs portes au-dessus : Gros Balebz 79792, Arctalante 79929, Félindrama 79937.
        /// Valeur de repli : <c>datos/entrees_donjons.json</c> fait foi.
        /// </summary>
        public const long ExpeditionEnd = 75000;

        public sealed class Options
        {
            /// <summary>"Utilizar el manojo de llaves.", or zero if this guardian has no such reply.</summary>
            public long Keyring { get; init; }

            /// <summary>"Darle la llave y entrar.", or zero.</summary>
            public long Key { get; init; }

            /// <summary>"Retomar … donde la dejaste.", or zero (étape D1a-23).</summary>
            public long Resume { get; init; }

            /// <summary>"Teletransportar a los miembros del grupo.", or zero (étape D1b-08).</summary>
            public long Group { get; init; }

            /// <summary>Whether the guardian declared more than one of either, so the pick is a guess.</summary>
            public bool Ambiguous { get; init; }
        }

        private static readonly Dictionary<int, Options> _byNpc = new Dictionary<int, Options>();
        private static bool _ready;

        /// <summary>How many guardians were recognised. Zero until <see cref="Initialize"/> runs.</summary>
        public static int Count => _byNpc.Count;

        /// <summary>What this guardian can offer. Never null; both ids zero when it is not one.</summary>
        public static Options For(int npcId)
            => _byNpc.TryGetValue(npcId, out var options) ? options : Empty;

        private static readonly Options Empty = new Options();

        /// <summary>
        /// Reads the client's text table once and works out each guardian's two replies.
        /// </summary>
        /// <remarks>
        /// Done at boot rather than per conversation: it is one pass over the NPC templates already
        /// in memory plus one query for the handful of translation keys that carry those two
        /// sentences, and doing it while somebody is stood at a door would be a database round trip
        /// in the middle of a dialogue.
        /// </remarks>
        public static void Initialize()
        {
            _byNpc.Clear();
            _ready = false;

            // Les gardiens que le monde n'avait pas (étape D1b-121).
            DungeonEntrances.Poser();

            var keyring = TextKeysSaying(KeyringWording);
            var key = TextKeysSaying(KeyWording);
            var resume = TextKeysSaying(ResumeWording);
            var looseKey = TextKeysSaying(LooseKeyWording);
            looseKey.ExceptWith(key);
            var looseResume = TextKeysSaying(LooseResumeWording);
            looseResume.ExceptWith(resume);
            var group = TextKeysSaying(GroupWording);

            if (keyring.Count == 0 && key.Count == 0)
            {
                Console.WriteLine("[Donjon] Phrases des portes introuvables : " +
                                  "les gardiens ne proposeront ni clef ni trousseau.");
                return;
            }

            int ambiguos = 0;
            foreach (var template in Npcs.Templates)
            {
                var options = Pick(template.Replies, template.ReplyTexts, keyring, key, resume,
                                   looseKey, looseResume, group);
                if (options == null) continue;

                if (options.Ambiguous) ambiguos++;
                _byNpc[template.Id] = options;
            }

            _ready = true;
            Console.WriteLine($"[Donjon] {_byNpc.Count} gardiens avec une porte à ouvrir" +
                              (ambiguos > 0
                                  ? $", dont {ambiguos} en gardent plusieurs : la première est prise."
                                  : "."));
        }

        /// <summary>Whether the table has been built. False means every door falls back to silence.</summary>
        public static bool Ready => _ready;

        /// <summary>
        /// One guardian's two replies, picked out of everything it can say. Null when it says neither.
        /// </summary>
        /// <remarks>
        /// Its own method so it can be driven with a real guardian's declared replies in a test
        /// rather than only through a database. The rule it applies, in order: skip the Expedición
        /// generation, match the wording, and when a guardian still has more than one -- it guards
        /// several base dungeons -- take the lowest and say the pick was a guess.
        /// </remarks>
        public static Options? Pick(long[] replies, long[] texts,
                                    ISet<long> keyringTexts, ISet<long> keyTexts,
                                    ISet<long>? resumeTexts = null,
                                    ISet<long>? looseKeyTexts = null,
                                    ISet<long>? looseResumeTexts = null,
                                    ISet<long>? groupTexts = null)
        {
            long conManojo = 0, conLlave = 0, retomar = 0, llaveSuelta = 0, retomarSuelto = 0, grupo = 0;
            int cuantosManojo = 0, cuantasLlaves = 0, cuantasSueltas = 0;

            int upto = Math.Min(replies?.Length ?? 0, texts?.Length ?? 0);
            for (int i = 0; i < upto; i++)
            {
                long reply = replies![i];
                if (DungeonEntrances.EstDUneExpedition(reply)) continue;

                long text = texts![i];
                if (keyringTexts.Contains(text))
                {
                    cuantosManojo++;
                    if (conManojo == 0 || reply < conManojo) conManojo = reply;
                }
                else if (keyTexts.Contains(text))
                {
                    cuantasLlaves++;
                    if (conLlave == 0 || reply < conLlave) conLlave = reply;
                }
                else if (resumeTexts != null && resumeTexts.Contains(text))
                {
                    if (retomar == 0 || reply < retomar) retomar = reply;
                }
                else if (looseKeyTexts != null && looseKeyTexts.Contains(text))
                {
                    cuantasSueltas++;
                    if (llaveSuelta == 0 || reply < llaveSuelta) llaveSuelta = reply;
                }
                else if (looseResumeTexts != null && looseResumeTexts.Contains(text))
                {
                    if (retomarSuelto == 0 || reply < retomarSuelto) retomarSuelto = reply;
                }
                else if (groupTexts != null && groupTexts.Contains(text))
                {
                    if (grupo == 0 || reply < grupo) grupo = reply;
                }
            }

            // Les formulations moins courantes, seulement chez un gardien qui propose le trousseau
            // et à qui manque la phrase habituelle (étape D1b-44).
            if (conManojo != 0 && conLlave == 0 && llaveSuelta != 0)
            {
                conLlave = llaveSuelta;
                cuantasLlaves = cuantasSueltas;
            }

            if (conManojo != 0 && retomar == 0) retomar = retomarSuelto;

            if (conManojo == 0 && conLlave == 0) return null;

            return new Options
            {
                Keyring = conManojo,
                Key = conLlave,
                Resume = retomar,
                Group = grupo,
                Ambiguous = cuantosManojo > 1 || cuantasLlaves > 1,
            };
        }

        /// <summary>
        /// The translation keys whose text starts with that sentence.
        /// </summary>
        /// <remarks>
        /// "Starts with" and not "equals" because the client's copies vary in punctuation -- some
        /// end in a full stop and some do not -- and 126 keys carry the keyring sentence between
        /// them. Matching loosely over the game's own table is still exact enough: no other reply
        /// in the game opens with those words.
        /// </remarks>
        private static HashSet<long> TextKeysSaying(string wording)
        {
            var found = new HashSet<long>();

            try
            {
                using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();

                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Key FROM Translations WHERE Text LIKE $like;";
                command.Parameters.AddWithValue("$like", wording.EndsWith('%') ? wording : wording + "%");

                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (long.TryParse(reader.GetString(0), out long key)) found.Add(key);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Donjon] Impossible de lire les phrases des portes : {ex.Message}");
            }

            return found;
        }
    }
}
