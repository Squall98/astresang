using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.ComptesDeJeu
{
    /// <summary>Un personnage, tel que la fiche du compte le montre.</summary>
    public sealed record PersonnageVu(long Id, string Nom, int Classe, int Niveau, string DerniereConnexion);

    /// <summary>Les personnages des comptes, dans <c>world.db</c>. Le vrai lit la base ; les tests donnent le leur.</summary>
    public interface IPersonnagesComptes
    {
        IReadOnlyList<PersonnageVu> De(long compte);

        /// <summary>Les comptes dont un personnage porte ce nom (une partie suffit).</summary>
        IReadOnlyList<long> ComptesDuNom(string nom);

        /// <summary>Supprime le personnage, comme le jeu le fait (ses objets, sa guilde…).</summary>
        bool Supprimer(long personnage, long compte);
    }

    internal sealed class PersonnagesDuMonde : IPersonnagesComptes
    {
        public IReadOnlyList<PersonnageVu> De(long compte)
            => DatabaseManager.GetCharactersByAccountId(compte)
                .Select(p => new PersonnageVu(p.Id, p.Name, p.Breed, p.Level, p.LastConnection ?? ""))
                .ToList();

        public IReadOnlyList<long> ComptesDuNom(string nom)
        {
            nom = (nom ?? "").Trim();
            if (nom.Length < 2) return Array.Empty<long>();
            var comptes = new List<long>();
            try
            {
                using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT DISTINCT AccountId FROM Characters WHERE LOWER(Name) LIKE $n ESCAPE '\\' LIMIT 200;";
                q.Parameters.AddWithValue("$n", "%" + nom.ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
                using var r = q.ExecuteReader();
                while (r.Read()) comptes.Add(r.GetInt64(0));
            }
            catch (SqliteException ex)
            {
                Console.WriteLine($"[Fiches des comptes] Recherche de personnage : {ex.Message}");
            }
            return comptes;
        }

        public bool Supprimer(long personnage, long compte) => DatabaseManager.DeleteCharacter(personnage, compte).Length > 0;
    }
}
