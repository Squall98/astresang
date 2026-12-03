using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Les restrictions de compte dans le chemin du jeu (étape DP-34, reprise de DP-07).
    ///
    /// <list type="bullet">
    /// <item><b>Connexion</b> : jamais bloquée, même gelé (S7.35 : on entre pour lire le motif).</item>
    /// <item><b>Entrée dans le monde</b> : une ligne d'information par restriction active, puis « tapez .motif »
    /// (réglage <c>restrictions.avis_entree</c>).</item>
    /// <item><b>Actions</b> : les gestes du jeu qui ne passent pas par <c>GardeTransactions</c> ni par le chat
    /// (détruire un objet, supprimer un personnage) appellent <see cref="RefuserAsync"/> avant de toucher à la base.</item>
    /// </list>
    /// Échange, HDV, coffres et percepteurs passent déjà par <c>GardeTransactions</c> ; le chat par <c>ServiceChat</c>.
    /// </summary>
    public static class RestrictionsEnJeu
    {
        /// <summary>L'horloge (les tests la fixent).</summary>
        internal static Func<DateTime> Maintenant { get; set; } = () => DateTime.UtcNow;

        /// <summary>Le réglage lu à chaque entrée ; null : celui du serveur (oui si les réglages ne sont pas chargés).</summary>
        internal static Func<bool>? AvisEntreeForce { get; set; }

        /// <summary>
        /// Le texte du refus pour ce compte et cette action, ou null si c'est permis. Note le refus au journal
        /// des activités et dans la console.
        /// </summary>
        public static string? Refus(long compte, ActionControlee action, string? langue)
        {
            if (compte <= 0) return null;
            var v = Restrictions.Verifier(compte, action);
            if (v.Permis) return null;
            string texte = v.Message(langue, Maintenant());
            Console.WriteLine($"[Restrictions] Compte {compte} : {action} refusé ({v.Cause?.Genre.ToString() ?? "base en panne"}).");
            try { ActivityJournal.Current.Write("compte.restriction_refus", compte, details: new { action = action.ToString(), genre = v.Cause?.Genre.ToString() }); }
            catch { }
            return texte;
        }

        /// <summary>
        /// Contrôle l'action ; si elle est refusée, montre le motif au joueur (ligne d'information) et rend vrai.
        /// L'appelant s'arrête alors sans rien changer.
        /// </summary>
        public static async Task<bool> RefuserAsync(NetworkStream? stream, long compte, ActionControlee action, string? langue)
        {
            string? texte = Refus(compte, action, langue);
            if (texte == null) return false;
            if (stream != null)
            {
                try { await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, Avis(texte)); }
                catch (Exception ex) { Program.LogDebug($"[Restrictions] Motif non envoyé : {ex.Message}"); }
            }
            return true;
        }

        /// <summary>Les lignes à montrer à l'entrée dans le monde : une par restriction active, puis le rappel de .motif. Vide si rien.</summary>
        public static IReadOnlyList<string> LignesEntree(long compte, string? langue)
        {
            if (compte <= 0 || Restrictions.Actuel is not { } r) return Array.Empty<string>();
            List<Restriction> actives;
            try { actives = r.Actives(compte); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Restrictions] Entrée du compte {compte} : {ex.Message}");
                return Array.Empty<string>();
            }
            if (actives.Count == 0) return Array.Empty<string>();
            DateTime maintenant = Maintenant();
            var lignes = actives.Select(a => Restrictions.Texte(a, langue, maintenant)).Distinct().ToList();
            lignes.Add(TextesRestrictions.Get(langue, TextesRestrictions.EntreeMotif));
            return lignes;
        }

        /// <summary>Les paquets d'information de l'entrée dans le monde (vide si rien à dire ou si l'avis est coupé).</summary>
        public static IReadOnlyList<byte[]> PaquetsEntree(long compte, string? langue)
        {
            if (!AvisEntreeActif()) return Array.Empty<byte[]>();
            return LignesEntree(compte, langue).Select(Avis).ToList();
        }

        /// <summary>Branché par <see cref="ModuleComptes"/> : l'avis à l'entrée dans le monde, une fois par connexion.</summary>
        internal static void Brancher()
        {
            Accroches.EntreeDansLeMonde += s =>
            {
                if (System.Threading.Interlocked.Exchange(ref EtatModules.De<DejaAverti>(s).Fait, 1) == 1) return;
                long compte = s.AccountId;
                string langue = s.State.Language;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var paquets = PaquetsEntree(compte, langue);
                        foreach (var p in paquets) await s.SendAsync(p);
                        if (paquets.Count > 0) Console.WriteLine($"[Restrictions] Compte {compte} : {paquets.Count - 1} restriction(s) montrée(s) à l'entrée.");
                    }
                    catch (Exception ex) { Console.WriteLine($"[Restrictions] Avis d'entrée : {ex.Message}"); }
                });
            };
        }

        private static bool AvisEntreeActif()
        {
            if (AvisEntreeForce != null) return AvisEntreeForce();
            try { return ReglagesServeur.Booleen(ReglagesComptes.AvisEntree); }
            catch { return true; }
        }

        private static byte[] Avis(string texte) => ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte));

        private sealed class DejaAverti { public int Fait; }
    }
}
