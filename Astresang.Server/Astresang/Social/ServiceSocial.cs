using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using static Astresang.Server.Ajouts.Social.ProtocoleSocial;

namespace Astresang.Server.Ajouts.Social
{
    /// <summary>
    /// Amis, contacts, ennemis et ignorés (étape D1b-31). Comme le jeu officiel (Dofus 3) :
    /// <list type="bullet">
    /// <item>on ajoute un <b>contact</b> (par le nom du personnage ou le pseudo du compte) ; quand les deux comptes
    /// se sont ajoutés, ils deviennent <b>amis</b> (contacts réciproques) : chacun voit l'autre en ligne, avec son
    /// personnage, et il est prévenu quand l'autre se connecte (« X (Perso) est en ligne ») ;</item>
    /// <item>un contact à sens unique ne montre rien de l'autre (ni en ligne ni son personnage) ;</item>
    /// <item>un <b>ennemi</b> (onglet « bloqués », gardé en base) et un <b>ignoré</b> (pour la session, comme le
    /// client qui ne sait pas recharger cette liste) ne peuvent plus écrire en privé ni inviter en groupe.</item>
    /// </list>
    /// Les listes sont par compte. Le tag montré après le pseudo : les quatre derniers chiffres du numéro du compte.
    /// </summary>
    public static class ServiceSocial
    {
        /// <summary>Le plus de contacts (et d'ennemis) par compte : la limite du client (FriendsUI.MaxContact).</summary>
        public const int MaxParListe = 200;

        // Messages d'information du client (lqn) : (type, id), textes dans datos/mensajes_3.6.10.10.json.
        public const int AmiEnLigne = 143;              // 0 : « {0}({{player,{1},{2}}}) est en ligne. »
        public const int AmisConnectes = 197;           // 0 : « Tu as {0} contact(s) réciproque(s) connecté(s). »
        public const int IntrouvableOuDeconnecte = 211; // 1 : « … ce personnage ou ce compte n'existe pas ou n'est pas connecté. »
        public const int TIgnore = 381;                 // 1 : « <b>{0}</b> t'ignore et ne reçoit plus tes messages. »
        public const int InvitationImpossible = 208;    // 1 : « Impossible de l'inviter, ce joueur n'existe pas ou n'est pas connecté. »
        public const int SpectateurImpossible = 57;     // 1 : « Tu ne peux pas rejoindre ce combat en mode spectateur. »

        private static MagasinSocial? _magasin;
        public static MagasinSocial Magasin
        {
            get => _magasin ??= MagasinSocial.Depuis();
            set => _magasin = value;
        }

        /// <summary>Les ignorés de chaque compte connecté : vidés à la sortie du monde.</summary>
        private static readonly ConcurrentDictionary<long, ConcurrentDictionary<long, byte>> Ignores = new();

        // ─── Qui est qui ────────────────────────────────────────────────────────────────────

        public static GameSession? SessionDuCompte(long compte)
            => compte <= 0 ? null : SessionRegistry.InWorld().FirstOrDefault(s => s.AccountId == compte && s.HasCharacter);

        /// <summary>
        /// Le joueur a-t-il coché « masquer mon statut » (étape D1b-72) ? Ses amis le voient alors hors ligne,
        /// sans son personnage, et ne sont pas prévenus de sa connexion. Base illisible : non (rien n'est caché).
        /// </summary>
        public static bool StatutMasque(long compte)
        {
            if (compte <= 0) return false;
            // Étape DP-41 : un membre du staff invisible paraît hors ligne à ses amis, comme un statut masqué.
            if (Admin.StaffDuJeu.StaffEnJeu.CacheHorsCarte(compte)) return true;
            return StatutChoisiMasque(compte);
        }

        /// <summary>Ce que le joueur a choisi, sans l'invisibilité du staff : ce que montre sa propre case.</summary>
        private static bool StatutChoisiMasque(long compte)
        {
            try { return compte > 0 && Magasin.Existe(compte, 0, GenreLien.StatutMasque); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Social] Statut du compte {compte} illisible ({ex.Message}) : montré.");
                return false;
            }
        }

