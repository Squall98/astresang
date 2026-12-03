using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Maisons
{
    /// <summary>Ce que la fenêtre ouverte attend (une seule à la fois par connexion).</summary>
    internal enum AttenteMaison { Rien, Achat, Vente, CodeChanger, CodeEntrer, Coffre }

    /// <summary>L'état des maisons pour une connexion (EtatModules).</summary>
    internal sealed class EtatMaison
    {
        public AttenteMaison Attente { get; set; }
        public int Instance { get; set; }
        public long Carte { get; set; }
        public int Element { get; set; }

        /// <summary>La porte par laquelle le personnage est entré (le même intérieur sert à plusieurs portes).</summary>
        public long EntreeCarte { get; set; }
        public int EntreeElement { get; set; }

        /// <summary>Le bon code vient d'être donné pour cette maison : la porte s'ouvre une fois.</summary>
        public int CodeValidePour { get; set; }
    }

    /// <summary>
    /// Les maisons (étape D1b-37) : acheter au prix des données (garde des transactions), mettre en
    /// vente, fermer par un code, ranger au coffre, partager avec sa guilde. Une maison = une porte de
    /// <see cref="Houses"/> ; ce qui change est gardé par <see cref="StockMaisons"/>. Messages :
    /// <see cref="ProtocoleMaisons"/> ; détail : <c>docs/maisons.md</c>. Le havre-sac reste le logement de base.
    ///
    /// Les compétences de la porte (lues dans les données du client, SkillsDataRoot) : 84 entrer,
    /// 97 acheter, 98 vendre, 108 modifier le prix de vente, 100 modifier le code ; celles du coffre :
    /// 104 ouvrir. Elles sont déclarées sur toutes les portes ; le serveur répond selon qui clique.
    /// </summary>
    public static class Maisons
    {
        public const int CompetenceAcheter = 97;
        public const int CompetenceVendre = 98;
        public const int CompetenceModifierPrix = 108;
        public const int CompetenceCode = 100;
        public const int CompetenceAjouterCode = 81;
        public const int CompetenceCoffre = 104;

        /// <summary>Les compétences déclarées en plus de « Entrer » sur chaque porte.</summary>
        public static readonly int[] CompetencesDeLaPorte = { CompetenceAcheter, CompetenceVendre, CompetenceCode };

        /// <summary>Droits de guilde (BitVector32 de <c>PersonalGuildHouseManagerUi.ComputeRightsAsInt</c>).</summary>
        public const int DroitPartage = 1, DroitEntrerGuilde = 8, DroitEntrerHorsGuilde = 16, DroitCoffreGuilde = 32,
                         DroitCoffreHorsGuilde = 64, DroitTeleportGuilde = 128, DroitRepos = 256;

        /// <summary>Les droits donnés par « .maison guilde » (entrer et coffre pour la guilde).</summary>
        public const int DroitsParDefaut = DroitPartage | DroitEntrerGuilde | DroitCoffreGuilde;

        // ─── Les données : modèle et prix ───────────────────────────────────────────────────────

        private static Dictionary<int, (string Nom, long Prix)>? _modeles;

        /// <summary>La clé de texte du client (<c>nameId</c>) de chaque modèle : le nom affiché vient des textes du jeu.</summary>
        private static readonly Dictionary<int, long> _clesNoms = new();

        /// <summary>Les 261 modèles du client (<c>datos\casas_3.6.10.10.json</c> : nom, prix par défaut).</summary>
        internal static IReadOnlyDictionary<int, (string Nom, long Prix)> Modeles
        {
            get
            {
                if (_modeles != null) return _modeles;
                var m = new Dictionary<int, (string, long)>();
                try
                {
                    string chemin = Astresang.Launcher.Paths.Resolve("casas_3.6.10.10.json");
                    if (System.IO.File.Exists(chemin))
                    {
                        using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                        foreach (var p in doc.RootElement.EnumerateObject())
                            if (int.TryParse(p.Name, out int id))
                            {
                                m[id] = (p.Value.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                                         p.Value.TryGetProperty("price", out var pr) ? pr.GetInt64() : 0);
                                if (p.Value.TryGetProperty("nameId", out var cle) && cle.TryGetInt64(out long c) && c > 0)
                                    _clesNoms[id] = c;
                            }
                    }
                }
                catch (Exception ex) { Console.WriteLine($"[Maisons] Modèles illisibles : {ex.Message}"); }
                return _modeles = m;
            }
            set => _modeles = new Dictionary<int, (string, long)>(value);
        }

        /// <summary>
        /// Le palier de taille d'une porte sans modèle connu (étape D1b-102, <see cref="PrixSelonTaille"/>), si le
        /// réglage le permet et que la porte en a un.
        /// </summary>
        private static bool PalierDe(Houses.Door porte, out PrixSelonTaille.Palier palier)
        {
            palier = default;
            return porte.Model == 0 && porte.Size > 0 && ReglagesMaisons.PrixSelonTaille()
                   && PrixSelonTaille.Trouver(porte.SubArea, porte.Size, out palier);
        }

        /// <summary>
        /// Le modèle de la porte (le client en a besoin pour dessiner la fenêtre) : le sien s'il est connu, sinon
        /// celui de son palier de taille (une maison de sa ville, à sa taille), sinon celui du réglage.
        /// </summary>
        public static int ModeleDe(Houses.Door porte)
        {
            if (porte.Model != 0) return porte.Model;
            return PalierDe(porte, out var p) && p.Modele > 0 ? p.Modele : ReglagesMaisons.ModeleParDefaut();
        }

        /// <summary>
        /// Le prix des données : celui de la porte (les 37 mesurées), sinon celui de son palier de taille
        /// (<c>datos\prix_maisons.json</c>), sinon celui de son modèle, sinon le réglage.
        /// </summary>
        public static long PrixDonnees(Houses.Door porte)
        {
            if (porte.Price > 0) return porte.Price;
            if (PalierDe(porte, out var p)) return p.Prix;
            return Modeles.TryGetValue(ModeleDe(porte), out var m) && m.Prix > 0 ? m.Prix : ReglagesMaisons.PrixParDefaut();
        }

        /// <summary>
        /// Le nom de la maison dans la langue donnée (celle du journal par défaut) : d'abord le texte du jeu
        /// (<c>nameId</c> du modèle, comme la fenêtre d'achat), puis le nom des données (en espagnol), puis « #élément ».
        /// Essai en jeu du 21/11 : le message d'achat disait « Casa pequeña de pueblo costero » sous une fenêtre en français.
        /// </summary>
        public static string NomDe(Houses.Door porte, string? langue = null)
        {
            _ = Modeles;
            if (_clesNoms.TryGetValue(ModeleDe(porte), out long cle))
            {
                string texte = TextesClient.Nom(cle, langue ?? Astresang.Server.Reglages.ReglagesJournal.LangueNoms());
                if (!string.IsNullOrEmpty(texte)) return texte;
            }
            if (!string.IsNullOrEmpty(porte.Name)) return porte.Name;
            return Modeles.TryGetValue(ModeleDe(porte), out var m) && !string.IsNullOrEmpty(m.Nom) ? m.Nom : "#" + porte.ElementId;
        }

        private static string NomDeLInstance(StockMaisons.Maison m)
            => Houses.TryGetDoor(m.Carte, m.Element, out var p) ? NomDe(p) : "#" + m.Instance;

        // ─── Qui a le droit ─────────────────────────────────────────────────────────────────────

        internal static long GuildeDe(long personnage)
        {
            try { return GuildStore.GuildOf(personnage)?.Id ?? 0; } catch { return 0; }
        }

        /// <summary>Peut-il passer la porte sans code ? (propriétaire, ou guilde avec le droit d'entrer)</summary>
        public static bool EntreSansCode(StockMaisons.Maison m, long compte, long guilde)
        {
            if (!m.AvecCode) return true;
            if (!m.Libre && m.Compte == compte) return true;
            if (m.Guilde > 0 && guilde == m.Guilde && (m.DroitsGuilde & DroitEntrerGuilde) != 0) return true;
            return false;
        }

        /// <summary>Peut-il ouvrir le coffre ? (propriétaire, ou guilde avec le droit du coffre)</summary>
        public static bool OuvreLeCoffre(StockMaisons.Maison m, long compte, long guilde)
        {
            if (m.Libre) return false;
            if (m.Compte == compte) return true;
            return m.Guilde > 0 && guilde == m.Guilde && (m.DroitsGuilde & DroitCoffreGuilde) != 0;
        }

        /// <summary>Un code accepté : 1 à N chiffres (la fenêtre du client n'en tape pas d'autres).</summary>
        public static bool CodeValide(string? code)
            => !string.IsNullOrEmpty(code) && code.Length <= ReglagesMaisons.TailleCode() && code.All(char.IsAsciiDigit);

        // ─── Ce que le client doit connaître avant la fenêtre (correctif du 21/11) ──────────────

        /// <summary>
        /// Les maisons de la carte, pour le champ 9 du <c>jss</c> (accroche « complément de carte ») : une
        /// par porte. Sans elles, le client ne trouve pas la maison de <c>khr</c> (<c>eqx.bbny</c>) et la
        /// fenêtre d'achat plante (<c>frx.bicn</c>, NullReference vue en jeu le 20/11).
        /// </summary>
        public static byte[]? ComplementCarte(long carte, long compte)
        {
            if (!ReglagesMaisons.EstActif()) return null;
            var portes = Houses.On(carte);
            if (portes.Count == 0) return null;
            var parElement = portes.ToDictionary(p => p.ElementId);
            var jss = Pb.New();
            foreach (var m in StockMaisons.Actuel.DeLaCarte(carte, portes.Select(p => p.ElementId).ToList()))
            {
                var porte = parElement[m.Element];
                jss.Msg(ProtocoleMaisons.ChampMaisonsDeLaCarte,
                        ProtocoleMaisons.MaisonDeLaCarte(m.Instance, ModeleDe(porte), porte.ElementId, PlaqueDeLaMaison(m, porte)));
            }
            return jss.Build();
        }

        /// <summary>La plaque d'une maison : prix des données si elle est libre, son prix si elle est en vente.</summary>
        private static Pb PlaqueDeLaMaison(StockMaisons.Maison m, Houses.Door? porte)
        {
            long prix = m.Libre ? (porte is { } p ? PrixDonnees(p) : 0) : m.Prix;
            return ProtocoleMaisons.Lnx(m.Instance, prix, m.NomProprio, m.Pseudo, m.AvecCode);
        }

        /// <summary>jaa : les maisons du compte. Sans elle, le client plante sur <c>khx</c> (<c>eqx.bbnz</c>).</summary>
        public static byte[] ListeDuCompte(long compte)
        {
            var maisons = new List<Pb>();
            foreach (var m in StockMaisons.Actuel.DuCompte(compte))
            {
                bool connue = Houses.TryGetDoor(m.Carte, m.Element, out var porte);
                var ou = MapManager.GetMapInfo(m.Carte);
                maisons.Add(ProtocoleMaisons.MaisonDuCompte(m.Instance,
                    connue ? ModeleDe(porte) : ReglagesMaisons.ModeleParDefaut(),
                    m.Carte, ou?.PosX ?? 0, ou?.PosY ?? 0, ou?.SubAreaId ?? 0, PlaqueDeLaMaison(m, connue ? porte : (Houses.Door?)null)));
            }
            return ProtocoleMaisons.ListeDuCompteDe(maisons);
        }

        /// <summary>khr : f2 est le n° de maison reçu dans le jss (ici le même nombre que l'instance), jamais le modèle.</summary>
        internal static byte[] Dialogue(StockMaisons.Maison m, bool vendre, long prix)
            => ProtocoleMaisons.Ouvrir(!vendre && !m.Libre, m.Instance, m.Instance, vendre, prix);

        /// <summary>khx : même n° de maison, cherché par le client dans la liste du compte (jaa).</summary>
        internal static byte[] Resultat(int instance, bool occasion, bool achetee, long prix, bool enVente)
            => ProtocoleMaisons.Resultat(occasion, instance, achetee, prix, enVente, instance);

        public static Task EnvoyerListeAsync(GameSession s)
            => s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.ListeDuCompte, ListeDuCompte(s.AccountId)));

        /// <summary>jjs : les maisons partagées avec cette guilde, pour l'onglet Maisons de la fenêtre de guilde (D1b-221).</summary>
        public static byte[] ListeDeLaGuilde(long guilde)
        {
            var maisons = new List<Pb>();
            foreach (var m in StockMaisons.Actuel.DeLaGuilde(guilde))
            {
                bool connue = Houses.TryGetDoor(m.Carte, m.Element, out var porte);
                var ou = MapManager.GetMapInfo(m.Carte);
                maisons.Add(ProtocoleMaisons.MaisonDeLaGuilde(m.Instance,
                    connue ? ModeleDe(porte) : ReglagesMaisons.ModeleParDefaut(),
                    m.Carte, ou?.PosX ?? 0, ou?.PosY ?? 0, ou?.SubAreaId ?? 0, m.DroitsGuilde,
                    PlaqueDeLaMaison(m, connue ? porte : (Houses.Door?)null)));
            }
            return ProtocoleMaisons.ListeDeLaGuildeDe(maisons);
        }

        /// <summary>L'onglet Maisons de ce joueur (sa guilde ; liste vide sans guilde).</summary>
        public static Task EnvoyerMaisonsDeGuildeAsync(GameSession s)
        {
            long guilde = GuildeDe(s.CharacterId);
            return s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.ListeDeLaGuilde, ListeDeLaGuilde(guilde)));
        }

        /// <summary>L'onglet Maisons de tous les membres connectés de ces guildes (un partage a changé).</summary>
        public static async Task PrevenirLesGuildesAsync(params long[] guildes)
        {
            foreach (long g in guildes.Where(g => g > 0).Distinct())
            {
                byte[] jjs = ConnectionProtocol.Push(ProtocoleMaisons.ListeDeLaGuilde, ListeDeLaGuilde(g));
                foreach (var autre in SessionRegistry.InWorld().Where(x => x.CharacterId > 0 && GuildeDe(x.CharacterId) == g).ToList())
                {
                    try { await autre.SendAsync(jjs); }
                    catch (Exception ex) { Console.WriteLine($"[Maisons] Onglet de guilde non envoyé à {autre.CharacterId} : {ex.Message}"); }
                }
            }
        }

        // ─── La porte ───────────────────────────────────────────────────────────────────────────

        private static Task DireAsync(GameSession s, string cle, params object[] v)
            => s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(TextesMaisons.Get(s.State.Language, cle, v))));

        private static EtatMaison Etat(GameSession s) => EtatModules.De<EtatMaison>(s);

        /// <summary>Une compétence de la porte autre que « Entrer ».</summary>
        public static async Task CompetencePorteAsync(GameSession s, Houses.Door porte, int competence)
        {
            if (!ReglagesMaisons.EstActif()) { await DireAsync(s, "inactif"); return; }
            var stock = StockMaisons.Actuel;
            var m = stock.Obtenir(porte.MapId, porte.ElementId);
            var etat = Etat(s);
            switch (competence)
            {
                case CompetenceAcheter:
                {
                    if (!m.Libre && m.Compte == s.AccountId) { await DireAsync(s, "deja_a_vous"); return; }
                    long prix = m.Libre ? PrixDonnees(porte) : m.Prix;
                    if (prix <= 0) { await DireAsync(s, "pas_a_vendre"); return; }
                    Ouvrir(etat, AttenteMaison.Achat, m);
                    // khr f2 = le n° de maison que le client a reçu dans le jss de la carte (pas le modèle).
                    await EnvoyerListeAsync(s);
                    await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.Dialogue, Dialogue(m, false, prix)));
                    Console.WriteLine($"[Maisons] {s.State.CharacterName} regarde l'achat de la maison {m.Instance} ({prix} kamas).");
                    return;
                }
                case CompetenceVendre:
                case CompetenceModifierPrix:
                {
                    if (m.Libre || m.Compte != s.AccountId) { await DireAsync(s, "pas_proprietaire"); return; }
                    Ouvrir(etat, AttenteMaison.Vente, m);
                    await EnvoyerListeAsync(s);
                    await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.Dialogue, Dialogue(m, true, m.Prix)));
                    return;
                }
                case CompetenceCode:
                case CompetenceAjouterCode:
                {
                    if (m.Libre || m.Compte != s.AccountId) { await DireAsync(s, "pas_proprietaire"); return; }
                    Ouvrir(etat, AttenteMaison.CodeChanger, m);
                    await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.FenetreCode, ProtocoleMaisons.Code(ProtocoleMaisons.CodeChanger, ReglagesMaisons.TailleCode())));
                    return;
                }
                default:
                    Console.WriteLine($"[Maisons] Compétence {competence} de la porte {porte.ElementId} non gérée.");
                    return;
            }
        }

        private static void Ouvrir(EtatMaison etat, AttenteMaison attente, StockMaisons.Maison m)
        {
            etat.Attente = attente;
            etat.Instance = m.Instance;
            etat.Carte = m.Carte;
            etat.Element = m.Element;
        }

        /// <summary>
        /// Avant d'entrer : vrai si la porte s'ouvre. Fermée par un code : la fenêtre du code s'ouvre et
        /// la porte attend le bon code (<see cref="CodeAsync"/>).
        /// </summary>
        public static async Task<bool> PeutEntrerAsync(GameSession s, Houses.Door porte)
        {
            if (!ReglagesMaisons.EstActif()) return true;
            StockMaisons.Maison m;
            try { m = StockMaisons.Actuel.Obtenir(porte.MapId, porte.ElementId); }
            catch (Exception ex) { Console.WriteLine($"[Maisons] Porte {porte.ElementId} : {ex.Message}"); return true; }
            var etat = Etat(s);
            if (etat.CodeValidePour == m.Instance) { etat.CodeValidePour = 0; return true; }
            if (EntreSansCode(m, s.AccountId, GuildeDe(s.CharacterId))) return true;
            Ouvrir(etat, AttenteMaison.CodeEntrer, m);
            await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.FenetreCode, ProtocoleMaisons.Code(ProtocoleMaisons.CodeEntrer, ReglagesMaisons.TailleCode())));
            return false;
        }

        /// <summary>Il est entré par cette porte : l'intérieur est celui de cette maison.</summary>
        public static void NoterEntree(GameSession s, Houses.Door porte)
        {
            var etat = Etat(s);
            etat.EntreeCarte = porte.MapId;
            etat.EntreeElement = porte.ElementId;
        }

        /// <summary>La maison dont il occupe l'intérieur (par la porte d'entrée, sinon le chemin du retour des données).</summary>
        public static StockMaisons.Maison? MaisonDeLInterieur(GameSession s)
        {
            long ici = s.State.MapId;
            if (!Houses.IsInterior(ici)) return null;
            var etat = EtatModules.SiPresent<EtatMaison>(s);
            if (etat != null && etat.EntreeCarte != 0 && Houses.TryGetDoor(etat.EntreeCarte, etat.EntreeElement, out var porte)
                && porte.InteriorMapId == ici)
                return StockMaisons.Actuel.Obtenir(porte.MapId, porte.ElementId);
            // Revenu dans l'intérieur sans passer par la porte (reconnexion, redémarrage du serveur : essai en jeu
            // du 21/11) : la maison du compte dont la porte mène ici, avant la porte de retour (qui peut être celle d'un autre).
            foreach (var sienne in StockMaisons.Actuel.DuCompte(s.AccountId))
                if (Houses.TryGetDoor(sienne.Carte, sienne.Element, out var p) && p.InteriorMapId == ici)
                    return sienne;
            return Houses.TryGetWayBack(ici, out var retour) ? StockMaisons.Actuel.Obtenir(retour.MapId, retour.ElementId) : null;
        }

        // ─── La fenêtre d'achat et de vente ─────────────────────────────────────────────────────

        public static bool DialogueOuvert(GameSession s)
            => EtatModules.SiPresent<EtatMaison>(s)?.Attente is AttenteMaison.Achat or AttenteMaison.Vente
                                                              or AttenteMaison.CodeChanger or AttenteMaison.CodeEntrer;

        /// <summary>izv : le client demande la plaque de la maison regardée ; izr l'ouvre.</summary>
        public static async Task PlaqueAsync(GameSession s, byte[] payload)
        {
            var etat = EtatModules.SiPresent<EtatMaison>(s);
            byte[]? izv = ConnectionProtocol.ReadPayload(payload, ProtocoleMaisons.DemandePlaque);
            int instance = izv == null ? 0 : (int)Banque.Champs.Var(izv, 1);
            if (instance == 0 && etat != null) instance = etat.Instance;
            var m = StockMaisons.Actuel.ParInstance(instance);
            if (m == null) { Console.WriteLine($"[Maisons] Plaque demandée pour une maison inconnue ({instance})."); return; }
            long prix = m.Libre
                ? (Houses.TryGetDoor(m.Carte, m.Element, out var porte) ? PrixDonnees(porte) : 0)
                : m.Prix;
            await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.Plaque,
                ProtocoleMaisons.PlaqueDe(m.Instance, prix, m.NomProprio, m.Pseudo, m.AvecCode)));
            // izv n'arrive que si le client a trouvé la maison (frx.bicn) : c'est la preuve que la fenêtre s'ouvre.
            Console.WriteLine($"[Maisons] Plaque de la maison {m.Instance} envoyée à {s.State.CharacterName} (fenêtre d'achat ou de vente).");
        }

        /// <summary>jal : « Acheter », avec le prix que le joueur a vu.</summary>
        public static async Task AcheterAsync(GameSession s, byte[] payload)
        {
            var etat = EtatModules.SiPresent<EtatMaison>(s);
            byte[]? jal = ConnectionProtocol.ReadPayload(payload, ProtocoleMaisons.Acheter);
            if (jal == null || etat is not { Attente: AttenteMaison.Achat }) return;
            long prixVu = Banque.Champs.Var(jal, 1);
            etat.Attente = AttenteMaison.Rien;
            if (!Houses.TryGetDoor(etat.Carte, etat.Element, out var porte)) return;

            var stock = StockMaisons.Actuel;
            var avant = stock.ParInstance(etat.Instance);
            if (avant == null) return;
            var vers = avant.Libre ? null : new Partie(avant.Compte, avant.Personnage);
            var v = GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange, new Partie(s.AccountId, s.CharacterId), vers,
                                                               Array.Empty<ObjetTransfere>(), prixVu), s.State.Language);
            if (!v.Permis)
            {
                if (!string.IsNullOrEmpty(v.Texte)) await s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(v.Texte)));
                return;
            }

            string pseudo = "";
            try { pseudo = DatabaseManager.GetAccountById(s.AccountId)?.Nickname ?? ""; } catch { }
            var r = stock.Acheter(avant.Instance, s.AccountId, s.CharacterId, s.State.CharacterName, pseudo, s.State.Kamas, prixVu, PrixDonnees(porte));
            switch (r.Issue)
            {
                case StockMaisons.Achat.Fait: break;
                case StockMaisons.Achat.DejaAVous: await DireAsync(s, "deja_a_vous"); return;
                case StockMaisons.Achat.PrixChange: await DireAsync(s, "prix_change", r.Prix); return;
                case StockMaisons.Achat.PasAssez: await DireAsync(s, "pas_assez", r.Prix); return;
                default: await DireAsync(s, "pas_a_vendre"); return;
            }
            s.State.Kamas = r.KamasApres;
            await s.SendAsync(ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(r.KamasApres)));
            // jaa d'abord : khx cherche la maison dans la liste du compte, qui la contient maintenant.
            await EnvoyerListeAsync(s);
            await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.ResultatVente,
                Resultat(avant.Instance, !avant.Libre, true, r.Prix, false)));
            await DireAsync(s, "achetee", NomDe(porte, s.State.Language), r.Prix);
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Echange, new Partie(s.AccountId, s.CharacterId), vers,
                                                       Array.Empty<ObjetTransfere>(), r.Prix));
            Console.WriteLine($"[Maisons] {s.State.CharacterName} (compte {s.AccountId}) achète la maison {avant.Instance} pour {r.Prix} kamas" +
                              (avant.Libre ? "." : $" au compte {avant.Compte} ({r.ObjetsRendus} objet(s) du coffre rendus à sa banque)."));
            if (!avant.Libre) await PrevenirVendeurAsync(avant.Compte, NomDe(porte), r.Prix);
            if (avant.Guilde > 0) await PrevenirLesGuildesAsync(avant.Guilde);   // D1b-221 : le partage est remis à zéro
        }

        private static async Task PrevenirVendeurAsync(long compte, string nom, long prix)
        {
            try
            {
                foreach (var autre in SessionRegistry.InWorld().Where(x => x.AccountId == compte))
                {
                    await EnvoyerListeAsync(autre);
                    await DireAsync(autre, "vendue", nom, prix);
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Maisons] Vendeur non prévenu : {ex.Message}"); }
        }

        /// <summary>jan : mettre en vente à un prix, ou retirer de la vente.</summary>
        public static async Task VendreAsync(GameSession s, byte[] payload)
        {
            byte[]? jan = ConnectionProtocol.ReadPayload(payload, ProtocoleMaisons.Vendre);
            if (jan == null) return;
            long prix = Banque.Champs.Var(jan, 1);
            int instance = (int)Banque.Champs.Var(jan, 2);
            bool enVente = Banque.Champs.Var(jan, 3) != 0;
            var etat = EtatModules.SiPresent<EtatMaison>(s);
            if (etat != null && etat.Attente == AttenteMaison.Vente) etat.Attente = AttenteMaison.Rien;
            if (instance == 0 && etat != null) instance = etat.Instance;

            var m = StockMaisons.Actuel.ParInstance(instance);
            if (m == null || m.Libre || m.Compte != s.AccountId) { await DireAsync(s, "pas_proprietaire"); return; }
            if (enVente && (prix <= 0 || prix > ReglagesMaisons.PrixMax())) { await DireAsync(s, "prix_refuse", ReglagesMaisons.PrixMax()); return; }
            StockMaisons.Actuel.MettreEnVente(instance, s.AccountId, enVente ? prix : 0);
            await EnvoyerListeAsync(s);
            await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.ResultatVente,
                Resultat(instance, false, false, enVente ? prix : 0, enVente)));
            if (enVente) await DireAsync(s, "en_vente", prix); else await DireAsync(s, "vente_retiree");
            Console.WriteLine($"[Maisons] Compte {s.AccountId} : maison {instance} {(enVente ? $"en vente à {prix} kamas" : "retirée de la vente")}.");
        }

        /// <summary>kla pendant la fenêtre d'achat ou de vente : elle se ferme.</summary>
        public static Task FermerDialogueAsync(GameSession s)
        {
            var etat = EtatModules.SiPresent<EtatMaison>(s);
            if (etat != null) etat.Attente = AttenteMaison.Rien;
            return s.SendAsync(ConnectionProtocol.Push(Op.Kld, ConnectionProtocol.BuildDialogClosed()));
        }

        // ─── Le code ────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// izq (changer) ou khv (entrer) : le code tapé. Le sens vient de ce que la fenêtre attendait, pas
        /// du message (les deux se lisent pareil) ; sans fenêtre, izq dans sa propre maison change son code.
        /// </summary>
        public static async Task CodeAsync(GameSession s, NetworkStream? flux, string? code, bool changer)
        {
            var etat = Etat(s);
            var attente = etat.Attente;
            if (attente is not (AttenteMaison.CodeChanger or AttenteMaison.CodeEntrer))
            {
                if (!changer) return;
                var ici = MaisonDeLInterieur(s);
                if (ici == null) return;
                Ouvrir(etat, AttenteMaison.CodeChanger, ici);
                attente = AttenteMaison.CodeChanger;
            }
            etat.Attente = AttenteMaison.Rien;
            var stock = StockMaisons.Actuel;
            var m = stock.ParInstance(etat.Instance);
            if (m == null) return;

            if (attente == AttenteMaison.CodeChanger)
            {
                if (m.Libre || m.Compte != s.AccountId) { await DireAsync(s, "pas_proprietaire"); return; }
                code = (code ?? "").Trim();
                if (code.Length > 0 && !CodeValide(code)) { await DireAsync(s, "code_invalide", ReglagesMaisons.TailleCode()); return; }
                if (!stock.ChangerCode(m.Instance, s.AccountId, code))
                {
                    await DireAsync(s, "pas_proprietaire");
                    return;
                }
                await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.ResultatCode, ProtocoleMaisons.ReponseCode(ProtocoleMaisons.CodeBon)));
                await DireAsync(s, code.Length == 0 ? "code_enleve" : "code_change");
                Console.WriteLine($"[Maisons] Compte {s.AccountId} : code de la maison {m.Instance} {(code.Length == 0 ? "enlevé" : "changé")}.");
                return;
            }

            bool bon = stock.VerifierCode(m, code);
            await s.SendAsync(ConnectionProtocol.Push(ProtocoleMaisons.ResultatCode,
                ProtocoleMaisons.ReponseCode(bon ? ProtocoleMaisons.CodeBon : ProtocoleMaisons.CodeFaux)));
            Console.WriteLine($"[Maisons] {s.State.CharacterName} : code {(bon ? "bon" : "faux")} pour la maison {m.Instance}.");
            if (!bon) { await DireAsync(s, "code_faux"); return; }
            etat.CodeValidePour = m.Instance;
            if (flux != null && s.State.MapId == m.Carte)
                await Handlers.HouseHandler.EnterAsync(flux, m.Element, Houses.EnterSkill);
        }

        // ─── Les droits de guilde ───────────────────────────────────────────────────────────────

        /// <summary>jao : partager la maison avec sa guilde (droits du client), ou arrêter.</summary>
        public static async Task DroitsGuildeAsync(GameSession s, byte[] payload)
        {
            byte[]? jao = ConnectionProtocol.ReadPayload(payload, ProtocoleMaisons.DroitsGuilde);
            if (jao == null) return;
            bool partager = Banque.Champs.Var(jao, 1) != 0;
            int instance = (int)Banque.Champs.Var(jao, 3);
            int droits = (int)Banque.Champs.Var(jao, 4);
            await PartagerAsync(s, instance, partager, droits);
        }

        public static async Task PartagerAsync(GameSession s, int instance, bool partager, int droits)
        {
            var m = StockMaisons.Actuel.ParInstance(instance);
            if (m == null || m.Libre || m.Compte != s.AccountId) { await DireAsync(s, "pas_proprietaire"); return; }
            long guilde = partager ? GuildeDe(s.CharacterId) : 0;
            if (partager && guilde == 0) { await DireAsync(s, "sans_guilde"); return; }
            long avant = StockMaisons.Actuel.ParInstance(instance)?.Guilde ?? 0;
            StockMaisons.Actuel.PartagerAvecGuilde(instance, s.AccountId, guilde, droits | DroitPartage);
            await PrevenirLesGuildesAsync(avant, guilde);   // D1b-221 : l'onglet Maisons des deux guildes
            await DireAsync(s, partager ? "guilde_partagee" : "guilde_retiree");
            Console.WriteLine($"[Maisons] Compte {s.AccountId} : maison {instance} {(partager ? $"partagée avec la guilde {guilde} (droits {droits})" : "plus partagée")}.");
        }

        // ─── Le coffre ──────────────────────────────────────────────────────────────────────────

        public static bool CoffreOuvert(GameSession s)
            => EtatModules.SiPresent<EtatMaison>(s)?.Attente == AttenteMaison.Coffre;

        /// <summary>« Ouvrir » sur le coffre de l'intérieur : la fenêtre du coffre (comme la banque).</summary>
        public static async Task OuvrirCoffreAsync(GameSession s)
        {
            if (!ReglagesMaisons.EstActif()) { await DireAsync(s, "inactif"); return; }
            var m = MaisonDeLInterieur(s);
            if (m == null) return;
            if (m.Libre) { await DireAsync(s, "coffre_libre"); return; }
            if (!OuvreLeCoffre(m, s.AccountId, GuildeDe(s.CharacterId))) { await DireAsync(s, "coffre_refuse"); return; }
            Ouvrir(Etat(s), AttenteMaison.Coffre, m);
            var contenu = StockMaisons.Actuel.Coffre(m.Instance);
            await s.SendAsync(ConnectionProtocol.Push(Op.Kci, ProtocoleMaisons.CoffreOuvert(ReglagesMaisons.CasesCoffre())));
            await s.SendAsync(ConnectionProtocol.Push(Op.Iwb, ConnectionProtocol.BuildStorageContent(contenu.Select(Stocke))));
            Console.WriteLine($"[Maisons] {s.State.CharacterName} ouvre le coffre de la maison {m.Instance} ({contenu.Count} objet(s)).");
        }

        public static Task FermerCoffreAsync(GameSession s)
        {
            var etat = EtatModules.SiPresent<EtatMaison>(s);
            if (etat != null) etat.Attente = AttenteMaison.Rien;
            return s.SendAsync(ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildShopClosed()));
        }

        /// <summary>kcr pendant que le coffre est ouvert : le sens se lit à l'endroit où est l'objet.</summary>
        public static async Task DeplacerAsync(GameSession s, byte[] payload)
        {
            byte[]? kcr = ConnectionProtocol.ReadPayload(payload, Op.Kcr);
            var etat = EtatModules.SiPresent<EtatMaison>(s);
            if (kcr == null || etat is not { Attente: AttenteMaison.Coffre }) return;
            long brut = Banque.Champs.Var(kcr, 1);
            long uid = Banque.Champs.Var(kcr, 2);
            int quantite = brut < 0 || brut > int.MaxValue ? 0 : (int)brut;
            if (uid == 0) return;

            var m = StockMaisons.Actuel.ParInstance(etat.Instance);
            if (m == null || !OuvreLeCoffre(m, s.AccountId, GuildeDe(s.CharacterId))) { await FermerCoffreAsync(s); return; }
            var stock = StockMaisons.Actuel;
            var dedans = stock.DansLeCoffre(m.Instance, uid);
            var proprio = new Partie(m.Compte, m.Personnage);
            if (dedans != null)
            {
                int bouge = quantite <= 0 || quantite >= dedans.Quantite ? dedans.Quantite : quantite;
                // Retirer du coffre d'un autre (guilde) : l'objet change de compte.
                if (m.Compte != s.AccountId)
                {
                    var vr = GardeTransactions.Verifier(Tx(proprio, new Partie(s.AccountId, s.CharacterId), dedans with { Quantite = bouge }), s.State.Language);
                    if (!vr.Permis) { await RefusAsync(s, vr); return; }
                }
                // Suite de D1b-99 : la part retirée rejoint la pile identique du sac (réglage objets.regrouper_piles) ;
                // une pile qui grandit part en ivj (son total), une ligne neuve en iua (RegroupementPiles.Suivre).
                var sac = stock.Retirer(m.Instance, s.CharacterId, uid, quantite, regrouper: true);
                if (sac == null) return;
                long arrive = sac.Uid;
                var recu = dedans with { Uid = arrive, Quantite = bouge };
                await s.SendAsync(Objets.RegroupementPiles.Suivre(sac, dedans.Gid, bouge, dedans.Effets));
                var reste = arrive == uid ? null : stock.DansLeCoffre(m.Instance, uid);
                await s.SendAsync(reste != null
                    ? ConnectionProtocol.Push(Op.Itd, ConnectionProtocol.BuildItemArrived(1, Stocke(reste)))
                    : ConnectionProtocol.Push(Op.Itc, ConnectionProtocol.BuildItemGone(uid)));
                if (m.Compte != s.AccountId) GardeTransactions.Conclure(Tx(proprio, new Partie(s.AccountId, s.CharacterId), recu));
                Console.WriteLine($"[Maisons] {s.State.CharacterName} retire {uid} du coffre {m.Instance} → sac {arrive}{(sac.Regroupe ? $" (pile de {sac.Total})" : "")}.");
            }
            else
            {
                var sac = stock.DansLeSac(s.CharacterId, uid);
                if (sac == null) return;
                int bouge = quantite <= 0 || quantite > sac.Quantite ? sac.Quantite : quantite;
                var v = GardeTransactions.Verifier(Tx(new Partie(s.AccountId, s.CharacterId), m.Compte == s.AccountId ? null : proprio, sac with { Quantite = bouge }), s.State.Language);
                if (!v.Permis) { await RefusAsync(s, v); return; }
                long depose = stock.Deposer(m.Instance, s.CharacterId, uid, quantite);
                if (depose == 0) return;
                Equipment.Remove(uid, bouge);
                var arrivee = stock.DansLeCoffre(m.Instance, depose)!;
                await s.SendAsync(ConnectionProtocol.Push(Op.Itd, ConnectionProtocol.BuildItemArrived(1, Stocke(arrivee))));
                var resteSac = depose == uid ? null : stock.DansLeSac(s.CharacterId, uid);
                await s.SendAsync(resteSac != null
                    ? ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(uid, resteSac.Quantite))
                    : ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
                GardeTransactions.Conclure(Tx(new Partie(s.AccountId, s.CharacterId), m.Compte == s.AccountId ? null : proprio, arrivee));
                Console.WriteLine($"[Maisons] {s.State.CharacterName} dépose {uid} ({bouge}) au coffre {m.Instance} → {depose}.");
            }
            await s.SendAsync(ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max(s.State))));
        }

        private static Transaction Tx(Partie de, Partie? vers, StockMaisons.ObjetCoffre o)
            => new(GenreTransaction.Coffre, de, vers, new[] { new ObjetTransfere(o.Uid, o.Gid, o.Quantite, o.Effets) });

        private static Task RefusAsync(GameSession s, VerdictGarde v)
            => string.IsNullOrEmpty(v.Texte) ? Task.CompletedTask : s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(v.Texte)));

        private static HavenBagStore.StoredItem Stocke(StockMaisons.ObjetCoffre o)
            => new() { Uid = o.Uid, Gid = o.Gid, Quantity = o.Quantite, Effects = o.Effets };

        // ─── Pour la commande ───────────────────────────────────────────────────────────────────

        public static IEnumerable<string> Lignes(GameSession s)
        {
            string l = s.State.Language;
            foreach (var m in StockMaisons.Actuel.DuCompte(s.AccountId))
                yield return TextesMaisons.Get(l, "ligne", m.Instance, NomDeLInstance(m), m.Carte,
                    m.EnVente ? TextesMaisons.Get(l, "ligne_en_vente", m.Prix) : TextesMaisons.Get(l, "ligne_pas_en_vente"),
                    m.AvecCode ? TextesMaisons.Get(l, "ligne_code") : "",
                    m.Guilde > 0 ? TextesMaisons.Get(l, "ligne_guilde") : "");
        }
    }

    /// <summary>Les réglages des maisons (étape D1b-37), dans le panel.</summary>
    internal sealed class ReglagesMaisons : IDeclareReglages
    {
        public const string Module = "Maisons";
        public const string Actif = "maisons.actif";
        public const string Modele = "maisons.modele_par_defaut";
        public const string Prix = "maisons.prix_par_defaut";
        public const string Max = "maisons.prix_max";
        public const string Taille = "maisons.taille_code";
        public const string Cases = "maisons.cases_coffre";
        public const string SelonTaille = "maisons.prix_selon_taille";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module, "Les maisons s'achètent, se vendent, se ferment par un code et ont un coffre (non : on entre et on sort seulement ; rien n'est perdu).", true);
            yield return Reglage.Nombre(Modele, Module, "Modèle de maison (n° des données du jeu) pour les portes dont ni le modèle ni la taille ne sont connus (ou prix selon la taille coupé) : il donne le nom, les pièces et le prix de la fenêtre d'achat (263 : petite maison, 1 000 000 kamas, la moins chère).", 263, 1, 100_000);
            yield return Reglage.OuiNon(SelonTaille, Module, "Les portes dont le modèle n'est pas connu prennent le prix de leur taille dans leur ville (datos/prix_maisons.json, prix officiels du jeu) ; non : le modèle par défaut ci-dessous pour toutes.", true);
            yield return Reglage.Nombre(Prix, Module, "Prix d'achat si ni la porte ni son modèle n'en ont un.", 1_000_000, 1, 2_000_000_000);
            yield return Reglage.Nombre(Max, Module, "Prix de vente le plus haut qu'un joueur peut demander pour sa maison.", 2_000_000_000, 1, 2_000_000_000);
            yield return Reglage.Nombre(Taille, Module, "Longueur du code de la porte (la fenêtre du jeu en tape 8 au plus).", 8, 1, 8);
            yield return Reglage.Nombre(Cases, Module, "Cases du coffre de maison envoyées au jeu (mesuré sur l'officiel : 100).", 100, 1, 100_000);
        }

        private static T Lire<T>(Func<T> f, T defaut)
        {
            try { return f(); } catch { return defaut; }
        }

        internal static bool EstActif() => Lire(() => ReglagesServeur.Booleen(Actif), true);
        internal static int ModeleParDefaut() => (int)Lire(() => ReglagesServeur.Entier(Modele), 263L);
        internal static bool PrixSelonTaille() => Lire(() => ReglagesServeur.Booleen(SelonTaille), true);
        internal static long PrixParDefaut() => Lire(() => ReglagesServeur.Entier(Prix), 1_000_000L);
        internal static long PrixMax() => Lire(() => ReglagesServeur.Entier(Max), 2_000_000_000L);
        internal static int TailleCode() => (int)Math.Clamp(Lire(() => ReglagesServeur.Entier(Taille), 8L), 1, 8);
        internal static int CasesCoffre() => (int)Math.Clamp(Lire(() => ReglagesServeur.Entier(Cases), 100L), 1, 100_000);
    }
}
