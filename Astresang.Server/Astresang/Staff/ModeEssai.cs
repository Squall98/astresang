using System;
using System.Collections.Concurrent;
using Astresang.Server.Admin.StaffDuJeu;
using Astresang.Server.Reglages;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// Le mode essai du staff (étape D1a-83). Au 2e tour de D1a-82, le bot testeur ne voyait pas les mécaniques des
    /// boss : le personnage admin (≈ 2 000 PV) mourait en 1 à 3 tours, et un personnage renforcé tuait le boss avant
    /// qu'il lance sa mécanique. Un personnage en mode essai entre en combat avec les PV du réglage
    /// <see cref="ReglagesModeEssai.Pv"/> (vie maximale et vie de départ) et ne fait que
    /// <see cref="ReglagesModeEssai.DegatsPourcent"/> % de ses dégâts (le « % de dégâts » du combattant, que lit déjà
    /// chaque golpe).
    ///
    /// Garde-fous : la commande est refusée si le réglage <see cref="ReglagesModeEssai.Ouvert"/> est coupé (par défaut,
    /// et interdit en production) et pour un compte qui n'est pas du staff ; un combat ne change que si le mode est
    /// mis pour CE personnage et que le réglage est encore ouvert. Le mode dure jusqu'à « .essai non » ou la sortie du
    /// monde (déconnexion, retour à la liste). La vie gardée après le combat n'est pas touchée : on retrouve celle
    /// d'avant (voir <see cref="Managers.VieJoueur"/>).
    /// </summary>
    public static class ModeEssai
    {
        public enum Refus { Aucun, Coupe, PasStaff }

        /// <summary>Les personnages en mode essai (et le compte qui l'a demandé).</summary>
        private static readonly ConcurrentDictionary<long, long> Actifs = new();

        /// <summary>Les personnages dont le combattant du combat en cours (ou du dernier) a été renforcé.</summary>
        private static readonly ConcurrentDictionary<long, byte> Renforces = new();

        /// <summary>Pour les tests : qui est du staff (null : la vraie règle, <see cref="StaffEnJeu.EstStaff"/>).</summary>
        internal static Func<long, bool>? StaffEssai;

        public static bool Ouvert => ReglagesServeur.Booleen(ReglagesModeEssai.Ouvert);

        private static bool EstStaff(long compte)
            => compte > 0 && (StaffEssai is { } essai ? essai(compte) : StaffEnJeu.EstStaff(compte));

        /// <summary>Si ce compte peut se mettre en mode essai, et sinon pourquoi.</summary>
        public static Refus Peut(long compte)
            => !Ouvert ? Refus.Coupe : !EstStaff(compte) ? Refus.PasStaff : Refus.Aucun;

        public static bool Actif(long personnage) => personnage != 0 && Actifs.ContainsKey(personnage);

        /// <summary>Met ou retire le mode ; refusé (rien ne change) si <see cref="Peut"/> le refuse. Le retirer passe toujours.</summary>
        public static Refus Mettre(long compte, long personnage, bool oui)
        {
            if (!oui)
            {
                Oublier(personnage);
                return Refus.Aucun;
            }
            var refus = Peut(compte);
            if (refus != Refus.Aucun || personnage == 0) return refus == Refus.Aucun ? Refus.PasStaff : refus;
            Actifs[personnage] = compte;
            return Refus.Aucun;
        }

        /// <summary>Retire le mode d'un personnage (commande inverse, sortie du monde).</summary>
        public static void Oublier(long personnage)
        {
            Actifs.TryRemove(personnage, out _);
        }

        /// <summary>Le combattant de ce personnage a-t-il été renforcé (vie à ne pas garder après le combat) ?</summary>
        public static bool Renforce(long personnage) => personnage != 0 && Renforces.ContainsKey(personnage);

        /// <summary>
        /// L'appel du code d'origine (FightHandler.BuildPlayerFighter) : renforce le combattant d'un joueur en mode
        /// essai. Rien pour un monstre, un autre joueur, ou si le réglage a été coupé depuis. Vrai si changé.
        /// </summary>
        public static bool Appliquer(Fighter combattant)
        {
            if (combattant == null) return false;
            long id = combattant.Id;
            if (combattant.IsMonster || !Actifs.TryGetValue(id, out long compte) || !Ouvert || !EstStaff(compte))
            {
                Renforces.TryRemove(id, out _);
                return false;
            }
            int pv = (int)Math.Clamp(ReglagesServeur.Entier(ReglagesModeEssai.Pv), 1, int.MaxValue);
            int degats = (int)Math.Clamp(ReglagesServeur.Entier(ReglagesModeEssai.DegatsPourcent), 0, 100);
            int avantPv = combattant.MaxHP, avantDegats = combattant.DamageDealtPercent;
            combattant.MaxHP = pv;
            combattant.CurrentHP = pv;
            combattant.DamageDealtPercent = degats;
            Renforces[id] = 1;
            Program.LogDebug($"[Staff] Mode essai : {combattant.Name} ({id}) entre en combat avec {pv} PV (au lieu de {avantPv}) " +
                             $"et {degats} % de dégâts (au lieu de {avantDegats} %).");
            return true;
        }

        /// <summary>
        /// Le coup critique forcé (étape D1a-87) : vrai si ce lanceur est le personnage d'un staff en mode essai et que
        /// les réglages <see cref="ReglagesModeEssai.Ouvert"/> et <see cref="ReglagesModeEssai.CritiqueForce"/> sont
        /// ouverts. Faux pour un monstre, une invocation, un autre joueur. Lu à chaque lancer (FightHandler) : couper le
        /// réglage vaut tout de suite, même en plein combat.
        /// </summary>
        public static bool CritiqueForce(Fighter lanceur)
        {
            if (lanceur == null || lanceur.IsMonster) return false;
            if (!Actifs.TryGetValue(lanceur.Id, out long compte)) return false;
            return Ouvert && ReglagesServeur.Booleen(ReglagesModeEssai.CritiqueForce) && EstStaff(compte);
        }

        /// <summary>Pour les tests : tout oublier.</summary>
        internal static void Vider()
        {
            Actifs.Clear();
            Renforces.Clear();
        }
    }
}
