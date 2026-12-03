using System.Collections.Generic;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Les messages du coffre de guilde (étape D1b-17), lus dans le client 3.6.10.11 avec la carte du
    /// client et REA (<c>developpement/D1b-17-coffre-de-guilde/essais/rea/</c>) :
    ///
    ///   ouvrir    S kbk { f1: type 22, f2, f3 }      gestionnaire emr.ztc → bjo(type, f3, f2) ; le type
    ///                                                réseau 22 devient le type 28 du client (gjp.bkme),
    ///                                                le seul que fwy.bivr ouvre en fenêtre GuildChestUi,
    ///                                                avec OpenNewChestTab(maxSlots = f3, tabNumber = f2)
    ///   onglets   S ivl { f1 (rep) ito }             eqq.mxf → StorageTabInformationWrapper.Create :
    ///             ito { f1 (rep) types ACCEPTÉS (dropTypeLimitation ; D1b-73 : le client grise le
    ///                   transfert vers un onglet dont la liste n'a pas le type de l'objet, donc liste
    ///                   vide = tout grisé ; sans limite on envoie tous les types), f2 numéro, f3 droit
    ///                   retirer, f4 droit déposer,
    ///                   f5 icône, f6 droit consulter, f7 nom }
    ///   contenu   S iwb { f1 (rep) objets }          comme la banque, sans kamas
    ///   objet     C kcr { f1: combien (-1 : la pile), f2: uid }   le sens se lit à l'endroit où est l'objet
    ///             déposer : S itd (ce qui arrive ou grossit dans le coffre) + ium / iua (le sac)
    ///             retirer : S iua (ce qui arrive dans le sac) + itc / itd (le coffre)
    ///   fermer    C kla   S khd { f3: 11 }
    ///   déplacer  C kgy { f1: uid, f2: onglet d'arrivée, f3: quantité }   (D1b-73, REA : menu
    ///             « Déplacer l'objet vers › Coffre : … » → action cyc → emq.zsz → kgy)
    ///   modifier  C jlp { f1: nom, f2: onglet, f3 (rep): types acceptés, f4: icône }   (D1b-73, REA :
    ///             UpdateStorageTabUI.Save → action dci(nom, b, c, types) → eql → jlp { f1 nom, f2 b,
    ///             f3 types, f4 c } ; b/c pris dans l'ordre de StorageTabInformationWrapper
    ///             (onglet puis icône), avec repli si f2 n'est pas un onglet)
    /// </summary>
    public static class ProtocoleCoffreGuilde
    {
        /// <summary>Le message qui ouvre un stockage à onglets.</summary>
        public const string Ouvrir = "kbk";

        /// <summary>La liste des onglets d'un stockage à onglets.</summary>
        public const string Onglets = "ivl";

        /// <summary>Le joueur clique un onglet : jll { f2: numéro } (mesuré en jeu le 08/11/2026).</summary>
        public const string ChoisirOnglet = "jll";

        /// <summary>Déplacer un objet d'un onglet à un autre : kgy { f1 uid, f2 onglet, f3 quantité } (REA, D1b-73).</summary>
        public const string DeplacerEntreOnglets = "kgy";

        /// <summary>Modifier un onglet (nom, icône, types acceptés) : jlp (REA, D1b-73).</summary>
        public const string ModifierOnglet = "jlp";

        /// <summary>Ce que porte un jlp.</summary>
        public sealed record Modification(int Onglet, string Nom, int Picto, List<int> Types);

        /// <summary>Lit un jlp : f1 nom, f2 et f4 onglet et icône (f2 = onglet si c'est un onglet), f3 types.</summary>
        public static Modification? LireModification(byte[]? jlp)
        {
            if (jlp == null) return null;
            string nom = "";
            long b = 0, c = 0;
            var types = Banque.Champs.Liste(jlp, 3).Where(v => v > 0 && v <= int.MaxValue).Select(v => (int)v).ToList();
            foreach (var f in ProtoMessage.Parse(jlp).Fields)
            {
                switch (f.FieldNumber)
                {
                    case 1 when f.WireType == 2: nom = System.Text.Encoding.UTF8.GetString(f.BytesValue); break;
                    case 2 when f.WireType == 0: b = (long)f.VarIntValue; break;
                    case 4 when f.WireType == 0: c = (long)f.VarIntValue; break;
                }
            }
            bool bOnglet = b >= 1 && b <= DroitsCoffre.NombreOnglets;
            bool cOnglet = c >= 1 && c <= DroitsCoffre.NombreOnglets;
            int onglet = bOnglet ? (int)b : cOnglet ? (int)c : 0;
            long picto = bOnglet ? c : cOnglet ? b : 0;
            if (onglet == 0) return null;
            return new Modification(onglet, nom, picto is > 0 and <= int.MaxValue ? (int)picto : 0,
                types.Where(t => t > 0).Distinct().OrderBy(t => t).ToList());
        }

        /// <summary>Le nom d'un onglet que la guilde n'a pas renommé (le jeu affiche « Coffre : {nom} » et ne le remplit pas seul).</summary>
        public static string NomParDefaut(int onglet, string? langue) => TextesCoffreGuilde.Get(langue, "nom_onglet", onglet);

        /// <summary>Le type réseau du coffre de guilde (devient le type 28 dans le client).</summary>
        public const int TypeCoffreGuilde = 22;

        /// <summary>L'icône des onglets du jeu (GuildChestTabs : gfxId 76).</summary>
        public const int PictoParDefaut = 76;

        /// <summary>kbk { f1: 22, f2: onglet, f3: cases }.</summary>
        public static byte[] Ouverture(int onglet, int cases)
            => Pb.New().Var(1, TypeCoffreGuilde).Var(2, onglet).Var(3, cases).Build();

        /// <summary>Un onglet envoyé au client ; <paramref name="Types"/> vide : il accepte tout.</summary>
        public sealed record InfoOnglet(int Numero, string Nom, int Picto, IReadOnlyList<int>? Types = null);

        /// <summary>ivl : les onglets ouverts, avec les droits que le client vérifie pour chacun.</summary>
        public static byte[] ListeOnglets(IEnumerable<InfoOnglet> onglets)
        {
            var ivl = Pb.New();
            foreach (var o in onglets)
            {
                var d = DroitsCoffre.De(o.Numero);
                var permis = o.Types is { Count: > 0 } t ? t : TypesObjets.Tous();
                var ito = Pb.New();
                if (permis.Count > 0) ito.Packed(1, permis.Select(x => (long)x));
                ito
                    .Var(2, o.Numero)
                    .Var(3, d.Retirer)
                    .Var(4, d.Deposer)
                    .Var(5, o.Picto <= 0 ? PictoParDefaut : o.Picto)
                    .Var(6, d.Consulter);
                if (!string.IsNullOrEmpty(o.Nom)) ito.Str(7, o.Nom);
                ivl.Msg(1, ito);
            }
            return ivl.Build();
        }

        public static HavenBagStore.StoredItem Stocke(StockCoffreGuilde.ObjetCoffre o)
            => new() { Uid = o.Uid, Gid = o.Gid, Quantity = o.Quantite, Effects = o.Effets };

        /// <summary>iwb : le contenu d'un onglet.</summary>
        public static byte[] Contenu(IEnumerable<StockCoffreGuilde.ObjetCoffre> objets)
            => ConnectionProtocol.BuildStorageContent(objets.Select(Stocke));

        /// <summary>itd : un objet arrive dans le coffre, ou sa pile change.</summary>
        public static byte[] ArriveDansLeCoffre(StockCoffreGuilde.ObjetCoffre o)
            => ConnectionProtocol.Push(Op.Itd, ConnectionProtocol.BuildItemArrived(1, Stocke(o)));

        /// <summary>itc : un objet quitte le coffre.</summary>
        public static byte[] QuitteLeCoffre(long uid)
            => ConnectionProtocol.Push(Op.Itc, ConnectionProtocol.BuildItemGone(uid));
    }
}
