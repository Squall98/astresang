using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.JournalDuStaff;

namespace Astresang.Server.Admin.Socle
{
    /// <summary>
    /// Les routes de la fiche du compte (étape DP-11), sous <c>/admin/v1/comptes</c> :
    /// <list type="bullet">
    /// <item><c>GET comptes?q=&amp;filtre=&amp;n=&amp;avant=</c> : la liste et la recherche (comptes.consulter) ;</item>
    /// <item><c>GET comptes/{id}</c> : la fiche, avec les notes, les personnages et la suppression (comptes.consulter) ;</item>
    /// <item><c>POST comptes/cases</c> : une case sur plusieurs comptes d'un coup [S1.16] (le droit de la case) ;</item>
    /// <item><c>POST comptes/{id}/cases</c> : une case, avec le droit qui lui va ;</item>
    /// <item><c>POST comptes/{id}/notes</c> : une note du staff (comptes.modifier) ;</item>
    /// <item><c>POST comptes/{id}/email</c> : l'adresse changée, les deux adresses prévenues (comptes.securite) ;</item>
    /// <item><c>POST comptes/{id}/suppression</c> et <c>…/suppression/annuler</c> : la suppression à 30 jours (comptes.supprimer).</item>
    /// </list>
    /// Les autres routes des comptes restent dans <see cref="ApiAdmin"/>.
    /// </summary>
    public sealed partial class ApiAdmin
    {
        /// <summary>Le droit de chaque case : celui de la matrice validée (« exceptions.* »), sinon gérer les comptes.</summary>
        internal static string DroitDeLaCase(string nom) => nom switch
        {
            "multicompte" => "exceptions.multicompte",
            "vpn" => "exceptions.vpn",
            "code_chaque_ip" => "exceptions.code_ip",
            "exception_email" => "exceptions.email",
            _ => DroitsStaff.ComptesModifier,
        };

        /// <summary>Ces cases se justifient : le motif est noté au journal [S1.16, S1.17].</summary>
        private static bool MotifObligatoire(string nom) => nom is "multicompte" or "vpn";

        public const int TopeMasse = 200;

        private static FichesComptes Fiches(Comptes.ServiceComptes s) => FichesComptes.Actuel ?? FichesComptes.Depuis(s);

