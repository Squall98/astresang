using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Combat
{
    /// <summary>
    /// L'XP d'un grade de monstre que le client 3.6 met à 0 (étape D1b-261e, DV.193).
    /// </summary>
    /// <remarks>
    /// Le client 3.6 met <c>gradeXp = 0</c> à 9 510 grades. À Incarnam, ce sont les monstres célestes de la
    /// sous-zone 536 (2781, 2785, 8017) : un combat gagné n'y donnait aucune XP, alors que l'officiel en donne
    /// à Incarnam. Le serveur ne remplace que ce 0, jamais une XP que le client donne. Dans l'ordre :
    /// <list type="number">
    /// <item>l'XP du même grade (même monstre, même rang, même niveau) dans l'ancien client 2.69, s'il en avait
    /// une (<c>datos\xp_monstres_2.69.json</c>, 41 grades) ;</item>
    /// <item>sinon la médiane des grades connus (client, puis 1.) de la même race et du même niveau ;</item>
    /// <item>sinon, pour un monstre qui n'est pas de quête, la médiane des grades du client du même niveau.</item>
    /// </list>
    /// Jamais pour un boss ni un monstre sans race (les monstres d'essai « [!] »), ni au-delà de
    /// <see cref="CleNiveauMax"/> (les « petits monstres » de DV.193). Le survol du groupe, que le client calcule
    /// lui-même, montre toujours 0.
    /// </remarks>
    internal sealed class ReglagesXpDesMonstres : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(XpDesMonstres.Cle, XpDesMonstres.Module,
                "Un monstre dont le client met l'XP à 0 (Incarnam : les monstres célestes) en donne quand même : celle de " +
                "l'ancien client 2.69, sinon la médiane des monstres de même race et de même niveau, sinon de même niveau. " +
                "Jamais pour un boss ; une XP donnée par le client ne change pas.",
                true);

            yield return Reglage.Nombre(XpDesMonstres.CleNiveauMax, XpDesMonstres.Module,
                "Niveau le plus haut d'un grade de monstre qui reçoit cette XP quand le client met 0 (départ : 20, les monstres d'Incarnam).",
                XpDesMonstres.NiveauMaxDeDepart, 1, 2000);
        }
    }

    /// <summary>Lecture et calcul de l'XP d'un grade que le client met à 0.</summary>
    public static class XpDesMonstres
    {
        public const string Module = "Combats";
        public const string Cle = "monstres.xp_si_client_zero";
        public const string CleNiveauMax = "monstres.xp_si_client_zero.niveau_max";
        public const long NiveauMaxDeDepart = 20;

        /// <summary>Le bit « boss » et le bit « monstre de quête » des m_flags d'un modèle de monstre.</summary>
        public const int BitBoss = 4, BitQuete = 16;

        /// <summary>Un grade tel que le client le décrit.</summary>
        public sealed record Grade(int Monstre, int Rang, int Niveau, int Xp, int Race, bool Boss, bool Quete);

        /// <summary>Un grade de l'ancien client 2.69 (<c>datos\xp_monstres_2.69.json</c>).</summary>
        public sealed record Ancien(int Monstre, int Rang, int Niveau, int Xp);

        /// <summary>L'XP calculée d'un grade à 0, et d'où elle vient (« 2.69 », « race », « niveau »).</summary>
        public sealed record Remplacement(int Niveau, int Xp, string Source);

        private static readonly object Verrou = new();
        private static IReadOnlyDictionary<(int, int), Remplacement>? _table;

        public static bool Actif => ReglagesServeur.Booleen(Cle);
        public static int NiveauMax => (int)ReglagesServeur.Entier(CleNiveauMax);

        /// <summary>
        /// L'XP que donne ce grade : celle du client, ou, si le client met 0 et que le réglage est ouvert,
        /// celle calculée (0 si rien ne la donne).
        /// </summary>
        public static int Pour(int monstre, int rang, int xpDuClient)
        {
            if (xpDuClient != 0 || !Actif) return xpDuClient;
            var table = Table();
            if (!table.TryGetValue((monstre, rang), out var r)) return xpDuClient;
            return r.Niveau <= NiveauMax ? r.Xp : xpDuClient;
        }

        /// <summary>Le remplacement prévu pour ce grade, sans regarder les réglages (null s'il n'y en a pas).</summary>
        public static Remplacement? Prevu(int monstre, int rang)
            => Table().TryGetValue((monstre, rang), out var r) ? r : null;

        /// <summary>Pour les tests : une table donnée (null = relire la base au prochain appel).</summary>
        internal static void Remplacer(IReadOnlyDictionary<(int, int), Remplacement>? table)
        {
            lock (Verrou) _table = table;
        }

        private static IReadOnlyDictionary<(int, int), Remplacement> Table()
        {
            var t = _table;
            if (t != null) return t;
            lock (Verrou)
            {
                if (_table != null) return _table;
                try
                {
                    var grades = LireGrades(DatabaseManager.WorldConnectionString);
                    var anciens = LireAnciens(Path.Combine(Astresang.Launcher.Paths.Root, "datos", "xp_monstres_2.69.json"));
                    _table = Construire(grades, anciens);
                    Console.WriteLine($"[XP monstres] {_table.Count} grades à 0 dans le client reçoivent une XP calculée.");
                }
                catch (Exception ex) when (ex is SqliteException or IOException or JsonException or InvalidOperationException)
                {
                    Console.WriteLine($"[XP monstres] table illisible, l'XP du client reste telle quelle : {ex.Message}");
                    _table = new Dictionary<(int, int), Remplacement>();
                }
                return _table;
            }
        }

        /// <summary>
        /// Le calcul : pour chaque grade à 0 (hors boss et monstres sans race), l'XP du 2.69, sinon la médiane de
        /// même race et même niveau, sinon (pas de quête) la médiane de même niveau.
        /// </summary>
        public static IReadOnlyDictionary<(int, int), Remplacement> Construire(IEnumerable<Grade> grades, IEnumerable<Ancien> anciens)
        {
            var liste = grades.ToList();
            var vieux = new Dictionary<(int, int), Ancien>();
            foreach (var a in anciens)
                if (a.Xp > 0) vieux[(a.Monstre, a.Rang)] = a;

            int Du269(Grade g) => g.Xp == 0 && vieux.TryGetValue((g.Monstre, g.Rang), out var a) && a.Niveau == g.Niveau ? a.Xp : 0;

            var parRaceNiveau = new Dictionary<(int, int), List<int>>();
            var parNiveau = new Dictionary<int, List<int>>();
            foreach (var g in liste)
            {
                int xp = g.Xp > 0 ? g.Xp : Du269(g);
                if (xp <= 0) continue;
                Ajouter(parRaceNiveau, (g.Race, g.Niveau), xp);
                if (g.Xp > 0) Ajouter(parNiveau, g.Niveau, xp);
            }

            var table = new Dictionary<(int, int), Remplacement>();
            foreach (var g in liste)
            {
                if (g.Xp != 0 || g.Boss || g.Race < 0) continue;
                int ancien = Du269(g);
                if (ancien > 0)
                    table[(g.Monstre, g.Rang)] = new Remplacement(g.Niveau, ancien, "2.69");
                else if (parRaceNiveau.TryGetValue((g.Race, g.Niveau), out var memeRace))
                    table[(g.Monstre, g.Rang)] = new Remplacement(g.Niveau, Mediane(memeRace), "race");
                else if (!g.Quete && parNiveau.TryGetValue(g.Niveau, out var memeNiveau))
                    table[(g.Monstre, g.Rang)] = new Remplacement(g.Niveau, Mediane(memeNiveau), "niveau");
            }
            return table;
        }

        /// <summary>La médiane ; entre deux valeurs du milieu, leur moyenne arrondie au-dessus.</summary>
        public static int Mediane(IReadOnlyCollection<int> valeurs)
        {
            var v = valeurs.OrderBy(x => x).ToArray();
            int n = v.Length;
            if (n == 0) return 0;
            return n % 2 == 1 ? v[n / 2] : (int)(((long)v[n / 2 - 1] + v[n / 2] + 1) / 2);
        }

        private static void Ajouter<TCle>(Dictionary<TCle, List<int>> d, TCle cle, int xp) where TCle : notnull
        {
            if (!d.TryGetValue(cle, out var l)) d[cle] = l = new List<int>();
            l.Add(xp);
        }

        /// <summary>Les grades du client (table Monsters) avec la race et les m_flags du modèle (MonsterTemplates).</summary>
        internal static List<Grade> LireGrades(string chaine)
        {
            using var cx = new SqliteConnection(chaine);
            cx.Open();

            var modeles = new Dictionary<int, (int Race, int Flags)>();
            using (var cmd = cx.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, Data FROM MonsterTemplates;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(1)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(r.GetString(1));
                        var e = doc.RootElement;
                        int race = e.TryGetProperty("race", out var ra) && ra.TryGetInt32(out int rv) ? rv : -1;
                        int flags = e.TryGetProperty("m_flags", out var f) && f.TryGetInt32(out int fv) ? fv : 0;
                        modeles[r.GetInt32(0)] = (race, flags);
                    }
                    catch (JsonException) { }
                }
            }

            var grades = new List<Grade>();
            using (var cmd = cx.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, Grades FROM Monsters;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(1)) continue;
                    int id = r.GetInt32(0);
                    var (race, flags) = modeles.TryGetValue(id, out var m) ? m : (-1, 0);
                    try
                    {
                        using var doc = JsonDocument.Parse(r.GetString(1));
                        var racine = doc.RootElement;
                        if (racine.ValueKind == JsonValueKind.Object && racine.TryGetProperty("Array", out var a)) racine = a;
                        if (racine.ValueKind != JsonValueKind.Array) continue;
                        int rang = 0;
                        foreach (var g in racine.EnumerateArray())
                        {
                            int niveau = g.TryGetProperty("level", out var l) && l.TryGetInt32(out int lv) ? lv : 1;
                            // Comme DatabaseManager.GetMonsterGradeStats : sans le champ, 100 (pas un 0 à remplacer).
                            int xp = g.TryGetProperty("gradeXp", out var x) && x.TryGetInt32(out int xv) ? xv : 100;
                            grades.Add(new Grade(id, rang++, niveau, xp, race, (flags & BitBoss) != 0, (flags & BitQuete) != 0));
                        }
                    }
                    catch (JsonException) { }
                }
            }
            return grades;
        }

        /// <summary>Les grades du 2.69 ; un fichier absent donne une liste vide.</summary>
        internal static List<Ancien> LireAnciens(string fichier)
        {
            if (!File.Exists(fichier)) return new List<Ancien>();
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            var liste = new List<Ancien>();
            foreach (var e in doc.RootElement.EnumerateArray())
                liste.Add(new Ancien(e.GetProperty("monstre").GetInt32(), e.GetProperty("grade").GetInt32(),
                                     e.GetProperty("niveau").GetInt32(), e.GetProperty("xp").GetInt32()));
            return liste;
        }
    }
}
