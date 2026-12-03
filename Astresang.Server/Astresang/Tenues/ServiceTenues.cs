using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Tenues
{
    /// <summary>
    /// Les tenues de la fenêtre Cosmétique (étape D1b-05). Messages du client, lus en jeu le
    /// 08/11/2026 (client 3.6.10.11, journal des paquets non gérés) :
    ///
    ///   lwk { f1: 1, f2: icône, f4: nom, f6 { f2: couleurs } } bouton « + » : nouvelle tenue
    ///   lzd { f1: icône, f2: uuid source, f3: nom }            dupliquer une tenue
    ///   lxt { f1: nom, f3: uuid, f5: -1 }                      renommer
    ///   lyr { f2: uuid }                                       supprimer (corbeille de « Mes tenues »)
    ///   lyy { f1: uuid, f2: ? }                                porter (AppearanceHandler.SendStateAsync)
    ///   lxs { f1, f2, f3 } (vide en pratique)                  Sauvegarder : l'aspect va dans la tenue portée
    ///
    /// Lus dans le code du client (étape D1b-60, carte du client et REA, 18/11/2026) :
    ///   lyo { f2: corps }   onglet Corps    (AppearanceBodiesTab.AddBody)  → réponse lyz { f1: succès }
    ///   lwl { f1: tête }    onglet Visages  (AppearanceFacesTab.AddHead)   → réponse lye { f2: succès }
    ///   lwu { f1: attente } onglet Attentes (AppearanceIdlesTab.AddIdle)   → réponse lwn { f2: succès }
    ///   lyr { f2: uuid }    corbeille                                      → réponse lxl { f1: succès }
    /// Le client garde la valeur demandée et ne la recopie dans sa tenue qu'au succès (champs 5, 11
    /// et 8 du bloc Outfit) ; lxl retire la tuile de sa liste (celle qu'il a notée en envoyant lyr).
    /// Un champ absent = « aucun » (le client n'écrit pas -1).
    ///
    /// Réponse : le serveur répond sur le champ racine 3 (réponse, avec l'id de la requête) par
    /// <see cref="ReponseTenue"/> { f1: 1, f3: la tenue }, puis repousse la liste (lyt) entière.
    /// </summary>
    public static class ServiceTenues
    {
        public const string Creer = "lwk";
        public const string Dupliquer = "lzd";
        public const string Renommer = "lxt";
        public const string Supprimer = "lyr";
        public const string ChoisirCorps = "lyo";
        public const string ChoisirTete = "lwl";
        public const string ChoisirAttente = "lwu";

        /// <summary>Réponses aux trois choix : (message, champ du succès).</summary>
        public static readonly (string Type, int Champ) ReponseCorps = ("lyz", 1);
        public static readonly (string Type, int Champ) ReponseTete = ("lye", 2);
        public static readonly (string Type, int Champ) ReponseAttente = ("lwn", 2);

        /// <summary>Réponse à une suppression : lxl { f1: succès } (OutfitRemoveResponse).</summary>
        public const string ReponseSuppression = "lxl";

        /// <summary>Réponse qui porte une tenue : lxb { f1: succès, f2: erreur, f3: Outfit } (forme du proto).</summary>
        public const string ReponseTenue = "lxb";

        /// <summary>Lit les champs d'un message : nombres et textes, par numéro.</summary>
        internal sealed class Champs
        {
            public readonly Dictionary<int, long> Nombres = new();
            public readonly Dictionary<int, string> Textes = new();
            public string Resume = "";

            public static Champs De(byte[]? corps)
            {
                var ch = new Champs();
                if (corps == null) return ch;
                var morceaux = new List<string>();
                foreach (var f in ProtoMessage.Parse(corps).Fields)
                {
                    if (f.WireType == 0)
                    {
                        ch.Nombres[f.FieldNumber] = f.VarIntValue;
                        morceaux.Add($"f{f.FieldNumber}={f.VarIntValue}");
                    }
                    else if (f.WireType == 2)
                    {
                        string t = Encoding.UTF8.GetString(f.BytesValue);
                        bool lisible = t.Length > 0 && t.All(c => !char.IsControl(c));
                        if (lisible) ch.Textes[f.FieldNumber] = t;
                        morceaux.Add(lisible ? $"f{f.FieldNumber}=\"{t}\"" : $"f{f.FieldNumber}=<{f.BytesValue.Length} o>");
                    }
                }
                ch.Resume = string.Join(" ", morceaux);
                return ch;
            }

            public string Texte(int n) => Textes.TryGetValue(n, out var t) ? t : "";
        }

        private static DatabaseManager.DbCharacter? Personnage(ContexteMessage c)
            => c.Session.HasCharacter ? DatabaseManager.GetCharacterById(c.Session.CharacterId) : null;

        /// <summary>Répond à la requête par la tenue, puis renvoie toute la liste.</summary>
        private static async Task RepondreAsync(ContexteMessage c, DatabaseManager.DbCharacter perso, Tenue? t)
        {
            var corps = Pb.New().Var(1, t != null ? 1 : 0);
            if (t != null) corps.Bytes(3, ConnectionProtocol.StoredOutfitBody(perso, t));
            await c.EnvoyerAsync(ConnectionProtocol.Answer(ReponseTenue, corps.Build(), ConnectionProtocol.RequestId(c.Payload)));
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lyt, ConnectionProtocol.BuildOutfits(perso)));
        }

        /// <summary>
        /// Refus d'une création ou d'une duplication, avec sa raison dite au joueur. Le client lu (D1b-105,
        /// carte du client et REA) ne lit pas le champ 2 de lxb : sa fenêtre « Erreur inconnue : la tenue
        /// n'a pas été créée » est fixe, il n'a aucun code de refus « nombre maximum » à afficher. La raison
        /// part donc dans le champ 2 (texte, sans effet côté jeu) ET dans un message d'information (avertissement,
        /// lqn) que le jeu affiche à côté de la fenêtre. Le texte vient de <see cref="TextesTenues"/>.
        /// </summary>
        private static async Task RefuserAsync(ContexteMessage c, DatabaseManager.DbCharacter perso, string cle, params object[] valeurs)
        {
            string texte = TextesTenues.Get(c.Session.State.Language, cle, valeurs);
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(
                Managers.InfoMessages.Warning, Managers.InfoMessages.FreeText, texte)));
            await c.EnvoyerAsync(ConnectionProtocol.Answer(ReponseTenue, CorpsRefus(texte), ConnectionProtocol.RequestId(c.Payload)));
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lyt, ConnectionProtocol.BuildOutfits(perso)));
        }

        /// <summary>lxb d'un refus : { f1: 0, f2: la raison }.</summary>
        internal static byte[] CorpsRefus(string raison) => Pb.New().Var(1, 0).Str(2, raison).Build();

        /// <summary>« + » : une nouvelle tenue faite de l'aspect actuel.</summary>
        public static async Task CreerAsync(ContexteMessage c)
        {
            var perso = Personnage(c);
            if (perso == null) return;
            var ch = Champs.De(ConnectionProtocol.ReadPayload(c.Payload, Creer));
            Console.WriteLine($"[Tenues] Perso {perso.Id} : créer ({ch.Resume}).");

            MagasinTenues.Assurer(perso.Id, ConnectionProtocol.OutfitIdOf(perso.Id));
            if (MagasinTenues.De(perso.Id).Count >= MaximumActuel())
            {
                Console.WriteLine($"[Tenues] Perso {perso.Id} : {MaximumActuel()} tenues déjà, refusé.");
                await RefuserAsync(c, perso, TextesTenues.Maximum, MaximumActuel());
                return;
            }
            var (titre, ornement) = Wardrobe.Of(perso.Id);
            var t = MagasinTenues.Creer(perso.Id, Guid.NewGuid().ToString(), ch.Texte(4),
                                        Wardrobe.AppearanceOf(perso.Id), titre, ornement,
                                        (int)ch.Nombres.GetValueOrDefault(2));
            Console.WriteLine($"[Tenues] Perso {perso.Id} : tenue « {t.Nom} » créée ({t.Uuid}, {t.Prendes.Count} prende(s)).");
            await RepondreAsync(c, perso, t);
        }

        /// <summary>Le nombre de tenues permis par personnage (réglage tenues.maximum, borné de 1 à 50).</summary>
        internal static int MaximumActuel()
        {
            long v = MagasinTenues.Maximum;
            try { v = Reglages.ReglagesServeur.Entier(ReglagesTenues.Maximum); } catch { }
            return Borner(v);
        }

        internal static int Borner(long v) => (int)Math.Clamp(v, 1, MagasinTenues.Maximum);

        /// <summary>Dupliquer une tenue (f2 : la source, f3 : le nom de la copie).</summary>
        public static async Task DupliquerAsync(ContexteMessage c)
        {
            var perso = Personnage(c);
            if (perso == null) return;
            var ch = Champs.De(ConnectionProtocol.ReadPayload(c.Payload, Dupliquer));
            Console.WriteLine($"[Tenues] Perso {perso.Id} : dupliquer ({ch.Resume}).");

            MagasinTenues.Assurer(perso.Id, ConnectionProtocol.OutfitIdOf(perso.Id));
            var source = MagasinTenues.Une(perso.Id, ch.Texte(2));
            if (source == null || MagasinTenues.De(perso.Id).Count >= MaximumActuel())
            {
                Console.WriteLine($"[Tenues] Perso {perso.Id} : duplication refusée (source inconnue ou trop de tenues).");
                if (source == null) await RefuserAsync(c, perso, TextesTenues.SourceInconnue);
                else await RefuserAsync(c, perso, TextesTenues.Maximum, MaximumActuel());
                return;
            }
            var t = MagasinTenues.Creer(perso.Id, Guid.NewGuid().ToString(), ch.Texte(3), source.Prendes,
                                        source.Titre, source.Ornement,
                                        (int)ch.Nombres.GetValueOrDefault(1, source.Icone), source.Tete, source.Attente);
            Console.WriteLine($"[Tenues] Perso {perso.Id} : « {source.Nom} » dupliquée en « {t.Nom} » ({t.Uuid}).");
            await RepondreAsync(c, perso, t);
        }

        /// <summary>Renommer (f1 : nom, f3 : uuid).</summary>
        public static async Task RenommerAsync(ContexteMessage c)
        {
            var perso = Personnage(c);
            if (perso == null) return;
            var ch = Champs.De(ConnectionProtocol.ReadPayload(c.Payload, Renommer));
            Console.WriteLine($"[Tenues] Perso {perso.Id} : renommer ({ch.Resume}).");

            MagasinTenues.Assurer(perso.Id, ConnectionProtocol.OutfitIdOf(perso.Id));
            string uuid = ch.Texte(3);
            bool fait = MagasinTenues.Renommer(perso.Id, uuid, ch.Texte(1));
            if (!fait) Console.WriteLine($"[Tenues] Perso {perso.Id} : renommer {uuid} : pas une de ses tenues.");
            // Pas de réponse : le client renomme la tuile de lui-même (vu en jeu, 08/11/2026). Lui
            // renvoyer la tenue par lxb l'ajoute en double (lxb est la réponse d'une création), et un
            // lyt en cours de partie ne remplace pas sa liste.
            await Task.CompletedTask;
        }

        /// <summary>
        /// Porter une tenue (lyy, voir <see cref="AppearanceHandler.SendStateAsync"/>) : si l'uuid est
        /// une tenue du personnage autre que celle qu'il porte, son aspect, son titre et son ornement
        /// deviennent les siens. Vrai si quelque chose a changé.
        /// </summary>
        public static Task<bool> PorterSiAutreAsync(long personnage, string uuid, long genre)
        {
            if (personnage <= 0 || string.IsNullOrEmpty(uuid)) return Task.FromResult(false);
            var (_, portee) = MagasinTenues.Assurer(personnage, ConnectionProtocol.OutfitIdOf(personnage));
            if (uuid == portee) return Task.FromResult(false);
            var t = MagasinTenues.Une(personnage, uuid);
            if (t == null)
            {
                Console.WriteLine($"[Tenues] Perso {personnage} : porter {uuid} (f2={genre}) : pas une de ses tenues.");
                return Task.FromResult(false);
            }
            var perso = LirePersonnage(personnage);
            if (perso != null && TeteSurCarteActive())
            {
                // La tenue quittée garde la tête qu'elle montrait (celle du personnage si elle n'en
                // avait pas), pour la retrouver en la remettant.
                var quittee = MagasinTenues.Une(personnage, portee);
                if (quittee != null && quittee.Tete == 0 && perso.HeadId > 0)
                    MagasinTenues.Choisir(personnage, portee, null, perso.HeadId, null);
            }
            Appliquer(personnage, t);
            MagasinTenues.Porter(personnage, t.Uuid);
            if (perso != null) AppliquerTete(perso, t);
            Brouillons.TryRemove(personnage, out _);   // les choix pas sauvegardés allaient à l'autre tenue
            Console.WriteLine($"[Tenues] Perso {personnage} : porte « {t.Nom} » ({t.Uuid}, f2={genre}).");
            return Task.FromResult(true);
        }

        /// <summary>Recopie une tenue dans l'aspect en direct (tables de <see cref="Wardrobe"/>).</summary>
        public static void Appliquer(long personnage, Tenue t)
        {
            Wardrobe.TakeOff(personnage, -1);
            foreach (var p in t.Prendes)
            {
                Wardrobe.Wear(personnage, p.Slot, p.Uid, p.Gid);
                if (p.Hidden) Wardrobe.SetHidden(personnage, p.Slot, true);
            }
            Wardrobe.SaveTitle(personnage, t.Titre);
            Wardrobe.SaveOrnament(personnage, t.Ornement);
        }

        /// <summary>
        /// Ce qui reste porté d'un titre et d'un ornement (étape D1b-133) : un numéro que le personnage ne possède
        /// pas est ôté (0). Catalogue pas lu : on ne sait pas, rien ne change.
        /// </summary>
        internal static (int Titre, int Ornement) SeulementPossedes(int titre, int ornement,
            IReadOnlyList<long> titres, IReadOnlyList<long> ornements, bool catalogueTitres, bool catalogueOrnements)
            => (catalogueTitres && titre != Wardrobe.None && !titres.Contains(titre) ? Wardrobe.None : titre,
                catalogueOrnements && ornement != Wardrobe.None && !ornements.Contains(ornement) ? Wardrobe.None : ornement);

        /// <summary>
        /// Ôte le titre et l'ornement portés que le personnage ne possède pas (réglage
        /// <see cref="ReglagesTenues.OterNonPossedes"/>) : restes du temps où tous étaient donnés d'office,
        /// vus à l'entrée en jeu et quand une tenue les remet. Le titre reste dans sa tenue : regagné, il revient avec elle.
        /// </summary>
        public static bool OterNonPossedes(long personnage)
        {
            if (personnage <= 0) return false;
            bool actif = OterNonPossedesParDefaut;
            try { actif = Reglages.ReglagesServeur.Booleen(ReglagesTenues.OterNonPossedes); } catch { }
            if (!actif) return false;
            try
            {
                var (titre, ornement) = Wardrobe.Of(personnage);
                if (titre == Wardrobe.None && ornement == Wardrobe.None) return false;
                var garde = SeulementPossedes(titre, ornement, Titles.Of(personnage), Titles.OrnamentsOf(personnage),
                                              Titles.Catalogue.Count > 0, Titles.CatalogueOrnements.Count > 0);
                if (garde == (titre, ornement)) return false;
                if (garde.Titre != titre) Wardrobe.SaveTitle(personnage, garde.Titre);
                if (garde.Ornement != ornement) Wardrobe.SaveOrnament(personnage, garde.Ornement);
                Console.WriteLine($"[Tenues] Perso {personnage} : porté sans être possédé, ôté "
                                  + $"(titre {titre} -> {garde.Titre}, ornement {ornement} -> {garde.Ornement}).");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Tenues] Perso {personnage} : titres possédés illisibles ({ex.Message}), rien d'ôté.");
                return false;
            }
        }

        /// <summary>Valeur de repli du réglage <see cref="ReglagesTenues.OterNonPossedes"/>.</summary>
        public const bool OterNonPossedesParDefaut = true;

        /// <summary>
        /// Appelé par le bouton Sauvegarder (<see cref="WardrobeHandler.SaveAsync"/>) une fois le titre
        /// et l'ornement écrits : l'aspect en direct est recopié dans la tenue portée, puis la liste
        /// repart au client.
        /// </summary>
        public static async Task ApresSauvegardeAsync(NetworkStream stream, byte[] frame, long accountId)
        {
            long qui = SessionContext.State.CharacterId;
            var perso = DatabaseManager.GetCharacterById(qui);
            if (perso == null) return;
            var ch = Champs.De(ConnectionProtocol.ReadPayload(frame, Op.Lxs));
            var (_, portee) = MagasinTenues.Assurer(qui, ConnectionProtocol.OutfitIdOf(qui));
            var (titre, ornement) = Wardrobe.Of(qui);
            MagasinTenues.Enregistrer(qui, portee, Wardrobe.AppearanceOf(qui), titre, ornement);
            AppliquerBrouillon(qui, portee);
            var tenue = MagasinTenues.Une(qui, portee);
            if (tenue != null && AppliquerTete(perso, tenue)) perso = DatabaseManager.GetCharacterById(qui) ?? perso;
            Console.WriteLine($"[Tenues] Perso {qui} : sauvegarde dans la tenue portée {portee} ({ch.Resume}).");
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                ConnectionProtocol.Push(Op.Lyt, ConnectionProtocol.BuildOutfits(perso)));
        }

        /// <summary>
        /// Supprimer (la corbeille rouge d'une tuile de « Mes tenues ») : lyr { f1: ?, f2: uuid }. La
        /// tenue portée ne se supprime pas (le jeu ne montre pas la corbeille sur elle). Pas de réponse
        /// propre connue : la liste (lyt) repart, sans la tenue.
        /// </summary>
        public static async Task SupprimerAsync(ContexteMessage c)
        {
            var perso = Personnage(c);
            if (perso == null) return;
            var ch = Champs.De(ConnectionProtocol.ReadPayload(c.Payload, Supprimer));
            string uuid = ch.Texte(2);
            var (_, portee) = MagasinTenues.Assurer(perso.Id, ConnectionProtocol.OutfitIdOf(perso.Id));
            int genre = GenreActuel();
            if (uuid == portee)
            {
                Console.WriteLine($"[Tenues] Perso {perso.Id} : suppression de la tenue portée refusée ({uuid}).");
                await RefuserSuppressionAsync(c, genre);
            }
            else
            {
                var avant = MagasinTenues.Une(perso.Id, uuid);
                if (avant != null && MagasinTenues.Supprimer(perso.Id, uuid))
                {
                    Console.WriteLine($"[Tenues] Perso {perso.Id} : tenue {uuid} supprimée ({ch.Resume}).");
                    await RepondreSuppressionAsync(c, perso, avant, genre);
                }
                else
                {
                    Console.WriteLine($"[Tenues] Perso {perso.Id} : supprimer {uuid} : pas une de ses tenues.");
                    await RefuserSuppressionAsync(c, genre);
                }
            }
        }

        /// <summary>Le genre de réponse à une suppression (réglage tenues.reponse_suppression).</summary>
        internal static int GenreActuel()
        {
            int genre = GenreSuppression;
            try { genre = (int)Reglages.ReglagesServeur.Entier(ReglagesTenues.ReponseSuppression); } catch { }
            return genre;
        }

        /// <summary>
        /// Suppression refusée : avec la vraie réponse (13), lxl { f1: false } ; le jeu oublie la
        /// tenue notée et affiche son propre message d'erreur.
        /// </summary>
        private static Task RefuserSuppressionAsync(ContexteMessage c, int genre)
            => genre == 13
                ? c.EnvoyerAsync(ConnectionProtocol.Answer(ReponseSuppression, Pb.New().Var(1, 0).Build(),
                                                           ConnectionProtocol.RequestId(c.Payload)))
                : Task.CompletedTask;

        /// <summary>
        /// La réponse à une suppression, choisie par le réglage : 13 = lxl { f1: 1 }, la vraie
        /// (OutfitRemoveResponse, lue dans le client par l'étape D1b-60 : le jeu retire alors la tuile) ;
        /// les autres valeurs gardent les essais du 08/11/2026 : 0 à 5 = lwq avec ce genre (le jeu
        /// marque la tenue « équipée »), 10 à 12 = acquittement par lxd, lyz ou lwy, -1 = rien (la
        /// tuile restait jusqu'à la reconnexion).
        /// </summary>
        private static Task RepondreSuppressionAsync(ContexteMessage c, DatabaseManager.DbCharacter perso, Tenue avant, int genre)
        {
            long id = ConnectionProtocol.RequestId(c.Payload);
            string? acquit = genre switch { 10 => "lxd", 11 => "lyz", 12 => "lwy", 13 => "lxl", _ => null };
            if (acquit != null)
                return c.EnvoyerAsync(ConnectionProtocol.Answer(acquit, Pb.New().Var(1, 1).Build(), id));
            if (genre is >= 0 and <= 5)
                return c.EnvoyerAsync(ConnectionProtocol.Answer(MiseAJour, Pb.New()
                    .Bytes(1, ConnectionProtocol.StoredOutfitBody(perso, avant))
                    .Var(2, genre).Build(), id));
            return Task.CompletedTask;
        }

        /// <summary>Mise à jour d'une tenue poussée au client (supposé : OutfitUpdateResponse).</summary>
        public const string MiseAJour = "lwq";

        /// <summary>Réponse par défaut à une suppression (réglage <see cref="ReglagesTenues.ReponseSuppression"/>) : 13 = lxl.</summary>
        public const int GenreSuppression = 13;

        // ─── La tête sur la carte (étape D1b-79) ──────────────────────────────────
        //
        // Comme le jeu officiel : la tête de la tenue portée est aussi celle du personnage sur la
        // carte. Le serveur construit tous les aspects (carte, combat, groupe, monture, portrait) à
        // partir de Characters.HeadId (BreedLookTable.BuildLook) : changer cette colonne suffit, les
        // prendes, les montures et les déguisements gardent leur propre chemin. Réglage de repli :
        // tenues.tete_sur_carte (non = la tête ne vit que dans la fenêtre, comme avant).

        /// <summary>Lecture du personnage (remplacée dans les tests).</summary>
        internal static Func<long, DatabaseManager.DbCharacter?> LirePersonnageBase { get; set; } = DatabaseManager.GetCharacterById;

        /// <summary>Écriture de la tête sur la carte (remplacée dans les tests).</summary>
        internal static Func<long, int, bool> EcrireTete { get; set; } = MagasinTenues.EcrireTete;

        private static DatabaseManager.DbCharacter? LirePersonnage(long id)
        {
            try { return LirePersonnageBase(id); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Tenues] Perso {id} : lecture impossible ({ex.Message}).");
                return null;
            }
        }

        /// <summary>Le réglage tenues.tete_sur_carte (oui par défaut).</summary>
        internal static bool TeteSurCarteActive()
        {
            bool v = TeteSurCarteParDefaut;
            try { v = Reglages.ReglagesServeur.Booleen(ReglagesTenues.TeteSurCarte); } catch { }
            return v;
        }

        public const bool TeteSurCarteParDefaut = true;

        /// <summary>
        /// Une tête qu'on peut porter sur la carte : une tête de la classe et du sexe du personnage,
        /// de création ou non (têtes 600 et plus, étape D1b-93).
        /// </summary>
        internal static bool TeteValide(int tete, int classe, int sexe)
            => tete > 0 && HeadTable.IsValidFor(tete, classe, sexe);

        /// <summary>
        /// La tête à écrire sur le personnage pour cette tenue, ou null : réglage coupé, tenue sans
        /// tête choisie, même tête, ou tête d'une autre classe ou d'un autre sexe (refusée).
        /// </summary>
        internal static int? TeteACopier(DatabaseManager.DbCharacter perso, Tenue t, bool actif)
        {
            if (!actif || t.Tete <= 0 || t.Tete == perso.HeadId) return null;
            return TeteValide(t.Tete, perso.Breed, perso.Sex) ? t.Tete : null;
        }

        /// <summary>Recopie la tête de la tenue sur le personnage (carte). Vrai si elle a changé.</summary>
        internal static bool AppliquerTete(DatabaseManager.DbCharacter perso, Tenue t)
        {
            bool actif = TeteSurCarteActive();
            var tete = TeteACopier(perso, t, actif);
            if (tete == null)
            {
                if (actif && t.Tete > 0 && t.Tete != perso.HeadId)
                    Console.WriteLine($"[Tenues] Perso {perso.Id} : tête {t.Tete} refusée sur la carte (pas une tête de sa classe et de son sexe).");
                return false;
            }
            bool fait = false;
            try { fait = EcrireTete(perso.Id, tete.Value); }
            catch (Exception ex) { Console.WriteLine($"[Tenues] Perso {perso.Id} : tête non écrite ({ex.Message})."); }
            if (fait) Console.WriteLine($"[Tenues] Perso {perso.Id} : tête {perso.HeadId} → {tete} sur la carte (tenue {t.Uuid}).");
            return fait;
        }

        // ─── Corps, tête, attente (onglets de la fenêtre, D1b-60) ─────────────────

        /// <summary>Les choix pas encore sauvegardés d'un personnage (Sauvegarder les écrit dans la tenue portée).</summary>
        internal sealed record Brouillon(int? Corps, int? Tete, int? Attente);

        internal static readonly ConcurrentDictionary<long, Brouillon> Brouillons = new();

        /// <summary>Plus grand identifiant accepté pour un corps, une tête ou une attente (garde-fou).</summary>
        internal const int ValeurMaximum = 1_000_000;

        /// <summary>Note un choix (lyo corps, lwl tête, lwu attente) ; faux si la valeur est hors bornes.</summary>
        internal static bool Noter(long personnage, string quoi, long valeur)
        {
            if (personnage <= 0 || valeur < 0 || valeur > ValeurMaximum) return false;
            int v = (int)valeur;
            Brouillons.AddOrUpdate(personnage,
                _ => quoi switch
                {
                    ChoisirCorps => new Brouillon(v, null, null),
                    ChoisirTete => new Brouillon(null, v, null),
                    _ => new Brouillon(null, null, v),
                },
                (_, b) => quoi switch
                {
                    ChoisirCorps => b with { Corps = v },
                    ChoisirTete => b with { Tete = v },
                    _ => b with { Attente = v },
                });
            return true;
        }

        /// <summary>Écrit les choix notés dans la tenue (bouton Sauvegarder) et les oublie.</summary>
        internal static bool AppliquerBrouillon(long personnage, string uuid)
        {
            if (!Brouillons.TryRemove(personnage, out var b)) return false;
            bool fait = MagasinTenues.Choisir(personnage, uuid, b.Corps, b.Tete, b.Attente);
            Console.WriteLine($"[Tenues] Perso {personnage} : corps {b.Corps?.ToString() ?? "="}, tête {b.Tete?.ToString() ?? "="}, " +
                              $"attente {b.Attente?.ToString() ?? "="} dans la tenue {uuid}.");
            return fait;
        }

        /// <summary>Le message de réponse et le champ du succès pour un choix.</summary>
        internal static (string Type, int Champ) ReponseDe(string choix) => choix switch
        {
            ChoisirCorps => ReponseCorps,
            ChoisirTete => ReponseTete,
            _ => ReponseAttente,
        };

        /// <summary>Le champ qui porte la valeur dans la requête : f2 pour lyo, f1 pour lwl et lwu.</summary>
        internal static int ChampValeur(string choix) => choix == ChoisirCorps ? 2 : 1;

        /// <summary>lyo (corps), lwl (tête), lwu (attente) : noté, puis la réponse de succès (ou d'échec).</summary>
        public static async Task ChoisirAsync(ContexteMessage c)
        {
            var perso = Personnage(c);
            var ch = Champs.De(ConnectionProtocol.ReadPayload(c.Payload, c.Type));
            long valeur = ch.Nombres.GetValueOrDefault(ChampValeur(c.Type));
            bool ok = perso != null && Noter(perso.Id, c.Type, valeur);
            Console.WriteLine($"[Tenues] Perso {perso?.Id} : {c.Type} ({ch.Resume}) {(ok ? "noté" : "refusé")}.");
            var (reponse, champ) = ReponseDe(c.Type);
            await c.EnvoyerAsync(ConnectionProtocol.Answer(reponse, Pb.New().Var(champ, ok ? 1 : 0).Build(),
                                                           ConnectionProtocol.RequestId(c.Payload)));
        }

        /// <summary>
        /// Les requêtes de la fenêtre pas encore reconnues à coup sûr (porter, supprimer…) : notées
        /// avec leurs champs. Si l'une cite l'uuid d'une tenue du joueur, c'est noté aussi.
        /// </summary>
        public static Task SonderAsync(ContexteMessage c)
        {
            var ch = Champs.De(ConnectionProtocol.ReadPayload(c.Payload, c.Type));
            string cite = "";
            if (c.Session.HasCharacter)
            {
                var uuids = MagasinTenues.De(c.Session.CharacterId).Select(t => t.Uuid).ToHashSet();
                var trouve = ch.Textes.Where(kv => uuids.Contains(kv.Value)).Select(kv => $"f{kv.Key}").ToList();
                if (trouve.Count > 0) cite = $" ; uuid d'une tenue en {string.Join(",", trouve)}";
            }
            Console.WriteLine($"[Tenues] Sonde {c.Type} : {ch.Resume}{cite}.");
            return Task.CompletedTask;
        }
    }

    /// <summary>Les réglages des tenues.</summary>
    internal sealed class ReglagesTenues : Reglages.IDeclareReglages
    {
        public const string ReponseSuppression = "tenues.reponse_suppression";
        public const string Maximum = "tenues.maximum";
        public const string TeteSurCarte = "tenues.tete_sur_carte";
        public const string OterNonPossedes = "titres.oter_non_possedes";

        public IEnumerable<Reglages.Reglage> Declarer()
        {
            yield return Reglages.Reglage.Nombre(ReponseSuppression, "Tenues",
                "Technique : réponse envoyée au jeu quand un joueur supprime une tenue (13 = la vraie, lxl ; -1 = aucune, la vignette reste jusqu'à la reconnexion ; autres valeurs : anciens essais). Ne pas changer sans raison.",
                ServiceTenues.GenreSuppression, -1, 13);
            yield return Reglages.Reglage.Nombre(Maximum, "Tenues",
                "Nombre de tenues qu'un personnage peut garder (1 = une seule tenue, la fenêtre refuse d'en créer d'autres).",
                MagasinTenues.Maximum, 1, MagasinTenues.Maximum);
            yield return Reglages.Reglage.OuiNon(TeteSurCarte, "Tenues",
                "La tête choisie dans la garde-robe (onglet Visages) change aussi la tête du personnage sur la carte, comme le jeu officiel (non = seule la fenêtre la garde).",
                ServiceTenues.TeteSurCarteParDefaut);
            yield return Reglages.Reglage.OuiNon(OterNonPossedes, "Tenues",
                "Un titre ou un ornement que le personnage ne possède pas est ôté quand il entre en jeu ou remet une tenue (non = il reste porté jusqu'au prochain changement). Sans effet quand tous sont donnés d'office.",
                ServiceTenues.OterNonPossedesParDefaut);
        }
    }

    /// <summary>Les routes des tenues (socle 1b).</summary>
    internal sealed class RoutesTenues : IDeclareMessages
    {
        /// <summary>Les trois choix de la fenêtre, reconnus par l'étape D1b-60 (avant : notés par une sonde).</summary>
        internal static readonly string[] Choix = { ServiceTenues.ChoisirCorps, ServiceTenues.ChoisirTete, ServiceTenues.ChoisirAttente };

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ServiceTenues.Creer, "tenues : créer", ServiceTenues.CreerAsync);
            yield return new RouteMessage(ServiceTenues.Dupliquer, "tenues : dupliquer", ServiceTenues.DupliquerAsync);
            yield return new RouteMessage(ServiceTenues.Renommer, "tenues : renommer", ServiceTenues.RenommerAsync);
            yield return new RouteMessage(ServiceTenues.Supprimer, "tenues : supprimer", ServiceTenues.SupprimerAsync);
            foreach (var s in Choix)
                yield return new RouteMessage(s, "tenues : corps, tête ou attente", ServiceTenues.ChoisirAsync);
        }
    }
}
