using System;
using System.Threading;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Entree
{
    /// <summary>
    /// Une entrée qui ne prend pas de place dans la file (étape DP-46) : se connecter au launcher, reprendre un compte
    /// mémorisé, échanger le code du site. Le plafond de joueurs et la file ne s'appliquent qu'au moment de jouer
    /// (le ticket de jeu, et l'ancien lien) : un joueur se connecte même serveur complet, et suit sa place avec son jeton.
    /// Les autres refus (fermé, bêta fermée, maintenance, bannissements) restent les mêmes partout.
    /// </summary>
    public static class EntreeLauncher
    {
        private static readonly AsyncLocal<bool> _sansPlace = new();

        /// <summary>Vrai pendant une connexion « sans place » (lu par <c>Ouverture.Verifier</c>).</summary>
        public static bool SansPlace => _sansPlace.Value;

        /// <summary>À poser autour d'une connexion du launcher : <c>using (EntreeLauncher.ConnexionSeulement()) …</c>.</summary>
        public static IDisposable ConnexionSeulement()
        {
            bool avant = _sansPlace.Value;
            _sansPlace.Value = true;
            return new Fin(() => _sansPlace.Value = avant);
        }

        private sealed class Fin(Action action) : IDisposable
        {
            private Action? _action = action;
            public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
        }
    }

    /// <summary>Une réponse de la file pour le launcher : le code HTTP et le corps JSON.</summary>
    public sealed record ReponseFile(int Code, object Corps);

    /// <summary>
    /// La file d'attente vue du launcher (étape DP-46) : le refus dit la place et quand redemander, et la route de suivi
    /// <c>/api/lanceur/v1/file</c> garde la place sans que le joueur reclique « Jouer ». Contrat : <c>docs\api-launcher.md</c>,
    /// « La file d'attente ». Le côté launcher est à faire par DL.
    /// </summary>
    public static class SuiviFile
    {
        public const string Route = "v1/file";
        public const string RouteQuitter = "v1/file/quitter";

        /// <summary>« Revenez dans N s » : la file attend sa réponse ; 429 comme les autres attentes du launcher.</summary>
        public const int CodeAttente = 429;

        public const string EtatAttente = "attente";
        public const string EtatAVous = "a-vous";

        public static bool EstAMoi(string chemin) => chemin is Route or RouteQuitter;

        /// <summary>
        /// Toutes les combien de secondes le launcher redemande : le réglage <c>ouverture.file_relance_secondes</c>,
        /// jamais plus de la moitié de la garde (sinon il perdrait sa place entre deux demandes).
        /// </summary>
        public static int ReessayerDans(TimeSpan garde)
        {
            long relance;
            try { relance = ReglagesServeur.Entier(ReglagesEntree.FileRelance); }
            catch (Exception) { relance = ReglagesEntree.RelanceDeDepart; }
            long moitie = Math.Max(5, (long)garde.TotalSeconds / 2);
            return (int)Math.Clamp(relance, 5, moitie);
        }

        /// <summary>
        /// Le refus d'un ticket (ou d'une autre entrée) quand c'est la file : place, total, quand redemander, la route de
        /// suivi. Null si le refus n'est pas celui de la file (le launcher garde alors sa réponse habituelle).
        /// </summary>
        public static ReponseFile? Refus(long compte, VerdictEntree v) => Refus(compte, v, FileAttente.Actuelle);

        internal static ReponseFile? Refus(long compte, VerdictEntree v, FileAttente file)
        {
            if (v.Permis || v.Motif != FileAttente.MotifFile) return null;
            var (place, total) = file.PlaceDe(compte) ?? (1, 1);
            int dans = ReessayerDans(file.Garde);
            return new ReponseFile(CodeAttente, new
            {
                code = FileAttente.MotifFile,
                message = v.Message,
                place,
                total,
                reessayerDans = dans,
                attenteSecondes = dans,
                garde = (int)file.Garde.TotalSeconds,
                suivi = Route,
            });
        }

        /// <summary>
        /// La route de suivi, après le contrôle de l'entrée (qui garde la place) : <c>attente</c> avec la place, ou
        /// <c>a-vous</c> (place réservée pour la garde : demander le ticket tout de suite). Null : un autre refus.
        /// </summary>
        public static ReponseFile? Suivre(long compte, VerdictEntree v, string? langue = null)
            => Suivre(compte, v, FileAttente.Actuelle, langue);

        internal static ReponseFile? Suivre(long compte, VerdictEntree v, FileAttente file, string? langue = null)
        {
            int garde = (int)file.Garde.TotalSeconds;
            if (v.Permis)
                return new ReponseFile(200, new { etat = EtatAVous, garde, message = TextesEntree.GetEn(langue, TextesEntree.AVous, garde) });
            if (v.Motif != FileAttente.MotifFile) return null;
            var (place, total) = file.PlaceDe(compte) ?? (1, 1);
            int dans = ReessayerDans(file.Garde);
            return new ReponseFile(200, new { etat = EtatAttente, place, total, reessayerDans = dans, garde, message = v.Message });
        }

        /// <summary><c>v1/file/quitter</c> : le joueur renonce à sa place.</summary>
        public static ReponseFile Quitter(long compte, string? langue = null)
        {
            bool etait = FileAttente.Actuelle.Quitter(compte);
            return new ReponseFile(200, new { bien = true, etait, message = TextesEntree.GetEn(langue, TextesEntree.Quittee) });
        }
    }
}