        /// <summary>
        /// Le message <c>kon</c> : <paramref name="partager"/> faux = « masquer mon statut » coché. Gardé en base
        /// (le client ne le renvoie qu'au changement) ; les amis connectés reçoivent leur liste à jour.
        /// </summary>
        public static async Task PartagerStatutAsync(long compte, bool partager)
        {
            if (compte <= 0) return;
            bool change = partager ? Magasin.Retirer(compte, 0, GenreLien.StatutMasque)
                                   : Magasin.Ajouter(compte, 0, GenreLien.StatutMasque);
            Console.WriteLine($"[Social] Compte {compte} : statut {(partager ? "partagé" : "masqué")} (kon){(change ? "" : ", inchangé")}.");
            if (!change) return;
            foreach (var ami in Amis(compte))
            {
                if (SessionDuCompte(ami.Compte) is { } lui) await EnvoyerAmisAsync(lui.SendAsync, ami.Compte);
            }
        }

        /// <summary>
        /// Un <c>kon</c> reçu (étape D1b-100). <paramref name="envoiDeConnexion"/> : c'est l'envoi que le jeu fait
        /// à la connexion depuis l'option gardée chez lui (pas un clic) ; avec le réglage
        /// <see cref="ReglagesStatut.IgnorerEnvoiConnexion"/> il ne change rien et le statut gardé en base reste.
        /// Dans tous les cas, le jeu reçoit l'état retenu (<c>knz</c>) pour que sa case le montre.
        /// </summary>
        public static async Task RecevoirStatutAsync(Func<byte[], Task>? envoyer, long compte, bool partager, bool envoiDeConnexion)
        {
            if (compte <= 0) return;
            if (envoiDeConnexion && ReglagesStatut.IgnorerALaConnexion())
            {
                Console.WriteLine($"[Social] Compte {compte} : case « masquer mon statut » envoyée par le jeu à la connexion "
                                  + $"({(partager ? "partagé" : "masqué")}), ignorée : statut {(StatutMasque(compte) ? "masqué" : "partagé")} gardé.");
            }
            else
            {
                await PartagerStatutAsync(compte, partager);
            }
            if (envoyer != null) await envoyer(ConnectionProtocol.Push(EtatStatut, ProtocoleSocial.EtatDuStatut(!StatutMasque(compte))));
        }

        // ─── Les options « me prévenir » (étape D1b-133) ────────────────────────────────────

        /// <summary>L'option gardée pour ce compte ; base illisible : celle de départ.</summary>
        internal static bool OptionGardee(long compte, OptionsSociales.Option option)
        {
            if (compte <= 0) return option.Depart;
            try { return Magasin.Existe(compte, 0, option.Genre) ? !option.Depart : option.Depart; }
            catch (Exception ex)
            {
                Console.WriteLine($"[Social] Option {option.Demande} du compte {compte} illisible ({ex.Message}) : celle de départ.");
                return option.Depart;
            }
        }

        /// <summary>
        /// Une option reçue. L'envoi de connexion ne change rien (même réglage que le statut) et reçoit l'état
        /// gardé s'il diffère ; un clic est gardé. Un clic n'a pas de réponse : le jeu montre déjà sa valeur, et
        /// la lui renvoyer relancerait son envoi.
        /// </summary>
        internal static async Task RecevoirOptionAsync(Func<byte[], Task>? envoyer, long compte,
                                                       OptionsSociales.Option option, bool voulu, bool envoiDeConnexion)
        {
            if (compte <= 0) return;
            if (envoiDeConnexion && ReglagesStatut.IgnorerALaConnexion())
            {
                bool gardee = OptionGardee(compte, option);
                if (gardee != voulu && envoyer != null)
                    await envoyer(ConnectionProtocol.Push(option.Etat, EtatDeLOption(gardee)));
                return;
            }
            bool change = voulu == option.Depart ? Magasin.Retirer(compte, 0, option.Genre)
                                                 : Magasin.Ajouter(compte, 0, option.Genre);
            if (change) Console.WriteLine($"[Social] Compte {compte} : option {option.Genre} ({option.Demande}) = {(voulu ? "oui" : "non")}, gardée.");
        }

