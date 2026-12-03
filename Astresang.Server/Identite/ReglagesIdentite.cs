using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Identite
{
    /// <summary>
    /// Astresang (étape D1a-21) : ce que le jeu montre de l'identité du serveur, réglable sans
    /// recompiler (panel, ou <c>.reglage</c> en jeu) [S3.8, S6.6, VJ.8].
    /// </summary>
    /// <remarks>
    /// Le serveur est la seule source : il sert tout cela au mod par HAAPI
    /// (<see cref="IdentiteServie"/>, <c>/astresang/identite.json</c>), le mod n'a plus rien en dur.
    /// Les longs textes (descriptions, astuces, infobulles) sont dans <c>datos/identite/textes.json</c>,
    /// validés en D1a-09 ; les noms qu'on voudra changer vite sont ici.
    /// Tout prend effet au prochain lancement du jeu (le mod lit l'identité à son démarrage).
    /// </remarks>
    internal sealed class ReglagesIdentite : IDeclareReglages
    {
        internal const string Module = "Identité";

        internal const string IconeMalusActive = "identite.icone_malus.active";

        /// <summary>Les 14 illustrations de serveur que le client connaît (<c>illus/servers/…</c>).</summary>
        internal static readonly string[] Illustrations =
        {
            "talkasha", "imagiro", "orukam", "tylezia", "hellmina", "draconiros", "rafal",
            "brial", "salar", "dakal", "mikhal", "kourial", "ombre", "default",
        };

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte("identite.fenetre.titre", Module,
                "Titre de la fenêtre du jeu.", "Astresang");

            yield return Reglage.Nombre("identite.officiel.id", Module,
                "Numéro du serveur officiel dans la liste des serveurs (un des serveurs connus du client ; 290 = l'ancien Tal Kasha).",
                290, 1, 32767);
            yield return Reglage.Texte("identite.officiel.nom", Module,
                "Nom du serveur officiel dans la liste des serveurs.", "Astropia");
            yield return Reglage.UnParmi("identite.officiel.illustration", Module,
                "Illustration du serveur officiel (une des 14 du client).", "talkasha", Illustrations);

            // 291 (Imagiro) : un id qui a déjà ses données dans le client (nom, image), comme 290
            // [S8.6 : un des 27 serveurs connus du client est renommé « bêta test »].
            yield return Reglage.Nombre("identite.beta.id", Module,
                "Numéro du serveur de test dans la liste des serveurs (291 = l'ancien Imagiro).",
                291, 1, 32767);
            yield return Reglage.Texte("identite.beta.nom", Module,
                "Nom du serveur de test dans la liste des serveurs.", "Astropia · Bêta");
            yield return Reglage.UnParmi("identite.beta.illustration", Module,
                "Illustration du serveur de test (une des 14 du client).", "imagiro", Illustrations);

            yield return Reglage.Texte("identite.monnaie.nom", Module,
                "Nom de la monnaie de boutique, au singulier (nom d'objet). « Ogrine » pour l'instant, à changer avant toute diffusion publique (réserve : Couronne, Éclat d'Astre, Halo).",
                "Ogrine");

            // MA.13 : la monnaie de l'ancien serveur et ses boutiques restent coupées jusqu'à la
            // séance boutique ; leur code reste en place, derrière cet interrupteur.
            yield return Reglage.OuiNon("identite.monnaie_maison.active", Module,
                "Monnaie maison (objet 20440) et ses 5 boutiques. Coupé jusqu'à la séance boutique. Les marchands ne suivent qu'au redémarrage du serveur.",
                false) with { PriseEffet = PriseEffet.AuRedemarrage }; // D1b-41 : les marchands se posent au démarrage

            yield return Reglage.OuiNon(IconeMalusActive, Module,
                "Montrer au joueur son malus de gains par une icône, avec les combats qu'il lui reste à gagner (comme un bonbon).", true);

            yield return Reglage.Texte("identite.astuces.moments", Module,
                "Astuces de chargement montrées : celles dont le moment (« des ») est dans cette liste, séparés par des virgules.",
                "ouverture");
        }
    }
}
