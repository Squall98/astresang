using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Handlers;

namespace Astresang.Server.Admin.FichesPersonnages
{
    /// <summary>
    /// Les personnages depuis le panel, <c>/admin/v1/personnages</c> (étape DP-12, cahier 5.1 et 5.4, S2.2 : « le web
    /// doit permettre de tout faire sans avoir le jeu lancé ») :
    ///
    ///   GET  personnages?q=&amp;n=                 la recherche (nom ou numéro), ou les derniers connectés
    ///   GET  personnages/{id}                     la fiche : position, caractéristiques, objets et jets, sorts, métiers
    ///   POST personnages/{id}/objet               { gid, quantite, jets: parfait | aleatoire }
    ///   POST personnages/{id}/niveau              { niveau }
    ///   POST personnages/{id}/experience          { montant } (en plus, ou en moins)
    ///   POST personnages/{id}/kamas               { montant } (en plus, ou en moins)
    ///   POST personnages/{id}/caracteristiques    { vitalite, sagesse, force, intelligence, chance, agilite } (ceux donnés)
    ///   POST personnages/{id}/deplacer            { carte, cellule } ou { x, y } ou { vers: incarnam | sauvegarde }
    ///   POST personnages/{id}/objets/{uid}/forge  { effets: [{ effet, valeur }], parfait }
    ///   POST personnages/{id}/combat/gagner       { camp: bleu | rouge }
    ///   POST personnages/{id}/combat/annuler
    ///
    /// Connecté : le geste se fait dans sa session et se voit tout de suite à son écran (<see cref="EnJeu"/>).
    /// Déconnecté : dans la base (<see cref="MagasinPersonnages"/>), il le trouvera à sa prochaine connexion.
    /// Chaque geste suit <see cref="ApiAdmin.GesteAsync"/> : le droit du geste (le même qu'en jeu), le rang du compte
    /// visé, la 2FA et le deuxième membre du staff s'il en faut, la ligne au journal du staff avant le geste.
    /// </summary>
    internal sealed class RoutesPersonnages
    {
        public const string DroitConsulter = DroitsStaff.JoueursConsulter;
        public const string DroitProgression = DroitsStaff.ProgressionModifier;
        public const string DroitDeplacerJoueur = "deplacements.joueur";
        public const string DroitDeplacerSoi = "deplacements.soi";
        public const string DroitForge = "objets.modifier";
        public const int TopeQuantite = 1_000_000;

        private readonly ApiAdmin _api;

        public RoutesPersonnages(ApiAdmin api) => _api = api;

