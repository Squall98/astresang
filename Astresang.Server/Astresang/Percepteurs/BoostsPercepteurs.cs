using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>
    /// Le percepteur s'améliore avec sa guilde (étape D1b-221, DV.172) : pods, prospection, sagesse et nombre
    /// de percepteurs suivent le niveau de la guilde, comme les boosts de guilde de Dofus 2.x (avant la 2.67).
    /// Dans Dofus 2.x chaque niveau donnait des points à placer, de 1 000 à 5 000 pods, de 100 à 500 de
    /// prospection, de 0 à 400 de sagesse et de 1 à 50 percepteurs ; ici il n'y a pas de fenêtre pour les
    /// placer : les valeurs montent toutes seules avec le niveau, par paliers « niveau:valeur » réglables
    /// (entre deux paliers, la valeur monte en ligne droite ; avant le premier et après le dernier, elle reste).
    /// Réglage <c>percepteurs.boosts_actifs</c> à non : les valeurs fixes d'avant (pods, prospection, nombre).
    /// </summary>
    public static class BoostsPercepteurs
    {
        public const string Actifs = "percepteurs.boosts_actifs";
        public const string Pods = "percepteurs.boost_pods";
        public const string Prospection = "percepteurs.boost_prospection";
        public const string Sagesse = "percepteurs.boost_sagesse";
        public const string Nombre = "percepteurs.boost_nombre";

        // Dofus 2.x, du niveau 1 au niveau maximum de guilde d'Astresang (guilde_xp.niveau_max : 20).
        public const string PodsDofus2 = "1:1000,20:5000";
        public const string ProspectionDofus2 = "1:100,20:500";
        public const string SagesseDofus2 = "1:0,20:400";
        public const string NombreDofus2 = "1:1,20:50";

        /// <summary>Lit « 1:1000,20:5000 » (couples faux ignorés), rangé par niveau.</summary>
        public static List<(int Niveau, long Valeur)> Lire(string? texte)
        {
            var sortie = new List<(int, long)>();
            foreach (var morceau in (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var p = morceau.Split(':', StringSplitOptions.TrimEntries);
                if (p.Length == 2
                    && int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1
                    && long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) && v >= 0)
                    sortie.Add((n, v));
            }
            return sortie.GroupBy(x => x.Item1).Select(g => g.Last()).OrderBy(x => x.Item1).ToList();
        }

        /// <summary>La valeur des paliers à ce niveau, ou <paramref name="defaut"/> si les paliers sont vides.</summary>
        public static long Valeur(IReadOnlyList<(int Niveau, long Valeur)> paliers, int niveau, long defaut)
        {
            if (paliers.Count == 0) return defaut;
            if (niveau <= paliers[0].Niveau) return paliers[0].Valeur;
            for (int i = 1; i < paliers.Count; i++)
            {
                var (n1, v1) = paliers[i - 1];
                var (n2, v2) = paliers[i];
                if (niveau <= n2)
                    return v1 + (long)Math.Floor((double)(v2 - v1) * (niveau - n1) / (n2 - n1));
            }
            return paliers[^1].Valeur;
        }

        /// <summary>Les règles pour une guilde de ce niveau : celles du moment, pods, prospection, sagesse et nombre selon le niveau.</summary>
        public static ReglesPercepteurs PourNiveau(ReglesPercepteurs r, int niveau, bool actifs,
                                                  string pods, string prospection, string sagesse, string nombre)
        {
            if (!actifs) return r;
            return r with
            {
                Pods = (int)Math.Min(int.MaxValue, Valeur(Lire(pods), niveau, r.Pods)),
                Prospection = (int)Math.Min(int.MaxValue, Valeur(Lire(prospection), niveau, r.Prospection)),
                Sagesse = (int)Math.Min(int.MaxValue, Valeur(Lire(sagesse), niveau, r.Sagesse)),
                MaxParGuilde = (int)Math.Min(int.MaxValue, Valeur(Lire(nombre), niveau, r.MaxParGuilde)),
            };
        }

        /// <summary>Les règles du moment pour une guilde de ce niveau (réglages du panel).</summary>
        internal static ReglesPercepteurs PourNiveau(int niveau)
            => PourNiveau(ReglagesPercepteurs.Actuelles(), niveau,
                          ReglagesPercepteurs.OuiNon(Actifs, true),
                          Texte(Pods, PodsDofus2), Texte(Prospection, ProspectionDofus2),
                          Texte(Sagesse, SagesseDofus2), Texte(Nombre, NombreDofus2));

        /// <summary>Les règles du moment pour cette guilde (son niveau ; 1 si elle est introuvable).</summary>
        internal static ReglesPercepteurs PourLaGuilde(long guilde)
        {
            int niveau = 1;
            try { niveau = Math.Max(1, GuildStore.ById(guilde)?.Level ?? 1); }
            catch { }
            return PourNiveau(niveau);
        }

        private static string Texte(string cle, string defaut)
        {
            try { return ReglagesServeur.Valeur(cle) ?? defaut; }
            catch { return defaut; }
        }

        internal static IEnumerable<Reglage> Declarer(string module)
        {
            yield return Reglage.OuiNon(Actifs, module, "Le percepteur s'améliore avec le niveau de sa guilde (pods, prospection, sagesse, nombre), comme les boosts de Dofus 2.x ; non : les valeurs fixes (pods, prospection, percepteurs par guilde).", true);
            yield return Reglage.Texte(Pods, module, "Pods du percepteur selon le niveau de la guilde, « niveau:pods » séparés par des virgules (ligne droite entre deux paliers ; Dofus 2.x : 1 000 à 5 000).", PodsDofus2);
            yield return Reglage.Texte(Prospection, module, "Prospection du percepteur selon le niveau de la guilde, « niveau:prospection » (Dofus 2.x : 100 à 500).", ProspectionDofus2);
            yield return Reglage.Texte(Sagesse, module, "Sagesse du percepteur selon le niveau de la guilde, « niveau:sagesse » : elle multiplie l'XP qu'il garde pour la guilde (+1 % par point ; Dofus 2.x : 0 à 400).", SagesseDofus2);
            yield return Reglage.Texte(Nombre, module, "Percepteurs posés en même temps selon le niveau de la guilde, « niveau:nombre » (Dofus 2.x : 1 à 50).", NombreDofus2);
        }
    }
}