        /// <summary>
        /// « Rejoindre en spectateur » : le serveur n'a pas de mode spectateur pour les joueurs ; le jeu écrit
        /// son refus au lieu de rester muet (étape D1b-133).
        /// </summary>
        internal static async Task RefuserSpectateurAsync(Func<byte[], Task> envoyer, long compte)
        {
            await DireAsync(envoyer, InfoMessages.Warning, SpectateurImpossible);
            Console.WriteLine($"[Social] Compte {compte} : rejoindre en spectateur refusé (pas de mode spectateur).");
        }

        /// <summary>La guilde d'un personnage pour la colonne « Guilde » (étape D1b-133) ; remplaçable en test.</summary>
        internal static Func<long, byte[]?> BlocDeGuilde { get; set; } = perso =>
            GuildStore.GuildOf(perso) is { } g ? GuildProtocol.GuildBlock(g).Build() : null;

        /// <summary>Les points de succès d'un personnage (même compte que la liste des membres de guilde).</summary>
        internal static Func<long, int> PointsDeSucces { get; set; } = Achievements.PointsOf;

        private static T LireOu<T>(Func<T> lire, T sinon, string quoi)
        {
            try { return lire(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Social] {quoi} illisible ({ex.Message}) : colonne vide.");
                return sinon;
            }
        }

        public static Personne Personne(long compte, bool avecPerso)
        {
            PersoEnLigne? perso = null;
            if (avecPerso && !StatutMasque(compte) && SessionDuCompte(compte) is { } s)
            {
                var e = s.State;
                perso = new PersoEnLigne(e.CharacterId, e.CharacterName ?? "", e.CharacterLevel, e.Breed, e.Sex,
                                         AuCombat: e.IsInFight || e.FightId != 0,
                                         Guilde: LireOu(() => BlocDeGuilde(e.CharacterId), null, "Guilde d'un ami"),
                                         PointsDeSucces: LireOu(() => PointsDeSucces(e.CharacterId), 0, "Succès d'un ami"));
            }
            return new Personne(compte, Magasin.PseudoDe(compte), MagasinSocial.TagDe(compte), perso);
        }

        public static bool SontAmis(long a, long b)
            => a != b && Magasin.Existe(a, b, GenreLien.Contact) && Magasin.Existe(b, a, GenreLien.Contact);

        public static List<Personne> Amis(long compte)
            => Magasin.Liste(compte, GenreLien.Contact).Where(b => Magasin.Existe(b, compte, GenreLien.Contact))
                      .Select(b => Personne(b, avecPerso: true)).ToList();

        public static List<Personne> ContactsSimples(long compte)
            => Magasin.Liste(compte, GenreLien.Contact).Where(b => !Magasin.Existe(b, compte, GenreLien.Contact))
                      .Select(b => Personne(b, avecPerso: false)).ToList();

        public static List<Personne> Ennemis(long compte)
            => Magasin.Liste(compte, GenreLien.Ennemi).Select(b => Personne(b, avecPerso: false)).ToList();

        public static bool Ignore(long compte, long autre)
            => Ignores.TryGetValue(compte, out var l) && l.ContainsKey(autre);

