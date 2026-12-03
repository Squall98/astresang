using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Social
{
    /// <summary>
    /// « Suivre ce membre » dans un groupe (étape D1b-31) : une flèche sur la carte et la boussole vers le
    /// membre suivi, tenue à jour quand il change de carte, et l'icône « suivi » sur sa ligne du groupe.
    /// Lu dans le client (PlayerMenuMaker.OnFollowMember, ffd, ffl, ees) :
    ///
    ///   suivre             C→S imr { f1 id du membre, f2 groupe, f3 vrai = « faire suivre tout le groupe » }
    ///   ne plus suivre     C→S ikx { f2 id du membre, f3 groupe }
    ///   état du suivi      S→C ikf { f1 groupe, f2 membre suivi, f3 vrai (accepté), f4 suivi oui/non }
    ///                      (le client montre ou cache tx_followArrow sur la ligne du membre)
    ///   flèche de carte    S→C lsd { f2 2 = membre du groupe, f3 lsa { f1 membre, f3 actif }, f4 lfe { x, y } }
    ///                      (inactif : la flèche s'enlève)
    ///   messages           0/1662 « Tu suis le déplacement de {0} », 0/1663 « {0} suit ton déplacement »,
    ///                      0/1661 et 0/1664 pour l'arrêt.
    ///
    /// Comme le serveur officiel (les captures du groupe : à l'entrée dans le groupe, celui qui invitait reçoit
    /// « {0} suit ton déplacement »), celui qui rejoint un groupe suit son chef. La flèche se met à jour toutes
    /// les deux secondes au plus (minuterie du module), et le suivi s'arrête tout seul quand l'un des deux
    /// quitte le groupe ou le jeu.
    /// </summary>
    public static class SuiviGroupe
    {
        public const string Suivre = "imr";
        public const string NePlusSuivre = "ikx";
        public const string EtatSuivi = "ikf";
        public const string Boussole = "lsd";

        public const int TuSuis = 1662, TeSuit = 1663, TuNeSuisPlus = 1661, NeTeSuitPlus = 1664;

        /// <summary>Le type « membre du groupe » de la boussole (lrw).</summary>
        public const int BoussoleGroupe = 2;

        private sealed class Lien
        {
            public long Suivi;
            public int Groupe;
            public long DerniereCarte = -1;
        }

        /// <summary>Qui suit qui : suiveur → suivi.</summary>
        private static readonly ConcurrentDictionary<long, Lien> Liens = new();

        public static long QuiSuit(long suiveur) => Liens.TryGetValue(suiveur, out var l) ? l.Suivi : 0;

        public static IReadOnlyList<long> Suiveurs(long suivi) => Liens.Where(p => p.Value.Suivi == suivi).Select(p => p.Key).ToList();

        // ─── Messages ───────────────────────────────────────────────────────────────────────

        public static byte[] Etat(int groupe, long suivi, bool suit)
            => Pb.New().Var(1, groupe).Var(2, suivi).Var(3, 1).VarIfNotZero(4, suit ? 1 : 0).Build();

        public static byte[] Fleche(long membre, bool actif, int x, int y)
            => Pb.New()
                .Var(2, BoussoleGroupe)
                .Msg(3, Pb.New().Var(1, membre).VarIfNotZero(3, actif ? 1 : 0))
                .Msg(4, Pb.New().VarIfNotZero(1, x).VarIfNotZero(2, y))
                .Build();

        private static byte[] Info(int id, string nom)
            => ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildSystemMessage(id, nom));

        private static (int X, int Y) Coordonnees(long carte)
            => MapManager.Maps.TryGetValue(carte, out var m) ? (m.PosX, m.PosY) : (0, 0);

        // ─── Commencer, arrêter ─────────────────────────────────────────────────────────────

        /// <summary><paramref name="suiveur"/> suit <paramref name="suivi"/>, du même groupe. Faux sinon.</summary>
        public static async Task<bool> CommencerAsync(GameSession suiveur, long suivi, int groupe, bool annoncer = true)
        {
            long moi = suiveur.State.CharacterId;
            if (suivi == 0 || suivi == moi) return false;
            var party = Parties.Of(moi);
            if (party == null || party.Id != groupe || !Parties.MembersOf(party).Contains(suivi)) return false;
            var lui = SessionRegistry.FindByCharacter(suivi);
            if (lui == null) return false;

            // Un seul suivi à la fois : l'ancien s'arrête.
            if (Liens.TryGetValue(moi, out var ancien) && ancien.Suivi != suivi) await ArreterAsync(suiveur, annoncer);

            var lien = new Lien { Suivi = suivi, Groupe = groupe, DerniereCarte = lui.State.MapId };
            Liens[moi] = lien;
            var (x, y) = Coordonnees(lui.State.MapId);
            await suiveur.SendAsync(ConnectionProtocol.Push(EtatSuivi, Etat(groupe, suivi, true)));
            await suiveur.SendAsync(ConnectionProtocol.Push(Boussole, Fleche(suivi, true, x, y)));
            if (annoncer)
            {
                await suiveur.SendAsync(Info(TuSuis, lui.State.CharacterName ?? ""));
                await lui.SendAsync(Info(TeSuit, suiveur.State.CharacterName ?? ""));
            }
            Console.WriteLine($"[Suivi] {suiveur.State.CharacterName} suit {lui.State.CharacterName} (groupe {groupe}, [{x},{y}]).");
            return true;
        }

        /// <summary>Arrête le suivi de <paramref name="suiveur"/> : l'icône et la flèche s'enlèvent.</summary>
        public static async Task ArreterAsync(GameSession suiveur, bool annoncer = true)
        {
            long moi = suiveur.State.CharacterId;
            if (!Liens.TryRemove(moi, out var lien)) return;
            await ArreterChezLuiAsync(suiveur, lien, annoncer);
        }

        private static async Task ArreterChezLuiAsync(GameSession? suiveur, Lien lien, bool annoncer)
        {
            var lui = SessionRegistry.FindByCharacter(lien.Suivi);
            if (suiveur != null && suiveur.IsInWorld)
            {
                await suiveur.SendAsync(ConnectionProtocol.Push(EtatSuivi, Etat(lien.Groupe, lien.Suivi, false)));
                await suiveur.SendAsync(ConnectionProtocol.Push(Boussole, Fleche(lien.Suivi, false, 0, 0)));
                if (annoncer && lui != null) await suiveur.SendAsync(Info(TuNeSuisPlus, lui.State.CharacterName ?? ""));
            }
            if (annoncer && lui != null && suiveur != null) await lui.SendAsync(Info(NeTeSuitPlus, suiveur.State.CharacterName ?? ""));
            Console.WriteLine($"[Suivi] {suiveur?.State.CharacterName ?? "?"} ne suit plus {lui?.State.CharacterName ?? lien.Suivi.ToString()}.");
        }

        // ─── Les messages du client ─────────────────────────────────────────────────────────

        public static async Task SuivreAsync(GameSession moi, byte[]? imr)
        {
            if (imr == null) return;
            long membre = 0; int groupe = 0; bool tous = false;
            foreach (var f in ProtoMessage.Parse(imr).Fields)
            {
                if (f.WireType != 0) continue;
                if (f.FieldNumber == 1) membre = f.VarIntValue;
                else if (f.FieldNumber == 2) groupe = (int)f.VarIntValue;
                else if (f.FieldNumber == 3) tous = f.VarIntValue != 0;
            }
            if (!tous)
            {
                if (!await CommencerAsync(moi, membre, groupe))
                    Console.WriteLine($"[Suivi] {moi.State.CharacterName} ne peut pas suivre {membre} (groupe {groupe}).");
                return;
            }

            // « Faire suivre ce membre par tout le groupe » : le chef seulement.
            var party = Parties.Get(groupe);
            if (party == null || party.LeaderId != moi.State.CharacterId) return;
            foreach (long autre in Parties.MembersOf(party))
            {
                if (autre == membre) continue;
                if (SessionRegistry.FindByCharacter(autre) is { } s) await CommencerAsync(s, membre, groupe);
            }
        }

        public static async Task NePlusSuivreAsync(GameSession moi, byte[]? ikx)
        {
            if (ikx == null) return;
            long membre = 0;
            foreach (var f in ProtoMessage.Parse(ikx).Fields)
                if (f.FieldNumber == 2 && f.WireType == 0) membre = f.VarIntValue;
            long suivi = QuiSuit(moi.State.CharacterId);
            if (suivi == 0 || (membre != 0 && membre != suivi)) return;
            await ArreterAsync(moi);
        }

        // ─── La minuterie : la flèche suit le membre, le suivi s'arrête quand il n'a plus lieu d'être ─────

        private static Timer? _minuterie;
        private static int _enCours;

        public static void Demarrer()
        {
            _minuterie ??= new Timer(_ => _ = TourAsync(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }

        public static async Task TourAsync()
        {
            if (Interlocked.Exchange(ref _enCours, 1) == 1) return;
            try
            {
                foreach (var (suiveurId, lien) in Liens.ToArray())
                {
                    var suiveur = SessionRegistry.FindByCharacter(suiveurId);
                    var lui = SessionRegistry.FindByCharacter(lien.Suivi);
                    var party = Parties.Of(suiveurId);
                    bool garde = suiveur != null && suiveur.IsInWorld && lui != null && lui.IsInWorld
                                 && party != null && party.Id == lien.Groupe && Parties.MembersOf(party).Contains(lien.Suivi);
                    if (!garde)
                    {
                        if (Liens.TryRemove(new KeyValuePair<long, Lien>(suiveurId, lien)))
                            await ArreterChezLuiAsync(suiveur, lien, annoncer: lui != null && suiveur != null);
                        continue;
                    }
                    long carte = lui!.State.MapId;
                    if (carte == lien.DerniereCarte) continue;
                    lien.DerniereCarte = carte;
                    var (x, y) = Coordonnees(carte);
                    await suiveur!.SendAsync(ConnectionProtocol.Push(Boussole, Fleche(lien.Suivi, true, x, y)));
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Suivi] Minuterie : {ex.Message}"); }
            finally { Interlocked.Exchange(ref _enCours, 0); }
        }

        /// <summary>Pour les tests.</summary>
        public static void Oublier() => Liens.Clear();
    }
}
