using System;
using System.Collections.Generic;
using System.Globalization;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>
    /// La fiche de ligue de la fenêtre du Kolizéum : le message <c>lty</c> (ArenaUpdatePlayerInformationEvent),
    /// étape D1b-279. Le sens de chaque champ est lu dans le client 3.6.10.11 par REA
    /// (<c>developpement/D1b-279-…/essais/rea/</c>) :
    /// </summary>
    /// <remarks>
    /// <code>
    ///   fff.fbg (le lecteur du lty)
    ///     f2  string     → DateTime.Parse(…, InvariantCulture, RoundtripKind) : fin de la saison
    ///     f3  liste<ltw> → un « oa » par mode, rangé par le f1 (le mode, énuméré lsg 0..3)
    ///     f1, f4, f5     → non lus par cette fenêtre (rien envoyé)
    ///   oa..ctor (ltw → oa), puis UpdateClassicMode / UpdateUILeague / UpdateUIVictories :
    ///     f1 mode        0 = 1 contre 1, 1 = 2 contre 2, 2 = 3 contre 3, 3 = événement
    ///     f2             copié (oa+0x14) mais lu nulle part dans la fenêtre : meilleure cote (supposé)
    ///     f3             id de la meilleure ligue de la saison (icône « tx_bestLeague »)
    ///     f4             combats de placement restants (lus seulement si la ligue est &lt; 1)
    ///     f5 / f6        victoires / combats de la saison (« lbl_seasonVictories »)
    ///     f7 / f10       victoires / combats du jour (« lbl_dailyVictories »)
    ///     f8 ltu { 1: id de la ligue actuelle, 2: cote (barre : (cote − min) / (max − min)),
    ///              3: énuméré lts (non lu), 4: copié (oa+0x58), non lu ici : rang (supposé) }
    ///     f9 ltr         non lu
    /// </code>
    /// </remarks>
    internal static class MessageLigue
    {
        /// <summary>Une ligne de la fiche : la cote d'un mode, et son rang dans la saison.</summary>
        internal sealed record Ligne(CoteKolizeum Cote, int Rang);

        /// <summary>Le ltw d'un mode.</summary>
        internal static Pb Ltw(DonneesLigues donnees, Ligne l, int jour)
        {
            var c = l.Cote;
            var (vJour, cJour) = c.DuJour(jour);
            var actuelle = donnees.ParId(c.Ligue) ?? donnees.LigueApres(null, c.Cote);
            var parMeilleure = donnees.LigueApres(null, c.Meilleure);
            var meilleure = parMeilleure.Min >= actuelle.Min ? parMeilleure : actuelle;

            var ltu = Pb.New()
                .VarIfNotZero(1, actuelle.Id)
                .VarIfNotZero(2, c.Cote)
                .VarIfNotZero(4, l.Rang);

            return Pb.New()
                .VarIfNotZero(1, Math.Clamp(c.Mode, 1, 3) - 1)
                .VarIfNotZero(2, c.Meilleure)
                .VarIfNotZero(3, meilleure.Id)
                .VarIfNotZero(5, c.Victoires)
                .VarIfNotZero(6, c.Victoires + c.Defaites)
                .VarIfNotZero(7, vJour)
                .Msg(8, ltu)
                .VarIfNotZero(10, cJour);
        }

        /// <summary>Le lty entier : la fin de la saison et un ltw par mode joué.</summary>
        internal static byte[] Construire(DonneesLigues donnees, DateTime finSaison, IEnumerable<Ligne> lignes, int jour)
        {
            var lty = Pb.New();
            if (finSaison > DateTime.MinValue)
                lty.Str(2, DateTime.SpecifyKind(finSaison, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            var joues = new HashSet<int>();
            foreach (var l in lignes)
            {
                lty.Msg(3, Ltw(donnees, l, jour));
                joues.Add(Math.Clamp(l.Cote.Mode, 1, 3) - 1);
            }
            // Les modes jamais joués, comme le lty de l'officiel (capture de datos/world_etapa1_tras_elegir_personaje.bin :
            // « f3 = -1, f4 = 5, f8 { f1 = -1 } » pour chacun des quatre modes) : pas de ligue, des combats de
            // placement restants. Ici une ligue est donnée dès le premier combat : 1 restant (supposé).
            for (int mode = 0; mode <= 3; mode++)
            {
                if (joues.Contains(mode)) continue;
                lty.Msg(3, Pb.New().VarIfNotZero(1, mode).Var(3, -1).Var(4, PlacementRestant).Msg(8, Pb.New().Var(1, -1)));
            }
            return lty.Build();
        }

        /// <summary>Combats de placement montrés pour un mode jamais joué (l'officiel en demande 5 ; ici 1, supposé).</summary>
        internal const int PlacementRestant = 1;
    }
}
