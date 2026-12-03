using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages.Demarrage;
using static Astresang.Server.Ajouts.Social.ProtocoleSocial;

namespace Astresang.Server.Ajouts.Social
{
    /// <summary>
    /// Les routes de la fenêtre sociale et du suivi dans le groupe (étape D1b-31), branchées par l'aiguillage du
    /// socle 1b : aucune ligne dans <c>GameNodeProxy</c>.
    /// </summary>
    internal sealed class ModuleSocial : IDeclareMessages, IFournitModules
    {
        private static long Compte(ContexteMessage m) => m.Session.AccountId;

        private static byte[]? Charge(ContexteMessage m) => ConnectionProtocol.ReadPayload(m.Payload, m.Type);

        public IEnumerable<RouteMessage> Messages()
        {
            yield return new RouteMessage(DemandeAmis, "liste des amis (contacts réciproques)",
                m => ServiceSocial.RepondreALaFenetreAsync(m.EnvoyerAsync, Compte(m)));
            yield return new RouteMessage(DemandeContacts, "liste des contacts",
                m => ServiceSocial.EnvoyerContactsAsync(m.EnvoyerAsync, Compte(m)));
            yield return new RouteMessage(DemandeEnnemis, "liste des ennemis (bloqués)",
                m => ServiceSocial.EnvoyerEnnemisAsync(m.EnvoyerAsync, Compte(m)));

            yield return new RouteMessage(AjouterContact, "ajouter un contact",
                m => ServiceSocial.AjouterContactAsync(m.EnvoyerAsync, Compte(m), LireCible(Charge(m), 2)));
            yield return new RouteMessage(RetirerContact, "retirer un contact",
                m => ServiceSocial.RetirerContactAsync(m.EnvoyerAsync, Compte(m), LireNombre(Charge(m), 2)));
            yield return new RouteMessage(AjouterEnnemi, "bloquer un joueur (ennemi)",
                m => ServiceSocial.AjouterEnnemiAsync(m.EnvoyerAsync, Compte(m), LireCible(Charge(m), 1)));
            yield return new RouteMessage(RetirerEnnemi, "débloquer un joueur",
                m => ServiceSocial.RetirerEnnemiAsync(m.EnvoyerAsync, Compte(m), LireNombre(Charge(m), 1)));
            yield return new RouteMessage(Ignorer, "ignorer un joueur (session)",
                m => ServiceSocial.IgnorerAsync(m.EnvoyerAsync, Compte(m), LireCible(Charge(m), 1)));
            yield return new RouteMessage(NePlusIgnorer, "ne plus ignorer un joueur",
                m => ServiceSocial.NePlusIgnorerAsync(m.EnvoyerAsync, Compte(m), LireNombre(Charge(m), 1)));

            yield return new RouteMessage(PartagerStatut, "« masquer mon statut » de la fenêtre Amis (f2 = partager)",
                m => ServiceSocial.RecevoirStatutAsync(m.EnvoyerAsync, Compte(m), LireNombre(Charge(m), 2) != 0,
                                                       EnvoiDeConnexion(m.Session, DateTime.UtcNow, ReglagesStatut.Fenetre())));
            foreach (var option in OptionsSociales.Toutes)
            {
                yield return new RouteMessage(option.Demande, $"option « me prévenir » du jeu ({option.Genre})",
                    m => ServiceSocial.RecevoirOptionAsync(m.EnvoyerAsync, Compte(m), option,
                        LireNombre(Charge(m), option.Champ) != 0,
                        EnvoiDeConnexion(m.Session, DateTime.UtcNow, ReglagesStatut.Fenetre(), option.Demande)));
            }

            yield return new RouteMessage(RejoindreEnSpectateur, "rejoindre un ami en spectateur (refus dit au joueur)",
                m => ServiceSocial.RefuserSpectateurAsync(m.EnvoyerAsync, Compte(m)));

            yield return new RouteMessage(SuiviGroupe.Suivre, "suivre un membre du groupe",
                m => SuiviGroupe.SuivreAsync(m.Session, Charge(m)));
            yield return new RouteMessage(SuiviGroupe.NePlusSuivre, "ne plus suivre un membre du groupe",
                m => SuiviGroupe.NePlusSuivreAsync(m.Session, Charge(m)));
        }

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Social",
                "amis, contacts, ennemis, ignorés, avis de connexion et suivi dans le groupe (D1b-31)",
                Demarrer) { Apres = new[] { "Database" } };
        }

        private static int _branche;

        private static void Demarrer()
        {
            if (System.Threading.Interlocked.Exchange(ref _branche, 1) == 1) return;
            // L'accroche est publiée deux fois par entrée en jeu (constaté le 04/11 : deux « est en ligne ») :
            // une seule fois par session ici, oubliée à la sortie du monde (EtatModules).
            Accroches.EntreeDansLeMonde += s =>
            {
                NoterEntree(s, DateTime.UtcNow);
                if (!PremiereEntree(s)) return;
                EnFond("entrée", () => ServiceSocial.EntreeAsync(s));
            };
            Accroches.SortieDuMonde += s =>
            {
                long compte = s.AccountId;
                EnFond("sortie", async () =>
                {
                    await SuiviGroupe.ArreterAsync(s);
                    foreach (long suiveur in SuiviGroupe.Suiveurs(s.State.CharacterId))
                        if (SessionRegistry.FindByCharacter(suiveur) is { } lui) await SuiviGroupe.ArreterAsync(lui);
                    await ServiceSocial.SortieAsync(s, compte);
                });
            };
            SuiviGroupe.Demarrer();
            Console.WriteLine("[Social] Prêt : listes d'amis, d'ennemis et d'ignorés, avis de connexion, suivi dans le groupe.");
        }

        private sealed class DejaEntre { public int Fait; }

        /// <summary>Vrai la première fois pour cette session (jusqu'à sa sortie du monde).</summary>
        internal static bool PremiereEntree(GameSession s)
            => System.Threading.Interlocked.Exchange(ref EtatModules.De<DejaEntre>(s).Fait, 1) == 0;

        /// <summary>Le statut de la session (étape D1b-100) : quand elle est entrée, quelles options sont déjà passées.</summary>
        private sealed class StatutDeSession
        {
            public long EntreeTicks;
            public readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Recus = new();
        }

        /// <summary>Note l'heure d'entrée dans le monde (l'accroche est publiée deux fois : la première compte).</summary>
        internal static void NoterEntree(GameSession s, DateTime maintenant)
            => System.Threading.Interlocked.CompareExchange(ref EtatModules.De<StatutDeSession>(s).EntreeTicks, maintenant.Ticks, 0);

        /// <summary>
        /// Ce <c>kon</c> (ou cette option <paramref name="code"/>, étape D1b-133 : chacune son premier envoi) est-il
        /// l'envoi du jeu à la connexion (ses options de compte, étape D1b-100) ? Oui pour le
        /// premier de la session (oubliée à la sortie du monde) s'il arrive avant l'entrée ou dans la fenêtre qui la
        /// suit ; un clic dans la fenêtre Amis vient après (il faut l'ouvrir).
        /// </summary>
        internal static bool EnvoiDeConnexion(GameSession s, DateTime maintenant, TimeSpan fenetre, string code = PartagerStatut)
        {
            var etat = EtatModules.De<StatutDeSession>(s);
            if (!etat.Recus.TryAdd(code, 0)) return false;
            long entree = System.Threading.Interlocked.Read(ref etat.EntreeTicks);
            return entree == 0 || maintenant - new DateTime(entree, DateTimeKind.Utc) <= fenetre;
        }

        private static void EnFond(string quoi, Func<Task> travail)
            => _ = Task.Run(async () =>
            {
                try { await travail(); }
                catch (Exception ex) { Console.WriteLine($"[Social] {quoi} : {ex.Message}"); }
            });
    }
}
