using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Content;
using Astresang.World.Maps;

namespace Astresang.Server.Ajouts.Agression
{
    /// <summary>
    /// Les monstres agressifs (étape D1b-34) : la règle, sans réseau ni session.
    /// </summary>
    /// <remarks>
    /// <para>La règle officielle (devblog « Changes to the monster attack system », Dofus 2.45, par
    /// recherche web le 08/11/2026), avec les valeurs que le client porte pour chaque monstre
    /// (<c>MonsterTemplates</c>) :</para>
    /// <list type="bullet">
    /// <item><c>aggressiveZoneSize</c> : le champ de vision, en cases (3 pour 4 225 monstres, 0 pour 882 qui
    /// n'attaquent jamais). Il se mesure depuis la case du groupe (son chef), en pas (distance de combat).</item>
    /// <item><c>aggressiveLevelDiff</c> : le monstre attaque si SON niveau dépasse celui du personnage de PLUS de cet
    /// écart (50 pour 4 202 monstres : un monstre 140 attaque un personnage 80, pas un 90). −200 (19 monstres,
    /// les « toujours agressifs » comme les Wabbits) : quel que soit le niveau.</item>
    /// <item><c>aggressiveImmunityCriterion</c> : le personnage qui le remplit est épargné (<c>PO=9910</c>, le
    /// Touflage, pour 4 130 monstres ; une quête, une sous-zone, la lumière d'une raid pour les autres).</item>
    /// <item><c>aggressiveAttackDelay</c> : combien de temps le personnage doit rester dans le champ de vision
    /// avant l'attaque (10 000 ms dans les données ; le devblog de 2018 disait « plus de 3 secondes »).</item>
    /// </list>
    /// <para>Un groupe attaque si au moins un de ses monstres le peut (niveau et immunité) ; il voit à la plus
    /// grande des visions de ces monstres-là, et attend le plus court de leurs délais.</para>
    /// </remarks>
    public static class Agression
    {
        public const string CleActif = "agression.actif";
        public const string CleDelai = "agression.delai_ms";
        public const string CleDonjons = "agression.donjons";
        public const string CleVeille = "agression.veille_ms";
        public const string CleApresPose = "agression.apres_pose_ms";
        public const string CleAlerte = "agression.alerte";

        /// <summary>
        /// L'alerte au-dessus du groupe (étape D1b-55) : <c>MonsterAngryAtPlayerEvent</c> du client 3.6.10.11,
        /// lu par REA (<c>eht.yam</c> appelle <c>RoleplayEntitiesService.OnMonsterAngryAtPlayer</c>) :
        /// f1 le groupe, f2 l'heure de l'attaque, f3 le personnage visé (le client ignore l'alerte qui ne le
        /// vise pas), f5 l'heure où l'alerte s'affiche (millisecondes Unix ; passée = tout de suite).
        /// Le client retire l'icône tout seul à l'heure de l'attaque.
        /// </summary>
        public const string OpAlerte = "hpk";

        /// <summary>Retirer l'alerte d'un groupe (<c>eht.yal</c> → <c>RemoveAggression</c>) : f1 le groupe.</summary>
        public const string OpFinAlerte = "hpl";

        /// <summary>L'écart de niveau qui veut dire « toujours agressif », quel que soit le niveau.</summary>
        public const int ToujoursAgressif = -200;

        /// <summary>Ce que les données disent de l'agressivité d'un monstre.</summary>
        public sealed record Fiche(int Zone, int EcartNiveau, int DelaiMs, string Immunite)
        {
            public static readonly Fiche Paisible = new(0, 0, 0, "");
            public bool Agressif => Zone > 0;
        }

        /// <summary>Un groupe qui va attaquer : lequel, à quelle distance, après combien de temps.</summary>
        public sealed record Menace(MobSpawnManager.MobGroup Groupe, int Distance, int DelaiMs);

        // ─── La règle ───────────────────────────────────────────────────────────

