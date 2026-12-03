using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>Ce qu'un joueur a d'ouvert à l'HDV, par connexion (<see cref="EtatModules"/>).</summary>
    public sealed class EtatHdv
    {
        public HotelsDeVente.Hdv? Ouvert { get; set; }
        public long Carte { get; set; }
        public int Element { get; set; }
        public bool Vente { get; set; }
        /// <summary>Le dernier objet dont ce joueur a vu les offres : elles lui sont renvoyées si son achat est refusé.</summary>
        public int ObjetRegarde { get; set; }
        public void Fermer() { Ouvert = null; Carte = 0; Element = 0; Vente = false; ObjetRegarde = 0; }
    }

    /// <summary>
    /// L'HDV (étape D1b-12) : l'ouvrir depuis son élément, changer d'onglet, lister une catégorie et
    /// les offres d'un objet. Vendre, acheter et retirer : D1b-13, qui part d'ici.
    /// </summary>
    public static class ServiceHdv
    {
        /// <summary>L'heure, en secondes Unix ; remplacée dans les tests.</summary>
        internal static Func<long> Maintenant { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        public static EtatHdv Etat(GameSession session) => EtatModules.De<EtatHdv>(session);

        public static bool EstOuvert(GameSession session) => EtatModules.SiPresent<EtatHdv>(session)?.Ouvert != null;

        public static ProtocoleHdv.Descripteur Descripteur(HotelsDeVente.Hdv hdv, int element, int niveau)
            => new(element, hdv.Id,
                   (int)ReglagesHdv.Entier(ReglagesHdv.NiveauMax, 200),
                   Places(niveau),
                   ReglagesHdv.Entier(ReglagesHdv.Taxe, 2),
                   ReglagesHdv.Entier(ReglagesHdv.TaxeModification, 1),
                   (int)ReglagesHdv.Entier(ReglagesHdv.DelaiInvendu, 672),
                   hdv.TypesObjets, HotelsDeVente.Lots);

        /// <summary>
        /// Les places de vente d'un personnage de ce niveau : tant par niveau jusqu'au 200, puis celles
        /// des niveaux Oméga (étape D1b-216 : +1 par niveau Oméga, comme l'officiel ; avant, un niveau 300
        /// comptait 600 places au lieu de 500).
        /// </summary>
        internal static int Places(int niveau)
            => (int)Math.Clamp(ReglagesHdv.Entier(ReglagesHdv.PlacesParNiveau, 2) * Managers.NiveauxOmega.NiveauDeJeu(niveau)
                               + Managers.NiveauxOmega.PlacesHdv(niveau), 1, int.MaxValue);

        /// <summary>
        /// Clic sur « Acheter » ou « Vendre » d'un HDV (iwo, compétence 97 ou 98). Vrai si c'était un HDV.
        /// </summary>
        public static async Task<bool> OuvrirAsync(NetworkStream stream, long carte, int element, int competence)
        {
            var hdv = HotelsDeVente.DeElement(carte, element);
            if (hdv == null) return false;
            if (!ReglagesHdv.EstActif())
            {
                Console.WriteLine($"[HDV] {hdv.Nom} cliqué, mais l'HDV est coupé (réglage {ReglagesHdv.Actif}).");
                return true;
            }

            var session = SessionContext.Current;
            GestesHdv.RendreInvendus(session.AccountId);
            var etat = Etat(session);
            etat.Ouvert = hdv; etat.Carte = carte; etat.Element = element;
            etat.Vente = competence == HotelsDeVente.CompetenceVendre;

            await Envoyer(stream, ConnectionProtocol.Push(Op.Iwn,
                ConnectionProtocol.BuildElementInUse(element, competence, SessionContext.State.CharacterId)));
            await EnvoyerOnglet(stream, session, etat);
            // D1b-66 : les prix moyens à jour pour la colonne « Prix moyen » de l'onglet Acheter.
            await GestesHdv.EnvoyerPrixMoyensAsync(session);
            Console.WriteLine($"[HDV] {hdv.Nom} ({hdv.Id}) ouvert sur l'onglet {(etat.Vente ? "Vendre" : "Acheter")}, " +
                              $"carte {carte}, élément {element}.");
            return true;
        }

        private static Task EnvoyerOnglet(NetworkStream stream, GameSession session, EtatHdv etat)
        {
            var d = Descripteur(etat.Ouvert!, etat.Element, GameState.CharacterLevel);
            if (!etat.Vente) return Envoyer(stream, ConnectionProtocol.Push(Op.Kdw, ProtocoleHdv.OuvrirAchat(d)));
            var mes = Lire(() => MagasinHdv.OffresDuCompte(etat.Ouvert!.Id, session.AccountId), new List<MagasinHdv.Offre>());
            return Envoyer(stream, ConnectionProtocol.Push(OuvertureVente, ProtocoleHdv.OuvrirVente(d, mes, Maintenant())));
        }

        /// <summary>Onglet Acheter (6) ou Vendre (5), vu en jeu le 04/11 : iov du jeu, l'HDV ouvert. Faux si ce n'est pas pour nous.</summary>
        public static async Task<bool> ChangerOngletAsync(NetworkStream stream, GameSession session, long action, long id)
        {
            var etat = EtatModules.SiPresent<EtatHdv>(session);
            if (etat?.Ouvert == null || id != etat.Element || (action != ActionAcheter && action != ActionVendre)) return false;
            etat.Vente = action == ActionVendre;
            await EnvoyerOnglet(stream, session, etat);
            Console.WriteLine($"[HDV] Onglet {(etat.Vente ? "Vendre" : "Acheter")} de {etat.Ouvert.Nom}.");
            return true;
        }

        /// <summary>Ouverture sur l'onglet Vendre ; absent de <c>Op</c> (hors de la zone de D1b-12).</summary>
        public const string OuvertureVente = "kby";

        public const long ActionAcheter = 6;
        public const long ActionVendre = 5;

        /// <summary>Clic sur une catégorie : les objets de ce type en vente ici (kda).</summary>
        public static async Task ListerCategorieAsync(ContexteMessage c, int type)
        {
            var etat = EtatModules.SiPresent<EtatHdv>(c.Session);
            if (etat?.Ouvert == null) { Console.WriteLine("[HDV] Catégorie demandée sans HDV ouvert."); return; }
            var gids = etat.Ouvert.TypesObjets.Contains(type)
                ? Lire(() => MagasinHdv.ObjetsEnVente(etat.Ouvert.Id, type, Maintenant()), new List<int>())
                : new List<int>();
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Kda, ProtocoleHdv.ObjetsDuType(type, gids)));
            Console.WriteLine($"[HDV] {etat.Ouvert.Nom}, type {type} : {gids.Count} objet(s) en vente.");
        }

        /// <summary>Clic sur un objet : ses offres (kbt).</summary>
        public static async Task ListerObjetAsync(ContexteMessage c, int gid)
        {
            var etat = EtatModules.SiPresent<EtatHdv>(c.Session);
            if (etat?.Ouvert == null) { Console.WriteLine("[HDV] Objet demandé sans HDV ouvert."); return; }
            etat.ObjetRegarde = gid;
            int type = Lire(() => MagasinHdv.TypeDe(gid), 0);
            var offres = etat.Ouvert.TypesObjets.Contains(type)
                ? Lire(() => MagasinHdv.OffresDe(etat.Ouvert.Id, gid, Maintenant()), new List<MagasinHdv.Offre>())
                : new List<MagasinHdv.Offre>();
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Kbt, ProtocoleHdv.OffresObjet(type, gid, offres, HotelsDeVente.Lots)));
            Console.WriteLine($"[HDV] {etat.Ouvert.Nom}, objet {gid} : {offres.Count} offre(s).");
        }

        /// <summary>Fermer l'HDV (bouton de fermeture) : khd comme le coffre et la boutique.</summary>
        public static async Task FermerAsync(NetworkStream stream, GameSession session)
        {
            var etat = EtatModules.SiPresent<EtatHdv>(session);
            string nom = etat?.Ouvert?.Nom ?? "HDV";
            etat?.Fermer();
            await Envoyer(stream, ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildStorageClosed()));
            Console.WriteLine($"[HDV] {nom} fermé.");
        }

        private static Task Envoyer(NetworkStream stream, byte[] trame) => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame);

        private static T Lire<T>(Func<T> lire, T siPanne)
        {
            try { return lire(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[HDV] Base des offres illisible : {ex.Message}");
                return siPanne;
            }
        }
    }
}
