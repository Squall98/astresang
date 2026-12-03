using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Securite.Controles;
using Microsoft.Data.Sqlite;
using Carac = Astresang.Server.Network.ConnectionProtocol.Stat;

namespace Astresang.Server.Ajouts.Prereglages
{
    /// <summary>
    /// Les préréglages d'équipement (fenêtre « Ensembles » de l'inventaire, étape D1b-16).
    ///
    /// Messages du client 3.6.10.11 (lus en jeu, journal des paquets non gérés ; formes dans
    /// <c>datos\protocolo_3.6.10.10.proto</c>) :
    ///   ifg {}                                         ouvrir « Mes ensembles »
    ///   igp { f1 origine, f2 icône, f3 ?, f4 nom }       « Créer un nouvel ensemble » (fait de ce qui est porté)
    ///   igy { f1 genre, f2 sorts, f3 uuid }             les sorts d'un ensemble (ija)
    /// Le client lit l'ihr dans ls.Update : f6 passe dans DateTime.Parse, f7 (ihi) ne doit jamais manquer.
    /// D1b-133 : le contenu des champs f3, f5, f7 et f9 est décrit dans <see cref="ContenuPrereglage"/>, les
    /// gestes de la fiche dans <see cref="FichePrereglage"/>.
    /// Le préréglage lui-même est un <c>ihr</c> ; la liste, poussée à l'entrée en jeu, un
    /// <c>ihb { map&lt;uuid, ihr&gt; f1 }</c>. Le reste se lit dans <see cref="Routes"/>.
    ///
    /// D1b-62 (lecture du client 3.6.10.11, preuves dans le dossier de l'étape, essais\) :
    ///   - l'identifiant de l'ensemble est le champ 10 de l'ihr (ls.Update : ihr+0x60 → ls+0x10), un texte ;
    ///     le .proto du dépôt (3.6.10.10) le donne à tort pour un booléen. Le champ 9 est la tenue liée
    ///     (remise en tenue courante après « Équiper ») : il ne porte plus l'uuid.
    ///   - les boutons : Équiper (fiche, tuile) → iio { f1 uuid } ; corbeille → iiy { f1 uuid } ;
    ///     nom → ihf ; étoile → ihw { f1 favori, f2 uuid } ; icône → iid { f2 uuid, f4 icône } ;
    ///     objet posé dans un emplacement de la fiche → ify (et pas « équiper »).
    ///   - les réponses (gestionnaires eqq.bbf*, liées à la demande par son numéro) : iio → ihq
    ///     (oneof f1 iho = réussi, f2 = code d'erreur) ; iiy → ihc { f1 } ; ihf → igc { f1 = 0 } ;
    ///     ihw → igv ; iid → iir { f3 } ; création : igk { f1 = igi { f1 = ihr } } poussé.
    /// </summary>
    public static class ServicePrereglages
    {
        public const string Liste = "ihb";
        public const string Ouvrir = "ifg";
        public const string Creer = "igp";

        /// <summary>« Équiper » (bouton de la fiche, de la tuile) : iio { f1 uuid, f2 }.</summary>
        public const string Appliquer = "iio";

        /// <summary>Corbeille : iiy { f1 uuid, f2 }.</summary>
        public const string Supprimer = "iiy";

        /// <summary>Étoile : ihw { f1 favori, f2 uuid, f3 }.</summary>
        public const string Favori = "ihw";

        /// <summary>Icône choisie dans la fiche : iid { f1, f2 uuid, f3, f4 icône, f5 }.</summary>
        public const string Icone = "iid";

        /// <summary>Réponses lues dans le client (eqq.bbfn, bbfm, bbfq, bbft, bbfs, bbfi).</summary>
        public const string ReponseAppliquer = "ihq";
        public const string ReponseSupprimer = "ihc";
        public const string ReponseRenommer = "igc";
        public const string ReponseFavori = "igv";
        public const string ReponseIcone = "iir";
        public const string Cree = "igk";

        /// <summary>
        /// Ensemble choisi dans la liste de la fiche (« Derniers ensembles ») : iin { f1 uuid } (étape D1b-98).
        /// Lu dans le client : eql.gck range la demande (uuid, oui-non) dans l'attente que lit eqq.bbff, le
        /// gestionnaire de <see cref="ReponseChoisir"/>.
        /// </summary>
        public const string Choisir = "iin";

        /// <summary>
        /// Réponse au choix : ihz { f1 réussi, f4 ihr } ; eqq.bbff retrouve l'ensemble par le numéro de la
        /// demande, le met à jour par ls.Update(ihr) et lance chb (réussi, uuid) : la fiche s'ouvre sur lui.
        /// Sans réponse, le jeu attend et l'éditeur ne s'ouvre pas.
        /// </summary>
        public const string ReponseChoisir = "ihz";

        /// <summary>
        /// « Sauvegarder » la fiche (étape D1b-99) : ihs { f2 uuid }. Lu dans le client : eql.bbak range la demande
        /// (uuid, 0) dans l'attente que lit eqq.bbfk, le gestionnaire de <see cref="ReponseEnregistrer"/>.
        /// </summary>
        public const string Enregistrer = "ihs";

        /// <summary>
        /// Réponse à « Sauvegarder » : iim { f1, f2 réussi }. eqq.bbfk lance alors che (uuid, réussi) :
        /// CharacterPresetUi.OnPresetSaved met la fiche dans la liste, redessine la fiche (titre compris) et
        /// lance chf (la liste « Mes ensembles » se redessine). Sans réponse, les boutons de la fiche restent
        /// grisés et « Modifications en cours » revient.
        /// </summary>
        public const string ReponseEnregistrer = "iim";

