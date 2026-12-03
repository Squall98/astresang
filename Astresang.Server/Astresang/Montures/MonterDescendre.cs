using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// « Monter / descendre de la monture » (effet 949, étape D1b-291) : à 0 (Sifflet 7799, Corne de brume 7651),
    /// l'objet fait monter ou descendre de la monture portée et reste dans le sac. À 1 (potions de transformation,
    /// plats), rien ici : l'objet ne s'utilise pas pour ça, et la descente revient au lot des transformations
    /// (<see cref="ServiceMontures.BasculerAsync"/> avec « descendre »).
    /// </summary>
    internal sealed class MonterDescendre : IDeclareEffetsUsage
    {
        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(ReglesMontures.EffetMonter, "monte ou descend de la monture portée",
                (e, etat, tirage) => Prevoir(e, ReglagesMontures.Actuelles(),
                                             () => Equipment.All.Any(o => o.Position == Mounts.Slot && Mounts.Of(o.Template) != null)),
                AppliquerAsync);
        }

        /// <summary>949 à 0, réglage ouvert et une monture portée : on bascule, l'objet reste ; sinon rien.</summary>
        internal static Prevision Prevoir(Equipment.ItemEffect e, ReglesMontures regles, Func<bool> montureportee)
        {
            if (!ReglesMontures.BasculeParObjet(e) || !regles.Monter949) return Prevision.Rien();
            return montureportee() ? new Prevision(1, Garde: true) : Prevision.Rien(MessageJeu.PasLesConditions);
        }

        private static async Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            if (c.Session == null) return;
            string texte = await ServiceMontures.BasculerAsync(c.Session);
            Console.WriteLine($"[Montures] Objet {c.Objet.Template} (949) : {texte}");
            await c.Session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }
    }
}
