using System.Collections.Generic;
using System.Linq;
using System.Text;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Maisons
{
    /// <summary>
    /// Les messages des maisons (étape D1b-37), lus dans le client 3.6.10.11 avec la carte du client et
    /// REA (gestionnaires <c>eqx</c> pour ce qui arrive, <c>equ</c> pour ce qui part, fenêtre
    /// <c>HouseUI</c>, cadre <c>frx</c> ; pseudo-code dans le dossier de l'étape, <c>essais\rea\</c>).
    /// Détail et numéros de champs : <c>docs/maisons.md</c>.
    ///
    ///   S khr { f1: d'occasion, f2: n° de maison, f3: instance, f4: 0 acheter / 1 vendre, f5: prix }   ouvre l'achat ou la vente
    ///         (le client cherche ce n° de maison dans les maisons de la carte, jss f9 : sans elles, NullReference)
    ///   C izv { f1: instance, f2: modèle }                                                         le client demande la plaque
    ///   S izr { f1: lnx (plaque) }                                                                  la fenêtre s'ouvre
    ///   C jal { f1: prix }                                                                          « Acheter »
    ///   C jan { f1: prix, f2: instance, f3: en vente, f4: depuis l'intérieur }                      « Vendre » / annuler la vente
    ///   S khx { f1: d'occasion, f2: n° de maison, f3: achetée, f4: prix, f5: en vente, f6: instance }   après achat ou vente
    ///         (cherché dans les maisons du compte, jaa : sans jaa, NullReference)
    ///   S jaa { f1 (répété): lpx }                                                                  les maisons du compte
    ///   jss f9 (répété) : lpx                                                                       les maisons de la carte
    ///   lpx { f2: n° de maison, f4: modèle (HousesDataRoot), f6: lps (compte) | f7: lpt (carte) }
    ///   lps { f1: lgl { f1: carte, f2: x, f4: sous-zone, f5: y }, f2: lnx }      lpt { f1 (répété): éléments des portes, f2 (répété): lnx }
    /// Correctif du 21/11 (reprise D1b-37), lu avec REA : eqx.bbob / eqx.bbny / frx.bicn (khr), eqx.bbog /
    /// eqx.bbnz (khx), eqx.bboa (jaa), mz..ctor (lpx), my..ctor (lnx : f8 propriétaire obligatoire).
    /// Ici une porte = une maison = une instance : le n° de maison et l'instance sont le même nombre.
    ///   S kia { f1: 0 changer / 1 entrer, f3: longueur du code }                                    la fenêtre du code
    ///   C izq { f1: code }   (changer le code ; vide = l'enlever)        C khw (vu en jeu) ou khv { f1: code }   (entrer avec le code)
    ///   S khu { f2: 0 bon / 1 faux }                                                                réponse au code
    ///   C jao { f1: partager, f2: modèle, f3: instance, f4: droits }                                droits de guilde
    /// </summary>
    public static class ProtocoleMaisons
    {
        public const string Dialogue = "khr";
        public const string DemandePlaque = "izv";
        public const string Plaque = "izr";
        public const string Acheter = "jal";
        public const string Vendre = "jan";
        public const string ResultatVente = "khx";
        public const string FenetreCode = "kia";
        public const string ChangerCode = "izq";
        public const string UtiliserCode = "khv";

        /// <summary>
        /// Le code tapé dans la fenêtre « Saisie du code » (kia f1 = 1 : entrer) : le jeu envoie <c>khw { f1: code }</c>,
        /// vu dans le trafic de l'essai en jeu du 21/11 (code PIN puis porte), pas <c>khv</c>. Les deux sont écoutés.
        /// </summary>
        public const string CodeSaisi = "khw";
        public const string ResultatCode = "khu";
        public const string DroitsGuilde = "jao";
        public const string ListeDuCompte = "jaa";

        /// <summary>Le champ du jss qui porte les maisons de la carte.</summary>
        public const int ChampMaisonsDeLaCarte = 9;

        /// <summary>Le type de stockage d'un coffre de maison dans kci (mesuré : 4, avec 100 en f1).</summary>
        public const int GenreCoffre = 4;

        /// <summary>khs : réponse au code.</summary>
        public const int CodeBon = 0, CodeFaux = 1;

        /// <summary>khy : la fenêtre du code sert à changer le code (0) ou à entrer (1).</summary>
        public const int CodeChanger = 0, CodeEntrer = 1;

        public static byte[] Ouvrir(bool occasion, int maison, int instance, bool vendre, long prix)
            => Pb.New().VarIfNotZero(1, occasion ? 1 : 0).Var(2, maison).Var(3, instance)
                       .VarIfNotZero(4, vendre ? 1 : 0).VarIfNotZero(5, prix).Build();

        /// <summary>
        /// La plaque <c>lnx</c> (numéros relus dans son écriture, <c>lnx.cuje</c>) : f4 fermée par un code,
        /// f7 le prix (présent = en vente), f8 le propriétaire { f1: nom du personnage, f2: pseudo du compte }
        /// — toujours présent, vide pour une maison libre (le client le lit sans vérifier) —, f12 l'instance.
        /// </summary>
        public static byte[] PlaqueDe(int instance, long prix, string nom, string pseudo, bool avecCode)
            => Pb.New().Msg(1, Lnx(instance, prix, nom, pseudo, avecCode)).Build();

        /// <summary>La plaque <c>lnx</c> seule (dans izr, dans les maisons de la carte et dans jaa).</summary>
        public static Pb Lnx(int instance, long prix, string nom, string pseudo, bool avecCode)
        {
            var proprio = Pb.New().Str(1, nom ?? "").Str(2, pseudo ?? "");
            var lnx = Pb.New().VarIfNotZero(4, avecCode ? 1 : 0);
            if (prix > 0) lnx.Var(7, prix);
            return lnx.Msg(8, proprio).Var(12, instance);
        }

        /// <summary>
        /// Une maison de la carte, pour le champ 9 du jss : <c>lpx { f2: n° de maison, f4: modèle,
        /// f7: lpt { f1: élément de la porte, f2: plaque } }</c> (cas 7 de <c>mz..ctor</c>).
        /// </summary>
        public static Pb MaisonDeLaCarte(int maison, int modele, int element, Pb plaque)
            => Pb.New().Var(2, maison).Var(4, modele)
                       .Msg(7, Pb.New().Var(1, element).Msg(2, plaque));

        /// <summary>
        /// Une maison du compte, pour jaa : <c>lpx { f2: n° de maison, f4: modèle,
        /// f6: lps { f1: lgl { f1: carte, f2: x, f4: sous-zone, f5: y }, f2: plaque } }</c> (cas 6 de <c>mz..ctor</c>).
        /// Correctif du 21/11 (essai en jeu) : le cas 1 (<c>lpu</c>, x et y seuls) laisse la sous-zone de la maison
        /// à 0 ; la carte du monde du client (<c>etw.bcin</c> → <c>eui.bcqu</c>) cherche alors la sous-zone 0
        /// (<c>SubAreasDataRoot.GetSubAreaById</c>) et lève une NullReference à chaque jaa et khx.
        /// Le cas 6 porte la sous-zone (lue en short à <c>lgl+0x30</c>, champ 4) et le client en tire le nom du lieu.
        /// </summary>
        public static Pb MaisonDuCompte(int maison, int modele, long carte, int x, int y, int sousZone, Pb plaque)
            => Pb.New().Var(2, maison).Var(4, modele)
                       .Msg(6, Pb.New().Msg(1, Lgl(carte, x, y, sousZone)).Msg(2, plaque));

        /// <summary><c>lgl { f1: carte, f2: x, f4: sous-zone, f5: y }</c> (champs relus dans <c>mz..ctor</c>, cas 6).</summary>
        public static Pb Lgl(long carte, int x, int y, int sousZone)
            => Pb.New().VarIfNotZero(1, carte).VarIfNotZero(2, x).VarIfNotZero(4, sousZone).VarIfNotZero(5, y);

        /// <summary>
        /// Une maison partagée avec la guilde, pour <c>jjs</c> (onglet Maisons de la fenêtre de guilde, D1b-221) :
        /// <c>lpx { f2: n° de maison, f4: modèle, f5: lpv { f2: plaque, f3: droits, f5: lgl { f1: carte, f2: x,
        /// f4: sous-zone, f5: y } } }</c>. Lu dans le client 3.6.10.11 (<c>fft.gxj</c> remplit la liste des maisons
        /// de guilde, <c>iw.Update</c> ne lit que le cas 5 de <c>lpx</c>, <c>lpx.cuzx</c>). Pseudo-code : atelier de
        /// l'étape, dossier essais/rea.
        /// </summary>
        public static Pb MaisonDeLaGuilde(int maison, int modele, long carte, int x, int y, int sousZone, int droits, Pb plaque)
            => Pb.New().Var(2, maison).Var(4, modele)
                       .Msg(5, Pb.New().Msg(2, plaque).VarIfNotZero(3, droits).Msg(5, Lgl(carte, x, y, sousZone)));

        /// <summary>jjs { f2 (répété): lpx } : les maisons de la guilde (la liste entière à chaque fois).</summary>
        public static byte[] ListeDeLaGuildeDe(IEnumerable<Pb> maisons)
        {
            var jjs = Pb.New();
            foreach (var m in maisons) jjs.Msg(2, m);
            return jjs.Build();
        }

        /// <summary>Le message des maisons de la guilde.</summary>
        public const string ListeDeLaGuilde = "jjs";

        /// <summary>jaa : la liste des maisons du compte (vide : le client a quand même sa liste).</summary>
        public static byte[] ListeDuCompteDe(IEnumerable<Pb> maisons)
        {
            var jaa = Pb.New();
            foreach (var m in maisons) jaa.Msg(1, m);
            return jaa.Build();
        }

        public static byte[] Resultat(bool occasion, int maison, bool achetee, long prix, bool enVente, int instance)
            => Pb.New().VarIfNotZero(1, occasion ? 1 : 0).Var(2, maison).VarIfNotZero(3, achetee ? 1 : 0)
                       .VarIfNotZero(4, prix).VarIfNotZero(5, enVente ? 1 : 0).Var(6, instance).Build();

        public static byte[] Code(int mode, int taille) => Pb.New().VarIfNotZero(1, mode).Var(3, taille).Build();

        public static byte[] ReponseCode(int resultat) => Pb.New().VarIfNotZero(2, resultat).Build();

        /// <summary>kci { f1: 100, f3: 4 } : le coffre de maison (mesuré, <c>docs/world.md</c> § 3.4).</summary>
        public static byte[] CoffreOuvert(int cases) => Pb.New().Var(1, cases).Var(3, GenreCoffre).Build();

        /// <summary>Le premier champ texte <paramref name="champ"/> d'un message (null s'il manque).</summary>
        public static string? Texte(byte[]? corps, int champ)
        {
            if (corps == null) return null;
            var f = ProtoMessage.Parse(corps).Fields.FirstOrDefault(x => x.FieldNumber == champ && x.WireType == 2);
            return f == null ? null : Encoding.UTF8.GetString(f.BytesValue);
        }
    }
}
