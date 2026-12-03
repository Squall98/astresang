using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>
    /// La fenêtre de remodelage en jeu (étape D1b-296) : le serveur l'ouvre (<c>kkz</c>) quand la potion est bue, et de
    /// nouveau à la connexion suivante tant que rien n'est validé ; le choix du joueur (<c>lwe</c> avec la classe,
    /// <c>lvq</c> sans) est appliqué par <see cref="AppliquerRemodelage"/> (qui appelle le moteur de D1b-295), la session
    /// suit et le client est rafraîchi sans reconnexion (sorts, barre, capital, aspect), puis <c>lwd</c> répond.
    /// </summary>
    internal sealed class RoutesRemodelage : IDeclareMessages, IFournitModules
    {
        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(ProtocoleRemodelage.AvecClasse, "fenêtre de changement de classe : nouvelle classe (et sexe, visage, couleurs, nom)",
                c => TraiterAsync(c, ProtocoleRemodelage.LireAvecClasse));
            yield return new RouteMessage(ProtocoleRemodelage.SansClasse, "fenêtre de relooking : nom, couleurs, sexe",
                c => TraiterAsync(c, ProtocoleRemodelage.LireSansClasse));
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Remodelage",
                "la fenêtre de changement de classe ou de relooking se rouvre à la connexion tant qu'une potion attend",
                Abonner) { Apres = new[] { "Database" } };
        }

        private static int _abonne;

        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            Accroches.CarteAffichee += SurCarteAfficheeAsync;
        }

        /// <summary>Ce qui a déjà été rouvert sur cette connexion (une fois par connexion).</summary>
        private sealed class DejaRouvert { public long Personnage; }

        private static async Task SurCarteAfficheeAsync(GameSession session, long carte)
        {
            long perso = session.State.CharacterId;
            if (perso == 0 || session.State.IsInFight) return;
            var deja = EtatModules.De<DejaRouvert>(session);
            if (deja.Personnage == perso) return;
            deja.Personnage = perso;
            ChangementsPermis permis;
            using (var cx = new SqliteConnection(DatabaseManager.WorldConnectionString))
            {
                cx.Open();
                permis = Remodelage.EnAttente(cx, perso).Permis;
            }
            if (permis == ChangementsPermis.Aucun) return;
            int type = ProtocoleRemodelage.FenetrePour(permis);
            Console.WriteLine($"[Classe] {session.State.CharacterName} ({perso}) a un remodelage en attente ({permis}) : fenêtre {type} rouverte.");
            await session.SendAsync(ConnectionProtocol.Push(ProtocoleRemodelage.OuvrirFenetre, ProtocoleRemodelage.Ouvrir(type)));
        }

        /// <summary>Ouvre la fenêtre pour ce qui attend ce personnage (après la potion).</summary>
        internal static async Task OuvrirAsync(GameSession session, ChangementsPermis permis)
        {
            if (permis == ChangementsPermis.Aucun) return;
            EtatModules.De<DejaRouvert>(session).Personnage = session.State.CharacterId;
            int type = ProtocoleRemodelage.FenetrePour(permis);
            Console.WriteLine($"[Classe] Fenêtre {type} ouverte pour {session.State.CharacterName} ({session.State.CharacterId}) : {permis}.");
            await session.SendAsync(ConnectionProtocol.Push(ProtocoleRemodelage.OuvrirFenetre, ProtocoleRemodelage.Ouvrir(type)));
        }

        private static async Task TraiterAsync(ContexteMessage c, Func<byte[], ChoixRemodelage> lire)
        {
            byte[]? corps = ConnectionProtocol.ReadPayload(c.Payload, c.Type);
            if (corps == null) return;
            var choix = lire(corps);
            long compte = c.Session.AccountId;
            var etat = c.Session.State;
            long perso = etat.CharacterId;
            Console.WriteLine($"[Classe] Fenêtre validée ({c.Type}) par {etat.CharacterName} ({perso}) : classe {choix.Classe?.ToString() ?? "-"}, " +
                              $"sexe {choix.Sexe}, tête {choix.Tete?.ToString() ?? "-"}, visage {choix.Cosmetique?.ToString() ?? "-"}, " +
                              $"nom « {choix.Nom} », {choix.Couleurs?.Count ?? 0} couleur(s).");
            if (etat.IsInFight || etat.FightId != 0)
            {
                await RefuserAsync(c, "en_combat");
                return;
            }

            DatabaseManager.SaveCurrentCharacter();
            ResultatRemodelage r;
            using (var cx = new SqliteConnection(DatabaseManager.WorldConnectionString))
            {
                cx.Open();
                r = AppliquerRemodelage.Appliquer(cx, compte, perso, choix, DonneesRemodelageDuJeu.Instance);
            }
            if (!r.Fait)
            {
                Console.WriteLine($"[Classe] Remodelage refusé pour {etat.CharacterName} ({perso}) : {r.Refus}.");
                await RefuserAsync(c, r.Refus);
                return;
            }

            Console.WriteLine($"[Classe] Remodelage de {etat.CharacterName} ({perso}) fait ({string.Join(", ", r.Changes)}) : " +
                              $"classe {r.Classe?.Ancienne.ToString() ?? r.ClasseFinale.ToString()} -> {r.ClasseFinale}, sexe {r.Sexe}, tête {r.Tete}" +
                              $"{(r.NouveauNom != null ? $", nom « {r.NouveauNom} »" : "")}.");
            ActivityJournal.Current.Write("classe.remodelage", compte, perso, new
            {
                changes = r.Changes, classe = r.ClasseFinale, ancienne = r.Classe?.Ancienne, sexe = r.Sexe, tete = r.Tete, nom = r.NouveauNom,
            });

            if (r.Classe is { Fait: true } rc) await ServiceChangementClasse.ApresChangementAsync(c.Stream, compte, rc);

            var fiche = DatabaseManager.GetCharacterById(perso);
            if (fiche != null)
            {
                etat.CharacterName = fiche.Name;
                etat.Sex = fiche.Sex;
                try { etat.LookBytes = BreedLookTable.BuildLook(fiche.Breed, fiche.Sex, fiche.HeadId, null, perso); }
                catch (Exception ex) { Console.WriteLine($"[Classe] Aspect non reconstruit : {ex.Message}"); }
            }

            // La réponse, puis le personnage modifié (lwb) : c'est lwb qui ferme la fenêtre du jeu (D1b-296b, fqb.bhsf).
            await c.EnvoyerAsync(ConnectionProtocol.Push(ProtocoleRemodelage.Resultat, ProtocoleRemodelage.ReponseReussie(etat.CharacterName)));
            if (fiche != null && etat.LookBytes != null)
            {
                await c.EnvoyerAsync(ConnectionProtocol.Push(ProtocoleRemodelage.Modifie,
                    ProtocoleRemodelage.PersonnageModifie(fiche.Name, fiche.Sex, fiche.Breed, fiche.HeadId, etat.LookBytes)));
                Console.WriteLine($"[Classe] Personnage modifié envoyé au jeu (lwb) : {fiche.Name}, classe {fiche.Breed}, sexe {fiche.Sex}, tête {fiche.HeadId} ; la fenêtre se ferme.");
            }
            if (c.Stream != null && r.Changes.Any(x => x != "classe"))
            {
                try { await EquipmentHandler.RafraichirAsync(c.Stream, true, compte); }
                catch (Exception ex) { Console.WriteLine($"[Classe] Rafraîchissement de l'aspect incomplet : {ex.Message}"); }
            }
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(
                TextesChangementClasse.Get(TextesChangementClasse.RemodelageFait, Resume(r)))));
        }

        /// <summary>« classe Iop, sexe, couleurs » : ce qui a changé, en mots.</summary>
        internal static string Resume(ResultatRemodelage r)
            => string.Join(", ", r.Changes.Select(x => x == "classe" ? "classe " + TextesChangementClasse.NomDe(r.ClasseFinale) : x));

        /// <summary>Le texte d'un refus (ou celui de l'erreur générale).</summary>
        internal static string TexteDuRefus(string motif)
        {
            string texte = TextesChangementClasse.Get(TextesChangementClasse.RemodelageRefuse + motif);
            return texte.StartsWith(TextesChangementClasse.RemodelageRefuse, StringComparison.Ordinal)
                ? TextesChangementClasse.Get(TextesChangementClasse.Erreur) : texte;
        }

        private static async Task RefuserAsync(ContexteMessage c, string motif)
        {
            string texte = TexteDuRefus(motif);
            await c.EnvoyerAsync(ConnectionProtocol.Push(ProtocoleRemodelage.Resultat, ProtocoleRemodelage.Reponse(1, texte)));
            await c.EnvoyerAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
        }
    }
}
