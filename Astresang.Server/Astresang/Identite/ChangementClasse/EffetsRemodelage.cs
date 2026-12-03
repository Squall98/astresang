using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// Les potions de remodelage à l'usage (étape D1b-296) : 854 changement de classe (11 potions), 850 nom, 851 couleurs,
    /// 852 sexe. Le palier de niveau est la condition du modèle (<c>PL&lt;61</c> pour la potion 29124…), déjà lue par
    /// <see cref="Criteres"/> : au-dessus, « Vous n'avez pas le niveau requis » et la potion reste. Sinon la potion part
    /// et le changement est noté en attente (<see cref="Remodelage"/>) dans la même transaction que le retrait ; la
    /// fenêtre du jeu s'ouvre aussitôt (<c>kkz</c>), et de nouveau à la connexion tant que rien n'est validé.
    /// Déjà en attente : la potion reste (« Vous ne remplissez pas les conditions »).
    /// </summary>
    internal sealed class EffetsRemodelage : IDeclareEffetsUsage
    {
        public IEnumerable<EffetUsage> Effets()
        {
            foreach (var (effet, role) in new[]
            {
                (Remodelage.EffetClasse, "potion de changement de classe : fenêtre de choix de la classe"),
                (Remodelage.EffetNom, "potion de changement de nom : fenêtre de relooking"),
                (Remodelage.EffetCouleurs, "potion de changement de couleurs : fenêtre de relooking"),
                (Remodelage.EffetSexe, "potion de changement de sexe : fenêtre de relooking"),
            })
            {
                int e = effet;
                yield return new EffetUsage(e, role,
                    (x, etat, t) => new Prevision(1),
                    (c, x, n) => AppliquerAsync(c, e),
                    (cx, tx, perso, modele, montant) => Ecrire(cx, tx, perso, e, modele))
                { Preparer = (c, effets) => Preparer(c, e) };
            }
        }

        private static MessageJeu? Preparer(ContexteUsage c, int effet)
        {
            long perso = c.Session?.State.CharacterId ?? 0;
            if (perso == 0) return MessageJeu.PasLesConditions;
            try
            {
                using var cx = new SqliteConnection(DatabaseManager.WorldConnectionString);
                cx.Open();
                var (permis, obligatoire) = Remodelage.EnAttente(cx, perso);
                if ((permis | Remodelage.DeLEffet(effet)) == permis && (obligatoire | Remodelage.ObligatoireDe(effet)) == obligatoire)
                {
                    // Déjà bue : la potion reste, la fenêtre se rouvre.
                    Console.WriteLine($"[Classe] Potion {c.Objet.Template} gardée pour {perso} : changement déjà en attente ({permis}), fenêtre rouverte.");
                    if (c.Session != null) _ = RoutesRemodelage.OuvrirAsync(c.Session, permis);
                    return MessageJeu.PasLesConditions;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Classe] Potion {c.Objet.Template} : attente illisible ({ex.Message}).");
                return MessageJeu.PasLesConditions;
            }
            return null;
        }

        private static bool Ecrire(SqliteConnection cx, SqliteTransaction tx, long perso, int effet, int modele)
        {
            Remodelage.Ajouter(cx, perso, effet, modele, tx);
            return true;
        }

        private static Task AppliquerAsync(ContexteUsage c, int effet)
        {
            var etat = c.Session?.State;
            string ce = TextesChangementClasse.Get(TextesChangementClasse.PotionCe + effet);
            c.Avis.Add(new AvisUsage("remodelage." + effet, 1, 0, 0,
                (m, d, f) => TextesChangementClasse.Get(TextesChangementClasse.PotionBue, ce)));
            Console.WriteLine($"[Classe] Potion {c.Objet.Template} (effet {effet}) bue par {etat?.CharacterName} ({etat?.CharacterId}), " +
                              $"niveau {etat?.CharacterLevel} : {Remodelage.DeLEffet(effet)} en attente de la fenêtre.");
            ActivityJournal.Current.Write("classe.potion", c.Session?.AccountId ?? 0, etat?.CharacterId ?? 0,
                new { objet = c.Objet.Template, effet, niveau = etat?.CharacterLevel });

            // La fenêtre s'ouvre une fois le sac à jour (la potion retirée).
            var session = c.Session;
            if (session != null)
            {
                var avant = c.ApresUsage;
                c.ApresUsage = async () =>
                {
                    if (avant != null) await avant();
                    ChangementsPermis permis;
                    using (var cx = new SqliteConnection(DatabaseManager.WorldConnectionString))
                    {
                        cx.Open();
                        permis = Remodelage.EnAttente(cx, session.State.CharacterId).Permis;
                    }
                    await RoutesRemodelage.OuvrirAsync(session, permis);
                };
            }
            return Task.CompletedTask;
        }
    }
}
