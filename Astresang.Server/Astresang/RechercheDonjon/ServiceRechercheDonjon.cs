using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>
    /// La recherche de donjon côté serveur (étape D1b-21) : inscrire, tenir la file, le contrôle de
    /// présence de 60 s, le blocage de 10 min, puis faire entrer le groupe en salle 1, groupé d'office,
    /// chacun avec sa clef ou son trousseau.
    /// </summary>
    /// <remarks>
    /// La file elle-même est <see cref="FileDonjon"/> (sans réseau, testée seule). Ici : les sessions,
    /// les textes, et le tour de la file toutes les secondes (lancé à la première inscription).
    /// Les joueurs passent par <c>.recherche</c> ; la fenêtre officielle « Recherche de groupe » envoie
    /// ses demandes par <see cref="RoutesRechercheDonjon"/>.
    /// </remarks>
    public static class ServiceRechercheDonjon
    {
        /// <summary>Au plus 10 donjons cochés à la fois (comme Stasis).</summary>
        public const int DonjonsMax = 10;

        public static FileDonjon File { get; } = new()
        {
            DelaiReponse = () => ReglagesRechercheDonjon.DelaiReponse,
            Blocage = () => ReglagesRechercheDonjon.Blocage,
            Occupe = EstOccupe,
        };

        private static readonly SemaphoreSlim _un = new(1, 1);
        private static Timer? _minuterie;
        private static int _abonne;

        /// <summary>Branche la sortie du monde (déconnexion = on sort de la file, sans blocage).</summary>
        public static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            Commun.Accroches.SortieDuMonde += s =>
            {
                long perso = s.State.CharacterId;
                if (perso == 0) return;
                var evts = File.Quitter(perso);
                if (evts.Count > 0) _ = TraiterAsync(evts);
            };
        }

        private static void Demarrer()
            => _minuterie ??= new Timer(_ => _ = TourAsync(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        private static async Task TourAsync()
        {
            if (!await _un.WaitAsync(0)) return;
            try { await TraiterSansVerrouAsync(File.Tic(DateTime.Now)); }
            catch (Exception ex) { Console.WriteLine($"[Recherche de donjon] Tour : {ex.Message}"); }
            finally { _un.Release(); }
        }

        private static async Task TraiterAsync(List<Evenement> evts)
        {
            await _un.WaitAsync();
            try { await TraiterSansVerrouAsync(evts); }
            catch (Exception ex) { Console.WriteLine($"[Recherche de donjon] {ex.Message}"); }
            finally { _un.Release(); }
        }

        /// <summary>Un joueur en combat, dans un songe ou hors du monde reste en file mais n'est pas choisi.</summary>
        private static bool EstOccupe(long perso)
        {
            var s = SessionRegistry.FindByCharacter(perso);
            // Étape D1b-212 : le combat par le « occupé » commun ; une fenêtre ouverte (HDV en attendant la file)
            // n'écarte pas le joueur, elle se ferme quand il part vers le donjon.
            return s == null || !s.IsInWorld || Commun.Occupation.EnCombat(s) || Dreams.IsDreamMap(s.State.MapId);
        }

        // ═══ Ce que demandent les joueurs ═══════════════════════════════════════

        /// <summary>
        /// Inscrit ce joueur (et son groupe s'il en est le chef) pour ces donjons. Rend le texte à lui dire.
        /// </summary>
        public static async Task<string> InscrireAsync(GameSession session, IReadOnlyCollection<int> donjons, bool duo, bool equipe)
        {
            if (!ReglagesRechercheDonjon.Active) return "La recherche de donjon est fermée sur ce serveur.";
            long moi = session.State.CharacterId;
            if (moi == 0 || !session.IsInWorld) return "En jeu seulement.";
            if (donjons.Count == 0) return "Choisis au moins un donjon : .recherche <numéro du donjon>[,<autre>…] [duo|equipe].";
            if (donjons.Count > DonjonsMax) return $"Au plus {DonjonsMax} donjons à la fois.";

            // Le groupe entier, seulement par son chef (comme l'officiel et Stasis).
            var joueurs = new List<long> { moi };
            int groupeId = 0;
            var groupe = Parties.Of(moi);
            if (groupe != null && Parties.IsInParty(moi))
            {
                if (groupe.LeaderId != moi) return "Seul le chef du groupe peut l'inscrire à la recherche de donjon.";
                joueurs = Parties.MembersOf(groupe).OrderBy(id => id == moi ? 0 : 1).ToList();
                groupeId = groupe.Id;
                if (joueurs.Count > 4) return "Un donjon se fait à 4 au plus : votre groupe est trop grand.";
            }

            var sessions = new List<GameSession>();
            foreach (long id in joueurs)
            {
                var s = SessionRegistry.FindByCharacter(id);
                if (s?.Stream == null || !s.IsInWorld) return "Tout le groupe doit être connecté pour s'inscrire.";
                sessions.Add(s);
            }

            // L'accès de chacun à chaque donjon : on garde ceux où tout le monde peut entrer.
            var gardes = new List<int>();
            var refus = new List<string>();
            foreach (int id in donjons.Distinct())
            {
                var d = DungeonManager.Get(id);
                if (d == null) { refus.Add($"{id} : donjon inconnu"); continue; }
                string? manque = null;
                foreach (var s in sessions)
                {
                    string? m;
                    using (SessionContext.Push(s)) m = DungeonHandler.AccesPourLaFile(d, ReglagesRechercheDonjon.EcartNiveau);
                    if (m != null) { manque = sessions.Count > 1 ? $"{s.State.CharacterName} : {m}" : m; break; }
                }
                if (manque != null) refus.Add($"{Nom(d)} : {manque}");
                else gardes.Add(id);
            }
            if (gardes.Count == 0)
                return "Aucun de ces donjons n'est ouvert pour toi par la file. " + string.Join(" ; ", refus) + ".";

            var inscrit = new Inscrit
            {
                Joueurs = joueurs, Groupe = groupeId, Donjons = new HashSet<int>(gardes), Duo = duo, Equipe = equipe,
                Depuis = DateTime.Now,
            };
            string? non = File.Inscrire(inscrit, DateTime.Now);
            if (non != null) return non;

            Demarrer();
            var noms = gardes.Select(id => Nom(DungeonManager.Get(id)!)).ToList();
            string files = (duo && joueurs.Count <= 2, equipe) switch
            {
                (true, true) => "Duo et Équipe (le premier groupe complet part)",
                (true, false) => "Duo (2 joueurs)",
                _ => "Équipe (4 joueurs)",
            };
            string texte = $"Recherche de donjon : {string.Join(", ", noms)}, file {files}. " +
                           "Tu peux continuer à jouer ; tu auras 60 secondes pour accepter le groupe trouvé." +
                           (refus.Count > 0 ? " Pas pris : " + string.Join(" ; ", refus) + "." : "");
            Console.WriteLine($"[Recherche de donjon] {session.State.CharacterName} inscrit ({joueurs.Count} joueur(s)) : " +
                              $"{string.Join(",", gardes)}, duo={duo}, equipe={equipe}.");
            foreach (var s in sessions.Skip(1))
                await DireAsync(s, $"{session.State.CharacterName} a inscrit le groupe à la recherche de donjon : {string.Join(", ", noms)}.");
            return texte;
        }

        /// <summary>Accepter ou refuser le groupe trouvé.</summary>
        public static async Task<string> RepondreAsync(GameSession session, bool oui)
        {
            var (_, controle) = File.Ou(session.State.CharacterId);
            if (controle == null) return "Aucun groupe trouvé à accepter pour l'instant.";
            long moi = session.State.CharacterId;
            if (controle.Reponses.TryGetValue(moi, out var deja) && deja != null) return "Tu as déjà répondu.";
            if (oui && controle.Reponses.Count(r => r.Value != true) > 1)
                await DireAsync(session, "Tu as accepté. En attente des autres joueurs…");
            await TraiterAsync(File.Repondre(moi, oui, DateTime.Now));
            return "";
        }

        /// <summary>Quitter la file. Pendant le contrôle de présence, c'est un refus (et le blocage).</summary>
        public static async Task<string> QuitterAsync(GameSession session)
        {
            long moi = session.State.CharacterId;
            var (attend, controle) = File.Ou(moi);
            if (controle != null && controle.Reponses.TryGetValue(moi, out var r) && r == null)
                return await RepondreAsync(session, false);
            if (attend == null) return "Tu n'es pas en recherche de donjon.";
            if (attend.Groupe != 0 && attend.Joueurs[0] != moi) return "Seul le chef du groupe peut retirer le groupe de la file.";
            await TraiterAsync(File.Quitter(moi));
            foreach (long id in attend.Joueurs)
                if (SessionRegistry.FindByCharacter(id) is { } sortant) await SortieFenetreAsync(sortant);
            foreach (long id in attend.Joueurs.Where(id => id != moi))
                if (SessionRegistry.FindByCharacter(id) is { } s) await DireAsync(s, "Le groupe a quitté la recherche de donjon.");
            return "Tu as quitté la recherche de donjon.";
        }

        /// <summary>Où en est le joueur.</summary>
        public static string Etat(GameSession session)
        {
            long moi = session.State.CharacterId;
            var (attend, controle) = File.Ou(moi);
            if (controle != null)
                return $"Groupe trouvé pour {NomDe(controle.Donjon)} : {controle.Reponses.Count(r => r.Value == true)}/{controle.Taille} " +
                       $"ont accepté, encore {FileDonjon.Reste(controle.Echeance - DateTime.Now)}. .recherche oui ou .recherche non.";
            if (attend != null)
                return $"En recherche depuis {FileDonjon.Reste(DateTime.Now - attend.Depuis)} : " +
                       string.Join(", ", attend.Donjons.Select(d => $"{NomDe(d)} ({File.AttendentPour(d)} en file)")) +
                       $". File{(attend.Duo && attend.Equipe ? "s Duo et Équipe" : attend.Duo ? " Duo" : " Équipe")}. .recherche quitter pour arrêter.";
            if (File.BloqueJusqua(moi, DateTime.Now) is DateTime fin)
                return $"Recherche bloquée après un refus : encore {FileDonjon.Reste(fin - DateTime.Now)}.";
            return "Tu n'es pas en recherche de donjon. .recherche <numéro du donjon>[,<autre>…] [duo|equipe] ; .recherche liste pour les donjons de ton niveau.";
        }

        /// <summary>Les donjons ouverts à ce joueur par la file, autour de son niveau.</summary>
        public static string Liste(GameSession session)
        {
            int niveau = session.State.CharacterLevel;
            int ecart = ReglagesRechercheDonjon.EcartNiveau;
            var lignes = new List<string>();
            foreach (var d in DungeonManager.All.Values
                         .Where(d => d.FirstRoom != 0 && Math.Abs(DungeonHandler.NiveauDuDonjon(d) - niveau) <= ecart)
                         .OrderBy(DungeonHandler.NiveauDuDonjon))
            {
                string? m;
                using (SessionContext.Push(session)) m = DungeonHandler.AccesPourLaFile(d, ecart);
                lignes.Add($"{d.Id} {Nom(d)} (niv. {DungeonHandler.NiveauDuDonjon(d)}){(m == null ? "" : " — " + m)}");
                if (lignes.Count >= 15) break;
            }
            return lignes.Count == 0 ? "Aucun donjon autour de ton niveau." : "Donjons autour de ton niveau : " + string.Join(" | ", lignes);
        }

        // ═══ Ce que la file a décidé ════════════════════════════════════════════

        private static async Task TraiterSansVerrouAsync(List<Evenement> evts)
        {
            foreach (var e in evts)
            {
                switch (e)
                {
                    case GroupeTrouve t: await GroupeTrouveAsync(t.Controle); break;
                    case ReponseDonnee r: await ReponseAsync(r); break;
                    case GroupePret p: await LancerAsync(p.Controle); break;
                    case GroupeAnnule a: await AnnuleAsync(a); break;
                }
            }
        }

        private static async Task GroupeTrouveAsync(Controle c)
        {
            int s = (int)Math.Round((c.Echeance - DateTime.Now).TotalSeconds);
            Console.WriteLine($"[Recherche de donjon] Groupe #{c.Id} pour {NomDe(c.Donjon)} ({c.Taille} joueurs) : " +
                              $"{string.Join(", ", c.Joueurs.Select(NomJoueur))}. {s} s pour accepter.");
            foreach (long id in c.Joueurs)
            {
                if (SessionRegistry.FindByCharacter(id) is not { } session) continue;
                await DireAsync(session, $"Groupe trouvé pour {NomDe(c.Donjon)} ({c.Taille} joueurs) ! " +
                                         $"Confirme ta présence : .recherche oui (ou .recherche non) dans les {s} secondes.");
                await FenetreAsync(session, c);
            }
        }

        private static async Task ReponseAsync(ReponseDonnee r)
        {
            Console.WriteLine($"[Recherche de donjon] Groupe #{r.Controle.Id} : {NomJoueur(r.Joueur)} {(r.Oui ? "accepte" : "refuse")}.");
            foreach (long id in r.Controle.Joueurs.Where(id => id != r.Joueur))
            {
                if (SessionRegistry.FindByCharacter(id) is not { } s) continue;
                if (r.Oui) await DireAsync(s, $"{NomJoueur(r.Joueur)} accepte ({r.Controle.Reponses.Count(x => x.Value == true)}/{r.Controle.Taille}).");
                await FenetreAsync(s, r.Controle);
            }
            if (SessionRegistry.FindByCharacter(r.Joueur) is { } lui) await FenetreAsync(lui, r.Controle);
        }

        private static async Task AnnuleAsync(GroupeAnnule a)
        {
            var bloque = ReglagesRechercheDonjon.Blocage;
            Console.WriteLine($"[Recherche de donjon] Groupe #{a.Controle.Id} annulé ({a.Cause}) par " +
                              $"{string.Join(", ", a.Fautifs.Select(NomJoueur))} ; retournent en file : {a.RetournentEnFile.Count}.");
            foreach (long id in a.Fautifs)
            {
                if (SessionRegistry.FindByCharacter(id) is not { } s) continue;
                string texte = a.Cause switch
                {
                    CauseEchec.Refus => $"Tu as refusé le groupe : ta recherche de donjon est bloquée {FileDonjon.Reste(bloque)}.",
                    CauseEchec.Delai => $"Tu n'as pas confirmé à temps : ta recherche de donjon est bloquée {FileDonjon.Reste(bloque)}.",
                    CauseEchec.Acces => "Tu ne peux plus entrer dans ce donjon (clef, niveau ou combat) : tu sors de la file.",
                    _ => "Tu as quitté la recherche de donjon.",
                };
                await DireAsync(s, texte);
            }
            // Le popup se ferme chez tous ; ceux qui ne restent pas en file en sortent aussi (étape D1b-56).
            var (fermer, sortent) = ProtocoleRechercheDonjon.FenetresApresAnnulation(a);
            foreach (long id in fermer)
                if (SessionRegistry.FindByCharacter(id) is { } s) await AnnulationFenetreAsync(s);
            foreach (long id in sortent)
                if (SessionRegistry.FindByCharacter(id) is { } s) await SortieFenetreAsync(s);
            string pourquoi = a.Cause switch
            {
                CauseEchec.Refus => "a refusé",
                CauseEchec.Delai => "n'a pas confirmé à temps",
                CauseEchec.Acces => "ne peut plus entrer",
                _ => "est parti",
            };
            string qui = string.Join(", ", a.Fautifs.Select(NomJoueur));
            foreach (long id in a.RetournentEnFile)
                if (SessionRegistry.FindByCharacter(id) is { } s)
                    await DireAsync(s, $"{qui} {pourquoi} : le groupe ne part pas. Tu restes dans la file, à ta place.");
            // Ceux du même groupe que le fautif : le groupe sort de la file avec lui (comme l'officiel).
            foreach (long id in a.Controle.Joueurs.Where(id => !a.Fautifs.Contains(id) && !a.RetournentEnFile.Contains(id)))
                if (SessionRegistry.FindByCharacter(id) is { } s)
                    await DireAsync(s, $"{qui} {pourquoi} : votre groupe sort de la recherche de donjon. Le chef peut le réinscrire.");
        }

        /// <summary>
        /// Tout le monde a accepté : on revérifie l'accès de chacun (clef, niveau, combat), on groupe
        /// d'office, puis chacun paie son entrée et arrive en salle 1.
        /// </summary>
        private static async Task LancerAsync(Controle c)
        {
            var donjon = DungeonManager.Get(c.Donjon);
            var sessions = new List<GameSession>();
            var fautifs = new List<long>();
            foreach (long id in c.Joueurs)
            {
                var s = SessionRegistry.FindByCharacter(id);
                string? m = null;
                if (s?.Stream == null || !s.IsInWorld || donjon == null) m = "absent";
                else if (EstOccupe(id)) m = "en combat";
                else using (SessionContext.Push(s)) m = DungeonHandler.AccesPourLaFile(donjon, ReglagesRechercheDonjon.EcartNiveau);
                if (m != null) { fautifs.Add(id); Console.WriteLine($"[Recherche de donjon] {NomJoueur(id)} ne peut plus entrer : {m}."); }
                else sessions.Add(s!);
            }
            if (fautifs.Count > 0 || donjon == null)
            {
                await AnnuleAsync(File.EchecAuDepart(c, fautifs));
                return;
            }

            await PartyHandler.FormerAsync(c.Joueurs.ToList());

            int bonus = BonusGroupeDonjon.Pourcent(c.Taille, (int)Reglages.ReglagesServeur.Entier("recherche_donjon.bonus_duo"),
                (int)Reglages.ReglagesServeur.Entier("recherche_donjon.bonus_trois"),
                (int)Reglages.ReglagesServeur.Entier("recherche_donjon.bonus_equipe"));
            foreach (var s in sessions)
            {
                bool entre;
                using (SessionContext.Push(s)) entre = await DungeonHandler.EntrerParLaFileAsync(s.Stream!, donjon);
                if (!entre)
                {
                    await AnnulationFenetreAsync(s);
                    await DireAsync(s, "Ton entrée n'a pas pu être payée (clef ou trousseau) : tu restes ici.");
                    continue;
                }
                // Le popup « groupe trouvé » se ferme et la fenêtre passe à « en donjon » (étape D1b-56).
                if (ReglagesRechercheDonjon.Fenetre)
                    await s.SendAsync(ConnectionProtocol.Push(ProtocoleRechercheDonjon.Entree, ProtocoleRechercheDonjon.EntreeDans(donjon.Id)));
                BonusGroupeDonjon.NoterVenuParLaFile(s.State.CharacterId, donjon.Id);
                await DireAsync(s, $"Bonne exploration ! {Nom(donjon)}, salle 1." +
                                   (bonus > 0 ? $" Bonus de groupe : +{bonus} % d'XP et de butin (.taux)." : ""));
            }
            Console.WriteLine($"[Recherche de donjon] Groupe #{c.Id} entre dans {Nom(donjon)} : {string.Join(", ", c.Joueurs.Select(NomJoueur))}.");
        }

        // ═══ Petites pièces ═════════════════════════════════════════════════════

        private static Task DireAsync(GameSession s, string texte)
            => string.IsNullOrEmpty(texte) ? Task.CompletedTask
                : s.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));

        /// <summary>
        /// Le groupe trouvé dans la fenêtre officielle (<c>kif</c>, décodé du client, étape D1b-21) :
        /// seulement avec <c>recherche_donjon.fenetre</c>, tant que ce n'est pas vu à l'écran.
        /// </summary>
        private static Task FenetreAsync(GameSession s, Controle c)
        {
            if (!ReglagesRechercheDonjon.Fenetre) return Task.CompletedTask;
            long moi = s.State.CharacterId;
            return s.SendAsync(ConnectionProtocol.Push(ProtocoleRechercheDonjon.GroupeTrouve,
                ProtocoleRechercheDonjon.Controle(c, DateTime.Now, moi, id =>
                {
                    var autre = SessionRegistry.FindByCharacter(id);
                    return (autre?.State.Sex ?? 0, autre?.State.Breed ?? 0);
                })));
        }

        /// <summary>Ferme le popup du groupe trouvé (kjv), seulement avec <c>recherche_donjon.fenetre</c>.</summary>
        private static Task AnnulationFenetreAsync(GameSession s)
            => !ReglagesRechercheDonjon.Fenetre ? Task.CompletedTask
                : s.SendAsync(ConnectionProtocol.Push(ProtocoleRechercheDonjon.Annulation,
                    ProtocoleRechercheDonjon.AnnulationPour(ReglagesRechercheDonjon.RaisonAnnulation)));

        /// <summary>Sort de la file dans la fenêtre (kje, raison 0 : sans phrase), seulement avec <c>recherche_donjon.fenetre</c>.</summary>
        private static Task SortieFenetreAsync(GameSession s)
            => !ReglagesRechercheDonjon.Fenetre ? Task.CompletedTask
                : s.SendAsync(ConnectionProtocol.Push(ProtocoleRechercheDonjon.Sortie, ProtocoleRechercheDonjon.SortiePour(0)));

        private static string NomJoueur(long id) => SessionRegistry.FindByCharacter(id)?.State.CharacterName ?? $"#{id}";

        private static string NomDe(int donjon) => DungeonManager.Get(donjon) is { } d ? Nom(d) : $"donjon {donjon}";

        /// <summary>Le nom du donjon en français (les phrases de ce fichier le sont) ; voir <see cref="NomsDonjons"/>.</summary>
        internal static string Nom(DungeonManager.Dungeon d) => NomsDonjons.Nom(d, "fr");

        /// <summary>Le nom du donjon dans la langue de ce joueur (étape D1b-98).</summary>
        internal static string Nom(DungeonManager.Dungeon d, GameSession s) => NomsDonjons.Nom(d, s.State.Language);
    }
}
