using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>La fenêtre de récolte ouverte de cette connexion.</summary>
    internal sealed class EtatRecolte
    {
        public long Percepteur { get; set; }
    }

    /// <summary>
    /// Les percepteurs en jeu (étape D1b-18) : poser, montrer sur la carte, parler, récolter.
    ///
    /// <list type="bullet">
    /// <item><b>Poser</b> : double clic sur une potion de percepteur (<c>iuu</c>), ou <c>.percepteur poser</c>.
    /// La potion est consommée, le percepteur apparaît sur la case du joueur, pour toute la carte.</item>
    /// <item><b>Montrer</b> : à l'arrivée sur une carte, juste après la liste des acteurs
    /// (accroche <see cref="Accroches.CarteAffichee"/>).</item>
    /// <item><b>Parler</b> (clic droit, « Parler ») : <c>iov</c> sur son id. Qui peut récolter ouvre sa
    /// fenêtre ; les autres lisent à qui il est et ce qu'il porte.</item>
    /// <item><b>Récolter</b> : la fenêtre de stockage (objets et kamas du percepteur) ; on prend ce qu'on
    /// veut, et en fermant la fenêtre le reste arrive dans le sac et le percepteur s'en va (rien ne se
    /// perd). <c>.percepteur recolter</c> fait tout d'un coup, sans fenêtre.</item>
    /// </list>
    /// </summary>
    public static class ServicePercepteurs
    {
        // ─── Les sous-zones ─────────────────────────────────────────────────────────────────────

        private sealed record InfoSousZone(int Niveau, bool Donjon);

        private static readonly ConcurrentDictionary<int, InfoSousZone> SousZones = new();

        /// <summary>Le niveau d'une sous-zone (le percepteur s'y bat à ce niveau, D1b-19).</summary>
        internal static int NiveauSousZone(int id) => SousZone(id).Niveau;

        private static InfoSousZone SousZone(int id)
            => SousZones.GetOrAdd(id, i =>
            {
                try
                {
                    using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                    c.Open();
                    using var q = c.CreateCommand();
                    q.CommandText = "SELECT Data FROM SubAreaTemplates WHERE Id = $i;";
                    q.Parameters.AddWithValue("$i", i);
                    if (q.ExecuteScalar() is not string json) return new InfoSousZone(0, true);
                    using var doc = JsonDocument.Parse(json);
                    var r = doc.RootElement;
                    int niveau = r.TryGetProperty("level", out var l) ? l.GetInt32() : 0;
                    int donjon = r.TryGetProperty("dungeonId", out var d) ? d.GetInt32() : -1;
                    return new InfoSousZone(niveau, donjon > 0);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Percepteurs] Sous-zone {i} illisible : {ex.Message}");
                    return new InfoSousZone(0, true);
                }
            });

        // ─── Poser ──────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Pose un percepteur sur la case du joueur. <paramref name="potionUid"/> : la potion utilisée
        /// (double clic), 0 = la plus petite du sac qui convient. <paramref name="sansPotion"/> : le staff.
        /// </summary>
        public static async Task<string> PoserAsync(GameSession s, long potionUid = 0, bool sansPotion = false)
        {
            var guilde = GuildStore.GuildOf(s.CharacterId);
            // D1b-221 : le nombre de percepteurs suit le niveau de la guilde (boosts).
            var r = guilde == null ? ReglagesPercepteurs.Actuelles() : BoostsPercepteurs.PourNiveau(Math.Max(1, guilde.Level));
            if (sansPotion) r = r with { PotionObligatoire = false, RangsPose = new HashSet<int>(Enumerable.Range(0, 100)) };
            string langue = s.State.Language;
            long carte = s.State.MapId;
            int sousZone = DatabaseManager.SubAreaOfMap(carte);
            var info = SousZone(sousZone);

            var sac = GameState.GetInventoryCopy().Where(i => i.Position == Equipment.Bag && RegleDePose.EstUnePotion(i.ItemId)).ToList();
            int choisie = potionUid == 0 ? 0 : sac.FirstOrDefault(i => i.Uid == potionUid)?.ItemId ?? 0;
            if (potionUid != 0 && choisie == 0)
                return RegleDePose.Texte(MotifRefusPose.SansPotion, langue, r, info.Niveau);
            var demande = new DemandePose
            {
                Guilde = guilde?.Id ?? 0,
                Rang = guilde == null ? 0 : GuildStore.RankOf(s.CharacterId),
                Carte = carte,
                SousZone = sousZone,
                NiveauSousZone = info.Niveau,
                LieuInterdit = info.Donjon || DungeonManager.IsRoom(carte) || Merkasako.IsHavenBag(carte) || Dreams.IsDreamMap(carte),
                EnCombat = s.State.IsInFight,
                PotionsDuSac = sac.Select(i => i.ItemId).Distinct().ToList(),
                PotionChoisie = choisie,
                PercepteursDeLaGuilde = guilde == null ? 0 : MagasinPercepteurs.DeLaGuilde(guilde.Id).Count,
                PercepteurSurLaCarte = MagasinPercepteurs.SurCarte(carte) != null,
                PercepteurDansLaSousZone = MagasinPercepteurs.DansSousZone(sousZone) != null,
            };
            var (motif, potion) = RegleDePose.Verifier(demande, r);
            if (motif != MotifRefusPose.Aucun)
            {
                Console.WriteLine($"[Percepteurs] {s.State.CharacterName} ne pose pas sur {carte} (sous-zone {sousZone}, niveau {info.Niveau}) : {motif}.");
                return RegleDePose.Texte(motif, langue, r, info.Niveau);
            }

            // Relecture D1b-192 (E4) : limites relues, potion prise et percepteur inséré dans une seule transaction ;
            // le sac en mémoire et le jeu ne l'apprennent qu'une fois la base validée.
            long prise = potion == 0 ? 0 : sac.Where(i => i.ItemId == potion).OrderBy(i => i.Uid == potionUid ? 0 : 1).First().Uid;
            var (prenom, nom) = RegleDePose.TirerNom(Random.Shared);
            var (pose, refus) = MagasinPercepteurs.PoserSousLimites(
                new Percepteur(0, guilde!.Id, carte, sousZone, s.State.CellId, s.State.Orientation,
                    prenom, nom, s.CharacterId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 0, 0),
                r, prise == 0 ? null : (s.CharacterId, prise));
            if (pose == null)
            {
                Console.WriteLine($"[Percepteurs] {s.State.CharacterName} ne pose pas sur {carte} (sous-zone {sousZone}) : {refus}, relu en base.");
                return RegleDePose.Texte(refus, langue, r, info.Niveau);
            }
            if (prise != 0) await AnnoncerPotionPriseAsync(s, prise);
            await SessionRegistry.BroadcastToMapAsync(carte, ProtocolePercepteurs.Apparait(pose, guilde));
            Console.WriteLine($"[Percepteurs] {s.State.CharacterName} (guilde {guilde.Name}) pose le percepteur {pose.Id} sur {carte}, case {pose.Case}, sous-zone {sousZone} (niveau {info.Niveau}), potion {potion}.");
            ActivityJournal.Current.Write("percepteur.pose", s.AccountId, s.CharacterId, new { percepteur = pose.Id, guilde = guilde.Id, carte, sousZone, potion });
            string zone = DatabaseManager.GetSubAreaName(sousZone, langue);
            return langue switch
            {
                "en" => $"Tax collector placed in {zone} for {guilde.Name} ({MagasinPercepteurs.DeLaGuilde(guilde.Id).Count}/{r.MaxParGuilde}).",
                "es" => $"Recaudador puesto en {zone} para {guilde.Name} ({MagasinPercepteurs.DeLaGuilde(guilde.Id).Count}/{r.MaxParGuilde}).",
                _ => $"Percepteur posé à {zone} pour {guilde.Name} ({MagasinPercepteurs.DeLaGuilde(guilde.Id).Count}/{r.MaxParGuilde}).",
            };
        }

        /// <summary>La potion est déjà prise en base avec la pose : le sac en mémoire et le jeu suivent.</summary>
        private static async Task AnnoncerPotionPriseAsync(GameSession s, long uid)
        {
            bool entier = Equipment.ByUid(uid) is not { Quantity: > 1 };
            Equipment.Remove(uid, 1);
            GameState.SetInventory(DatabaseManager.LoadInventory(s.CharacterId));
            await s.SendAsync(PotionPrise(uid, entier ? 0 : HavenBagStore.FromInventory(s.CharacterId, uid)?.Quantity ?? 0));
            await s.SendAsync(ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(s.State))));
        }

        /// <summary>La pile de potions après la pose : son reste en <c>ivj</c>, ou <c>ium</c> si c'était la dernière.
        /// Avant (D1b-99, chasse aux iua) : le reste en <c>iua</c>, que le jeu ajoutait à la case (3 − 1 montrait 5).</summary>
        internal static byte[] PotionPrise(long uid, int reste) => Objets.PilesAffichees.Total(uid, reste);

        /// <summary>iuu { f3: uid } : l'objet double-cliqué est-il une potion de percepteur du sac ?</summary>
        internal static long PotionUtilisee(byte[] payload)
        {
            byte[]? iuu = ConnectionProtocol.ReadPayload(payload, "iuu");
            if (iuu == null) return 0;
            long uid = 0;
            foreach (var f in ProtoMessage.Parse(iuu).Fields)
                if (f.FieldNumber == 3 && f.WireType == 0) uid = f.VarIntValue;
            var item = uid == 0 ? null : Equipment.ByUid(uid);
            return item is { Position: Equipment.Bag, Quantity: > 0 } && RegleDePose.EstUnePotion(item.Template) ? uid : 0;
        }

        // ─── Montrer ────────────────────────────────────────────────────────────────────────────

        /// <summary>Le joueur vient d'avoir la liste des acteurs de sa carte : le percepteur qui s'y trouve.</summary>
        internal static async Task SurCarteAfficheeAsync(GameSession s, long carte)
        {
            var p = MagasinPercepteurs.SurCarte(carte);
            if (p == null || s.State.IsInFight) return;
            await s.SendAsync(ProtocolePercepteurs.Apparait(p, GuildeDe(p)));
        }

        private static GuildStore.Guild? GuildeDe(Percepteur p)
        {
            try { return GuildStore.AllGuilds().FirstOrDefault(g => g.Id == p.Guilde); }
            catch { return null; }
        }

        // ─── Parler ─────────────────────────────────────────────────────────────────────────────

        /// <summary>iov { f2: carte, f3: id } sur un percepteur ?</summary>
        internal static Percepteur? Clique(byte[] payload)
        {
            byte[]? iov = ConnectionProtocol.ReadPayload(payload, Op.Iov);
            if (iov == null) return null;
            long carte = 0, id = 0;
            foreach (var f in ProtoMessage.Parse(iov).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 2) carte = f.VarIntValue;
                else if (f.FieldNumber == 3) id = f.VarIntValue;
            }
            long n = Percepteur.IdDepuisCarte(id);
            var p = n == 0 ? null : MagasinPercepteurs.ParId(n);
            return p != null && (carte == 0 || p.Carte == carte) ? p : null;
        }

        internal static async Task ParlerAsync(GameSession s, byte[] payload)
        {
            var p = Clique(payload);
            if (p == null) return;
            long action = 0;
            byte[]? iov = ConnectionProtocol.ReadPayload(payload, Op.Iov);
            if (iov != null)
                foreach (var f in ProtoMessage.Parse(iov).Fields)
                    if (f.FieldNumber == 1 && f.WireType == 0) action = f.VarIntValue;
            Console.WriteLine($"[Percepteurs] {s.State.CharacterName} clique le percepteur {p.Id} (action {action}).");

            var guilde = GuildStore.GuildOf(s.CharacterId);
            var r = ReglagesPercepteurs.Actuelles();
            bool peut = guilde != null && RegleDePose.PeutRecolter(p, guilde.Id, GuildStore.RankOf(s.CharacterId), s.CharacterId, r);
            // Attaqué, il ne se récolte pas (D1b-19) : on ne sauve pas son butin en le vidant.
            if (peut && AttaquesPercepteurs.EnAttaque(p.Id))
            {
                await DireAsync(s, TexteAttaque(s.State.Language));
                return;
            }
            if (peut && s.State.MapId == p.Carte)
            {
                await OuvrirAsync(s, p);
                return;
            }
            await DireAsync(s, Description(p, s.State.Language, peut));
        }

        internal static string Description(Percepteur p, string? langue, bool peutRecolter)
        {
            var g = GuildeDe(p);
            var objets = MagasinPercepteurs.Objets(p.Id);
            int n = objets.Values.Sum();
            string nom = g?.Name ?? "?";
            return langue switch
            {
                "en" => $"Tax collector of the guild {nom}: {n} item(s), {p.Kamas} kamas.",
                "es" => $"Recaudador del gremio {nom}: {n} objeto(s), {p.Kamas} kamas.",
                _ => $"Percepteur de la guilde {nom} : {n} objet(s), {p.Kamas} kamas." + (peutRecolter ? " Récoltez-le sur sa carte." : ""),
            };
        }

        // ─── Récolter ───────────────────────────────────────────────────────────────────────────

        internal static bool FenetreOuverte(GameSession s) => EtatModules.SiPresent<EtatRecolte>(s)?.Percepteur > 0;

        private static int GenreFenetre() => (int)ReglagesPercepteurs.Entier(ReglagesPercepteurs.GenreFenetre, ReglagesPercepteurs.GenrePercepteur);

        internal static async Task OuvrirAsync(GameSession s, Percepteur p, int? genre = null)
        {
            if (Echange.Echanges.EnCours(s) || Banque.Banque.EstOuverte(s)) return;
            EtatModules.De<EtatRecolte>(s).Percepteur = p.Id;
            var objets = MagasinPercepteurs.Objets(p.Id);
            int g = genre ?? GenreFenetre();
            await s.SendAsync(ProtocolePercepteurs.FenetreOuverte(g));
            await s.SendAsync(ProtocolePercepteurs.Contenu(objets, p.Kamas));
            Console.WriteLine($"[Percepteurs] {s.State.CharacterName} ouvre le percepteur {p.Id} (fenêtre {g}) : {objets.Count} sorte(s) d'objets, {p.Kamas} kamas.");
        }

        private static Transaction Tx(GameSession s, Percepteur p, IReadOnlyDictionary<int, int> objets, long kamas)
            => new(GenreTransaction.Coffre, new Partie(0, 0), new Partie(s.AccountId, s.CharacterId),
                   objets.Select(kv => new ObjetTransfere(ProtocolePercepteurs.UidDe(kv.Key), kv.Key, kv.Value, "[]")).ToList(), kamas);

        /// <summary>kcr pendant la récolte : une pile part du percepteur vers le sac.</summary>
        internal static async Task PrendreObjetAsync(GameSession s, byte[] payload)
        {
            var p = Ouvert(s);
            byte[]? kcr = ConnectionProtocol.ReadPayload(payload, Op.Kcr);
            if (p == null || kcr == null) return;
            long brut = Banque.Champs.Var(kcr, 1);
            int gid = ProtocolePercepteurs.GidDe(Banque.Champs.Var(kcr, 2));
            var objets = MagasinPercepteurs.Objets(p.Id);
            if (gid == 0 || !objets.TryGetValue(gid, out int a))
            {
                Console.WriteLine($"[Percepteurs] kcr hors du percepteur {p.Id} (uid {Banque.Champs.Var(kcr, 2)}) : on ne dépose rien dans un percepteur.");
                return;
            }
            int quantite = brut <= 0 || brut > a ? a : (int)brut;
            var part = new Dictionary<int, int> { [gid] = quantite };
            var v = GardeTransactions.Verifier(Tx(s, p, part, 0), s.State.Language);
            if (!v.Permis) { await GardeTransactions.DireAuJoueurAsync(s.Stream!, v); return; }
            if (!MagasinPercepteurs.Prendre(p.Id, gid, quantite, 0)) return;
            await DonnerAsync(s, part, 0);
            await s.SendAsync(quantite >= a
                ? ConnectionProtocol.Push(Op.Itc, ConnectionProtocol.BuildItemGone(ProtocolePercepteurs.UidDe(gid)))
                : ConnectionProtocol.Push(Op.Itd, ConnectionProtocol.BuildItemArrived(1, new HavenBagStore.StoredItem
                  { Uid = ProtocolePercepteurs.UidDe(gid), Gid = gid, Quantity = a - quantite, Effects = "[]" })));
            GardeTransactions.Conclure(Tx(s, p, part, 0));
        }

        /// <summary>kee pendant la récolte : des kamas partent du percepteur (le montant négatif est un retrait).</summary>
        internal static async Task PrendreKamasAsync(GameSession s, byte[] payload)
        {
            var p = Ouvert(s);
            byte[]? kee = ConnectionProtocol.ReadPayload(payload, Op.Kee);
            if (p == null || kee == null) return;
            long montant = Math.Min(Math.Abs(Banque.Champs.Var(kee, 1)), p.Kamas);
            if (montant <= 0) return;
            if (!MagasinPercepteurs.Prendre(p.Id, 0, 0, montant)) return;
            await DonnerAsync(s, new Dictionary<int, int>(), montant);
            await s.SendAsync(ConnectionProtocol.Push(Banque.ProtocoleBanque.KamasBanque, Banque.ProtocoleBanque.Kamas(p.Kamas - montant)));
            GardeTransactions.Conclure(Tx(s, p, new Dictionary<int, int>(), montant));
        }

        /// <summary>kla : la fenêtre se ferme ; le reste arrive dans le sac et le percepteur s'en va.</summary>
        internal static async Task FermerAsync(GameSession s)
        {
            var p = Ouvert(s);
            EtatModules.Retirer<EtatRecolte>(s);
            await s.SendAsync(ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildShopClosed()));
            if (p == null) return;
            string texte = await RecolterAsync(s, p);
            await DireAsync(s, texte);
        }

        /// <summary>
        /// Étape D1b-106 : le serveur ferme la récolte (le joueur a changé de carte) et le dit au jeu,
        /// sans rien récolter : le percepteur garde ce qu'il porte. Faux si aucune récolte n'était ouverte.
        /// </summary>
        internal static async Task<bool> FermerSansRecolterAsync(GameSession s)
        {
            if (EtatModules.SiPresent<EtatRecolte>(s) == null) return false;
            EtatModules.Retirer<EtatRecolte>(s);
            await s.SendAsync(ConnectionProtocol.Push(Op.Khd, ConnectionProtocol.BuildShopClosed()));
            return true;
        }

        private static Percepteur? Ouvert(GameSession s)
        {
            long id = EtatModules.SiPresent<EtatRecolte>(s)?.Percepteur ?? 0;
            return id == 0 ? null : MagasinPercepteurs.ParId(id);
        }

        /// <summary>Tout ce que porte le percepteur arrive dans le sac, et il quitte la carte.</summary>
        internal static string TexteAttaque(string? langue) => TextesPercepteurs.Get(langue, "recolte_attaque");

        public static async Task<string> RecolterAsync(GameSession s, Percepteur p)
        {
            string langue = s.State.Language;
            if (AttaquesPercepteurs.EnAttaque(p.Id)) return TexteAttaque(langue);
            var objets = MagasinPercepteurs.Objets(p.Id);
            var v = GardeTransactions.Verifier(Tx(s, p, objets, p.Kamas), langue);
            while (!v.Permis && v.Motif == MotifRefus.ObjetLie && v.Objet != null)
            {
                objets.Remove(v.Objet.Gid);   // lié : il reste dans le percepteur et part avec lui
                v = GardeTransactions.Verifier(Tx(s, p, objets, p.Kamas), langue);
            }
            if (!v.Permis) return v.Texte;
            long kamas = p.Kamas;
            if (!MagasinPercepteurs.Retirer(p.Id)) return "";
            await DonnerAsync(s, objets, kamas);
            GardeTransactions.Conclure(Tx(s, p, objets, kamas));
            await EffacerDeLaCarteAsync(s, p);
            int n = objets.Values.Sum();
            long xpVersee = VerserXpALaGuilde(p, s.CharacterId);
            Console.WriteLine($"[Percepteurs] {s.State.CharacterName} récolte le percepteur {p.Id} : {n} objet(s) ({objets.Count} sortes), {kamas} kamas, {p.Xp} XP ({xpVersee} versée(s) à la guilde).");
            ActivityJournal.Current.Write("percepteur.recolte", s.AccountId, s.CharacterId, new { percepteur = p.Id, guilde = p.Guilde, objets = n, kamas, xp = p.Xp, xpVersee });
            return TextesPercepteurs.Get(langue, "recolte_faite", n, kamas)
                   + (xpVersee > 0 ? TextesPercepteurs.Get(langue, "recolte_xp", xpVersee) : "");
        }

        /// <summary>
        /// L'XP gardée par le percepteur (réglage <c>percepteurs.part_xp_pourcent</c>, 0 au départ) va
        /// à sa guilde quand on le récolte (D1b-74 : avant, elle était notée puis perdue). Passe par
        /// le magasin de l'XP de guilde (plafond, paliers) ; rend ce qui a été ajouté.
        /// </summary>
        internal static long VerserXpALaGuilde(Percepteur p, long recolteur)
        {
            if (p.Xp <= 0) return 0;
            try
            {
                var regles = XpGuilde.ReglagesXpGuilde.Actuelles();
                if (!regles.Actif) return 0;
                var don = XpGuilde.MagasinXpGuilde.Ajouter(p.Guilde, recolteur, p.Xp, regles);
                return don.Recu;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Percepteurs] XP du percepteur {p.Id} non versée à la guilde : {ex.Message}");
                return 0;
            }
        }

        /// <summary>
        /// Le percepteur quitte la carte. Le <c>jsd</c> ne suffit pas (le jeu n'efface pas un acteur
        /// qui n'est pas un joueur avec lui, comme un groupe de monstres : essai du 08/11) : la carte est
        /// rechargée pour ceux qui s'y trouvent, comme le fait le staff après un retrait (DP-13b).
        /// </summary>
        internal static async Task EffacerDeLaCarteAsync(GameSession? s, Percepteur p)
        {
            await SessionRegistry.BroadcastToMapAsync(p.Carte, ProtocolePercepteurs.Disparait(p));
            foreach (var autre in SessionRegistry.OnMap(p.Carte).Where(x => x.CharacterId > 0 && !x.State.IsInFight).ToList())
            {
                if (s != null && autre.CharacterId == s.CharacterId && s.Stream != null)
                {
                    await Handlers.TeleportHandler.ToMapAsync(s.Stream, p.Carte, s.State.CellId);
                    continue;
                }
                long perso = autre.CharacterId;
                int cellule = autre.State.CellId;
                _ = Task.Run(async () =>
                {
                    try { await Admin.FichesPersonnages.EnJeu.Faire(perso, new Admin.FichesPersonnages.OrdrePersonnage("deplacer") { Carte = p.Carte, Cellule = cellule }); }
                    catch (Exception ex) { Console.WriteLine($"[Percepteurs] Carte {p.Carte} pas rechargée pour {perso} : {ex.Message}"); }
                });
            }
        }

        /// <summary>Met des objets et des kamas dans le sac du joueur (base, vues, client), comme un butin.</summary>
        private static async Task DonnerAsync(GameSession s, IReadOnlyDictionary<int, int> objets, long kamas)
        {
            if (objets.Count > 0)
            {
                var arrives = DatabaseManager.AddItemsToInventory(s.CharacterId, objets);
                GameState.SetInventory(DatabaseManager.LoadInventory(s.CharacterId));
                // D1b-99 (chasse aux iua) : une pile déjà dans le sac reçoit son total en ivj (iua l'ajoutait à la case).
                foreach (var message in Objets.PilesAffichees.Suivre(arrives))
                    await s.SendAsync(message);
            }
            if (kamas > 0)
            {
                s.State.Kamas += kamas;
                await s.SendAsync(ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(s.State.Kamas)));
            }
            if (objets.Count > 0 || kamas > 0)
            {
                DatabaseManager.SaveCurrentCharacter();
                await s.SendAsync(ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(s.State))));
            }
        }

        // ─── La liste de la guilde ──────────────────────────────────────────────────────────────

        public static IEnumerable<string> Liste(long personnage, string? langue)
        {
            var guilde = GuildStore.GuildOf(personnage);
            if (guilde == null)
            {
                yield return langue == "en" ? "You have no guild." : langue == "es" ? "No tienes gremio." : "Vous n'avez pas de guilde.";
                yield break;
            }
            var r = BoostsPercepteurs.PourNiveau(Math.Max(1, guilde.Level));
            var liste = MagasinPercepteurs.DeLaGuilde(guilde.Id);
            yield return $"{guilde.Name} : {liste.Count}/{r.MaxParGuilde} percepteur(s).";
            foreach (var p in liste)
            {
                var objets = MagasinPercepteurs.Objets(p.Id);
                var pos = MapManager.GetMapInfo(p.Carte);
                string zone = DatabaseManager.GetSubAreaName(p.SousZone, langue);
                yield return $"• {zone} [{pos?.PosX},{pos?.PosY}] : {objets.Values.Sum()} objet(s), {Charge(objets)}/{r.Pods} pods, {p.Kamas} kamas." + (AttaquesPercepteurs.EnAttaque(p.Id) ? " ATTAQUÉ (.percepteur defendre)" : "");
            }
        }

        private static int Charge(IReadOnlyDictionary<int, int> objets) => CollectePercepteurs.Charge(objets, DatabaseManager.GetItemRealWeight);

        private static Task DireAsync(GameSession s, string texte)
            => string.IsNullOrEmpty(texte) ? Task.CompletedTask
               : s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
    }
}