        /// <summary>
        /// « Annuler les modifications » de la fiche : igo { f1 uuid }. eql.bbal range la demande dans l'attente
        /// que lit eqq.bbfl, le gestionnaire de <see cref="ReponseAbandonner"/>.
        /// </summary>
        public const string Abandonner = "igo";

        /// <summary>
        /// Réponse à « Annuler » : iie { f1 ihr, f2 réussi } ; eqq.bbfl remet l'ensemble de la liste à cet ihr
        /// (ls.Update) et lance chb : la fiche se redessine sur l'ensemble gardé.
        /// </summary>
        public const string ReponseAbandonner = "iie";

        /// <summary>Code d'erreur générique de ihq (f2, énumération ihk) : le jeu affiche son propre message.</summary>
        internal const int ErreurAppliquer = 3;

        /// <summary>Code d'erreur de igc (énumération iga, 0 = réussi) : le jeu affiche son propre message.</summary>
        internal const int ErreurRenommer = 3;

        /// <summary>
        /// Renommer (D1b-41) : ihf { f1 ihd, f2 genre, f3 uuid ou nom, f4 nom ou uuid }. Lu dans le client :
        /// l'événement du service des préréglages qui porte (texte, texte) est le seul à construire un ihf.
        /// </summary>
        public const string Renommer = "ihf";

        internal static readonly (string Op, string Quoi)[] Routes =
            new (string Op, string Quoi)[]
            {
                (Ouvrir, "préréglages : ouvrir « Mes ensembles »"),
                (Creer, "préréglages : créer un ensemble"),
                (Appliquer, "préréglages : équiper un ensemble"),
                (FichePrereglage.ChoisirSorts, "préréglages : sorts d'un ensemble"),
                (FichePrereglage.PoserObjet, "préréglages : objet posé dans la fiche"),
                (FichePrereglage.PlacerPoints, "préréglages : points de caractéristiques de la fiche"),
                (FichePrereglage.LierTenue, "préréglages : tenue liée à un ensemble"),
                (Renommer, "préréglages : renommer un ensemble"),
                (Supprimer, "préréglages : supprimer un ensemble"),
                (Favori, "préréglages : ensemble favori"),
                (Icone, "préréglages : icône d'un ensemble"),
                (Choisir, "préréglages : ensemble choisi dans la fiche"),
                (Enregistrer, "préréglages : sauvegarder la fiche"),
                (Abandonner, "préréglages : annuler les modifications de la fiche"),
            };

        /// <summary>Préréglages allumés (réglage prereglages.actifs, oui par défaut).</summary>
        internal static bool Actifs()
        {
            try { return Reglages.ReglagesServeur.Booleen(ReglagesPrereglages.Actifs); } catch { return true; }
        }

        /// <summary>Nombre de préréglages permis par personnage (réglage prereglages.maximum, 1 à 50).</summary>
        internal static int MaximumActuel()
        {
            long v = MagasinPrereglages.Maximum;
            try { v = Reglages.ReglagesServeur.Entier(ReglagesPrereglages.Maximum); } catch { }
            return (int)Math.Clamp(v, 1, MagasinPrereglages.Maximum);
        }

        private static DatabaseManager.DbCharacter? Personnage(GameSession s)
            => s.HasCharacter ? DatabaseManager.GetCharacterById(s.CharacterId) : null;

        // ── Encodage ──

