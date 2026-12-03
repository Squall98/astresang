using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>Ce que l'annulation fera d'une ligne de la frise.</summary>
    public static class GestesAnnulation
    {
        /// <summary>L'objet est retrouvé chez le receveur ou un compte lié à lui : il est repris et rendu.</summary>
        public const string Reprendre = "reprendre";
        /// <summary>L'objet est reparti chez un tiers ou détruit : recréé chez la victime ; le receveur est à sanctionner.</summary>
        public const string Recreer = "recreer";
        /// <summary>Des kamas repris au receveur ; ce qui manque est noté sur sa fiche.</summary>
        public const string Kamas = "kamas";
        /// <summary>Un personnage supprimé, remis tel qu'il était.</summary>
        public const string Personnage = "personnage";
        /// <summary>Rien à faire (déjà restaurée, pas une perte, impossible) : <see cref="EtapeAnnulation.Texte"/> dit pourquoi.</summary>
        public const string Rien = "rien";
    }

    /// <summary>Une ligne du résumé avant validation [S2.7].</summary>
    public sealed record EtapeAnnulation(long Ligne, DateTime Quand, string Genre, string Geste, string Texte, long Victime, long Receveur,
                                         long CompteSource, string LieuSource, long Uid, int Gid, int Quantite, long Kamas, long KamasManquants);

    /// <summary>
    /// Le résumé : ce qui revient à la victime, ce qui manque, qui est à sanctionner. <see cref="Connectes"/> non vide :
    /// ces comptes doivent être déconnectés d'abord (le jeu garde leur sac en mémoire).
    /// </summary>
    public sealed record PlanAnnulation(long Victime, IReadOnlyList<EtapeAnnulation> Etapes, IReadOnlyList<long> Connectes)
    {
        public IEnumerable<EtapeAnnulation> AFaire => Etapes.Where(e => e.Geste != GestesAnnulation.Rien);
        public int Objets => AFaire.Count(e => e.Geste is GestesAnnulation.Reprendre or GestesAnnulation.Recreer);
        public long KamasRendus => AFaire.Where(e => e.Geste == GestesAnnulation.Kamas).Sum(e => e.Kamas - e.KamasManquants);
        public long KamasManquants => AFaire.Sum(e => e.KamasManquants);
        public int Personnages => AFaire.Count(e => e.Geste == GestesAnnulation.Personnage);
        /// <summary>Les receveurs chez qui un objet n'a pas été retrouvé ou des kamas manquent : à sanctionner [S2.7].</summary>
        public IReadOnlyList<long> ASanctionner => AFaire.Where(e => (e.Geste == GestesAnnulation.Recreer || e.KamasManquants > 0) && e.Receveur > 0)
                                                         .Select(e => e.Receveur).Distinct().OrderBy(x => x).ToList();
        public bool Possible => Connectes.Count == 0 && AFaire.Any();
    }

    /// <summary>
    /// « Annuler cette action » et le mode piratage (étape DP-27b) [S2.7, cahier 5.5]. Sur une ligne de la frise (ou toutes
    /// celles d'une période) où la victime a perdu quelque chose :
    /// <list type="bullet">
    /// <item><b>objet donné</b> : s'il est encore chez le receveur ou un compte lié à lui, il est repris ; sinon (revendu à
    /// un tiers, détruit) il est <b>recréé</b> chez la victime et le receveur est à sanctionner (noté) ;</item>
    /// <item><b>kamas donnés</b> : repris au receveur (personnages puis banque) ; ce qu'il a déjà dépensé est noté
    /// « manquant » sur sa fiche ;</item>
    /// <item><b>objet détruit</b> : recréé ; <b>personnage supprimé</b> : remis depuis son instantané.</item>
    /// </list>
    /// Ce qui revient à la victime arrive dans <b>sa banque</b> (un personnage peut avoir été supprimé, la banque est au
    /// compte). Chaque ligne annulée est marquée « restaurée » : jamais deux fois. Tout se fait en une transaction sur
    /// <c>world.db</c>, et seulement si aucun compte concerné n'est en jeu. Aucune sanction n'est posée toute seule :
    /// le résumé dit qui est à sanctionner, le staff le fait depuis la page Sanctions.
    /// </summary>
    public sealed class Annulation
    {
        private readonly string _monde;
        private readonly MagasinActions _magasin;
        private readonly Func<long, IEnumerable<long>> _lies;
        private readonly Func<IEnumerable<long>> _connectes;
        private readonly Func<DateTime> _maintenant;

        private static readonly HashSet<string> Transferts = new(StringComparer.Ordinal)
        {
            GenresAction.Echange, GenresAction.Hdv, GenresAction.ModeMarchand, GenresAction.Coffre,
        };

        public Annulation(string mondeConnexion, MagasinActions magasin, Func<long, IEnumerable<long>> lies,
                          Func<IEnumerable<long>> connectes, Func<DateTime>? horloge = null)
        {
            _monde = mondeConnexion;
            _magasin = magasin;
            _lies = lies;
            _connectes = connectes;
            _maintenant = horloge ?? (() => DateTime.UtcNow);
        }

        /// <summary>Le résumé pour ces lignes de la frise de <paramref name="victime"/> (bouton « Annuler » d'une ligne, ou une sélection).</summary>
        public PlanAnnulation Resumer(long victime, IEnumerable<long> lignes)
        {
            var lues = lignes.Distinct().Select(_magasin.Ligne).Where(l => l != null).Select(l => l!).ToList();
            return Planifier(victime, lues);
        }

        /// <summary>Le mode piratage : toutes les pertes du compte sur la période, cochées d'office [S2.7].</summary>
        public PlanAnnulation Piratage(long victime, DateTime? depuis, DateTime? jusqua)
        {
            var lignes = _magasin.Frise(victime, depuis, jusqua, 5000)
                                 .Where(l => l.Compte == victime && Annulable(l) && l.RestaureeLe == null)
                                 .OrderBy(l => l.Quand).ThenBy(l => l.Id).ToList();
            return Planifier(victime, lignes);
        }

        /// <summary>Une ligne qui peut être une perte de la victime.</summary>
        public static bool Annulable(LigneAction l)
            => l.Genre is GenresAction.Detruit or GenresAction.PersonnageSupprime
               || (Transferts.Contains(l.Genre) && l.VersCompte > 0 && l.VersCompte != l.Compte && (l.Uid > 0 || l.Kamas > 0));

        private PlanAnnulation Planifier(long victime, List<LigneAction> lignes)
        {
            using var c = new SqliteConnection(_monde);
            c.Open();
            var tables = Tables(c);
            var etapes = new List<EtapeAnnulation>();
            var kamasPris = new Dictionary<long, long>(); // ce qu'on a déjà prévu de reprendre à chaque receveur
            var uidsPris = new HashSet<long>();
            var concernes = new HashSet<long>();

            foreach (var l in lignes)
            {
                EtapeAnnulation E(string geste, string texte, long source = 0, string lieu = "", long manque = 0)
                    => new(l.Id, l.Quand, l.Genre, geste, texte, l.Compte, l.VersCompte, source, lieu, l.Uid, l.Gid, l.Quantite, l.Kamas, manque);

                if (l.RestaureeLe != null) { etapes.Add(E(GestesAnnulation.Rien, Txt("annuler.deja", l.RestaureePar))); continue; }
                if (l.Compte != victime) { etapes.Add(E(GestesAnnulation.Rien, Txt("annuler.autre_victime"))); continue; }
                if (!Annulable(l)) { etapes.Add(E(GestesAnnulation.Rien, Txt("annuler.pas_une_perte"))); continue; }
                concernes.Add(l.Compte);

                if (l.Genre == GenresAction.PersonnageSupprime)
                {
                    var inst = Instantane(l.Details);
                    if (inst == null) { etapes.Add(E(GestesAnnulation.Rien, Txt("annuler.sans_instantane"))); continue; }
                    if (Existe(c, "SELECT 1 FROM Characters WHERE Id = $a OR Name = $b;", inst.Value.Id, inst.Value.Nom))
                    { etapes.Add(E(GestesAnnulation.Rien, Txt("annuler.nom_pris", inst.Value.Nom))); continue; }
                    etapes.Add(E(GestesAnnulation.Personnage, Txt("annuler.personnage", inst.Value.Nom, inst.Value.Objets)));
                    continue;
                }

                if (l.Genre == GenresAction.Detruit)
                {
                    etapes.Add(E(GestesAnnulation.Recreer, Txt("annuler.detruit", l.Gid, l.Quantite)));
                    continue;
                }

                concernes.Add(l.VersCompte);
                if (l.Uid > 0)
                {
                    var permis = new HashSet<long>(_lies(l.VersCompte)) { l.VersCompte };
                    var place = Places(c, tables, l.Uid).FirstOrDefault(p => p.Compte > 0 && p.Compte != victime && permis.Contains(p.Compte) && !uidsPris.Contains(l.Uid));
                    if (place.Lieu != null)
                    {
                        uidsPris.Add(l.Uid);
                        concernes.Add(place.Compte);
                        etapes.Add(E(GestesAnnulation.Reprendre, Txt("annuler.reprendre", l.Gid, l.Quantite, JournalActions.Nom(place.Compte),
                            TextesJournalActions.Get("lieu." + place.Lieu)), place.Compte, place.Lieu));
                    }
                    else
                        etapes.Add(E(GestesAnnulation.Recreer, Txt("annuler.recreer", l.Gid, l.Quantite, JournalActions.Nom(l.VersCompte))));
                }
                else
                {
                    long dispo = FortuneDe(c, tables, l.VersCompte) - kamasPris.GetValueOrDefault(l.VersCompte);
                    long repris = Math.Clamp(dispo, 0, l.Kamas);
                    kamasPris[l.VersCompte] = kamasPris.GetValueOrDefault(l.VersCompte) + repris;
                    long manque = l.Kamas - repris;
                    etapes.Add(E(GestesAnnulation.Kamas, manque > 0
                        ? Txt("annuler.kamas_manquants", GrosTransferts.Nombre(repris), JournalActions.Nom(l.VersCompte), GrosTransferts.Nombre(manque))
                        : Txt("annuler.kamas", GrosTransferts.Nombre(repris), JournalActions.Nom(l.VersCompte)), l.VersCompte, "", manque));
                }
            }

            var enJeu = new HashSet<long>(_connectes());
            return new PlanAnnulation(victime, etapes, concernes.Where(enJeu.Contains).OrderBy(x => x).ToList());
        }

        /// <summary>
        /// Fait ce que dit le résumé (refait au moment même, jamais celui d'hier). Rend le plan appliqué, ou une erreur :
        /// « connectes » (des comptes en jeu), « rien » (rien à annuler).
        /// </summary>
        public (PlanAnnulation Plan, string Erreur) Appliquer(PlanAnnulation demande, string qui)
        {
            var plan = Planifier(demande.Victime, demande.Etapes.Select(e => _magasin.Ligne(e.Ligne)).Where(l => l != null).Select(l => l!).ToList());
            if (plan.Connectes.Count > 0) return (plan, "connectes");
            if (!plan.AFaire.Any()) return (plan, "rien");
            DateTime maintenant = _maintenant();

            using var c = new SqliteConnection(_monde);
            c.Open();
            var tables = Tables(c);
            using var t = c.BeginTransaction();
            long prochainUid = ProchainUid(c, t, tables);
            AssurerBanque(c, t);

            foreach (var e in plan.AFaire)
            {
                var l = _magasin.Ligne(e.Ligne)!;
                switch (e.Geste)
                {
                    case GestesAnnulation.Reprendre:
                    {
                        var lieu = Doublons.Lieux.First(x => x.Table == e.LieuSource);
                        long dispo = Quantite(c, t, lieu, l.Uid);
                        if (dispo <= l.Quantite)
                        {
                            Exec(c, t, $"DELETE FROM {lieu.Table} WHERE Uid = $u;", ("$u", l.Uid));
                            Deposer(c, t, l.Uid, e.Victime, l.Gid, (int)Math.Min(dispo, l.Quantite), l.Effets);
                        }
                        else
                        {
                            Exec(c, t, $"UPDATE {lieu.Table} SET {lieu.Quantite} = {lieu.Quantite} - $n WHERE Uid = $u;", ("$n", l.Quantite), ("$u", l.Uid));
                            Deposer(c, t, prochainUid++, e.Victime, l.Gid, l.Quantite, l.Effets);
                        }
                        break;
                    }
                    case GestesAnnulation.Recreer:
                        Deposer(c, t, prochainUid++, e.Victime, l.Gid, l.Quantite, l.Effets);
                        if (e.Receveur > 0) _magasin.NoterManquant(e.Receveur, l.Id, "objet", l.Gid, l.Quantite, 0, qui, maintenant);
                        break;
                    case GestesAnnulation.Kamas:
                        long repris = e.Kamas - e.KamasManquants;
                        Retirer(c, t, tables, e.Receveur, repris);
                        Exec(c, t, "INSERT INTO BanqueKamas (Compte, Kamas) VALUES ($c, $k) ON CONFLICT(Compte) DO UPDATE SET Kamas = Kamas + $k;",
                             ("$c", e.Victime), ("$k", repris));
                        if (e.KamasManquants > 0) _magasin.NoterManquant(e.Receveur, l.Id, "kamas", 0, 0, e.KamasManquants, qui, maintenant);
                        break;
                    case GestesAnnulation.Personnage:
                        prochainUid = RemettrePersonnage(c, t, Instantane(l.Details)!.Value.Json, prochainUid);
                        break;
                }
            }
            t.Commit();

            foreach (var e in plan.AFaire) _magasin.MarquerRestauree(e.Ligne, qui, maintenant);
            try
            {
                ActivityJournal.Current.Write("frise.annulation", plan.Victime, details: new
                {
                    lignes = plan.AFaire.Select(e => e.Ligne).ToArray(), objets = plan.Objets, kamas = plan.KamasRendus,
                    manquants = plan.KamasManquants, sanctionner = plan.ASanctionner, qui,
                });
            }
            catch (Exception) { }
            Console.WriteLine($"[Frise] Annulation pour le compte {plan.Victime} par {qui} : {plan.AFaire.Count()} ligne(s), {plan.Objets} objet(s), " +
                              $"{plan.KamasRendus} kamas rendus, {plan.KamasManquants} manquants.");
            return (plan, "");
        }

        // ── Dedans ─────────────────────────────────────────────────────────────────────────────

        private static string Txt(string cle, params object[] v) => TextesJournalActions.Get(cle, v);

        private static HashSet<string> Tables(SqliteConnection c)
        {
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var q = c.CreateCommand();
            q.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
            using var l = q.ExecuteReader();
            while (l.Read()) tables.Add(l.GetString(0));
            return tables;
        }

        private static List<(string Lieu, long Compte)> Places(SqliteConnection c, HashSet<string> tables, long uid)
        {
            var places = new List<(string, long)>();
            foreach (var lieu in Doublons.Lieux.Where(x => tables.Contains(x.Table)))
            {
                using var q = c.CreateCommand();
                q.CommandText = $"SELECT IFNULL({lieu.Compte}, 0) FROM {lieu.Table} x WHERE x.Uid = $u;";
                q.Parameters.AddWithValue("$u", uid);
                using var l = q.ExecuteReader();
                while (l.Read()) places.Add((lieu.Table, l.GetInt64(0)));
            }
            return places;
        }

        private static long FortuneDe(SqliteConnection c, HashSet<string> tables, long compte)
        {
            long total = Scalaire(c, null, "SELECT IFNULL(SUM(Kamas), 0) FROM Characters WHERE AccountId = $c;", ("$c", compte));
            if (tables.Contains("BanqueKamas")) total += Scalaire(c, null, "SELECT IFNULL(SUM(Kamas), 0) FROM BanqueKamas WHERE Compte = $c;", ("$c", compte));
            return total;
        }

        private static void Retirer(SqliteConnection c, SqliteTransaction t, HashSet<string> tables, long compte, long kamas)
        {
            long reste = kamas;
            var persos = new List<(long Id, long Kamas)>();
            using (var q = c.CreateCommand())
            {
                q.Transaction = t;
                q.CommandText = "SELECT Id, Kamas FROM Characters WHERE AccountId = $c AND Kamas > 0 ORDER BY Kamas DESC, Id;";
                q.Parameters.AddWithValue("$c", compte);
                using var l = q.ExecuteReader();
                while (l.Read()) persos.Add((l.GetInt64(0), l.GetInt64(1)));
            }
            foreach (var (id, k) in persos)
            {
                if (reste <= 0) break;
                long pris = Math.Min(k, reste);
                Exec(c, t, "UPDATE Characters SET Kamas = Kamas - $k WHERE Id = $i;", ("$k", pris), ("$i", id));
                reste -= pris;
            }
            if (reste > 0 && tables.Contains("BanqueKamas"))
            {
                long banque = Scalaire(c, t, "SELECT IFNULL(SUM(Kamas), 0) FROM BanqueKamas WHERE Compte = $c;", ("$c", compte));
                long pris = Math.Min(banque, reste);
                if (pris > 0) Exec(c, t, "UPDATE BanqueKamas SET Kamas = Kamas - $k WHERE Compte = $c;", ("$k", pris), ("$c", compte));
            }
        }

        private static long Quantite(SqliteConnection c, SqliteTransaction t, LieuObjet lieu, long uid)
            => Scalaire(c, t, $"SELECT IFNULL(SUM({lieu.Quantite}), 0) FROM {lieu.Table} WHERE Uid = $u;", ("$u", uid));

        private static long ProchainUid(SqliteConnection c, SqliteTransaction t, HashSet<string> tables)
        {
            long max = 0;
            foreach (var lieu in Doublons.Lieux.Where(x => tables.Contains(x.Table)))
                max = Math.Max(max, Scalaire(c, t, $"SELECT IFNULL(MAX(Uid), 0) FROM {lieu.Table};"));
            return max + 1;
        }

        private static void AssurerBanque(SqliteConnection c, SqliteTransaction t)
            => Exec(c, t, @"CREATE TABLE IF NOT EXISTS BanqueObjets (Uid INTEGER PRIMARY KEY, Compte INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantite INTEGER NOT NULL DEFAULT 1, Effets TEXT);
                            CREATE TABLE IF NOT EXISTS BanqueKamas (Compte INTEGER PRIMARY KEY, Kamas INTEGER NOT NULL DEFAULT 0);");

        private static void Deposer(SqliteConnection c, SqliteTransaction t, long uid, long compte, int gid, int quantite, string? effets)
            => Exec(c, t, "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) VALUES ($u, $c, $g, $n, $e);",
                    ("$u", uid), ("$c", compte), ("$g", gid), ("$n", Math.Max(1, quantite)), ("$e", (object?)effets ?? DBNull.Value));

        private readonly record struct InstantaneLu(long Id, string Nom, int Objets, JsonElement Json);

        private static InstantaneLu? Instantane(string details)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(details) ? "{}" : details);
                if (!doc.RootElement.TryGetProperty("instantane", out var i) || i.ValueKind != JsonValueKind.Object) return null;
                var p = i.GetProperty("personnage");
                int objets = i.TryGetProperty("objets", out var o) && o.ValueKind == JsonValueKind.Array ? o.GetArrayLength() : 0;
                return new InstantaneLu(p.GetProperty("Id").GetInt64(), p.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "", objets, i.Clone());
            }
            catch (Exception) { return null; }
        }

        /// <summary>Remet la ligne du personnage et ses objets (colonnes de l'instantané qui existent encore ; uid neuf s'il est pris).</summary>
        private static long RemettrePersonnage(SqliteConnection c, SqliteTransaction t, JsonElement inst, long prochainUid)
        {
            Inserer(c, t, "Characters", inst.GetProperty("personnage"), null);
            if (inst.TryGetProperty("objets", out var objets))
                foreach (var o in objets.EnumerateArray())
                {
                    long uid = o.TryGetProperty("Uid", out var u) ? u.GetInt64() : 0;
                    bool pris = uid <= 0 || Scalaire(c, t, "SELECT COUNT(*) FROM CharacterItems WHERE Uid = $u;", ("$u", uid)) > 0;
                    Inserer(c, t, "CharacterItems", o, pris ? prochainUid++ : null);
                }
            return prochainUid;
        }

        private static void Inserer(SqliteConnection c, SqliteTransaction t, string table, JsonElement ligne, long? nouvelUid)
        {
            var colonnes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var q = c.CreateCommand())
            {
                q.Transaction = t;
                q.CommandText = $"PRAGMA table_info({table});";
                using var l = q.ExecuteReader();
                while (l.Read()) colonnes.Add(l.GetString(1));
            }
            var noms = new List<string>();
            using var ins = c.CreateCommand();
            ins.Transaction = t;
            int i = 0;
            foreach (var p in ligne.EnumerateObject())
            {
                if (!colonnes.Contains(p.Name)) continue;
                if (table == "CharacterItems" && p.Name == "Id") continue; // AUTOINCREMENT : un numéro neuf
                string param = "$p" + i++;
                noms.Add(p.Name);
                object? valeur = p.Name == "Uid" && nouvelUid.HasValue ? nouvelUid.Value : Valeur(p.Value);
                ins.Parameters.AddWithValue(param, valeur ?? DBNull.Value);
            }
            ins.CommandText = $"INSERT INTO {table} ({string.Join(", ", noms.Select(n => "\"" + n + "\""))}) VALUES ({string.Join(", ", Enumerable.Range(0, noms.Count).Select(k => "$p" + k))});";
            ins.ExecuteNonQuery();
        }

        private static object? Valeur(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.Number => v.TryGetInt64(out long n) ? n : v.GetDouble(),
            JsonValueKind.True => 1L,
            JsonValueKind.False => 0L,
            JsonValueKind.String => v.GetString(),
            _ => v.GetRawText(),
        };

        private static bool Existe(SqliteConnection c, string sql, long a, string b)
        {
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.Parameters.AddWithValue("$a", a);
            q.Parameters.AddWithValue("$b", b);
            return q.ExecuteScalar() != null;
        }

        private static long Scalaire(SqliteConnection c, SqliteTransaction? t, string sql, params (string, object)[] p)
        {
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = sql;
            foreach (var (n, v) in p) q.Parameters.AddWithValue(n, v);
            return Convert.ToInt64(q.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
        }

        private static void Exec(SqliteConnection c, SqliteTransaction t, string sql, params (string, object)[] p)
        {
            using var q = c.CreateCommand();
            q.Transaction = t;
            q.CommandText = sql;
            foreach (var (n, v) in p) q.Parameters.AddWithValue(n, v);
            q.ExecuteNonQuery();
        }
    }
}
