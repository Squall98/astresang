using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using MelonLoader;

namespace AstresangFix.Astresang.Identite
{
    /// <summary>
    /// Astresang (étape D1a-21) : l'identité du serveur, lue au démarrage du jeu sur le HAAPI de
    /// son serveur (<c>/astresang/identite.json</c>) [S3.8, S6.6, VJ.8].
    /// </summary>
    /// <remarks>
    /// Le serveur est la seule source : titre et icône de la fenêtre (<see cref="Fenetre"/>), noms,
    /// descriptions, illustrations et infobulles de la liste des serveurs (<see cref="ListeServeurs"/>),
    /// monnaie et marchands (<see cref="Monnaie"/>), astuces de chargement (<see cref="Astuces"/>).
    /// Rien n'est en dur dans le mod : on change un nom dans les réglages du serveur, on relance
    /// le jeu, c'est fait (sans recompiler). Serveur muet : le jeu garde ses textes à lui.
    ///
    /// Journal : « [Astresang] Identité : … ».
    /// </remarks>
    internal static class Identite
    {
        internal sealed class Serveur
        {
            public int Id;
            public string Role = "", Nom = "", Description = "", Illustration;
        }

        internal static string Titre;
        internal static string CheminIcone;
        internal static readonly List<Serveur> Serveurs = new List<Serveur>();
        internal static readonly Dictionary<int, string> Etats = new Dictionary<int, string>();
        internal static readonly List<string> AstucesServies = new List<string>();

        /// <summary>Vrai une fois l'identité reçue du serveur.</summary>
        internal static bool Recue { get; private set; }

        public static void Charger(MelonLogger.Instance log)
        {
            string url = Ports.HaapiUrl + "/astresang/identite.json";
            string json = null;
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) })
            {
                for (int essai = 1; essai <= 3 && json == null; essai++)
                {
                    try { json = http.GetStringAsync(url).GetAwaiter().GetResult(); }
                    catch (Exception ex)
                    {
                        if (essai == 3) log.Warning($"Identité : pas de réponse du serveur ({ex.Message}) ; le jeu garde ses propres textes.");
                        else System.Threading.Thread.Sleep(500);
                    }
                }
                if (json == null) return;

                try { Lire(json); }
                catch (Exception ex)
                {
                    log.Warning($"Identité illisible : {ex.Message}");
                    return;
                }
                Recue = true;
                Fenetre.TelechargerIcone(http, log);
            }

            Monnaie.Appliquer(log);
            ListeServeurs.Preparer();
            log.Msg($"Identité : fenêtre « {Titre} », {Serveurs.Count} serveur(s) " +
                    $"({string.Join(", ", Serveurs.ConvertAll(s => s.Id + " « " + s.Nom + " »"))}), " +
                    $"monnaie {(Monnaie.Active ? "allumée « " + Monnaie.Nom + " »" : "coupée")}, " +
                    $"{Monnaie.NombreDeMarchands} marchand(s), {AstucesServies.Count} astuce(s).");
        }

        private static void Lire(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var racine = doc.RootElement;

            var fenetre = racine.GetProperty("fenetre");
            Titre = Texte(fenetre, "titre");
            CheminIcone = Texte(fenetre, "icone");

            Serveurs.Clear();
            foreach (var s in racine.GetProperty("serveurs").EnumerateArray())
            {
                Serveurs.Add(new Serveur
                {
                    Id = s.GetProperty("id").GetInt32(),
                    Role = Texte(s, "role") ?? "",
                    Nom = Texte(s, "nom") ?? "",
                    Description = Texte(s, "description") ?? "",
                    Illustration = Texte(s, "illustration"),
                });
            }

            Etats.Clear();
            if (racine.TryGetProperty("etats", out var etats))
                foreach (var e in etats.EnumerateObject())
                    if (int.TryParse(e.Name, out int n) && e.Value.ValueKind == JsonValueKind.String && e.Value.GetString().Length > 0)
                        Etats[n] = e.Value.GetString();

            Monnaie.Lire(racine.GetProperty("monnaie"), racine.GetProperty("marchands"));

            AstucesServies.Clear();
            foreach (var a in racine.GetProperty("astuces").EnumerateArray())
                if (a.ValueKind == JsonValueKind.String && a.GetString().Length > 0) AstucesServies.Add(a.GetString());
        }

        internal static string Texte(JsonElement objet, string nom)
            => objet.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        /// <summary>À chaque image (OnUpdate) : ce qui attend que la fenêtre ou les données du client existent.</summary>
        public static void ChaqueImage()
        {
            if (!Recue) return;
            Fenetre.TryApply();
            ListeServeurs.TryApply();
        }
    }
}