        /// <summary>Ce monstre (de ce niveau) attaque-t-il un personnage de ce niveau ? Sans l'immunité.</summary>
        public static bool NiveauPermet(Fiche fiche, int niveauMonstre, int niveauPersonnage)
        {
            if (fiche == null || !fiche.Agressif) return false;
            if (fiche.EcartNiveau <= ToujoursAgressif) return true;
            return niveauMonstre - niveauPersonnage > fiche.EcartNiveau;
        }

        /// <summary>
        /// Le groupe qui attaque ce personnage, s'il y en a un : le plus proche, puis le plus fort.
        /// </summary>
        /// <param name="groupes">Les groupes de la carte.</param>
        /// <param name="caseJoueur">Où est le personnage.</param>
        /// <param name="niveauJoueur">Son niveau.</param>
        /// <param name="ficheDe">Les données d'un monstre (son modèle).</param>
        /// <param name="immunise">Le critère d'immunité est-il rempli (vrai = épargné) ?</param>
        /// <param name="occupe">Le groupe est-il déjà en combat ?</param>
        /// <param name="delaiForce">−1 : le délai des données ; sinon ce délai pour tous.</param>
        public static Menace? Choisir(IEnumerable<MobSpawnManager.MobGroup> groupes, int caseJoueur, int niveauJoueur,
                                      Func<int, Fiche> ficheDe, Func<string, bool> immunise,
                                      Func<MobSpawnManager.MobGroup, bool> occupe, long delaiForce = -1)
        {
            Menace? meilleure = null;
            int niveauMeilleure = 0;
            foreach (var g in groupes ?? Enumerable.Empty<MobSpawnManager.MobGroup>())
            {
                if (g == null || g.Members.Count == 0 || occupe(g)) continue;
                int distance = MapGeometry.Distance(g.CellId, caseJoueur);
                if (distance >= 999) continue;

                int vision = 0, delai = int.MaxValue, niveau = 0;
                foreach (var m in g.Members)
                {
                    if (m?.Monster == null) continue;
                    var fiche = ficheDe(m.Monster.Id) ?? Fiche.Paisible;
                    if (!NiveauPermet(fiche, m.Level, niveauJoueur)) continue;
                    if (!string.IsNullOrWhiteSpace(fiche.Immunite) && immunise(fiche.Immunite)) continue;
                    vision = Math.Max(vision, fiche.Zone);
                    delai = Math.Min(delai, Math.Max(0, fiche.DelaiMs));
                    niveau = Math.Max(niveau, m.Level);
                }
                if (vision == 0 || distance > vision) continue;
                if (delaiForce >= 0) delai = (int)Math.Min(delaiForce, int.MaxValue);

                if (meilleure == null || distance < meilleure.Distance ||
                    (distance == meilleure.Distance && niveau > niveauMeilleure))
                {
                    meilleure = new Menace(g, distance, delai);
                    niveauMeilleure = niveau;
                }
            }
            return meilleure;
        }

        /// <summary>
        /// L'immunité, lue comme le serveur sait la lire : un critère rempli épargne, un critère qui ne se
        /// laisse pas lire aussi (mieux vaut épargner que d'attaquer sur un doute).
        /// </summary>
        public static bool Immunise(string critere, Criterion.Resolver repondre)
        {
            if (string.IsNullOrWhiteSpace(critere)) return false;
            return Criterion.Evaluate(critere, repondre) != Answer.False;
        }

        /// <summary>Le temps qu'il faut pour marcher ce chemin (les cases clés du client), à peu près.</summary>
        public static int DureeMarcheMs(IReadOnlyList<long> cases)
        {
            if (cases == null || cases.Count < 2) return 0;
            int pas = 0;
            for (int i = 1; i < cases.Count; i++)
            {
                int d = MapGeometry.Distance((int)cases[i - 1], (int)cases[i]);
                if (d < 999) pas += d;
            }
            // Le personnage court au-delà de deux cases (≈ 250 ms la case), marche en deçà (≈ 500 ms).
            return pas <= 2 ? pas * 500 : pas * 250;
        }

