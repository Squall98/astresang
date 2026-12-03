using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Combat;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Handlers
{
    public static partial class FightHandler
    {
        /// <summary>Construit le combat en entier avant que le sac ou les sessions changent.</summary>
        internal static FightInstance? PreparerAreneDAmes(IReadOnlyList<Equipment.ItemEffect> effets)
        {
            var joueur = SessionContext.State;
            if (joueur.CharacterId <= 0 || joueur.IsInFight || joueur.FightId != 0
                || FightOf(joueur.CharacterId) != null) return null;

            if (!AreneDAmes.Salles.TryGetValue(joueur.MapId, out long plateau) || plateau <= 0
                || MapManager.GetMapInfo(joueur.MapId) == null || MapManager.GetMapInfo(plateau) == null)
                return null;

            var sol = PlacementGround(plateau);
            if (sol.Count < FightInstance.PlacesForBothTeams) return null;

            var membres = AreneDAmes.LireGroupe(effets);
            if (membres == null || membres.Count > FightInstance.PlacesForBothTeams / 2) return null;

            var combat = new FightInstance(Interlocked.Increment(ref _nextFightId), joueur.MapId, plateau)
            {
                Reglas = FightRules.AreneDAmes,
                DefenderLeaderId = ActorIds.NuevoMonstruo(),
            };
            combat.GeneratePlacementCells(sol);
            combat.AddPlayer(BuildPlayerFighter(combat));
            foreach (var membre in membres)
                combat.AddMonster(BuildMonsterFighter(membre, -1 - combat.Rojo.Count,
                    combat.RedPlacementCells[combat.Rojo.Count]));
            return combat;
        }

        /// <summary>Engage le porteur après le débit, puis les compagnons disponibles dans la salle.</summary>
        /// <summary>Pour les tests : une faute au milieu de l'installation (D1b-181b).</summary>
        internal static Action<FightInstance>? FauteDInstallationPourTests;

        /// <summary>Pour les tests : le compagnon porté, sans lire la base (D1b-290).</summary>
        internal static Func<long, int>? PorteDesCompagnonsPourTests;

        internal static List<GameSession> InstallerAreneDAmes(FightInstance combat)
        {
            var joueur = SessionContext.State;
            PlacerDansCombat(combat, combat.Azul[0], joueur, 0);
            FauteDInstallationPourTests?.Invoke(combat);
            var groupe = MeterAlGrupo(combat, combat.RoleplayMapId, 0);
            // D1b-290 : les compagnons équipés du porteur et de son groupe entrent aussi (l'officiel les admet
            // dans l'arène des âmes), après les monstres pour prendre l'id libre suivant.
            Ajouts.Compagnons.Compagnons.FaireEntrer(combat,
                PorteDesCompagnonsPourTests ?? Ajouts.Compagnons.Compagnons.Porte, c => PonerAlCompagnon(combat, c));
            _activeFights[combat.FightId] = combat;
            return groupe;
        }

        /// <summary>
        /// D1b-181b : défait une installation qui n'a pas abouti (le combat sort de la liste, le porteur et les
        /// compagnons retrouvent carte, case et drapeaux d'avant). Rien n'a encore été envoyé au jeu.
        /// </summary>
        internal static void DefaireAreneDAmes(FightInstance combat, SessionState joueur,
            (long Carte, int Case, long CarteRp, int CaseRp, long Groupe) avant)
        {
            combat.CancelPlacementTimer();
            combat.CancelTurnTimer();
            _activeFights.TryRemove(combat.FightId, out _);
            foreach (var (id, (carte, cellule)) in combat.DeDondeVenian.ToList())
            {
                var etat = id == joueur.CharacterId ? joueur : SessionRegistry.FindByCharacter(id)?.State;
                if (etat == null || etat.FightId != combat.FightId) continue;
                etat.MapId = carte;
                etat.CellId = cellule;
                etat.RoleplayMapId = 0;
                etat.RoleplayCellId = 0;
                etat.FightId = 0;
                etat.IsInFight = false;
                etat.CurrentFightMobId = 0;
            }
            if (joueur.FightId == 0)
            {
                (joueur.MapId, joueur.CellId, joueur.RoleplayMapId, joueur.RoleplayCellId, joueur.CurrentFightMobId) = avant;
                joueur.IsInFight = false;
            }
        }

        internal static async Task EntrerDansAreneDAmesAsync(NetworkStream? stream, FightInstance combat, List<GameSession> groupe)
        {
            Program.LogDebug($"[Arène des âmes] Combat #{combat.FightId}, carte {combat.MapId}, {combat.Rojo.Count} monstre(s).");
            if (stream == null) return;
            StartPlacementCountdown(stream, combat, combat.Reglas.RelojDeColocacion * 100);
            try { await SendFightEntryAsync(stream, combat); }
            finally { await EntradaDelGrupoAsync(combat, groupe); }
        }

        private static void PlacerDansCombat(FightInstance combat, Fighter combattant, SessionState joueur, long groupe)
        {
            joueur.RoleplayMapId = joueur.MapId;
            joueur.RoleplayCellId = joueur.CellId;
            combat.DeDondeVenian[joueur.CharacterId] = (joueur.MapId, joueur.CellId);
            joueur.MapId = combat.MapId;
            joueur.CellId = combattant.CellId;
            joueur.FightId = combat.FightId;
            joueur.IsInFight = true;
            joueur.CurrentFightMobId = groupe;
            combat.ForgetPreparation(joueur.CharacterId);
        }
    }
}
