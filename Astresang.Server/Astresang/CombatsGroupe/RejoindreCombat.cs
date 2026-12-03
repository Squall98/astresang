using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.CombatsGroupe
{
    /// <summary>
    /// Rejoindre un combat par l'épée (étape D1b-241), comme l'officiel : pendant le placement d'un
    /// combat contre des monstres, les autres joueurs de la carte voient les épées des deux camps ; un
    /// clic sur celle des joueurs demande à entrer, et le serveur le place dans ce camp s'il reste de la
    /// place et si le chef n'a pas fermé le combat.
    /// </summary>
    /// <remarks>
    /// Messages du client 3.6.10.11 (noms officiels tirés de <c>datos/nombres_reales_3.6.10.10.tsv</c>,
    /// reconnus à leur forme dans <c>datos/protocolo_3.6.10.10.proto</c>, puis vérifiés en jeu : voir le
    /// bilan de l'étape) :
    /// <list type="bullet">
    /// <item><c>hpy</c> ShowChallengeEvent { f1: FightCommonInformation (<c>lny</c>), f2: 0 } : les épées d'un combat.</item>
    /// <item><c>hpr</c> RemoveChallengeEvent { f1: le combat } : les retirer.</item>
    /// <item><c>kay</c> FightJoinRequest { f1: le chef du camp visé (id du groupe de monstres pour l'épée rouge), f2: le combat } : le clic sur l'épée, mesuré le 28/11/2026 (14 octets « 08 d7d5c1ffffffffffff01 10 ea07 » : épée rouge du combat 1002).</item>
    /// <item><c>jzx</c> FightOptionToggleRequest { f1: l'option } : un verrou du chef pendant le placement.</item>
    /// <item><c>kau</c> FightOptionUpdateEvent { f1: camp, f3: option, f4: état, f5: le combat } : le verrou changé.</item>
    /// <item><c>kae</c> FightTeamUpdateEvent { f1: le camp (<c>lgw</c>), f2: le combat } : le camp a changé.</item>
    /// <item>le <c>jss</c> de la carte porte en f12 les combats en placement (comme le
    /// MapComplementaryInformation de l'officiel), pour qui arrive sur la carte.</item>
    /// </list>
    /// FightCommonInformation (<c>lny</c>) : f1 les cases des épées (une par camp), f2 le type (4 : contre
    /// des monstres, comme le f6 du kaa), f3 les camps (<c>lgw</c> : f2 type, f3 chef, f4 côté, f5 membres,
    /// f6 n° du camp), f5 les verrous de chaque camp (<c>lhl</c> : secret, groupe seulement, fermé, aide
    /// demandée), f6 le combat.
    /// Les options suivent l'ordre officiel (Dofus 2 FightOptionsEnum, même numérotation dans le kau
    /// mesuré) : 0 secret (spectateurs), 1 groupe seulement, 2 fermé, 3 aide demandée.
    /// </remarks>
    public static class RejoindreCombat
    {
        public const string CleActif = "combats_groupe.rejoindre";

        public const string OpMontrer = "hpy", OpRetirer = "hpr", OpRejoindre = "kay", OpBasculer = "jzx",
                            OpOption = "kau", OpCamp = "kae";

        /// <summary>Les options d'un combat (numérotation du client).</summary>
        public const int OptionSecret = 0, OptionGroupe = 1, OptionFerme = 2, OptionAide = 3;

        /// <summary>Le type « contre des monstres » (f2 de FightCommonInformation, f6 du kaa).</summary>
        public const int TypeContreMonstres = 4;

        /// <summary>Pourquoi une demande est refusée (Aucun : il entre).</summary>
        public enum Refus
        {
            Aucun,
            Coupe,
            Inconnu,
            TropTard,
            AutreCarte,
            DejaEnCombat,
            CampDesMonstres,
            Complet,
            Ferme,
            GroupeSeulement,
            Quete,
            Expedition,
        }

        /// <summary>Ce qu'on garde d'un combat qui montre ses épées.</summary>
        public sealed class Ouvert
        {
            public long Combat { get; init; }
            public long Carte { get; init; }
            public int CaseBleue { get; init; }
            public int CaseRouge { get; init; }
            public Managers.Vagues.CombatDeQuete? Quete { get; init; }
            /// <summary>Les verrous du camp des joueurs, par option (0 à 3).</summary>
            public bool[] Options { get; } = new bool[4];
        }

        private static readonly ConcurrentDictionary<long, Ouvert> _ouverts = new();
        private static int _abonne;

        public static bool Actif => ReglagesServeur.Booleen(CleActif);

        internal static Ouvert? De(long combat) => _ouverts.TryGetValue(combat, out var o) ? o : null;

        // ─── Ouvrir, retirer ───────────────────────────────────────────────────────────

        /// <summary>
        /// Note un combat contre des monstres qui vient d'être créé (avant ses vagues de quête) : les
        /// cases des épées sur la carte de surface, et la quête qui le réserve s'il y en a une. Rien pour
        /// un kanojedo, un rêve, ou un autre genre de combat.
        /// </summary>
        public static void Noter(FightInstance fight, int caseBleue, int caseRouge, Managers.Vagues.CombatDeQuete? quete)
        {
            if (fight == null || !Actif) return;
            if (fight.Reglas != FightRules.ContraMonstruos) return;
            if (Managers.Kanojedo.IsDojo(fight.RoleplayMapId) || Managers.Dreams.IsDreamMap(fight.RoleplayMapId)) return;
            Abonner();
            _ouverts[fight.FightId] = new Ouvert
            {
                Combat = fight.FightId, Carte = fight.RoleplayMapId,
                CaseBleue = caseBleue, CaseRouge = caseRouge, Quete = quete,
            };
        }

        /// <summary>Montre les épées aux autres joueurs de la carte de surface.</summary>
        public static async Task MontrerAsync(FightInstance fight)
        {
            var o = fight == null ? null : De(fight.FightId);
            if (o == null || fight!.State != FightState.Placement) return;
            byte[] trame = ConnectionProtocol.Push(OpMontrer, Pb.New().Msg(1, CombatCommun(fight, o)).Build());
            int n = await AuxSpectateursAsync(o.Carte, trame);
            Console.WriteLine($"[Groupe] Combat #{fight.FightId} : épées montrées sur la carte {o.Carte} ({n} joueur(s)).");
        }

        /// <summary>Retire les épées (le combat commence ou finit).</summary>
        public static async Task RetirerAsync(long combat)
        {
            if (!_ouverts.TryRemove(combat, out var o)) return;
            byte[] trame = ConnectionProtocol.Push(OpRetirer, Pb.New().Var(1, combat).Build());
            await AuxSpectateursAsync(o.Carte, trame);
            Console.WriteLine($"[Groupe] Combat #{combat} : épées retirées de la carte {o.Carte}.");
        }

        /// <summary>Ceux de la carte qui ne sont pas en combat.</summary>
        private static async Task<int> AuxSpectateursAsync(long carte, byte[] trame)
        {
            int n = 0;
            foreach (var s in SessionRegistry.OnMap(carte))
            {
                if (s.State.FightId != 0 || s.State.IsInFight) continue;
                try { await s.SendAsync(trame); n++; }
                catch (Exception ex) { Program.LogDebug($"[Groupe] Épées non envoyées à {s.CharacterId} : {ex.Message}"); }
            }
            return n;
        }

        /// <summary>Le f12 du jss : les combats de cette carte encore en placement.</summary>
        internal static byte[]? ComplementCarte(long carte, long compte)
        {
            if (_ouverts.IsEmpty) return null;
            var pb = Pb.New();
            bool un = false;
            foreach (var o in _ouverts.Values.Where(x => x.Carte == carte))
            {
                var fight = FightHandler.CombatePorId(o.Combat);
                if (fight == null || fight.State != FightState.Placement) continue;
                pb.Msg(12, CombatCommun(fight, o));
                un = true;
            }
            return un ? pb.Build() : null;
        }

        // ─── Ce que voit le client ─────────────────────────────────────────────────────

        /// <summary>FightCommonInformation (lny).</summary>
        internal static Pb CombatCommun(FightInstance fight, Ouvert o)
        {
            var lny = Pb.New()
                .Packed(1, new long[] { o.CaseBleue, o.CaseRouge })
                .Var(2, TypeContreMonstres)
                .Msg(3, Camp(fight, FightInstance.Azules))
                .Msg(3, Camp(fight, FightInstance.Rojos))
                .Msg(5, Options(o.Options))
                .Msg(5, Options(new bool[4]))
                .Var(6, fight.FightId);
            return lny;
        }

        /// <summary>FightTeamInformation (lgw) : f2 type (0 joueurs, 1 monstres), f3 chef, f4 côté, f5 membres, f6 n° du camp.</summary>
        internal static Pb Camp(FightInstance fight, int equipo)
        {
            var membres = fight.Bando(equipo).Where(f => !f.EsInvocado).ToList();
            bool monstres = equipo == FightInstance.Rojos;
            long chef = monstres ? fight.DefenderLeaderId : fight.ChallengerLeaderId;
            var lmt = Pb.New();
            foreach (var f in membres) lmt.Msg(1, Membre(f));
            return Pb.New()
                .VarIfNotZero(2, monstres ? 1 : 0)
                .Var(3, chef)
                .VarIfNotZero(4, monstres ? 0 : 1)     // le kae mesuré porte f4 = 1 pour le camp des joueurs
                .Msg(5, lmt)
                .VarIfNotZero(6, equipo);
        }

        /// <summary>FightTeamMemberInformation (lnq) : f2 id ; f1 personnage { niveau, nom } ou f3 monstre { modèle, grade }.</summary>
        private static Pb Membre(Fighter f)
        {
            var lnq = Pb.New().Var(2, f.Id);
            if (f.IsMonster) lnq.Msg(3, Pb.New().Var(1, f.MonsterId).Var(2, f.GradeIndex + 1));
            else lnq.Msg(1, Pb.New().Var(1, f.Level).StrIfNotEmpty(2, f.Name));
            return lnq;
        }

        /// <summary>FightOptionsInformation (lhl) : secret, groupe seulement, fermé, aide demandée.</summary>
        private static Pb Options(bool[] options)
        {
            var lhl = Pb.New();
            for (int i = 0; i < 4; i++) if (options[i]) lhl.Var(i + 1, 1);
            return lhl;
        }

        // ─── Rejoindre ─────────────────────────────────────────────────────────────────

        /// <summary>Ce qu'on sait du joueur qui demande, pour <see cref="Verifier"/>.</summary>
        public readonly record struct Demandeur(long Id, long Carte, bool EnCombat, bool MemeGroupeQueLeChef,
                                                bool AUneQueteValide, bool ExpeditionPermet);

        /// <summary>
        /// Peut-il entrer dans le camp des joueurs de ce combat ? Code pur, testé. L'ordre suit ce qui
        /// se voit : trop tard, ailleurs, occupé, mauvais camp, plein, fermé, réservé au groupe.
        /// Aucun contrôle de niveau : l'officiel n'en a pas pour un combat contre des monstres (aucune
        /// source n'en mentionne ; rien inventé).
        /// </summary>
        public static Refus Verifier(FightInstance? fight, Ouvert? o, long chefVise, Demandeur d, int maxJoueurs)
        {
            if (fight == null || o == null) return Refus.Inconnu;
            if (fight.State != FightState.Placement) return Refus.TropTard;
            if (d.Carte != o.Carte) return Refus.AutreCarte;
            if (d.EnCombat || fight.EstaDentro(d.Id)) return Refus.DejaEnCombat;
            if (chefVise != 0 && (chefVise == fight.DefenderLeaderId || fight.Rojo.Any(f => f.Id == chefVise)))
                return Refus.CampDesMonstres;
            int joueurs = fight.Azul.Count(f => !f.IsMonster && !f.EsInvocado);
            if (joueurs >= Math.Clamp(maxJoueurs, 1, 8)) return Refus.Complet;
            if (o.Options[OptionFerme]) return Refus.Ferme;
            if (o.Options[OptionGroupe] && !d.MemeGroupeQueLeChef) return Refus.GroupeSeulement;
            if (!d.AUneQueteValide) return Refus.Quete;
            if (!d.ExpeditionPermet) return Refus.Expedition;
            return Refus.Aucun;
        }

        /// <summary>Lit le FightJoinRequest : (chef du camp visé, combat).</summary>
        internal static (long Chef, long Combat) Lire(byte[] payload)
        {
            byte[]? kay = ConnectionProtocol.ReadPayload(payload, OpRejoindre);
            if (kay == null) return (0, 0);
            long chef = 0, combat = 0;
            foreach (var f in ProtoMessage.Parse(kay).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) chef = f.VarIntValue;
                else if (f.FieldNumber == 2) combat = f.VarIntValue;
            }
            return (chef, combat);
        }

        /// <summary>Le clic sur l'épée.</summary>
        public static async Task RejoindreAsync(GameSession s, byte[] payload)
        {
            var (chef, combat) = Lire(payload);
            Console.WriteLine($"[Groupe] {s.State.CharacterName} ({s.CharacterId}) demande à rejoindre le combat #{combat} (camp de {chef}).");
            if (!Actif) { await DireAsync(s, Refus.Coupe); return; }

            var fight = FightHandler.CombatePorId(combat);
            var o = De(combat);
            long chefDuCombat = fight?.ChallengerLeaderId ?? 0;
            var groupe = Managers.Parties.Of(s.CharacterId);
            bool memeGroupe = groupe != null && Managers.Parties.IsInParty(s.CharacterId)
                              && Managers.Parties.MembersOf(groupe).Contains(chefDuCombat);
            bool quete = o?.Quete == null || Managers.Quests.PeutRejoindre(s.State.Quests, o.Quete);
            bool expedition = o == null || Expeditions.DialogueHomer.Monde.PeutCombattre(s.CharacterId, o.Carte);
            bool enCombat = s.State.IsInFight || s.State.FightId != 0 || FightHandler.FightOf(s.CharacterId) != null;
            var d = new Demandeur(s.CharacterId, s.State.MapId, enCombat, memeGroupe, quete, expedition);

            Refus motif;
            bool entre = false;
            // Un seul à la fois par combat : deux clics en même temps ne prennent pas la même dernière place.
            await Verrou(combat).WaitAsync();
            try
            {
                motif = Verifier(fight, o, chef, d, CombatsGroupe.MaxJoueurs);
                if (motif == Refus.Aucun)
                {
                    entre = await FightHandler.RejoindreLePlacementAsync(s, fight!, azul: true);
                    if (!entre) motif = Refus.TropTard;
                }
            }
            finally { Verrou(combat).Release(); }

            if (!entre)
            {
                Console.WriteLine($"[Groupe] {s.CharacterId} n'entre pas dans le combat #{combat} : {motif}.");
                await DireAsync(s, motif);
                return;
            }
            Console.WriteLine($"[Groupe] {s.State.CharacterName} ({s.CharacterId}) rejoint par l'épée le combat #{combat} " +
                              $"({fight!.Azul.Count(f => !f.IsMonster && !f.EsInvocado)} joueur(s)).");
            // La carte voit le camp grandir.
            byte[] kae = ConnectionProtocol.Push(OpCamp,
                Pb.New().Msg(1, Camp(fight, FightInstance.Azules)).Var(2, fight.FightId).Build());
            await AuxSpectateursAsync(o!.Carte, kae);
        }

        private static readonly ConcurrentDictionary<long, SemaphoreSlim> _verrous = new();
        private static SemaphoreSlim Verrou(long combat) => _verrous.GetOrAdd(combat, _ => new SemaphoreSlim(1, 1));

        private static Task DireAsync(GameSession s, Refus motif)
        {
            string cle = motif switch
            {
                Refus.Coupe => "rejoindre_coupe",
                Refus.TropTard or Refus.Inconnu => "rejoindre_trop_tard",
                Refus.AutreCarte => "rejoindre_autre_carte",
                Refus.DejaEnCombat => "rejoindre_occupe",
                Refus.CampDesMonstres => "rejoindre_camp",
                Refus.Complet => "rejoindre_complet",
                Refus.Ferme => "rejoindre_ferme",
                Refus.GroupeSeulement => "rejoindre_groupe",
                Refus.Quete => "rejoindre_quete",
                Refus.Expedition => "rejoindre_expedition",
                _ => "rejoindre_trop_tard",
            };
            return s.SendAsync(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn,
                ConnectionProtocol.BuildNotice(TextesCombatsGroupe.Get(s.State.Language, cle))));
        }

        // ─── Les verrous du chef ───────────────────────────────────────────────────────

        /// <summary>Lit l'option d'un FightOptionToggleRequest (jzx { f1 }) ; -1 si illisible.</summary>
        internal static int LireOption(byte[] payload)
        {
            byte[]? jzx = ConnectionProtocol.ReadPayload(payload, OpBasculer);
            if (jzx == null) return -1;
            foreach (var f in ProtoMessage.Parse(jzx).Fields)
                if (f.FieldNumber == 1 && f.WireType == 0) return (int)f.VarIntValue;
            return 0;   // proto3 : l'option 0 (secret) ne s'écrit pas
        }

        /// <summary>
        /// Le chef du camp des joueurs bascule un verrou pendant le placement. Seul le chef le peut
        /// (comme l'officiel) ; tout le combat et la carte voient le nouvel état. Vrai si basculé.
        /// </summary>
        public static bool Basculer(FightInstance? fight, long qui, int option)
        {
            var o = fight == null ? null : De(fight.FightId);
            if (o == null || fight!.State != FightState.Placement) return false;
            if (option < 0 || option > 3 || qui != fight.ChallengerLeaderId) return false;
            lock (o) o.Options[option] = !o.Options[option];
            return true;
        }

        /// <summary>L'état d'un verrou du camp des joueurs (faux si le combat n'est pas noté).</summary>
        internal static bool EtatOption(long combat, int option)
            => option is >= 0 and <= 3 && De(combat) is { } o && o.Options[option];

        /// <summary>
        /// Les chefs à annoncer par les kae (FightTeamUpdateEvent) du placement, un par camp où il y a
        /// une personne, celui du camp du destinataire en dernier (étape D1b-246).
        /// </summary>
        /// <remarks>
        /// Lu dans le client (fjq, la fiche du combat en cours) : chaque kae reçu écrit son f1.f3 (le chef
        /// du camp, FightTeamInformation.leaderId) comme chef du combat, puis l'écran du placement
        /// (EndTurnWidgetUI.UpdateButtons) n'allume les quatre verrous que si ce chef est le joueur.
        /// Avant, le serveur envoyait un kae par personne, chacun avec SON id en f3 : avec deux joueurs,
        /// le dernier kae faisait du second le chef chez tout le monde, et les boutons du vrai chef
        /// restaient grisés. Seul, ou en duel (un joueur par camp), rien ne change.
        /// </remarks>
        internal static List<long> ChefsDesCamps(FightInstance fight, long destinataire)
        {
            var chefs = new List<long>();
            long sien = 0;
            foreach (var camp in new[] { fight.Azul, fight.Rojo })
            {
                var chef = camp.FirstOrDefault(f => !f.IsMonster && !f.EsInvocado);
                if (chef == null) continue;
                if (camp.Any(f => f.Id == destinataire)) sien = chef.Id;
                else chefs.Add(chef.Id);
            }
            if (sien != 0) chefs.Add(sien);
            return chefs;
        }

        /// <summary>Délai du rappel des chefs (ms), pour les tests.</summary>
        internal static int DelaiRappelMs { get; set; } = 1500;

        /// <summary>
        /// Rappelle au joueur, un peu après son entrée dans le placement, le chef de chaque camp (kae)
        /// et l'état des verrous (kau). Le client ne relit le chef qu'à la réception d'un kae
        /// (FightLeaderInfoChanged → EndTurnWidgetUI.UpdateButtons) ; or ceux de l'entrée arrivent
        /// pendant le chargement de l'écran de combat, avant que le cadre des boutons n'écoute : les
        /// verrous restaient grisés (étape D1b-246, vu en jeu).
        /// </summary>
        public static async Task RappelerLeChefAsync(GameSession? s, FightInstance? fight)
        {
            if (s == null || fight == null) return;
            try
            {
                await Task.Delay(DelaiRappelMs);
                if (fight.State != FightState.Placement || !fight.EstaDentro(s.CharacterId)) return;
                foreach (long chef in ChefsDesCamps(fight, s.CharacterId))
                    await s.SendAsync(ConnectionProtocol.Push(OpCamp,
                        Astresang.Server.Network.FightProtocol.BuildFighterInFight(chef, fight.FightId)));
                if (De(fight.FightId) is { } o)
                    for (int i = 0; i < 4; i++)
                        if (o.Options[i]) await s.SendAsync(ConnectionProtocol.Push(OpOption, OptionMaj(fight.FightId, i, true)));
            }
            catch (Exception ex) { Program.LogDebug($"[Groupe] Rappel du chef non envoyé à {s.CharacterId} : {ex.Message}"); }
        }

        /// <summary>FightOptionUpdateEvent (kau) : f1 camp, f3 option, f4 état, f5 combat.</summary>
        internal static byte[] OptionMaj(long combat, int option, bool etat)
            => Pb.New().VarIfNotZero(3, option).VarIfNotZero(4, etat ? 1 : 0).Var(5, combat).Build();

        /// <summary>Le jzx reçu en combat (appelé par la chaîne du combat).</summary>
        public static async Task BasculerAsync(GameSession? s, FightInstance? fight, byte[] payload)
        {
            int option = LireOption(payload);
            long qui = s?.CharacterId ?? 0;
            if (fight == null || !Basculer(fight, qui, option))
            {
                Console.WriteLine($"[Groupe] Verrou {option} demandé par {qui} : refusé (pas le chef, ou plus en placement).");
                return;
            }
            bool etat = De(fight.FightId)!.Options[option];
            Console.WriteLine($"[Groupe] Combat #{fight.FightId} : {qui} met l'option {option} à {(etat ? "oui" : "non")}.");
            byte[] trame = ConnectionProtocol.Push(OpOption, OptionMaj(fight.FightId, option, etat));
            await FightHandler.RetosATodosAsync(fight, trame);
            await AuxSpectateursAsync(De(fight.FightId)!.Carte, trame);
        }

        // ─── Abonnements ───────────────────────────────────────────────────────────────

        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            Accroches.AjouterComplementCarte("combats-epees", ComplementCarte);
            FightEvents.Empieza += f => _ = RetirerEnFondAsync(f.FightId);
            FightEvents.Acaba += (f, azulGana) => _ = RetirerEnFondAsync(f.FightId);
            FightEvents.Anula += f => _ = RetirerEnFondAsync(f.FightId);
        }

        private static async Task RetirerEnFondAsync(long combat)
        {
            try { await RetirerAsync(combat); }
            catch (Exception ex) { Console.WriteLine($"[Groupe] Épées du combat #{combat} non retirées : {ex.Message}"); }
            _verrous.TryRemove(combat, out _);
        }

        /// <summary>Pour les tests : noter un combat sans passer par les réglages.</summary>
        internal static void Poser(Ouvert o) => _ouverts[o.Combat] = o;

        /// <summary>Pour les tests.</summary>
        internal static void Oublier(long combat) => _ouverts.TryRemove(combat, out _);
    }

    /// <summary>La route du clic sur l'épée.</summary>
    internal sealed class RoutesRejoindreCombat : IDeclareMessages
    {
        public RoutesRejoindreCombat() => RejoindreCombat.Abonner();

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(RejoindreCombat.OpRejoindre, "combat : rejoindre par l'épée (FightJoinRequest)",
                c => RejoindreCombat.RejoindreAsync(c.Session, c.Payload));
            // D1b-246 : le jzx n'arrivait jamais à la chaîne du combat (la porte de GameNodeProxy est une
            // liste fermée qui ne le contient pas : « PAQUET CLIENT NON GÉRÉ » vu en jeu) ; il passe ici.
            yield return new RouteMessage(RejoindreCombat.OpBasculer, "combat : verrou du chef au placement (FightOptionToggleRequest)",
                c => RejoindreCombat.BasculerAsync(c.Session, FightHandler.FightOf(c.Session.CharacterId), c.Payload));
        }

    }

    /// <summary>Le réglage de l'épée (panel, module « Combats »).</summary>
    internal sealed class ReglagesRejoindreCombat : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(RejoindreCombat.CleActif, "Combats",
                "Rejoindre un combat contre des monstres en cliquant sur son épée pendant le placement (comme l'officiel).",
                true);
        }
    }
}
