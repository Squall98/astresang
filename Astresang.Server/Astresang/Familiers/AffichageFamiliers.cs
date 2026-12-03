using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>
    /// L'infobulle d'un familier ou d'un montilier (étape D1b-134, INV-636, 671, 676, 683) : le client lit
    /// le niveau (effet 2821) et l'XP (effet 2819) dans les dés de l'effet, pas seulement dans sa valeur.
    /// Sans eux il écrivait « ??? niveau N » et « Expérience : Maximum » pour tous.
    /// </summary>
    /// <remarks>
    /// Forme vue à l'écran avec le jeu (essais <c>infobulle</c> e1 à e4 de l'étape) :
    /// <list type="bullet">
    /// <item>2821 « #1 niveau #3 » : valeur = niveau ; premier dé = type de l'objet (1 a écrit « Amulette ») ;
    /// second dé à 0 (une valeur y fait écrire « &lt;b&gt; » devant le type).</item>
    /// <item>2819 « Expérience : #3 » : valeur = XP ; second dé = XP du niveau suivant (« 380 / 397 XP ») ;
    /// au niveau 100 les deux dés à 0 (« Maximum »). Le premier dé n'est pas écrit : on y met l'XP du début du niveau.</item>
    /// </list>
    /// Seulement à l'envoi : la base garde « [2821,N,0,0] » et « [2819,XP,0,0] » comme avant.
    /// </remarks>
    public static class AffichageFamiliers
    {
        /// <summary>Le type du modèle ; pour les tests, une table donnée remplace la base.</summary>
        internal static Func<int, int?>? TypePourTests { get; set; }

        /// <summary>
        /// Les effets tels qu'ils partent vers le client : 2821 et 2819 avec leurs dés, le reste tel quel.
        /// Un objet qui ne porte ni l'un ni l'autre ressort sans rien changer (pas de lecture du modèle).
        /// </summary>
        public static IEnumerable<Equipment.ItemEffect> PourEnvoi(int gid, IEnumerable<Equipment.ItemEffect> effets)
        {
            var liste = effets as IReadOnlyList<Equipment.ItemEffect> ?? effets.ToList();
            bool aNiveau = false, aXp = false;
            foreach (var e in liste)
            {
                if (e.Effect == ReglesFamiliers.EffetNiveau) aNiveau = true;
                else if (e.Effect == ReglesFamiliers.EffetXp) aXp = true;
            }
            if (!aNiveau && !aXp) return liste;

            int type = aNiveau ? (TypeDe(gid) ?? 0) : 0;
            var resultat = new List<Equipment.ItemEffect>(liste.Count);
            foreach (var e in liste)
            {
                if (e.Effect == ReglesFamiliers.EffetNiveau && string.IsNullOrEmpty(e.Text))
                    resultat.Add(Niveau(e.Value, type));
                else if (e.Effect == ReglesFamiliers.EffetXp && string.IsNullOrEmpty(e.Text))
                    resultat.Add(Xp(e.Value));
                else
                    resultat.Add(e);
            }
            return resultat;
        }

        /// <summary>L'effet « niveau » avec le type de l'objet dans le premier dé (0 si le type est inconnu).</summary>
        public static Equipment.ItemEffect Niveau(long niveau, int type)
            => new(ReglesFamiliers.EffetNiveau, niveau, Math.Max(0, type), 0);

        /// <summary>L'effet « Expérience » avec le début du niveau et le seuil du suivant (0 au niveau 100).</summary>
        public static Equipment.ItemEffect Xp(long xp)
        {
            var table = DonneesFamiliers.XpParNiveau;
            long x = Math.Clamp(xp, 0, ReglesFamiliers.XpMax);
            int n = ReglesFamiliers.NiveauPour(x);
            // Niveau 100 : les deux dés à 0 (forme « Maximum » vue en e2). Au niveau 100 le client n'écrit de
            // toute façon pas la ligne d'XP, quels que soient les dés (rejeu v4 du 23/11, deux passages).
            if (n >= ReglesFamiliers.NiveauMax) return new(ReglesFamiliers.EffetXp, xp, 0, 0);
            return new(ReglesFamiliers.EffetXp, xp, table[n], table[n + 1]);
        }

        private static int? TypeDe(int gid)
        {
            if (TypePourTests != null) return TypePourTests(gid);
            try { return Forgemagic.TemplateOf(gid)?.Type; }
            catch { return null; }
        }
    }
}
