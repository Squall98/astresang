using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.World.Fights;

namespace Astresang.Server.Ajouts.Alignements
{
    /// <summary>
    /// L'agression entre joueurs (étape D1b-276) : un joueur aligné, ailes déployées, attaque un joueur du camp
    /// adverse, ailes déployées aussi, sur une carte où le client permet l'agression. Pas d'invitation à accepter :
    /// le combat part tout de suite (<see cref="FightHandler.InitiatePvpAsync"/>, règles <see cref="Regles"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>Le message.</b> Le menu du joueur du client (<c>PlayerMenuMaker.OnAttack</c>, l'entrée « Agresser »)
    /// crée l'action <c>dkp</c>, que <c>eoy.bang(dkp)</c> traduit en <c>hph</c> : le même message que le défi
    /// (<c>hph { f1: cible, f2: bool, f3: case }</c>, carte du client). Les captures de défi ont toujours
    /// <c>f2 = 1</c> : c'est le « amical » du <c>GameRolePlayPlayerFightRequestMessage</c> de Dofus 2
    /// (cible, case, amical). Une agression est donc un <c>hph</c> sans <c>f2</c>. Déduit de la carte du client
    /// et des captures, à confirmer par la décompilation de <c>eoy.bang</c> (étape D1b-271).</para>
    /// <para><b>Les règles</b> (supposées, réglables : <see cref="ReglagesAlignement"/>) : carte permise par le
    /// client, deux personnages alignés de camps différents, ailes déployées des deux côtés, écart de niveau au plus
    /// <c>alignements.ecart_agression</c>, deux comptes différents, tous deux sur la carte, hors combat et sans défi
    /// en attente. Le client fait déjà une partie de ce tri (<c>PlayerMenuMaker.AllowAggression</c> : impossible,
    /// sous contrainte, possible) ; le serveur le refait, car le message peut être forgé.</para>
    /// </remarks>
    internal static class Agression
    {
        internal enum Motif
        {
            Acceptee,
            Coupee,
            CarteInterdite,
            CibleAbsente,
            AutreCarte,
            MemeCompte,
            AttaquantNeutre,
            CibleNeutre,
            MemeCamp,
            AttaquantSansAiles,
            CibleSansAiles,
            EcartDeNiveau,
            EnCombat,
            Occupe,
        }

        /// <summary>Ce qu'il faut savoir d'un des deux joueurs pour juger l'agression.</summary>
        internal readonly record struct Joueur(long Compte, long Personnage, int Niveau, EtatAlignement Alignement,
            long Carte, bool EnMonde, bool EnCombat, bool EnDefi);

        /// <summary>Le combat d'agression : celui d'un défi (rien à gagner par le moteur), avec le compte à rebours
        /// de placement et le type 1 du <c>kam</c> (valeur « agression » de l'énumération <c>lbg</c>, 0 défi, 4
        /// monstres et 7 kolizéum vérifiés dans les captures ; 1 supposé, comme le FightTypeEnum de Dofus 2).</summary>
        internal static readonly FightRules Regles = new ReglesAgression();

        private static readonly SemaphoreSlim UnALaFois = new(1, 1);
        private static readonly ConditionalWeakTable<FightInstance, object> Finis = new();
        private static long _lancees, _refusees, _finies;

        /// <summary>Compteurs pour les critères de succès (branchés par D1b-297).</summary>
        internal static long Lancees => Interlocked.Read(ref _lancees);
        internal static long Refusees => Interlocked.Read(ref _refusees);
        internal static long Finies => Interlocked.Read(ref _finies);

        /// <summary>Un combat lancé par une agression.</summary>
        internal static bool EstAgression(FightInstance? combat) => combat != null && ReferenceEquals(combat.Reglas, Regles);

        internal static void Brancher()
        {
            FightEvents.Acaba += (combat, bleuGagne) =>
            {
                if (!EstAgression(combat) || Finis.TryGetValue(combat, out _)) return;
                Finis.Add(combat, new object());
                Interlocked.Increment(ref _finies);
                Console.WriteLine($"[Agression] Combat #{combat.FightId} fini : {(bleuGagne ? "l'agresseur" : "l'agressé")} gagne.");
            };
        }

        /// <summary>La règle seule, sans réseau : ce que décide le serveur pour cette agression.</summary>
        internal static Motif Juger(Joueur attaquant, Joueur? cible, bool active, bool cartePermise, int ecartMaximum)
        {
            if (!active) return Motif.Coupee;
            if (cible is not { } c || !c.EnMonde || c.Personnage <= 0) return Motif.CibleAbsente;
            if (c.Carte != attaquant.Carte) return Motif.AutreCarte;
            if (!cartePermise) return Motif.CarteInterdite;
            if (attaquant.Compte <= 0 || attaquant.Compte == c.Compte) return Motif.MemeCompte;
            if (attaquant.Alignement.Camp <= 0) return Motif.AttaquantNeutre;
            if (c.Alignement.Camp <= 0) return Motif.CibleNeutre;
            if (attaquant.Alignement.Camp == c.Alignement.Camp) return Motif.MemeCamp;
            if (!attaquant.Alignement.Ailes) return Motif.AttaquantSansAiles;
            if (!c.Alignement.Ailes) return Motif.CibleSansAiles;
            if (Math.Abs(attaquant.Niveau - c.Niveau) > ecartMaximum) return Motif.EcartDeNiveau;
            if (attaquant.EnCombat || c.EnCombat) return Motif.EnCombat;
            if (attaquant.EnDefi || c.EnDefi) return Motif.Occupe;
            return Motif.Acceptee;
        }

