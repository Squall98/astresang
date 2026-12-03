using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Ajouts.Mondes;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.OuvertureDuServeur
{
    /// <summary>Ce que le contrôle de l'ouverture sait d'un compte et du serveur : réuni pour être essayé sans base.</summary>
    /// <param name="Staff">Un membre du staff (pas un rôle hors staff comme Bêta-testeur).</param>
    /// <param name="ListeBlanche">Sur la liste blanche : il a le droit « beta.tester » (le rôle Bêta-testeur le donne) [2.5].</param>
    /// <param name="EnJeu">Les joueurs en jeu en ce moment.</param>
    /// <param name="DejaEnJeu">Ce compte a déjà un personnage en jeu (il revient, il ne prend pas de place de plus).</param>
    /// <param name="Maintenance">Le monde officiel est en maintenance.</param>
    /// <param name="VoitLeTest">Le monde de test est allumé et ce compte peut y entrer : la maintenance de l'officiel ne le bloque pas.</param>
    public sealed record SituationEntree(bool Staff, bool ListeBlanche, int EnJeu, bool DejaEnJeu, bool Maintenance, bool VoitLeTest);

    /// <summary>
    /// L'ouverture du serveur (étape DP-17) [2.11, 2.5] : qui peut entrer en jeu selon l'état choisi dans le
    /// panel. Appelée par le point de contrôle unique de l'entrée (<see cref="ControleEntree"/>), pour le
    /// launcher et le jeu seulement : le site reste ouvert à tous (inscription, téléchargement, contestation).
    ///
    /// Le staff entre toujours. « Fermé » : personne d'autre. « Bêta fermée » : la liste blanche, c'est-à-dire
    /// les comptes qui ont le droit « beta.tester » (le rôle Bêta-testeur l'ajoute tout seul [2.5]). « Bêta
    /// ouverte » et « ouvert » : tout le monde, jusqu'au plafond de joueurs. La maintenance d'un monde reste
    /// celle de D1b-04 ; ici, on refuse déjà au launcher, avec le message du panel.
    /// </summary>
    public static class Ouverture
    {
        public const string MotifFerme = "ferme";
        public const string MotifListeBlanche = "liste-blanche";
        public const string MotifPlein = "plein";
        public const string MotifMaintenance = "maintenance";

        /// <summary>Pour les tests : la situation d'un compte sans base ni joueurs (null = le vrai serveur).</summary>
        internal static Func<long, SituationEntree>? SituationEssai;

        /// <summary>L'état réglé : « ferme », « beta_fermee », « beta_ouverte » ou « ouvert ».</summary>
        public static string Etat
        {
            get
            {
                try { return ReglagesServeur.Valeur(ReglagesOuverture.Etat); }
                catch (Exception) { return ReglagesOuverture.Ouvert; }
            }
        }

        /// <summary>Le verdict pour un compte : null s'il entre, sinon le refus avec son motif stable et sa phrase.</summary>
        public static VerdictEntree? Verifier(long compte)
        {
            string etat = Etat;
            // Une connexion du launcher ne prend pas de place (DP-46) : le plafond et la file attendent le ticket de jeu.
            long plafond = Entree.EntreeLauncher.SansPlace ? 0 : Plafond();
            // Le cas de tous les jours : rien à demander à la base.
            if (SituationEssai == null && plafond <= 0 && etat is ReglagesOuverture.Ouvert or ReglagesOuverture.BetaOuverte
                && Mondes.Etat(Mondes.IdOfficiel) != Mondes.Maintenance)
                return null;

            var situation = SituationEssai?.Invoke(compte) ?? Situation(compte);
            var verdict = Verifier(situation, etat, plafond, Message());

            // La file d'attente (DP-32) : quand il y a un plafond, c'est elle qui donne les places, dans l'ordre
            // d'arrivée ; elle ne revient jamais sur un autre refus (fermé, liste blanche, maintenance).
            if (plafond > 0 && !situation.Staff && (verdict == null || verdict.Motif == MotifPlein) && FileActive())
            {
                var enJeu = ComptesEnJeuEssai?.Invoke() ?? SessionRegistry.InWorld().Select(x => x.AccountId).ToHashSet();
                Entree.FileAttente.Actuelle.Garde = TimeSpan.FromMinutes(GardeMinutes());
                return Entree.FileAttente.Actuelle.Passer(compte, enJeu, plafond, DateTime.UtcNow);
            }
            return verdict;
        }

        /// <summary>Pour les tests : les comptes en jeu (null = le vrai serveur).</summary>
        internal static Func<IReadOnlyCollection<long>>? ComptesEnJeuEssai;

        private static bool FileActive()
        {
            try { return ReglagesServeur.Booleen(ReglagesOuverture.FileAttente); } catch (Exception) { return false; }
        }

        private static long GardeMinutes()
        {
            try { return Math.Clamp(ReglagesServeur.Entier(ReglagesOuverture.FileGarde), 1, 60); } catch (Exception) { return 3; }
        }

        /// <summary>Le cœur, sans rien lire : l'état, le plafond et le message sont donnés.</summary>
        public static VerdictEntree? Verifier(SituationEntree s, string etat, long plafond, string message)
        {
            if (s.Staff) return null;
            string suite = string.IsNullOrWhiteSpace(message) ? "" : " " + message.Trim();

            switch (etat)
            {
                case ReglagesOuverture.Ferme:
                    return VerdictEntree.Non(MotifFerme, "Le serveur est fermé pour l'instant." + suite);
                case ReglagesOuverture.BetaFermee when !s.ListeBlanche:
                    return VerdictEntree.Non(MotifListeBlanche,
                        "Le serveur est en bêta fermée : seuls les bêta-testeurs peuvent jouer pour l'instant.");
            }

            if (s.Maintenance && !s.VoitLeTest)
                return VerdictEntree.Non(MotifMaintenance, "Le serveur est en maintenance." + suite);

            if (plafond > 0 && !s.DejaEnJeu && s.EnJeu >= plafond)
                return VerdictEntree.Non(MotifPlein,
                    $"Le serveur est complet ({plafond} joueur{(plafond > 1 ? "s" : "")}). Réessayez dans quelques minutes.");

            return null;
        }

        /// <summary>Le staff du vrai serveur : un rôle de staff, ou le fondateur (le rôle Bêta-testeur n'en est pas).</summary>
        public static bool EstStaff(long compte)
        {
            if (SituationEssai is { } essai) return essai(compte).Staff;
            return Mondes.EstStaff(compte);
        }

        private static SituationEntree Situation(long compte)
        {
            bool staff = Mondes.EstStaff(compte);
            bool liste = false;
            try { liste = Autorisations.ListeBlanche(compte); } catch (Exception) { }
            var enJeu = SessionRegistry.InWorld().ToList();
            bool maintenance = Mondes.Etat(Mondes.IdOfficiel) == Mondes.Maintenance;
            bool test = Mondes.TestActif && Mondes.VoitLeTest(compte) && Mondes.Etat(Mondes.IdTest) != Mondes.Ferme;
            return new SituationEntree(staff, liste, enJeu.Count, enJeu.Any(x => x.AccountId == compte), maintenance, test);
        }

        private static long Plafond()
        {
            try { return ReglagesServeur.Entier(ReglagesOuverture.Plafond); } catch (Exception) { return 0; }
        }

        private static string Message()
        {
            try { return ReglagesServeur.Valeur(ReglagesOuverture.Message); } catch (Exception) { return ""; }
        }
    }
}
