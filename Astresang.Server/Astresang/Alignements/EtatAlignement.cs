using System;

namespace Astresang.Server.Ajouts.Alignements
{
    /// <summary>Affiliation persistante et progression dérivée du journal du personnage.</summary>
    public sealed record EtatAlignement(int Camp, int Honneur = 0, bool Ailes = false,
        long DernierChangement = 0, int Niveau = 0, int Rang = 0, long DernierGainHonneur = 0)
    {
        public static readonly EtatAlignement Neutre = new(0);

        public EtatAlignement ChangerDeCamp(int camp, long maintenant)
            => new(camp, DernierChangement: maintenant, DernierGainHonneur: DernierGainHonneur);

        public bool PeutQuitter(long maintenant, int jours)
            => DernierChangement == 0 || maintenant - DernierChangement >= TimeSpan.FromDays(jours).TotalSeconds;

        public EtatAlignement AvecAiles(bool ailes, int pertePourcent)
            => Camp == 0 || Ailes == ailes ? this : this with
            {
                Ailes = ailes,
                Honneur = ailes ? Honneur : Honneur - (int)((long)Honneur * pertePourcent / 100)
            };

        /// <summary>
        /// D1b-277 : l'honneur d'une agression, gagné ou perdu, borné entre 0 et le maximum ; sans délai entre deux
        /// combats (le délai des défis locaux ne vaut que pour eux). Un neutre ne bouge pas.
        /// </summary>
        public EtatAlignement ChangerHonneur(int delta, int maximum)
            => Camp == 0 || delta == 0 ? this : this with
            {
                Honneur = (int)Math.Clamp((long)Honneur + delta, 0, Math.Max(0, maximum))
            };

        public EtatAlignement GagnerHonneur(int gain, int maximum, long maintenant, int delaiMinutes)
            => Camp == 0 || !Ailes || gain <= 0 || Honneur >= maximum
                || (DernierGainHonneur != 0 && maintenant - DernierGainHonneur < TimeSpan.FromMinutes(delaiMinutes).TotalSeconds)
                ? this : this with
                {
                    Honneur = (int)Math.Min((long)Honneur + gain, maximum),
                    DernierGainHonneur = maintenant
                };
    }
}
