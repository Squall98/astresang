using System.Collections.Generic;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>
    /// Les messages des percepteurs (étape D1b-18), lus dans le client 3.6.10.11 sans capture
    /// (<c>docs/percepteurs.md</c> ; REA : <c>gjc.bkiy</c>, le menu <c>TaxCollectorMenuMaker</c>).
    ///
    /// <code>
    /// acteur (ljx)  f1 { f1: case, f2: orientation }
    ///               f2 (ljv) { f1 (lja) { f6 (liq) { f1 (lll) { f1 (len) : l'« alliance » (ici la guilde)
    ///                                                           f2 : nom (TaxCollectorNames)
    ///                                                           f3 : identifiant texte
    ///                                                           f4 : qui l'a posé
    ///                                                           f5 : prénom (TaxCollectorFirstnames)
    ///                                                           f6 : posé le (ms) }
    ///                                                f2 : état (0 = au calme) } }
    ///                          f3 (look) { f2: 3, f3: 714, f5: [110] } }
    ///               f3 : id sur la carte (négatif)
    /// len           f2 { emblème } f3 : nom   f4 : identifiant texte   f5 : sigle
    /// </code>
    /// Dans Dofus 3 le percepteur appartient à l'alliance ; l'alliance est coupée sur Astresang
    /// (IV.21) : la guilde prend sa place dans ce bloc, avec son nom, son emblème et un sigle tiré de
    /// son nom. L'acteur part seul, dans un <c>jsn</c> (ajout d'un acteur), jamais dans le <c>jss</c> de
    /// la carte : si le client le refuse, seul ce message est perdu, pas la carte.
    /// </summary>
    public static class ProtocolePercepteurs
    {
        /// <summary>L'os du percepteur et sa taille (MonsterTemplates 3859 : {714|||110}).</summary>
        public const int Os = 714;
        public const int Taille = 110;

        /// <summary>L'emplacement « oneof » du percepteur dans le genre d'acteur (lja) : 6.</summary>
        public const int ChampPercepteur = 6;

        public static Pb Acteur(Percepteur p, GuildStore.Guild? guilde)
            => Pb.New()
                .Msg(1, Pb.New().Var(1, p.Case).VarIfNotZero(2, p.Orientation))
                .Msg(2, Pb.New()
                    .Msg(1, Pb.New().Msg(ChampPercepteur, Pb.New()
                        .Msg(1, Identite(p, guilde))
                        .VarIfNotZero(2, AttaquesPercepteurs.EtatDe(p.Id))))
                    .Msg(3, Pb.New().Var(2, 3).Var(3, Os).Packed(5, new long[] { Taille })))
                .Var(3, p.IdSurCarte);

        private static Pb Identite(Percepteur p, GuildStore.Guild? guilde)
            => Pb.New()
                .Msg(1, Alliance(guilde, p.Guilde))
                .Var(2, p.Nom)
                .Str(3, $"percepteur-{p.Id}")
                .VarIfNotZero(4, p.PosePar)
                .Var(5, p.Prenom)
                .VarIfNotZero(6, p.PoseLe);

        /// <summary>La guilde à la place de l'alliance (len) : emblème, nom, identifiant, sigle.</summary>
        public static Pb Alliance(GuildStore.Guild? guilde, long idGuilde)
        {
            string nom = guilde?.Name ?? "";
            var emblem = Pb.New();
            if (guilde != null)
            {
                emblem.Var(1, guilde.EmblemSymbol).Var(2, guilde.EmblemSymbolColor)
                      .Var(3, guilde.EmblemBackground).Var(5, guilde.EmblemSymbolRgb);
            }
            return Pb.New()
                .Msg(2, emblem)
                .StrIfNotEmpty(3, nom)
                .Str(4, $"guilde-{idGuilde}")
                .StrIfNotEmpty(5, Sigle(nom));
        }

        /// <summary>Le sigle tiré du nom : ses 4 premières lettres en majuscules.</summary>
        public static string Sigle(string nom)
            => new string(nom.Where(char.IsLetterOrDigit).Take(4).ToArray()).ToUpperInvariant();

        /// <summary>jsn { f1: acteur } : il apparaît sur la carte.</summary>
        public static byte[] Apparait(Percepteur p, GuildStore.Guild? guilde)
            => ConnectionProtocol.Push(Op.Jsn, Pb.New().Msg(1, Acteur(p, guilde)).Build());

        /// <summary>jsd : il quitte la carte.</summary>
        public static byte[] Disparait(Percepteur p) => ConnectionProtocol.BuildActorLeft(p.IdSurCarte);

        /// <summary>
        /// Les objets du percepteur pour la fenêtre de récolte : un uid par modèle, dans une plage à
        /// lui, pour que le <c>kcr</c> de retrait dise lequel. Sous 2^31 : le jeu garde l'uid sur
        /// 32 bits (essai du 08/11 : 980 000 002 455 est revenu en 747 458 967).
        /// </summary>
        public const long PlageUid = 1_900_000_000L;

        public static long UidDe(int gid) => PlageUid + gid;
        public static int GidDe(long uid) => uid > PlageUid && uid < int.MaxValue ? (int)(uid - PlageUid) : 0;

        /// <summary>kci { f1: cases, f3: genre } : la fenêtre s'ouvre.</summary>
        public static byte[] FenetreOuverte(int genre)
            => ConnectionProtocol.Push(Op.Kci, Pb.New().Var(1, int.MaxValue).Var(3, genre).Build());

        /// <summary>iwb : ce que porte le percepteur (même corps que la banque : objets puis kamas).</summary>
        public static byte[] Contenu(IReadOnlyDictionary<int, int> objets, long kamas)
            => ConnectionProtocol.Push(Op.Iwb, Banque.ProtocoleBanque.Contenu(
                objets.Select(kv => new Banque.StockBanque.ObjetBanque(UidDe(kv.Key), kv.Key, kv.Value, "[]")), kamas));
    }
}
