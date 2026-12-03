using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// Le changement de classe du personnage en jeu (étape D1b-295) : la transaction du moteur, puis la session
    /// remise d'accord (classe, caractéristiques, capital, sorts, objets) et le client rafraîchi sans reconnexion :
    /// <c>ivq</c> des objets remis au sac, <c>hms</c> et <c>itg</c> (sorts et barre), <c>krb</c> et <c>kub</c>
    /// (capital, fiche), puis l'aspect (<c>jsn</c>, <c>lxc</c>, et les autres joueurs de la carte) par
    /// <c>EquipmentHandler.RafraichirAsync</c>, utilisé tel quel. La potion (effet 854), la fenêtre du jeu et le
    /// palier viennent au lot suivant (K2) : ils appelleront <see cref="ChangerAsync"/>.
    /// </summary>
    public static class ServiceChangementClasse
    {
        /// <summary>Change la classe du personnage de la session. <paramref name="stream"/> null : rien n'est envoyé.</summary>
        public static async Task<ResultatChangementClasse> ChangerAsync(NetworkStream? stream, long compte, int nouvelle,
                                                                        IDonneesClasse? donnees = null)
        {
            var etat = SessionContext.State;
            long personnage = etat.CharacterId;
            if (personnage == 0) return ResultatChangementClasse.Refuse("pas_de_personnage", 0, nouvelle);
            if (etat.IsInFight || etat.FightId != 0) return ResultatChangementClasse.Refuse("en_combat", personnage, nouvelle, etat.Breed);

            donnees ??= DonneesClasseDuJeu.Instance;

            // La base d'abord à jour de la session (position, kamas…), pour que la transaction parte du vrai état.
            DatabaseManager.SaveCurrentCharacter();

            ResultatChangementClasse r;
            using (var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString))
            {
                connexion.Open();
                r = MoteurChangementClasse.Appliquer(connexion, personnage, nouvelle, donnees);
            }
            if (!r.Fait)
            {
                Console.WriteLine($"[Classe] Refusé pour {etat.CharacterName} ({personnage}) : {r.Refus} ({r.Ancienne} -> {nouvelle}).");
                return r;
            }
            await ApresChangementAsync(stream, compte, r, donnees);
            return r;
        }

        /// <summary>
        /// Après un changement fait par le moteur sur le personnage de la session : la session suit la base, le journal
        /// le dit, le client est rafraîchi (étape D1b-296 : partagé avec la fenêtre du jeu en jeu).
        /// </summary>
        public static async Task ApresChangementAsync(NetworkStream? stream, long compte, ResultatChangementClasse r,
                                                      IDonneesClasse? donnees = null)
        {
            donnees ??= DonneesClasseDuJeu.Instance;
            var etat = SessionContext.State;
            long personnage = r.Personnage;

            // La session suit la base : sans ça, le prochain SaveCurrentCharacter réécrirait l'ancienne fiche.
            etat.Breed = r.Nouvelle;
            etat.StatVitality = 0; etat.StatWisdom = 0; etat.StatStrength = 0;
            etat.StatIntelligence = 0; etat.StatChance = 0; etat.StatAgility = 0;
            etat.CharacterRemainingPoints = r.Capital;
            foreach (long uid in r.ObjetsAuSac)
            {
                var objet = Equipment.ByUid(uid);
                Equipment.Move(uid, Equipment.Bag);
                Equipment.RememberWorn(uid, Equipment.Bag, objet?.Effects);
            }
            SpellChoices.LoadFrom(personnage);
            try { etat.LookBytes = BreedLookTable.BuildLook(r.Nouvelle, r.Sexe, r.Tete, null, personnage); }
            catch (Exception ex) { Console.WriteLine($"[Classe] Aspect non reconstruit : {ex.Message}"); }
            DatabaseManager.SaveCurrentCharacter();

            // Les sorts que la nouvelle classe a à ce niveau : ceux que le hms va porter (preuve au journal).
            var sorts = SpellTable.IsLoaded
                ? SpellTable.KnownFor(r.Nouvelle, etat.CharacterLevel, SpellChoices.Chosen).Select(s => s.SpellId).ToList()
                : new System.Collections.Generic.List<int>();
            var deLaClasse = new System.Collections.Generic.HashSet<int>(donnees.SortsDeLaClasse(r.Nouvelle));

            Console.WriteLine($"[Classe] {etat.CharacterName} ({personnage}) : classe {r.Ancienne} -> {r.Nouvelle}, " +
                              $"tête {r.Tete}, capital rendu {r.Capital} (réparti avant : {r.PointsRepartisAvant}), " +
                              $"{r.ChoixEffaces} choix de sorts et {r.CasesEffacees} cases de barre effacés, " +
                              $"{r.ObjetsAuSac.Count} objet(s) au sac.");
            Console.WriteLine($"[Classe] {sorts.Count} sorts envoyés, dont {sorts.Count(deLaClasse.Contains)} sorts de la classe {r.Nouvelle} " +
                              $"({string.Join(", ", sorts.Where(deLaClasse.Contains).Take(5))}…).");
            ActivityJournal.Current.Write("classe.changee", compte, personnage, new
            {
                ancienne = r.Ancienne, nouvelle = r.Nouvelle, tete = r.Tete, capital = r.Capital,
                reparti_avant = r.PointsRepartisAvant, choix = r.ChoixEffaces, cases = r.CasesEffacees,
                objets_au_sac = r.ObjetsAuSac,
            });

            if (stream != null)
            {
                try { await RafraichirAsync(stream, compte, r); }
                catch (Exception ex) { Console.WriteLine($"[Classe] Rafraîchissement du client incomplet : {ex.Message}"); }
            }
        }

        private static async Task RafraichirAsync(NetworkStream stream, long compte, ResultatChangementClasse r)
        {
            foreach (long uid in r.ObjetsAuSac)
                await NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Ivq, Pb.New().Var(1, uid).Var(2, Equipment.Bag).Build()));

            if (SpellTable.IsLoaded)
            {
                await NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Hms,
                    ConnectionProtocol.BuildSpellList(GameState.Breed, GameState.CharacterLevel, compte)));
                await NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Itg,
                    ConnectionProtocol.BuildSpellBar(GameState.Breed, GameState.CharacterLevel, compte)));
            }

            await NetworkMessage.WriteFrameAsync(stream, StatsHandler.BuildKrbPacket(GameState.CharacterRemainingPoints));
            await EquipmentHandler.RafraichirAsync(stream, true, compte);
        }
    }
}
