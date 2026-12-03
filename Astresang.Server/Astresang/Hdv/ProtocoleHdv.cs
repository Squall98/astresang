using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// Les messages de l'HDV (étape D1b-12), décodés dans le client 3.6.10.11 sans capture : formes
    /// lues dans les classes du protocole (carte du client), sens lus dans le code du jeu par REA
    /// (gestionnaires <c>emz</c>, actions <c>emw</c>, <c>AuctionHouseUI</c>). Détail : <c>docs/hdv.md</c>.
    ///
    /// Serveur → jeu :
    ///   kdw { f1 kfw }                         ouvre l'HDV sur l'onglet Acheter (type d'échange 9)
    ///   kby { f1 [kbw] mes offres, f3 kfw }    ouvre l'HDV sur l'onglet Vendre (type d'échange 8)
    ///   kda { f1 [gid], f2 type }              les objets en vente d'une catégorie
    ///   kbt { f1 type, f2 gid, f3 [kbr] }      les offres d'un objet
    /// Jeu → serveur :
    ///   kdk { f2 suivre, f4 type }             clic sur une catégorie (AuctionHouseItemFilterComponent.AddType)
    ///   keh { f1 gid, f2 suivre }              clic sur un objet (AuctionHouseBuy.OnItemClicked)
    ///   iov { f1 5|6, f2 carte, f3 id }        changer d'onglet (AuctionHouseUI.SelectTab : 5 = Vendre, 6 = Acheter, vu en jeu)
    /// </summary>
    public static class ProtocoleHdv
    {
        /// <summary>Les valeurs que le jeu montre : taxe, places, délai (réglages).</summary>
        public sealed record Descripteur(int IdContexte, int Hdv, int NiveauMax, int PlacesMax, float Taxe,
                                         float TaxeModification, int DelaiInvenduHeures,
                                         IReadOnlyList<int> Types, IReadOnlyList<int> Lots);

        /// <summary>
        /// kfw. Champs lus dans <c>fu.mvm</c> (kfw → descripteur du jeu) et <c>AuctionHouseUI.Init</c> :
        /// f1 id du vendeur (renvoyé dans iov), f2 niveau max, f3 places par compte, f4 id de l'HDV
        /// (<c>SetAuctionHouseByBidId</c>), f5 taxe (float), f6 délai d'invendu, f7 taxe de
        /// modification (float), f9 types d'objets (catégories), f10 lots.
        /// </summary>
        public static Pb Kfw(Descripteur d)
            => Pb.New()
                .Var(1, d.IdContexte)
                .Var(2, d.NiveauMax)
                .Var(3, d.PlacesMax)
                .Var(4, d.Hdv)
                .Fixed32(5, BitConverter.GetBytes(d.Taxe))
                .Var(6, d.DelaiInvenduHeures)
                .Fixed32(7, BitConverter.GetBytes(d.TaxeModification))
                .Packed(9, d.Types.Select(t => (long)t))
                .Packed(10, d.Lots.Select(l => (long)l));

        public static byte[] OuvrirAchat(Descripteur d) => Pb.New().Msg(1, Kfw(d)).Build();

        public static byte[] OuvrirVente(Descripteur d, IEnumerable<MagasinHdv.Offre> mesOffres, long maintenant)
        {
            var kby = Pb.New();
            foreach (var o in mesOffres)
            {
                // kbw : f2 l'objet (kfa), f3 prix, f4 secondes restantes (D1b-13 : 672 était affiché « 11 m »).
                kby.Msg(1, Pb.New().Msg(2, Objet(o.Gid, o.Effets, o.Uid, o.Quantite)).Var(3, o.Prix).Var(4, Restant(o, maintenant)));
            }
            return kby.Msg(3, Kfw(d)).Build();
        }

        /// <summary>
        /// kfa : f1 uid, f2 effets, f3 gid, f4 quantité. Corrigé par D1b-13 : avec le gid en f1, le jeu
        /// montrait un objet inconnu ; <c>emz.zwo</c> et <c>emz.bkl</c> passent f1 puis f3 au
        /// constructeur d'objet dans l'ordre uid, gid.
        /// </summary>
        private static Pb Objet(int gid, string effets, long uid, int quantite)
        {
            var kfa = Pb.New().Var(1, uid);
            foreach (var e in Effets(gid, effets)) kfa.Msg(2, e);
            return kfa.Var(3, gid).Var(4, quantite);
        }

        /// <summary>Le temps qui reste à une offre, en secondes (kbw.f4 et kes.f4).</summary>
        public static long Restant(MagasinHdv.Offre o, long maintenant) => Math.Max(0, o.Expire - maintenant);

        public static byte[] ObjetsDuType(int type, IEnumerable<int> gids)
            => Pb.New().Packed(1, gids.Select(g => (long)g)).Var(2, type).Build();

        /// <summary>
        /// kbt. Une ligne (kbr) par objet identique (même gid, mêmes effets) : f1 uid, f4 effets,
        /// f5 gid, f6 le prix le plus bas de chaque lot (0 = aucun lot de cette taille), dans
        /// l'ordre des lots du descripteur. Lu dans <c>emz.bom</c>.
        /// </summary>
        public static byte[] OffresObjet(int type, int gid, IEnumerable<MagasinHdv.Offre> offres, IReadOnlyList<int> lots)
        {
            var kbt = Pb.New().Var(1, type).Var(2, gid);
            foreach (var groupe in Regrouper(offres, lots))
            {
                var kbr = Pb.New().Var(1, groupe.Uid);
                foreach (var e in Effets(gid, groupe.Effets)) kbr.Msg(4, e);
                kbr.Var(5, gid).Packed(6, groupe.Prix);
                kbt.Msg(3, kbr);
            }
            return kbt.Build();
        }

        public sealed record Groupe(long Uid, string Effets, long[] Prix);

        /// <summary>Les offres d'un objet regroupées par effets, avec le meilleur prix de chaque lot.</summary>
        public static List<Groupe> Regrouper(IEnumerable<MagasinHdv.Offre> offres, IReadOnlyList<int> lots)
        {
            var groupes = new List<Groupe>();
            foreach (var g in offres.GroupBy(o => Normaliser(o.Effets)))
            {
                var prix = new long[lots.Count];
                foreach (var o in g)
                {
                    int i = IndexDuLot(lots, o.Quantite);
                    if (i >= 0 && (prix[i] == 0 || o.Prix < prix[i])) prix[i] = o.Prix;
                }
                var moinsCher = g.OrderBy(o => o.Prix / Math.Max(1, o.Quantite)).ThenBy(o => o.Id).First();
                groupes.Add(new Groupe(moinsCher.Uid, moinsCher.Effets, prix));
            }
            return groupes.OrderBy(g => g.Prix.Where(p => p > 0).DefaultIfEmpty(long.MaxValue).Min()).ToList();
        }

        private static int IndexDuLot(IReadOnlyList<int> lots, int quantite)
        {
            for (int i = 0; i < lots.Count; i++) if (lots[i] == quantite) return i;
            return -1;
        }

        private static string Normaliser(string? effets) => string.IsNullOrWhiteSpace(effets) ? "[]" : effets.Replace(" ", "");

        /// <summary>Les effets au format du jeu (lng), comme l'inventaire (<c>ConnectionProtocol.EffectEntry</c>).</summary>
        /// <remarks>
        /// Étape D1b-155 : le niveau et l'XP d'un familier ou d'un montilier partent avec leurs dés, comme dans
        /// l'inventaire (<see cref="Familiers.AffichageFamiliers"/>, D1b-134) ; sinon l'infobulle de l'offre disait
        /// « ??? niveau N » et « Expérience : Maximum ». Seulement à l'envoi : l'offre garde ses effets.
        /// </remarks>
        internal static IEnumerable<Pb> Effets(int gid, string? json)
        {
            foreach (var effect in Familiers.AffichageFamiliers.PourEnvoi(gid, Equipment.ParseEffects(json)))
            {
                if (effect.Effect <= 0) continue;
                if (!string.IsNullOrEmpty(effect.Text))
                {
                    yield return Pb.New().Str(1, effect.Text).Var(11, effect.Effect);
                    continue;
                }
                var (champ, v1, v2, v3) = EffectFields.Shape(effect.Effect, effect.Value, effect.DiceNum, effect.DiceSide);
                if (champ == EffectFields.Skip) continue;
                var entree = Pb.New();
                switch (champ)
                {
                    case EffectFields.AsNumber: entree.Var(4, v1); break;
                    case EffectFields.AsRange: entree.Msg(5, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2)); break;
                    case EffectFields.AsDice: entree.Msg(6, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2).VarIfNotZero(3, v3)); break;
                }
                yield return entree.Var(11, effect.Effect);
            }
        }

        // ─── Vendre, acheter, retirer (étape D1b-13) ─────────────────────────────

        /// <summary>Codes absents de <c>Op</c> (fichier hors de la zone de l'HDV).</summary>
        public const string MiseEnVente = "kge", Vendre = "kch", Acheter = "kbm", PrixDemande = "kbz",
                            OffreAjoutee = "kes", OffreRetiree = "ken", PrixPourVendeur = "kcq";

        /// <summary>
        /// kes : une offre entre dans « mes ventes » (gestionnaire <c>emz.zwo</c> : ajoutée à la liste du
        /// vendeur) : f1 l'objet (kfa : uid de l'offre, effets, gid, quantité), f2 prix du lot,
        /// f4 secondes restantes. f3 et f5 ne sont pas lus par le jeu.
        /// </summary>
        public static byte[] OffreEnVente(MagasinHdv.Offre o, long maintenant)
        {
            return Pb.New().Msg(1, Objet(o.Gid, o.Effets, o.Uid, o.Quantite)).Var(2, o.Prix).Var(4, Restant(o, maintenant)).Build();
        }

        /// <summary>ken : une offre sort de « mes ventes » (<c>emz.bdd</c> : retirée par l'uid de son objet, f1).</summary>
        public static byte[] OffreSortie(long uid) => Pb.New().Var(1, uid).Build();

        /// <summary>
        /// kcq : la réponse à kbz (prix avant de vendre ; <c>emz.lxi</c> lit f4 et f5.f1) : f3 gid,
        /// f4 prix moyen d'une unité, f5 kco { f1 [meilleur prix de chaque lot], f3 tous identiques }.
        /// </summary>
        public static byte[] PrixVendeur(int gid, long prixMoyen, IReadOnlyList<long> meilleursPrix)
            => Pb.New().Var(3, gid).Var(4, Math.Max(0, prixMoyen))
                 .Msg(5, Pb.New().Packed(1, meilleursPrix).Var(3, 1)).Build();

        // ─── Historique des ventes et prix moyens (étape D1b-66) ──────────────────

        /// <summary>Codes de D1b-66 : l'historique (réponse à <c>lar</c>) et les prix moyens.</summary>
        public const string Historique = "las", PrixMoyensDuJeu = "ivi";

        /// <summary>
        /// ivi : les prix moyens que le jeu garde pour la journée (service <c>elx.znr</c>, lu par REA le
        /// 18/11/2026) : f2 [ivg { f1 gid, f2 prix moyen d'une unité }] ; f1 n'est pas lu. Le jeu s'en sert
        /// pour la colonne « Prix moyen » de l'onglet Acheter (<c>AuctionHouseBuy.OnBidObjectListUpdate</c>).
        /// </summary>
        public static byte[] PrixMoyens(IEnumerable<KeyValuePair<int, long>> prix)
        {
            var ivi = Pb.New();
            foreach (var (gid, p) in prix)
                if (gid > 0 && p > 0) ivi.Msg(2, Pb.New().Var(1, gid).Var(2, p));
            return ivi.Build();
        }

        /// <summary>La date d'une ligne d'historique, que le jeu relit par <c>DateTime.Parse</c> (ISO 8601, UTC).</summary>
        public static string DateIso(long secondes)
            => DateTimeOffset.FromUnixTimeSeconds(secondes).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// las : l'historique d'un vendeur, réponse à <c>lar</c> (vide). Lu par REA (<c>emz.nec</c>, <c>emz.zww</c>,
        /// <c>lc.nyb</c>, <c>SalesHistoryUI.OnSalesHistoryUpdated</c>) : le jeu ne lit que f3 [laq] ;
        /// laq = f1 prix du lot, f3 date (texte ISO), f4 0 vendu / 1 invendu (listes « Vendus » et
        /// « Invendus »), f5 l'objet (ldm : f1 gid, f2 quantité, f4 effets ; une ligne sans objet est
        /// ignorée), f6 id de l'HDV (le jeu en tire le type d'HDV du filtre). f2 et f7 ne sont pas lus.
        /// </summary>
        public static byte[] HistoriqueVentes(IEnumerable<VentesHdv.LigneHistorique> lignes)
        {
            var las = Pb.New();
            foreach (var l in lignes)
            {
                var ldm = Pb.New().Var(1, l.Gid).Var(2, Math.Max(1, l.Quantite));
                foreach (var e in Effets(l.Gid, l.Effets)) ldm.Msg(4, e);
                las.Msg(3, Pb.New().Var(1, l.Prix).Str(3, DateIso(l.Quand)).Var(4, l.Vendu ? 0 : 1).Msg(5, ldm).Var(6, l.Hdv));
            }
            return las.Build();
        }

        /// <summary>kch (vendre ou changer le prix) et kbm (acheter) : f1 uid, f2 prix, f3 quantité.</summary>
        public static (long Uid, long Prix, int Quantite) LireUidPrixQuantite(byte[] corps)
        {
            long uid = 0, prix = 0; int quantite = 0;
            foreach (var f in ProtoMessage.Parse(corps).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) uid = (long)(uint)f.VarIntValue;
                else if (f.FieldNumber == 2) prix = f.VarIntValue;
                else if (f.FieldNumber == 3) quantite = (int)f.VarIntValue;
            }
            return (uid, prix, quantite);
        }

        /// <summary>kge (mettre en vente, vu en jeu le 08/11/2026) : f1 prix du lot (long), f2 uid du sac, f3 quantité.</summary>
        public static (long Prix, long Uid, int Quantite) LirePrixUidQuantite(byte[] kge)
        {
            long prix = 0, uid = 0; int quantite = 0;
            foreach (var f in ProtoMessage.Parse(kge).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) prix = f.VarIntValue;
                else if (f.FieldNumber == 2) uid = (long)(uint)f.VarIntValue;
                else if (f.FieldNumber == 3) quantite = (int)f.VarIntValue;
            }
            return (prix, uid, quantite);
        }

        /// <summary>kcr : f1 combien (négatif = retirer de la vente), f2 uid.</summary>
        public static (long Quantite, long Uid) LireDeplacement(byte[] kcr)
        {
            long n = 0, uid = 0;
            foreach (var f in ProtoMessage.Parse(kcr).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) n = f.VarIntValue;
                else if (f.FieldNumber == 2) uid = (long)(uint)f.VarIntValue;
            }
            // Un int32 négatif voyage en varint de 64 bits.
            if (n > int.MaxValue && n <= uint.MaxValue) n = (int)(uint)n;
            return (n, uid);
        }

        // ─── Lecture des demandes du jeu ─────────────────────────────────────────

        /// <summary>kdk : le type d'objet (f4) et « suivre » (f2).</summary>
        public static (int Type, bool Suivre) LireCategorie(byte[] kdk)
        {
            int type = 0; bool suivre = false;
            foreach (var f in ProtoMessage.Parse(kdk).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 4) type = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) suivre = f.VarIntValue != 0;
            }
            return (type, suivre);
        }

        /// <summary>keh : le gid (f1) et « suivre » (f2).</summary>
        public static (int Gid, bool Suivre) LireObjet(byte[] keh)
        {
            int gid = 0; bool suivre = false;
            foreach (var f in ProtoMessage.Parse(keh).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) gid = (int)f.VarIntValue;
                else if (f.FieldNumber == 2) suivre = f.VarIntValue != 0;
            }
            return (gid, suivre);
        }

        /// <summary>iov : l'action (f1), la carte (f2) et l'id du PNJ (f3).</summary>
        public static (long Action, long Carte, long Id) LireActionPnj(byte[] iov)
        {
            long action = 0, carte = 0, id = 0;
            foreach (var f in ProtoMessage.Parse(iov).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) action = f.VarIntValue;
                else if (f.FieldNumber == 2) carte = f.VarIntValue;
                else if (f.FieldNumber == 3) id = f.VarIntValue;
            }
            return (action, carte, id);
        }
    }
}
