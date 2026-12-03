using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// Vendre, changer un prix, retirer, acheter et demander un prix à l'HDV (étape D1b-13). Messages
    /// lus dans le client 3.6.10.11 avec REA (gestionnaires <c>emz</c>, fenêtre <c>AuctionHouseSell</c>) :
    ///
    ///   vendre        C kge { f1 prix du lot, f2 uid du sac, f3 lot }   S ium/ivj (reste du sac), ivf, kes (offre dans « mes ventes »)
    ///   changer prix  C kch { f1 uid de l'offre, f2 nouveau prix, f3 }  S ken (sort) puis kes (revient), ivf
    ///   retirer       C kcr { f1 -quantité, f2 uid de l'offre }          S ken, iua (dans le sac)
    ///   acheter       C kbm { f1 uid de la ligne, f2 prix vu, f3 lot }   S ivf, iua, kbt (offres à jour)
    ///   prix          C kbz { f1 gid }                                   S kcq { f3 gid, f4 prix moyen, f5 { f1 [meilleurs prix] } }
    ///   fermer        C kla                                              S khd (comme le coffre)
    ///
    /// Tout passe par la garde des transactions (restrictions, objets liés) avant d'écrire, puis
    /// <see cref="GardeTransactions.Conclure"/> pour la frise des actions [S1.18].
    /// </summary>
    public static class GestesHdv
    {
        private static Task Envoyer(GameSession s, string op, byte[] corps) => s.SendAsync(ConnectionProtocol.Push(op, corps));

        private static EtatHdv? Ouvert(GameSession s)
        {
            var etat = EtatModules.SiPresent<EtatHdv>(s);
            return etat?.Ouvert == null ? null : etat;
        }

        /// <summary>La taxe d'un prix, en kamas entiers (arrondie au-dessus, 0 si le réglage est à 0).</summary>
        /// <remarks>
        /// Calculée sur 128 bits (étape D1b-129) : un prix proche de 2^63 faisait déborder le produit, et la
        /// taxe tombait à 0 ou sous zéro.
        /// </remarks>
        public static long Taxe(long prix, long pourcent)
            => pourcent <= 0 || prix <= 0 ? 0 : (long)Int128.Min(long.MaxValue, ((Int128)prix * pourcent + 99) / 100);

        // ─── Vendre ou changer un prix (kch) ────────────────────────────────────────────────────

        /// <summary>kge : « Mettre en vente » (vu en jeu le 08/11 : f1 prix, f2 uid du sac, f3 lot).</summary>
        public static async Task MettreEnVenteAsync(ContexteMessage c)
        {
            var etat = Ouvert(c.Session);
            byte[]? kge = ConnectionProtocol.ReadPayload(c.Payload, ProtocoleHdv.MiseEnVente);
            if (etat == null || kge == null) return;
            var (prix, uid, lot) = ProtocoleHdv.LirePrixUidQuantite(kge);
            await VendreAsync(c.Session, etat, uid, prix, lot, changement: false);
        }

        /// <summary>kch : changer le prix d'une de ses offres (f1 uid de l'offre, f2 prix, f3 quantité).</summary>
        public static async Task ModifierAsync(ContexteMessage c)
        {
            var etat = Ouvert(c.Session);
            byte[]? kch = ConnectionProtocol.ReadPayload(c.Payload, ProtocoleHdv.Vendre);
            if (etat == null || kch == null) return;
            var (uid, prix, lot) = ProtocoleHdv.LireUidPrixQuantite(kch);
            await VendreAsync(c.Session, etat, uid, prix, lot, changement: true);
        }

        /// <summary>
        /// D1b-66 : kch change toujours le prix d'une de mes offres, kge met toujours en vente un objet du
        /// sac (avant : kge prenait l'objet pour une offre quand un uid redonné les faisait se ressembler).
        /// Null : rien à faire (kge, ou kch sur une offre qui n'est pas à moi).
        /// </summary>
        internal static MagasinHdv.Offre? OffreAModifier(bool changement, IEnumerable<MagasinHdv.Offre> mesOffres, long uid)
            => changement ? mesOffres.FirstOrDefault(o => o.Uid == uid) : null;

        private static async Task VendreAsync(GameSession s, EtatHdv etat, long uid, long prix, int lot, bool changement)
        {
            var hdv = etat.Ouvert!;
            long maintenant = ServiceHdv.Maintenant();

            if (changement)
            {
                var mienne = OffreAModifier(true, MagasinHdv.OffresDuCompte(hdv.Id, s.AccountId), uid);
                if (mienne == null) { Console.WriteLine($"[HDV] {s.CharacterId} : kch sur l'offre {uid}, qui n'est pas à lui."); return; }
                await ChangerPrixAsync(s, hdv, mienne, prix, maintenant);
                return;
            }

            var objet = VentesHdv.DansLeSac(s.CharacterId, uid);
            var d = ServiceHdv.Descripteur(hdv, etat.Element, GameState.CharacterLevel);
            string? refus =
                objet == null ? "objet absent du sac"
                : !HotelsDeVente.Lots.Contains(lot) || lot > objet.Quantite ? $"lot de {lot} impossible"
                : prix <= 0 ? "prix nul"
                : !hdv.TypesObjets.Contains(MagasinHdv.TypeDe(objet.Gid)) ? "objet que cet HDV ne vend pas"
                : null;
            if (refus != null)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : vente de {uid} refusée, {refus}.");
                await DireAsync(s, Textes.Impossible(s.State.Language));
                return;
            }
            // D1b-66 : le niveau maximum de l'HDV (réglage hdv.niveau_max_objet), contrôlé ici et pas seulement par le jeu.
            int niveau = MagasinHdv.NiveauDe(objet!.Gid);
            if (TropHaut(niveau, d.NiveauMax))
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : vente de {uid} refusée, niveau {niveau} > {d.NiveauMax}.");
                await DireAsync(s, TextesHdv.Get(s.State.Language, "refus.niveau", d.NiveauMax));
                return;
            }

            var transfere = new ObjetTransfere(uid, objet.Gid, lot, objet.Effets);
            var tx = new Transaction(GenreTransaction.Hdv, new Partie(s.AccountId, s.CharacterId), null, new[] { transfere });
            var v = GardeTransactions.Verifier(tx, s.State.Language);
            if (!v.Permis) { await DireAsync(s, v.Texte); return; }

            long taxe = Taxe(prix, (long)d.Taxe);
            var r = VentesHdv.MettreEnVente(s.AccountId, s.CharacterId, s.State.Kamas, hdv.Id, uid, lot, prix, taxe,
                                            d.PlacesMax, maintenant, maintenant + d.DelaiInvenduHeures * 3600L);
            if (r.Refus != VentesHdv.Refus.Aucun)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : vente de {uid} refusée ({r.Refus}).");
                await DireAsync(s, Textes.De(r.Refus, s.State.Language));
                return;
            }

            var offre = r.Offre!;
            s.State.Kamas = r.KamasApres;
            Equipment.Remove(uid, lot);
            // D1b-99 (suite) : une partie de la pile reste dans le sac : ivj avec son nouveau total ; iua sur une case déjà
            // affichée ajoute sa quantité (D1b-17 : vu à l'écran, 10 − 1 montrait 19 au lieu de 9).
            await s.SendAsync(ResteDuSac(uid, r.ResteDansLeSac));
            await Envoyer(s, Op.Ivf, ConnectionProtocol.BuildKamas(s.State.Kamas));
            await Envoyer(s, ProtocoleHdv.OffreAjoutee, ProtocoleHdv.OffreEnVente(offre, maintenant));
            await PodsAsync(s);
            GardeTransactions.Conclure(tx with { Objets = new[] { transfere with { Uid = offre.Uid } } });
            if (taxe > 0) GardeTransactions.Conclure(new Transaction(GenreTransaction.Hdv, new Partie(s.AccountId, s.CharacterId), null, Array.Empty<ObjetTransfere>(), taxe));
            Console.WriteLine($"[HDV] {s.CharacterId} met en vente {lot} × {objet.Gid} (uid {uid} → offre {offre.Uid}) à {prix} kamas " +
                              $"dans {hdv.Nom}, taxe {taxe}, reste {r.ResteDansLeSac} dans le sac.");
        }

        private static async Task ChangerPrixAsync(GameSession s, HotelsDeVente.Hdv hdv, MagasinHdv.Offre offre, long prix, long maintenant)
        {
            if (prix <= 0 || prix == offre.Prix) return;
            long taxe = Taxe(prix, ReglagesHdv.Entier(ReglagesHdv.TaxeModification, 1));
            var r = VentesHdv.ChangerPrix(s.AccountId, s.CharacterId, s.State.Kamas, hdv.Id, offre.Uid, prix, taxe);
            if (r.Refus != VentesHdv.Refus.Aucun)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : prix de l'offre {offre.Uid} non changé ({r.Refus}).");
                await DireAsync(s, Textes.De(r.Refus, s.State.Language));
                return;
            }
            s.State.Kamas = r.KamasApres;
            await Envoyer(s, ProtocoleHdv.OffreRetiree, ProtocoleHdv.OffreSortie(offre.Uid));
            await Envoyer(s, ProtocoleHdv.OffreAjoutee, ProtocoleHdv.OffreEnVente(r.Offre!, maintenant));
            await Envoyer(s, Op.Ivf, ConnectionProtocol.BuildKamas(s.State.Kamas));
            if (taxe > 0) GardeTransactions.Conclure(new Transaction(GenreTransaction.Hdv, new Partie(s.AccountId, s.CharacterId), null, Array.Empty<ObjetTransfere>(), taxe));
            Console.WriteLine($"[HDV] {s.CharacterId} : offre {offre.Uid} de {offre.Prix} à {prix} kamas, taxe {taxe}.");
        }

        // ─── Retirer (kcr négatif, HDV ouvert) ──────────────────────────────────────────────────

        public static async Task RetirerAsync(ContexteMessage c)
        {
            var s = c.Session;
            var etat = Ouvert(s);
            byte[]? kcr = ConnectionProtocol.ReadPayload(c.Payload, Op.Kcr);
            if (etat == null || kcr == null) return;
            var (n, uid) = ProtocoleHdv.LireDeplacement(kcr);
            if (n >= 0 || uid == 0)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : kcr {{ {n}, {uid} }} ignoré (seul un retrait est attendu).");
                return;
            }
            var r = VentesHdv.Retirer(s.AccountId, s.CharacterId, etat.Ouvert!.Id, uid);
            if (r.Refus != VentesHdv.Refus.Aucun)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : retrait de l'offre {uid} refusé ({r.Refus}).");
                return;
            }
            var o = r.Offre!;
            // D1b-99 : l'objet retiré rejoint la pile identique du sac (ivj, son total), sinon arrive (iua).
            byte[] arrivee = Objets.RegroupementPiles.Suivre(new(r.UidRecu, r.Total, r.Regroupe), o.Gid, o.Quantite, o.Effets);
            await Envoyer(s, ProtocoleHdv.OffreRetiree, ProtocoleHdv.OffreSortie(o.Uid));
            await s.SendAsync(arrivee);
            await PodsAsync(s);
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Hdv, new Partie(0, 0), new Partie(s.AccountId, s.CharacterId),
                new[] { new ObjetTransfere(r.UidRecu, o.Gid, o.Quantite, o.Effets) }));
            Console.WriteLine($"[HDV] {s.CharacterId} retire l'offre {o.Uid} ({o.Quantite} × {o.Gid}) : sac {r.UidRecu}{Pile(r.Regroupe, r.Total)}.");
        }

        // ─── Acheter (kbm) ──────────────────────────────────────────────────────────────────────

        public static async Task AcheterAsync(ContexteMessage c)
        {
            var s = c.Session;
            var etat = Ouvert(s);
            byte[]? kbm = ConnectionProtocol.ReadPayload(c.Payload, ProtocoleHdv.Acheter);
            if (etat == null || kbm == null) { Console.WriteLine("[HDV] Achat demandé sans HDV ouvert."); return; }
            var (uidLigne, prixVu, lot) = ProtocoleHdv.LireUidPrixQuantite(kbm);
            var hdv = etat.Ouvert!;
            long maintenant = ServiceHdv.Maintenant();

            var offre = VentesHdv.OffreVisee(hdv.Id, uidLigne, lot, prixVu, maintenant, s.AccountId);
            if (offre == null)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : achat de la ligne {uidLigne} (lot {lot}, {prixVu} kamas) : plus d'offre à ce prix.");
                await RefuserAchatAsync(s, etat, Textes.De(VentesHdv.Refus.PrixChange, s.State.Language), etat.ObjetRegarde, maintenant);
                return;
            }

            // Étape D1b-212 (n° 7) : son propre lot (même compte), refusé avant la garde (pas de code PIN pour rien).
            if (offre.Compte == s.AccountId)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : achat de l'offre {offre.Uid} refusé, c'est un lot de son compte.");
                await RefuserAchatAsync(s, etat, Textes.De(VentesHdv.Refus.SonPropreLot, s.State.Language), offre.Gid, maintenant);
                return;
            }

            var objet = new ObjetTransfere(offre.Uid, offre.Gid, offre.Quantite, offre.Effets);
            var acheteur = new Partie(s.AccountId, s.CharacterId);
            var vendeur = new Partie(offre.Compte, offre.Personnage);
            var v = GardeTransactions.Verifier(new Transaction(GenreTransaction.Hdv, acheteur, vendeur, new[] { objet }, offre.Prix), s.State.Language);
            if (!v.Permis) { await RefuserAchatAsync(s, etat, v.Texte, offre.Gid, maintenant); return; }

            var r = VentesHdv.Acheter(s.AccountId, s.CharacterId, s.State.Kamas, offre.Id, maintenant);
            if (r.Refus != VentesHdv.Refus.Aucun)
            {
                Console.WriteLine($"[HDV] {s.CharacterId} : achat de l'offre {offre.Uid} refusé ({r.Refus}).");
                await RefuserAchatAsync(s, etat, Textes.De(r.Refus, s.State.Language), offre.Gid, maintenant);
                return;
            }

            s.State.Kamas = r.KamasApres;
            // D1b-99 : l'objet acheté rejoint la pile identique du sac (ivj, son total), sinon arrive (iua).
            byte[] arrivee = Objets.RegroupementPiles.Suivre(new(r.UidRecu, r.Total, r.Regroupe), offre.Gid, offre.Quantite, offre.Effets);
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Hdv, vendeur, acheteur, new[] { objet with { Uid = r.UidRecu } }));
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Hdv, acheteur, vendeur, Array.Empty<ObjetTransfere>(), offre.Prix)
                { VenteHdv = r.Vente });
            await Envoyer(s, Op.Ivf, ConnectionProtocol.BuildKamas(s.State.Kamas));
            await s.SendAsync(arrivee);
            await PodsAsync(s);
            await RafraichirObjetAsync(s, hdv, offre.Gid, maintenant);
            Console.WriteLine($"[HDV] {s.CharacterId} achète l'offre {offre.Uid} ({offre.Quantite} × {offre.Gid}) à {offre.Prix} kamas " +
                              $"au compte {offre.Compte} : sac {r.UidRecu}{Pile(r.Regroupe, r.Total)}, kamas versés en banque.");
            await PrevenirVendeurAsync(offre);
        }

        /// <summary>
        /// Un achat refusé (PIN, kamas, prix changé) renvoie les offres de l'objet : le jeu attend une réponse
        /// pour rallumer « Acheter » (étape D1b-129, vu en jeu : après le code PIN, le bouton restait mort
        /// jusqu'à ce que le joueur rouvre la liste des offres).
        /// </summary>
        private static async Task RefuserAchatAsync(GameSession s, EtatHdv etat, string texte, int gid, long maintenant)
        {
            await DireAsync(s, texte);
            if (gid > 0 && etat.Ouvert is { } hdv) await RafraichirObjetAsync(s, hdv, gid, maintenant);
        }

        /// <summary>Les offres de l'objet à jour (kbt), et la catégorie s'il n'en reste plus (kda).</summary>
        private static async Task RafraichirObjetAsync(GameSession s, HotelsDeVente.Hdv hdv, int gid, long maintenant)
        {
            int type = MagasinHdv.TypeDe(gid);
            var offres = MagasinHdv.OffresDe(hdv.Id, gid, maintenant);
            await Envoyer(s, Op.Kbt, ProtocoleHdv.OffresObjet(type, gid, offres, HotelsDeVente.Lots));
            if (offres.Count == 0)
                await Envoyer(s, Op.Kda, ProtocoleHdv.ObjetsDuType(type, MagasinHdv.ObjetsEnVente(hdv.Id, type, maintenant)));
        }

        /// <summary>Le vendeur connecté (n'importe lequel de ses personnages) apprend la vente.</summary>
        private static async Task PrevenirVendeurAsync(MagasinHdv.Offre offre)
        {
            try
            {
                var s = SessionRegistry.InWorld().FirstOrDefault(x => x.AccountId == offre.Compte);
                if (s == null) return;
                foreach (var (op, corps) in AvisDeVente(EtatModules.SiPresent<EtatHdv>(s), offre, s.State.Language))
                    await Envoyer(s, op, corps);
            }
            catch (Exception ex) { Console.WriteLine($"[HDV] Vendeur non prévenu : {ex.Message}"); }
        }

        /// <summary>
        /// Ce que le vendeur reçoit quand son lot part : l'avis, puis la sortie du lot (ken, comme un retrait) si sa
        /// fenêtre de vente de ce même HDV est ouverte (étape D1b-199 : vu en jeu, la fenêtre restait à « 1/380 lot
        /// en vente » après la vente, jusqu'à ce qu'il la rouvre).
        /// </summary>
        internal static List<(string Op, byte[] Corps)> AvisDeVente(EtatHdv? etat, MagasinHdv.Offre offre, string? langue)
        {
            var messages = new List<(string, byte[])> { (Op.Lqn, ConnectionProtocol.BuildNotice(Textes.Vendu(offre.Quantite, offre.Prix, langue))) };
            if (etat is { Vente: true, Ouvert: { } hdv } && hdv.Id == offre.Hdv)
                messages.Add((ProtocoleHdv.OffreRetiree, ProtocoleHdv.OffreSortie(offre.Uid)));
            return messages;
        }

        // ─── Prix avant de vendre (kbz) ─────────────────────────────────────────────────────────

        public static async Task PrixAsync(ContexteMessage c)
        {
            var s = c.Session;
            var etat = Ouvert(s);
            byte[]? kbz = ConnectionProtocol.ReadPayload(c.Payload, ProtocoleHdv.PrixDemande);
            if (etat == null || kbz == null) return;
            int gid = (int)Banque.Champs.Var(kbz, 1);
            long maintenant = ServiceHdv.Maintenant();
            var offres = MagasinHdv.OffresDe(etat.Ouvert!.Id, gid, maintenant);
            var meilleurs = HotelsDeVente.Lots
                .Select(l => offres.Where(o => o.Quantite == l).Select(o => o.Prix).DefaultIfEmpty(0).Min()).ToList();
            long moyen = VentesHdv.PrixMoyen(gid, NombreDeVentesDuPrixMoyen());
            await Envoyer(s, ProtocoleHdv.PrixPourVendeur, ProtocoleHdv.PrixVendeur(gid, moyen, meilleurs));
            Console.WriteLine($"[HDV] Prix de {gid} : moyen {moyen}, meilleurs [{string.Join(", ", meilleurs)}].");
        }

        // ─── Historique des ventes et prix moyens (étape D1b-66) ────────────────────────────────

        /// <summary>Un objet au-dessus du niveau maximum de l'HDV (0 = niveau inconnu : laissé passer).</summary>
        public static bool TropHaut(int niveauObjet, int niveauMax) => niveauMax > 0 && niveauObjet > niveauMax;

        internal static int NombreDeVentesDuPrixMoyen() => (int)Math.Max(1, ReglagesHdv.Entier(ReglagesHdv.PrixMoyenVentes, 20));

        /// <summary>lar (vide) : l'historique des ventes du compte (fenêtre « Historique des ventes », ouvrable de partout).</summary>
        public static async Task HistoriqueAsync(ContexteMessage c)
        {
            var s = c.Session;
            long maintenant = ServiceHdv.Maintenant();
            long jours = Math.Max(1, ReglagesHdv.Entier(ReglagesHdv.HistoriqueJours, 30));
            int max = (int)Math.Max(1, ReglagesHdv.Entier(ReglagesHdv.HistoriqueLignes, 500));
            List<VentesHdv.LigneHistorique> lignes;
            try { lignes = VentesHdv.Historique(s.AccountId, maintenant - jours * 86400L, max); }
            catch (Exception ex) { Console.WriteLine($"[HDV] Historique du compte {s.AccountId} illisible : {ex.Message}"); lignes = new(); }
            await Envoyer(s, ProtocoleHdv.Historique, ProtocoleHdv.HistoriqueVentes(lignes));
            Console.WriteLine($"[HDV] Historique du compte {s.AccountId} : {lignes.Count(l => l.Vendu)} vente(s), {lignes.Count(l => !l.Vendu)} invendu(s) sur {jours} j.");
        }

        /// <summary>Les prix moyens (ivi) : à l'entrée en jeu et à l'ouverture d'un HDV.</summary>
        public static Task EnvoyerPrixMoyensAsync(GameSession s)
        {
            Dictionary<int, long> prix;
            try { prix = VentesHdv.PrixMoyens(NombreDeVentesDuPrixMoyen()); }
            catch (Exception ex) { Console.WriteLine($"[HDV] Prix moyens illisibles : {ex.Message}"); return Task.CompletedTask; }
            // D1b-47 : la ligne que la fiche de cas lit pour prouver l'envoi côté serveur.
            Console.WriteLine($"[HDV] Prix moyens envoyés au compte {s.AccountId} : {prix.Count} objet(s).");
            return Envoyer(s, ProtocoleHdv.PrixMoyensDuJeu, ProtocoleHdv.PrixMoyens(prix));
        }

        /// <summary>Entrée en jeu : prix moyens, et la ligne des ventes faites pendant l'absence.</summary>
        public static async Task EntreeAsync(GameSession s)
        {
            try
            {
                await EnvoyerPrixMoyensAsync(s);
                var (lots, kamas) = VentesHdv.VentesPendantAbsence(s.AccountId, ServiceHdv.Maintenant());
                if (lots > 0 && ReglagesHdv.OuiNon(ReglagesHdv.ResumeAbsence, true))
                {
                    await DireAsync(s, TextesHdv.Get(s.State.Language, "absence", lots, kamas));
                    Console.WriteLine($"[HDV] Compte {s.AccountId} : {lots} lot(s) vendu(s) pendant l'absence, {kamas} kamas.");
                }
            }
            catch (Exception ex) { Console.WriteLine($"[HDV] Entrée du compte {s.AccountId} : {ex.Message}"); }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────────

        /// <summary>Les invendus de ce compte retournent en banque (à l'ouverture d'un HDV et à l'entrée en jeu).</summary>
        public static void RendreInvendus(long compte)
        {
            try
            {
                foreach (var o in VentesHdv.RendreInvendus(compte, ServiceHdv.Maintenant()))
                {
                    GardeTransactions.Conclure(new Transaction(GenreTransaction.Hdv, new Partie(0, 0), new Partie(compte, 0),
                        new[] { new ObjetTransfere(o.Uid, o.Gid, o.Quantite, o.Effets) }));
                    Console.WriteLine($"[HDV] Invendu rendu à la banque du compte {compte} : {o.Quantite} × {o.Gid} (uid {o.Uid}).");
                }
            }
            catch (Exception ex) { Console.WriteLine($"[HDV] Invendus du compte {compte} : {ex.Message}"); }
        }

        /// <summary>Pour le journal : « (pile de N) » quand l'objet a rejoint une pile du sac.</summary>
        internal static string Pile(bool regroupe, int total) => regroupe ? $" (pile de {total})" : "";

        private static Task PodsAsync(GameSession s)
            => Envoyer(s, Op.Iun, ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(s.State)));

        /// <summary>Ce que le jeu reçoit pour la pile mise en vente : son nouveau total (ivj) s'il en reste, sinon elle part
        /// du sac (ium). Jamais iua : sur une case déjà affichée, le jeu ajoute sa quantité (D1b-17, D1b-99).</summary>
        internal static byte[] ResteDuSac(long uid, int reste) => Objets.PilesAffichees.Total(uid, reste);

        private static Task DireAsync(GameSession s, string texte)
            => string.IsNullOrEmpty(texte) ? Task.CompletedTask : Envoyer(s, Op.Lqn, ConnectionProtocol.BuildNotice(texte));

        /// <summary>Ce que le joueur lit quand un geste ne passe pas.</summary>
        internal static class Textes
        {
            /// <summary>La clé de <see cref="TextesHdv"/> d'un refus (D1b-66 : les phrases sont dans <c>datos\textes_hdv.json</c>).</summary>
            public static string Cle(VentesHdv.Refus r) => r switch
            {
                VentesHdv.Refus.PasAssezDeKamas => "refus.kamas",
                VentesHdv.Refus.PlusDePlace => "refus.place",
                VentesHdv.Refus.PrixChange or VentesHdv.Refus.OffreAbsente => "refus.prix",
                VentesHdv.Refus.SonPropreLot => "refus.son_lot",
                _ => "impossible",
            };

            public static string De(VentesHdv.Refus r, string? langue) => TextesHdv.Get(langue, Cle(r));

            public static string Impossible(string? langue) => TextesHdv.Get(langue, "impossible");

            public static string Vendu(int quantite, long prix, string? langue) => TextesHdv.Get(langue, "vendu", quantite, prix);
        }
    }
}