        private static MagasinPersonnages Magasin => MagasinPersonnages.Vrai();

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (m.Length == 1)
                return methode == "GET" ? _api.Lecture(d, DroitConsulter, _ => Liste(d)) : ApiAdmin.MauvaiseMethode();
            if (!long.TryParse(m[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) || id <= 0)
                return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");

            if (m.Length == 2)
                return methode == "GET" ? _api.Lecture(d, DroitConsulter, _ => LireFiche(id)) : ApiAdmin.MauvaiseMethode();
            // DP-25 : le plan tactique et la carte du monde (Admin/Carte).
            if (m.Length == 3 && m[2] is "plan" or "monde" && methode == "GET")
                return _api.Lecture(d, DroitConsulter, _ => Position(id) is { } ici
                    ? Carte.RoutesCarte.Repondre(m[2], d.Requete, ici)
                    : ReponseAdmin.Erreur(404, "personnage-inconnu", Carte.TextesCarte.Actuels.Texte("personnage-inconnu", "Ce personnage n'existe pas.")));
            if (methode != "POST") return ApiAdmin.MauvaiseMethode();

            long compte = Magasin.CompteDe(id);
            if (compte <= 0) return ReponseAdmin.Erreur(404, "personnage-inconnu", "Ce personnage n'existe pas.");

            string corps = d.Corps ?? "";
            switch (m[2])
            {
                case "objet" when m.Length == 3:
                {
                    int gid = (int)Math.Clamp(ApiAdmin.Nombre(corps, "gid"), 0, int.MaxValue);
                    long quantite = ApiAdmin.Nombre(corps, "quantite");
                    if (quantite == 0) quantite = 1;
                    if (gid <= 0) return ReponseAdmin.Erreur(400, "objet", "Quel objet ? Donne son numéro.");
                    if (quantite < 0 || quantite > TopeQuantite) return ReponseAdmin.Erreur(400, "quantite", $"La quantité va de 1 à {TopeQuantite:N0}.");
                    string jets = ApiAdmin.Texte(corps, "jets") == "aleatoire" ? "aleatoire" : "parfait";
                    string droit = RegistreCommandes.Droit(".item", $"{gid} {quantite}") ?? DroitsStaff.ProgressionModifier;
                    var o = new OrdrePersonnage("objet") { Gid = gid, Quantite = (int)quantite, Jets = jets };
                    return await GesteAsync(d, droit, "personnage.objet", id, compte, new { gid, quantite, jets }, o,
                        () => Magasin.DonnerObjet(id, gid, (int)quantite, jets),
                        (staff, nom, cible, r) => JournalStaff.Don(new DonStaff(staff, nom, compte, cible, 0, gid, quantite, JournalStaff.OriginePanel)));
                }
                case "niveau" when m.Length == 3:
                {
                    long niveau = ApiAdmin.Nombre(corps, "niveau");
                    if (niveau <= 0 || niveau > int.MaxValue) return ReponseAdmin.Erreur(400, "niveau", "Le niveau va de 1 au niveau le plus haut du jeu.");
                    // D1b-211 (n° 12) : au-delà du niveau maximum (réglage niveau.maximum), refus expliqué, en ligne comme hors ligne.
                    int maximum = Managers.Experiencia.NiveauMaximum;
                    if (niveau > maximum)
                        return ReponseAdmin.Erreur(400, "niveau-maximum",
                            Handlers.TextesCommandesStaff.Get(Handlers.TextesCommandesStaff.NiveauTropHaut, niveau, maximum));
                    var o = new OrdrePersonnage("niveau") { Niveau = (int)niveau };
                    return await GesteAsync(d, DroitProgression, "personnage.niveau", id, compte, new { niveau }, o,
                        () => Magasin.ChangerNiveau(id, (int)niveau));
                }
                case "experience" when m.Length == 3:
                {
                    long montant = ApiAdmin.Nombre(corps, "montant");
                    if (montant == 0) return ReponseAdmin.Erreur(400, "montant", "Combien d'expérience ?");
                    var o = new OrdrePersonnage("experience") { Montant = montant };
                    return await GesteAsync(d, DroitProgression, "personnage.experience", id, compte, new { montant }, o,
                        () => Magasin.AjouterExperience(id, montant));
                }
                case "kamas" when m.Length == 3:
                {
                    long montant = ApiAdmin.Nombre(corps, "montant");
                    if (montant == 0) return ReponseAdmin.Erreur(400, "montant", "Combien de kamas ?");
                    long staffAppel = d.Rejeu?.Demandeur ?? _api.ComptesAdmin.Resoudre(d.JetonStaff);
                    string droit = RegistreCommandes.Droit(".kamas", montant.ToString(CultureInfo.InvariantCulture), staffAppel)
                                   ?? DroitsStaff.ProgressionModifier;
                    var o = new OrdrePersonnage("kamas") { Montant = montant };
                    return await GesteAsync(d, droit, "personnage.kamas", id, compte, new { montant }, o,
                        () => Magasin.AjouterKamas(id, montant),
                        (staff, nom, cible, r) =>
                        {
                            RegistreCommandes.NoterDon(".kamas", montant.ToString(CultureInfo.InvariantCulture), droit, staff);
                            if (montant > 0) JournalStaff.Don(new DonStaff(staff, nom, compte, cible, montant, 0, 0, JournalStaff.OriginePanel));
                        });
                }
                case "caracteristiques" when m.Length == 3:
                {
                    var valeurs = Caracteristiques(corps);
                    if (valeurs.Count == 0) return ReponseAdmin.Erreur(400, "caracteristiques", "Aucune caractéristique à changer.");
                    var o = new OrdrePersonnage("caracteristiques") { Caracteristiques = valeurs };
                    return await GesteAsync(d, DroitProgression, "personnage.caracteristiques", id, compte, valeurs, o,
                        () => Magasin.ChangerCaracteristiques(id, valeurs));
                }
                case "deplacer" when m.Length == 3:
                {
                    var (carte, cellule, refus) = Destination(corps, id);
                    if (refus != null) return refus;
                    long staffAppel = d.Rejeu?.Demandeur ?? _api.ComptesAdmin.Resoudre(d.JetonStaff);
                    bool soi = staffAppel > 0 && staffAppel == compte;
                    string droit = soi ? DroitDeplacerSoi : DroitDeplacerJoueur;
                    var o = new OrdrePersonnage("deplacer") { Carte = carte, Cellule = cellule };
                    // DP-49 : sur son propre personnage, seul le droit « deplacements.soi » compte ; le contrôle du rang
                    // (on n'agit que sur un rang plus bas) refusait toujours le staff sur lui-même.
                    return await GesteAsync(d, droit, "personnage.deplacer", id, compte, new { carte, cellule }, o,
                        () => Magasin.Deplacer(id, carte, cellule), rangControle: !soi);
                }
                case "objets" when m.Length == 5 && m[4] == "forge":
                {
                    if (!long.TryParse(m[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long uid) || uid <= 0)
                        return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
                    var effets = MagasinPersonnages.EffetsDemandes(corps);
                    bool parfait = ApiAdmin.Booleen(corps, "parfait");
                    if (effets.Count == 0 && !parfait) return ReponseAdmin.Erreur(400, "effets", "Aucune ligne à changer.");
                    var o = new OrdrePersonnage("forge") { Uid = uid, Effets = effets, Parfait = parfait };
                    return await GesteAsync(d, DroitForge, "personnage.forge", id, compte,
                        new { uid, parfait, effets = effets.Select(kv => new { effet = kv.Key, valeur = kv.Value }) }, o,
                        () => Magasin.Forger(id, uid, effets, parfait));
                }
                case "combat" when m.Length == 4 && m[3] is "gagner" or "annuler":
                    return await CombatAsync(d, id, compte, m[3]);
                default:
                    return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            }
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        private static ReponseAdmin Liste(DemandeAdmin d)
        {
            string q = Requete(d.Requete, "q");
            int n = int.TryParse(Requete(d.Requete, "n"), out int x) ? x : 50;
            var liste = Magasin.Chercher(q, n).Select(p => new
            {
                p.Id, p.Nom, p.Compte, p.Classe, p.Niveau, p.Carte, p.DerniereConnexion,
                enLigne = EnJeu.Connecte(p.Id),
                enCombat = EnJeu.EnCombat(p.Id),
            }).OrderByDescending(p => p.enLigne).ToList();
            return ReponseAdmin.Bien(new { personnages = liste });
        }

        private static ReponseAdmin LireFiche(long id)
        {
            var f = Magasin.Fiche(id);
            if (f == null) return ReponseAdmin.Erreur(404, "personnage-inconnu", "Ce personnage n'existe pas.");
            var s = EnJeu.Trouver(id);
            return ReponseAdmin.Bien(new
            {
                fiche = f,
                enLigne = s != null,
                enCombat = s?.State.IsInFight == true,
                // En jeu, la mémoire du jeu a la dernière main : la base est sauvegardée à intervalles.
                enDirect = s == null ? null : new
                {
                    niveau = s.State.CharacterLevel, kamas = s.State.Kamas, carte = s.State.MapId, cellule = s.State.CellId,
                    experience = s.State.Experience,
                },
                destinations = new[]
                {
                    new { id = "incarnam", nom = "Incarnam (point de départ)", carte = Reglages.ReglagesDepart.CarteIncarnam },
                    new { id = "sauvegarde", nom = "Son point de sauvegarde", carte = f.CarteSauvegarde },
                },
            });
        }

        /// <summary>Où est le personnage : sa session s'il est en jeu, sinon la base.</summary>
        private static (long, int)? Position(long id)
        {
            var s = EnJeu.Trouver(id);
            if (s != null) return ((long)s.State.MapId, (int)s.State.CellId);
            var f = Magasin.Fiche(id);
            return f == null ? null : (f.Carte, f.Cellule);
        }

        private static string Requete(string requete, string nom)
        {
            foreach (string morceau in (requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2 && kv[0] == nom) return Uri.UnescapeDataString(kv[1].Replace('+', ' '));
            }
            return "";
        }

        // ─── Faire ──────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Le geste, en jeu si le personnage y est, sinon dans la base. <paramref name="apres"/> : ce qu'on note en plus
        /// quand c'est fait (le don pour les alertes du staff, le cumul des kamas du jour).
        /// </summary>
        private Task<ReponseAdmin> GesteAsync(DemandeAdmin d, string droit, string action, long id, long compte, object details,
                                              OrdrePersonnage ordre, Func<ResultatGeste> horsLigne,
                                              Action<long, string, string, ResultatGeste>? apres = null, bool rangControle = true)
        {
            return _api.GesteAsync(d, droit, action, id.ToString(CultureInfo.InvariantCulture), details, async (staff, nomStaff) =>
            {
                var r = await EnJeu.Faire(id, ordre);
                bool enLigne = r != null;
                if (r == null)
                {
                    // Il a pu se connecter entre-temps : l'écriture irait sous sa copie en mémoire.
                    if (EnJeu.Connecte(id))
                        return ReponseAdmin.Erreur(409, "occupe", "Le joueur vient de se connecter : réessaie.");
                    r = horsLigne();
                }
                if (!r.Ok) return ReponseAdmin.Erreur(Code(r.Motif), r.Motif, r.Message);
                string cible = Magasin.Fiche(id)?.Nom ?? id.ToString(CultureInfo.InvariantCulture);
                apres?.Invoke(staff, nomStaff, cible, r);
                ActivityJournal.Current.Write("admin.character." + action.Replace("personnage.", ""), staff, id,
                    new { enLigne, details });
                return ReponseAdmin.Bien(r.Corps ?? new { bien = true, enLigne });
            }, compteCible: rangControle ? compte : 0, origine: JournalStaff.OriginePanel);
        }

        private static int Code(string motif) => motif switch
        {
            "personnage-inconnu" or "objet-absent" => 404,
            "occupe" or "en-combat" or "objet-porte" => 409,
            "objet-non-donne" or "objet-non-change" => 422,
            _ => 400,
        };

        private static Dictionary<string, long> Caracteristiques(string corps)
        {
            var d = new Dictionary<string, long>();
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(corps) ? "{}" : corps);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return d;
                foreach (var (nom, _) in MagasinPersonnages.Caracs)
                    if (doc.RootElement.TryGetProperty(nom, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n))
                        d[nom] = n;
            }
            catch (JsonException) { }
            return d;
        }

