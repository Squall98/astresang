using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Potions de foyer (étape D1b-257) : effet 830, la valeur dit où. 5 = « Potion de foyer » 2542 : dans la maison du compte ;
    /// 1 = « Potion de foyer de guilde » 8883 : dans une maison partagée avec la guilde. Comme l'officiel, on arrive à l'intérieur,
    /// à côté de la porte de sortie ; la potion part. Sans maison, la potion reste (« Vous ne remplissez pas les conditions ») :
    /// voie sûre (l'officiel, d'après sa description, la boit sans rien faire). Les autres valeurs (3, le Mimobionte) ne sont
    /// pas une téléportation : rien n'est fait, l'objet reste.
    /// </summary>
    internal sealed class EffetFoyer : IDeclareEffetsUsage
    {
        public const int Foyer = 830;
        public const int MaisonDuCompte = 5, MaisonDeGuilde = 1;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(Foyer, "potion de foyer : téléporte dans sa maison",
                (e, etat, t) => e.Value is MaisonDuCompte or MaisonDeGuilde ? new Prevision(1) : Prevision.Rien(MessageJeu.PasLesConditions),
                (c, e, n) => Task.CompletedTask)
            { Preparer = Preparer };
        }

        /// <summary>La maison visée (la première), ou null.</summary>
        internal static StockMaisons.Maison? MaisonVisee(int valeur, long compte, long guilde)
        {
            if (!ReglagesMaisons.EstActif()) return null;
            return valeur switch
            {
                MaisonDuCompte => StockMaisons.Actuel.DuCompte(compte).OrderBy(m => m.Instance).FirstOrDefault(),
                MaisonDeGuilde when guilde > 0 => StockMaisons.Actuel.DeLaGuilde(guilde)
                    .Where(m => Maisons.Maisons.EntreSansCode(m, compte, guilde)).OrderBy(m => m.Instance).FirstOrDefault(),
                _ => null,
            };
        }

        private static MessageJeu? Preparer(ContexteUsage c, IReadOnlyList<Equipment.ItemEffect> effets)
        {
            var e = effets.FirstOrDefault(x => x.Effect == Foyer);
            if (c.Session == null || c.Stream == null) return MessageJeu.PasLesConditions;
            var s = c.Session;
            var m = MaisonVisee((int)e.Value, s.AccountId, Maisons.Maisons.GuildeDe(s.CharacterId));
            if (m == null || !Houses.TryGetDoor(m.Carte, m.Element, out var porte) || porte.InteriorMapId == 0)
            {
                Console.WriteLine($"[Objets] Potion de foyer : aucune maison ({(e.Value == MaisonDeGuilde ? "de guilde" : "du compte")}) pour {s.State.CharacterName}.");
                return MessageJeu.PasLesConditions;
            }
            int sortie = Houses.TryGetExit(porte.InteriorMapId, out var exit) ? exit.Cell : 0;
            c.Teleportation = (porte.InteriorMapId, MapManager.GetNearestWalkableCell(porte.InteriorMapId, sortie));
            Maisons.Maisons.NoterEntree(s, porte);
            s.State.HouseEntryMapId = porte.MapId;
            s.State.HouseEntryCell = porte.Cell;
            Console.WriteLine($"[Objets] Potion de foyer : maison {m.Instance}, intérieur {porte.InteriorMapId}.");
            return null;
        }
    }
}
