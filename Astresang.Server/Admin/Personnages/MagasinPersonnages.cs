using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.FichesPersonnages
{
    /// <summary>Ce dont le magasin a besoin du reste du serveur. Le vrai lit le monde ; les tests donnent le leur.</summary>
    public sealed class MondePersonnages
    {
        /// <summary>Les effets d'un objet neuf, au plus haut (comme la commande .item), ou null si l'objet n'existe pas.</summary>
        public Func<int, string?> EffetsParfaits { get; init; } =
            gid => DatabaseManager.TryGetItemTemplateEffects(gid, out string e) ? e : null;

        /// <summary>Les effets d'un objet neuf tirés au hasard comme un craft, ou null si l'objet n'existe pas.</summary>
        public Func<int, string?> EffetsAleatoires { get; init; } = gid =>
        {
            var modele = Forgemagic.TemplateOf(gid);
            return modele == null ? null : Forgemagic.Serialize(Forgemagic.Roll(modele, Random.Shared));
        };

        /// <summary>En combien de lignes ranger N objets de ce modèle (étape D1b-80 : un familier par ligne, D1b-75).</summary>
        public Func<int, int, int> Lignes { get; init; } = (gid, n) => Ajouts.Familiers.EmpilageFamiliers.Lignes(gid, n);

        /// <summary>Les effets d'un objet neuf donné hors session (étape D1b-80 : familier au niveau de départ, D1b-68).</summary>
        public Func<int, string, string> Naissance { get; init; } = (gid, e) => Ajouts.Familiers.NaissanceFamiliers.EffetsNeufs(gid, e) ?? e;

        /// <summary>Le plus haut de chaque ligne du modèle (la forge « parfaite »), ou null.</summary>
        public Func<int, IReadOnlyDictionary<int, int>?> MaximaDuModele { get; init; } = gid =>
        {
            var modele = Forgemagic.TemplateOf(gid);
            if (modele == null) return null;
            var max = new Dictionary<int, int>();
            foreach (var l in modele.Lines) max.TryAdd(l.Effect, l.Max);
            return max;
        };

        /// <summary>Un numéro d'objet neuf.</summary>
        public Func<long> ProchainUid { get; init; } = DatabaseManager.NextItemUid;

        /// <summary>La case où l'on arrive sur cette carte, ou null si la carte n'existe pas dans le monde.</summary>
        public Func<long, int, int?> Arrivee { get; init; } = (carte, cellule) =>
            MapManager.GetMapInfo(carte) == null ? null : MapManager.GetNearestWalkableCell(carte, cellule);

        /// <summary>Le nom d'un objet en français (vide s'il n'est pas connu).</summary>
        public Func<int, string> NomObjet { get; init; } = MagasinPersonnages.NomObjetDuMonde;

        /// <summary>Le nom d'une sous-zone en français (vide s'il n'est pas connu).</summary>
        public Func<int, string> NomZone { get; init; } = zone => zone > 0 ? DatabaseManager.GetSubAreaName(zone, "fr") : "";

        /// <summary>Le texte d'un effet (« #1{{~1~2 à }}#2 force »), vide s'il n'est pas connu.</summary>
        public Func<int, string> TexteEffet { get; init; } = MagasinPersonnages.TexteEffetDuMonde;

        /// <summary>Le plancher d'expérience d'un niveau, et le niveau d'une expérience ; null : pas de table.</summary>
        public Func<int, long>? PlancherXp { get; init; } = n => ExperienceTable.IsLoaded ? ExperienceTable.LevelFloor(n) : -1;
        public Func<long, int>? NiveauDeXp { get; init; } = xp => ExperienceTable.IsLoaded ? ExperienceTable.LevelForXp(xp) : -1;
        public Func<int> NiveauMax { get; init; } = () => Managers.Experiencia.NiveauMaximum;   // D1b-211 (n° 12)

        public static readonly MondePersonnages Reel = new();
    }

    /// <summary>Un effet d'objet, lisible par le panel.</summary>
    public sealed record EffetVu(int Effet, long Valeur, long Min, long Max, string Texte, int? MaxModele);

    /// <summary>Un objet d'un personnage.</summary>
    public sealed record ObjetVu(long Uid, int Gid, string Nom, int Quantite, int Position, bool Porte, IReadOnlyList<EffetVu> Effets);

    /// <summary>Un personnage dans la liste.</summary>
    public sealed record PersonnageLigne(long Id, string Nom, long Compte, int Classe, int Niveau, long Carte, string DerniereConnexion);

    /// <summary>Ce que le panel montre d'un personnage, lu dans world.db.</summary>
    public sealed class FichePersonnage
    {
        public long Id { get; init; }
        public string Nom { get; init; } = "";
        public long Compte { get; init; }
        public int Classe { get; init; }
        public int Sexe { get; init; }
        public int Niveau { get; init; }
        public long Experience { get; init; }
        public long ExperienceNiveau { get; init; }
        public long ExperienceSuivant { get; init; }
        public long Kamas { get; init; }
        public int Points { get; init; }
        public Dictionary<string, int> Caracteristiques { get; init; } = new();
        public Dictionary<string, int> Parchemins { get; init; } = new();
        public long Carte { get; init; }
        public int Cellule { get; init; }
        public int? X { get; init; }
        public int? Y { get; init; }
        public string Zone { get; init; } = "";
        public long CarteSauvegarde { get; init; }
        public string DerniereConnexion { get; init; } = "";
        public string Apparence { get; init; } = "";
        public int Taille { get; init; }
        public List<ObjetVu> Objets { get; init; } = new();
        public List<int> Sorts { get; init; } = new();
        [System.Text.Json.Serialization.JsonIgnore] public List<(int Metier, long Experience)> MetiersBruts { get; init; } = new();
        public object Metiers => MetiersBruts.Select(m => new { metier = m.Metier, experience = m.Experience }).ToList();
    }

    /// <summary>
    /// Les personnages dans <c>world.db</c>, pour le panel (étape DP-12) : la recherche, la fiche, et les gestes
    /// sur un personnage <b>déconnecté</b> (objet, forge, niveau, expérience, kamas, caractéristiques, position).
    /// Un personnage connecté ne passe jamais par ici pour écrire : sa copie en mémoire écraserait l'écriture à la
    /// prochaine sauvegarde ; c'est <see cref="EnJeu"/> qui fait le geste dans sa session.
    /// </summary>
    public sealed class MagasinPersonnages
    {
        public const int NiveauNormalMax = Managers.Experiencia.UltimoNivelConPuntos;

        /// <summary>Les noms des six caractéristiques, dans l'ordre des colonnes.</summary>
        public static readonly (string Nom, string Colonne)[] Caracs =
        [
            ("vitalite", "Vitality"), ("sagesse", "Wisdom"), ("force", "Strength"),
            ("intelligence", "Intelligence"), ("chance", "Chance"), ("agilite", "Agility"),
        ];

        public const int TopeCaracteristique = 10_000_000;

        private readonly string _connexion;
        private readonly MondePersonnages _monde;

        public MagasinPersonnages(string connexion, MondePersonnages? monde = null)
        {
            _connexion = connexion;
            _monde = monde ?? MondePersonnages.Reel;
        }

        public static MagasinPersonnages? Actuel { get; set; }

        public static MagasinPersonnages Vrai() => Actuel ??= new MagasinPersonnages(DatabaseManager.WorldConnectionString);

        private SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(_connexion);
            c.Open();
            return c;
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        /// <summary>Les personnages dont le nom contient ce texte, ou le numéro ; vide : les derniers connectés.</summary>
        public List<PersonnageLigne> Chercher(string texte, int n)
        {
            texte = (texte ?? "").Trim();
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            const string colonnes = "SELECT Id, Name, AccountId, Breed, Level, MapId, COALESCE(LastConnection, '') FROM Characters ";
            if (texte.Length == 0)
                q.CommandText = colonnes + "ORDER BY COALESCE(LastConnection, '') DESC, Id DESC LIMIT $n;";
            else
            {
                q.CommandText = colonnes + "WHERE Id = $id OR LOWER(Name) LIKE $nom ESCAPE '\\' ORDER BY Level DESC, Id LIMIT $n;";
                q.Parameters.AddWithValue("$id", long.TryParse(texte, out long id) ? id : -1);
                q.Parameters.AddWithValue("$nom", "%" + texte.ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
            }
            q.Parameters.AddWithValue("$n", Math.Clamp(n, 1, 500));
            var liste = new List<PersonnageLigne>();
            using var r = q.ExecuteReader();
            while (r.Read())
                liste.Add(new PersonnageLigne(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4), r.GetInt64(5), r.GetString(6)));
            return liste;
        }

        /// <summary>Le compte d'un personnage, 0 s'il n'existe pas.</summary>
        public long CompteDe(long personnage)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT AccountId FROM Characters WHERE Id = $id;";
            q.Parameters.AddWithValue("$id", personnage);
            return q.ExecuteScalar() is long compte ? compte : 0;
        }

        public FichePersonnage? Fiche(long personnage)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id, Name, AccountId, Breed, Sex, Level, Experience, Kamas, RemainingPoints, " +
                            "Vitality, Wisdom, Strength, Intelligence, Chance, Agility, " +
                            "ScrolledVitality, ScrolledWisdom, ScrolledStrength, ScrolledIntelligence, ScrolledChance, ScrolledAgility, " +
                            "MapId, CellId, COALESCE(CarteSauvegarde, 0), COALESCE(LastConnection, ''), COALESCE(Look, ''), COALESCE(Size, 100) " +
                            "FROM Characters WHERE Id = $id;";
            q.Parameters.AddWithValue("$id", personnage);
            using var r = q.ExecuteReader();
            if (!r.Read()) return null;

            int niveau = r.GetInt32(5);
            long carte = r.GetInt64(21);
            var (x, y, zone) = Position(c, carte);
            long plancher = _monde.PlancherXp?.Invoke(niveau) ?? -1;
            long suivant = niveau < _monde.NiveauMax() ? _monde.PlancherXp?.Invoke(niveau + 1) ?? -1 : -1;
            var fiche = new FichePersonnage
            {
                Id = r.GetInt64(0),
                Nom = r.GetString(1),
                Compte = r.GetInt64(2),
                Classe = r.GetInt32(3),
                Sexe = r.GetInt32(4),
                Niveau = niveau,
                Experience = r.GetInt64(6),
                ExperienceNiveau = Math.Max(0, plancher),
                ExperienceSuivant = Math.Max(0, suivant),
                Kamas = r.GetInt64(7),
                Points = r.GetInt32(8),
                Caracteristiques = Caracs.Select((k, i) => (k.Nom, V: r.GetInt32(9 + i))).ToDictionary(t => t.Nom, t => t.V),
                Parchemins = Caracs.Select((k, i) => (k.Nom, V: r.IsDBNull(15 + i) ? 0 : r.GetInt32(15 + i))).ToDictionary(t => t.Nom, t => t.V),
                Carte = carte,
                Cellule = r.GetInt32(22),
                X = x,
                Y = y,
                Zone = zone,
                CarteSauvegarde = r.GetInt64(23),
                DerniereConnexion = r.GetString(24),
                Apparence = r.GetString(25),
                Taille = r.GetInt32(26),
            };
            r.Close();

            fiche.Objets.AddRange(Objets(c, personnage));
            fiche.Sorts.AddRange(Liste(c, "SELECT SpellId FROM CharacterSpellBar WHERE CharacterId = $id AND Slot >= 0 ORDER BY Slot;", personnage, x => x.GetInt32(0)));
            fiche.MetiersBruts.AddRange(Liste(c, "SELECT JobId, Experience FROM CharacterJobs WHERE CharacterId = $id ORDER BY JobId;", personnage,
                x => (x.GetInt32(0), x.GetInt64(1))));
            return fiche;
        }

        private static List<T> Liste<T>(SqliteConnection c, string sql, long personnage, Func<SqliteDataReader, T> lire)
        {
            var liste = new List<T>();
            try
            {
                using var q = c.CreateCommand();
                q.CommandText = sql;
                q.Parameters.AddWithValue("$id", personnage);
                using var r = q.ExecuteReader();
                while (r.Read()) liste.Add(lire(r));
            }
            catch (SqliteException) { /* une table absente (vieille base) : rien à montrer */ }
            return liste;
        }

        private (int? X, int? Y, string Zone) Position(SqliteConnection c, long carte)
        {
            try
            {
                using var q = c.CreateCommand();
                q.CommandText = "SELECT PosX, PosY, SubAreaId FROM MapPositions WHERE MapId = $c;";
                q.Parameters.AddWithValue("$c", carte);
                using var r = q.ExecuteReader();
                if (!r.Read()) return (null, null, "");
                return (r.GetInt32(0), r.GetInt32(1), _monde.NomZone(r.GetInt32(2)));
            }
            catch (SqliteException) { return (null, null, ""); }
        }

        private List<ObjetVu> Objets(SqliteConnection c, long personnage)
        {
            var bruts = Liste(c, "SELECT Uid, Gid, Quantity, Position, COALESCE(Effects, '[]') FROM CharacterItems WHERE CharacterId = $id ORDER BY Position, Uid;",
                personnage, r => (Uid: r.GetInt64(0), Gid: r.GetInt32(1), Quantite: r.GetInt32(2), Position: r.GetInt32(3), Effets: r.GetString(4)));
            return bruts.Select(o =>
            {
                var max = _monde.MaximaDuModele(o.Gid);
                var effets = Lire(o.Effets).Select(e => new EffetVu(e.Effect, e.Value, e.DiceNum, e.DiceSide,
                    Texte(e, _monde.TexteEffet(e.Effect)), max != null && max.TryGetValue(e.Effect, out int m) ? m : null)).ToList();
                return new ObjetVu(o.Uid, o.Gid, _monde.NomObjet(o.Gid), o.Quantite, o.Position, Equipment.IsWorn(o.Position), effets);
            }).ToList();
        }

        // ─── Écrire, déconnecté seulement ───────────────────────────────────────────────────

        /// <summary>Un objet neuf dans le sac. <paramref name="jets"/> : « parfait » (le plus haut, comme .item) ou « aleatoire » (comme un craft).</summary>
        public Socle.ResultatGeste DonnerObjet(long personnage, int gid, int quantite, string jets)
        {
            string? effets = jets == "aleatoire" ? _monde.EffetsAleatoires(gid) : _monde.EffetsParfaits(gid);
            if (effets == null) return new Socle.ResultatGeste(false, "objet-inconnu", $"L'objet {gid} n'existe pas.");
            // Plusieurs familiers : une ligne chacun, chacun au niveau de départ (étape D1b-80, suite de D1b-68 et D1b-75).
            int n = Math.Max(1, quantite);
            int lignes = Math.Max(1, _monde.Lignes(gid, n));
            int parLigne = lignes > 1 ? 1 : n;
            using var c = Ouvrir();
            var uids = new List<long>();
            string? premiers = null;
            for (int i = 0; i < lignes; i++)
            {
                if (i > 0 && jets == "aleatoire") effets = _monde.EffetsAleatoires(gid) ?? effets;
                string ecrits = _monde.Naissance(gid, effets);
                long uid = _monde.ProchainUid();
                using var q = c.CreateCommand();
                q.CommandText = "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) " +
                                "SELECT $id, $uid, $gid, $n, $pos, $e WHERE EXISTS (SELECT 1 FROM Characters WHERE Id = $id);";
                q.Parameters.AddWithValue("$id", personnage);
                q.Parameters.AddWithValue("$uid", uid);
                q.Parameters.AddWithValue("$gid", gid);
                q.Parameters.AddWithValue("$n", parLigne);
                q.Parameters.AddWithValue("$pos", Equipment.Bag);
                q.Parameters.AddWithValue("$e", ecrits);
                if (q.ExecuteNonQuery() == 0) return Introuvable();
                uids.Add(uid);
                premiers ??= ecrits;
            }
            return new Socle.ResultatGeste(true, Corps: new { bien = true, enLigne = false, uid = uids[0], uids, gid, quantite, effets = Lire(premiers!).Select(Simple) });
        }

        /// <summary>
        /// Le niveau, comme <c>.niveau</c> en jeu : l'expérience au plancher du niveau (s'il y a la table), le capital
        /// ajusté de la différence (5 par niveau jusqu'au 200 ; jamais sous zéro). Les sorts suivent à la connexion.
        /// </summary>
        public Socle.ResultatGeste ChangerNiveau(long personnage, int voulu)
        {
            int niveau = Math.Clamp(voulu, 1, _monde.NiveauMax());
            return Modifier(personnage, "SELECT Level, Experience, RemainingPoints FROM Characters WHERE Id = $id;", r =>
            {
                int avant = r.GetInt32(0);
                long xp = _monde.PlancherXp?.Invoke(niveau) is long p && p >= 0 ? p : r.GetInt64(1);
                int points = Points(r.GetInt32(2), avant, niveau);
                return ("UPDATE Characters SET Level = $niveau, Experience = $xp, RemainingPoints = $pts WHERE Id = $id;",
                    new Dictionary<string, object> { ["$niveau"] = niveau, ["$xp"] = xp, ["$pts"] = points },
                    new { bien = true, enLigne = false, niveauAvant = avant, niveau, experience = xp, points });
            });
        }

        /// <summary>De l'expérience en plus (ou en moins) : le niveau suit l'expérience s'il y a la table.</summary>
        public Socle.ResultatGeste AjouterExperience(long personnage, long ajout)
        {
            return Modifier(personnage, "SELECT Level, Experience, RemainingPoints FROM Characters WHERE Id = $id;", r =>
            {
                int avant = r.GetInt32(0);
                long xp = Math.Max(0, SommeSure(r.GetInt64(1), ajout));
                int niveau = _monde.NiveauDeXp?.Invoke(xp) is int n && n > 0 ? Math.Min(n, _monde.NiveauMax()) : avant;
                int points = Points(r.GetInt32(2), avant, niveau);
                return ("UPDATE Characters SET Level = $niveau, Experience = $xp, RemainingPoints = $pts WHERE Id = $id;",
                    new Dictionary<string, object> { ["$niveau"] = niveau, ["$xp"] = xp, ["$pts"] = points },
                    new { bien = true, enLigne = false, niveauAvant = avant, niveau, experience = xp, points });
            });
        }

        /// <summary>Des kamas en plus, ou en moins (jamais sous zéro).</summary>
        public Socle.ResultatGeste AjouterKamas(long personnage, long montant)
        {
            return Modifier(personnage, "SELECT Kamas FROM Characters WHERE Id = $id;", r =>
            {
                long avant = r.GetInt64(0);
                long kamas = Math.Max(0, SommeSure(avant, montant));
                return ("UPDATE Characters SET Kamas = $k WHERE Id = $id;", new Dictionary<string, object> { ["$k"] = kamas },
                    new { bien = true, enLigne = false, kamasAvant = avant, kamas });
            });
        }

        /// <summary>Les caractéristiques de base nommées (les autres ne bougent pas), entre 0 et 10 millions.</summary>
        public Socle.ResultatGeste ChangerCaracteristiques(long personnage, IReadOnlyDictionary<string, long> valeurs)
        {
            var sets = new List<string>();
            var p = new Dictionary<string, object>();
            foreach (var (nom, colonne) in Caracs)
            {
                if (!valeurs.TryGetValue(nom, out long v)) continue;
                sets.Add($"{colonne} = ${nom}");
                p["$" + nom] = (int)Math.Clamp(v, 0, TopeCaracteristique);
            }
            if (sets.Count == 0) return new Socle.ResultatGeste(false, "sans-changement", "Aucune caractéristique à changer.");
            return Modifier(personnage, "SELECT 1 FROM Characters WHERE Id = $id;", _ =>
                ($"UPDATE Characters SET {string.Join(", ", sets)} WHERE Id = $id;", p,
                 new { bien = true, enLigne = false, caracteristiques = p.ToDictionary(kv => kv.Key.TrimStart('$'), kv => kv.Value) }));
        }

        /// <summary>La position : la case la plus proche praticable sur la carte voulue.</summary>
        public Socle.ResultatGeste Deplacer(long personnage, long carte, int cellule)
        {
            if (_monde.Arrivee(carte, cellule) is not int arrivee)
                return new Socle.ResultatGeste(false, "carte-inconnue", $"La carte {carte} n'existe pas dans le monde.");
            return Modifier(personnage, "SELECT MapId, CellId FROM Characters WHERE Id = $id;", r =>
            {
                long avant = r.GetInt64(0);
                return ("UPDATE Characters SET MapId = $carte, CellId = $case WHERE Id = $id;",
                    new Dictionary<string, object> { ["$carte"] = carte, ["$case"] = arrivee },
                    new { bien = true, enLigne = false, carteAvant = avant, carte, cellule = arrivee });
            });
        }

        /// <summary>
        /// La forge : les valeurs des lignes de l'objet, ligne par ligne (un effet absent de l'objet est ajouté).
        /// <paramref name="parfait"/> : chaque ligne au plus haut de son modèle.
        /// </summary>
        public Socle.ResultatGeste Forger(long personnage, long uid, IReadOnlyDictionary<int, long> valeurs, bool parfait)
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Gid, Quantity, COALESCE(Effects, '[]') FROM CharacterItems WHERE Uid = $uid AND CharacterId = $id;";
            q.Parameters.AddWithValue("$uid", uid);
            q.Parameters.AddWithValue("$id", personnage);
            using var r = q.ExecuteReader();
            if (!r.Read()) return new Socle.ResultatGeste(false, "objet-absent", "Ce personnage n'a pas cet objet.");
            int gid = r.GetInt32(0);
            int quantite = r.GetInt32(1);
            var avant = Lire(r.GetString(2));
            r.Close();

            var apres = NouveauxEffets(avant, valeurs, parfait ? _monde.MaximaDuModele(gid) : null);
            string json = Forgemagic.Serialize(apres);
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE CharacterItems SET Effects = $e WHERE Uid = $uid AND CharacterId = $id;";
            u.Parameters.AddWithValue("$e", json);
            u.Parameters.AddWithValue("$uid", uid);
            u.Parameters.AddWithValue("$id", personnage);
            u.ExecuteNonQuery();
            return new Socle.ResultatGeste(true, Corps: new
            {
                bien = true, enLigne = false, uid, gid, quantite,
                avant = avant.Select(Simple), apres = apres.Select(Simple),
            });
        }

        /// <summary>Les effets après la forge : chaque valeur demandée remplace la sienne ; les dégâts d'arme gardent leurs dés.</summary>
        public static List<Equipment.ItemEffect> NouveauxEffets(IReadOnlyList<Equipment.ItemEffect> avant, IReadOnlyDictionary<int, long> valeurs,
                                                                IReadOnlyDictionary<int, int>? maxima)
        {
            var voulu = new Dictionary<int, long>(valeurs);
            if (maxima != null)
                foreach (var (effet, max) in maxima)
                    if (!voulu.ContainsKey(effet) && avant.Any(e => e.Effect == effet && e.DiceNum == 0 && e.DiceSide == 0))
                        voulu[effet] = max;

            var apres = new List<Equipment.ItemEffect>();
            var faits = new HashSet<int>();
            foreach (var e in avant)
            {
                if (voulu.TryGetValue(e.Effect, out long v) && faits.Add(e.Effect) && e.DiceNum == 0 && e.DiceSide == 0)
                    apres.Add(new Equipment.ItemEffect(e.Effect, Math.Clamp(v, -TopeCaracteristique, TopeCaracteristique), 0, 0, e.Text));
                else
                    apres.Add(e);
            }
            foreach (var (effet, v) in voulu)
                if (!faits.Contains(effet) && avant.All(e => e.Effect != effet) && effet > 0)
                    apres.Add(new Equipment.ItemEffect(effet, Math.Clamp(v, -TopeCaracteristique, TopeCaracteristique), 0, 0));
            return apres;
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        private Socle.ResultatGeste Modifier(long personnage, string lecture,
            Func<SqliteDataReader, (string Sql, Dictionary<string, object> Parametres, object Corps)> calculer)
        {
            using var c = Ouvrir();
            using var t = c.BeginTransaction();
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = lecture;
            q.Parameters.AddWithValue("$id", personnage);
            (string Sql, Dictionary<string, object> Parametres, object Corps) plan;
            using (var r = q.ExecuteReader())
            {
                if (!r.Read()) return Introuvable();
                plan = calculer(r);
            }
            using var u = c.CreateCommand();
            u.Transaction = t;
            u.CommandText = plan.Sql;
            u.Parameters.AddWithValue("$id", personnage);
            foreach (var (k, v) in plan.Parametres) u.Parameters.AddWithValue(k, v);
            u.ExecuteNonQuery();
            t.Commit();
            return new Socle.ResultatGeste(true, Corps: plan.Corps);
        }

        private static Socle.ResultatGeste Introuvable() => new(false, "personnage-inconnu", "Ce personnage n'existe pas.");

        /// <summary>Le capital : 5 points par niveau à partir du 2, figé au 200 ; on ajoute ou retire la différence.</summary>
        internal static int Points(int avant, int niveauAvant, int niveau)
        {
            long points = (long)avant + Managers.CapitalCaracteristiques.Gagne(niveauAvant, niveau);
            return (int)Math.Clamp(points, 0, int.MaxValue);
        }

        private static long SommeSure(long a, long b)
        {
            try { return checked(a + b); }
            catch (OverflowException) { return b > 0 ? long.MaxValue : long.MinValue; }
        }

        public static IReadOnlyList<Equipment.ItemEffect> Lire(string? json)
        {
            try { return Equipment.ParseEffects(json); }
            catch (Exception) { return Array.Empty<Equipment.ItemEffect>(); }
        }

        private static object Simple(Equipment.ItemEffect e) => new { effet = e.Effect, valeur = e.Value, min = e.DiceNum, max = e.DiceSide };

        private static readonly Regex Gabarit = new(@"#1\{\{~1~2 (?<entre>[^}]*)\}\}#2", RegexOptions.Compiled);

        /// <summary>« #1{{~1~2 à }}#2 force » avec la valeur : « 45 force », ou « 5 à 9 dommages » pour des dés.</summary>
        public static string Texte(Equipment.ItemEffect e, string gabarit)
        {
            if (string.IsNullOrEmpty(gabarit)) return e.Text ?? $"Effet {e.Effect}";
            string valeur = e.DiceNum != 0 || e.DiceSide != 0
                ? (e.DiceSide > e.DiceNum ? $"{e.DiceNum} à {e.DiceSide}" : $"{Math.Max(e.DiceNum, e.DiceSide)}")
                : e.Value.ToString(CultureInfo.InvariantCulture);
            string t = Gabarit.Replace(gabarit, valeur);
            return t.Replace("#1", valeur).Replace("#2", "").Replace("#3", "").Trim();
        }

        // ─── Les noms, lus dans le monde ────────────────────────────────────────────────────

        internal static string NomObjetDuMonde(int gid)
        {
            try
            {
                using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT NameId FROM ItemTemplates WHERE Id = $gid;";
                q.Parameters.AddWithValue("$gid", gid);
                if (q.ExecuteScalar() is not long cle) return "";
                string nom = TextesClient.Nom(cle, "fr");
                if (nom.Length > 0) return nom;
                using var t = c.CreateCommand();
                t.CommandText = "SELECT Text FROM Translations WHERE Key = $k;";
                t.Parameters.AddWithValue("$k", cle.ToString(CultureInfo.InvariantCulture));
                return t.ExecuteScalar() as string ?? "";
            }
            catch (Exception) { return ""; }
        }

        internal static string TexteEffetDuMonde(int effet)
        {
            try
            {
                using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "SELECT DescriptionId, COALESCE(Description, '') FROM Effects WHERE Id = $id;";
                q.Parameters.AddWithValue("$id", effet);
                using var r = q.ExecuteReader();
                if (!r.Read()) return "";
                string fr = r.IsDBNull(0) ? "" : TextesClient.Nom(r.GetInt64(0), "fr");
                return fr.Length > 0 ? fr : r.GetString(1);
            }
            catch (Exception) { return ""; }
        }

        /// <summary>Lire une liste d'effets JSON envoyée par le panel : [{ effet, valeur }].</summary>
        public static Dictionary<int, long> EffetsDemandes(string corps)
        {
            var d = new Dictionary<int, long>();
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(corps) ? "{}" : corps);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("effets", out var liste)
                    || liste.ValueKind != JsonValueKind.Array) return d;
                foreach (var e in liste.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("effet", out var id) && id.TryGetInt32(out int effet)
                        && e.TryGetProperty("valeur", out var v) && v.TryGetInt64(out long valeur) && effet > 0)
                        d[effet] = valeur;
            }
            catch (JsonException) { }
            return d;
        }
    }
}