        /// <summary>La carte visée : un numéro, des coordonnées [x, y] (la carte d'extérieur à ces coordonnées), ou un raccourci.</summary>
        private static (long Carte, int Cellule, ReponseAdmin? Refus) Destination(string corps, long id)
        {
            int cellule = (int)Math.Clamp(ApiAdmin.Nombre(corps, "cellule"), 0, 559);
            if (cellule == 0) cellule = TeleportHandler.MapCentre;
            string vers = ApiAdmin.Texte(corps, "vers");
            if (vers == "incarnam") return (Reglages.ReglagesDepart.CarteIncarnam, TeleportHandler.MapCentre, null);
            if (vers == "sauvegarde")
            {
                long sauvegarde = Magasin.Fiche(id)?.CarteSauvegarde ?? 0;
                return sauvegarde > 0
                    ? (sauvegarde, TeleportHandler.MapCentre, null)
                    : (0, 0, ReponseAdmin.Erreur(400, "carte", "Ce personnage n'a pas de point de sauvegarde."));
            }

            long carte = ApiAdmin.Nombre(corps, "carte");
            if (carte > 0) return (carte, cellule, null);
            if (Coordonnee(corps, "x") is int x && Coordonnee(corps, "y") is int y)
            {
                long trouvee = CarteAuxCoordonnees(x, y, EnJeu.Trouver(id)?.State.MapId ?? Magasin.Fiche(id)?.Carte ?? 0);
                return trouvee > 0
                    ? (trouvee, cellule, null)
                    : (0, 0, ReponseAdmin.Erreur(400, "carte", $"Aucune carte d'extérieur en [{x}, {y}]."));
            }
            return (0, 0, ReponseAdmin.Erreur(400, "carte", "Où ? Donne un numéro de carte, des coordonnées ou une destination."));
        }

