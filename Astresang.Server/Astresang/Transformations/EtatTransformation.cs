using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Ajouts.Transformations
{
    // ─── Potions de transformation (étape D1b-288) ───────────────────────────────────────────────
    //
    // Une potion de transformation (type 27) change l'apparence du personnage HORS combat, et l'apparence
    // reste en combat (elle passe par BuildLook, que le combat relit). L'état est sauvegardé en base et
    // finit après N combats (effet 811 de la potion) ou à l'échéance (effet 2833, en minutes).
    //
    //   197  « Se transforme en #1 »    : #1 = un monstre (DiceNum du MODÈLE) ; son apparence remplace tout.
    //   149  « Change l'apparence »     : une apparence (Value) ; seuls les os de la racine changent.
    //   146  « Change les paroles »     : un parler (Value) ; le chat du personnage est réécrit.
    //   205  (sans texte dans le client) : valeurs gardées et notées au journal, sans effet (sens inconnu).
    //   811  « #3 combats restants »    : durée en combats.
    //   2833 « Expiration : #1 »        : durée en minutes.
    //
    // Ce fichier ne contient que la règle (pure, testée).

    /// <summary>Une ligne d'effet du MODÈLE de l'objet (world.db), avec ses trois nombres.</summary>
    public readonly record struct LigneModele(int Effet, int DiceNum, int DiceSide, int Value);

    /// <summary>
    /// L'état « transformé » d'un personnage. <paramref name="Combats"/> : combats restants, -1 = pas de limite en
    /// combats. <paramref name="Fin"/> : échéance (secondes Unix), 0 = aucune.
    /// </summary>
    public sealed record EtatTransformation(long Personnage, int Objet, int Monstre, int Apparence, int Paroles,
                                            string Restrictions, int Combats, long Fin, long Depuis)
    {
        public bool ALimiteDeCombats => Combats >= 0;

        /// <summary>Plus rien à montrer ni à faire : l'état peut partir.</summary>
        public bool Vide => Monstre <= 0 && Apparence <= 0 && Paroles <= 0 && string.IsNullOrEmpty(Restrictions);

        public bool Expiree(long maintenant) => Fin > 0 && maintenant >= Fin;

        public string Decrire()
        {
            var parts = new List<string>();
            if (Monstre > 0) parts.Add($"monstre {Monstre}");
            if (Apparence > 0) parts.Add($"apparence {Apparence}");
            if (Paroles > 0) parts.Add($"paroles {Paroles}");
            if (!string.IsNullOrEmpty(Restrictions)) parts.Add($"205 [{Restrictions}]");
            string duree = ALimiteDeCombats ? $"{Combats} combat(s) restant(s)" : "sans limite de combats";
            if (Fin > 0) duree += $", échéance {DateTimeOffset.FromUnixTimeSeconds(Fin):yyyy-MM-dd HH:mm} UTC";
            return string.Join(", ", parts) + " ; " + duree;
        }
    }

    public static class ReglesTransformation
    {
        public const int SeTransformeEn = 197;
        public const int ChangeApparence = 149;
        public const int ChangeParoles = 146;
        public const int Effet205 = 205;
        public const int CombatsRestants = 811;
        public const int Expiration = 2833;

        /// <summary>
        /// Un nouvel état pour l'objet utilisé, sans effet encore posé : la durée vient du modèle. 811 donne les
        /// combats ; 2833 l'échéance ; ni l'un ni l'autre : <paramref name="combatsParDefaut"/> combats (le client
        /// dit de la Transformation abraknyde que la magie cesse au premier combat : 1 par défaut, réglable).
        /// </summary>
        public static EtatTransformation Nouveau(long personnage, int objet, IReadOnlyList<LigneModele> modele,
                                                 long maintenant, int combatsParDefaut)
        {
            int combats = -1;
            long fin = 0;
            var n811 = modele.FirstOrDefault(l => l.Effet == CombatsRestants);
            var n2833 = modele.FirstOrDefault(l => l.Effet == Expiration);
            int nCombats = n811.Effet == CombatsRestants ? Nombre(n811) : 0;
            int minutes = n2833.Effet == Expiration ? Nombre(n2833) : 0;
            if (nCombats > 0) combats = nCombats;
            if (minutes > 0) fin = maintenant + minutes * 60L;
            if (combats < 0 && fin == 0) combats = Math.Max(1, combatsParDefaut);
            return new EtatTransformation(personnage, objet, 0, 0, 0, "", combats, fin, maintenant);
        }

        /// <summary>La valeur portée par une ligne : Value, sinon DiceNum (811 et 2833 la mettent en Value).</summary>
        public static int Nombre(LigneModele l) => l.Value != 0 ? l.Value : l.DiceNum;

        /// <summary>Le monstre de l'effet 197 : le DiceNum du modèle (l'objet en sac n'a gardé que Value).</summary>
        public static int MonstreDe(IReadOnlyList<LigneModele> modele)
        {
            foreach (var l in modele)
                if (l.Effet == SeTransformeEn && l.DiceNum > 0) return l.DiceNum;
            return 0;
        }

        /// <summary>Les valeurs 205 du modèle, dans l'ordre, séparées par des virgules.</summary>
        public static string Restrictions(IReadOnlyList<LigneModele> modele)
            => string.Join(",", modele.Where(l => l.Effet == Effet205).Select(l => Nombre(l)));

        /// <summary>
        /// Un combat fini. Null : la transformation se termine (dernier combat). Sans limite de combats, rien ne
        /// change.
        /// </summary>
        public static EtatTransformation? ApresCombat(EtatTransformation e)
        {
            if (!e.ALimiteDeCombats) return e;
            int reste = e.Combats - 1;
            return reste <= 0 ? null : e with { Combats = reste };
        }
    }
}
