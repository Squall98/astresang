using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Expeditions;

internal sealed class ContratsExpedition(string connexion)
{
    internal static ContratsExpedition Monde { get; } = new(DatabaseManager.WorldConnectionString);

    internal sealed record Actif(long Personnage, int Contrat, long Salle, long Hall, string Jeton);

    internal void Initialiser()
    {
        using var c = Ouvrir();
        using var sql = c.CreateCommand();
        sql.CommandText = """
            CREATE TABLE IF NOT EXISTS ContratsExpedition (
                Personnage INTEGER PRIMARY KEY,
                Guilde INTEGER NOT NULL,
                Adhesion INTEGER NOT NULL,
                Contrat INTEGER NOT NULL,
                Salle INTEGER NOT NULL DEFAULT 0,
                Hall INTEGER NOT NULL DEFAULT 0,
                Jeton TEXT NOT NULL
            );
            """;
        sql.ExecuteNonQuery();
    }

    internal bool Membre(long personnage)
    {
        using var c = Ouvrir();
        using var sql = c.CreateCommand();
        sql.CommandText = "SELECT 1 FROM GuildMembers WHERE CharacterId = $p;";
        sql.Parameters.AddWithValue("$p", personnage);
        return sql.ExecuteScalar() != null;
    }

    internal Actif? Lire(long personnage)
    {
        using var c = Ouvrir();
        using var sql = c.CreateCommand();
        sql.CommandText = """
            SELECT Contrat, Salle, Hall, Jeton FROM ContratsExpedition
            WHERE Personnage = $p AND
                EXISTS (SELECT 1 FROM GuildMembers WHERE CharacterId = Personnage
                        AND GuildId = Guilde AND JoinedUtcMs = Adhesion);
            """;
        sql.Parameters.AddWithValue("$p", personnage);
        using var r = sql.ExecuteReader();
        return r.Read() ? new Actif(personnage, r.GetInt32(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3)) : null;
    }

    internal void Choisir(long personnage, int contrat)
    {
        using var c = Ouvrir();
        using var sql = c.CreateCommand();
        sql.CommandText = """
            INSERT INTO ContratsExpedition (Personnage, Guilde, Adhesion, Contrat, Jeton)
            SELECT CharacterId, GuildId, JoinedUtcMs, $contrat, $jeton FROM GuildMembers WHERE CharacterId = $p
            ON CONFLICT(Personnage) DO UPDATE SET Guilde = excluded.Guilde, Adhesion = excluded.Adhesion,
                Contrat = excluded.Contrat, Jeton = excluded.Jeton, Salle = 0, Hall = 0
            WHERE Guilde <> excluded.Guilde OR Adhesion <> excluded.Adhesion OR Contrat <> excluded.Contrat;
            """;
        sql.Parameters.AddWithValue("$p", personnage);
        sql.Parameters.AddWithValue("$contrat", contrat);
        sql.Parameters.AddWithValue("$jeton", Guid.NewGuid().ToString("N"));
        sql.ExecuteNonQuery();
    }

    internal bool Noter(Actif actif, long salle, long hall)
        => Modifier(actif, "UPDATE ContratsExpedition SET Salle = $salle, Hall = $hall", salle, hall);

    internal bool Consommer(Actif actif)
        => Modifier(actif, "DELETE FROM ContratsExpedition", 0, 0);

    private bool Modifier(Actif actif, string operation, long salle, long hall)
    {
        using var c = Ouvrir();
        using var sql = c.CreateCommand();
        sql.CommandText = operation + """

            WHERE Personnage = $p AND Jeton = $jeton AND Salle = $avant AND Hall = $origine
              AND EXISTS (SELECT 1 FROM GuildMembers WHERE CharacterId = Personnage
                          AND GuildId = Guilde AND JoinedUtcMs = Adhesion);
            """;
        sql.Parameters.AddWithValue("$p", actif.Personnage);
        sql.Parameters.AddWithValue("$jeton", actif.Jeton);
        sql.Parameters.AddWithValue("$avant", actif.Salle);
        sql.Parameters.AddWithValue("$origine", actif.Hall);
        sql.Parameters.AddWithValue("$salle", salle);
        sql.Parameters.AddWithValue("$hall", hall);
        return sql.ExecuteNonQuery() == 1;
    }

    private SqliteConnection Ouvrir()
    {
        var c = new SqliteConnection(connexion);
        try { c.Open(); return c; }
        catch { c.Dispose(); throw; }
    }
}
