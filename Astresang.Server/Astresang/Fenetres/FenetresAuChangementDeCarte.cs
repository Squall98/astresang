using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Ajouts.Fenetres
{
    /// <summary>
    /// Étape D1b-106 : quand le personnage arrive sur une autre carte (téléportation du staff, prison,
    /// havre-sac, zaap, potion de rappel…), le serveur ferme les fenêtres « d'échange » encore ouvertes
    /// ET LE DIT AU JEU (<c>khd</c>), comme si le joueur avait cliqué sur la croix.
    /// </summary>
    /// <remarks>
    /// Avant, le changement de carte vidait l'atelier en silence (<c>WorkshopHandler.Forget</c>) : le jeu
    /// gardait sa table de forgemagie ouverte, et les tables suivantes ne s'ouvraient plus (le jeu
    /// n'envoyait plus son <c>itr</c> ; vu par le bot, D1a-82, forge-0002 à 0006 après forge-0001).
    /// La boutique d'un PNJ était oubliée de la même façon ; le coffre du havre-sac, la poubelle, l'HDV,
    /// le coffre de guilde, le coffre de maison et la récolte d'un percepteur restaient ouverts côté
    /// serveur sur l'ancienne carte.
    /// <para>Même moment que la banque et l'échange (D1b-67, qui se ferment déjà eux-mêmes) : l'accroche
    /// <see cref="Accroches.CarteAffichee"/>, juste après le <c>lva</c> de la nouvelle carte. La commande
    /// d'artisan reste fermée par <c>WorkshopHandler.Forget</c> (qui prévient déjà les deux joueurs).</para>
    /// <para>La récolte d'un percepteur est seulement fermée : rien n'est récolté ni perdu, le percepteur
    /// reste avec ce qu'il porte (choix prudent).</para>
    /// <para>L'atelier et la boutique d'un PNJ étaient déjà oubliés à CHAQUE carte chargée, même la même
    /// (une téléportation sur la carte où l'on est : c'est le cas du bot, et le jeu garde alors sa fenêtre
    /// ouverte) : ils se ferment donc à chaque carte affichée, khd compris. Les autres fenêtres, qui
    /// restaient ouvertes, ne se ferment que sur une autre carte, comme la banque et l'échange.</para>
    /// </remarks>
    public static class FenetresAuChangementDeCarte
    {
        /// <summary>La dernière carte affichée à cette connexion.</summary>
        internal sealed class EtatCarte
        {
            public long Carte { get; set; }
        }

        /// <summary>D1b-208 : quand le serveur a fermé un dialogue de PNJ pour la dernière fois (UTC).</summary>
        internal sealed class EtatDialogue
        {
            public DateTime DernierKld { get; set; } = DateTime.MinValue;
        }

        private static int _abonne;

        /// <summary>Pour les tests : l'heure (null : l'horloge).</summary>
        internal static Func<DateTime>? Horloge { get; set; }

        private static DateTime Maintenant => Horloge?.Invoke() ?? DateTime.UtcNow;

        /// <summary>D1b-208 : le serveur vient d'envoyer le kld d'un dialogue de PNJ à ce joueur.</summary>
        public static void NoterKldDialogue(GameSession? s)
        {
            if (s == null || !s.HasCharacter) return;
            EtatModules.De<EtatDialogue>(s).DernierKld = Maintenant;
        }

        internal static void Abonner()
        {
            if (Interlocked.Exchange(ref _abonne, 1) != 0) return;
            Accroches.CarteAffichee += SurCarteAfficheeAsync;
            Console.WriteLine($"[Fenêtres] Fermeture au changement de carte branchée ({(ReglagesFenetres.EstActif() ? "allumée" : "coupée")}).");
        }

        /// <summary>
        /// Le serveur va envoyer le personnage sur une carte (téléportation, havre-sac, bord, combat…) : les
        /// fenêtres se ferment MAINTENANT, avant le chargement de la carte, pendant que le jeu affiche encore
        /// l'ancienne. Mesuré en jeu (D1b-106) : un khd envoyé après le lva de la nouvelle carte ne ferme pas
        /// la table de forgemagie à l'écran. Même carte : seulement l'atelier et la boutique.
        /// </summary>
        public static async Task AvantDeChangerDeCarteAsync(GameSession s, long depuis, long vers)
        {
            if (s == null || !s.HasCharacter || !ReglagesFenetres.EstActif()) return;
            bool autreCarte = depuis != vers;
            await FermerToutAsync(s, autreCarte ? $"départ de la carte {depuis} vers {vers}" : $"départ vers la même carte {vers}",
                                  seulementAtelierEtBoutique: !autreCarte);
        }

        /// <summary>L'accroche : une carte vient d'être affichée à ce joueur (filet, si un chemin n'a pas prévenu avant).</summary>
        public static async Task SurCarteAfficheeAsync(GameSession s, long carte)
        {
            if (s == null || carte == 0) return;
            var etat = EtatModules.De<EtatCarte>(s);
            long avant = etat.Carte;
            etat.Carte = carte;
            if (!ReglagesFenetres.EstActif()) return;
            bool autreCarte = avant != 0 && avant != carte;
            await FermerToutAsync(s, autreCarte ? $"changement de carte ({avant} → {carte})" : $"carte {carte} rechargée",
                                  seulementAtelierEtBoutique: !autreCarte);
            if (autreCarte) await RenvoyerFinDeDialogueAsync(s, carte);
        }

        /// <summary>
        /// D1b-208 (défaut n° 10, Klasmor) : une réponse qui téléporte envoie bien le kld puis la carte,
        /// dans l'ordre de la capture officielle, mais le jeu garde sa fenêtre par-dessus la nouvelle
        /// carte. Filet : après le lva de l'autre carte, le kld de PNJ (raison 1) est renvoyé si un
        /// dialogue était encore ouvert côté serveur, ou s'il a été fermé dans les secondes d'avant
        /// (réglage <c>fenetres.renvoi_fin_dialogue_secondes</c> ; 0 : coupé). Couvre tous les chemins
        /// (PNJ, porte de donjon, Homer). Rend vrai si le kld est reparti.
        /// </summary>
        public static async Task<bool> RenvoyerFinDeDialogueAsync(GameSession s, long carte)
        {
            if (s?.Stream == null || !s.HasCharacter) return false;
            long secondes = ReglagesFenetres.SecondesRenvoi();
            if (secondes <= 0) return false;
            bool encoreOuvert = s.State.OpenDialogueNpcId != 0 && s.State.OpenDialogueMapId != carte;
            var etat = EtatModules.SiPresent<EtatDialogue>(s);
            bool recent = etat != null && etat.DernierKld != DateTime.MinValue
                          && (Maintenant - etat.DernierKld).TotalSeconds <= secondes;
            if (!encoreOuvert && !recent) return false;

            using (SessionContext.Push(s)) await NpcHandler.CloseAsync(s.Stream);
            EtatModules.De<EtatDialogue>(s).DernierKld = DateTime.MinValue;   // une fois par fermeture
            Console.WriteLine($"[Fenêtres] Perso {s.CharacterId}, carte {carte} : fin de dialogue (kld 1) renvoyée après la carte.");
            return true;
        }

        /// <summary>
        /// Ferme, en le disant au jeu, chaque fenêtre d'échange que le serveur croit ouverte. Rend les
        /// noms de ce qui a été fermé (pour le journal et les tests).
        /// </summary>
        /// <param name="seulementAtelierEtBoutique">Vrai : seulement l'atelier et la boutique (la même carte rechargée).</param>
        public static async Task<IReadOnlyList<string>> FermerToutAsync(GameSession s, string raison, bool seulementAtelierEtBoutique = false)
        {
            var fermees = new List<string>();
            var flux = s.Stream;

            using (SessionContext.Push(s))
            {
                var atelier = s.State.Workshop;
                if (atelier != null && atelier.Commission == null)
                {
                    string quoi = atelier.Magus ? "table de forgemagie" : atelier.Breaker ? "concasseur" : atelier.Book ? "livre des artisans" : "atelier";
                    if (flux != null) await WorkshopHandler.CloseAsync(flux);
                    else { s.State.Workshop = null; s.State.DirectoryJob = 0; }
                    fermees.Add($"{quoi} (élément {atelier.ElementId}, compétence {atelier.SkillId})");
                }

                if (NpcHandler.IsShopOpen)
                {
                    long pnj = s.State.OpenNpcShopId;
                    if (flux != null) await NpcHandler.CloseShopAsync(flux);
                    else { s.State.OpenNpcShopId = 0; s.State.OpenNpcShopNpcId = 0; }
                    fermees.Add($"boutique du PNJ {pnj}");
                }

                if (seulementAtelierEtBoutique) return Noter(s, raison, fermees);

                if (ChestHandler.IsOpen)
                {
                    if (flux != null) await ChestHandler.CloseAsync(flux);
                    else s.State.IsChestOpen = false;
                    fermees.Add("coffre du havre-sac");
                }

                if (BinHandler.IsOpen)
                {
                    if (flux != null) await BinHandler.CloseAsync(flux);
                    else s.State.IsBinOpen = false;
                    fermees.Add("poubelle");
                }
            }

            if (Hdv.ServiceHdv.EstOuvert(s))
            {
                if (flux != null) await Hdv.ServiceHdv.FermerAsync(flux, s);
                else EtatModules.SiPresent<Hdv.EtatHdv>(s)?.Fermer();
                fermees.Add("HDV");
            }

            if (CoffreGuilde.CoffreGuilde.EstOuvert(s))
            {
                await CoffreGuilde.CoffreGuilde.FermerAsync(s);
                fermees.Add("coffre de guilde");
            }

            if (Maisons.Maisons.CoffreOuvert(s))
            {
                await Maisons.Maisons.FermerCoffreAsync(s);
                fermees.Add("coffre de maison");
            }

            if (await Percepteurs.ServicePercepteurs.FermerSansRecolterAsync(s))
                fermees.Add("récolte du percepteur (rien récolté)");

            return Noter(s, raison, fermees);
        }

        /// <summary>
        /// Étape D1b-212 (défaut n° 8) : le joueur clique au sol (<c>jrw</c>) ou passe au bord (<c>jqk</c>) avec une
        /// fenêtre ouverte (<see cref="Occupation.Fenetre"/>). Selon <c>fenetres.au_premier_pas</c> :
        /// « fermer » (défaut, l'officiel Dofus 3 : on marche et la fenêtre se ferme quand on s'éloigne) ferme tout
        /// et le dit au jeu, puis laisse marcher ; « refuser » refuse le pas ; « rien » : l'ancien comportement.
        /// Une commande d'artisan (deux joueurs, objets posés) refuse toujours le pas, sauf « rien ».
        /// Rend vrai si le pas peut se faire.
        /// </summary>
        public static async Task<bool> AvantLaMarcheAsync(GameSession s, string geste)
        {
            if (s == null || !s.HasCharacter) return true;
            string? fenetre = Occupation.Fenetre(s);
            if (fenetre == null) return true;
            var mode = ReglagesFenetres.PremierPas();
            if (mode == ReglagesFenetres.ModePremierPas.Rien) return true;
            if (mode == ReglagesFenetres.ModePremierPas.Refuser || s.State.Commission != null)
            {
                Console.WriteLine($"[Fenêtres] Perso {s.CharacterId}, {geste} refusé : {fenetre} ouvert.");
                return false;
            }
            await FermerAuPremierPasAsync(s, geste);
            return true;
        }

        /// <summary>
        /// D1b-212 : tout ce qui se ferme au premier pas, en le disant au jeu : ce que ferme
        /// <see cref="FermerToutAsync"/>, plus la banque, l'échange (annulé, rien ne passe), le dialogue de PNJ
        /// et le zaap. Rend les noms de ce qui a été fermé.
        /// </summary>
        internal static async Task<IReadOnlyList<string>> FermerAuPremierPasAsync(GameSession s, string geste)
        {
            var fermees = new List<string>(await FermerToutAsync(s, geste));
            if (Banque.Banque.EstOuverte(s)) { await Banque.Banque.FermerAsync(s); fermees.Add("banque"); }
            if (Echange.Echanges.EnCours(s) && s.State.Commission == null) { await Echange.Echanges.AnnulerAsync(s); fermees.Add("échange"); }
            var flux = s.Stream;
            using (SessionContext.Push(s))
            {
                if (s.State.OpenDialogueNpcId != 0)
                {
                    if (flux != null) await NpcHandler.CloseAsync(flux);
                    else s.State.OpenDialogueNpcId = 0;
                    fermees.Add("dialogue");
                }
                if (s.State.OpenZaapMapId != 0)
                {
                    if (flux != null) await ZaapTravelHandler.CloseAsync(flux);
                    else s.State.OpenZaapMapId = 0;
                    fermees.Add("zaap");
                }
            }
            return Noter(s, geste + " (premier pas)", fermees);
        }

        private static IReadOnlyList<string> Noter(GameSession s, string raison, List<string> fermees)
        {
            if (fermees.Count > 0)
                Console.WriteLine($"[Fenêtres] Perso {s.CharacterId}, {raison} : fermé et dit au jeu (khd) : {string.Join(", ", fermees)}.");
            return fermees;
        }
    }

    /// <summary>Le réglage de l'étape D1b-106.</summary>
    internal sealed class ReglagesFenetres : IDeclareReglages
    {
        public const string Module = "Fenêtres";
        public const string FermerAuChangementDeCarte = "fenetres.fermer_au_changement_de_carte";
        public const string RenvoiFinDialogue = "fenetres.renvoi_fin_dialogue_secondes";
        public const string AuPremierPas = "fenetres.au_premier_pas";
        private const long RenvoiParDefaut = 5;

        /// <summary>D1b-212 : ce que fait un pas avec une fenêtre ouverte.</summary>
        internal enum ModePremierPas { Fermer, Refuser, Rien }
        private const string PremierPasParDefaut = "fermer";

        /// <summary>Pour les tests : le mode imposé (null : le réglage).</summary>
        internal static ModePremierPas? PremierPasForce { get; set; }

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(FermerAuChangementDeCarte, Module,
                "Changer de carte ferme les fenêtres encore ouvertes (atelier, forgemagie, boutique de PNJ, coffres, HDV, récolte de percepteur) et le dit au jeu ; non = l'ancien comportement (le jeu peut rester bloqué).", true);
            yield return Reglage.Nombre(RenvoiFinDialogue, Module,
                "Après une autre carte, renvoyer la fin du dialogue de PNJ si un dialogue a été fermé dans ce nombre de secondes (réponse qui téléporte : la fenêtre restait affichée) ; 0 = coupé.", RenvoiParDefaut, 0, 60);
            yield return Reglage.UnParmi(AuPremierPas, Module,
                "Marcher ou changer de carte avec une fenêtre ouverte (HDV, banque, boutique, échange, dialogue, coffres, atelier, zaap) : fermer = la fenêtre se ferme et on marche (comme l'officiel) ; refuser = le pas est refusé ; rien = l'ancien comportement.",
                PremierPasParDefaut, "fermer", "refuser", "rien");
        }

        internal static ModePremierPas PremierPas()
        {
            if (PremierPasForce is { } force) return force;
            string valeur;
            try { valeur = ReglagesServeur.Valeur(AuPremierPas); }
            catch { valeur = PremierPasParDefaut; }
            return LireMode(valeur);
        }

        internal static ModePremierPas LireMode(string? valeur) => (valeur ?? "").Trim().ToLowerInvariant() switch
        {
            "refuser" => ModePremierPas.Refuser,
            "rien" => ModePremierPas.Rien,
            _ => ModePremierPas.Fermer,
        };

        internal static long SecondesRenvoi()
        {
            try { return ReglagesServeur.Entier(RenvoiFinDialogue); }
            catch { return RenvoiParDefaut; }
        }

        internal static bool EstActif()
        {
            try { return ReglagesServeur.Booleen(FermerAuChangementDeCarte); }
            catch { return true; }
        }
    }

    /// <summary>Branche la fermeture au démarrage.</summary>
    internal sealed class ModuleFenetres : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Fenêtres",
                "changer de carte ferme les fenêtres encore ouvertes et le dit au jeu (étape D1b-106)",
                FenetresAuChangementDeCarte.Abonner) { Apres = new[] { "Database" } };
        }
    }
}
