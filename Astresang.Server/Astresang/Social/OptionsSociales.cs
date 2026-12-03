using System.Collections.Generic;

namespace Astresang.Server.Ajouts.Social
{
    /// <summary>
    /// Les quatre options de compte « me prévenir » du jeu (étape D1b-133), nommées dans le client 3.6.10.11
    /// (dossier de l'étape, <c>essais\client-social.txt</c> et <c>client-fhk.txt</c>) : chaque rappel de
    /// <c>fhl</c> lit un champ de <c>DofusOptionsContainer</c> et lance l'événement que <c>fhf</c> envoie ; la
    /// réponse du serveur est rangée par <c>fhk</c> dans le même champ.
    ///
    ///   koe { f1 }  → knl { f1 }   warnOnFriendConnect                  (+0x600, dcc)
    ///   knc { f1 }  → kod { f1 }   warnWhenFriendOrGuildMemberLvlUp     (+0x608, dcd)
    ///   kpb { f1 }  → kof { f1 }   warnWhenFriendOrGuildMemberAchieves  (+0x610, dcb)
    ///   koc { f2 }  → kpe { f1 }   warnOnHardcoreDeath                  (+0x618, dce)
    ///
    /// Comme le statut (D1b-100), le jeu renvoie les quatre à chaque connexion depuis des options fausses
    /// d'origine : cet envoi ne change rien, le serveur répond l'état qu'il garde et le jeu le range.
    /// </summary>
    internal static class OptionsSociales
    {
        /// <param name="Demande">Le message du jeu.</param>
        /// <param name="Champ">Le champ de son booléen.</param>
        /// <param name="Etat">La réponse qui range l'option dans le jeu ({ f1 }).</param>
        /// <param name="Genre">La ligne gardée en base quand le choix s'écarte du départ.</param>
        /// <param name="Depart">L'option d'un compte qui n'a rien choisi.</param>
        internal sealed record Option(string Demande, int Champ, string Etat, GenreLien Genre, bool Depart);

        /// <summary>
        /// Départ : l'avis de connexion d'un ami reste allumé (il l'a toujours été ici, l'éteindre le retirerait à
        /// tous) ; les trois autres éteints, comme le jeu.
        /// </summary>
        internal static readonly Option Connexion = new("koe", 1, "knl", GenreLien.SansAvisDeConnexion, true);

        internal static readonly IReadOnlyList<Option> Toutes = new[]
        {
            Connexion,
            new Option("knc", 1, "kod", GenreLien.AvisDeNiveau, false),
            new Option("kpb", 1, "kof", GenreLien.AvisDeSucces, false),
            new Option("koc", 2, "kpe", GenreLien.AvisDeMort, false),
        };
    }
}
