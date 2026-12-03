using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>
    /// « Nourrir » : la fenêtre « Améliorer un familier » du client (étape D1b-134, INV-258).
    /// </summary>
    /// <remarks>
    /// <c>itw { f1 : le familier, f2 (répété) { f2 : ce qu'il mange, f3 : combien } }</c>, relevé avec le jeu le
    /// 22/11/2026 (bouton « Valider », uid et quantité comparés à la base). Ne se mange que ce qui porte l'effet
    /// 2820 (croquette, potion d'expérience) : les ressources n'ont pas de formule dans nos données et S5.34 fait
    /// monter le familier par le combat. Tout ou rien : un seul plat refusé et rien n'est mangé. Près du niveau
    /// 100, les exemplaires inutiles restent dans le sac. Coupé par <c>familiers_xp.nourriture</c>.
    /// </remarks>
    internal sealed class RouteNourrir : IDeclareMessages
    {
        public const string Message = "itw";

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(Message, "familiers : nourrir (fenêtre « Améliorer un familier »)", TraiterAsync);
        }

        /// <summary>Ce qui est demandé : le familier, et chaque plat avec sa quantité.</summary>
        internal readonly record struct Demande(long Familier, IReadOnlyList<(long Uid, int Quantite)> Plats);

        /// <summary>Un plat tel qu'il est dans le sac, et ce qu'il donne par exemplaire.</summary>
        internal readonly record struct Plat(Equipment.Item Objet, int Demande, long XpChacun);

        /// <summary>Ce qui sera fait : combien de chaque plat, et le familier après.</summary>
        internal sealed record Repas(IReadOnlyList<(Equipment.Item Objet, int Manges)> Manges, ServiceFamiliers.Don Don);

        internal static Demande Lire(byte[] itw)
        {
            long familier = 0;
            var plats = new Dictionary<long, int>();
            foreach (var f in ProtoMessage.Parse(itw).Fields)
            {
                if (f.FieldNumber == 1 && f.WireType == 0) familier = f.VarIntValue;
                else if (f.FieldNumber == 2 && f.WireType == 2)
                {
                    long uid = 0, n = 0;
                    foreach (var g in ProtoMessage.Parse(f.BytesValue).Fields)
                    {
                        if (g.WireType != 0) continue;
                        if (g.FieldNumber == 2) uid = g.VarIntValue;
                        else if (g.FieldNumber == 3) n = g.VarIntValue;
                    }
                    if (uid <= 0 || n <= 0) continue;
                    plats.TryGetValue(uid, out int deja);
                    plats[uid] = (int)Math.Min(int.MaxValue, deja + Math.Min(int.MaxValue, n));
                }
            }
            return new Demande(familier, plats.Select(p => (p.Key, p.Value)).ToList());
        }

        /// <summary>La règle, sans base ni réseau. Null : rien ne se mange.</summary>
        internal static Repas? Prevoir(Equipment.Item familier, IReadOnlyList<Plat> plats, ReglesFamiliers regles)
        {
            if (!regles.Nourriture || familier.Quantity != 1 || plats.Count == 0) return null;
            foreach (var p in plats)
            {
                if (p.Objet.Uid == familier.Uid || p.Objet.Position != Equipment.Bag) return null;
                if (p.XpChacun <= 0 || p.Demande <= 0 || p.Demande > p.Objet.Quantity) return null;
            }

            var (_, xp, _) = ReglesFamiliers.Lire(familier.Effects);
            long manque = ReglesFamiliers.XpMax - xp;
            long total = 0;
            var manges = new List<(Equipment.Item, int)>();
            foreach (var p in plats)
            {
                if (total >= manque) break;
                int n = (int)Math.Min(p.Demande, (manque - total + p.XpChacun - 1) / p.XpChacun);
                manges.Add((p.Objet, n));
                total += n * p.XpChacun;
            }
            var don = ServiceFamiliers.Nourrir(familier.Template, familier.Effects.ToList(), total, regles);
            return don is { } d ? new Repas(manges, d) : null;
        }

        /// <summary>L'XP d'un exemplaire (effet 2820 du modèle), 0 si ce n'est pas de la nourriture.</summary>
        internal static long XpDe(int modele)
        {
            var effets = ItemUseHandler.EffetsDuModele(modele);
            if (effets == null) return 0;
            long total = 0;
            foreach (var e in effets.Where(e => e.Effect == ReglesFamiliers.EffetNourriture))
                total += UsageObjets.Jet(e, (min, max) => min);
            return total;
        }

        /// <summary>En une transaction : les plats partent, le familier prend ses effets. Faux : rien n'a changé.</summary>
        internal static bool Ecrire(long perso, Equipment.Item familier, Repas repas)
        {
            try
            {
                using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                using var tx = c.BeginTransaction();
                foreach (var (objet, manges) in repas.Manges)
                {
                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = manges >= objet.Quantity
                        ? "DELETE FROM CharacterItems WHERE Uid = $u AND CharacterId = $p AND Position = $sac AND Quantity = $q;"
                        : "UPDATE CharacterItems SET Quantity = Quantity - $n WHERE Uid = $u AND CharacterId = $p AND Position = $sac AND Quantity = $q;";
                    cmd.Parameters.AddWithValue("$u", objet.Uid);
                    cmd.Parameters.AddWithValue("$p", perso);
                    cmd.Parameters.AddWithValue("$sac", Equipment.Bag);
                    cmd.Parameters.AddWithValue("$q", objet.Quantity);
                    cmd.Parameters.AddWithValue("$n", manges);
                    if (cmd.ExecuteNonQuery() != 1) { tx.Rollback(); return false; }
                }
                using var maj = c.CreateCommand();
                maj.Transaction = tx;
                maj.CommandText = "UPDATE CharacterItems SET Effects = $e WHERE Uid = $u AND CharacterId = $p AND Quantity = 1;";
                maj.Parameters.AddWithValue("$e", Forgemagic.Serialize(repas.Don.Effets));
                maj.Parameters.AddWithValue("$u", familier.Uid);
                maj.Parameters.AddWithValue("$p", perso);
                if (maj.ExecuteNonQuery() != 1) { tx.Rollback(); return false; }
                tx.Commit();
                return true;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Familiers] Nourrir {familier.Uid} : rien d'écrit ({e.Message}).");
                return false;
            }
        }

        private static async Task TraiterAsync(ContexteMessage c)
        {
            byte[]? itw = ConnectionProtocol.ReadPayload(c.Payload, Message);
            if (itw != null) await NourrirAsync(c, Lire(itw));
        }

        internal static async Task NourrirAsync(ContexteMessage c, Demande demande)
        {
            var moi = SessionContext.State;
            Task Dire(MessageJeu m)
                => c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(m.Type, m.Id, m.Parametres)));

            if (moi.IsInFight)
            {
                await Dire(MessageJeu.ImpossibleEnCombat);
                return;
            }

            var familier = Equipment.ByUid(demande.Familier);
            var modele = familier == null ? null : Forgemagic.TemplateOf(familier.Template);
            var plats = new List<Plat>();
            foreach (var (uid, n) in demande.Plats)
            {
                var objet = Equipment.ByUid(uid);
                if (objet == null) { plats.Clear(); break; }
                plats.Add(new Plat(objet, n, XpDe(objet.Template)));
            }

            var repas = familier != null && modele != null && ReglesFamiliers.EstEvolutif(familier.Template, modele.Type)
                ? Prevoir(familier, plats, ReglagesFamiliers.Actuelles())
                : null;
            if (repas == null || !Ecrire(moi.CharacterId, familier!, repas))
            {
                Console.WriteLine($"[Familiers] Nourrir {demande.Familier} refusé : familier, nourriture ou quantité non valable ; rien n'est mangé.");
                await Dire(MessageJeu.PasLesConditions);
                return;
            }

            foreach (var (objet, manges) in repas.Manges)
            {
                int reste = objet.Quantity - manges;
                Equipment.Remove(objet.Uid, manges);
                await c.EnvoyerAsync(reste > 0
                    ? ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(objet.Uid, reste))
                    : ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(objet.Uid)));
            }

            var don = repas.Don;
            // La base est déjà écrite : Rewrite aligne les deux inventaires en mémoire.
            Equipment.Rewrite(familier!, 1, don.Effets);
            await c.EnvoyerAsync(ConnectionProtocol.Push(ServiceFamiliers.MessageObjetModifie, ServiceFamiliers.ObjetModifie(familier!)));
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(0, PodsPersonnage.Max(moi))));
            if (Equipment.IsWorn(familier!.Position))
            {
                Equipment.RememberWorn(familier.Uid, familier.Position, don.Effets);
                await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(ServiceFamiliers.TexteGain(moi.Language, don))));

            Console.WriteLine($"[Familiers] Nourrir : {repas.Manges.Sum(m => m.Manges)} objet(s) donnent {don.Recu} XP au familier " +
                              $"{familier.Template} (objet {familier.Uid}) : {don.XpApres} XP, niveau {don.NiveauAvant} → {don.NiveauApres}.");
            try
            {
                ActivityJournal.Current.Write("familier.nourri", c.Session.AccountId, moi.CharacterId,
                    new { familier = familier.Uid, xp = don.Recu, plats = repas.Manges.Select(m => new { uid = m.Objet.Uid, modele = m.Objet.Template, n = m.Manges }) });
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Familiers] Journal du repas impossible : {e.Message}");
            }
        }
    }
}
