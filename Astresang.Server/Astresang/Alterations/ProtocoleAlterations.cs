using System.Collections.Generic;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Alterations
{
    /// <summary>
    /// Les messages des altérations (étape D1b-286), d'après <c>datos\protocolo_3.6.10.10.proto</c> et la lecture
    /// du client par REA (DL-21) :
    /// <list type="bullet">
    /// <item><c>lzv</c> une altération : f1 début (ms), f2 l'altération, f3 ses effets (<c>lng</c>, comme ceux d'un
    /// objet), f4 la sorte de durée (<see cref="SorteDuree"/>), f5 l'heure de fin (ms) ou ce qui reste ;</item>
    /// <item><c>lzp</c> la liste entière (f1 répété), envoyée à l'entrée dans le monde ;</item>
    /// <item><c>lzs</c> une pose ou une mise à jour (f1) ; <c>lzo</c> un retrait (f1).</item>
    /// </list>
    /// Le client montre les effets reçus en f3 (une liste vide = aucun effet affiché), pas ceux de sa table :
    /// on lui envoie donc ceux du catalogue, sans les effets de durée (il la tire de f4 et f5).
    /// </summary>
    internal static class ProtocoleAlterations
    {
        internal const string Liste = "lzp", Pose = "lzs", Retrait = "lzo";

        internal static Pb Lzv(AlterationPosee a)
        {
            var lzv = Pb.New().Var(1, a.Debut).Var(2, a.Alteration);
            var fiche = CatalogueAlterations.De(a.Alteration);
            if (fiche != null)
            {
                foreach (var e in fiche.Effets)
                {
                    if (CatalogueAlterations.EstUneDuree(e.Effet)) continue;
                    var lng = Effet(e);
                    if (lng != null) lzv.Msg(3, lng);
                }
            }
            return lzv.VarIfNotZero(4, (int)a.Sorte).VarIfNotZero(5, a.Valeur);
        }

        /// <summary>Un effet du catalogue en <c>lng</c> : la même forme que les effets d'un objet (<c>EffectFields</c>).</summary>
        internal static Pb? Effet(EffetAlteration e)
        {
            var (champ, v1, v2, v3) = Managers.EffectFields.Shape(e.Effet, e.Valeur, e.Des, e.Faces);
            var lng = Pb.New();
            switch (champ)
            {
                case Managers.EffectFields.Skip: return null;
                case Managers.EffectFields.AsNumber: lng.Var(4, v1); break;
                case Managers.EffectFields.AsRange: lng.Msg(5, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2)); break;
                case Managers.EffectFields.AsDice: lng.Msg(6, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2).VarIfNotZero(3, v3)); break;
            }
            return lng.Var(11, e.Effet);
        }

        internal static byte[] CorpsListe(IEnumerable<AlterationPosee> toutes)
        {
            var lzp = Pb.New();
            foreach (var a in toutes) lzp.Msg(1, Lzv(a));
            return lzp.Build();
        }

        internal static byte[] CorpsPose(AlterationPosee a) => Pb.New().Msg(1, Lzv(a)).Build();

        internal static byte[] CorpsRetrait(AlterationPosee a) => Pb.New().Msg(1, Lzv(a)).Build();
    }
}
