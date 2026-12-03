using System;
using System.Collections.Generic;
using Astresang.Protocol;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// La barra de objetos (la barra 0 del itz/itg), guardada por personaje (étape D1a-44).
    ///
    /// Antes sólo se apuntaba la de hechizos: lo que el jugador ponía en la de objetos se perdía al
    /// salir y la barra volvía vacía. Se guarda cada atajo TAL CUAL lo manda el cliente
    /// (f2 { f2: hueco, … }), sin interpretar lo de dentro: el objeto, el preajuste o lo que sea
    /// que ese hueco lleve vuelve en el itg de la siguiente entrada exactamente como llegó.
    /// </summary>
    public static class BarraDeObjetos
    {
        /// <summary>Para las pruebas: otra base (null = world.db).</summary>
        internal static string? Base;

        private static string Conexion => Base ?? DatabaseManager.WorldConnectionString;

        private static void Asegurar(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE IF NOT EXISTS CharacterItemBar (" +
                                  "CharacterId INTEGER NOT NULL, Slot INTEGER NOT NULL, Shortcut BLOB NOT NULL, " +
                                  "PRIMARY KEY (CharacterId, Slot));";
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Apunta un hueco. Un atajo que sólo lleva el hueco (o nada) es un hueco que se vacía.
        /// </summary>
        public static void Guardar(long characterId, byte[] atajo)
        {
            if (characterId == 0) return;
            int hueco = 0;
            bool lleva = false;
            foreach (var field in ProtoMessage.Parse(atajo).Fields)
            {
                if (field.FieldNumber == 2 && field.WireType == 0) hueco = (int)field.VarIntValue;
                else lleva = true;
            }

            try
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                Asegurar(connection);
                using var command = connection.CreateCommand();
                command.CommandText = lleva
                    ? "INSERT INTO CharacterItemBar (CharacterId, Slot, Shortcut) VALUES ($c, $s, $a) " +
                      "ON CONFLICT(CharacterId, Slot) DO UPDATE SET Shortcut = $a;"
                    : "DELETE FROM CharacterItemBar WHERE CharacterId = $c AND Slot = $s;";
                command.Parameters.AddWithValue("$c", characterId);
                command.Parameters.AddWithValue("$s", hueco);
                if (lleva) command.Parameters.AddWithValue("$a", atajo);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Barre d'objets] Impossible d'enregistrer l'emplacement {hueco} de la barre d'objets : {ex.Message}");
            }
        }

        /// <summary>El itg de la barra de objetos: f1 repetido, uno por atajo, y sin f2 (barra 0).</summary>
        public static byte[] Construir(long characterId)
        {
            var itg = Pb.New();
            foreach (var atajo in Leer(characterId)) itg.Bytes(1, atajo);
            return itg.Build();
        }

        public static List<byte[]> Leer(long characterId)
        {
            var salida = new List<byte[]>();
            if (characterId == 0) return salida;
            try
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                Asegurar(connection);
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Shortcut FROM CharacterItemBar WHERE CharacterId = $c ORDER BY Slot;";
                command.Parameters.AddWithValue("$c", characterId);
                using var reader = command.ExecuteReader();
                while (reader.Read()) salida.Add((byte[])reader[0]);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Barre d'objets] Lecture impossible de la barre d'objets de {characterId} : {ex.Message}");
            }
            return salida;
        }

        /// <summary>La case d'un raccourci (son f2 ; absent = 0, comme tout zéro en proto3).</summary>
        public static int HuecoDe(byte[] atajo)
        {
            foreach (var field in ProtoMessage.Parse(atajo).Fields)
                if (field.FieldNumber == 2 && field.WireType == 0) return (int)field.VarIntValue;
            return 0;
        }

        /// <summary>
        /// Le même raccourci dans une autre case (étape D1b-213) : seul le f2 change, tout le reste repart octet
        /// pour octet, dans l'ordre où il est arrivé.
        /// </summary>
        public static byte[] EnHueco(byte[] atajo, int hueco)
        {
            var salida = Pb.New().VarIfNotZero(2, hueco);
            foreach (var field in ProtoMessage.Parse(atajo).Fields)
            {
                if (field.FieldNumber == 2 && field.WireType == 0) continue;
                switch (field.WireType)
                {
                    case 0: salida.Var(field.FieldNumber, field.VarIntValue); break;
                    case 1: salida.Fixed64(field.FieldNumber, BitConverter.GetBytes(field.Fixed64Value)); break;
                    case 2: salida.Bytes(field.FieldNumber, field.BytesValue); break;
                    case 5: salida.Fixed32(field.FieldNumber, BitConverter.GetBytes(field.Fixed32Value)); break;
                }
            }
            return salida.Build();
        }

        /// <summary>La barre d'objets du personnage, case par case.</summary>
        public static Dictionary<int, byte[]> PorHueco(long characterId)
        {
            var d = new Dictionary<int, byte[]>();
            foreach (var atajo in Leer(characterId)) d[HuecoDe(atajo)] = atajo;
            return d;
        }

        /// <summary>Vide une case (étape D1b-213, iul / iuv / iuz).</summary>
        public static void Quitar(long characterId, int hueco)
            => Guardar(characterId, Pb.New().VarIfNotZero(2, hueco).Build());

        /// <summary>Al borrar un personaje.</summary>
        public static void Olvidar(long characterId)
        {
            try
            {
                using var connection = new SqliteConnection(Conexion);
                connection.Open();
                Asegurar(connection);
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM CharacterItemBar WHERE CharacterId = $c;";
                command.Parameters.AddWithValue("$c", characterId);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Barre d'objets] Impossible d'effacer la barre d'objets de {characterId} : {ex.Message}");
            }
        }
    }
}
