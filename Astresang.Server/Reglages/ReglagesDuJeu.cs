using System.Collections.Generic;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Les réglages de test que l'émulateur avait en dur (état des lieux D1a-06), devenus des
    /// réglages et remis aux valeurs officielles [DV.37, « l'officiel d'abord »].
    ///
    /// Chaque valeur de test reste possible en développement (pour essayer vite) et est
    /// <b>dangereuse en production</b> : un serveur de production ne démarre pas avec elle.
    /// </summary>
    internal sealed class ReglagesDuJeu : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            // ─── Combat ─────────────────────────────────────────────────────────────────────
            // Allumé par défaut, comme l'officiel (codé en D1a-26) : il change tous les combats.
            yield return Reglage.OuiNon("combat.tacle", "Combat",
                "Tacle et fuite : quitter le contact d'un ennemi coûte des PA et des PM (officiel : allumé). " +
                "Coupé, personne n'est taclé et les boss qui réagissent au tacle ne s'en servent pas.",
                true);

            // ─── Départ du personnage ───────────────────────────────────────────────────────
            yield return Reglage.Nombre("depart.kamas", "Départ",
                "Kamas d'un personnage à sa création (officiel et kit d'Altérya : 0).", 0, 0, 1_000_000_000) with
            {
                Dangereux = v => long.Parse(v) > 10_000,
                PourquoiDangereux = "plus de 10 000 kamas à la création, c'est une valeur d'essai (l'émulateur donnait 1 000 000)",
            };

            yield return Reglage.Nombre("depart.points_parchemin", "Départ",
                "Points de parchemin donnés dans chaque caractéristique à la création (officiel : 0).", 0, 0, 101) with
            {
                Dangereux = v => long.Parse(v) > 0,
                PourquoiDangereux = "les parchemins se gagnent en jeu ; l'émulateur en donnait 100 partout",
            };

            // ─── Marchands ──────────────────────────────────────────────────────────────────
            yield return Reglage.UnParmi("pnj.prix", "Marchands",
                "Prix des objets vendus par les PNJ : « officiel » (prix du jeu) ou « tournoi » (presque tout à 1 kama).",
                "officiel", "officiel", "tournoi") with
            {
                Dangereux = v => v == "tournoi",
                PourquoiDangereux = "les prix du serveur de tournoi vendent presque tout à 1 kama",
            };

            // ─── Loterie du havre-sac ───────────────────────────────────────────────────────
            yield return Reglage.OuiNon("loterie.active", "Havre-sac",
                "Machine de loterie du havre-sac. Coupée : ses lots sont inventés (+3 PA, +3 PM) en attendant les vrais.",
                false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "ses lots (+3 PA, +3 PM, 500 dans une caractéristique) n'existent pas dans le jeu",
            };

            yield return Reglage.Nombre("loterie.tirages_par_jour", "Havre-sac",
                "Tirages de la loterie par personnage et par jour (officiel : 1 ; 0 = sans limite).", 1, 0, 100) with
            {
                Dangereux = v => long.Parse(v) == 0,
                PourquoiDangereux = "sans limite, la loterie se tire à l'infini",
            };

            // ─── Caractéristiques ───────────────────────────────────────────────────────────
            yield return Reglage.Nombre("caracteristiques.remise_prix", "Caractéristiques",
                "Prix en kamas pour remettre à zéro ses caractéristiques (officiel Dofus 3 : 0, gratuit et sans limite).",
                0, 0, 1_000_000_000);

            // ─── Titres, ornements, zaaps ───────────────────────────────────────────────────
            // Coupés depuis l'étape D1b-39 (04/11/2026) : le jeu retient les zaaps découverts (en
            // entrant sur leur carte) et les titres et ornements gagnés (récompenses de succès), dans
            // CharacterDiscoveries (Astresang\Decouvertes). Allumés, ils donnent tout d'office par-dessus,
            // sans rien effacer de ce qui est retenu. Dangereux en production (DV.43).
            yield return Reglage.OuiNon("titres.tous_d_office", "Apparence",
                "Tous les titres (539) donnés d'office. Officiel : coupé, les titres se gagnent (succès).", false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "les titres se gagnent ; allumé, chacun les a tous",
            };

            yield return Reglage.OuiNon("ornements.tous_d_office", "Apparence",
                "Tous les ornements (167) donnés d'office. Officiel : coupé, les ornements se gagnent (succès).", false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "les ornements se gagnent ; allumé, chacun les a tous",
            };

            yield return Reglage.OuiNon("zaaps.tous_decouverts", "Zaaps",
                "Tous les zaaps découverts d'office. Officiel : coupé, un zaap se découvre en entrant sur sa carte.", false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "les zaaps se découvrent ; allumé, chacun peut aller partout",
            };
        }
    }
}