        /// <summary>
        /// <paramref name="destinataire"/> refuse-t-il <paramref name="expediteur"/> (message privé, invitation) ?
        /// Oui s'il l'ignore pour la session ou l'a mis en ennemi.
        /// </summary>
        public static bool Refuse(long destinataire, long expediteur)
        {
            if (destinataire <= 0 || expediteur <= 0 || destinataire == expediteur) return false;
            if (Ignore(destinataire, expediteur)) return true;
            try { return Magasin.Existe(destinataire, expediteur, GenreLien.Ennemi); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Social] Liste des ennemis illisible ({ex.Message}) : le message passe.");
                return false;
            }
        }

        /// <summary>
        /// Un appel dans <c>PrivateMessageHandler</c> : si <paramref name="destinataire"/> ignore ou a bloqué celui
        /// qui écrit, le message ne part pas et l'auteur lit « X t'ignore et ne reçoit plus tes messages ».
        /// </summary>
        public static async Task<bool> RefuseLeMessageAsync(System.Net.Sockets.NetworkStream stream, GameSession destinataire)
        {
            var moi = SessionContext.Current;
            if (!Refuse(destinataire.AccountId, moi.AccountId)) return false;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn,
                ConnectionProtocol.BuildInfoMessage(InfoMessages.Warning, TIgnore, destinataire.State.CharacterName ?? "")));
            Console.WriteLine($"[Social] Message privé de {moi.State.CharacterName} refusé : {destinataire.State.CharacterName} l'ignore.");
            return true;
        }

        /// <summary>
        /// Un appel dans <c>PartyHandler.InviteAsync</c> : une invitation à quelqu'un qui ignore ou a bloqué
        /// l'invitant ne part pas ; l'invitant lit le refus habituel (« impossible de l'inviter »), sans plus.
        /// </summary>
        public static async Task<bool> RefuseLInvitationAsync(System.Net.Sockets.NetworkStream stream, GameSession invite)
        {
            var moi = SessionContext.Current;
            if (!Refuse(invite.AccountId, moi.AccountId)) return false;
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn,
                ConnectionProtocol.BuildInfoMessage(InfoMessages.Warning, InvitationImpossible)));
            Console.WriteLine($"[Social] Invitation de {moi.State.CharacterName} refusée : {invite.State.CharacterName} l'ignore.");
            return true;
        }

        /// <summary>Le compte que le joueur vise : par le nom d'un personnage ou le pseudo (et tag) d'un compte. 0 sinon.</summary>
        public static long Trouver(Cible cible)
        {
            if (!cible.EstUnCompte)
            {
                var s = SessionRegistry.FindByName(cible.Nom);
                if (s != null && s.AccountId > 0) return s.AccountId;
                return Magasin.CompteDuPersonnage(cible.Nom);
            }
            long c = Magasin.CompteDuPseudo(cible.Nom, cible.Tag);
            if (c > 0) return c;
            // Le menu du joueur envoie parfois le nom du personnage avec un tag vide.
            return cible.Tag.Length == 0 ? Magasin.CompteDuPersonnage(cible.Nom) : 0;
        }

        // ─── Les listes demandées par la fenêtre ────────────────────────────────────────────

        public static Task EnvoyerAmisAsync(Func<byte[], Task> envoyer, long compte)
            => envoyer(ConnectionProtocol.Push(ListeAmis, ProtocoleSocial.Amis(Amis(compte))));

        /// <summary>
        /// La fenêtre Amis demande ses listes (<c>FriendsUI.RefreshData</c>, à son ouverture) : sa case « masquer
        /// mon statut » part de l'option du jeu, fausse d'origine, donc cochée ; le <c>knz</c> de la connexion est
        /// arrivé avant qu'elle existe. Elle reçoit l'état gardé avec sa liste (vu en jeu, étape D1b-133, INV-694).
        /// </summary>
        public static async Task RepondreALaFenetreAsync(Func<byte[], Task> envoyer, long compte)
        {
            await EnvoyerAmisAsync(envoyer, compte);
            await envoyer(ConnectionProtocol.Push(EtatStatut, ProtocoleSocial.EtatDuStatut(!StatutChoisiMasque(compte))));
        }

        public static Task EnvoyerContactsAsync(Func<byte[], Task> envoyer, long compte)
            => envoyer(ConnectionProtocol.Push(ListeContacts, ProtocoleSocial.Contacts(ContactsSimples(compte))));

        public static Task EnvoyerEnnemisAsync(Func<byte[], Task> envoyer, long compte)
            => envoyer(ConnectionProtocol.Push(ListeEnnemis, ProtocoleSocial.Ennemis(Ennemis(compte))));

        // ─── Ajouter, retirer ───────────────────────────────────────────────────────────────

        private static Task DireAsync(Func<byte[], Task> envoyer, int type, int id, params string[] p)
            => envoyer(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn, ConnectionProtocol.BuildInfoMessage(type, id, p)));

        /// <summary>Le compte visé, ou 0 après avoir dit au joueur qu'il n'existe pas.</summary>
        private static async Task<long> CibleValideAsync(Func<byte[], Task> envoyer, long moi, Cible? cible)
        {
            long autre = cible == null ? 0 : Trouver(cible);
            if (autre <= 0 || autre == moi)
            {
                await DireAsync(envoyer, InfoMessages.Warning, IntrouvableOuDeconnecte);
                Console.WriteLine($"[Social] Compte {moi} : « {cible?.Nom}{(cible?.Tag.Length > 0 ? "#" + cible.Tag : "")} » introuvable.");
                return 0;
            }
            return autre;
        }

        public static async Task AjouterContactAsync(Func<byte[], Task> envoyer, long moi, Cible? cible)
        {
            long autre = await CibleValideAsync(envoyer, moi, cible);
            if (autre == 0) return;
            if (Magasin.Nombre(moi, GenreLien.Contact) >= MaxParListe)
            {
                Console.WriteLine($"[Social] Compte {moi} : liste de contacts pleine ({MaxParListe}).");
                return;
            }
            if (!Magasin.Ajouter(moi, autre, GenreLien.Contact)) return;

            if (Magasin.Existe(autre, moi, GenreLien.Contact))
            {
                // Réciproque : amis des deux côtés.
                await envoyer(ConnectionProtocol.Push(AmiAjoute, NouvelAmi(Personne(autre, avecPerso: true))));
                if (SessionDuCompte(autre) is { } lui)
                {
                    await lui.SendAsync(ConnectionProtocol.Push(AmiAjoute, NouvelAmi(Personne(moi, avecPerso: true))));
                }
                Console.WriteLine($"[Social] Comptes {moi} et {autre} : amis (contacts réciproques).");
            }
            else
            {
                await envoyer(ConnectionProtocol.Push(ContactAjoute, NouveauContact(Personne(autre, avecPerso: false))));
                Console.WriteLine($"[Social] Compte {moi} ajoute le compte {autre} en contact.");
            }
        }

        public static async Task RetirerContactAsync(Func<byte[], Task> envoyer, long moi, long autre)
        {
            if (autre <= 0) return;
            bool etaientAmis = SontAmis(moi, autre);
            if (!Magasin.Retirer(moi, autre, GenreLien.Contact)) return;
            await envoyer(ConnectionProtocol.Push(ContactRetire, Retire(Personne(autre, avecPerso: false))));

            // L'autre l'avait en ami : il redevient un simple contact chez lui, sans message.
            if (etaientAmis && SessionDuCompte(autre) is { } lui)
            {
                await EnvoyerAmisAsync(lui.SendAsync, autre);
                await EnvoyerContactsAsync(lui.SendAsync, autre);
            }
            Console.WriteLine($"[Social] Compte {moi} retire le compte {autre} de ses contacts.");
        }

        public static async Task AjouterEnnemiAsync(Func<byte[], Task> envoyer, long moi, Cible? cible)
        {
            long autre = await CibleValideAsync(envoyer, moi, cible);
            if (autre == 0) return;
            if (Magasin.Nombre(moi, GenreLien.Ennemi) >= MaxParListe) return;
            if (!Magasin.Ajouter(moi, autre, GenreLien.Ennemi)) return;
            await envoyer(ConnectionProtocol.Push(EnnemiAjoute, NouvelEnnemi(Personne(autre, avecPerso: false))));
            Console.WriteLine($"[Social] Compte {moi} bloque le compte {autre} (ennemi).");
        }

        public static async Task RetirerEnnemiAsync(Func<byte[], Task> envoyer, long moi, long autre)
        {
            if (autre <= 0 || !Magasin.Retirer(moi, autre, GenreLien.Ennemi)) return;
            await envoyer(ConnectionProtocol.Push(EnnemiRetire, EnnemiEnMoins(Personne(autre, avecPerso: false))));
            Console.WriteLine($"[Social] Compte {moi} débloque le compte {autre}.");
        }

        public static async Task IgnorerAsync(Func<byte[], Task> envoyer, long moi, Cible? cible)
        {
            long autre = await CibleValideAsync(envoyer, moi, cible);
            if (autre == 0) return;
            var liste = Ignores.GetOrAdd(moi, _ => new ConcurrentDictionary<long, byte>());
            if (liste.Count >= MaxParListe || !liste.TryAdd(autre, 0)) return;
            await envoyer(ConnectionProtocol.Push(IgnoreAjoute, NouvelIgnore(Personne(autre, avecPerso: false))));
            Console.WriteLine($"[Social] Compte {moi} ignore le compte {autre} pour la session.");
        }

        public static async Task NePlusIgnorerAsync(Func<byte[], Task> envoyer, long moi, long autre)
        {
            if (autre <= 0 || !Ignores.TryGetValue(moi, out var liste) || !liste.TryRemove(autre, out _)) return;
            await envoyer(ConnectionProtocol.Push(IgnoreRetire, IgnoreEnMoins(Personne(autre, avecPerso: false))));
            Console.WriteLine($"[Social] Compte {moi} n'ignore plus le compte {autre}.");
        }

        /// <summary>Pour les tests et le panel : oublie les ignorés d'un compte.</summary>
        public static void OublierIgnores(long compte) => Ignores.TryRemove(compte, out _);

        // ─── Entrée et sortie du monde ──────────────────────────────────────────────────────

        /// <summary>
        /// À l'entrée en jeu : chaque ami connecté est prévenu (« X (Perso) est en ligne ») et sa liste se met à
        /// jour ; le joueur apprend combien d'amis sont là.
        /// </summary>
        public static async Task EntreeAsync(GameSession session)
        {
            long moi = session.AccountId;
            if (moi <= 0 || !session.HasCharacter) return;
            var amis = Amis(moi);
            string pseudo = Magasin.PseudoDe(moi);
            bool masque = StatutMasque(moi);
            int presents = 0, prevenus = 0;
            foreach (var ami in amis)
            {
                if (SessionDuCompte(ami.Compte) is not { } lui || lui.Id == session.Id) continue;
                if (ami.Perso != null) presents++;
                // Statut masqué (D1b-72) : ses amis ne savent pas qu'il est là.
                if (masque) continue;
                // Étape D1b-133 : « me prévenir quand un ami se connecte » décoché : pas d'avis, la liste suit quand même.
                if (OptionGardee(ami.Compte, OptionsSociales.Connexion))
                {
                    await lui.SendAsync(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn,
                        ConnectionProtocol.BuildInfoMessage(InfoMessages.Info, AmiEnLigne,
                            pseudo, session.State.CharacterName ?? "", session.State.CharacterId.ToString())));
                    prevenus++;
                }
                await EnvoyerAmisAsync(lui.SendAsync, ami.Compte);
            }
            if (presents > 0)
            {
                await session.SendAsync(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn,
                    ConnectionProtocol.BuildInfoMessage(InfoMessages.Info, AmisConnectes, presents.ToString())));
            }
            if (amis.Count > 0) Console.WriteLine($"[Social] {session.State.CharacterName} entre en jeu : {prevenus} ami(s) prévenu(s).");
        }

        /// <summary>À la sortie : ses amis le voient hors ligne, ses ignorés de la session sont oubliés.</summary>
        public static async Task SortieAsync(GameSession session, long compte)
        {
            if (compte <= 0) return;
            Ignores.TryRemove(compte, out _);
            foreach (long ami in Magasin.Liste(compte, GenreLien.Contact))
            {
                if (!Magasin.Existe(ami, compte, GenreLien.Contact)) continue;
                if (SessionDuCompte(ami) is not { } lui || lui.Id == session.Id) continue;
                await EnvoyerAmisAsync(lui.SendAsync, ami);
            }
        }
    }
}
