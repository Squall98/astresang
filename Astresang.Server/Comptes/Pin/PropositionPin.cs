using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Comptes.Pin
{
    /// <summary>
    /// Étape D1b-208 (suggestion n° 4) : un compte sans code PIN se le voit proposer dès la première carte affichée
    /// après l'entrée en jeu, au lieu de la surprise à la première action protégée (l'HDV). La fenêtre est celle du
    /// PIN en jeu (<see cref="PinEnJeu"/>, mode « choisir », deux fois) ; la fermer suffit pour remettre à plus tard :
    /// le PIN sera de nouveau demandé à la première action protégée, comme avant. Une seule proposition par compte tant
    /// que le serveur tourne (en mémoire). Réglage <c>pin.jeu.proposer_a_la_connexion</c> (oui au départ).
    /// Journal : « [PIN] … proposé à la connexion ».
    /// D1b-215 (DV.169) : ne sert plus que si <c>pin.obligatoire</c> est coupé ; sinon <see cref="PinObligatoire"/>.
    /// </summary>
    public static class PropositionPin
    {
        /// <summary>Les comptes à qui le PIN a déjà été proposé depuis le démarrage.</summary>
        private static readonly ConcurrentDictionary<long, byte> DejaProposes = new();

        private static int _branche;

        private sealed class AProposer { public int Oui; }

        /// <summary>Branché au démarrage des comptes : l'entrée note, la première carte affichée propose.</summary>
        internal static void Brancher()
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            Accroches.EntreeDansLeMonde += s => Interlocked.Exchange(ref EtatModules.De<AProposer>(s).Oui, 1);
            Accroches.CarteAffichee += async (s, carte) =>
            {
                var etat = EtatModules.SiPresent<AProposer>(s);
                if (etat == null || s.State.IsInFight || Interlocked.Exchange(ref etat.Oui, 0) == 0) return;
                try { await ProposerAsync(s); }
                catch (Exception ex) { Console.WriteLine($"[PIN] Proposition à la connexion : {ex.Message}"); }
            };
        }

        /// <summary>
        /// Propose de choisir le PIN si le compte n'en a pas. Vrai : la fenêtre s'est ouverte.
        /// <paramref name="actif"/> : pour les tests (null : le réglage).
        /// </summary>
        public static async Task<bool> ProposerAsync(GameSession s, bool? actif = null)
        {
            if (s == null || s.AccountId <= 0 || !s.TieneCliente) return false;
            if (!(actif ?? ReglagesPropositionPin.Actif())) return false;
            // D1b-215 (DV.169) : avec le PIN obligatoire, plus de proposition repoussable (PinObligatoire s'en charge).
            if (actif == null && PinObligatoire.Actif()) return false;
            if (PinEnJeu.FenetreOuverte(s) || DejaProposes.ContainsKey(s.AccountId)) return false;

            // Une action protégée quelconque : elle dit seulement si le PIN est en service et si le compte en a un.
            var d = CodePin.Requis(PinEnJeu.Contexte(s), ActionControlee.Hdv);
            if (d.Etat != EtatPin.ACreer) return false;
            if (!DejaProposes.TryAdd(s.AccountId, 0)) return false;

            Console.WriteLine($"[PIN] Compte {s.AccountId} : PIN pas encore choisi, proposé à la connexion.");
            await PinEnJeu.OuvrirPourProposerAsync(s, d,
                TextesPinJeu.Get(s.State.Language, TextesPinJeu.Proposition));
            return true;
        }

        /// <summary>Pour les tests.</summary>
        internal static void Oublier() => DejaProposes.Clear();
    }

    /// <summary>Le réglage de la proposition du PIN à la connexion (D1b-208), au panel avec ceux du PIN.</summary>
    internal sealed class ReglagesPropositionPin : IDeclareReglages
    {
        public const string Proposer = "pin.jeu.proposer_a_la_connexion";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Proposer, "Code PIN",
                "Proposer de choisir le code PIN dès la connexion en jeu à un compte qui n'en a pas (une fois tant que le serveur tourne) ; non = seulement à la première action protégée.", true);
        }

        internal static bool Actif()
        {
            try { return ReglagesServeur.Booleen(Proposer); }
            catch (Exception) { return true; }
        }
    }
}
