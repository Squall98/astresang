using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Mondes
{
    /// <summary>
    /// Les réglages des deux mondes (étape D1b-04) : le monde de test se montre ou non, où il est, et
    /// l'état de chaque monde (ouvert, maintenance, fermé) [S9.7, S9.6, S8.6, cahier 4.5].
    /// </summary>
    internal sealed class ReglagesMondes : IDeclareReglages
    {
        public const string Module = "Mondes";
        public const string TestActif = "mondes.test.actif";
        public const string TestHote = "mondes.test.hote";
        public const string TestPort = "mondes.test.port";
        public const string EtatOfficiel = "mondes.officiel.etat";
        public const string EtatTest = "mondes.test.etat";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(TestActif, Module,
                "Montrer le monde de test (« bêta test ») dans la liste des serveurs, au staff et aux bêta-testeurs seulement. " +
                "Il tourne à part (outils\\mondes\\monde-test.py) ; coupé, personne ne le voit.", false);
            yield return Reglage.Texte(TestHote, Module,
                "Adresse du monde de test, que le jeu rejoint après le choix du serveur (sur une autre machine : son adresse).", "127.0.0.1");
            yield return Reglage.Nombre(TestPort, Module,
                "Port de jeu du monde de test (celui de l'officiel + 50 au départ).", 5605, 1, 65535);
            yield return Reglage.UnParmi(EtatOfficiel, Module,
                "État du monde officiel : ouvert ; maintenance (le staff seul entre, les joueurs voient la carte grisée) ; fermé (personne).",
                Mondes.Ouvert, Mondes.Ouvert, Mondes.Maintenance, Mondes.Ferme);
            yield return Reglage.UnParmi(EtatTest, Module,
                "État du monde de test : ouvert ; maintenance (le staff seul entre) ; fermé (personne).",
                Mondes.Ouvert, Mondes.Ouvert, Mondes.Maintenance, Mondes.Ferme);
        }
    }

    /// <summary>
    /// Deux mondes, test et officiel (étape D1b-04) [S9.7, S9.6, S8.6].
    ///
    /// Le monde de test est un second processus du même serveur (même dossier, son propre fichier
    /// d'instance : ports décalés, bases dans <c>bases\monde-test</c>, auth.db de l'officiel). Le jeu
    /// se connecte toujours au serveur de connexion de l'officiel, qui envoie la liste : le monde de
    /// test n'y est que pour le staff et les bêta-testeurs. Au choix du monde de test, l'officiel
    /// donne un ticket à usage unique déposé dans auth.db (<see cref="TicketsPartages"/>) et l'adresse
    /// du monde de test ; le monde de test reprend ce ticket.
    /// </summary>
    public static class Mondes
    {
        public const string Ouvert = "ouvert";
        public const string Maintenance = "maintenance";
        public const string Ferme = "ferme";

        /// <summary>
        /// L'état tel que le jeu le lit dans la liste (champ 2 de chaque serveur, énumération 0-2 du
        /// client) : 0 en ligne, 1 maintenance, 2 hors ligne. Vu en jeu (D1b-04) : 1 et 2 grisent la carte.
        /// </summary>
        public const int CodeOuvert = 0, CodeMaintenance = 1, CodeFerme = 2;

        /// <summary>Le numéro du monde officiel : le serveur de la base (290, l'ancien Tal Kasha).</summary>
        public static int IdOfficiel => DatabaseManager.DefaultServerId;

        /// <summary>Le numéro du monde de test dans la liste (réglage de l'identité, 291 = l'ancien Imagiro).</summary>
        public static int IdTest
        {
            get
            {
                try { return (int)ReglagesServeur.Entier("identite.beta.id"); }
                catch { return 291; }
            }
        }

        /// <summary>Vrai dans le processus du monde de test.</summary>
        public static bool EstMondeTest => Instancia.Actual.EsMondeTest;

        /// <summary>Le monde que sert CE processus.</summary>
        public static int IdDeCeMonde => EstMondeTest ? IdTest : IdOfficiel;

        public static bool TestActif => Booleen(ReglagesMondes.TestActif, false);

        /// <summary>Pour les tests : (staff, bêta-testeur) d'un compte, sans la base des rôles.</summary>
        internal static Func<long, (bool Staff, bool Beta)>? DroitsEssai;

        /// <summary>Le staff (un rang) et les bêta-testeurs voient le monde de test [S8.6, 2.5].</summary>
        public static bool VoitLeTest(long compte)
        {
            if (compte <= 0) return false;
            if (DroitsEssai is { } essai) { var d = essai(compte); return d.Staff || d.Beta; }
            try { return Autorisations.Rang(compte) > 0 || Autorisations.ListeBlanche(compte); }
            catch (Exception ex)
            {
                Console.WriteLine($"[Mondes] Droits du compte {compte} illisibles ({ex.Message}) : monde de test caché.");
                return false;
            }
        }

        /// <summary>Le staff seul : il entre dans un monde en maintenance.</summary>
        public static bool EstStaff(long compte)
        {
            if (compte <= 0) return false;
            if (DroitsEssai is { } essai) return essai(compte).Staff;
            try
            {
                // Un rôle hors staff (Bêta-testeur) a un rang aussi : il ne compte pas comme staff ici.
                if (Autorisations.EstFondateur(compte)) return true;
                if (Autorisations.Magasin != null) return Autorisations.RoleDe(compte) is { HorsStaff: false };
                return Autorisations.Rang(compte) > 0;
            }
            catch { return false; }
        }

        /// <summary>« ouvert », « maintenance » ou « ferme » pour ce monde.</summary>
        public static string Etat(int serveur)
        {
            string cle = serveur == IdTest ? ReglagesMondes.EtatTest : ReglagesMondes.EtatOfficiel;
            string v = Valeur(cle, Ouvert).Trim().ToLowerInvariant();
            return v is Maintenance or Ferme ? v : Ouvert;
        }

        /// <summary>
        /// La liste que voit ce compte : celle de la base, sans le monde de test, puis le monde de test
        /// s'il est allumé et que le compte le voit.
        /// </summary>
        public static List<DatabaseManager.DbServer> Liste(long compte, IEnumerable<DatabaseManager.DbServer> deLaBase)
        {
            int test = IdTest;
            var liste = deLaBase.Where(s => s.Id != test).ToList();
            if (TestActif && VoitLeTest(compte))
            {
                liste.Add(new DatabaseManager.DbServer
                {
                    Id = test,
                    Name = "Monde de test",
                    Type = liste.FirstOrDefault()?.Type ?? 1,
                    Status = DatabaseManager.ServerStatusOnline,
                    Joinable = true,
                    IsDefault = false,
                });
            }
            return liste;
        }

        /// <summary>
        /// L'état que voit ce compte : un monde en maintenance reste ouvert pour le staff, qui doit
        /// pouvoir y entrer ; fermé, il est grisé pour tous.
        /// </summary>
        public static int EtatAffiche(long compte, int serveur)
        {
            return Etat(serveur) switch
            {
                Ferme => CodeFerme,
                Maintenance => EstStaff(compte) ? CodeOuvert : CodeMaintenance,
                _ => CodeOuvert,
            };
        }

        /// <summary>Pourquoi ce compte ne peut pas entrer dans ce monde, ou null s'il peut.</summary>
        public static string? Refus(long compte, int serveur)
        {
            if (serveur == IdTest)
            {
                if (!TestActif) return "le monde de test est coupé (réglage mondes.test.actif)";
                if (!VoitLeTest(compte)) return "le monde de test est réservé au staff et aux bêta-testeurs";
            }
            else if (!DatabaseManager.IsServerJoinable(serveur))
            {
                return "ce serveur n'accepte personne";
            }

            return Etat(serveur) switch
            {
                Ferme => "ce monde est fermé",
                Maintenance when !EstStaff(compte) => "ce monde est en maintenance (staff seulement)",
                _ => null,
            };
        }

        /// <summary>Vrai quand ce monde tourne dans un autre processus : son ticket passe par auth.db.</summary>
        public static bool EstAilleurs(int serveur) => serveur != IdDeCeMonde && serveur == IdTest;

        /// <summary>
        /// « Changer de serveur » depuis le monde de test : le jeu revient au serveur de connexion de
        /// l'officiel avec l'id de session donné ici, que l'officiel ne connaît pas. Il passe par auth.db.
        /// Sur l'officiel, rien à faire : c'est le même processus.
        /// </summary>
        public static void RetourALaListe(long compte, string idSession)
        {
            if (EstMondeTest && compte > 0) TicketsPartages.DeposerRetour(compte, idSession);
        }

        /// <summary>
        /// Sur l'officiel : le compte d'un id de session donné par le monde de test au retour à la liste,
        /// ou 0. Le monde de test ne lit jamais cette porte (le jeu ne s'y reconnecte pas pour la liste).
        /// </summary>
        public static long CompteDuRetour(string? idSession)
            => EstMondeTest ? 0 : TicketsPartages.PrendreRetour(idSession);

        /// <summary>Où le jeu doit se reconnecter après avoir choisi ce monde.</summary>
        public static (string Hote, int Port) Adresse(int serveur)
        {
            if (EstAilleurs(serveur))
            {
                string hote = Valeur(ReglagesMondes.TestHote, "127.0.0.1").Trim();
                long port = Entier(ReglagesMondes.TestPort, 5605);
                return (hote.Length == 0 ? "127.0.0.1" : hote, (int)port);
            }
            return ("127.0.0.1", Program.gamePort);
        }

        /// <summary>Le port de jeu du monde de test (lu au démarrage par le terminal TLS : un changement attend le redémarrage).</summary>
        public static int PortDuTest => (int)Entier(ReglagesMondes.TestPort, 5605);

        private static string Valeur(string cle, string defaut)
        {
            try { return ReglagesServeur.Valeur(cle) ?? defaut; } catch { return defaut; }
        }

        private static bool Booleen(string cle, bool defaut)
        {
            try { return ReglagesServeur.Booleen(cle); } catch { return defaut; }
        }

        private static long Entier(string cle, long defaut)
        {
            try { return ReglagesServeur.Entier(cle); } catch { return defaut; }
        }
    }
}