        private static int? Coordonnee(string corps, string champ)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(corps) ? "{}" : corps);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(champ, out var v)
                       && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : null;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>
        /// La carte d'extérieur à ces coordonnées. Plusieurs cartes portent souvent les mêmes coordonnées (une copie
        /// d'événement, une planque) : on prend celle du monde principal, dont les voisines sont bien aux coordonnées
        /// d'à côté, et à égalité celle dont le numéro est le plus proche de la carte où est le personnage.
        /// Les tests mettent la leur.
        /// </summary>
        internal static Func<int, int, long, long> CarteAuxCoordonnees = (x, y, carteActuelle) =>
        {
            try
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection(DatabaseManager.WorldConnectionString);
                c.Open();
                var candidates = new List<long>();
                using (var q = c.CreateCommand())
                {
                    q.CommandText = "SELECT MapId FROM MapPositions WHERE PosX = $x AND PosY = $y AND Outdoor = 1;";
                    q.Parameters.AddWithValue("$x", x);
                    q.Parameters.AddWithValue("$y", y);
                    using var r = q.ExecuteReader();
                    while (r.Read()) candidates.Add(r.GetInt64(0));
                }
                if (candidates.Count == 0) return 0;

                int MondePrincipal(long carte)
                {
                    using var q = c.CreateCommand();
                    q.CommandText = "SELECT Data FROM MapTemplates WHERE Id = $c;";
                    q.Parameters.AddWithValue("$c", carte);
                    if (q.ExecuteScalar() is not string data) return 0;
                    using var doc = JsonDocument.Parse(data);
                    return doc.RootElement.TryGetProperty("worldMap", out var w) && w.TryGetInt32(out int n) && n == 1 ? 1 : 0;
                }

                int Voisines(long carte)
                {
                    using var q = c.CreateCommand();
                    q.CommandText = "SELECT RightMapId, BottomMapId, LeftMapId, TopMapId FROM MapScrolls WHERE MapId = $c;";
                    q.Parameters.AddWithValue("$c", carte);
                    using var r = q.ExecuteReader();
                    if (!r.Read()) return 0;
                    var attendues = new[] { (x + 1, y), (x, y + 1), (x - 1, y), (x, y - 1) };
                    int bonnes = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        if (r.IsDBNull(i)) continue;
                        using var p = c.CreateCommand();
                        p.CommandText = "SELECT PosX, PosY FROM MapPositions WHERE MapId = $v;";
                        p.Parameters.AddWithValue("$v", r.GetInt64(i));
                        using var rp = p.ExecuteReader();
                        if (rp.Read() && (rp.GetInt32(0), rp.GetInt32(1)) == attendues[i]) bonnes++;
                    }
                    return bonnes;
                }