        /// <summary>La route si elle est à la fiche du compte, sinon null : <see cref="ComptesAsync"/> continue.</summary>
        private async Task<ReponseAdmin?> FichesAsync(DemandeAdmin d, string[] m, string methode, Comptes.ServiceComptes s)
        {
            if (m[0] != "comptes") return null;
            var fiches = Fiches(s);

            if (m.Length == 1)
            {
                if (methode != "GET") return MauvaiseMethode();
                return Lecture(d, DroitsStaff.ComptesConsulter, _ => ReponseAdmin.Bien(fiches.Liste(
                    TexteRequete(d.Requete, "q"), TexteRequete(d.Requete, "filtre"),
                    (int)Math.Clamp(Requete(d.Requete, "n") ?? 50, 1, 500), Requete(d.Requete, "avant") ?? 0)));
            }

            if (m.Length == 2 && m[1] == "cases")
                return methode != "POST" ? MauvaiseMethode() : await CasesEnMasseAsync(d, s, fiches);

            if (!long.TryParse(m[1], out long compte) || compte <= 0) return null;
            string cible = compte.ToString();
            string motif = Texte(d.Corps, "motif").Trim();
            if (motif.Length > 300) motif = motif[..300];

            if (m.Length == 2 && methode == "GET")
                return Lecture(d, DroitsStaff.ComptesConsulter, _ => s.Existe(compte)
                    ? ReponseAdmin.Bien(Fusionner(s.Fiche(compte), fiches.Complement(compte)))
                    : ReponseAdmin.Erreur(404, "compte", "Ce compte n'existe pas."));
            if (m.Length < 3) return null;
            if (methode != "POST") return MauvaiseMethode();

            switch (m[2])
            {
                case "cases" when m.Length == 3:
                {
                    string nom = Texte(d.Corps, "case");
                    bool valeur = Booleen(d.Corps, "valeur");
                    if (valeur && MotifObligatoire(nom) && motif.Length == 0)
                        return ReponseAdmin.Erreur(400, "motif", "Le motif est obligatoire pour cette exception.");
                    return await GesteAsync(d, DroitDeLaCase(nom), "compte.case", cible, new { nom, valeur, motif }, (_, _) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(s.ChangerCase(compte, nom, valeur))), compteCible: compte);
                }
                case "notes" when m.Length == 3:
                {
                    string texte = Texte(d.Corps, "texte");
                    // Le texte de la note reste dans la base des comptes : le journal du staff n'en garde que la longueur.
                    return await GesteAsync(d, DroitsStaff.ComptesModifier, "compte.note", cible, new { longueur = texte.Trim().Length },
                        (staff, nomStaff) => Task.FromResult(Comptes.RoutesSite.Rendre(fiches.AjouterNote(compte, staff, nomStaff, texte))),
                        compteCible: compte);
                }
                case "email" when m.Length == 3:
                {
                    string email = Texte(d.Corps, "email").Trim();
                    if (motif.Length == 0)
                        return ReponseAdmin.Erreur(400, "motif", "Le motif est obligatoire : comment le propriétaire a été vérifié.");
                    return await GesteAsync(d, DroitsStaff.ComptesSecurite, "compte.email", cible, new { motif }, (staff, nomStaff) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(fiches.ChangerEmail(compte, email, $"{nomStaff} (compte {staff})"))),
                        compteCible: compte);
                }
                case "suppression" when m.Length == 3:
                    return await GesteAsync(d, "comptes.supprimer", "compte.suppression", cible, new { motif }, (staff, nomStaff) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(fiches.DemanderSuppression(compte, motif, $"{nomStaff} (compte {staff})"))),
                        compteCible: compte);
                case "suppression" when m.Length == 4 && m[3] == "annuler":
                    // Revenir en arrière ne détruit rien : pas de deuxième membre du staff.
                    return await GesteAsync(d, "comptes.supprimer", "compte.suppression.annulee", cible, new { motif }, (staff, nomStaff) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(fiches.AnnulerSuppression(compte, $"{nomStaff} (compte {staff})"))),
                        compteCible: compte, sansDeuxieme: true);
                default:
                    return null;
            }
        }

        /// <summary>
        /// Une case sur plusieurs comptes [S1.16, S1.17] : un seul geste au journal (avec la liste), le rang
        /// vérifié compte par compte ; ceux qu'on ne peut pas toucher sont rendus à part, sans rien bloquer.
        /// </summary>
        private Task<ReponseAdmin> CasesEnMasseAsync(DemandeAdmin d, Comptes.ServiceComptes s, FichesComptes fiches)
        {
            string nom = Texte(d.Corps, "case");
            bool valeur = Booleen(d.Corps, "valeur");
            string motif = Texte(d.Corps, "motif").Trim();
            if (motif.Length > 300) motif = motif[..300];
            var demandes = Nombres(d.Corps, "comptes").Where(x => x > 0).Distinct().ToList();
            if (!Comptes.ServiceComptes.CasesStaff.ContainsKey(nom))
                return Task.FromResult(ReponseAdmin.Erreur(400, "case", "Cette case n'existe pas."));
            if (demandes.Count == 0)
                return Task.FromResult(ReponseAdmin.Erreur(400, "comptes", "Aucun compte coché."));
            if (demandes.Count > TopeMasse)
                return Task.FromResult(ReponseAdmin.Erreur(400, "comptes", $"Au plus {TopeMasse} comptes d'un coup."));
            if (valeur && MotifObligatoire(nom) && motif.Length == 0)
                return Task.FromResult(ReponseAdmin.Erreur(400, "motif", "Le motif est obligatoire pour cette exception."));

            var existants = fiches.Magasin.Existants(demandes);
            string cible = string.Join(",", demandes);
            return GesteAsync(d, DroitDeLaCase(nom), "compte.case.masse", cible.Length > 200 ? cible[..200] + "…" : cible,
                new { nom, valeur, motif, comptes = demandes }, (staff, nomStaff) =>
                {
                    var faits = new List<long>();
                    var refuses = new List<object>();
                    foreach (long compte in demandes)
                    {
                        if (!existants.Contains(compte)) { refuses.Add(new { compte, motif = "inconnu" }); continue; }
                        if (!_comptes.PeutAgirSur(staff, compte)) { refuses.Add(new { compte, motif = "rang" }); continue; }
                        var r = s.ChangerCase(compte, nom, valeur);
                        if (r.Ok) faits.Add(compte);
                        else refuses.Add(new { compte, motif = r.Motif });
                    }
                    if (refuses.Count > 0)
                        JournalStaff.Noter(JournalStaff.OriginePanel, staff, nomStaff, "compte.case.masse.refus", nom, new { refuses });
                    return Task.FromResult(ReponseAdmin.Bien(new { bien = true, faits, refuses }));
                });
        }

        /// <summary>La fiche du service des comptes, et ce que DP-11 y ajoute, en un seul objet.</summary>
        private static object Fusionner(object fiche, object complement)
        {
            var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            var tout = JsonSerializer.SerializeToNode(fiche, options) as JsonObject ?? new JsonObject();
            if (JsonSerializer.SerializeToNode(complement, options) is JsonObject plus)
                foreach (var (cle, valeur) in plus.ToList())
                {
                    plus.Remove(cle);
                    tout[cle] = valeur;
                }
            return tout;
        }

        private static string TexteRequete(string requete, string nom)
        {
            foreach (string morceau in (requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2 && kv[0] == nom) return Uri.UnescapeDataString(kv[1].Replace('+', ' '));
            }
            return "";
        }

        private static List<long> Nombres(string json, string champ)
        {
            var liste = new List<long>();
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(champ, out var v)
                    && v.ValueKind == JsonValueKind.Array)
                    foreach (var e in v.EnumerateArray())
                        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long n)) liste.Add(n);
            }
            catch (JsonException) { }
            return liste;
        }
    }
}
