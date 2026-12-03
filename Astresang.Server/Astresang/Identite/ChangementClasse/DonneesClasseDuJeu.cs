using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// Les données du changement de classe prises dans le jeu (étape D1b-295) : aspects et têtes du client
    /// (<c>BreedLookTable</c>, <c>HeadTable</c>, utilisés tels quels), sorts de <c>SpellVariants</c>, conditions des
    /// objets de <c>ItemTemplates</c>, capital de <c>CapitalCaracteristiques</c>.
    /// </summary>
    public sealed class DonneesClasseDuJeu : IDonneesClasse
    {
        public static readonly DonneesClasseDuJeu Instance = new();

        private readonly ConcurrentDictionary<int, string> _conditions = new();

        public bool Jouable(int classe, int sexe)
            => classe > 0 && classe != MoteurChangementClasse.ClasseDesSortsCommuns
               && BreedLookTable.Get(classe, sexe) != null
               && DatabaseManager.GetBreedSpellIds(classe).Count > 0;

        public int TeteParDefaut(int classe, int sexe) => HeadTable.DefaultHeadId(classe, sexe);

        public string Aspect(int classe, int sexe, int tete, long personnage)
            => Convert.ToHexString(BreedLookTable.BuildLook(classe, sexe, tete, null, personnage));

        public IReadOnlyCollection<int> SortsDeLaClasse(int classe) => DatabaseManager.GetBreedSpellIds(classe);

        public int Capital(int niveau) => CapitalCaracteristiques.DuNiveau(niveau);

        public string Conditions(int modele)
        {
            if (_conditions.TryGetValue(modele, out var connues)) return connues;
            string lues = "";
            try
            {
                using var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connexion.Open();
                using var commande = connexion.CreateCommand();
                commande.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $id;";
                commande.Parameters.AddWithValue("$id", modele);
                if (commande.ExecuteScalar() is string data && data.Length > 0)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(data);
                    if (doc.RootElement.TryGetProperty("criterions", out var c)
                        && c.ValueKind == System.Text.Json.JsonValueKind.String)
                        lues = c.GetString() ?? "";
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Classe] Conditions du modèle {modele} illisibles : {ex.Message}");
            }
            _conditions[modele] = lues;
            return lues;
        }
    }
}
