using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Alignements
{
    /// <summary>
    /// L'honneur d'une agression (étape D1b-277, lot AL2) : à la fin d'un combat lancé par une agression
    /// (<see cref="Agression.EstAgression"/>, écouté par <see cref="FightEvents.Acaba"/>), chaque vainqueur gagne de
    /// l'honneur, chaque vaincu en perd. Le grade suit l'honneur (<see cref="DonneesAlignement.Grade"/>) : la fiche
    /// (<c>kub</c>) part tout de suite, l'acteur (ailes du nouveau grade) est rafraîchi sur la carte une fois le combat quitté.
    /// </summary>
    /// <remarks>
    /// Barème supposé (le client ne le donne pas), réglable : <c>alignements.honneur_agression</c> (100) pondéré par
    /// le niveau du camp vaincu sur celui du vainqueur, entre ×0,5 et ×1,5 ; le vaincu perd
    /// <c>alignements.perte_agression_pourcent</c> (100 %) de ce qu'aurait gagné son vainqueur. Un abandon compte comme
    /// une défaite ; un combat fini par le staff (<c>.gagner</c>) compte aussi (le staff décide du vainqueur).
    /// </remarks>
    internal static class HonneurAgression
    {
        private static long _gains, _pertes, _gradesChanges;

        /// <summary>Compteurs pour les critères de succès (branchés par D1b-297).</summary>
        internal static long Gains => Interlocked.Read(ref _gains);
        internal static long Pertes => Interlocked.Read(ref _pertes);
        internal static long GradesChanges => Interlocked.Read(ref _gradesChanges);

        /// <summary>Un combattant d'agression vu par le barème.</summary>
        internal readonly record struct Combattant(long Personnage, int Niveau);

        internal static void Brancher() => FightEvents.Acaba += AuFin;

        // D1b-298 : la fin d'un combat (FightEvents.Acaba) peut arriver deux fois pour le même combat (vu au bot :
        // combat #1019, honneur +100 puis encore +100). Comme Agression.Finis : l'honneur se paie une fois par combat.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FightInstance, object> Payes = new();

        /// <summary>Vrai la première fois qu'on le demande pour ce combat, faux ensuite.</summary>
        internal static bool PremiereFin(FightInstance combat)
        {
            lock (Payes)
            {
                if (Payes.TryGetValue(combat, out _)) return false;
                Payes.Add(combat, new object());
                return true;
            }
        }

        /// <summary>Ce que gagne un vainqueur de ce niveau contre un camp vaincu de ce niveau.</summary>
        internal static int Gain(int honneurDeBase, int niveauVainqueur, int niveauVaincu)
        {
            if (honneurDeBase <= 0) return 0;
            double rapport = Math.Clamp((double)Math.Max(1, niveauVaincu) / Math.Max(1, niveauVainqueur), 0.5, 1.5);
            return (int)Math.Round(honneurDeBase * rapport, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Les écarts d'honneur de tout le combat : positifs pour les vainqueurs, négatifs pour les vaincus. Le niveau
        /// d'un camp est la moyenne de ses personnages.
        /// </summary>
        internal static IReadOnlyList<(long Personnage, int Ecart)> Repartir(IReadOnlyList<Combattant> vainqueurs,
            IReadOnlyList<Combattant> vaincus, int honneurDeBase, int pertePourcent)
        {
            var ecarts = new List<(long, int)>();
            if (honneurDeBase <= 0 || vainqueurs.Count == 0 || vaincus.Count == 0) return ecarts;
            int niveauVainqueurs = (int)Math.Round(vainqueurs.Average(c => c.Niveau));
            int niveauVaincus = (int)Math.Round(vaincus.Average(c => c.Niveau));
            foreach (var v in vainqueurs)
                ecarts.Add((v.Personnage, Gain(honneurDeBase, v.Niveau, niveauVaincus)));
            foreach (var v in vaincus)
                ecarts.Add((v.Personnage, -(int)((long)Gain(honneurDeBase, niveauVainqueurs, v.Niveau) * Math.Max(0, pertePourcent) / 100)));
            return ecarts;
        }

        private static List<Combattant> Joueurs(IEnumerable<Fighter> camp)
            => camp.Where(f => !f.EsInvocado && !f.IsMonster && f.Id > 0).Select(f => new Combattant(f.Id, f.Level)).ToList();

        private static void AuFin(FightInstance combat, bool bleuGagne)
        {
            if (!Agression.EstAgression(combat) || ServiceAlignement.Donnees == null || !PremiereFin(combat)) return;
            var ecarts = Repartir(Joueurs(bleuGagne ? combat.Azul : combat.Rojo), Joueurs(bleuGagne ? combat.Rojo : combat.Azul),
                (int)ReglagesServeur.Entier(ReglagesAlignement.HonneurAgression),
                (int)ReglagesServeur.Entier(ReglagesAlignement.PerteAgression));
            foreach (var (personnage, ecart) in ecarts)
                if (ecart != 0) _ = AppliquerAsync(combat.FightId, personnage, ecart);
        }

        private static async Task AppliquerAsync(long combat, long personnage, int ecart)
        {
            try
            {
                if (ServiceAlignement.Donnees is not { } data) return;
                var session = SessionRegistry.FindByCharacter(personnage);
                var resultat = await Task.Run(() => Ecrire(data, session, personnage, ecart));
                if (resultat is not { } r) return;
                var (avant, apres) = r;

                int gradeAvant = data.Grade(avant.Honneur), gradeApres = data.Grade(apres.Honneur);
                if (ecart > 0) Interlocked.Increment(ref _gains); else Interlocked.Increment(ref _pertes);
                if (gradeAvant != gradeApres) Interlocked.Increment(ref _gradesChanges);
                Console.WriteLine($"[Alignements] Honneur d'agression (combat #{combat}) : personnage {personnage} " +
                                  $"{(ecart > 0 ? "+" : "")}{apres.Honneur - avant.Honneur} ({avant.Honneur} → {apres.Honneur}), " +
                                  $"grade {gradeAvant} → {gradeApres}.");

                if (session == null || session.CharacterId != personnage || !session.IsInWorld) return;
                using (SessionContext.Push(session))
                    await session.SendAsync(ConnectionProtocol.Push(Op.Kub, ConnectionProtocol.BuildCharacteristics()));
                if (gradeAvant != gradeApres) await RafraichirApresCombatAsync(session, personnage);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Alignements] Honneur d'agression non écrit pour {personnage} ({ex.GetType().Name}).");
            }
        }

        /// <summary>La base et la session : l'état d'avant et d'après, ou rien si l'honneur ne bouge pas.</summary>
        private static (EtatAlignement Avant, EtatAlignement Apres)? Ecrire(DonneesAlignement data, GameSession? session,
            long personnage, int ecart)
        {
            if (session != null && session.CharacterId == personnage)
            {
                var etat = session.State;
                lock (etat)
                {
                    var avant = etat.Alignement;
                    var apres = avant.ChangerHonneur(ecart, data.HonneurMaximum);
                    if (apres == avant || !HonneurEtAiles.Enregistrer(etat, apres)) return null;
                    return (avant, apres);
                }
            }

            // Hors ligne (déconnecté pendant le combat) : la base seule.
            using var connexion = new SqliteConnection(DatabaseManager.WorldConnectionString);
            connexion.Open();
            var lu = MagasinAlignements.Lire(connexion, personnage);
            var nouveau = lu.ChangerHonneur(ecart, data.HonneurMaximum);
            if (nouveau == lu || MagasinAlignements.Changer(connexion, personnage, lu, nouveau) == null) return null;
            return (lu, nouveau);
        }

        /// <summary>Les ailes du nouveau grade sur la carte : l'acteur part une fois le personnage sorti du combat.</summary>
        private static async Task RafraichirApresCombatAsync(GameSession session, long personnage)
        {
            for (int i = 0; i < 120 && session.State.IsInFight; i++) await Task.Delay(500);
            if (session.CharacterId != personnage || !session.IsInWorld || session.State.IsInFight) return;
            var fiche = DatabaseManager.GetCharacterById(personnage);
            if (fiche == null) return;
            using (SessionContext.Push(session))
            {
                var trame = ConnectionProtocol.Push(Op.Jsn,
                    ConnectionProtocol.BuildActorRefreshed(fiche, session.State.CellId, session.State.Orientation, session.AccountId));
                await session.SendAsync(trame);
                await SessionRegistry.BroadcastToMapAsync(session.State.MapId, trame, exceptSessionId: session.Id, fightId: 0);
            }
        }
    }
}
