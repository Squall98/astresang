using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Alignements
{
    internal sealed class HonneurEtAiles : IDeclareCommandes
    {
        private static readonly ConditionalWeakTable<FightInstance, object> GagnesParLeStaff = new();
        private static readonly ConditionalWeakTable<FightInstance, object> Abandonnes = new();
        private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Textes = new(() =>
        {
            string fichier = Paths.Resolve("textes_alignements.json");
            return File.Exists(fichier)
                ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(fichier)) ?? new()
                : new();
        });

        public IEnumerable<CommandeDeclaree> Commandes()
        {
            yield return new(new CommandeCatalogue(".ailes", ".ailes", [".wings"], CommandHandler.CategorieJoueurs,
                ".ailes [montrer|cacher|dons]", "Déployer ou replier les ailes d’alignement ; « dons » : titre, rang et dons.", false, ""),
                null, TraiterAsync);
        }

        /// <summary>Un combattant a quitté ce combat (abandon, ou sorti de l'extérieur).</summary>
        internal static void NoterAbandon(FightInstance combat) => Abandonnes.GetValue(combat, _ => new object());

        /// <summary>Le combat s'est joué jusqu'au bout : ni gagné par le staff, ni terminé après un abandon.</summary>
        internal static bool FinDisputee(FightInstance combat)
            => !GagnesParLeStaff.TryGetValue(combat, out _) && !Abandonnes.TryGetValue(combat, out _);

        internal static void Brancher()
        {
            FightEvents.GanaElStaff += (combat, _) => GagnesParLeStaff.GetValue(combat, _ => new object());
            // Relecture D1b-192 (M4) : deux comptes de camps opposés ne se donnent pas d'honneur en abandonnant un défi.
            FightEvents.Abandona += (combat, _, _) => NoterAbandon(combat);
            FightEvents.Acaba += AuFin;
        }

        internal static string Texte(string langue, string cle)
        {
            if (!Textes.Value.TryGetValue(cle, out var traductions)) return ".ailes [montrer|cacher]";
            return traductions.GetValueOrDefault(langue) ?? traductions.GetValueOrDefault("fr") ?? cle;
        }

        private static async Task TraiterAsync(ContexteCommande c)
        {
            // D1b-277 : « .ailes dons » montre le titre du grade, le rang d'ordre et ses dons (tables du client).
            if (c.Arguments.Trim().ToLowerInvariant() is "dons" or "titre" or "gifts" or "title")
            {
                var a0 = SessionContext.State.Alignement;
                int g0 = a0.Camp == 0 ? 0 : ServiceAlignement.Donnees?.Grade(a0.Honneur) ?? 0;
                foreach (var ligne in DonsEtTitres.Resume(a0, g0, c.Langue)) await c.Repondre(ligne);
                return;
            }
            bool? ailes = c.Arguments.Trim().ToLowerInvariant() switch
            {
                "montrer" or "show" => true,
                "cacher" or "hide" => false,
                _ => null
            };
            var etat = SessionContext.State;
            if (ailes == null)
            {
                var a = etat.Alignement;
                int grade = a.Camp == 0 ? 0 : ServiceAlignement.Donnees?.Grade(a.Honneur) ?? 0;
                await c.Repondre(string.Format(Texte(c.Langue, "aide"), a.Niveau, a.Rang, grade, a.Honneur));
                return;
            }

            if (c.Stream == null || !await BasculerAsync(c.Stream, etat, ailes.Value))
                await c.Repondre(Texte(c.Langue, "indisponible"));
        }

        internal static async Task<bool> BasculerAsync(NetworkStream stream, SessionState etat, bool montrer)
        {
            lock (etat)
            {
                if (etat.CharacterId <= 0 || etat.IsInFight || ServiceAlignement.Donnees == null || etat.Alignement.Camp == 0)
                    return false;
                var apres = etat.Alignement.AvecAiles(montrer, (int)ReglagesServeur.Entier(ReglagesAlignement.PerteAiles));
                if (apres == etat.Alignement) return true;
                if (!Enregistrer(etat, apres)) return false;
            }
            await RafraichirAsync(stream);
            return true;
        }

        internal static bool DuelEligible(EtatAlignement gagnant, EtatAlignement perdant,
            long compteGagnant, long comptePerdant, int ecart, int maximum)
            => compteGagnant > 0 && comptePerdant > 0 && compteGagnant != comptePerdant
                && gagnant.Camp > 0 && perdant.Camp > 0 && gagnant.Camp != perdant.Camp
                && gagnant.Ailes && perdant.Ailes && ecart <= maximum;

        private static void AuFin(FightInstance combat, bool bleuGagne)
        {
            int gain = (int)ReglagesServeur.Entier(ReglagesAlignement.GainDuel);
            if (gain == 0 || combat.Reglas != FightRules.Desafio || !FinDisputee(combat)) return;
            var bleu = combat.Azul.FirstOrDefault(f => !f.EsInvocado && !f.IsMonster);
            var rouge = combat.Rojo.FirstOrDefault(f => !f.EsInvocado && !f.IsMonster);
            if (bleu == null || rouge == null) return;
            var gagnant = SessionRegistry.FindByCharacter(bleuGagne ? bleu.Id : rouge.Id);
            var perdant = SessionRegistry.FindByCharacter(bleuGagne ? rouge.Id : bleu.Id);
            if (gagnant == null || perdant == null) return;

            var avant = gagnant.State.Alignement;
            var contre = perdant.State.Alignement;
            if (!DuelEligible(avant, contre, gagnant.AccountId, perdant.AccountId,
                Math.Abs(bleu.Level - rouge.Level), (int)ReglagesServeur.Entier(ReglagesAlignement.EcartDuel))) return;
            long personnage = gagnant.CharacterId;
            _ = PayerAsync(gagnant, personnage, avant, gain);
        }

        private static async Task PayerAsync(GameSession gagnant, long personnage, EtatAlignement avant, int gain)
        {
            try
            {
                bool change = await Task.Run(() =>
                {
                    var etat = gagnant.State;
                    lock (etat)
                    {
                        if (etat.CharacterId != personnage || etat.Alignement != avant || ServiceAlignement.Donnees is not { } data)
                            return false;
                        var apres = avant.GagnerHonneur(gain, data.HonneurMaximum, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                            (int)ReglagesServeur.Entier(ReglagesAlignement.DelaiHonneur));
                        return apres != avant && Enregistrer(etat, apres);
                    }
                });
                if (!change || gagnant.CharacterId != personnage || !gagnant.IsInWorld) return;
                using var contexte = SessionContext.Push(gagnant);
                await gagnant.SendAsync(ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Alignements] Gain d’honneur non transmis ({ex.GetType().Name}).");
            }
        }

        internal static bool Enregistrer(SessionState etat, EtatAlignement apres)
        {
            using var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connexion.Open();
            if (MagasinAlignements.Changer(connexion, etat.CharacterId, etat.Alignement, apres) == null) return false;
            etat.Alignement = apres;
            return true;
        }

        internal static async Task RafraichirAsync(NetworkStream stream)
        {
            await ServiceAlignement.FicheAsync(stream);
            var session = SessionContext.Current;
            var etat = session.State;
            var personnage = DatabaseManager.GetCharacterById(etat.CharacterId);
            if (personnage == null || etat.IsInFight) return;
            var trame = ConnectionProtocol.Push(Op.Jsn,
                ConnectionProtocol.BuildActorRefreshed(personnage, etat.CellId, etat.Orientation, session.AccountId));
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame);
            await SessionRegistry.BroadcastToMapAsync(etat.MapId, trame, exceptSessionId: session.Id, fightId: 0);
        }
    }
}