                return candidates
                    .Select(carte => (carte, monde: MondePrincipal(carte), voisines: Voisines(carte)))
                    .OrderByDescending(t => t.monde).ThenByDescending(t => t.voisines)
                    .ThenBy(t => carteActuelle > 0 ? Math.Abs(t.carte - carteActuelle) : t.carte)
                    .First().carte;
            }
            catch (Exception) { return 0; }
        };

        // ─── Le combat ──────────────────────────────────────────────────────────────────────

        /// <summary>Gagner ou annuler le combat de ce personnage, par les outils du staff en jeu (D1a-15).</summary>
        private Task<ReponseAdmin> CombatAsync(DemandeAdmin d, long id, long compte, string geste)
        {
            var s = EnJeu.Trouver(id);
            if (s == null || !s.State.IsInFight)
                return Task.FromResult(ReponseAdmin.Erreur(409, "pas-en-combat", "Ce personnage n'est pas en combat."));
            string nom = s.State.CharacterName;
            string camp = ApiAdmin.Texte(d.Corps ?? "", "camp") == "rouge" ? "rouge" : "bleu";
            string interne = geste == "gagner" ? ".gagner" : ".annuler";
            string reste = geste == "gagner" ? $"{nom} {camp}" : nom;
            string droit = RegistreCommandes.Droit(interne, reste) ?? DroitsStaff.ProgressionModifier;

            return _api.GesteAsync(d, droit, "personnage.combat." + geste, id.ToString(CultureInfo.InvariantCulture),
                new { personnage = nom, camp = geste == "gagner" ? camp : null }, async (staff, nomStaff) =>
                {
                    var lignes = await FightStaff.LignesAsync(interne, reste, $"{nomStaff} (compte {staff}, panel)");
                    bool ok = lignes.Any(l => l.Contains(" gagné par ", StringComparison.Ordinal) || l.Contains(" annulé : ", StringComparison.Ordinal));
                    return ok
                        ? ReponseAdmin.Bien(new { bien = true, lignes })
                        : ReponseAdmin.Erreur(409, "combat", string.Join(" ", lignes));
                }, compteCible: compte);
        }
    }
}