        internal static Joueur DePersonnage(GameSession s) => new(s.AccountId, s.State.CharacterId, s.State.CharacterLevel,
            s.State.Alignement, s.State.MapId, s.IsInWorld, s.State.IsInFight || s.State.FightId != 0,
            Duels.Busy(s.State.CharacterId));

        /// <summary>Le <c>hph</c> sans « amical » : l'attaquant (session en cours) agresse <paramref name="cible"/>.</summary>
        internal static async Task<bool> TraiterAsync(NetworkStream stream, long cible)
        {
            var moi = SessionContext.Current;
            await UnALaFois.WaitAsync();
            try
            {
                var autre = cible > 0 && cible != moi.State.CharacterId ? SessionRegistry.FindByCharacter(cible) : null;
                var attaquant = DePersonnage(moi);
                var motif = Juger(attaquant, autre == null ? null : DePersonnage(autre),
                    ReglagesServeur.Booleen(ReglagesAlignement.Agression),
                    CartesAgression.Permise(attaquant.Carte),
                    (int)ReglagesServeur.Entier(ReglagesAlignement.EcartAgression));

                if (motif != Motif.Acceptee || autre == null)
                {
                    Interlocked.Increment(ref _refusees);
                    Console.WriteLine($"[Agression] Refusée : {attaquant.Personnage} → {cible} sur la carte {attaquant.Carte} ({motif}).");
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, ConnectionProtocol.Push(Op.Lqn,
                        ConnectionProtocol.BuildNotice(Texte(moi.State.Language, motif))));
                    return false;
                }

                Console.WriteLine($"[Agression] {attaquant.Personnage} (camp {attaquant.Alignement.Camp}) agresse {cible} " +
                                  $"(camp {autre.State.Alignement.Camp}) sur la carte {attaquant.Carte}.");
                if (!await FightHandler.InitiatePvpAsync(new List<GameSession> { moi }, new List<GameSession> { autre },
                        attaquant.Carte, reglas: Regles))
                {
                    Console.WriteLine($"[Agression] Combat non lancé entre {attaquant.Personnage} et {cible}.");
                    return false;
                }
                Interlocked.Increment(ref _lancees);
                return true;
            }
            finally
            {
                UnALaFois.Release();
            }
        }

        // ─── Textes : datos/textes_alignements.json (clé « agression.<motif> »), sinon le français d'ici ───

        private static readonly Dictionary<Motif, string> Francais = new()
        {
            [Motif.Coupee] = "L’agression entre joueurs est coupée sur ce serveur.",
            [Motif.CarteInterdite] = "On ne peut pas agresser sur cette carte.",
            [Motif.CibleAbsente] = "Ce joueur n’est plus là.",
            [Motif.AutreCarte] = "Ce joueur n’est plus sur la carte.",
            [Motif.MemeCompte] = "Impossible d’agresser un personnage de son propre compte.",
            [Motif.AttaquantNeutre] = "Il faut un alignement pour agresser.",
            [Motif.CibleNeutre] = "On ne peut pas agresser un personnage neutre.",
            [Motif.MemeCamp] = "On ne peut pas agresser un membre de son camp.",
            [Motif.AttaquantSansAiles] = "Déploie tes ailes pour agresser.",
            [Motif.CibleSansAiles] = "Ce joueur n’a pas ses ailes déployées.",
            [Motif.EcartDeNiveau] = "L’écart de niveau est trop grand pour cette agression.",
            [Motif.EnCombat] = "Impossible d’agresser pendant un combat.",
            [Motif.Occupe] = "Ce joueur est déjà sollicité.",
        };

        private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Fichier = new(() =>
        {
            try
            {
                string chemin = Paths.Resolve("textes_alignements.json");
                return File.Exists(chemin)
                    ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(chemin)) ?? new()
                    : new();
            }
            catch (Exception)
            {
                return new();
            }
        });

        internal static string Texte(string? langue, Motif motif)
        {
            string cle = "agression." + char.ToLowerInvariant(motif.ToString()[0]) + motif.ToString()[1..];
            if (Fichier.Value.TryGetValue(cle, out var traductions)
                && (traductions.GetValueOrDefault(langue ?? "fr") ?? traductions.GetValueOrDefault("fr")) is { } t)
                return t;
            return Francais.GetValueOrDefault(motif, "Agression impossible.");
        }

        private sealed class ReglesAgression : FightRules
        {
            public override bool HayRetos => false;

            /// <summary>45 s, comme les autres combats à compte à rebours (supposé pour l'agression).</summary>
            public override int RelojDeColocacion => 450;

            public override int TipoDelKam => 1;
            public override bool EnfrenteHayMonstruos => false;
            public override bool ReparteBotin => false;
            public override bool PagaElKoliseo => false;
            public override bool BorraElGrupoAlGanar => false;
            public override bool AvanzaDeSala => false;
            public override string Nombre => "agression";
        }
    }
}
