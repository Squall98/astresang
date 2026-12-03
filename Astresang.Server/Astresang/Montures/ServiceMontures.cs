using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>
    /// Les montures de l'élevage (étape D1b-291) : l'étable (table <c>Rides</c>), les certificats de l'ancien
    /// élevage convertis, monter et descendre, l'XP de monture en combat et les bonus selon le niveau.
    /// </summary>
    /// <remarks>
    /// Les messages du client (AddRidesFromItem, GetRidesAsItem, GetStableRides…) sont lus par l'étape D1b-271 ;
    /// en attendant, tout passe par les commandes <c>.etable</c>, <c>.monture</c>, <c>.xpmonture</c>, et les
    /// méthodes ci-dessous sont celles que les messages appelleront.
    /// </remarks>
    internal static class ServiceMontures
    {
        private static int _demarre;

        /// <summary>Le module a démarré (tables créées, accroches posées) : <see cref="Mounts"/> lit l'état « à pied ».</summary>
        internal static bool Demarre { get; set; }

        internal static void Demarrer()
        {
            if (Interlocked.Exchange(ref _demarre, 1) != 0) return;
            MagasinMontures.Preparer();
            ServiceEnclos.Demarrer();
            FightEvents.AlRepartir += SurPartage;
            Accroches.ObjetAjoute += SurObjetAjoute;
            Demarre = true;
            var d = DonneesMontures.Actuelles;
            Console.WriteLine($"[Montures] Module prêt : étable, certificats ({d?.Certificats.Count ?? 0}), monter/descendre, XP de monture.");
        }

        private static int? TypeDe(int gid)
        {
            try { return Forgemagic.TemplateOf(gid)?.Type; }
            catch { return null; }
        }

        /// <summary>La monture de l'élevage portée (case 8, type 331 à 333), s'il y en a une.</summary>
        internal static Equipment.Item? MonturePortee()
        {
            foreach (var objet in Equipment.All)
            {
                if (objet.Position != Mounts.Slot) continue;
                if (TypeDe(objet.Template) is int t && ReglesMontures.EstMonture(t)) return objet;
            }
            return null;
        }

        // ── Monture neuve au niveau de départ ─────────────────────────────────────────────────────

        /// <summary>Accroches.ObjetAjoute : une monture 331-333 neuve, sans niveau écrit, part du niveau de départ.</summary>
        internal static void SurObjetAjoute(ObjetAjoute ajout)
        {
            if (DonneesFamiliers.ProgressionsDe(ajout.Gid).Count == 0) return;
            if (TypeDe(ajout.Gid) is not int t || !ReglesMontures.EstMonture(t)) return;
            try
            {
                using var c = MagasinMontures.Ouvrir();
                var q = c.CreateCommand();
                q.CommandText = "SELECT Quantity, Effects FROM CharacterItems WHERE Uid = $u AND CharacterId = $p;";
                q.Parameters.AddWithValue("$u", ajout.Uid);
                q.Parameters.AddWithValue("$p", ajout.Personnage);
                string? effets;
                using (var r = q.ExecuteReader())
                {
                    if (!r.Read()) return;
                    if ((r.IsDBNull(0) ? 1 : r.GetInt32(0)) != ajout.Quantite) return;   // une pile qui grossit
                    effets = r.IsDBNull(1) ? null : r.GetString(1);
                }
                var liste = Equipment.ParseEffects(effets);
                if (liste.Count == 0 && DatabaseManager.TryGetItemTemplateEffects(ajout.Gid, out string modele))
                    liste = Equipment.ParseEffects(modele);
                var regles = ReglagesMontures.Actuelles();
                var neufs = regles.EffetsNeuf(ajout.Gid, liste);
                if (neufs == null) return;
                string json = Forgemagic.Serialize(neufs);
                var maj = c.CreateCommand();
                maj.CommandText = "UPDATE CharacterItems SET Effects = $e WHERE Uid = $u AND CharacterId = $p;";
                maj.Parameters.AddWithValue("$e", json);
                maj.Parameters.AddWithValue("$u", ajout.Uid);
                maj.Parameters.AddWithValue("$p", ajout.Personnage);
                if (maj.ExecuteNonQuery() == 0) return;
                NaissanceFamiliers.Retenir(ajout.Uid, json);   // la mémoire de la session prend ces effets (Equipment.Add)
                Console.WriteLine($"[Montures] Monture neuve {ajout.Gid} (objet {ajout.Uid}) du personnage {ajout.Personnage} : niveau {regles.NiveauDepart}.");
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Montures] Monture neuve {ajout.Gid} (objet {ajout.Uid}) non réécrite : {e.Message}");
            }
        }

        // ── XP de monture en combat ────────────────────────────────────────────────────────────────

        /// <summary>FightEvents.AlRepartir : la part donnée sort du gain et va à la monture portée.</summary>
        internal static void SurPartage(Reparto reparto)
        {
            if (!reparto.Gano || reparto.Experiencia <= 0) return;
            var regles = ReglagesMontures.Actuelles();
            if (!regles.XpCombat) return;
            int pourcent;
            try { pourcent = MagasinMontures.Pourcent(reparto.Personaje); }
            catch (Exception e) { Console.WriteLine($"[Montures] Part d'XP illisible : {e.Message}"); return; }
            if (pourcent <= 0) return;

            var session = SessionContext.Actual;
            if (session == null || session.State.CharacterId != reparto.Personaje)
            {
                Console.WriteLine($"[Montures] Combat #{reparto.Combate?.FightId} : pas la session du personnage {reparto.Personaje}, rien de pris.");
                return;
            }
            var monture = MonturePortee();
            if (monture == null) return;

            var don = regles.Calculer(monture.Template, monture.Effects.ToList(), PartsXp.Base(reparto), reparto.Experiencia, pourcent);
            if (don is not { } d) return;
            if (!Equipment.Rewrite(monture, monture.Quantity, d.Effets)) return;
            Equipment.RememberWorn(monture.Uid, monture.Position, d.Effets);
            reparto.Experiencia -= d.Donnee;
            SuivreDansLEtable(monture.Uid, d.NiveauApres, d.XpApres);

            Console.WriteLine($"[Montures] Combat #{reparto.Combate?.FightId} : le personnage {reparto.Personaje} donne {d.Donnee} XP " +
                              $"({regles.Borner(pourcent)} % de {PartsXp.Base(reparto)}) à sa monture {monture.Template} (objet {monture.Uid}) : " +
                              $"+{d.Recu} XP, {d.XpApres} XP, niveau {d.NiveauAvant} → {d.NiveauApres}.");
            _ = PrevenirAsync(session, monture, d);
        }

        /// <summary>La ligne <c>Rides</c> d'un objet déjà passé par l'étable suit son niveau et son XP.</summary>
        private static void SuivreDansLEtable(long uid, int niveau, long xp)
        {
            try
            {
                var m = MagasinMontures.DeLObjet(uid);
                if (m != null) MagasinMontures.Ecrire(m with { Niveau = niveau, Xp = xp });
            }
            catch (Exception e) { Console.WriteLine($"[Montures] Étable non suivie pour l'objet {uid} : {e.Message}"); }
        }

        private static async Task PrevenirAsync(GameSession session, Equipment.Item monture, ReglesMontures.Don d)
        {
            try
            {
                await session.SendAsync(ConnectionProtocol.Push(ServiceFamiliers.MessageObjetModifie, ServiceFamiliers.ObjetModifie(monture)));
                if (d.NiveauApres != d.NiveauAvant)
                    await session.SendAsync(ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
                string cle = d.NiveauApres > d.NiveauAvant ? "gain.niveau" : "gain";
                await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(
                    TextesMontures.Get(session.State.Language, cle, d.Recu.ToString("N0", Fr), d.NiveauApres))));
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Montures] Mise à jour de la monture {monture.Uid} dans le client impossible : {e.Message}");
            }
        }

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        // ── Monter et descendre ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Monte (<paramref name="monter"/> vrai), descend (faux) ou bascule (null). Il faut une monture portée qui se
        /// dessine (<see cref="Mounts.Of"/>) ; le personnage est redessiné chez lui et chez les autres de la carte.
        /// </summary>
        internal static async Task<string> BasculerAsync(GameSession session, bool? monter = null)
        {
            string langue = session.State.Language;
            long perso = session.State.CharacterId;
            if (perso == 0) return TextesMontures.Get(langue, "en.jeu");
            if (session.State.FightId != 0) return TextesMontures.Get(langue, "combat");
            bool porte = Equipment.All.Any(o => o.Position == Mounts.Slot && Mounts.Of(o.Template) != null);
            if (!porte) return TextesMontures.Get(langue, "aucune");

            bool aPied = MagasinMontures.APied(perso);
            bool voulu = monter ?? aPied;   // à pied : on monte ; monté : on descend
            if (voulu == !aPied) return TextesMontures.Get(langue, voulu ? "deja.monte" : "deja.pied");
            MagasinMontures.FixerAPied(perso, !voulu);
            Console.WriteLine($"[Montures] Le personnage {perso} {(voulu ? "monte sur" : "descend de")} sa monture.");
            await RedessinerAsync(session);
            return TextesMontures.Get(langue, voulu ? "monte" : "descend");
        }

        /// <summary>Le personnage redessiné (jsn la carte, lxc la fiche, puis les autres de la carte), comme à l'équipement.</summary>
        internal static async Task RedessinerAsync(GameSession session)
        {
            try
            {
                var character = DatabaseManager.GetCharacterById(session.State.CharacterId);
                if (character == null) return;
                await session.SendAsync(ConnectionProtocol.Push(Op.Jsn, ConnectionProtocol.BuildActorRefreshed(
                    character, session.State.CellId, session.State.Orientation, session.AccountId)));
                await session.SendAsync(ConnectionProtocol.Push(Op.Lxc, ConnectionProtocol.BuildLookChanged(character)));
                await WardrobeHandler.DiffuserAspectAsync(session.AccountId);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Montures] Redessin du personnage {session.State.CharacterId} impossible : {e.Message}");
            }
        }

        // ── L'étable : déposer et retirer ─────────────────────────────────────────────────────────

        /// <summary>Ce qu'une monture de l'étable devient quand elle vient d'un objet (calcul seul, testé sans base).</summary>
        internal static Monture? DepuisObjet(long personnage, int gid, int type, IReadOnlyList<Equipment.ItemEffect> effets,
                                             ReglesMontures regles, Monture? existante, Func<int> sexe)
        {
            var d = DonneesMontures.Actuelles;
            var modele = d?.ModeleDeLObjet(gid);
            if (modele == null) return null;

            if (ReglesMontures.EstCertificat(type))
            {
                int niveau = Math.Clamp(regles.NiveauDepart, 1, ReglesMontures.NiveauMax);
                return new Monture
                {
                    Personnage = personnage, Modele = modele.Id, Objet = modele.Objet, Sexe = sexe(),
                    Niveau = niveau, Xp = ReglesMontures.XpPour(niveau), Senile = regles.CertificatSenile,
                    Lieu = LieuMonture.Etable, Origine = "certificat:" + gid,
                };
            }
            if (!ReglesMontures.EstMonture(type)) return null;

            var (niv, xp, _) = ReglesMontures.Lire(effets);
            var reste = ReglesMontures.Reste(gid, effets);
            var baseM = existante ?? new Monture
            {
                Personnage = personnage, Modele = modele.Id, Objet = gid, Sexe = sexe(), Origine = "objet:" + gid,
            };
            return baseM with
            {
                Personnage = personnage, Niveau = niv, Xp = xp, Lieu = LieuMonture.Etable, ObjetUid = null,
                Capacites = reste.Where(e => Array.IndexOf(ReglesMontures.EffetsCapacites, e.Effect) >= 0).Select(e => e.Effect).Distinct().ToList(),
                Fertile = reste.Any(e => e.Effect == ReglesMontures.EffetFertile),
                Senile = reste.Any(e => e.Effect == ReglesMontures.EffetSenile),
                EffetsObjet = Forgemagic.Serialize(reste),
            };
        }

        /// <summary>Les effets de l'objet qu'une monture de l'étable redevient (calcul seul).</summary>
        internal static List<Equipment.ItemEffect> VersObjet(Monture m, string? effetsDuModele)
        {
            var reste = m.EffetsObjet != null ? Equipment.ParseEffects(m.EffetsObjet).ToList()
                                              : ReglesMontures.Reste(m.Objet, Equipment.ParseEffects(effetsDuModele));
            if (m.Senile && !reste.Any(e => e.Effect == ReglesMontures.EffetSenile))
                reste.Add(new Equipment.ItemEffect(ReglesMontures.EffetSenile, 0, 0, 0));
            return ReglesMontures.Effets(m.Objet, reste, m.Xp);
        }

        /// <summary>
        /// Ce que rend un geste d'étable (étape D1b-292) : la phrase pour le joueur (commande) et, pour les messages
        /// Ride du client, la monture touchée et la raison d'un refus.
        /// </summary>
        internal sealed record ResultatEtable(string Message, Monture? Monture = null, RefusEtable Refus = RefusEtable.Aucun);

        /// <summary>Pourquoi un geste d'étable est refusé (traduit en code d'erreur du client par <c>RideHandler</c>).</summary>
        internal enum RefusEtable { Aucun, HorsJeu, Combat, Inconnue, Pleine, PasMonture, Porte, Echec, NomInvalide }

        /// <summary>AddRidesFromItem : un certificat ou une monture du sac part à l'étable (une ligne <c>Rides</c>).</summary>
        internal static async Task<string> DeposerAsync(GameSession session, long uid)
            => (await DeposerObjetAsync(session, uid)).Message;

        /// <summary>
        /// AddRidesFromItem : un certificat ou une monture du sac part à l'étable, ou à l'enclos (<paramref name="lieu"/>,
        /// message <c>hse</c> du client). Une monture qui a déjà une ligne <c>Rides</c> la reprend (même n°).
        /// </summary>
        internal static async Task<ResultatEtable> DeposerObjetAsync(GameSession session, long uid, string lieu = LieuMonture.Etable, bool prevenirSac = true)
        {
            string langue = session.State.Language;
            long perso = session.State.CharacterId;
            if (perso == 0) return new(TextesMontures.Get(langue, "en.jeu"), Refus: RefusEtable.HorsJeu);
            if (session.State.FightId != 0) return new(TextesMontures.Get(langue, "combat"), Refus: RefusEtable.Combat);
            // Un uid du sac, ou (commande) un modèle d'objet : la première ligne du sac de ce modèle.
            var objet = Equipment.ByUid(uid)
                        ?? Equipment.All.Where(o => o.Template == uid && !Equipment.IsWorn(o.Position)).OrderBy(o => o.Uid).FirstOrDefault();
            if (objet == null) return new(TextesMontures.Get(langue, "objet.inconnu", uid), Refus: RefusEtable.Inconnue);
            uid = objet.Uid;
            if (Equipment.IsWorn(objet.Position)) return new(TextesMontures.Get(langue, "objet.porte"), Refus: RefusEtable.Porte);
            int type = TypeDe(objet.Template) ?? 0;
            var regles = ReglagesMontures.Actuelles();
            if (MagasinMontures.CompterEtable(perso) >= regles.EtableMax)
                return new(TextesMontures.Get(langue, "etable.pleine", regles.EtableMax), Refus: RefusEtable.Pleine);

            var existante = ReglesMontures.EstMonture(type) ? MagasinMontures.DeLObjet(uid) : null;
            var m = DepuisObjet(perso, objet.Template, type, objet.Effects, regles, existante, () => Random.Shared.Next(2));
            if (m == null) return new(TextesMontures.Get(langue, "pas.monture"), Refus: RefusEtable.PasMonture);
            m = m with { Lieu = lieu == LieuMonture.Enclos ? LieuMonture.Enclos : LieuMonture.Etable, Enclos = null };
            if (m.Lieu == LieuMonture.Enclos)
            {
                int numero = ServiceEnclos.Ouvert(perso);
                var refus = ServiceEnclos.PeutRecevoir(perso, numero);
                if (refus != RefusEnclos.Aucun)
                    return new(TextesMontures.Get(langue, "enclos.refus." + refus, numero, ReglagesEnclos.Actuelles().Places), Refus: RefusEtable.Pleine);
                m = m with { Enclos = numero };
            }

            if (!DatabaseManager.DestroyCharacterItem(perso, uid, 1)) return new(TextesMontures.Get(langue, "echec"), Refus: RefusEtable.Echec);
            Equipment.Remove(uid, 1);
            long id;
            if (existante != null) { MagasinMontures.Ecrire(m); id = existante.Id; }
            else id = MagasinMontures.Ajouter(m);
            m = m with { Id = id };
            // Par la fenêtre d'élevage, RideHandler envoie lui-même le retrait (après sa réponse hty).
            if (prevenirSac) await session.SendAsync(ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
            Console.WriteLine($"[Montures] Étable : le personnage {perso} dépose l'objet {objet.Template} (objet {uid}) → monture n° {id} " +
                              $"(modèle {m.Modele}, niveau {m.Niveau}{(m.Senile ? ", sénile" : "")}, {m.Origine}, {m.Lieu}).");
            return new(TextesMontures.Get(langue, "depose", id, m.Niveau), m);
        }

        /// <summary>
        /// Une monture sauvage capturée (étape D1b-313) entre à l'étable du personnage, neuve, au niveau de départ.
        /// Rend son n°, ou null quand elle ne peut pas y entrer (étable pleine, monture inconnue de l'élevage, base) :
        /// elle ira alors au sac en objet.
        /// </summary>
        internal static long? CapturerALEtable(long perso, int gid, int monstre)
        {
            try
            {
                var modele = DonneesMontures.Actuelles?.ModeleDeLObjet(gid);
                if (modele == null) return null;
                var regles = ReglagesMontures.Actuelles();
                if (MagasinMontures.CompterEtable(perso) >= regles.EtableMax) return null;
                int niveau = Math.Clamp(regles.NiveauDepart, 1, ReglesMontures.NiveauMax);
                return MagasinMontures.Ajouter(new Monture
                {
                    Personnage = perso, Modele = modele.Id, Objet = gid, Sexe = Random.Shared.Next(2),
                    Niveau = niveau, Xp = ReglesMontures.XpPour(niveau), Lieu = LieuMonture.Etable,
                    Origine = "capture:" + monstre,
                });
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Montures] Capture : la monture {gid} de {perso} n'entre pas à l'étable ({e.Message}).");
                return null;
            }
        }

        /// <summary>GetRidesAsItem : une monture de l'étable revient dans le sac, en objet 331-333 à son niveau.</summary>
        internal static async Task<string> RetirerAsync(GameSession session, long id)
            => (await RetirerMontureAsync(session, id)).Message;

        /// <summary>
        /// GetRidesAsItem : une monture de l'étable (ou de l'enclos, <paramref name="lieu"/>) revient dans le sac, en objet
        /// 331-333 à son niveau (message <c>hsn</c> du client, ou <c>.etable retirer</c>).
        /// </summary>
        internal static async Task<ResultatEtable> RetirerMontureAsync(GameSession session, long id, string? lieu = LieuMonture.Etable)
        {
            string langue = session.State.Language;
            long perso = session.State.CharacterId;
            if (perso == 0) return new(TextesMontures.Get(langue, "en.jeu"), Refus: RefusEtable.HorsJeu);
            if (session.State.FightId != 0) return new(TextesMontures.Get(langue, "combat"), Refus: RefusEtable.Combat);
            var m = MagasinMontures.Lire(id);
            // Un n° de l'étable, ou (commande) un modèle d'objet : la plus ancienne monture de ce modèle à l'étable.
            if (m == null || m.Personnage != perso || !(lieu == null ? EnElevage(m) : m.Lieu == lieu))
                m = lieu == LieuMonture.Etable ? MagasinMontures.DeLEtable(perso).FirstOrDefault(x => x.Objet == id) : null;
            if (m == null) return new(TextesMontures.Get(langue, "etable.inconnue", id), Refus: RefusEtable.Inconnue);
            id = m.Id;
            m = ServiceEnclos.AvantDeSortir(m) ?? m;   // ce qu'elle a gagné à l'enclos jusqu'ici (D1b-293)

            DatabaseManager.TryGetItemTemplateEffects(m.Objet, out string modele);
            var effets = VersObjet(m, modele);
            var objet = Equipment.Create(m.Objet, 1, effets);
            if (objet == null) return new(TextesMontures.Get(langue, "echec"), Refus: RefusEtable.Echec);
            m = m with { Lieu = LieuMonture.Objet, ObjetUid = objet.Uid };
            MagasinMontures.Ecrire(m);
            await session.SendAsync(ConnectionProtocol.Push(Op.Iua, ConnectionProtocol.BuildItemArrived(3,
                new HavenBagStore.StoredItem { Uid = objet.Uid, Gid = objet.Template, Quantity = 1, Effects = Forgemagic.Serialize(objet.Effects) })));
            Console.WriteLine($"[Montures] Étable : le personnage {perso} retire la monture n° {id} → objet {m.Objet} (objet {objet.Uid}), niveau {m.Niveau}.");
            return new(TextesMontures.Get(langue, "retire", id, m.Niveau), m);
        }

        /// <summary>
        /// MoveRides entre l'étable et l'enclos (étape D1b-292) : la monture change de lieu en base. Le sac passe par
        /// <see cref="DeposerObjetAsync"/> et <see cref="RetirerMontureAsync"/>.
        /// </summary>
        internal static ResultatEtable Deplacer(long perso, string? langue, long id, string? de, string? vers)
        {
            if (perso == 0) return new(TextesMontures.Get(langue, "en.jeu"), Refus: RefusEtable.HorsJeu);
            var m = MagasinMontures.Lire(id);
            if (m == null || m.Personnage != perso || !(de == null ? EnElevage(m) : m.Lieu == de))
                return new(TextesMontures.Get(langue, "etable.inconnue", id), Refus: RefusEtable.Inconnue);
            de = m.Lieu;
            vers ??= Autre(de);
            if (vers == LieuMonture.Etable && de != LieuMonture.Etable)
            {
                var regles = ReglagesMontures.Actuelles();
                if (MagasinMontures.CompterEtable(perso) >= regles.EtableMax)
                    return new(TextesMontures.Get(langue, "etable.pleine", regles.EtableMax), Refus: RefusEtable.Pleine);
            }
            // Étape D1b-293 : l'enclos est celui ouvert dans la fenêtre (6 enclos, 10 places chacun).
            int numero = ServiceEnclos.Ouvert(perso);
            if (de == vers && (vers != LieuMonture.Enclos || (m.Enclos ?? 1) == numero))
                return new(TextesMontures.Get(langue, "deplacee", id, NomLieu(langue, vers)), m);
            if (vers == LieuMonture.Enclos)
            {
                var refus = ServiceEnclos.PeutRecevoir(perso, numero);
                if (refus != RefusEnclos.Aucun)
                    return new(TextesMontures.Get(langue, "enclos.refus." + refus, numero, ReglagesEnclos.Actuelles().Places), m, RefusEtable.Pleine);
            }
            m = ServiceEnclos.AvantDeSortir(m) ?? m;
            m = m with { Lieu = vers, Enclos = vers == LieuMonture.Enclos ? numero : null };
            MagasinMontures.Ecrire(m);
            Console.WriteLine($"[Montures] Étable : le personnage {perso} déplace la monture n° {id} : {de} → {vers}{(vers == LieuMonture.Enclos ? " " + numero : "")}.");
            return new(TextesMontures.Get(langue, "deplacee", id, NomLieu(langue, vers)), m);
        }

        /// <summary>À l'étable ou à l'enclos (pas devenue objet).</summary>
        internal static bool EnElevage(Monture m) => m.Lieu == LieuMonture.Etable || m.Lieu == LieuMonture.Enclos;

        /// <summary>L'autre lieu de l'élevage : l'étable pour l'enclos, l'enclos pour l'étable.</summary>
        internal static string Autre(string lieu) => lieu == LieuMonture.Enclos ? LieuMonture.Etable : LieuMonture.Enclos;

        private static string NomLieu(string? langue, string lieu) => TextesMontures.Get(langue, "lieu." + lieu);

        /// <summary>Longueur maximale d'un nom de monture (supposée : le client 3.6 ne la dit pas).</summary>
        internal const int NomMax = 20;

        /// <summary>
        /// Un nom de monture permis : 2 à <see cref="NomMax"/> caractères, lettres (accents compris), espaces, tirets et
        /// apostrophes, une lettre au moins. Vide : la monture reprend le nom de son espèce. Null : refusé.
        /// </summary>
        internal static string? NomPropre(string? nom)
        {
            string n = string.Join(' ', (nom ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (n.Length == 0) return "";
            if (n.Length < 2 || n.Length > NomMax) return null;
            if (!n.All(ch => char.IsLetter(ch) || ch == ' ' || ch == '-' || ch == '\'')) return null;
            return n.Any(char.IsLetter) ? n : null;
        }

        /// <summary>RideRename : renomme une monture de l'étable ou de l'enclos (vide : nom de l'espèce).</summary>
        internal static ResultatEtable Renommer(long perso, string? langue, long id, string? nom)
        {
            if (perso == 0) return new(TextesMontures.Get(langue, "en.jeu"), Refus: RefusEtable.HorsJeu);
            var m = MagasinMontures.Lire(id);
            if (m == null || m.Personnage != perso || m.Lieu == LieuMonture.Objet)
                return new(TextesMontures.Get(langue, "etable.inconnue", id), Refus: RefusEtable.Inconnue);
            string? propre = NomPropre(nom);
            if (propre == null) return new(TextesMontures.Get(langue, "nom.invalide", NomMax), m, RefusEtable.NomInvalide);
            m = m with { Nom = propre.Length == 0 ? null : propre };
            MagasinMontures.Ecrire(m);
            Console.WriteLine($"[Montures] Étable : le personnage {perso} renomme la monture n° {id} en « {m.Nom ?? "(nom de l'espèce)"} ».");
            return new(TextesMontures.Get(langue, "renommee", id, m.Nom ?? NomObjet(m.Objet)), m);
        }

        /// <summary>GetStableRides : la liste de l'étable, en texte.</summary>
        internal static string Etable(long perso, string? langue)
        {
            var l = MagasinMontures.DeLEtable(perso);
            if (l.Count == 0) return TextesMontures.Get(langue, "etable.vide");
            var lignes = l.Select(m => TextesMontures.Get(langue, "etable.ligne", m.Id, NomObjet(m.Objet), m.Niveau,
                                                          TextesMontures.Get(langue, m.Sexe == 0 ? "male" : "femelle"),
                                                          m.Senile ? TextesMontures.Get(langue, "senile") : ""));
            return TextesMontures.Get(langue, "etable.titre", l.Count) + "\n" + string.Join("\n", lignes);
        }

        private static string NomObjet(int gid)
        {
            try { return Astresang.Server.Admin.FichesPersonnages.MagasinPersonnages.NomObjetDuMonde(gid); }
            catch { return gid.ToString(CultureInfo.InvariantCulture); }
        }

        /// <summary>L'état : la monture portée (niveau, XP), monté ou à pied, la part d'XP.</summary>
        internal static string Etat(long perso, string? langue)
        {
            var regles = ReglagesMontures.Actuelles();
            var monture = MonturePortee();
            string quoi = TextesMontures.Get(langue, "aucune");
            if (monture != null)
            {
                var (niveau, xp, _) = ReglesMontures.Lire(monture.Effects);
                quoi = niveau >= ReglesMontures.NiveauMax
                    ? TextesMontures.Get(langue, "etat.max", niveau)
                    : TextesMontures.Get(langue, "etat.niveau", niveau, xp.ToString("N0", Fr), ReglesMontures.XpPour(niveau + 1).ToString("N0", Fr));
            }
            string pied = TextesMontures.Get(langue, MagasinMontures.APied(perso) ? "etat.pied" : "etat.monte");
            string part = regles.XpCombat
                ? TextesMontures.Get(langue, "etat.part", MagasinMontures.Pourcent(perso), regles.PourcentMax)
                : TextesMontures.Get(langue, "xp.coupee");
            return $"{quoi} {pied} {part}";
        }

        /// <summary>Staff : met la monture portée à un niveau (essais, dépannage).</summary>
        internal static async Task<string> FixerNiveauAsync(GameSession session, int niveau)
        {
            string langue = session.State.Language;
            var monture = MonturePortee();
            if (monture == null) return TextesMontures.Get(langue, "aucune");
            niveau = Math.Clamp(niveau, 1, ReglesMontures.NiveauMax);
            var effets = ReglesMontures.Effets(monture.Template, monture.Effects.ToList(), ReglesMontures.XpPour(niveau));
            if (!Equipment.Rewrite(monture, monture.Quantity, effets)) return TextesMontures.Get(langue, "echec");
            Equipment.RememberWorn(monture.Uid, monture.Position, effets);
            SuivreDansLEtable(monture.Uid, niveau, ReglesMontures.XpPour(niveau));
            await session.SendAsync(ConnectionProtocol.Push(ServiceFamiliers.MessageObjetModifie, ServiceFamiliers.ObjetModifie(monture)));
            await session.SendAsync(ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            Console.WriteLine($"[Montures] Staff : la monture {monture.Template} (objet {monture.Uid}) du personnage {session.State.CharacterId} mise au niveau {niveau} : " +
                              string.Join(", ", effets.Where(e => e.Effect != ReglesFamiliers.EffetXp).Select(e => $"{e.Effect}={e.Value}")) + ".");
            return TextesMontures.Get(langue, "mj.fait", niveau);
        }
    }
}