        /// <summary>
        /// Un groupe de la carte pourrait-il un jour attaquer ce personnage (niveau seulement, sans la distance,
        /// l'immunité ni le combat en cours) ? Non : inutile de veiller sur lui ici.
        /// </summary>
        public static bool PeutMenacer(IEnumerable<MobSpawnManager.MobGroup> groupes, int niveauJoueur, Func<int, Fiche> ficheDe)
            => (groupes ?? Enumerable.Empty<MobSpawnManager.MobGroup>()).Any(g => g?.Members != null && g.Members.Any(m =>
                   m?.Monster != null && NiveauPermet(ficheDe(m.Monster.Id) ?? Fiche.Paisible, m.Level, niveauJoueur)));

        // ─── La veille (étape D1b-55) ───────────────────────────────────────────

        public enum Geste { Attendre, Alerter, Attaquer, Arreter }

        /// <summary>Ce que fait la veille à ce réveil : le geste, combien attendre ensuite, et s'il faut retirer l'alerte affichée.</summary>
        public sealed record Pas(Geste Geste, int AttenteMs, bool RetirerAlerte);

        /// <summary>
        /// La veille d'un personnage arrêté : à chaque réveil, que faire ? Sans menace (ou s'il est occupé :
        /// PNJ, échange, banque, HDV), l'alerte s'en va et on regarde de nouveau dans <paramref name="veilleMs"/>
        /// (0 : plus de veille, comme avant l'étape D1b-55) ; une menace nouvelle met l'alerte et lance le délai
        /// en entier ; la même menace attaque une fois l'heure passée.
        /// </summary>
        /// <param name="menace">Le groupe qui le voit maintenant (null : aucun).</param>
        /// <param name="occupe">Le personnage est-il occupé ?</param>
        /// <param name="alerte">Le groupe dont l'alerte est affichée (null : aucune).</param>
        /// <param name="attaqueA">L'heure de l'attaque de cette alerte (ms).</param>
        /// <param name="maintenant">L'heure (ms).</param>
        /// <param name="peutMenacer">Un groupe de la carte pourrait-il l'attaquer (<see cref="PeutMenacer"/>) ?</param>
        /// <param name="veilleMs">Tous les combien regarder de nouveau (0 : jamais).</param>
        public static Pas Decider(Menace? menace, bool occupe, long? alerte, long attaqueA, long maintenant,
                                  bool peutMenacer, int veilleMs)
        {
            int Borne(long ms) => (int)Math.Clamp(veilleMs > 0 ? Math.Min(ms, veilleMs) : ms, 0, int.MaxValue);

            if (menace != null && !occupe)
            {
                if (alerte == menace.Groupe.MobId)
                {
                    long reste = attaqueA - maintenant;
                    return reste <= 0 ? new Pas(Geste.Attaquer, 0, false) : new Pas(Geste.Attendre, Borne(reste), false);
                }
                return new Pas(Geste.Alerter, Borne(menace.DelaiMs), alerte != null);
            }
            bool retirer = alerte != null;
            if (veilleMs <= 0 || !peutMenacer) return new Pas(Geste.Arreter, 0, retirer);
            return new Pas(Geste.Attendre, veilleMs, retirer);
        }

        /// <summary>L'alerte au-dessus du groupe, pour le personnage visé (<see cref="OpAlerte"/>).</summary>
        public static byte[] Alerte(long groupe, long personnage, long afficheA, long attaqueA)
            => Pb.New().Var(1, groupe).Var(2, attaqueA).Var(3, personnage).VarIfNotZero(5, afficheA).Build();

        /// <summary>Retirer l'alerte du groupe (<see cref="OpFinAlerte"/>).</summary>
        public static byte[] FinAlerte(long groupe) => Pb.New().Var(1, groupe).Build();

        // ─── Les données ────────────────────────────────────────────────────────

        private static Dictionary<int, Fiche>? _fiches;
        private static readonly object Verrou = new();

        /// <summary>Pour les tests : remplacer les données lues dans la base.</summary>
        internal static void Utiliser(Dictionary<int, Fiche>? fiches)
        {
            lock (Verrou) _fiches = fiches;
        }

