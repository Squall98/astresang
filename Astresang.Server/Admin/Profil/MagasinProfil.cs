using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.ProfilPublic
{
    /// <summary>Un personnage tel que le profil le connaît : jamais sa fortune.</summary>
    public sealed record PersonnageProfil(long Id, long Compte, string Nom, int Classe, int Sexe, int Niveau, long? Guilde, string GuildeNom, int GuildeNiveau);

    public sealed record LigneNiveau(int Rang, string Nom, int Classe, int Sexe, int Niveau, string? Guilde);

    public sealed record LigneGuilde(int Rang, string Nom, int Niveau, int Membres);

    public sealed record ObjetPorte(int Gid, string Nom, int Position);

    /// <summary>Qui regarde, par rapport au joueur du profil.</summary>
    public enum Relation { Inconnu = 0, Guilde = 1, Ami = 2, Proprietaire = 3 }

    /// <summary>
    /// La base du profil public et des classements (étape D4-13) : lit les personnages et les guildes dans <c>world.db</c>, les
    /// comptes dans <c>auth.db</c>, et garde les réglages de confidentialité de chaque personnage dans <c>ProfilConfidentialite</c>
    /// (world.db, créée au premier usage, notée « profil-1 » dans <c>AstresangMigrations</c>, ajout seul).
    /// La colonne <c>Kamas</c> n'est jamais lue ici (S7.5 : la fortune n'est jamais visible).
    /// </summary>
    public sealed class MagasinProfil
    {
        private const string Migration = "profil-1";

        private const string Tables = @"
            CREATE TABLE IF NOT EXISTS ProfilConfidentialite (
                Personnage INTEGER NOT NULL,
                Bloc TEXT NOT NULL,
                Audience TEXT NOT NULL,
                ModifieLe TEXT NOT NULL,
                PRIMARY KEY (Personnage, Bloc)
            );";

        private readonly string _monde;
        private readonly string _comptes;
        private readonly Func<int, string> _nomObjet;
        private readonly object _verrou = new();
        private volatile bool _pret;

        /// <summary>La dernière place d'équipement porté (<c>Equipment.LastWornSlot</c>).</summary>
        public int DernierePlacePortee { get; init; } = Managers.Equipment.LastWornSlot;

        public MagasinProfil(string monde, string comptes, Func<int, string>? nomObjet = null)
        {
            _monde = monde;
            _comptes = comptes;
            _nomObjet = nomObjet ?? (_ => "");
        }

        private SqliteConnection Monde()
        {
            var c = new SqliteConnection(_monde);
            c.Open();
            if (!_pret) Preparer(c);
            return c;
        }

        private SqliteConnection Comptes()
        {
            var c = new SqliteConnection(_comptes);
            c.Open();
            return c;
        }

        private void Preparer(SqliteConnection c)
        {
            lock (_verrou)
            {
                if (_pret) return;
                using var q = c.CreateCommand();
                q.CommandText = "CREATE TABLE IF NOT EXISTS AstresangMigrations (Name TEXT PRIMARY KEY, AppliedAt TEXT NOT NULL);" + Tables +
                                "INSERT OR IGNORE INTO AstresangMigrations (Name, AppliedAt) VALUES ($n, $q);";
                q.Parameters.AddWithValue("$n", Migration);
                q.Parameters.AddWithValue("$q", DateTimeOffset.UtcNow.ToString("O"));
                q.ExecuteNonQuery();
                _pret = true;
            }
        }

        private static bool Colonne(SqliteConnection c, string table, string colonne)
        {
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT 1 FROM pragma_table_info('{table}') WHERE name = $c;";
            q.Parameters.AddWithValue("$c", colonne);
            return q.ExecuteScalar() != null;
        }

        private static bool Table(SqliteConnection c, string table)
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $t;";
            q.Parameters.AddWithValue("$t", table);
            return q.ExecuteScalar() != null;
        }

        // ─── Les comptes à part : test et staff (S2.11) ─────────────────────────────────────

        /// <summary>Les comptes de test (étiquette <c>CompteTest</c>).</summary>
        public HashSet<long> ComptesDeTest() => ComptesOu("IFNULL(CompteTest, 0) <> 0", "CompteTest");

        /// <summary>
        /// Les comptes du staff : un rôle en jeu au-dessus du joueur (<c>Role</c> &gt; 1 ; 1 = joueur, la valeur par défaut de
        /// la colonne et de toute inscription, comme dans <c>MagasinDroits</c> et <c>MagasinFiches</c>) ou un rôle du staff
        /// choisi (<c>RoleStaff</c>). Étape D1b-183 : « &gt; 0 » cachait tous les joueurs des classements et des profils.
        /// </summary>
        public HashSet<long> ComptesDuStaff()
        {
            var staff = ComptesOu("IFNULL(Role, 1) > 1", "Role");
            staff.UnionWith(ComptesOu("RoleStaff IS NOT NULL", "RoleStaff"));
            return staff;
        }

        private HashSet<long> ComptesOu(string condition, string colonne)
        {
            var l = new HashSet<long>();
            using var c = Comptes();
            if (!Colonne(c, "Accounts", colonne)) return l;
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT Id FROM Accounts WHERE {condition};";
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(r.GetInt64(0));
            return l;
        }

        /// <summary>Hors classement : comptes de test et staff [S2.11, S7.4].</summary>
        public HashSet<long> HorsClassement()
        {
            var h = ComptesDeTest();
            h.UnionWith(ComptesDuStaff());
            return h;
        }

        // ─── Les classements ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Le classement par niveau : niveau, puis expérience, puis le plus ancien. Ni test ni staff. La guilde n'est montrée que si
        /// le joueur la laisse voir à tout le monde.
        /// </summary>
        public List<LigneNiveau> ClassementNiveau(int max, Func<string, string> defaut)
        {
            var hors = HorsClassement();
            var lignes = new List<LigneNiveau>();
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT ch.Id, ch.AccountId, ch.Name, ch.Breed, IFNULL(ch.Sex, 0), ch.Level, g.Name " +
                            "FROM Characters ch LEFT JOIN GuildMembers gm ON gm.CharacterId = ch.Id LEFT JOIN Guilds g ON g.Id = gm.GuildId " +
                            "ORDER BY ch.Level DESC, IFNULL(ch.Experience, 0) DESC, ch.Id ASC;";
            using var r = q.ExecuteReader();
            var guildes = new List<(long Id, int Index, string Nom)>();
            while (r.Read() && lignes.Count < max)
            {
                if (hors.Contains(r.GetInt64(1))) continue;
                string? guilde = r.IsDBNull(6) ? null : r.GetString(6);
                lignes.Add(new LigneNiveau(lignes.Count + 1, r.GetString(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), null));
                if (guilde != null) guildes.Add((r.GetInt64(0), lignes.Count - 1, guilde));
            }
            r.Close();
            if (guildes.Count == 0) return lignes;
            var reglees = AudiencesDuBloc(c, guildes.Select(g => g.Id), BlocsProfil.Guilde);
            foreach (var g in guildes)
            {
                string a = reglees.TryGetValue(g.Id, out var x) ? x : defaut(BlocsProfil.Guilde);
                if (a == Audiences.Tous) lignes[g.Index] = lignes[g.Index] with { Guilde = g.Nom };
            }
            return lignes;
        }

        /// <summary>Le classement des guildes : niveau, puis expérience. Une guilde ne compte que ses membres hors test et staff ; sans eux, absente.</summary>
        public List<LigneGuilde> ClassementGuildes(int max)
        {
            var hors = HorsClassement();
            using var c = Monde();
            var membres = new Dictionary<long, int>();
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT gm.GuildId, ch.AccountId FROM GuildMembers gm JOIN Characters ch ON ch.Id = gm.CharacterId;";
                using var r = q.ExecuteReader();
                while (r.Read())
                    if (!hors.Contains(r.GetInt64(1)))
                        membres[r.GetInt64(0)] = membres.TryGetValue(r.GetInt64(0), out int n) ? n + 1 : 1;
            }
            var lignes = new List<LigneGuilde>();
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT Id, Name, Level FROM Guilds ORDER BY Level DESC, IFNULL(Experience, 0) DESC, Id ASC;";
                using var r = q.ExecuteReader();
                while (r.Read() && lignes.Count < max)
                    if (membres.TryGetValue(r.GetInt64(0), out int n) && n > 0)
                        lignes.Add(new LigneGuilde(lignes.Count + 1, r.GetString(1), r.GetInt32(2), n));
            }
            return lignes;
        }

        // ─── Le personnage ──────────────────────────────────────────────────────────────────

        private const string ChampsPersonnage =
            "SELECT ch.Id, ch.AccountId, ch.Name, ch.Breed, IFNULL(ch.Sex, 0), ch.Level, g.Id, IFNULL(g.Name, ''), IFNULL(g.Level, 0) " +
            "FROM Characters ch LEFT JOIN GuildMembers gm ON gm.CharacterId = ch.Id LEFT JOIN Guilds g ON g.Id = gm.GuildId ";

        private static PersonnageProfil LirePersonnage(SqliteDataReader r) => new(
            r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5),
            r.IsDBNull(6) ? null : r.GetInt64(6), r.GetString(7), r.GetInt32(8));

        /// <summary>Le personnage de ce nom (sans tenir compte des majuscules), ou null.</summary>
        public PersonnageProfil? Personnage(string nom)
        {
            if (string.IsNullOrWhiteSpace(nom)) return null;
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = ChampsPersonnage + "WHERE ch.Name = $n COLLATE NOCASE LIMIT 1;";
            q.Parameters.AddWithValue("$n", nom.Trim());
            using var r = q.ExecuteReader();
            return r.Read() ? LirePersonnage(r) : null;
        }

        /// <summary>Les personnages d'un compte, du plus haut niveau au plus bas.</summary>
        public List<PersonnageProfil> PersonnagesDuCompte(long compte)
        {
            var l = new List<PersonnageProfil>();
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = ChampsPersonnage + "WHERE ch.AccountId = $c ORDER BY ch.Level DESC, ch.Id ASC;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(LirePersonnage(r));
            return l;
        }

        /// <summary>Les guildes où le compte a au moins un personnage.</summary>
        public HashSet<long> GuildesDuCompte(long compte)
        {
            var l = new HashSet<long>();
            if (compte <= 0) return l;
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT DISTINCT gm.GuildId FROM GuildMembers gm JOIN Characters ch ON ch.Id = gm.CharacterId WHERE ch.AccountId = $c;";
            q.Parameters.AddWithValue("$c", compte);
            using var r = q.ExecuteReader();
            while (r.Read()) l.Add(r.GetInt64(0));
            return l;
        }

        /// <summary>
        /// Le compte <paramref name="proprietaire"/> a-t-il <paramref name="visiteur"/> dans ses amis (liste « amis » du jeu,
        /// <c>ContactsSociaux</c>, étape D1b-31), sans l'avoir mis dans ses ennemis ? C'est le joueur du profil qui choisit ses amis.
        /// </summary>
        public bool EstAmi(long proprietaire, long visiteur)
        {
            if (proprietaire <= 0 || visiteur <= 0 || proprietaire == visiteur) return false;
            using var c = Monde();
            if (!Table(c, "ContactsSociaux")) return false;
            using var q = c.CreateCommand();
            q.CommandText = "SELECT " +
                            "EXISTS(SELECT 1 FROM ContactsSociaux WHERE Compte = $p AND Cible = $v AND Genre = 1) AND " +
                            "NOT EXISTS(SELECT 1 FROM ContactsSociaux WHERE Compte = $p AND Cible = $v AND Genre = 2);";
            q.Parameters.AddWithValue("$p", proprietaire);
            q.Parameters.AddWithValue("$v", visiteur);
            return Convert.ToInt64(q.ExecuteScalar()) != 0;
        }

        /// <summary>Ce qu'est le visiteur pour ce personnage : propriétaire, ami, de sa guilde, ou inconnu (le plus proche l'emporte).</summary>
        public Relation RelationDe(PersonnageProfil p, long visiteur)
        {
            if (visiteur <= 0) return Relation.Inconnu;
            if (visiteur == p.Compte) return Relation.Proprietaire;
            if (EstAmi(p.Compte, visiteur)) return Relation.Ami;
            if (p.Guilde is long g && GuildesDuCompte(visiteur).Contains(g)) return Relation.Guilde;
            return Relation.Inconnu;
        }

        /// <summary>
        /// Le visiteur voit-il un bloc réglé sur cette audience ? « Amis » : ses amis seulement. « Guilde » : sa guilde, et ses amis
        /// (un cercle plus large que les amis seuls n'aurait pas de sens si l'ami en était exclu). Le propriétaire voit tout.
        /// </summary>
        public static bool Voit(string audience, Relation relation) => relation switch
        {
            Relation.Proprietaire => true,
            _ => audience switch
            {
                Audiences.Tous => true,
                Audiences.Guilde => relation is Relation.Guilde or Relation.Ami,
                Audiences.Amis => relation == Relation.Ami,
                _ => false,
            },
        };

        // ─── La confidentialité ─────────────────────────────────────────────────────────────

        private static Dictionary<long, string> AudiencesDuBloc(SqliteConnection c, IEnumerable<long> personnages, string bloc)
        {
            var d = new Dictionary<long, string>();
            var ids = personnages.Distinct().ToList();
            if (ids.Count == 0) return d;
            using var q = c.CreateCommand();
            var noms = new List<string>();
            for (int i = 0; i < ids.Count; i++)
            {
                noms.Add("$p" + i);
                q.Parameters.AddWithValue("$p" + i, ids[i]);
            }
            q.CommandText = $"SELECT Personnage, Audience FROM ProfilConfidentialite WHERE Bloc = $b AND Personnage IN ({string.Join(",", noms)});";
            q.Parameters.AddWithValue("$b", bloc);
            using var r = q.ExecuteReader();
            while (r.Read())
                if (Audiences.Connue(r.GetString(1))) d[r.GetInt64(0)] = r.GetString(1);
            return d;
        }

        /// <summary>L'audience de chaque bloc du personnage : son choix, sinon la valeur par défaut.</summary>
        public Dictionary<string, string> AudiencesDe(long personnage, Func<string, string> defaut)
        {
            var d = BlocsProfil.Liste.ToDictionary(b => b, defaut, StringComparer.Ordinal);
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Bloc, Audience FROM ProfilConfidentialite WHERE Personnage = $p;";
            q.Parameters.AddWithValue("$p", personnage);
            using var r = q.ExecuteReader();
            while (r.Read())
                if (BlocsProfil.Connu(r.GetString(0)) && Audiences.Connue(r.GetString(1))) d[r.GetString(0)] = r.GetString(1);
            return d;
        }

        /// <summary>Change l'audience d'un bloc. Faux si le personnage n'est pas à ce compte, ou si le bloc ou l'audience n'existe pas.</summary>
        public bool Changer(long compte, long personnage, string bloc, string audience)
        {
            if (!BlocsProfil.Connu(bloc) || !Audiences.Connue(audience)) return false;
            using var c = Monde();
            using (var v = c.CreateCommand())
            {
                v.CommandText = "SELECT 1 FROM Characters WHERE Id = $p AND AccountId = $c;";
                v.Parameters.AddWithValue("$p", personnage);
                v.Parameters.AddWithValue("$c", compte);
                if (v.ExecuteScalar() == null) return false;
            }
            using var q = c.CreateCommand();
            q.CommandText = "INSERT INTO ProfilConfidentialite (Personnage, Bloc, Audience, ModifieLe) VALUES ($p, $b, $a, $q) " +
                            "ON CONFLICT (Personnage, Bloc) DO UPDATE SET Audience = excluded.Audience, ModifieLe = excluded.ModifieLe;";
            q.Parameters.AddWithValue("$p", personnage);
            q.Parameters.AddWithValue("$b", bloc);
            q.Parameters.AddWithValue("$a", audience);
            q.Parameters.AddWithValue("$q", DateTimeOffset.UtcNow.ToString("O"));
            q.ExecuteNonQuery();
            return true;
        }

        // ─── Les blocs ──────────────────────────────────────────────────────────────────────

        /// <summary>L'équipement porté (places 0 à <see cref="DernierePlacePortee"/>), par place.</summary>
        public List<ObjetPorte> Equipement(long personnage)
        {
            var l = new List<ObjetPorte>();
            using var c = Monde();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Gid, Position FROM CharacterItems WHERE CharacterId = $p AND Position >= 0 AND Position <= $max ORDER BY Position, Uid;";
            q.Parameters.AddWithValue("$p", personnage);
            q.Parameters.AddWithValue("$max", DernierePlacePortee);
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                int gid = r.GetInt32(0);
                string nom;
                try { nom = _nomObjet(gid) ?? ""; } catch (Exception) { nom = ""; }
                l.Add(new ObjetPorte(gid, nom, r.GetInt32(1)));
            }
            return l;
        }

        /// <summary>Le nombre de succès obtenus.</summary>
        public int NombreDeSucces(long personnage)
        {
            using var c = Monde();
            if (!Table(c, "CharacterAchievements")) return 0;
            using var q = c.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM CharacterAchievements WHERE CharacterId = $p;";
            q.Parameters.AddWithValue("$p", personnage);
            return Convert.ToInt32(q.ExecuteScalar());
        }
    }
}