        /// <summary>
        /// Un préréglage, ihr { f1 aspects, f2 icône, f3 caractéristiques, f4 nom, f5 équipement, f6 date
        /// (DateTime.Parse du client), f7 sorts, f8 favori, f9 tenue liée, f10 uuid = l'identifiant de l'ensemble
        /// pour le jeu }. Sans <paramref name="etat"/> (hors du monde), ni bases, ni effets d'objets.
        /// </summary>
        internal static byte[] Corps(Prereglage p, byte[]? aspect, EtatDuPersonnage? etat = null)
        {
            var pb = Pb.New();
            if (aspect != null && aspect.Length > 0) pb.Bytes(1, Pb.New().Bytes(1, aspect).Bytes(3, aspect).Build());
            pb.VarIfNotZero(2, p.Icone);
            pb.Bytes(3, ContenuPrereglage.Caracteristiques(p, etat));
            pb.Str(4, p.Nom);
            foreach (var o in p.Objets.OrderBy(o => o.Position))
                pb.Msg(5, Pb.New().VarIfNotZero(1, o.Position).Msg(2, ContenuPrereglage.Objet(o, etat?.ObjetParUid(o.Uid)?.Effects)));
            pb.Str(6, p.ModifieLe.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            pb.Bytes(7, ContenuPrereglage.Sorts(p.Sorts ?? etat?.Sorts));
            if (p.Favori) pb.Var(8, 1);
            if (p.Tenue.Length > 0) pb.Str(9, p.Tenue);
            pb.Str(10, p.Uuid);
            return pb.Build();
        }

        internal static byte[] Liste_(IEnumerable<Prereglage> liste, byte[]? aspect, EtatDuPersonnage? etat = null)
        {
            var pb = Pb.New();
            foreach (var p in liste) pb.Bytes(1, Pb.New().Str(1, p.Uuid).Bytes(2, Corps(p, aspect, etat)).Build());
            return pb.Build();
        }

        private static byte[]? Aspect(DatabaseManager.DbCharacter perso)
        {
            try
            {
                var lxc = ConnectionProtocol.BuildLookChanged(perso);
                foreach (var f in ProtoMessage.Parse(lxc).Fields)
                    if (f.FieldNumber == 2 && f.WireType == 2) return f.BytesValue;
            }
            catch { }
            return null;
        }

        /// <summary>La photo du personnage de la session ; illisible : null (l'ensemble part sans bases).</summary>
        private static EtatDuPersonnage? Etat()
        {
            try { return EtatDuPersonnage.DeLaSession(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Préréglages] Fiche du personnage illisible ({ex.Message}) : ensembles sans leurs bases.");
                return null;
            }
        }

        /// <summary>Ce que le personnage porte maintenant (hors sac).</summary>
        internal static List<ObjetPrereglage> Porte()
            => Equipment.All.Where(i => Equipment.IsWorn(i.Position))
                            .Select(i => new ObjetPrereglage(i.Position, i.Uid, i.Template)).ToList();

        // ── Entrée en jeu ──

        public static async Task EntreeAsync(GameSession s)
        {
            var perso = Personnage(s);
            if (perso == null || !Actifs()) return;
            FichePrereglage.OublierTout(perso.Id);   // un brouillon ne survit pas à la connexion
            var liste = MagasinPrereglages.De(perso.Id);
            byte[] trame;
            using (SessionContext.Push(s)) trame = ConnectionProtocol.Push(Liste, Liste_(liste, Aspect(perso), Etat()));
            await s.SendAsync(trame);
            Console.WriteLine($"[Préréglages] Perso {perso.Id} : {liste.Count} préréglage(s) envoyé(s) (ihb).");
        }

        // ── Requêtes ──

        public static async Task RecevoirAsync(ContexteMessage m, string op)
        {
            var perso = Personnage(m.Session);
            if (perso == null) return;
            await TraiterAsync(m, op, perso);
        }

        internal static async Task TraiterAsync(ContexteMessage m, string op, DatabaseManager.DbCharacter perso)
        {
            var corps = ConnectionProtocol.ReadPayload(m.Payload, op);
            long id = ConnectionProtocol.RequestId(m.Payload);
            Console.WriteLine($"[Préréglages] {op} (id {id}) : {Decrire(corps)}");
            if (!Actifs())
            {
                Console.WriteLine($"[Préréglages] Coupés par le réglage {ReglagesPrereglages.Actifs} : {op} ignoré.");
                return;
            }
            switch (op)
            {
                case Creer: await CreerAsync(m, perso, corps, id); break;
                case Appliquer: await AppliquerAsync(m, perso, corps, id, DatabaseManager.WorldConnectionString); break;
                case Ouvrir: await MonPersonnageAsync(m, perso); break;
                case FichePrereglage.ChoisirSorts: await FichePrereglage.SortsAsync(m, perso.Id, corps, id); break;
                case FichePrereglage.PoserObjet: await FichePrereglage.PoserAsync(m, perso.Id, corps, id, Aspect(perso)); break;
                case FichePrereglage.PlacerPoints: await FichePrereglage.PointsAsync(m, perso.Id, corps, id); break;
                case FichePrereglage.LierTenue: await FichePrereglage.TenueAsync(m, perso.Id, corps, id, Aspect(perso)); break;
                case Renommer: await RenommerAsync(m, perso, corps, id); break;
                case Supprimer: await SupprimerAsync(m, perso, corps, id); break;
                case Favori: await FavoriAsync(m, perso, corps, id); break;
                case Icone: await IconeAsync(m, perso, corps, id); break;
                case Choisir: await ChoisirAsync(m, perso, corps, id); break;
                case Enregistrer: await EnregistrerAsync(m, perso, corps, id); break;
                case Abandonner: await AbandonnerAsync(m, perso, corps, id); break;
                default: break;
            }
        }

        /// <summary>
        /// Les deux textes d'un ihf : celui qui est l'uuid d'un des préréglages du personnage est l'uuid,
        /// l'autre le nouveau nom. (null, null) si aucun ne correspond.
        /// </summary>
        internal static (string? Uuid, string? Nom) LireRenommage(byte[]? corps, ICollection<string> uuids)
        {
            var textes = new List<string>();
            if (corps != null)
                foreach (var f in ProtoMessage.Parse(corps).Fields)
                    if (f.WireType == 2 && f.FieldNumber is 3 or 4)
                        textes.Add(Encoding.UTF8.GetString(f.BytesValue));
            string? uuid = textes.FirstOrDefault(uuids.Contains);
            if (uuid == null) return (null, null);
            string? nom = textes.FirstOrDefault(t => !ReferenceEquals(t, uuid) && t != uuid);
            return (uuid, nom);
        }

        private static async Task RenommerAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            var siens = MagasinPrereglages.De(perso.Id);
            var (uuid, nom) = LireRenommage(corps, siens.Select(p => p.Uuid).ToHashSet());
            bool fait = uuid != null && nom != null && MagasinPrereglages.Renommer(perso.Id, uuid, nom);
            Console.WriteLine(fait
                ? $"[Préréglages] Perso {perso.Id} : {uuid} renommé « {nom} »."
                : $"[Préréglages] Perso {perso.Id} : renommage refusé ({uuid ?? "uuid inconnu"}).");
            // igc { f1 = 0 } : le jeu met le nouveau nom dans la fiche ouverte (OnPresetNameUpdated).
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseRenommer, ReponseRenommage(fait), id));
            // D1b-98 : igc ne touche pas la liste « Mes ensembles » du jeu (eqq.bbfq ne fait que lancer chk) :
            // la tuile gardait l'ancien nom jusqu'à la reconnexion. La liste entière (ihb) suit.
            // D1b-99 : pour le jeu, un nom changé dans la fiche n'est qu'une modification en cours (chk ne change
            // que la copie de travail ; le titre et la liste attendent « Sauvegarder »). Ici le nom est déjà
            // gardé : on le montre tout de suite (réglage prereglages.renommage_direct).
            if (fait) await MontrerRenommageAsync(m, perso, uuid!);
        }

        /// <summary>
        /// Le nouveau nom tout de suite dans la fiche et dans « Mes ensembles » (étape D1b-99). Aucun message du
        /// serveur sans demande ne redessine la fiche, sauf igk (création, eqq.bbfi) : il ajoute l'ensemble à la
        /// liste et lance cgr, que la fiche (OnPresetCreated → SelectBuild : titre et champ du nom) et la liste
        /// (OnPresetCreated → FillView) écoutent. On pousse donc la liste sans l'ensemble renommé (ihb remplace
        /// la liste du jeu), puis l'ensemble renommé par igk : il est une seule fois dans la liste, sous son
        /// nouveau nom, et la fiche n'a plus de modification en cours. Réglage coupé : la liste entière (ihb).
        /// </summary>
        private static async Task MontrerRenommageAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, string uuid)
        {
            var tous = MagasinPrereglages.De(perso.Id);
            var renomme = tous.FirstOrDefault(p => p.Uuid == uuid);
            // D1b-133 : avec des modifications en cours, igk les effacerait de la fiche sans qu'elles soient annulées :
            // le nom attend « Sauvegarder », comme dans le jeu.
            if (FichePrereglage.AUnBrouillon(perso.Id, uuid)) return;
            if (renomme == null || !RenommageDirect()) { await RenvoyerListeAsync(m, perso); return; }
            var aspect = Aspect(perso);
            foreach (var trame in TramesRenommage(tous, renomme, aspect, Etat())) await m.EnvoyerAsync(trame);
            Console.WriteLine($"[Préréglages] Perso {perso.Id} : « {renomme.Nom} » montré tout de suite (ihb sans lui, puis igk).");
        }

        /// <summary>Les deux messages poussés après un renommage : ihb (les autres ensembles), puis igk (le renommé).</summary>
        internal static IEnumerable<byte[]> TramesRenommage(IReadOnlyList<Prereglage> tous, Prereglage renomme, byte[]? aspect,
                                                            EtatDuPersonnage? etat = null)
        {
            yield return ConnectionProtocol.Push(Liste, Liste_(tous.Where(p => p.Uuid != renomme.Uuid), aspect, etat));
            yield return ConnectionProtocol.Push(Cree, Creation(renomme, aspect, etat));
        }

        /// <summary>Renommage montré tout de suite (réglage prereglages.renommage_direct, oui par défaut).</summary>
        internal static bool RenommageDirect()
        {
            try { return Reglages.ReglagesServeur.Booleen(ReglagesPrereglages.RenommageDirect); } catch { return true; }
        }

        /// <summary>
        /// « Sauvegarder » : ihs { f2 uuid } → iim { f2 réussi } (étape D1b-99). Ce que la fiche change ici est déjà
        /// gardé à chaque geste (nom : ihf, icône : iid, favori : ihw) ; la date de l'ensemble avance. Un uuid qui
        /// n'est pas à lui : iim { f2 = 0 } (le jeu ne change rien).
        /// </summary>
        private static async Task EnregistrerAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            string uuid = LireTexte(corps, 2);
            var p = uuid.Length > 0 ? MagasinPrereglages.Un(perso.Id, uuid) : null;
            bool fait = p != null && FichePrereglage.Garder(perso.Id, uuid);
            Console.WriteLine(fait
                ? $"[Préréglages] Perso {perso.Id} : « {p!.Nom} » sauvegardé ({uuid})."
                : $"[Préréglages] Perso {perso.Id} : sauvegarde refusée ({(uuid.Length > 0 ? uuid : "uuid absent")}).");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseEnregistrer, ReponseSauvegarde(fait), id));
            var icones = EtatModules.SiPresent<IconesEnAttente>(m.Session);
            if (fait && icones?.Contains(uuid) == true)
            {
                await MontrerIconeAsync(m, perso, uuid);
                icones.Remove(uuid);
            }
        }

        /// <summary>Les ensembles dont l'icône a changé depuis le dernier « Sauvegarder ».</summary>
        private sealed class IconesEnAttente : HashSet<string> { }

        /// <summary>
        /// La barre « Équiper un ensemble » de l'inventaire (étape D1b-133, INV-349, vu en jeu) : à iim, elle se
        /// redessine avant que la fiche ait rangé l'ensemble dans la liste du jeu, et gardait l'ancienne icône.
        /// Elle n'écoute sinon que créé, mis à jour et supprimé : on pousse donc la paire du renommage (D1b-99,
        /// ihb sans lui puis igk), seulement quand l'icône a changé car la tuile passe en fin de liste.
        /// </summary>
        private static async Task MontrerIconeAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, string uuid)
        {
            var tous = MagasinPrereglages.De(perso.Id);
            var change = tous.FirstOrDefault(p => p.Uuid == uuid);
            if (change == null) return;
            foreach (var trame in TramesRenommage(tous, change, Aspect(perso), Etat())) await m.EnvoyerAsync(trame);
        }

        /// <summary>iim { f2 réussi } ; échec : iim { } (f2 = 0).</summary>
        internal static byte[] ReponseSauvegarde(bool fait) => fait ? Pb.New().Var(2, 1).Build() : Array.Empty<byte>();

        /// <summary>
        /// « Annuler les modifications » : igo { f1 uuid } → iie { f1 ihr gardé, f2 réussi } (étape D1b-99) : la fiche
        /// revient à l'ensemble tel qu'il est gardé. Un uuid qui n'est pas à lui : iie { } (le jeu ne change rien).
        /// </summary>
        private static async Task AbandonnerAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            string uuid = LireTexte(corps, 1);
            FichePrereglage.Oublier(perso.Id, uuid);
            var p = uuid.Length > 0 ? MagasinPrereglages.Un(perso.Id, uuid) : null;
            Console.WriteLine(p == null
                ? $"[Préréglages] Perso {perso.Id} : annulation refusée ({(uuid.Length > 0 ? uuid : "uuid absent")})."
                : $"[Préréglages] Perso {perso.Id} : modifications de « {p.Nom} » annulées ({uuid}).");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseAbandonner, ReponseAbandon(p, p == null ? null : Aspect(perso), p == null ? null : Etat()), id));
            if (p != null) EtatModules.SiPresent<IconesEnAttente>(m.Session)?.Remove(uuid);
        }

        /// <summary>iie { f1 ihr, f2 réussi } ; échec : iie { }.</summary>
        internal static byte[] ReponseAbandon(Prereglage? p, byte[]? aspect, EtatDuPersonnage? etat = null)
            => p == null ? Array.Empty<byte>() : Pb.New().Bytes(1, Corps(p, aspect, etat)).Var(2, 1).Build();

        /// <summary>La liste entière (ihb), comme à l'entrée en jeu : le jeu refait ses tuiles.</summary>
        private static Task RenvoyerListeAsync(ContexteMessage m, DatabaseManager.DbCharacter perso)
            => m.EnvoyerAsync(ConnectionProtocol.Push(Liste, Liste_(MagasinPrereglages.De(perso.Id), Aspect(perso), Etat())));

        /// <summary>
        /// « Mon personnage », demandé à l'ouverture : ifg → ifz { f1 ihr } (eqq.bbfe → OnPresetPlayerState).
        /// Sans réponse, la fenêtre gardait des caractéristiques d'exemple.
        /// </summary>
        private static async Task MonPersonnageAsync(ContexteMessage m, DatabaseManager.DbCharacter perso)
        {
            var etat = Etat();
            var moi = new Prereglage("", perso.Id, m.Session.State.CharacterName ?? "", 0, Porte(), DateTime.UtcNow, 0)
            {
                Points = etat?.Points, Sorts = etat?.Sorts,
            };
            await m.EnvoyerAsync(ConnectionProtocol.Push(FichePrereglage.EtatDuMoment,
                Pb.New().Bytes(1, Corps(moi, Aspect(perso), etat)).Build()));
        }

        /// <summary>
        /// Ensemble choisi dans la fiche : iin { f1 uuid } → ihz { f1 réussi, f4 ihr } (D1b-98). Un uuid qui n'est
        /// pas à lui : ihz { f1 = 0 } (le jeu le traite comme un échec).
        /// </summary>
        private static async Task ChoisirAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            string uuid = LireTexte(corps, 1);
            FichePrereglage.Oublier(perso.Id, uuid);   // la fiche s'ouvre sur l'ensemble gardé
            var p = uuid.Length > 0 ? MagasinPrereglages.Un(perso.Id, uuid) : null;
            Console.WriteLine(p == null
                ? $"[Préréglages] Perso {perso.Id} : choix de {uuid} refusé (pas un de ses ensembles)."
                : $"[Préréglages] Perso {perso.Id} : « {p.Nom} » choisi dans la fiche ({uuid}).");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseChoisir, ReponseChoix(p, p == null ? null : Aspect(perso), p == null ? null : Etat()), id));
        }

        /// <summary>ihz { f1 réussi, f4 ihr } ; échec : ihz { } (f1 = 0).</summary>
        internal static byte[] ReponseChoix(Prereglage? p, byte[]? aspect, EtatDuPersonnage? etat = null)
            => p == null ? Array.Empty<byte>() : Pb.New().Var(1, 1).Bytes(4, Corps(p, aspect, etat)).Build();

        /// <summary>igc { f1 iga } : 0 (rien à écrire) = réussi, sinon un code d'erreur.</summary>
        internal static byte[] ReponseRenommage(bool fait)
            => fait ? Array.Empty<byte>() : Pb.New().Var(1, ErreurRenommer).Build();

        /// <summary>Le texte d'un champ (premier trouvé), "" sinon.</summary>
        internal static string LireTexte(byte[]? corps, int champ)
        {
            if (corps != null)
                foreach (var f in ProtoMessage.Parse(corps).Fields)
                    if (f.FieldNumber == champ && f.WireType == 2) return Encoding.UTF8.GetString(f.BytesValue);
            return "";
        }

        /// <summary>Le nombre d'un champ (premier trouvé), 0 sinon.</summary>
        internal static long LireNombre(byte[]? corps, int champ)
        {
            if (corps != null)
                foreach (var f in ProtoMessage.Parse(corps).Fields)
                    if (f.FieldNumber == champ && f.WireType == 0) return (long)f.VarIntValue;
            return 0;
        }

        /// <summary>Corbeille : iiy { f1 uuid } → ihc { f1 succès } ; le jeu retire alors la tuile (OnPresetDeleted).</summary>
        private static async Task SupprimerAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            string uuid = LireTexte(corps, 1);
            bool fait = uuid.Length > 0 && MagasinPrereglages.Supprimer(perso.Id, uuid);
            if (fait)
            {
                FichePrereglage.Oublier(perso.Id, uuid);
                EtatModules.SiPresent<IconesEnAttente>(m.Session)?.Remove(uuid);
            }
            Console.WriteLine(fait
                ? $"[Préréglages] Perso {perso.Id} : {uuid} supprimé."
                : $"[Préréglages] Perso {perso.Id} : suppression refusée ({uuid}).");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseSupprimer, Pb.New().Var(1, fait ? 1 : 0).Build(), id));
            // D1b-98 : la tuile restait dans la liste ouverte jusqu'à la réouverture ; la liste entière (ihb) suit.
            if (fait) await RenvoyerListeAsync(m, perso);
        }

        /// <summary>Étoile : ihw { f1 favori, f2 uuid } → igv (le jeu pose l'étoile qu'il a demandée, il ne lit pas la réponse).</summary>
        private static async Task FavoriAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            string uuid = LireTexte(corps, 2);
            bool favori = LireNombre(corps, 1) != 0;
            bool fait = uuid.Length > 0 && MagasinPrereglages.ChangerFavori(perso.Id, uuid, favori);
            Console.WriteLine($"[Préréglages] Perso {perso.Id} : {uuid} favori = {favori} ({(fait ? "gardé" : "inconnu")}).");
            // Ensemble inconnu : pas de réponse, le jeu ne change rien.
            if (fait) await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseFavori, Array.Empty<byte>(), id));
        }

        /// <summary>Icône : iid { f2 uuid, f4 icône } → iir { f3 succès } ; le jeu change l'icône de la tuile.</summary>
        private static async Task IconeAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            string uuid = LireTexte(corps, 2);
            int icone = (int)LireNombre(corps, 4);
            var p = uuid.Length > 0 ? MagasinPrereglages.Un(perso.Id, uuid) : null;
            bool fait = p != null && (p.Icone == icone || MagasinPrereglages.ChangerIcone(perso.Id, uuid, icone));
            if (fait && p!.Icone != icone) EtatModules.De<IconesEnAttente>(m.Session).Add(uuid);
            Console.WriteLine($"[Préréglages] Perso {perso.Id} : {uuid} icône {icone} ({(fait ? "gardée" : "refusée")}).");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseIcone, Pb.New().Var(3, fait ? 1 : 0).Build(), id));
        }

        /// <summary>Création réussie, poussée au jeu : igk { f1 = igi { f1 = ihr } } (eqq.bbfi l'ajoute à la liste).</summary>
        internal static byte[] Creation(Prereglage p, byte[]? aspect, EtatDuPersonnage? etat = null)
            => Pb.New().Bytes(1, Pb.New().Bytes(1, Corps(p, aspect, etat)).Build()).Build();

        private static async Task CreerAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps, long id)
        {
            string nom = "";
            int icone = 0;
            if (corps != null)
                foreach (var f in ProtoMessage.Parse(corps).Fields)
                {
                    if (f.FieldNumber == 4 && f.WireType == 2) nom = Encoding.UTF8.GetString(f.BytesValue);
                    else if (f.FieldNumber == 2 && f.WireType == 0) icone = (int)f.VarIntValue;
                }
            if (MagasinPrereglages.De(perso.Id).Count >= MaximumActuel())
            {
                Console.WriteLine($"[Préréglages] Perso {perso.Id} : {MaximumActuel()} déjà, refusé.");
                return;
            }
            // D1b-133 : « Dupliquer » (igp f1 { f1 { uuid } }) copie l'ensemble, pas ce qui est porté.
            string source = ContenuPrereglage.UuidADupliquer(corps);
            var modele = source.Length > 0 ? MagasinPrereglages.Un(perso.Id, source) : null;
            if (source.Length > 0 && modele == null)
            {
                Console.WriteLine($"[Préréglages] Perso {perso.Id} : dupliquer {source} : pas un de ses ensembles.");
                return;
            }
            var etat = Etat();
            var p = modele != null
                ? MagasinPrereglages.Creer(perso.Id, Guid.NewGuid().ToString(), nom, icone, modele.Objets, modele.Points, modele.Sorts, modele.Tenue)
                : MagasinPrereglages.Creer(perso.Id, Guid.NewGuid().ToString(), nom, icone, Porte(), etat?.Points, etat?.Sorts);
            Console.WriteLine($"[Préréglages] Perso {perso.Id} : « {p.Nom} » créé ({p.Uuid}, {p.Objets.Count} objet(s)).");
            // D1b-62 : igk ajoute l'ensemble à la liste du jeu sans reconnexion ; la liste entière (ihb) suit,
            // comme avant (D1b-16), pour le cas où.
            var aspect = Aspect(perso);
            await m.EnvoyerAsync(ConnectionProtocol.Push(Cree, Creation(p, aspect, etat)));
            await m.EnvoyerAsync(ConnectionProtocol.Push(Liste, Liste_(MagasinPrereglages.De(perso.Id), aspect, etat)));
        }

        /// <summary>
        /// Équiper un préréglage (iio { f1 uuid, … }) : chaque objet enregistré revient à sa place,
        /// avec les mêmes contrôles qu'à la main (niveau, conditions, combat). Réponse ihq : f1 iho {} = réussi
        /// (le jeu écrit « ensemble équipé » et marque la tuile), f2 = code d'erreur.
        /// </summary>
        internal static async Task AppliquerAsync(ContexteMessage m, DatabaseManager.DbCharacter perso, byte[]? corps,
                                                  long id, string connexion)
        {
            string uuid = LireTexte(corps, 1);
            var p = MagasinPrereglages.Un(perso.Id, uuid);
            var e = m.Session.State;
            bool fait = false;
            if (p != null && m.Stream != null && !e.IsInFight
                && FightHandler.FightOf(e.CharacterId)?.State != World.Fights.FightState.Ongoing)
            {
                if (!FichePrereglage.PreparerPoints(p, e, out var repartition, out long prix))
                {
                    if (prix > 0)
                        await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(
                            Reglages.TextesReglages.Get(e.Language, "remise.pas_assez", prix))));
                }
                else
                {
                    fait = await AppliquerEquipementAsync(m, p, repartition, connexion);
                }
            }
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseAppliquer, ReponseEquipement(fait), id));
        }

        private static async Task<bool> AppliquerEquipementAsync(ContexteMessage m, Prereglage p,
                                                                FichePrereglage.Repartition? repartition,
                                                                string connexion)
        {
            var e = m.Session.State;
            var dejaPortes = Equipment.All.Where(o => Equipment.IsWorn(o.Position)).ToArray();
            var ensemble = new List<(Equipment.Item Objet, int Position)>();
            var places = new HashSet<int>();
            var uids = new HashSet<long>();
            foreach (var o in p.Objets)
            {
                if (!Equipment.IsWorn(o.Position) || !places.Add(o.Position) || !uids.Add(o.Uid)) return false;
                var objet = Equipment.ByUid(o.Uid);
                if (objet == null) return false;
                ensemble.Add((objet, o.Position));
            }
            if (!ControleEquipement.EnsembleValide(e, repartition?.Points, ensemble)) return false;

            var portes = ensemble.Select(x => x.Objet.Uid).ToHashSet();
            var mouvements = dejaPortes.Where(o => !portes.Contains(o.Uid)).Select(o => (Objet: o, Position: Equipment.Bag))
                .Concat(ensemble.Where(x => x.Objet.Position != x.Position)).ToList();
            // D1b-155 : d'une pile, une seule unité est portée, comme à la main (D1b-134) ; le reste part au sac.
            var partages = new Dictionary<long, DeplacementEquipement.Partage>();
            foreach (var (objet, position) in mouvements)
                if (DeplacementEquipement.PreparerPartage(objet, position) is { } partage) partages[objet.Uid] = partage;
            var separees = new Dictionary<long, DeplacementEquipement.Separation>();
            var restes = new List<DeplacementEquipement.Reste>();
            if (!EnregistrerEquipement(connexion, e, mouvements, repartition, partages, separees, restes)) return false;

            foreach (var (objet, position) in mouvements)
            {
                if (separees.ContainsKey(objet.Uid)) objet.Quantity = 1;
                Equipment.Move(objet.Uid, position);
                Equipment.RememberWorn(objet.Uid, position, objet.Effects);
            }
            if (repartition != null) FichePrereglage.Repartir(e, repartition);
            foreach (var (objet, position) in mouvements)
                EquipmentHandler.Journaliser(objet.Uid, position, true, m.Session.AccountId, Array.Empty<long>());

            foreach (var (objet, position) in mouvements)
            {
                if (separees.ContainsKey(objet.Uid))
                    await m.EnvoyerAsync(PilesAffichees.Total(objet.Uid, 1));
                await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Ivq, Pb.New().Var(1, objet.Uid).Var(2, position).Build()));
            }
            foreach (var reste in restes)
            {
                await m.EnvoyerAsync(DeplacementEquipement.SuivreLeReste(reste));
                Console.WriteLine($"[Préréglages] Pile portée par « {p.Nom} » : 1 équipé, {reste.Quantite} au sac ({reste.Arrivee.Uid}).");
            }
            // Ce qui vient de quitter un emplacement rejoint sa pile, comme à la main.
            foreach (var (objet, position) in mouvements)
                if (position == Equipment.Bag)
                    foreach (var trame in DeplacementEquipement.RangerDansSaPile(objet))
                        await m.EnvoyerAsync(trame);
            if (repartition is { Prix: > 0 })
                await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Ivf, ConnectionProtocol.BuildKamas(e.Kamas)));
            if (mouvements.Count > 0)
                await EquipmentHandler.RafraichirAsync(m.Stream!, true, m.Session.AccountId);
            else if (repartition != null)
            {
                await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max())));
                await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }
            await FichePrereglage.AppliquerSortsAsync(m, p);
            await FichePrereglage.AppliquerTenueAsync(m, p);
            Console.WriteLine($"[Préréglages] Perso {p.Personnage} : « {p.Nom} » ({mouvements.Count} déplacement(s)).");
            return true;
        }

        private static bool EnregistrerEquipement(string connexion, SessionState e,
            IReadOnlyList<(Equipment.Item Objet, int Position)> mouvements, FichePrereglage.Repartition? r,
            IReadOnlyDictionary<long, DeplacementEquipement.Partage> partages,
            Dictionary<long, DeplacementEquipement.Separation> separees, List<DeplacementEquipement.Reste> restes)
        {
            if (mouvements.Count == 0 && r == null) return true;
            using var c = new SqliteConnection(connexion);
            try
            {
                c.Open();
                using var t = c.BeginTransaction();
                foreach (var (objet, position) in mouvements)
                {
                    if (partages.TryGetValue(objet.Uid, out var partage))
                    {
                        var separee = DeplacementEquipement.PoserUneUnite(c, t, e.CharacterId, objet.Uid, position,
                                                                          objet.Position, partage);
                        if (separee == null) { separees.Clear(); return false; }
                        separees[objet.Uid] = separee;
                    }
                    else if (!DatabaseManager.SaveItemPosition(c, t, objet.Uid, position, e.CharacterId, objet.Position))
                    {
                        separees.Clear();
                        return false;
                    }
                }
                // Les restes après toutes les pièces : aucun ne rejoint une ligne que l'ensemble porte.
                foreach (var separee in separees.Values)
                    if (DeplacementEquipement.RangerLeReste(c, t, e.CharacterId, separee) is { } reste) restes.Add(reste);

                if (r != null)
                {
                    using var q = c.CreateCommand();
                    q.Transaction = t;
                    q.CommandText = @"UPDATE Characters SET Strength = $str, Vitality = $vit, Wisdom = $wis,
                        Chance = $cha, Agility = $agi, Intelligence = $int, RemainingPoints = $pts,
                        Kamas = CASE WHEN $prix > 0 THEN $k ELSE Kamas END
                        WHERE Id = $p;";
                    q.Parameters.AddWithValue("$str", r.Points[Carac.Strength]);
                    q.Parameters.AddWithValue("$vit", r.Points[Carac.Vitality]);
                    q.Parameters.AddWithValue("$wis", r.Points[Carac.Wisdom]);
                    q.Parameters.AddWithValue("$cha", r.Points[Carac.Chance]);
                    q.Parameters.AddWithValue("$agi", r.Points[Carac.Agility]);
                    q.Parameters.AddWithValue("$int", r.Points[Carac.Intelligence]);
                    q.Parameters.AddWithValue("$pts", r.Restants);
                    q.Parameters.AddWithValue("$prix", r.Prix);
                    q.Parameters.AddWithValue("$k", e.Kamas - r.Prix);
                    q.Parameters.AddWithValue("$p", e.CharacterId);
                    if (q.ExecuteNonQuery() != 1) return false;
                }
                t.Commit();
                return true;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
            {
                separees.Clear();
                restes.Clear();
                Console.WriteLine($"[Préréglages] Équipement du personnage {e.CharacterId} refusé : {ex.Message}");
                return false;
            }
        }

        /// <summary>ihq : f1 iho {} (vide) = réussi ; f2 = code d'erreur (énumération ihk).</summary>
        internal static byte[] ReponseEquipement(bool reussi)
            => reussi ? Pb.New().EmptyMsg(1).Build() : Pb.New().Var(2, ErreurAppliquer).Build();

        /// <summary>Un message protobuf en clair, sous-messages compris (journal).</summary>
        public static string Decrire(byte[]? corps, int profondeur = 0)
        {
            if (corps == null || corps.Length == 0) return "{}";
            if (profondeur > 6) return $"<{corps.Length} o>";
            var morceaux = new List<string>();
            try
            {
                foreach (var f in ProtoMessage.Parse(corps).Fields)
                {
                    if (f.WireType == 0) morceaux.Add($"f{f.FieldNumber}={f.VarIntValue}");
                    else if (f.WireType == 2)
                    {
                        string t = Encoding.UTF8.GetString(f.BytesValue);
                        bool lisible = t.Length > 0 && t.All(ch => !char.IsControl(ch)) && !t.Contains('�');
                        string sous;
                        try { sous = Decrire(f.BytesValue, profondeur + 1); } catch { sous = $"<{f.BytesValue.Length} o>"; }
                        morceaux.Add(lisible ? $"f{f.FieldNumber}=\"{t}\"" : $"f{f.FieldNumber}{sous}");
                    }
                    else morceaux.Add($"f{f.FieldNumber}(w{f.WireType})");
                }
            }
            catch { return $"<{corps.Length} o>"; }
            return "{ " + string.Join(", ", morceaux) + " }";
        }
    }
}

namespace Astresang.Server.Ajouts.Prereglages
{
    /// <summary>Les réglages des préréglages d'équipement.</summary>
    internal sealed class ReglagesPrereglages : Reglages.IDeclareReglages
    {
        public const string Actifs = "prereglages.actifs";
        public const string Maximum = "prereglages.maximum";
        public const string RenommageDirect = "prereglages.renommage_direct";

        public IEnumerable<Reglages.Reglage> Declarer()
        {
            yield return Reglages.Reglage.OuiNon(Actifs, "Préréglages",
                "Préréglages d'équipement (fenêtre « Ensembles ») : non = la liste n'est plus envoyée et les demandes sont ignorées.", true);
            yield return Reglages.Reglage.Nombre(Maximum, "Préréglages",
                "Nombre de préréglages d'équipement qu'un personnage peut garder.", MagasinPrereglages.Maximum, 1, MagasinPrereglages.Maximum);
            yield return Reglages.Reglage.OuiNon(RenommageDirect, "Préréglages",
                "Un ensemble renommé dans sa fiche montre son nouveau nom tout de suite (titre de la fiche et « Mes ensembles ») ; non = comme le jeu officiel, le nom attend « Sauvegarder ».", true);
        }
    }
}
