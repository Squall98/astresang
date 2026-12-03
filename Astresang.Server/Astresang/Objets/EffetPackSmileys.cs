using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// « Débloque le pack de smileys » (effet 2797, étape D1b-304) : Émoticônes Chacha 17216, Chienchien 17217, Bilby
    /// 17218, Halouine 17219, Joris 17532, Mercenaire 27502, Trappeur 27503. Value = le pack (1 à 7), critère « Os!pack »
    /// (le personnage n'a pas encore ce pack). À l'officiel le parchemin ouvre le pack au personnage qui l'utilise et
    /// part (supposée (web) : déblocage par personnage, consommation non écrite mais usage unique).
    /// </summary>
    /// <remarks>
    /// Le client 3.6 montre déjà toutes les émoticônes (rien n'est fermé ici, comme les thèmes et visages de D1b-177) :
    /// le pack est noté dans <c>DeblocagesPersonnage</c> (genre « smileys ») dans la transaction qui retire l'objet,
    /// pour que le critère Os! se lise (un second parchemin du même pack reste au sac) et pour le jour où les packs
    /// seraient fermés. Aucun pack n'est retiré à personne.
    /// </remarks>
    internal sealed class EffetPackSmileys : IDeclareEffetsUsage
    {
        public const int DebloquePack = 2797;
        public const string Genre = "smileys";

        /// <summary>Les packs du jeu (Value de l'effet sur les 7 parchemins de world.db).</summary>
        public const int PremierPack = 1, DernierPack = 7;

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(DebloquePack, "débloque un pack de smileys",
                (e, etat, t) => Prevoir((int)e.Value, EffetsDeblocages.DejaDebloque),
                AppliquerAsync,
                (cx, tx, perso, modele, n) => MagasinDeblocages.Ecrire(cx, tx, perso, Genre, (int)n, modele));
        }

        /// <summary>Un pack connu et pas encore ouvert : à ouvrir ; sinon rien (l'objet reste, « pas les conditions »).</summary>
        internal static Prevision Prevoir(int pack, Func<string, int, bool> deja)
            => pack is >= PremierPack and <= DernierPack && !deja(Genre, pack)
                ? new Prevision(pack) : Prevision.Rien(MessageJeu.PasLesConditions);

        private static Task AppliquerAsync(ContexteUsage c, Equipment.ItemEffect e, long pack)
        {
            long perso = SessionContext.State.CharacterId;
            Console.WriteLine($"[Objets] Pack de smileys {pack} débloqué pour le personnage {perso} (objet {c.Objet.Template}).");
            string? langue = c.Session?.State.Language;
            c.Avis.Add(new AvisUsage($"smileys:{pack}", 1, pack, pack,
                                     (n, debut, fin) => TextesObjets.Get(langue, TextesObjets.PackSmileys, debut)));
            return Task.CompletedTask;
        }
    }
}
