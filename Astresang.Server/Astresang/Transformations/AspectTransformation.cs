using System;
using System.Collections.Generic;
using System.Globalization;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Transformations
{
    /// <summary>
    /// L'apparence d'un personnage transformé (étape D1b-288), au format du bloc d'aspect du protocole 3.6
    /// (celui de <see cref="Managers.BreedLookTable.BuildLook"/>) : f1 couleurs indexées, f2 = 3, f3 os,
    /// f5 échelle, f6 peaux.
    /// </summary>
    /// <remarks>
    /// Le monstre arrive sous la forme de world.db, <c>{os|peaux|couleurs|échelle}</c> : <c>{279}</c>,
    /// <c>{647|||100}</c>, <c>{1|3252,3284||40}</c>, <c>{346||3=15174155,2=6566934|110}</c>. Un nombre seul est
    /// l'os (c'est aussi ce que le paquet d'invocation envoie, mesuré sur la Balise de survie 8348).
    /// </remarks>
    public static class AspectTransformation
    {
        private const int TypeAspect = 3;

        /// <summary>Le bloc d'aspect d'un monstre, ou null si la chaîne ne donne pas d'os.</summary>
        public static byte[]? DuMonstre(string? accolades)
        {
            if (string.IsNullOrWhiteSpace(accolades)) return null;
            string[] p = accolades.Trim().Trim('{', '}').Split('|');
            if (!int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int os) || os <= 0) return null;

            var peaux = Nombres(p.Length > 1 ? p[1] : "");
            var couleurs = Couleurs(p.Length > 2 ? p[2] : "");
            long echelle = 0;
            if (p.Length > 3) long.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out echelle);

            var pb = Pb.New();
            if (couleurs.Count > 0) pb.Packed(1, couleurs);
            pb.Var(2, TypeAspect);
            pb.Var(3, os);
            if (echelle > 0) pb.Packed(5, new[] { echelle });
            if (peaux.Count > 0) pb.Packed(6, peaux);
            return pb.Build();
        }

        /// <summary>
        /// L'aspect à montrer : le monstre s'il est connu, sinon l'apparence (son aspect entier s'il est connu,
        /// D1b-288b ; sinon os de la racine remplacés, comme le fait l'effet 149 en combat), sinon l'aspect normal
        /// tel quel (paroles seules : rien ne se voit).
        /// </summary>
        public static byte[] Appliquer(EtatTransformation etat, byte[] normal, Func<int, string?> lookDuMonstre,
                                       Func<int, int> osDeLApparence, Func<int, string?>? lookDeLApparence = null)
        {
            if (etat.Monstre > 0 && DuMonstre(lookDuMonstre(etat.Monstre)) is { } monstre) return monstre;
            if (etat.Apparence > 0)
            {
                if (lookDeLApparence != null && DuMonstre(lookDeLApparence(etat.Apparence)) is { } aspect) return aspect;
                int os = osDeLApparence(etat.Apparence);
                if (os > 0) return FightProtocol.WithRootBones(normal, os);
            }
            return normal;
        }

        private static List<long> Nombres(string texte)
        {
            var l = new List<long>();
            foreach (string s in texte.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) && n > 0) l.Add(n);
            return l;
        }

        /// <summary>« 2=5131854,3=7677792 » : chaque couleur part indexée, (index &lt;&lt; 24) | rgb, triée par index.</summary>
        private static List<long> Couleurs(string texte)
        {
            var parIndex = new SortedDictionary<int, long>();
            foreach (string s in texte.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = s.Split('=');
                if (kv.Length != 2) continue;
                if (!int.TryParse(kv[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) || i <= 0) continue;
                string v = kv[1].Trim();
                long rgb;
                bool ok = v.StartsWith("#")
                    ? long.TryParse(v.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)
                    : long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out rgb);
                if (ok) parIndex[i] = ((long)i << 24) | (rgb & 0xFFFFFF);
            }
            return new List<long>(parIndex.Values);
        }
    }
}
