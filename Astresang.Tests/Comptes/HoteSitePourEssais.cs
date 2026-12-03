using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Astresang.Server.Admin;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// Le vrai code des comptes (ServiceComptes, RoutesSite, ApiAdmin, EcouteurAdmin) servi sur 127.0.0.1, sans le
    /// serveur de jeu ni sa fenêtre, pour jouer le site devant lui (étape DP-37 : parcours du site de bout en bout).
    /// <para>
    /// Sans la variable <c>ASTRESANG_HOTE_SITE_PORT</c>, le test ne fait rien. Avec elle, il écoute ce port jusqu'à
    /// ce que le fichier d'arrêt (la base + « .arreter ») existe ou que <c>ASTRESANG_HOTE_SITE_MINUTES</c> (20) soit
    /// passé. Base : <c>ASTRESANG_HOTE_SITE_BASE</c>, une COPIE d'auth.db sous un autre nom (un fichier « auth.db » est
    /// refusé), sinon une base neuve. Aucun email ne
    /// part : la boîte de test les garde dans la base. Clé de service : <c>ASTRESANG_HOTE_SITE_CLE</c>, une clé
    /// d'essai (pas un secret). Adresse des liens des emails : <c>ASTRESANG_HOTE_SITE_ADRESSE</c>.
    /// Emails par heure : <c>ASTRESANG_HOTE_SITE_EMAILS_HEURE</c> (sinon la valeur du serveur).
    /// </para>
    /// </summary>
    public sealed class HoteSitePourEssais
    {
        private static string? Lire(string nom) => Environment.GetEnvironmentVariable(nom) is { Length: > 0 } v ? v : null;

        [Fact]
        public void Servir_le_vrai_code_des_comptes_au_site_si_on_le_demande()
        {
            if (!int.TryParse(Lire("ASTRESANG_HOTE_SITE_PORT"), out int port)) return;
            string cle = Lire("ASTRESANG_HOTE_SITE_CLE") ?? "cle-d-essai-du-parcours";
            int minutes = int.TryParse(Lire("ASTRESANG_HOTE_SITE_MINUTES"), out int m) ? m : 20;
            string fichier = Lire("ASTRESANG_HOTE_SITE_BASE") ?? Path.Combine(Path.GetTempPath(), $"hote-site-{Guid.NewGuid():N}.db");
            // Jamais la vraie base : une copie porte un autre nom (ex. auth-parcours.db, par l'API de sauvegarde de SQLite).
            if (Path.GetFileName(fichier).Equals("auth.db", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Jamais une base nommée auth.db : donnez une copie, sous un autre nom.");
            string arret = fichier + ".arreter";
            string pret = fichier + ".pret";
            File.Delete(arret);

            Astresang.Tests.Securite.PoivreDeTest.Poser();
            string conexion = $"Data Source={fichier.Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(conexion))
            {
                c.Open();
                using var creer = c.CreateCommand();
                creer.CommandText = @"CREATE TABLE IF NOT EXISTS Accounts (Id INTEGER PRIMARY KEY AUTOINCREMENT, Login TEXT NOT NULL UNIQUE, Password TEXT NOT NULL,
                    Nickname TEXT NOT NULL, GameToken TEXT, Role INTEGER NOT NULL DEFAULT 1, LauncherToken TEXT, SubscriptionEnd TEXT, CompteTest INTEGER NOT NULL DEFAULT 0);";
                creer.ExecuteNonQuery();
                MigrationsComptes.Appliquer(c);
            }

            var regles = new ReglesComptes
            {
                AdresseSite = Lire("ASTRESANG_HOTE_SITE_ADRESSE") ?? "https://127.0.0.1:8891",
                EmailsParHeure = int.TryParse(Lire("ASTRESANG_HOTE_SITE_EMAILS_HEURE"), out int e) ? e : new ReglesComptes().EmailsParHeure,
            };
            var magasin = new MagasinComptes(conexion);
            var service = new ServiceComptes(magasin, new Restrictions(conexion), RandomNumberGenerator.GetBytes(32), new BoiteDeTest(magasin),
                () => regles, alerteStaff: a => Console.WriteLine("[Hôte du site] Alerte du staff (rien n'est envoyé) : " + a));
            var api = new ApiAdmin(() => cle, new Astresang.Tests.Admin.ComptesFaux(), new Astresang.Tests.Admin.ActionsFausses(), () => service);
            var ecoute = new EcouteurAdmin(port, api);
            ecoute.Demarrer();
            try
            {
                File.WriteAllText(pret, $"http://127.0.0.1:{port}/admin/v1/");
                var fin = DateTime.UtcNow.AddMinutes(minutes);
                while (DateTime.UtcNow < fin && !File.Exists(arret))
                    Thread.Sleep(500);
            }
            finally
            {
                ecoute.Arreter();
                File.Delete(pret);
            }
        }
    }
}
