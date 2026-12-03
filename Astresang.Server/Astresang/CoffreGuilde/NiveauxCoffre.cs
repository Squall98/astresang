using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Ce que le niveau de la guilde ouvre dans le coffre (étape D1b-73), d'après les récompenses de
    /// niveau du client 3.6.10.11 (<c>GuildLevelRewards</c>, « Onglet de Coffre » aux niveaux 3, 7 et 11 ;
    /// le premier onglet dès le niveau 1) et le texte du client « Vous ne pouvez que retirer des objets
    /// du coffre jusqu'au prochain niveau de guilde ». Réglage <c>coffre_guilde.niveaux_onglets</c> :
    /// le niveau de guilde qui ouvre chaque onglet, dans l'ordre (« 1,1,1,1 » : tout ouvert dès le départ).
    ///
    /// Un onglet fermé par le niveau n'est jamais vidé : ce qu'il contient se voit et se retire (le
    /// droit du rang reste exigé), mais on n'y dépose plus rien.
    /// </summary>
    public static class NiveauxCoffre
    {
        /// <summary>La valeur de départ (officielle) du réglage.</summary>
        public const string Officiel = "1,3,7,11";

        /// <summary>Le niveau de la guilde (lu en base ; 1 si elle est introuvable).</summary>
        public static Func<long, int> NiveauDe { get; set; } = NiveauEnBase;

        private static int NiveauEnBase(long guilde)
        {
            try
            {
                foreach (var g in GuildStore.AllGuilds()) if (g.Id == guilde) return Math.Max(1, g.Level);
                return 1;   // guilde introuvable : le niveau de départ (le premier onglet reste ouvert)
            }
            catch
            {
                return int.MaxValue;   // base illisible : on ne ferme rien (comme avant l'étape)
            }
        }

        /// <summary>Lit « 1,3,7,11 » (valeurs absentes ou fausses : celles de l'officiel).</summary>
        public static int[] Lire(string? texte)
        {
            var officiel = Officiel.Split(',').Select(int.Parse).ToArray();
            var lus = (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var sortie = new int[DroitsCoffre.NombreOnglets];
            for (int i = 0; i < sortie.Length; i++)
                sortie[i] = i < lus.Length && int.TryParse(lus[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1
                    ? n
                    : officiel[i];
            return sortie;
        }

        /// <summary>Le niveau de guilde qui ouvre cet onglet (1 à 4).</summary>
        public static int Requis(int onglet)
        {
            if (onglet < 1 || onglet > DroitsCoffre.NombreOnglets) return int.MaxValue;
            return Lire(ReglagesCoffreGuilde.NiveauxOnglets())[onglet - 1];
        }

        /// <summary>Cet onglet accepte-t-il des dépôts pour cette guilde ?</summary>
        public static bool Ouvert(long guilde, int onglet) => NiveauDe(guilde) >= Requis(onglet);
    }

    /// <summary>
    /// Les types d'objets (étape D1b-73). Le client grise « Déplacer l'objet vers › Coffre : … » si le
    /// type de l'objet n'est pas dans la liste <c>dropTypeLimitation</c> de l'onglet visé
    /// (<c>GuildChestStorageUI.IsTransferTabDisabled</c> : <c>List.Contains(item.typeId)</c>). Un
    /// onglet sans restriction doit donc envoyer <b>tous</b> les types (liste vide = tout grisé, c'était
    /// le défaut de D1b-17).
    /// </summary>
    public static class TypesObjets
    {
        private static readonly object Verrou = new();
        private static List<int>? _tous;
        private static readonly Dictionary<int, int> _types = new();

        /// <summary>Tous les types d'objets du jeu (ItemTemplates.Type), lus une fois.</summary>
        public static Func<IReadOnlyList<int>> Tous { get; set; } = TousEnBase;

        /// <summary>Le type d'un objet (0 : inconnu).</summary>
        public static Func<int, int> TypeDe { get; set; } = TypeEnBase;

        private static IReadOnlyList<int> TousEnBase()
        {
            lock (Verrou)
            {
                if (_tous != null) return _tous;
                var l = new List<int>();
                try
                {
                    using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                    c.Open();
                    using var t = c.CreateCommand();
                    t.CommandText = "SELECT DISTINCT Type FROM ItemTemplates WHERE Type > 0 ORDER BY Type;";
                    using var r = t.ExecuteReader();
                    while (r.Read()) l.Add(r.GetInt32(0));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Coffre de guilde] Types d'objets illisibles : {ex.Message}");
                }
                if (l.Count > 0) _tous = l;
                return l;
            }
        }

        private static int TypeEnBase(int gid)
        {
            lock (Verrou) if (_types.TryGetValue(gid, out int t)) return t;
            int type = 0;
            try
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT Type FROM ItemTemplates WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", gid);
                if (cmd.ExecuteScalar() is long v) type = (int)v;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Coffre de guilde] Type de l'objet {gid} illisible : {ex.Message}");
                return 0;
            }
            lock (Verrou) _types[gid] = type;
            return type;
        }

        /// <summary>Cet objet peut-il aller dans un onglet limité à <paramref name="permis"/> (vide : tout) ?</summary>
        public static bool Accepte(IReadOnlyCollection<int> permis, int gid)
        {
            if (permis.Count == 0) return true;
            int type = TypeDe(gid);
            return type == 0 || permis.Contains(type);   // type inconnu : on ne bloque pas
        }
    }
}