        public static Fiche FicheDe(int monstre)
        {
            var fiches = _fiches;
            if (fiches == null)
            {
                lock (Verrou) fiches = _fiches ??= Lire();
            }
            return fiches.TryGetValue(monstre, out var f) ? f : Fiche.Paisible;
        }

        public static int NombreAgressifs => (_fiches ?? new()).Values.Count(f => f.Agressif);

        private static Dictionary<int, Fiche> Lire()
        {
            var table = new Dictionary<int, Fiche>();
            try
            {
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();
                var query = connection.CreateCommand();
                query.CommandText = "SELECT Id, Data FROM MonsterTemplates;";
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    if (reader.IsDBNull(1)) continue;
                    try
                    {
                        var f = Analyser(reader.GetString(1));
                        if (f.Agressif) table[reader.GetInt32(0)] = f;
                    }
                    catch { }
                }
                Console.WriteLine($"[Agression] {table.Count} monstres agressifs dans les données.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Agression] Données des monstres illisibles, aucun n'attaquera : {ex.Message}");
            }
            return table;
        }

        /// <summary>Lit les quatre champs d'agressivité du JSON d'un modèle de monstre.</summary>
        public static Fiche Analyser(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            int Entier(string nom) => r.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
            string critere = r.TryGetProperty("aggressiveImmunityCriterion", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() ?? "" : "";
            return new Fiche(Entier("aggressiveZoneSize"), Entier("aggressiveLevelDiff"), Entier("aggressiveAttackDelay"), critere);
        }

        // ─── Réglages ───────────────────────────────────────────────────────────

        public static bool Actif => ReglagesServeur.Booleen(CleActif);
        public static long DelaiForce => ReglagesServeur.Entier(CleDelai);
        public static bool Donjons => ReglagesServeur.Booleen(CleDonjons);
        public static int VeilleMs => (int)Math.Clamp(ReglagesServeur.Entier(CleVeille), 0, 60_000);
        public static bool AlerteActive => ReglagesServeur.Booleen(CleAlerte);
        public static int ApresPoseMs => (int)Math.Clamp(ReglagesServeur.Entier(CleApresPose), 0, 5_000);
    }

    /// <summary>Les réglages des monstres agressifs (panel, module « Combats »).</summary>
    internal sealed class ReglagesAgression : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Agression.CleActif, "Combats",
                "Monstres agressifs : un groupe attaque de lui-même le personnage qui reste dans son champ de vision " +
                "(s'il est assez fort pour lui, comme le jeu officiel). Non : plus aucun monstre n'attaque.",
                true);

            yield return Reglage.Nombre(Agression.CleDelai, "Combats",
                "Monstres agressifs : temps en millisecondes avant l'attaque, pour tous les monstres. " +
                "-1 : celui des données de chaque monstre (10 000 pour presque tous).",
                -1, -1, 60_000);

            yield return Reglage.OuiNon(Agression.CleDonjons, "Combats",
                "Monstres agressifs aussi dans les salles de donjon.",
                false);

            yield return Reglage.Nombre(Agression.CleVeille, "Combats",
                "Monstres agressifs : tous les combien de millisecondes le serveur regarde de nouveau un personnage " +
                "arrêté (sortie d'un dialogue ou d'un échange, groupe qui sort de combat). 0 : seulement quand il s'arrête.",
                2000, 0, 60_000);

            yield return Reglage.Nombre(Agression.CleApresPose, "Combats",
                "Monstres agressifs : millisecondes laissées au jeu pour dessiner un groupe qui vient d'apparaître " +
                "ou de bouger, avant que le guet le regarde (l'alerte partait parfois avant le groupe).",
                300, 0, 5_000);

            yield return Reglage.OuiNon(Agression.CleAlerte, "Combats",
                "Monstres agressifs : afficher l'alerte au-dessus du groupe qui a repéré le personnage, " +
                "jusqu'à son attaque (comme le jeu officiel).",
                true);
        }
    }
}
