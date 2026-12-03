using System;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Les PV du joueur hors combat (étape D1a-20). Le serveur n'en avait pas : tout combat
    /// commençait avec la vie pleine, et un retour « à 50 % » n'aurait été qu'un chiffre.
    /// </summary>
    /// <remarks>
    /// On garde les PV MANQUANTS et non les PV : le maximum bouge avec le niveau et l'équipement,
    /// et un personnage d'avant cette étape, à 0, a toute sa vie. C'est aussi ce que le jeu reçoit :
    /// la caractéristique 97 de la fiche, négative (voir FightProtocol.TemporaryLifeMalus).
    ///
    /// La vie remonte d'un point par tick du compteur que le jeu lance lui-même (le ktz) ; le
    /// serveur fait le même compte depuis <see cref="SessionState.RegenerationStartedUtc"/>. En
    /// combat, ce compteur est arrêté.
    /// </remarks>
    public static class VieJoueur
    {
        /// <summary>Ce qui manque à cet instant : ce qui manquait, moins les ticks écoulés, jamais sous zéro.</summary>
        public static long Manquante(long figee, DateTime depuis, DateTime maintenant)
            => Math.Max(0, figee - ConnectionProtocol.RegenerationTicksSince(depuis, maintenant));

        /// <summary>Ce qui manque au personnage de la session, à cet instant.</summary>
        public static long Manquante()
        {
            var moi = SessionContext.State;
            return Manquante(moi.VieManquante, moi.RegenerationStartedUtc, DateTime.UtcNow);
        }

        /// <summary>La valeur de la caractéristique 97 : jamais de quoi passer sous 1 PV.</summary>
        public static long PourLaFiche()
        {
            long manque = Manquante();
            if (manque == 0) return 0;
            return -Math.Min(manque, Math.Max(0, Handlers.StatsHandler.GetPlayerMaxHp() - 1));
        }

        /// <summary>
        /// Les PV avec lesquels on entre en combat, et la régénération s'arrête. Contre des monstres :
        /// ce qu'il reste. Un duel, le Kolizéum ou un entraînement se font vie pleine et ne la changent
        /// pas : à la sortie, on retrouve ce qui manquait.
        /// </summary>
        public static int EntrerEnCombat(FightInstance fight, int maximum)
        {
            var moi = SessionContext.State;
            moi.VieManquante = Manquante();
            moi.RegenerationStartedUtc = default;

            if (fight?.Reglas == null || !fight.Reglas.ReparteBotin) return maximum;
            return Math.Max(1, maximum - (int)Math.Min(moi.VieManquante, int.MaxValue));
        }

        /// <summary>Une victoire contre des monstres : on garde les PV de la fin du combat.</summary>
        public static void ApresVictoire(Fighter moi)
        {
            if (moi == null) return;
            if (Ajouts.Staff.ModeEssai.Renforce(moi.Id)) return;   // D1a-83 : la vie d'avant le combat reste
            int maximum = moi.MaxHP + moi.VidaErosionada;
            SessionContext.State.VieManquante = ManquantDe(maximum, Math.Max(1, moi.CurrentHP));
        }

        /// <summary>Une défaite contre des monstres : le pourcentage réglé de ses PV (50 %).</summary>
        public static void ApresDefaite(int maximum)
        {
            if (Ajouts.Staff.ModeEssai.Renforce(SessionContext.State.CharacterId)) return;   // D1a-83 : idem
            int pourcent = (int)Reglages.ReglagesServeur.Entier("defaite.pv_pourcent");
            SessionContext.State.VieManquante = ManquantDe(maximum, PvApresDefaite(maximum, pourcent));
        }

        /// <summary>Les PV d'un vaincu : au moins 1, même sur une petite vie.</summary>
        public static int PvApresDefaite(int maximum, int pourcent)
            => Math.Max(1, (int)(maximum * (long)pourcent / 100));

        private static long ManquantDe(int maximum, int restants)
            => Math.Max(0, (long)maximum - restants);
    }
}
