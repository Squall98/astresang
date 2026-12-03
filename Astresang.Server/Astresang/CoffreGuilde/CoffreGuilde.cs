using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>Le coffre de guilde ouvert par cette connexion (rien = fermé).</summary>
    internal sealed class EtatCoffre
    {
        public long Guilde { get; set; }
        public int Onglet { get; set; }
        /// <summary>Quand le coffre s'est ouvert en passant par la banque (0 : autrement), étape D1b-233.</summary>
        public long OuvertApresBanque { get; set; }
    }

    internal sealed class AttenteFermetureBanque
    {
        public long Personnage { get; set; }
        public long Guilde { get; set; }
        public long Carte { get; set; }
        public int Onglet { get; set; }
        public long Expire { get; set; }
        public bool ValidePour(GameSession session)
            => session.CharacterId == Personnage && session.MapId == Carte && Environment.TickCount64 < Expire;
    }

    /// <summary>
    /// Le coffre de guilde (étape D1b-17) : quatre onglets de 100 cases partagés par la guilde, des
    /// objets seulement (pas de kamas, comme l'officiel), des droits par rang et par onglet
    /// (<see cref="DroitsCoffre"/>), et la mise à jour en direct chez les autres membres qui regardent
    /// le même onglet. Les messages : <see cref="ProtocoleCoffreGuilde"/>.
    ///
    /// Chaque geste relit les droits du rang en base : un membre rétrogradé pendant que la fenêtre est
    /// ouverte est refusé dès son geste suivant. Tout passe par la garde des transactions
    /// (<see cref="GenreTransaction.Coffre"/> : un objet lié, au personnage ou au compte, ne va pas au
    /// coffre).
    /// </summary>
    public static class CoffreGuilde
    {
        /// <summary>Les droits de ce personnage dans le coffre de sa guilde (lus en base à chaque appel).</summary>
        public static Func<long, long, DroitsCoffre.Acces> AccesDe { get; set; } = AccesEnBase;

        /// <summary>La guilde de ce personnage (0 : aucune), lue en base à chaque geste.</summary>
        public static Func<long, long> GuildeDe { get; set; } = p => GuildStore.GuildOf(p)?.Id ?? 0;

        private static string Rang(long personnage)
        {
            try { return GuildStore.RankOf(personnage).ToString(); } catch { return "?"; }
        }

        private static DroitsCoffre.Acces AccesEnBase(long guilde, long personnage)
        {
            var membre = GuildStore.MemberOf(personnage);
            if (membre == null || membre.GuildId != guilde) return DroitsCoffre.Acces.Rien;
            int rang = membre.Rank;
            if (rang == GuildStore.RankLeader) return new DroitsCoffre.Acces(true, Array.Empty<int>());
            var r = GuildStore.Ranks(guilde).Find(x => x.Id == rang);
            return new DroitsCoffre.Acces(false, DroitsCoffre.Lire(r?.Rights));
        }

        public static bool EstOuvert(GameSession session)
            => EtatModules.SiPresent<EtatCoffre>(session)?.Guilde > 0;

        private static StockCoffreGuilde Stock => StockCoffreGuilde.Actuel;

        // ─── Ouvrir, changer d'onglet, fermer ───────────────────────────────────────────────────

        /// <summary>
        /// Ouvre le coffre de la guilde du personnage, sur <paramref name="onglet"/> (0 : le premier
        /// qu'il peut voir). Rend le texte à montrer au joueur ("" si tout va bien).
        /// </summary>
        public static async Task<string> OuvrirAsync(GameSession session, int onglet = 0, bool auCoffreDeLaBanque = false)
        {
            string? langue = session.State.Language;
            if (!session.HasCharacter) return "";
            if (!ReglagesCoffreGuilde.EstActif()) return Texte(langue, "ferme");
            var guilde = GuildStore.GuildOf(session.CharacterId);
            if (guilde == null) return Texte(langue, "sans_guilde");
            if (Echange.Echanges.EnCours(session)) return Texte(langue, "occupe");
            // Comme l'officiel, le coffre s'ouvre chez un banquier (étape D1b-73) : la banque ouverte
            // passe la main au coffre ; le réglage coffre_guilde.seulement_a_la_banque l'exige.
            bool dejaDansLeCoffre = EtatModules.SiPresent<EtatCoffre>(session)?.Guilde == guilde.Id;
            if (!dejaDansLeCoffre && !auCoffreDeLaBanque && ReglagesCoffreGuilde.SeulementALaBanque() && !Banque.Banque.VientDeLaBanque(session))
                return Texte(langue, "a_la_banque");
            var acces = AccesDe(guilde.Id, session.CharacterId);
            int ouverts = ReglagesCoffreGuilde.Onglets();
            if (onglet <= 0) onglet = acces.PremierVisible(ouverts);
            if (onglet > 0 && onglet <= ouverts && acces.Consulter(onglet) && !NiveauxCoffre.Ouvert(guilde.Id, onglet) && Stock.Cases(guilde.Id, onglet) == 0)
                return Texte(langue, "onglet_verrouille", NiveauxCoffre.Requis(onglet));
            if (onglet <= 0 || onglet > ouverts || !acces.Consulter(onglet))
            {
                Console.WriteLine($"[Coffre de guilde] {session.State.CharacterName} (rang {Rang(session.CharacterId)}) : onglet {onglet} refusé (pas le droit de consulter).");
                return Texte(langue, "pas_le_droit_de_voir");
            }

            if (Banque.Banque.EstOuverte(session))
            {
                var attente = EtatModules.De<AttenteFermetureBanque>(session);
                attente.Personnage = session.CharacterId;
                attente.Guilde = guilde.Id;
                attente.Carte = session.MapId;
                attente.Onglet = onglet;
                attente.Expire = Environment.TickCount64 + ReglagesCoffreGuilde.AttenteBanqueMs();
                try { await Banque.Banque.FermerAsync(session); }
                catch
                {
                    EtatModules.Retirer<AttenteFermetureBanque>(session);
                    throw;
                }
                return "";
            }
            if (EtatModules.SiPresent<AttenteFermetureBanque>(session) is { } enAttente)
            {
                if (enAttente.ValidePour(session) && enAttente.Guilde == guilde.Id)
                {
                    enAttente.Onglet = onglet;
                    return "";
                }
                EtatModules.Retirer<AttenteFermetureBanque>(session);
            }

            var etat = EtatModules.De<EtatCoffre>(session);
            bool dejaOuvert = etat.Guilde == guilde.Id;
            etat.Guilde = guilde.Id;
            etat.Onglet = onglet;

            var contenu = Stock.Contenu(guilde.Id, onglet);
            int cases = ReglagesCoffreGuilde.Cases();
            await session.SendAsync(ConnectionProtocol.Push(ProtocoleCoffreGuilde.Ouvrir, ProtocoleCoffreGuilde.Ouverture(onglet, cases)));
            await session.SendAsync(ConnectionProtocol.Push(ProtocoleCoffreGuilde.Onglets, ProtocoleCoffreGuilde.ListeOnglets(OngletsDe(guilde.Id, ouverts, langue))));
            await session.SendAsync(ConnectionProtocol.Push(Op.Iwb, ProtocoleCoffreGuilde.Contenu(contenu)));
            await AnnoncerQuiRegardeAsync(session, guilde.Id, vientDEntrer: !dejaOuvert);
            Console.WriteLine($"[Coffre de guilde] {session.State.CharacterName} ({(dejaOuvert ? "change d'onglet" : "ouvre")}) « {guilde.Name} » onglet {onglet} : {contenu.Count} case(s) sur {cases}.");
            return "";
        }

        internal static bool AttendFermetureBanque(GameSession session)
            => EtatModules.SiPresent<AttenteFermetureBanque>(session) != null && !Banque.Banque.EstOuverte(session);

        internal static async Task FermerOuOuvrirApresBanqueAsync(GameSession session)
        {
            var attente = EtatModules.SiPresent<AttenteFermetureBanque>(session);
            if (attente == null)
            {
                // Étape D1b-233 (rejeu avec le jeu, 28/11) : en fermant la banque, le jeu envoie DEUX kla, à
                // une trentaine de millisecondes. Le premier ouvre le coffre ; le second le refermait aussitôt,
                // et le dépôt suivant ne trouvait plus de coffre. Un seul kla dans la foulée est ignoré.
                if (EtatModules.SiPresent<EtatCoffre>(session) is { OuvertApresBanque: > 0 } ouvert)
                {
                    long depuis = Environment.TickCount64 - ouvert.OuvertApresBanque;
                    ouvert.OuvertApresBanque = 0;
                    if (depuis < ReglagesCoffreGuilde.ApresBanqueMs()) return;
                }
                await FermerAsync(session);
                return;
            }
            EtatModules.Retirer<AttenteFermetureBanque>(session);
            if (!attente.ValidePour(session) || !session.IsInWorld || Banque.Banque.EstOuverte(session)
                || GuildStore.GuildOf(session.CharacterId)?.Id != attente.Guilde) return;
            using var contexte = SessionContext.Push(session);
            string texte = await OuvrirAsync(session, attente.Onglet, auCoffreDeLaBanque: true);
            if (!string.IsNullOrEmpty(texte))
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
            else if (EtatModules.SiPresent<EtatCoffre>(session) is { } ouvert)
                ouvert.OuvertApresBanque = Environment.TickCount64;
        }

        /// <summary>Les onglets ouverts de la guilde, avec le nom et l'icône qu'elle a choisis.</summary>
        /// <remarks>
        /// Étape D1b-73 : seulement les onglets que le niveau de la guilde a ouverts, plus ceux fermés qui
        /// gardent des objets (on peut encore les retirer). Un onglet fermé n'accepte rien : sa liste de
        /// types est réduite à un type qui n'existe pas, pour que le jeu grise aussi le transfert.
        /// </remarks>
        public static List<ProtocoleCoffreGuilde.InfoOnglet> OngletsDe(long guilde, int ouverts, string? langue = null)
        {
            var noms = Stock.Onglets(guilde);
            var liste = new List<ProtocoleCoffreGuilde.InfoOnglet>();
            int dernier = 0, fin = Math.Min(ouverts, DroitsCoffre.NombreOnglets);
            for (int o = 1; o <= fin; o++)
                if (NiveauxCoffre.Ouvert(guilde, o) || Stock.Cases(guilde, o) > 0) dernier = o;
            // Étape D1b-122 : une suite sans trou. Le menu « Déplacer l'objet vers » cherche l'onglet courant
            // par sa place (GuildChestStorageUI.IsTransferTabDisabled : liste[courant - 1]) : avec les
            // onglets 1 et 3 seuls il sortait de la liste et restait vide.
            for (int o = 1; o <= dernier; o++)
            {
                bool ouvert = NiveauxCoffre.Ouvert(guilde, o);
                noms.TryGetValue(o, out var n);
                string nom = n != null && !string.IsNullOrEmpty(n.Nom) ? n.Nom : ProtocoleCoffreGuilde.NomParDefaut(o, langue);
                int picto = n != null && n.Picto > 0 ? n.Picto : ProtocoleCoffreGuilde.PictoParDefaut;
                IReadOnlyList<int>? types = !ouvert ? new[] { TypeAucun } : n?.Types;
                liste.Add(new ProtocoleCoffreGuilde.InfoOnglet(o, nom, picto, types));
            }
            return liste;
        }

        /// <summary>Un type d'objet qui n'existe pas (onglet fermé : rien n'y entre).</summary>
        internal const int TypeAucun = int.MaxValue;

        /// <summary>Les types acceptés par un onglet (vide : tous).</summary>
        private static IReadOnlyList<int> TypesDe(long guilde, int onglet)
            => Stock.Onglets(guilde).TryGetValue(onglet, out var n) ? n.Types : Array.Empty<int>();

        /// <summary>kla : le coffre se ferme.</summary>
        public static async Task FermerAsync(GameSession session)
        {
            long guilde = EtatModules.SiPresent<EtatCoffre>(session)?.Guilde ?? 0;
            EtatModules.Retirer<EtatCoffre>(session);
            await session.SendAsync(ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildShopClosed()));
            await NeRegardePlusAsync(session, guilde);
        }

        // ─── Qui regarde, et qui n'en a plus le droit (étape D1b-122) ───────────────────────────

        private static List<GameSession> OntLeCoffreOuvert(long guilde, GameSession? sauf)
            => SessionsEnJeu().Where(s => !ReferenceEquals(s, sauf)
                && EtatModules.SiPresent<EtatCoffre>(s) is { } e && e.Guilde == guilde).Distinct().ToList();

        /// <summary>
        /// « Qui regarde le coffre » (<c>GuildChestStorageUI.OnListenersOfChest</c>) : la liste entière à
        /// celui qui ouvre ou change d'onglet, son nom aux autres quand il arrive.
        /// </summary>
        private static async Task AnnoncerQuiRegardeAsync(GameSession session, long guilde, bool vientDEntrer)
        {
            var autres = OntLeCoffreOuvert(guilde, session);
            string nom = session.State.CharacterName ?? "";
            var noms = autres.Select(s => s.State.CharacterName ?? "").Append(nom).Where(n => n.Length > 0).Distinct().ToList();
            await session.SendAsync(ConnectionProtocol.Push(GuildProtocol.ChestWatchers, GuildProtocol.BuildChestWatchers(noms)));
            if (!vientDEntrer || nom.Length == 0) return;
            byte[] arrive = ConnectionProtocol.Push(GuildProtocol.ChestWatcherCame, GuildProtocol.BuildChestWatcher(nom));
            foreach (var s in autres)
            {
                try { await s.SendAsync(arrive); }
                catch (Exception ex) { Console.WriteLine($"[Coffre de guilde] « Qui regarde » non envoyé : {ex.Message}"); }
            }
        }

        internal static async Task NeRegardePlusAsync(GameSession session, long guilde)
        {
            string nom = session.State.CharacterName ?? "";
            if (guilde <= 0 || nom.Length == 0) return;
            byte[] parti = ConnectionProtocol.Push(GuildProtocol.ChestWatcherLeft, GuildProtocol.BuildChestWatcher(nom));
            foreach (var s in OntLeCoffreOuvert(guilde, session))
            {
                try { await s.SendAsync(parti); }
                catch (Exception ex) { Console.WriteLine($"[Coffre de guilde] « Ne regarde plus » non envoyé : {ex.Message}"); }
            }
        }

        /// <summary>Parti ou exclu : son coffre se ferme, sans attendre son geste suivant.</summary>
        internal static async Task MembrePartiAsync(GameSession session, long guilde)
        {
            if (EtatModules.SiPresent<EtatCoffre>(session)?.Guilde == guilde) await FermerAsync(session);
        }

        /// <summary>Son rang a changé, coffre ouvert : l'onglet qu'il ne peut plus consulter se ferme.</summary>
        internal static async Task DroitsChangesAsync(GameSession session, long guilde)
        {
            var etat = EtatModules.SiPresent<EtatCoffre>(session);
            if (etat == null || etat.Guilde != guilde) return;
            if (!AccesDe(guilde, session.CharacterId).Consulter(etat.Onglet)) await FermerAsync(session);
        }

        /// <summary>
        /// Les lignes de l'onglet « Coffre » du journal de guilde : les dernières (réglage), des onglets
        /// que ce membre consulte, avec le nom seulement s'il a « Afficher le nom dans les transactions ».
        /// </summary>
        internal static List<GuildProtocol.ChestLogLine> JournalPour(long guilde, long personnage)
        {
            try
            {
                var acces = AccesDe(guilde, personnage);
                var lignes = new List<GuildProtocol.ChestLogLine>();
                foreach (var l in Stock.Journal(guilde, ReglagesCoffreGuilde.LignesDuJournal()))
                {
                    if (!acces.Consulter(l.Onglet) && !(l.Vers > 0 && acces.Consulter(l.Vers))) continue;
                    bool nomme = acces.NomDansLeJournal || l.Personnage == personnage;
                    int geste = l.Vers > 0 ? GuildProtocol.ChestTransfer : l.Depot ? GuildProtocol.ChestDeposit : GuildProtocol.ChestWithdraw;
                    lignes.Add(new GuildProtocol.ChestLogLine(l.Id, l.Quand.ToUnixTimeMilliseconds(), geste,
                        nomme ? l.Personnage : 0, nomme ? l.Nom : "", l.Gid, l.Quantite,
                        l.Vers > 0 || !l.Depot ? l.Onglet : 0,
                        l.Vers > 0 ? l.Vers : l.Depot ? l.Onglet : 0));
                }
                return lignes;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Coffre de guilde] Journal illisible : {ex.Message}");
                return new List<GuildProtocol.ChestLogLine>();
            }
        }

        // ─── Objets ─────────────────────────────────────────────────────────────────────────────

        private static Transaction TxDepot(GameSession s, StockCoffreGuilde.ObjetCoffre o, int quantite)
            => new(GenreTransaction.Coffre, new Partie(s.AccountId, s.CharacterId), null,
                   new[] { new ObjetTransfere(o.Uid, o.Gid, quantite, o.Effets) });

        private static Transaction TxRetrait(GameSession s, StockCoffreGuilde.ObjetCoffre o, int quantite)
            => new(GenreTransaction.Coffre, new Partie(0, 0), new Partie(s.AccountId, s.CharacterId),
                   new[] { new ObjetTransfere(o.Uid, o.Gid, quantite, o.Effets) });

        /// <summary>kcr pendant que le coffre est ouvert : le sens se lit à l'endroit où est l'objet.</summary>
        public static async Task DeplacerAsync(GameSession session, byte[] payload)
        {
            byte[]? kcr = ConnectionProtocol.ReadPayload(payload, Op.Kcr);
            var etat = EtatModules.SiPresent<EtatCoffre>(session);
            if (kcr == null || etat == null || etat.Guilde <= 0) return;
            long brut = Banque.Champs.Var(kcr, 1);
            long uid = Banque.Champs.Var(kcr, 2);
            int quantite = brut < 0 || brut > int.MaxValue ? 0 : (int)brut;
            if (uid == 0) return;
            string texte = await DeplacerAsync(session, etat, uid, quantite);
            if (!string.IsNullOrEmpty(texte))
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }

        /// <summary>Déposer ou retirer ; rend le texte d'un refus ("" si fait).</summary>
        internal static async Task<string> DeplacerAsync(GameSession session, EtatCoffre etat, long uid, int quantite)
        {
            string? langue = session.State.Language;
            long guilde = etat.Guilde, perso = session.CharacterId;
            int onglet = etat.Onglet;
            string nom = session.State.CharacterName ?? "";

            // Toujours membre de cette guilde ? (exclu ou parti pendant que la fenêtre est ouverte)
            if (GuildeDe(perso) != guilde)
            {
                await FermerAsync(session);
                return Texte(langue, "sans_guilde");
            }
            var acces = AccesDe(guilde, perso);
            var dansLeCoffre = Stock.Objet(guilde, uid);

            if (dansLeCoffre != null)
            {
                if (dansLeCoffre.Onglet != onglet) return "";
                if (!acces.Retirer(onglet))
                {
                    Console.WriteLine($"[Coffre de guilde] {nom} : retrait refusé (onglet {onglet}, rang {Rang(perso)} sans le droit).");
                    return Texte(langue, "pas_le_droit_de_retirer");
                }
                int bouge = quantite <= 0 || quantite >= dansLeCoffre.Quantite ? dansLeCoffre.Quantite : quantite;
                var v = GardeTransactions.Verifier(TxRetrait(session, dansLeCoffre, bouge), langue);
                if (!v.Permis) return v.Texte ?? "";

                // Suite de D1b-99 : la part retirée rejoint la pile identique du sac (réglage objets.regrouper_piles) ;
                // une pile qui grandit part en ivj (son total), une ligne neuve en iua (RegroupementPiles.Suivre).
                var (m, refus, sac) = Stock.Retirer(guilde, onglet, perso, nom, uid, quantite, regrouper: true);
                if (!m.Fait || sac == null) return refus == StockCoffreGuilde.Refus.Absent ? Texte(langue, "deja_pris") : "";
                await session.SendAsync(Objets.RegroupementPiles.Suivre(sac, dansLeCoffre.Gid, m.Quantite, dansLeCoffre.Effets));
                var reste = Stock.Objet(guilde, uid);
                byte[] pourLeCoffre = reste != null ? ProtocoleCoffreGuilde.ArriveDansLeCoffre(reste) : ProtocoleCoffreGuilde.QuitteLeCoffre(uid);
                await session.SendAsync(pourLeCoffre);
                await PrevenirLesAutresAsync(session, guilde, onglet, pourLeCoffre);
                GardeTransactions.Conclure(TxRetrait(session, dansLeCoffre, m.Quantite));
                Console.WriteLine($"[Coffre de guilde] {nom} retire {dansLeCoffre.Gid}×{m.Quantite} (uid {uid}) de l'onglet {onglet} → sac {m.Arrive}{(sac.Regroupe ? $" (pile de {sac.Total})" : "")}.");
            }
            else
            {
                var dansLeSac = Stock.DansLeSac(perso, uid);
                if (dansLeSac == null)
                {
                    Console.WriteLine($"[Coffre de guilde] {nom} : {uid} n'est ni dans le coffre ni dans le sac (porté ?).");
                    return "";
                }
                if (!acces.Deposer(onglet))
                {
                    Console.WriteLine($"[Coffre de guilde] {nom} : dépôt refusé (onglet {onglet}, rang {Rang(perso)} sans le droit).");
                    return Texte(langue, "pas_le_droit_de_deposer");
                }
                if (!NiveauxCoffre.Ouvert(guilde, onglet))
                    return Texte(langue, "onglet_verrouille", NiveauxCoffre.Requis(onglet));
                if (!TypesObjets.Accepte(TypesDe(guilde, onglet), dansLeSac.Gid))
                    return Texte(langue, "type_refuse");
                int bouge = quantite <= 0 || quantite > dansLeSac.Quantite ? dansLeSac.Quantite : quantite;
                var v = GardeTransactions.Verifier(TxDepot(session, dansLeSac, bouge), langue);
                if (!v.Permis) return v.Texte ?? "";

                var (m, refus) = Stock.Deposer(guilde, onglet, perso, nom, uid, quantite, ReglagesCoffreGuilde.Cases());
                if (!m.Fait) return refus == StockCoffreGuilde.Refus.Plein ? Texte(langue, "plein") : "";
                Equipment.Remove(uid, m.Quantite);
                var depose = Stock.Objet(guilde, m.Arrive)!;
                byte[] pourLeCoffre = ProtocoleCoffreGuilde.ArriveDansLeCoffre(depose);
                await session.SendAsync(pourLeCoffre);
                var reste = Stock.DansLeSac(perso, uid);
                // Le reste de la pile du sac : ivj (la quantité totale). iua l'ajouterait à ce que le jeu
                // affiche déjà (vu en jeu : 37 blés, 10 déposés, le sac en montrait 64).
                await session.SendAsync(reste != null
                    ? ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(uid, reste.Quantite))
                    : ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
                await PrevenirLesAutresAsync(session, guilde, onglet, pourLeCoffre);
                GardeTransactions.Conclure(TxDepot(session, depose with { Quantite = m.Quantite }, m.Quantite));
                Console.WriteLine($"[Coffre de guilde] {nom} dépose {dansLeSac.Gid}×{m.Quantite} (uid {uid}) dans l'onglet {onglet} → {m.Arrive}{(m.Fusionne ? " (pile déjà là)" : "")}.");
            }

            try
            {
                await session.SendAsync(ConnectionProtocol.Push(Op.Iun,
                    ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(session.State))));
            }
            catch (Exception ex) { Console.WriteLine($"[Coffre de guilde] Pods non envoyés : {ex.Message}"); }
            return "";
        }

        /// <summary>
        /// Déplace un objet d'un onglet à un autre (le retirer de l'un et le déposer dans l'autre :
        /// il faut ces deux droits). Rend le texte d'un refus ("" si fait).
        /// </summary>
        public static async Task<string> TransfererAsync(GameSession session, long uid, int quantite, int vers)
        {
            var etat = EtatModules.SiPresent<EtatCoffre>(session);
            string? langue = session.State.Language;
            if (etat == null || etat.Guilde <= 0) return "";
            if (vers < 1 || vers > ReglagesCoffreGuilde.Onglets()) return "";
            var o = Stock.Objet(etat.Guilde, uid);
            if (o == null) return Texte(langue, "deja_pris");
            var acces = AccesDe(etat.Guilde, session.CharacterId);
            if (!acces.Retirer(o.Onglet)) return Texte(langue, "pas_le_droit_de_retirer");
            if (!acces.Deposer(vers)) return Texte(langue, "pas_le_droit_de_deposer");
            if (!NiveauxCoffre.Ouvert(etat.Guilde, vers)) return Texte(langue, "onglet_verrouille", NiveauxCoffre.Requis(vers));
            if (!TypesObjets.Accepte(TypesDe(etat.Guilde, vers), o.Gid)) return Texte(langue, "type_refuse");
            var (m, refus) = Stock.Transferer(etat.Guilde, o.Onglet, vers, uid, quantite, ReglagesCoffreGuilde.Cases(),
                                              session.CharacterId, session.State.CharacterName ?? "");
            if (!m.Fait) return refus == StockCoffreGuilde.Refus.Plein ? Texte(langue, "plein") : Texte(langue, "deja_pris");

            var reste = Stock.Objet(etat.Guilde, uid);
            byte[] depart = reste != null && reste.Onglet == o.Onglet ? ProtocoleCoffreGuilde.ArriveDansLeCoffre(reste) : ProtocoleCoffreGuilde.QuitteLeCoffre(uid);
            byte[] arrivee = ProtocoleCoffreGuilde.ArriveDansLeCoffre(Stock.Objet(etat.Guilde, m.Arrive)!);
            if (etat.Onglet == o.Onglet) await session.SendAsync(depart);
            if (etat.Onglet == vers) await session.SendAsync(arrivee);
            await PrevenirLesAutresAsync(session, etat.Guilde, o.Onglet, depart);
            await PrevenirLesAutresAsync(session, etat.Guilde, vers, arrivee);
            Console.WriteLine($"[Coffre de guilde] {session.State.CharacterName} déplace {o.Gid}×{m.Quantite} de l'onglet {o.Onglet} à l'onglet {vers}.");
            return "";
        }

        /// <summary>kgy : « Déplacer l'objet vers › Coffre : … » (f1 uid, f2 onglet d'arrivée, f3 quantité).</summary>
        public static async Task DeplacerEntreOngletsAsync(GameSession session, byte[] payload)
        {
            byte[]? kgy = ConnectionProtocol.ReadPayload(payload, ProtocoleCoffreGuilde.DeplacerEntreOnglets);
            if (kgy == null) return;
            long uid = Banque.Champs.Var(kgy, 1);
            long vers = Banque.Champs.Var(kgy, 2);
            long brut = Banque.Champs.Var(kgy, 3);
            if (uid <= 0 || vers < 1 || vers > DroitsCoffre.NombreOnglets) return;
            int quantite = brut <= 0 || brut > int.MaxValue ? 0 : (int)brut;
            string texte = await TransfererAsync(session, uid, quantite, (int)vers);
            if (!string.IsNullOrEmpty(texte))
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }

        /// <summary>
        /// jlp : renommer un onglet, changer son icône et les types d'objets qu'il accepte (fenêtre du
        /// clic droit sur l'onglet ; droit « gérer le coffre » du rang, le meneur l'a toujours). Les
        /// membres qui ont le coffre ouvert reçoivent la liste des onglets à jour. Rend le texte d'un
        /// refus ("" si fait).
        /// </summary>
        public static async Task<string> ModifierOngletAsync(GameSession session, ProtocoleCoffreGuilde.Modification m)
        {
            string? langue = session.State.Language;
            var etat = EtatModules.SiPresent<EtatCoffre>(session);
            if (etat == null || etat.Guilde <= 0) return "";
            if (GuildeDe(session.CharacterId) != etat.Guilde) { await FermerAsync(session); return Texte(langue, "sans_guilde"); }
            if (m.Onglet < 1 || m.Onglet > ReglagesCoffreGuilde.Onglets()) return "";
            if (!AccesDe(etat.Guilde, session.CharacterId).Gerer)
            {
                Console.WriteLine($"[Coffre de guilde] {session.State.CharacterName} : modification de l'onglet {m.Onglet} refusée (rang {Rang(session.CharacterId)}).");
                return Texte(langue, "pas_le_droit_de_gerer");
            }
            string nom = (m.Nom ?? "").Trim();
            if (nom.Length > ReglagesCoffreGuilde.NomMax() || nom.Any(char.IsControl)) return Texte(langue, "nom_refuse");
            var tous = TypesObjets.Tous();
            var types = m.Types.Where(t => t > 0 && t != TypeAucun).Distinct().ToList();
            // Tous les types cochés = aucune limite (la ligne garde une liste vide).
            if (tous.Count > 0 && tous.All(types.Contains)) types.Clear();
            Stock.NommerOnglet(etat.Guilde, m.Onglet, nom, m.Picto, types);

            foreach (var s in SessionsEnJeu().Where(x => ReferenceEquals(x, session)
                         || EtatModules.SiPresent<EtatCoffre>(x) is { } e && e.Guilde == etat.Guilde).Append(session).Distinct().ToList())
            {
                try
                {
                    await s.SendAsync(ConnectionProtocol.Push(ProtocoleCoffreGuilde.Onglets,
                        ProtocoleCoffreGuilde.ListeOnglets(OngletsDe(etat.Guilde, ReglagesCoffreGuilde.Onglets(), s.State.Language))));
                }
                catch (Exception ex) { Console.WriteLine($"[Coffre de guilde] Onglets non renvoyés : {ex.Message}"); }
            }
            Console.WriteLine($"[Coffre de guilde] {session.State.CharacterName} modifie l'onglet {m.Onglet} : « {nom} », icône {m.Picto}, {(types.Count == 0 ? "tous les types" : types.Count + " type(s)")}.");
            // Étape D1b-98 : la phrase « onglet_renomme » était définie mais jamais envoyée.
            await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(TexteModifie(langue, m.Onglet, nom))));
            return "";
        }

        /// <summary>
        /// La phrase de confirmation d'un onglet modifié, avec son numéro (« Onglet 1 du coffre modifié. », attendu
        /// de la fiche de D1b-73) ; le nom reste dans le titre de l'onglet. <paramref name="nom"/> est gardé pour le texte
        /// du fichier qui voudrait l'écrire ({1}).
        /// </summary>
        internal static string TexteModifie(string? langue, int onglet, string nom)
            => Texte(langue, "onglet_renomme", onglet, nom.Trim());

        /// <summary>La mise à jour en direct : les autres membres qui regardent ce même onglet.</summary>
        internal static async Task PrevenirLesAutresAsync(GameSession moi, long guilde, int onglet, byte[] trame)
        {
            foreach (var s in Regardent(guilde, onglet, moi))
            {
                try { await s.SendAsync(trame); }
                catch (Exception ex) { Console.WriteLine($"[Coffre de guilde] Mise à jour en direct ratée : {ex.Message}"); }
            }
        }

        /// <summary>Les sessions (autres que <paramref name="sauf"/>) qui ont ce coffre ouvert sur cet onglet.</summary>
        internal static Func<IEnumerable<GameSession>> SessionsEnJeu { get; set; } = () => SessionRegistry.InWorld();

        internal static IEnumerable<GameSession> Regardent(long guilde, int onglet, GameSession? sauf)
            => SessionsEnJeu().Where(s => !ReferenceEquals(s, sauf)
                && EtatModules.SiPresent<EtatCoffre>(s) is { } e && e.Guilde == guilde && e.Onglet == onglet).ToList();

        // ─── Textes ─────────────────────────────────────────────────────────────────────────────

        /// <summary>Une phrase du coffre (fichier <c>datos/textes_coffre_guilde.json</c>, étape D1b-73).</summary>
        internal static string Texte(string? langue, string cle, params object[] valeurs) => TextesCoffreGuilde.Get(langue, cle, valeurs);
    }
}
