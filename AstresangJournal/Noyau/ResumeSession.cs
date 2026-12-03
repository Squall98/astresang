using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AstresangJournal.Noyau
{
    /// <summary>
    /// Le résumé d'une session (cahier 11.3) : <c>session-AAAAMMJJ-HHMMSS.json</c> à côté de son
    /// journal, recopié dans <c>derniere-session.json</c>. Versions, durée de chaque étape du
    /// lancement, nombre d'erreurs par type, fin normale ou non.
    /// </summary>
    /// <remarks>
    /// Tant que le jeu tourne, <c>fin</c> vaut « en_cours » et <c>dernier_signe_de_vie</c> avance
    /// toutes les quelques secondes. Si le jeu plante ou est tué, le fichier reste « en_cours » :
    /// au lancement suivant, le mod le passe à « anormale » (<see cref="MarquerAnormale"/>). C'est
    /// ce que lira le launcher (étape 4 : fiche « Plantage », deux lancements ratés de suite).
    /// </remarks>
    public sealed class ResumeSession
    {
        public const int FormatVersion = 2; // 2 : « reseau » et « gels » (étape 2 du journal)
        public const string FinEnCours = "en_cours";
        public const string FinNormale = "normale";
        public const string FinAnormale = "anormale";

        public string Session;
        public DateTime DebutProcessus;
        public int Processus;
        public string VersionClient;
        public string VersionUnity;
        public string VersionMelonLoader;
        public string VersionMod;
        public string Langue;
        public string Resolution;
        public readonly List<string> Mods = new List<string>();
        /// <summary>Étapes dans l'ordre où elles arrivent : nom → secondes depuis le lancement du processus.</summary>
        public readonly List<KeyValuePair<string, double>> Etapes = new List<KeyValuePair<string, double>>();
        public readonly SortedDictionary<string, int> ErreursParNiveau = new SortedDictionary<string, int>(StringComparer.Ordinal);
        public readonly SortedDictionary<string, int> ErreursParCategorie = new SortedDictionary<string, int>(StringComparer.Ordinal);
        public string PremiereErreur;
        public long Carte;
        public bool EnJeu;
        public string Fin = FinEnCours;
        public string FinDetail;
        public DateTime DernierSigneDeVie;
        public DateTime FermetureDemandee;
        public long LignesPerdues;
        public long LignesSautees;
        /// <summary>Compteurs du réseau : connexions, connexions_ratees, deconnexions, echecs_authentification, requetes_http…</summary>
        public readonly SortedDictionary<string, long> Reseau = new SortedDictionary<string, long>(StringComparer.Ordinal);
        public int Gels;
        public int GelsPendantChargement;
        public double GelMaxS;

        public void Compter(string cle, long combien = 1)
        {
            Reseau.TryGetValue(cle, out long n);
            Reseau[cle] = n + combien;
        }

        public void NoterGel(double secondes, bool pendantChargement)
        {
            Gels++;
            if (pendantChargement) GelsPendantChargement++;
            if (secondes > GelMaxS) GelMaxS = Math.Round(secondes, 1);
        }

        public void NoterEtape(string nom, DateTime heure, bool garderDerniere)
        {
            double s = Math.Round((heure - DebutProcessus).TotalSeconds, 3);
            for (int i = 0; i < Etapes.Count; i++)
            {
                if (Etapes[i].Key != nom) continue;
                if (garderDerniere) Etapes[i] = new KeyValuePair<string, double>(nom, s);
                return; // la première heure compte, sauf demande contraire
            }
            Etapes.Add(new KeyValuePair<string, double>(nom, s));
        }

        public void CompterErreur(string niveau, string categorie, string texte, int combien = 1)
        {
            ErreursParNiveau.TryGetValue(niveau, out int n);
            ErreursParNiveau[niveau] = n + combien;
            ErreursParCategorie.TryGetValue(categorie, out int c);
            ErreursParCategorie[categorie] = c + combien;
            if (PremiereErreur == null && Niveaux.EstErreur(niveau)) PremiereErreur = texte;
        }

        public string EnJson()
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                w.WriteStartObject();
                w.WriteNumber("format", FormatVersion);
                w.WriteString("session", Session);
                w.WriteString("debut", Iso(DebutProcessus));
                w.WriteNumber("processus", Processus);
                w.WriteStartObject("versions");
                w.WriteString("client", VersionClient);
                w.WriteString("unity", VersionUnity);
                w.WriteString("melonloader", VersionMelonLoader);
                w.WriteString("journal", VersionMod);
                w.WriteEndObject();
                w.WriteStartArray("mods");
                foreach (string m in Mods) w.WriteStringValue(m);
                w.WriteEndArray();
                w.WriteString("langue", Langue);
                w.WriteString("resolution", Resolution);
                w.WriteStartObject("lancement");
                foreach (var e in Etapes) w.WriteNumber(e.Key, e.Value);
                w.WriteEndObject();
                w.WriteStartObject("erreurs");
                foreach (var e in ErreursParNiveau) w.WriteNumber(e.Key, e.Value);
                w.WriteEndObject();
                w.WriteStartObject("erreurs_par_categorie");
                foreach (var e in ErreursParCategorie) w.WriteNumber(e.Key, e.Value);
                w.WriteEndObject();
                w.WriteString("premiere_erreur", PremiereErreur);
                w.WriteBoolean("en_jeu", EnJeu);
                if (Carte > 0) w.WriteNumber("carte", Carte); else w.WriteNull("carte");
                w.WriteString("fin", Fin);
                w.WriteString("fin_detail", FinDetail);
                w.WriteString("dernier_signe_de_vie", Iso(DernierSigneDeVie));
                w.WriteString("fermeture_demandee", FermetureDemandee == default ? null : Iso(FermetureDemandee));
                if (FermetureDemandee != default)
                    w.WriteNumber("fermeture_s", Math.Round(Math.Max(0, (DernierSigneDeVie - FermetureDemandee).TotalSeconds), 3));
                w.WriteNumber("duree_s", Math.Round(Math.Max(0, (DernierSigneDeVie - DebutProcessus).TotalSeconds), 3));
                w.WriteNumber("lignes_perdues", LignesPerdues);
                w.WriteNumber("lignes_sautees", LignesSautees);
                w.WriteStartObject("reseau");
                foreach (var e in Reseau) w.WriteNumber(e.Key, e.Value);
                w.WriteEndObject();
                w.WriteStartObject("gels");
                w.WriteNumber("nombre", Gels);
                w.WriteNumber("pendant_chargement", GelsPendantChargement);
                w.WriteNumber("plus_long_s", GelMaxS);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static string Iso(DateTime t) =>
            t == default ? null : t.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture);

        /// <summary>Écrit le fichier d'un coup (fichier temporaire, puis remplacement).</summary>
        public static void EcrireFichier(string chemin, string contenu)
        {
            string tmp = chemin + ".tmp";
            File.WriteAllText(tmp, contenu, new UTF8Encoding(false));
            File.Move(tmp, chemin, true);
        }

        /// <summary>
        /// Si le résumé dit encore « en_cours », la session ne s'est pas fermée normalement : il passe
        /// à « anormale », avec l'heure du dernier signe de vie. Renvoie une phrase pour le journal de
        /// la nouvelle session, ou null si la session précédente s'était bien fermée (ou s'il n'y en a pas).
        /// </summary>
        public static string MarquerAnormale(string chemin)
        {
            if (!File.Exists(chemin)) return null;
            string texte = File.ReadAllText(chemin);
            using JsonDocument doc = JsonDocument.Parse(texte);
            JsonElement r = doc.RootElement;
            string fin = r.TryGetProperty("fin", out JsonElement f) ? f.GetString() : null;
            string session = r.TryGetProperty("session", out JsonElement s) ? s.GetString() : Path.GetFileNameWithoutExtension(chemin);
            if (fin != FinEnCours) return null;

            string vie = r.TryGetProperty("dernier_signe_de_vie", out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            bool fermeture = r.TryGetProperty("fermeture_demandee", out JsonElement q) && q.ValueKind == JsonValueKind.String;
            string detail = fermeture
                ? "figé pendant la fermeture : le jeu a été arrêté de force après la demande de fermeture"
                : "arrêt sans fermeture normale (plantage, arrêt forcé ou PC éteint)";
            detail += vie != null ? $" ; dernier signe de vie à {vie.Substring(Math.Max(0, vie.IndexOf('T') + 1))}" : "";

            // Réécrit le JSON en ne changeant que « fin » et « fin_detail ».
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                w.WriteStartObject();
                foreach (JsonProperty p in r.EnumerateObject())
                {
                    if (p.Name == "fin") w.WriteString("fin", FinAnormale);
                    else if (p.Name == "fin_detail") w.WriteString("fin_detail", detail);
                    else p.WriteTo(w);
                }
                w.WriteEndObject();
            }
            EcrireFichier(chemin, Encoding.UTF8.GetString(ms.ToArray()));
            return $"la session précédente ({session}) ne s'est pas fermée normalement : {detail}";
        }
    }
}
