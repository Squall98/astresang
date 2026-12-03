using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Utiliser un objet du sac (étape D1b-11) : double clic, ou « Utiliser » dans le menu.
    ///
    ///   client   iuu { f3: uid }   (mesuré le 28/10/2026 avec une Potion de Rappel ; f1 et f2 notés au journal)
    ///
    /// La règle est dans <see cref="UsageObjets"/> ; ici : lire le message, vérifier que l'objet est
    /// à lui et dans le sac, appliquer, retirer un exemplaire et le dire au jeu comme une destruction
    /// (ium ou iua avec la quantité, puis iun les pods), la fiche (kub) et les messages du jeu (lqn).
    /// La téléportation (potion de rappel) se fait en dernier, l'objet déjà retiré.
    /// </summary>
    public static class ItemUseHandler
    {
        /// <summary>Le message « utiliser un objet » du client 3.6.10.11.</summary>
        public const string Message = "iuu";

        /// <summary>Le réglage qui coupe l'usage (retour à avant : rien ne se passe).</summary>
        public const string ReglageActif = "objets.usage";
        public const string ReglagePlafond = "objets.plafond_parchemins";

        /// <summary>Ce que porte un iuu : f1, f2 (bruts, pas encore mesurés) et f3, l'uid.</summary>
        public readonly record struct Demande(long Uid, long F1, byte[]? F2);

        public static Demande Lire(byte[] iuu)
        {
            long uid = 0, f1 = 0;
            byte[]? f2 = null;
            try
            {
                foreach (var f in ProtoMessage.Parse(iuu).Fields)
                {
                    if (f.FieldNumber == 3 && f.WireType == 0) uid = (long)f.VarIntValue;
                    else if (f.FieldNumber == 1 && f.WireType == 0) f1 = (long)f.VarIntValue;
                    else if (f.FieldNumber == 2 && f.WireType == 2) f2 = f.BytesValue;
                }
            }
            catch { }
            return new Demande(uid, f1, f2);
        }

        public static async Task UseAsync(GameSession session, NetworkStream? stream, byte[] payload)
        {
            byte[]? iuu = ConnectionProtocol.ReadPayload(payload, Message);
            if (iuu == null) return;
            var demande = Lire(iuu);
            if (demande.F1 != 0 || demande.F2 != null)
                Console.WriteLine($"[Objets] iuu avec f1={demande.F1} f2={(demande.F2 == null ? "-" : Convert.ToHexString(demande.F2))} (à mesurer).");

            await UtiliserAsync(session, stream, demande.Uid, 1);
        }

        // ─── « Utiliser plusieurs » (étape D1b-49) ─────────────────────────────────────────────

        /// <summary>
        /// Le message « utiliser plusieurs » du client 3.6.10.11 : <c>ivs { f1, f2 }</c>, deux entiers, l'uid
        /// et la quantité (Dofus 2 : ObjectUseMultipleMessage). Le client l'envoie des mêmes endroits que
        /// <c>iuu</c> (indice du client : mêmes méthodes). Mesuré en jeu le 08/11/2026 : f1 = uid, f2 = quantité
        /// (<c>08BD94EBDC031003</c>) ; par prudence, celui des deux qui est un objet du joueur est l'uid.
        /// </summary>
        public const string MessagePlusieurs = "ivs";

        /// <summary>Un usage multiple ne dépasse jamais ce nombre (la pile, et ce plafond).</summary>
        public const int PlusieursMaximum = 1000;

        public static (long Uid, int Quantite) LirePlusieurs(byte[] ivs, Func<long, bool> estAMoi)
        {
            long a = 0, b = 0;
            try
            {
                foreach (var f in ProtoMessage.Parse(ivs).Fields)
                {
                    if (f.FieldNumber == 1 && f.WireType == 0) a = (long)f.VarIntValue;
                    else if (f.FieldNumber == 2 && f.WireType == 0) b = (long)f.VarIntValue;
                }
            }
            catch { }
            if (a > 0 && estAMoi(a)) return (a, (int)Math.Clamp(b, 0, int.MaxValue));
            if (b > 0 && estAMoi(b)) return (b, (int)Math.Clamp(a, 0, int.MaxValue));
            return (0, 0);
        }

        public static async Task UsePlusieursAsync(GameSession session, NetworkStream? stream, byte[] payload)
        {
            byte[]? ivs = ConnectionProtocol.ReadPayload(payload, MessagePlusieurs);
            if (ivs == null) return;
            var (uid, quantite) = LirePlusieurs(ivs, u => Equipment.ByUid(u) != null);
            Console.WriteLine($"[Objets] ivs {Convert.ToHexString(ivs)} : objet {uid}, {quantite} fois.");
            if (uid == 0 || quantite <= 0) return;
            await UtiliserAsync(session, stream, uid, Math.Min(quantite, PlusieursMaximum));
        }

        /// <summary>Utilise l'objet jusqu'à <paramref name="fois"/> fois ; s'arrête au premier refus.</summary>
        public static async Task<int> UtiliserAsync(GameSession session, NetworkStream? stream, long uid, int fois)
        {
            int faits = 0;
            // Plusieurs fois : les messages attendent la fin et partent regroupés, une ligne par sorte
            // (étape D1b-134, G170 : 20 pains donnaient 20 lignes « Vous avez récupéré … »).
            var messages = fois > 1 ? new List<MessageJeu>() : null;
            var avis = fois > 1 ? new List<AvisUsage>() : null;
            for (int i = 0; i < fois; i++)
            {
                if (!await UneFoisAsync(session, stream, uid, messages, avis)) break;
                faits++;
            }
            if (messages != null && avis != null)
            {
                var groupes = MessagesRegroupes.Regrouper(messages);
                foreach (var m in groupes) await EnvoyerAsync(session, stream, m);
                var avisGroupes = MessagesRegroupes.Regrouper(avis);
                foreach (var a in avisGroupes) await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(a.Ecrire())));
                Console.WriteLine($"[Objets] Utiliser plusieurs : {faits} sur {fois}, {messages.Count + avis.Count} messages en " +
                                  $"{groupes.Count + avisGroupes.Count} ligne(s).");
            }
            return faits;
        }

        private static async Task<bool> UneFoisAsync(GameSession session, NetworkStream? stream, long uidDemande,
                                                    List<MessageJeu>? enAttente = null, List<AvisUsage>? avisEnAttente = null)
        {
            var moi = SessionContext.State;
            var objet = uidDemande == 0 ? null : Equipment.ByUid(uidDemande);
            if (objet == null)
            {
                Console.WriteLine($"[Objets] {moi.CharacterName} veut utiliser {uidDemande}, qui n'est pas à lui.");
                return false;
            }
            if (Equipment.IsWorn(objet.Position) || objet.Quantity <= 0) return false;

            if (!Reglages.ReglagesServeur.Booleen(ReglageActif))
            {
                NoterSansEffet(objet.Template, uidDemande);
                return false;
            }

            // Les effets du modèle avec leurs dés (étape D1b-49) : l'objet du sac ne garde qu'un nombre
            // par effet ([209, 289] pour un sac de 50 blés : la quantité est perdue). Un consommable ne
            // se forgemage pas : le modèle fait foi ; sans modèle lisible, ceux de l'objet.
            IReadOnlyList<Equipment.ItemEffect> effets = EffetsDuModele(objet.Template) ?? (IReadOnlyList<Equipment.ItemEffect>)objet.Effects;
            if (effets.Count == 0 && DatabaseManager.TryGetItemTemplateEffects(objet.Template, out string brut))
                effets = Equipment.ParseEffects(brut);
            // Étape D1b-242 : l'objet du kit de départ (réglage kit_depart.objet) donne le contenu choisi au panel.
            if (Ajouts.Objets.KitDepart.EstLeKit(objet.Template)) effets = Ajouts.Objets.KitDepart.EffetsDuKit;
            // Étape D1b-235 (DV.214) : un objet qui lance sa quête au double-clic sans effet 34 dans le client (Carte Rongée).
            effets = Ajouts.Objets.ObjetsLancentQuete.Completer(objet.Template, effets);
            // Étape D1b-305 : données d'usage absentes du client, effets supposés (datos/objets_supposes.json).
            effets = Ajouts.Objets.ObjetsSupposes.Completer(objet.Template, effets);

            // Ce que le personnage a déjà (étape D1b-61) : attitudes, titres, ornements, sorts.
            string criteres = Criteres(objet.Template);
            if (effets.Any(e => e.Effect == ChoixObjets.Effet))
            {
                await ChoixObjets.OuvrirAsync(session, stream, objet, effets, criteres);
                return false;   // Aucun exemplaire utilisé. En usage multiple, une seule fenêtre s'ouvre.
            }
            if (BoursesObjets.LotDuModele(objet.Template, effets, criteres) is { } lot)
            {
                if (moi.IsInFight)
                {
                    if (enAttente != null) enAttente.Add(MessageJeu.ImpossibleEnCombat);
                    else await EnvoyerAsync(session, stream, MessageJeu.ImpossibleEnCombat);
                    return false;
                }
                if (stream == null || objet.Position != Equipment.Bag
                    || !await WorkshopHandler.EchangerObjetAsync(session, stream, objet, lot.Modele, lot.Quantite))
                    return false;

                var message = MessageJeu.ObjetObtenu(lot.Quantite, lot.Modele);
                if (enAttente != null) enAttente.Add(message);
                else await EnvoyerAsync(session, stream, message);
                Console.WriteLine($"[Objets] {moi.CharacterName} utilise {objet.Template} : objet {lot.Modele} x{lot.Quantite}.");
                return true;
            }
            long perso = moi.CharacterId;
            var savoirs = new SavoirsUsage(
                Attitude: a => Ajouts.Emotes.Attitudes.Connait(perso, a),
                Titre: t => Titles.Of(perso).Contains(t),
                Ornement: o => Titles.OrnamentsOf(perso).Contains(o),
                Sort: EffetsApprentissage.EtatPourMoi,
                SortDuParchemin: e => EffetsApprentissage.SortDuParchemin(e, criteres, EffetsApprentissage.SortDuNiveau));
            var etat = new EtatUsage(moi.CharacterLevel, VieJoueur.Manquante(), EffetsDeBase.ParcheminsDe(moi),
                                     (int)Reglages.ReglagesServeur.Entier(ReglagePlafond),
                                     m => Equipment.All.Where(i => i.Template == m).Sum(i => i.Quantity), savoirs,
                                     objet.Template);
            if (UsageObjets.LitLeTypeDeServeur(effets, criteres))
                etat = etat with { TypeServeur = Ajouts.Succes.ServiceSucces.TypeDeServeur() };
            var plan = UsageObjets.Planifier(effets, criteres, etat, moi.IsInFight);

            foreach (int inconnu in plan.Inconnus)
                Journaux.ActionsNonGerees.Anotar(Journaux.ActionsNonGerees.Tipo.Objeto,
                    $"objeto {objet.Template} efecto {inconnu} sin efecto", $"uid {uidDemande}");

            // Étape D1b-235 : un objet que demande une liaison « use » de l'étape en cours ferme son objectif et reste au sac.
            if (stream != null && await Quests.OnItemUsedAsync(stream, objet.Template)) return false;

            if (plan.SansEffetConnu)
            {
                NoterSansEffet(objet.Template, uidDemande);
                Console.WriteLine($"[Objets] {moi.CharacterName} : l'objet {objet.Template} n'a pas d'effet connu (effets {string.Join(",", effets.Select(e => e.Effect))}).");
                // D1b-199 : la confirmation puis rien ; le joueur apprend que l'objet reste dans son sac.
                await EnvoyerAsync(session, stream, AvisSansEffet(moi.Language));
                return false;
            }
            if (plan.Refus is MessageJeu refus)
            {
                if (enAttente != null) enAttente.Add(refus);   // après les gains déjà faits, dans l'ordre
                else await EnvoyerAsync(session, stream, refus);
                Console.WriteLine($"[Objets] {moi.CharacterName} : l'objet {objet.Template} refusé (message {refus.Type}/{refus.Id}).");
                return false;
            }

            var tour = plan.Actions.Any(a => a.Traitement.Preparer != null) ? session.UnoCadaVez : null;
            if (tour != null) await tour.WaitAsync();
            try
            {
                return await ExecuterAsync(session, stream, objet, effets, plan, enAttente, avisEnAttente);
            }
            finally
            {
                tour?.Release();
            }
        }

        private static async Task<bool> ExecuterAsync(GameSession session, NetworkStream? stream, Equipment.Item objet,
            IReadOnlyList<Equipment.ItemEffect> effets, PlanUsage plan, List<MessageJeu>? enAttente, List<AvisUsage>? avisEnAttente)
        {
            var moi = SessionContext.State;
            var ctx = new ContexteUsage(session, stream, objet);
            foreach (var (traitement, _, _) in plan.Actions)
            {
                if (traitement.Preparer?.Invoke(ctx, effets) is not MessageJeu echec) continue;
                if (enAttente != null) enAttente.Add(echec);
                else await EnvoyerAsync(session, stream, echec);
                return false;
            }

            // L'objet part d'abord : un double clic répété ne le sert pas deux fois.
            int template = objet.Template;
            long uid = objet.Uid;
            bool entier = objet.Quantity <= 1;
            // Relecture D1b-184 : un effet seul qui sait retirer l'objet avec son gain (potion survoltée) le fait
            // dans sa transaction ; sinon l'objet part avant, comme avant.
            bool differe = plan.Consomme && plan.Actions.Count == 1 && plan.Actions[0].Traitement.RetireLuiMeme;
            // Ce qui s'écrit en base (déblocages) part dans la transaction du retrait : tout ou rien, l'objet
            // ne s'en va pas sans ce qu'il donne (relecture D1b-189).
            var ecritures = plan.Actions.Where(a => a.Traitement.Ecrire != null)
                .Select(a => (Func<Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite.SqliteTransaction, bool>)
                    ((cx, tx) => a.Traitement.Ecrire!(cx, tx, moi.CharacterId, template, a.Montant)))
                .ToList();
            if (ecritures.Count > 0)
            {
                if (!RetraitAvecEcritures.Valider(DatabaseManager.WorldConnectionString, moi.CharacterId, uid,
                                                  (plan.Consomme && !differe) ? 1 : 0, ecritures))
                {
                    if (enAttente != null) enAttente.Add(MessageJeu.PasLesConditions);
                    else await EnvoyerAsync(session, stream, MessageJeu.PasLesConditions);
                    Console.WriteLine($"[Objets] {moi.CharacterName} : l'objet {template} reste (écriture refusée ou déjà faite).");
                    return false;
                }
                if (plan.Consomme && !differe) Equipment.Remove(uid, 1);
            }
            else if (plan.Consomme && !differe)
            {
                if (!DatabaseManager.DestroyCharacterItem(moi.CharacterId, uid, 1)) return false;
                Equipment.Remove(uid, 1);
            }

            if (differe) ctx.RetraitDiffere = (moi.CharacterId, uid, 1);
            foreach (var (t, e, n) in plan.Actions)
            {
                try { await t.Appliquer(ctx, e, n); }
                catch (Exception ex) { Console.WriteLine($"[Objets] Effet {e.Effect} ({t.Role}) a planté : {ex.Message}"); }
            }
            if (differe)
            {
                if (!ctx.Retire)
                {
                    Console.WriteLine($"[Objets] {moi.CharacterName} : l'objet {template} reste dans le sac (son gain ne s'est pas écrit).");
                    return false;
                }
                Equipment.Remove(uid, 1);
            }
            // La pierre est déjà enregistrée dans le sac. La carte tactique reste temporaire.
            if (ctx.CombatPrepare == null) DatabaseManager.SaveCurrentCharacter();

            try
            {
                if (!plan.Consomme) { }   // il reste dans le sac : rien à dire au jeu (étape D1b-127)
                else if (entier)
                    await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
                else
                {
                    // ivj remplace la quantité de la pile chez le client (étape D1b-49).
                    var reste = Equipment.ByUid(uid);
                    if (reste != null)
                        await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Ivj,
                            ConnectionProtocol.BuildItemQuantity(uid, reste.Quantity)));
                }
                await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Iun,
                    ConnectionProtocol.BuildPods(0, Astresang.Server.Managers.PodsPersonnage.Max(moi))));
                if (ctx.FicheChangee)
                    await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
                if (enAttente != null) enAttente.AddRange(ctx.Messages);
                else foreach (var m in ctx.Messages) await EnvoyerAsync(session, stream, m);
                if (avisEnAttente != null) avisEnAttente.AddRange(ctx.Avis);
                else foreach (var a in ctx.Avis) await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(a.Ecrire())));
            }
            finally
            {
                if (ctx.ApresUsage != null) await ctx.ApresUsage();
            }

            Console.WriteLine($"[Objets] {moi.CharacterName} utilise {template} : " +
                              string.Join(", ", plan.Actions.Select(a => $"{a.Traitement.Role} {a.Montant}")) + ".");
            try
            {
                ActivityJournal.Current.Write("objet.utilise", session.AccountId, moi.CharacterId,
                    new { modele = template, uid, effets = plan.Actions.Select(a => new { effet = a.Effet.Effect, montant = a.Montant }) });
            }
            catch { }

            // Étape D1b-255 : les succès « Utiliser N fois » (critère EI) comptent l'objet utilisé.
            await Ajouts.Succes.ServiceSucces.UtiliseAsync(stream, template);
            if (ctx.Teleportation is (long carte, int cellule) && stream != null)
                await TeleportHandler.ToMapAsync(stream, carte, cellule);
            return true;
        }

        private static Task EnvoyerAsync(GameSession session, NetworkStream? stream, MessageJeu m)
            => EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(m.Type, m.Id, m.Parametres)));

        private static Task EnvoyerAsync(GameSession session, NetworkStream? stream, byte[] trame)
            => stream != null ? Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame) : session.SendAsync(trame);

        /// <summary>L'avis d'un objet sans effet connu, lu dans <c>datos	extes_objets.json</c> (étape D1b-199).</summary>
        internal static byte[] AvisSansEffet(string? langue)
            => ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(Ajouts.Objets.TextesObjets.Get(langue, Ajouts.Objets.TextesObjets.SansEffet)));

        private static void NoterSansEffet(int template, long uid)
            => Journaux.ActionsNonGerees.Anotar(Journaux.ActionsNonGerees.Tipo.Objeto, $"objeto {template} sin efecto", $"uid {uid}");

        private static readonly ConcurrentDictionary<int, IReadOnlyList<Equipment.ItemEffect>?> ModelesConnus = new();

        /// <summary>Les effets du modèle tels que le jeu les décrit (effet, DiceNum, DiceSide, Value), lus une fois.</summary>
        internal static IReadOnlyList<Equipment.ItemEffect>? EffetsDuModele(int modele) => ModelesConnus.GetOrAdd(modele, m =>
        {
            try
            {
                using var cx = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                cx.Open();
                using var q = cx.CreateCommand();
                q.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $id;";
                q.Parameters.AddWithValue("$id", m);
                if (q.ExecuteScalar() is not string data || data.Length == 0) return null;
                using var doc = System.Text.Json.JsonDocument.Parse(data);
                if (!doc.RootElement.TryGetProperty("possibleEffects", out var p) || !p.TryGetProperty("Array", out var lista)) return null;
                var effets = new List<Equipment.ItemEffect>();
                foreach (var entree in lista.EnumerateArray())
                {
                    if (!entree.TryGetProperty("rid", out var rid)) continue;
                    using var e = cx.CreateCommand();
                    e.CommandText = "SELECT EffectId, DiceNum, DiceSide, Value FROM ItemEffects WHERE Rid = $rid;";
                    e.Parameters.AddWithValue("$rid", rid.GetInt64());
                    using var r = e.ExecuteReader();
                    if (!r.Read() || r.GetInt32(0) == 0) continue;
                    effets.Add(new Equipment.ItemEffect(r.GetInt32(0), r.GetInt64(3), r.GetInt64(1), r.GetInt64(2)));
                }
                return effets;
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] Effets du modèle {m} illisibles : {ex.Message}"); return null; }
        });

        private static readonly ConcurrentDictionary<int, string> CriteresConnus = new();

        /// <summary>Le champ <c>criterions</c> du modèle (lu une fois par modèle).</summary>
        internal static string Criteres(int modele) => CriteresConnus.GetOrAdd(modele, m =>
        {
            try
            {
                using var cx = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                cx.Open();
                using var q = cx.CreateCommand();
                q.CommandText = "SELECT Data FROM ItemTemplates WHERE Id = $id;";
                q.Parameters.AddWithValue("$id", m);
                if (q.ExecuteScalar() is string data && data.Length > 0)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(data);
                    if (doc.RootElement.TryGetProperty("criterions", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.String)
                        return c.GetString() ?? "";
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Objets] Modèle {m} illisible : {ex.Message}"); }
            return "";
        });
    }
}
