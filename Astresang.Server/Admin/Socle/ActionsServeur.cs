using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Socle
{
    /// <summary>Ce que le vrai serveur sait des comptes : la session et le rôle viennent de la base, à chaque requête.</summary>
    internal sealed class ComptesServeur : IComptesAdmin
    {
        public long Resoudre(string? jeton) => Comptes.ServiceComptes.Actuel?.CompteDuPanel(jeton) ?? 0;
        public int Role(long compte) => DatabaseManager.GetAccountRole(compte);
        public string Nom(long compte) => DatabaseManager.GetAccountById(compte)?.Nickname ?? $"compte {compte}";
        public bool EstFondateur(long compte) => Admin.Droits.Autorisations.EstFondateur(compte);
        public bool A(long compte, string droit) => Admin.Droits.Autorisations.A(compte, droit);
        public IReadOnlyList<string> Droits(long compte) => Admin.Droits.Autorisations.De(compte);
        public string NomRole(long compte) => Admin.Droits.Autorisations.NomRole(compte);
        public int Rang(long compte) => Admin.Droits.Autorisations.Rang(compte);
        public bool PeutAgirSur(long acteur, long cible) => Admin.Droits.Autorisations.PeutAgirSur(acteur, cible);
        public bool SansValidation(long compte) => Admin.Droits.Autorisations.SansValidation(compte);
        public bool Lies(long a, long b) => Comptes.ServiceComptes.Actuel?.Magasin.ComptesLies(a, b) ?? false;
        public long CompteDuPersonnage(long personnage)
            => SessionRegistry.InWorld().FirstOrDefault(s => s.CharacterId == personnage)?.AccountId ?? 0;
        public long CompteDuLogin(string login) => Comptes.ServiceComptes.Actuel?.Magasin.ParLogin(login ?? "")?.Id ?? 0;
        public int MinutesInactivite => (int)ReglagesServeur.Entier(Comptes.ReglagesComptes.SessionPanelMinutes);
    }

    /// <summary>Les gestes de l'API, sur le vrai serveur.</summary>
    internal sealed class ActionsServeur : IActionsServeur
    {
        private static readonly TimeSpan PlazoDelTurno = TimeSpan.FromSeconds(5);
        private static readonly DateTime DemarreLe = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();

        public object Etat()
        {
            var plan = PlanificateurRedemarrage.Serveur;
            return new
            {
                enLigne = ZaapServer.IsRunning && GameServerProxy.IsRunning,
                enJeu = SessionRegistry.InWorld().Count,
                connectes = SessionRegistry.ConnectedCount,
                capacite = Contract.ClientesEnTotal,
                version = Astresang.Server.Network.VersionDuJeu.Annoncee, // D1b-224 (L2) : le client installé, plus la constante
                profil = ReglagesServeur.Actuel.Profil.ToString(),
                demarreLe = DemarreLe,
                redemarrageDans = plan?.Reste?.TotalSeconds,
                redemarrageMotif = plan?.Reste != null ? plan.Motif : null,
            };
        }

        public object Joueurs() => new
        {
            joueurs = SessionRegistry.InWorld().Select(s => new
            {
                id = s.CharacterId,
                nom = s.State.CharacterName,
                compte = s.AccountId,
                test = DatabaseManager.IsTestAccount(s.AccountId),
                niveau = s.State.CharacterLevel,
                carte = s.MapId,
                enCombat = s.State.IsInFight,
            }).ToList(),
        };

        public object Chiffres() => new
        {
            comptes = DatabaseManager.CompterLignes("Accounts"),
            personnages = DatabaseManager.CompterLignes("Characters", enWorld: true),
        };

        public Task<int> AnnoncerAsync(string texte) => AnnonceJoueurs.ATousAsync(_ => texte);

        public async Task<ResultatGeste> ExpulserAsync(long personnage, string motif)
        {
            var sessions = GameNodeProxy.SesionesVivas.Values.Where(s => s.CharacterId == personnage).ToList();
            if (sessions.Count == 0)
                return new ResultatGeste(false, "personnage-deconnecte", "Ce personnage n'est pas connecté.");

            string nom = sessions[0].State.CharacterName;
            foreach (var session in sessions)
            {
                // Lui dire pourquoi avant de couper ; s'il ne lit plus, on coupe quand même.
                try
                {
                    await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(
                        TextesAdmin.Expulsion(session.State.Language, motif)))).WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[API admin] Pas pu prévenir {session.Id} : {ex.Message}");
                }
            }

            await Task.Delay(300);
            foreach (var session in sessions)
            {
                try { session.Stream?.Socket?.Close(); } catch (Exception) { }
                try { session.Stream?.Close(); } catch (Exception) { }
            }
            Console.WriteLine($"[API admin] {nom} (personnage {personnage}) expulsé.");
            return new ResultatGeste(true, Corps: new { bien = true, personnage, nom });
        }

        public async Task<ResultatGeste> SauvegarderAsync()
        {
            // Avec le tour de chaque session, et jamais en plein combat : le même passage que les
            // micro-sauvegardes (étape D1b-03).
            var passage = await Managers.MicroSauvegardes.SauvegarderLesConnectesAsync(PlazoDelTurno);
            int sauves = passage.Sauves, enCombat = passage.EnCombat, occupes = passage.Occupes;

            var bases = new[] { Paths.AuthDb, Paths.WorldDb, Paths.CombatsDb, Paths.JournalStaffDb, Paths.JournauxDb,
                                Path.Combine(Paths.DatabaseDir, "reglages.db") }.Where(File.Exists).ToList();
            string dossier = Path.Combine(Paths.DatabaseBackupsDir, "panel");
            int garder = (int)ReglagesServeur.Entier(ReglagesApiAdmin.SauvegardesGardees);

            // La copie se fait par l'API de sauvegarde de SQLite : sûre serveur allumé, et vérifiée.
            var r = await Task.Run(() => DatabaseBackups.Create(bases, dossier, garder));
            Console.WriteLine($"[API admin] Sauvegarde : {sauves} personnage(s), {r.Files.Count} base(s) dans {r.Directory}.");
            return new ResultatGeste(true, Corps: new
            {
                bien = true,
                personnages = sauves,
                enCombat,
                occupes,
                bases = r.Files.Select(Path.GetFileName).ToList(),
                dossier = Path.GetFileName(r.Directory),
            });
        }

        public object Reglages()
        {
            var s = ReglagesServeur.Actuel;
            return new
            {
                profil = s.Profil.ToString(),
                enAttente = s.EnAttenteDeRedemarrage().Select(r => r.Cle).ToList(),
                reglages = s.Catalogue.OrderBy(r => r.Module, StringComparer.Ordinal).ThenBy(r => r.Cle, StringComparer.Ordinal)
                    .Select(r => new
                    {
                        cle = r.Cle,
                        module = r.Module,
                        libelle = r.Libelle,
                        type = r.Type.ToString(),
                        valeur = s.Valeur(r.Cle),
                        enregistree = s.ValeurEnregistree(r.Cle),
                        defaut = r.Defaut,
                        change = s.EstChange(r.Cle),
                        auRedemarrage = r.PriseEffet == PriseEffet.AuRedemarrage,
                        branche = r.Branche,
                        choix = r.Choix,
                    }).ToList(),
            };
        }

        public ResultatChangement ChangerReglage(string cle, string? valeur, string qui, string motif)
            => ReglagesServeur.Actuel.Changer(cle, valeur, qui, motif);

        public async Task<ResultatGeste> RedemarrerAsync(int minutes, string qui, string motif)
        {
            var plan = PlanificateurRedemarrage.Serveur;
            if (plan == null) return new ResultatGeste(false, "indisponible", "Le serveur n'a pas fini de démarrer.");
            if (!await plan.PlanifierAsync(TimeSpan.FromMinutes(minutes), qui, motif))
                return new ResultatGeste(false, "occupe", "Le redémarrage est déjà en cours.");
            return new ResultatGeste(true, Corps: new { bien = true, dansMinutes = minutes, prevu = plan.PrevuUtc });
        }

        public async Task<ResultatGeste> AnnulerRedemarrageAsync(string qui)
        {
            var plan = PlanificateurRedemarrage.Serveur;
            if (plan == null) return new ResultatGeste(false, "indisponible", "Le serveur n'a pas fini de démarrer.");
            return await plan.AnnulerAsync(qui)
                ? new ResultatGeste(true)
                : new ResultatGeste(false, "occupe", "Aucun redémarrage à annuler.");
        }

        public ReponseAdmin Registre(string corps) => Convertir(ControlApi.Registro(corps));
        public ReponseAdmin Arreter(long compte) => Convertir(ControlApi.Apagar(compte));
        public ReponseAdmin ChangerRole(string corps, long compte) => Convertir(ControlApi.CambiarRol(corps, compte));
        public ReponseAdmin ModifierPersonnage(string corps, long compte)
            => Convertir(ControlApi.AdministrarPersonaje(corps, compte, JournalStaff.OriginePanel));

        /// <summary>Les erreurs du canal du launcher sont { error } ; celles de l'API, { code, message }.</summary>
        private static ReponseAdmin Convertir(ControlApi.Respuesta r)
        {
            if (r.Codigo < 400) return new ReponseAdmin(r.Codigo, r.Json);
            string motif = ApiAdmin.Texte(r.Json, "error");
            return ReponseAdmin.Erreur(r.Codigo, motif, motif);
        }
    }
}
