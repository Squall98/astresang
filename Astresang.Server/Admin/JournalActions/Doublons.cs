using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Admin.JournalDesActions
{
    /// <summary>Un endroit où un objet peut se trouver : sa table de <c>world.db</c> et la façon d'y lire le compte qui l'a.</summary>
    /// <param name="Compte">Une expression SQL sur la ligne <c>x</c> ; « 0 » : un coffre commun, sans compte.</param>
    public sealed record LieuObjet(string Table, string Compte, string Quantite = "Quantite", string Effets = "Effets");

    /// <summary>Un objet trouvé à plusieurs endroits.</summary>
    public sealed record Doublon(long Uid, int Gid, IReadOnlyList<(string Lieu, long Compte)> Places)
    {
        public IReadOnlyList<long> Comptes => Places.Select(p => p.Compte).Where(c => c > 0).Distinct().OrderBy(c => c).ToList();
    }

    /// <summary>
    /// L'anti-duplication d'objets [C2, S4.23] (étape DP-27) : un même n° unique d'objet (l'uid, unique dans tout le
    /// serveur) à deux endroits à la fois est un objet copié. Les comptes qui l'ont sont <b>gelés par
    /// <see cref="Restrictions"/></b> (<see cref="GenreRestriction.DoublonGele"/> : ni vente ni échange), le staff est alerté,
    /// <b>rien n'est supprimé ni banni</b>. Le staff débloque depuis le panel (<see cref="Lever"/>) ; un doublon déjà
    /// débloqué pour les mêmes comptes n'est pas regelé à la recherche suivante.
    /// <para>Cherché après chaque transaction pour les objets qui ont bougé, et dans toute la base toutes les
    /// <c>doublons.verification_minutes</c> minutes. Les kamas copiés n'ont pas de numéro : <see cref="KamasSansProvenance"/> les cherche au total.</para>
    /// </summary>
    public sealed class Doublons
    {
        /// <summary>
        /// Les endroits regardés. Ce sont des tables du code (pas un réglage) : une étape qui range des objets ailleurs
        /// ajoute sa table ici. Les boîtes (<c>boites_objets</c>) ne sont que des renvois vers le sac : jamais comptées.
        /// </summary>
        public static readonly IReadOnlyList<LieuObjet> Lieux = new[]
        {
            new LieuObjet("CharacterItems", "(SELECT c.AccountId FROM Characters c WHERE c.Id = x.CharacterId)", "Quantity", "Effects"),
            new LieuObjet("BanqueObjets", "x.Compte"),
            new LieuObjet("HavenBagChest", "(SELECT c.AccountId FROM Characters c WHERE c.Id = x.CharacterId)", "Quantity", "Effects"),
            new LieuObjet("hdv_offres", "x.Compte"),
            new LieuObjet("CoffreGuildeObjets", "0"),
            new LieuObjet("MaisonCoffreObjets", "0"),
        };

        public const string SourcePrefixe = "doublon:";

        private readonly string _monde;
        private readonly MagasinActions _magasin;
        private readonly Func<Restrictions?> _restrictions;
        private readonly Action<string, long> _alerter;
        private readonly Func<DateTime> _maintenant;

        public Doublons(string mondeConnexion, MagasinActions magasin, Func<Restrictions?>? restrictions = null,
                        Action<string, long>? alerter = null, Func<DateTime>? horloge = null)
        {
            _monde = mondeConnexion;
            _magasin = magasin;
            _restrictions = restrictions ?? (() => Restrictions.Actuel);
            _alerter = alerter ?? ((texte, compte) => JournauxDuServeur.AlertesDuStaff.Alerter("doublons", texte, compte));
            _maintenant = horloge ?? (() => DateTime.UtcNow);
        }

        public MagasinActions Magasin => _magasin;

        /// <summary>Les objets en double : tous (<paramref name="uids"/> null) ou seulement ceux-là.</summary>
        public List<Doublon> Chercher(IReadOnlyCollection<long>? uids = null)
        {
            if (uids != null && uids.Count == 0) return new List<Doublon>();
            using var c = new SqliteConnection(_monde);
            c.Open();
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var t = c.CreateCommand())
            {
                t.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                using var l = t.ExecuteReader();
                while (l.Read()) tables.Add(l.GetString(0));
            }
            var parts = Lieux.Where(x => tables.Contains(x.Table))
                             .Select(x => $"SELECT x.Uid AS Uid, x.Gid AS Gid, '{x.Table}' AS Lieu, IFNULL({x.Compte}, 0) AS Compte FROM {x.Table} x WHERE x.Uid > 0")
                             .ToList();
            if (parts.Count == 0) return new List<Doublon>();

            using var q = c.CreateCommand();
            string filtre = "";
            if (uids != null)
            {
                var noms = new List<string>();
                int i = 0;
                foreach (long u in uids.Distinct())
                {
                    string n = "$u" + i++;
                    noms.Add(n);
                    q.Parameters.AddWithValue(n, u);
                }
                filtre = " WHERE Uid IN (" + string.Join(", ", noms) + ")";
            }
            // Les noms de table viennent de la liste ci-dessus, jamais de dehors.
            q.CommandText = "WITH u AS (" + string.Join(" UNION ALL ", parts) + ") " +
                            "SELECT Uid, Gid, Lieu, Compte FROM u WHERE Uid IN (SELECT Uid FROM u" + filtre + " GROUP BY Uid HAVING COUNT(*) > 1) ORDER BY Uid;";
            var trouves = new Dictionary<long, (int Gid, List<(string, long)> Places)>();
            using (var l = q.ExecuteReader())
            {
                while (l.Read())
                {
                    long uid = l.GetInt64(0);
                    if (!trouves.TryGetValue(uid, out var d)) trouves[uid] = d = (l.GetInt32(1), new List<(string, long)>());
                    d.Places.Add((l.GetString(2), l.GetInt64(3)));
                }
            }
            return trouves.Select(kv => new Doublon(kv.Key, kv.Value.Gid, kv.Value.Places)).ToList();
        }

        /// <summary>
        /// Cherche (tout, ou ces objets), gèle et alerte pour chaque doublon nouveau. Rend les doublons gelés cette fois.
        /// </summary>
        public List<Doublon> Verifier(IReadOnlyCollection<long>? uids = null, bool geler = true)
        {
            var gels = new List<Doublon>();
            foreach (var d in Chercher(uids))
            {
                string comptes = string.Join(",", d.Comptes);
                var enCours = _magasin.DoublonEnCours(d.Uid);
                if (enCours != null)
                {
                    // Déjà gelé : un compte nouveau (l'objet a encore bougé) est gelé aussi.
                    var deja = Liste(enCours.Comptes);
                    var nouveaux = d.Comptes.Where(x => !deja.Contains(x)).ToList();
                    if (nouveaux.Count == 0 || !geler) continue;
                    foreach (long compte in nouveaux) Geler(compte, d.Uid, d.Gid);
                    continue;
                }
                var leve = _magasin.DernierLeve(d.Uid);
                if (leve != null && Liste(leve.Comptes).SetEquals(d.Comptes)) continue; // le staff l'a déjà vu et débloqué

                if (!geler) { gels.Add(d); continue; }
                _magasin.NoterDoublon(d.Uid, d.Gid, string.Join(",", d.Places.Select(p => p.Lieu + ":" + p.Compte)), comptes, _maintenant());
                foreach (long compte in d.Comptes) Geler(compte, d.Uid, d.Gid);

                string lieux = string.Join(", ", d.Places.Select(p => TextesJournalActions.Get("lieu." + p.Lieu)));
                string texte = TextesJournalActions.Get("alerte.doublon", d.Gid, d.Uid, d.Places.Count, lieux,
                    d.Comptes.Count == 0 ? "—" : string.Join(", ", d.Comptes.Select(JournalActions.Nom)));
                Console.WriteLine("[Doublons] " + texte);
                try { ActivityJournal.Current.Write("doublon.gel", d.Comptes.FirstOrDefault(), details: new { uid = d.Uid, gid = d.Gid, comptes, lieux = d.Places.Select(p => p.Lieu).ToArray() }); }
                catch (Exception) { }
                // Une seule alerte par doublon (le texte cite tous les comptes gelés).
                _alerter(texte, d.Comptes.FirstOrDefault());
                gels.Add(d);
            }
            return gels;
        }

        /// <summary>Le staff débloque un doublon : les comptes n'ont plus de gel, sauf s'ils ont un autre doublon gelé.</summary>
        public (bool Fait, string Erreur, IReadOnlyList<long> Comptes) Lever(long id, string qui)
        {
            var d = _magasin.Doublon(id);
            if (d == null) return (false, "absent", Array.Empty<long>());
            if (d.LeveLe != null) return (false, "deja", Array.Empty<long>());
            if (!_magasin.LeverDoublon(id, qui, _maintenant())) return (false, "deja", Array.Empty<long>());

            var encoreGeles = _magasin.Doublons(seulementGeles: true, 5000).SelectMany(x => Liste(x.Comptes)).ToHashSet();
            var leves = new List<long>();
            foreach (long compte in Liste(d.Comptes))
            {
                if (encoreGeles.Contains(compte)) continue;
                _restrictions()?.Lever(compte, GenreRestriction.DoublonGele, qui);
                leves.Add(compte);
            }
            string texte = TextesJournalActions.Get("alerte.doublon.leve", d.Uid, string.Join(", ", Liste(d.Comptes)), qui);
            Console.WriteLine("[Doublons] " + texte);
            try { ActivityJournal.Current.Write("doublon.leve", Liste(d.Comptes).FirstOrDefault(), details: new { uid = d.Uid, qui }); }
            catch (Exception) { }
            return (true, "", leves);
        }

        private void Geler(long compte, long uid, int gid)
        {
            if (compte <= 0) return;
            try
            {
                _restrictions()?.Poser(compte, GenreRestriction.DoublonGele, null, TextesJournalActions.Get("doublon.motif", gid, uid), SourcePrefixe + uid);
            }
            catch (Exception ex) { Console.WriteLine($"[Doublons] Gel du compte {compte} impossible : {ex.GetType().Name}"); }
        }

        internal static HashSet<long> Liste(string comptes)
            => (comptes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                              .Select(s => long.TryParse(s, out long n) ? n : 0).Where(n => n > 0).ToHashSet();
    }
}
