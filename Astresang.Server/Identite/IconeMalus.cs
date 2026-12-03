using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Identite
{
    /// <summary>
    /// Astresang (étape DL-21, cahier 5.6 : « le joueur voit son malus et sa durée par une icône, comme celle d'un
    /// bonbon ») : une altération du jeu avec le nombre de combats qu'il reste à gagner.
    /// </summary>
    /// <remarks>
    /// <para>Les bonus des bonbons et des oracles de guilde sont des altérations : <c>lzs</c> en pose ou en met une à
    /// jour, <c>lzo</c> la retire. Le client (<c>ba..ctor(lzv)</c>, <c>ba.mnq</c>, <c>ba.mno</c>, lus par REA dans
    /// <c>developpement\DL-21-…\essais\rea\</c>) lit f1 = début, f2 = altération, f4 = sorte de durée
    /// (2 heure de fin, 3 combats, 4 victoires, 5 défaites), f5 = ce qui reste.</para>
    /// <para>Le serveur ne décide rien ici : il lit les sanctions (<see cref="MagasinSanctions.MalusActifs"/>) et
    /// envoie seulement ce qui change : à l'entrée dans le monde, puis toutes les quelques secondes (pose, levée,
    /// combat gagné). Réglage : <c>identite.icone_malus.active</c> ; altération et délai : <c>client.json</c>.</para>
    /// </remarks>
    internal static class IconeMalus
    {
        /// <summary>Le message qui retire une altération (pas encore dans <c>Op</c>).</summary>
        internal const string Retirer = "lzo";
        /// <summary>lzt : durée comptée en victoires restantes (la couronne).</summary>
        internal const int VictoiresRestantes = 4;
        internal const int AlterationDefaut = 94, SecondesDefaut = 5;
        private const int PasEncoreParti = -1;

        private sealed class Montre
        {
            public long Personnage;
            public int Restants;
            public int Alteration;
        }

        private static readonly ConditionalWeakTable<GameSession, Montre> Montres = new();
        private static Timer? _minuterie;
        private static int _enCours;

        internal static byte[] Poser(int alteration, long debutMs, int victoires)
            => Pb.New().Msg(1, Pb.New().Var(1, debutMs).Var(2, alteration).Var(4, VictoiresRestantes).Var(5, victoires)).Build();

        internal static byte[] Enlever(int alteration)
            => Pb.New().Msg(1, Pb.New().Var(2, alteration)).Build();

        /// <summary>Ce que l'icône montre : le malus le plus long (ils se décomptent ensemble), 0 sans malus.</summary>
        internal static int Restants(IEnumerable<Sanction> malus)
            => malus.Where(s => s.MalusActif).Select(s => s.CombatsRestants).DefaultIfEmpty(0).Max();

        /// <summary>Le message pour passer de « montré » à « voulu », ou null si rien ne change.</summary>
        internal static (string Op, byte[] Corps)? Changement(int montre, int voulu, int alteration, long debutMs)
        {
            if (montre == voulu) return null;
            return voulu > 0
                ? (Astresang.Protocol.Op.Lzs, Poser(alteration, debutMs, voulu))
                : (Retirer, Enlever(alteration));
        }

        internal static void Demarrer()
        {
            Accroches.EntreeDansLeMonde -= AEntree;
            Accroches.EntreeDansLeMonde += AEntree;
            int secondes = ClientServi.Entier(ClientServi.Json(ClientServi.Chemin), "icone_malus", "secondes", SecondesDefaut, 1, 120);
            _minuterie?.Dispose();
            _minuterie = new Timer(_ => Tournee(), null, TimeSpan.FromSeconds(secondes), TimeSpan.FromSeconds(secondes));
        }

        /// <summary>À chaque entrée on oublie ce qu'on lui avait montré : le magasin (lzp) dit ce qu'il voit, on le remet d'accord.</summary>
        private static void AEntree(GameSession session)
        {
            Montres.Remove(session);
            _ = Task.Run(() => Accorder(session));
        }

        private static void Tournee()
        {
            if (Interlocked.Exchange(ref _enCours, 1) == 1) return;
            try
            {
                foreach (var session in SessionRegistry.InWorld()) Accorder(session);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Malus] Icônes : {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _enCours, 0);
            }
        }

        private static void Accorder(GameSession session)
        {
            try
            {
                if (session.AccountId <= 0 || session.CharacterId == 0) return;
                bool active = ReglagesServeur.Booleen(ReglagesIdentite.IconeMalusActive);
                int voulu = active && ServiceSanctions.Magasin is { } magasin ? Restants(magasin.MalusActifs(session.AccountId)) : 0;

                var montre = Montres.GetOrCreateValue(session);
                int alteration;
                lock (montre)
                {
                    if (montre.Personnage != session.CharacterId)
                    {
                        montre.Personnage = session.CharacterId;
                        montre.Restants = PasEncoreParti;   // D1b-286 : le magasin peut en garder une d'avant
                    }
                    if (montre.Restants == voulu) return;
                    if (montre.Alteration == 0)
                        montre.Alteration = ClientServi.Entier(ClientServi.Json(ClientServi.Chemin),
                            "icone_malus", "alteration", AlterationDefaut, 1, int.MaxValue);
                    alteration = montre.Alteration;
                    montre.Restants = voulu;
                }
                // D1b-286 : l'icône passe par le magasin des altérations (source « malus ») : il l'enregistre, l'envoie
                // (lzs ou lzo) et la remet dans la liste de l'entrée (lzp). Le décompte reste celui des sanctions.
                if (voulu > 0 || Ajouts.Alterations.ServiceAlterations.De(session.CharacterId).Any(a => a.Alteration == alteration))
                    Console.WriteLine(voulu > 0
                        ? $"[Malus] Icône du personnage {session.CharacterId} : altération {alteration}, {voulu} victoire(s) restante(s)."
                        : $"[Malus] Icône du personnage {session.CharacterId} retirée.");
                Ajouts.Alterations.ServiceAlterations.Malus(session.CharacterId, alteration, voulu);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Malus] Icône du personnage {session.CharacterId} : {ex.Message}");
            }
        }
    }

    internal sealed class ModuleIconeMalus : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("IconeMalus", "L'icône du malus de gains, avec les combats qui restent (DL-21)",
                IconeMalus.Demarrer) { Apres = new[] { "Sanctions" } };
        }
    }
}
