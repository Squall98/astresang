using System;
using System.Collections.Generic;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Emballage
{
    /// <summary>
    /// Les deux usages du sac (étape D1b-306) : ouvrir un cadeau (1082, les 15 cadeaux 13006-13008 et 13141-13152) et
    /// écrire l'étiquette vierge (1087, 13013 → 13014 « Pour : nom »).
    /// </summary>
    internal sealed class EffetsEmballage : IDeclareEffetsUsage
    {
        /// <summary>Pour les tests : qui est à côté (null : personne).</summary>
        internal static Func<string?>? VoisinPourTests { get; set; }

        private static string? Voisin() => VoisinPourTests != null ? VoisinPourTests() : ServiceEmballage.Voisin();

        public IEnumerable<EffetUsage> Effets()
        {
            // Le cadeau s'ouvre et part ; son contenu est lu sur l'objet même (DiceNum de 1084), pas sur le modèle.
            yield return new EffetUsage(Emballage.EffetOuvrir, "ouvre un cadeau emballé",
                (e, etat, t) => new Prevision(1),
                (c, e, n) => ServiceEmballage.OuvrirAsync(c));

            // L'étiquette vierge : il faut un joueur à côté (texte 308672) ; sinon elle reste au sac.
            yield return new EffetUsage(Emballage.EffetEtiquetteVierge, "écrit l'étiquette d'un cadeau",
                (e, etat, t) => new Prevision(e.Value > 0 ? e.Value : Emballage.EtiquetteEcrite),
                async (c, e, n) =>
                {
                    string? pour = Voisin();
                    if (pour != null) await ServiceEmballage.EcrireEtiquetteAsync(c, (int)n, pour);
                })
            {
                Preparer = (c, effets) =>
                {
                    if (Voisin() != null) return null;
                    string texte = TextesObjets.Get(c.Session?.State.Language, TextesObjets.EtiquettePersonne);
                    try
                    {
                        var trame = ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte));
                        _ = c.Stream != null ? Astresang.Protocol.NetworkMessage.WriteFrameAsync(c.Stream, trame) : c.Session?.SendAsync(trame);
                    }
                    catch { }
                    Console.WriteLine($"[Emballage] Étiquette {c.Objet.Template} : personne à côté, elle reste au sac.");
                    return MessageJeu.PasLesConditions;
                },
            };
        }
    }
}
