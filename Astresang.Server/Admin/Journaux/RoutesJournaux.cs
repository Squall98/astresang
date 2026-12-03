using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Journaux;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.JournauxDuServeur
{
    /// <summary>
    /// Les routes <c>/admin/v1/journaux/…</c> (cahier 5.8, V.8) : lire est le droit <c>journaux.lire</c> ;
    /// exporter, ouvrir une archive et effacer la liste des actions sont des gestes, notés au journal du staff.
    /// </summary>
    internal sealed class RoutesJournaux
    {
        private readonly ApiAdmin _api;

        public RoutesJournaux(ApiAdmin api) => _api = api;

        private static Dictionary<string, string> Requete(string texte)
        {
            var valeurs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string morceau in (texte ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2) valeurs[kv[0]] = Uri.UnescapeDataString(kv[1].Replace('+', ' ')).Trim();
            }
            return valeurs;
        }

        private static string T(Dictionary<string, string> q, string nom) => q.TryGetValue(nom, out var v) ? v : "";
        private static long N(Dictionary<string, string> q, string nom) => long.TryParse(T(q, nom), out long n) ? n : 0;

        private static ReponseAdmin Absent() => ReponseAdmin.Erreur(503, "journaux", "Les journaux ne sont pas ouverts sur ce serveur.");
        private static ReponseAdmin Inconnue() => ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            string quoi = m.Length > 1 ? m[1] : "";
            string suite = m.Length > 2 ? m[2] : "";
            var q = Requete(d.Requete);

            switch (quoi)
            {
                case "resume" when m.Length == 2:
                    return Lire(d, methode, _ => Resume());

                case "lignes" when m.Length == 2:
                    return Lire(d, methode, _ => Lignes(q));

                case "staff" when m.Length == 2:
                    return Lire(d, methode, _ => Staff(q));

                case "staff" when suite == "controle" && m.Length == 3:
                    return Lire(d, methode, _ => ServiceJournaux.Archives is { } a ? ReponseAdmin.Bien(a.Controler()) : Absent());

                case "actions" when m.Length == 2:
                    return Lire(d, methode, _ => ReponseAdmin.Bien(new
                    {
                        actions = ActionsNonGerees.Listar(FiltreActions(q), (int)Math.Clamp(N(q, "n") == 0 ? 500 : N(q, "n"), 1, 2000)),
                        nouvelles = ActionsNonGerees.Nuevas(),
                    }));

                case "actions" when m.Length == 3 && methode == "POST":
                    return await GesteActionAsync(d, suite);

                case "combats" when m.Length == 2:
                    return Lire(d, methode, _ => Combats(q));

                case "combats" when m.Length == 3:
                    return Lire(d, methode, _ => Combat(suite, q));

                case "archives" when m.Length == 2:
                    return Lire(d, methode, _ => Archives());

                case "archives" when m.Length == 3 && methode == "POST":
                    return await GesteArchiveAsync(d, suite);

                default:
                    return Inconnue();
            }
        }

        private ReponseAdmin Lire(DemandeAdmin d, string methode, Func<long, ReponseAdmin> lire)
            => methode != "GET" ? ApiAdmin.MauvaiseMethode() : _api.Lecture(d, DroitsStaff.JournauxLire, lire);

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        private static ReponseAdmin Resume()
        {
            var magasin = ServiceJournaux.Magasin;
            return ReponseAdmin.Bien(new
            {
                familles = magasin?.CompterParFamille() ?? new Dictionary<string, long>(),
                actionsNouvelles = ActionsNonGerees.Nuevas(),
                alertesPanel = ReglagesServeur.Booleen(AlertesDuStaff.Panel),
                alertesDiscord = ReglagesServeur.Booleen(AlertesDuStaff.Discord),
                moisBase = ReglagesServeur.Entier(ReglagesJournaux.MoisBase),
                moisArchives = ReglagesServeur.Entier(ReglagesJournaux.MoisArchives),
            });
        }

        private static ReponseAdmin Lignes(Dictionary<string, string> q)
        {
            var magasin = ServiceJournaux.Magasin;
            if (magasin == null) return Absent();
            var filtre = new FiltreJournal(T(q, "famille"), T(q, "evenement"), N(q, "compte"), N(q, "personnage"), T(q, "texte"),
                T(q, "depuis"), T(q, "jusqua"), T(q, "sansCompte") == "1", N(q, "avant"), (int)(N(q, "n") == 0 ? 100 : N(q, "n")));

            string archive = T(q, "archive");
            if (archive.Length == 0) return ReponseAdmin.Bien(new { lignes = magasin.Chercher(filtre) });

            string? chemin = ServiceJournaux.Archives?.Ouverte(archive);
            if (chemin == null || !archive.StartsWith(ArchivesJournaux.GenreJournaux, StringComparison.Ordinal))
                return ReponseAdmin.Erreur(409, "archive", "Cette archive n'est pas ouverte en lecture.");
            return ReponseAdmin.Bien(new { lignes = MagasinJournaux.Chercher(chemin, filtre), archive });
        }

        private static ReponseAdmin Staff(Dictionary<string, string> q)
        {
            int combien = (int)(N(q, "n") == 0 ? 100 : N(q, "n"));
            string archive = T(q, "archive");
            if (archive.Length > 0)
            {
                string? chemin = ServiceJournaux.Archives?.Ouverte(archive);
                if (chemin == null || !archive.StartsWith(ArchivesJournaux.GenreStaff, StringComparison.Ordinal))
                    return ReponseAdmin.Erreur(409, "archive", "Cette archive n'est pas ouverte en lecture.");
                return ReponseAdmin.Bien(new { lignes = new MagasinJournalStaff(chemin).Chercher(T(q, "origine"), T(q, "texte"), combien, N(q, "avant")), archive });
            }

            var magasin = JournalStaff.Magasin;
            if (magasin == null) return ReponseAdmin.Erreur(503, "journal", "Le journal du staff n'est pas ouvert.");
            return ReponseAdmin.Bien(new { lignes = magasin.Chercher(T(q, "origine"), T(q, "texte"), combien, N(q, "avant")), reprise = magasin.Reprise() });
        }

        private static ReponseAdmin Archives()
        {
            var archives = ServiceJournaux.Archives;
            if (archives == null) return Absent();
            var combats = JournalCombats.Magasin?.Archives().Select(f =>
            {
                var i = new System.IO.FileInfo(f);
                string mois = System.IO.Path.GetFileNameWithoutExtension(f).Replace("combats-", "");
                return new ArchiveVue(i.Name, "combats", mois, 0, i.Length, i.LastWriteTimeUtc.ToString("o"), true, true);
            }).ToList() ?? new List<ArchiveVue>();
            return ReponseAdmin.Bien(new
            {
                archives = archives.Liste().Concat(combats).OrderByDescending(a => a.Mois).ThenBy(a => a.Genre, StringComparer.Ordinal),
                dossier = System.IO.Path.GetFileName(archives.Dossier),
                moisBase = ReglagesServeur.Entier(ReglagesJournaux.MoisBase),
                moisArchives = ReglagesServeur.Entier(ReglagesJournaux.MoisArchives),
            });
        }

        // ─── Les combats (D1a-14, D1a-16) ───────────────────────────────────────────────────

        private static object Resume(ResumeCombat c) => new
        {
            id = c.Id, genre = c.Genre, aPlusieurs = c.APlusieurs, carte = c.Carte, debut = c.Debut, fin = c.Fin, gagnant = c.Gagnant,
            rondes = c.Rondes, garde = c.Garde, gardePar = c.GardePar, gardeMotif = c.GardeMotif, signaleLe = c.SignaleLe,
            sanctionJusquA = c.SanctionJusquA, personnages = c.Personnages, evenements = c.Evenements, archive = c.Archive,
        };

        private static ReponseAdmin Combats(Dictionary<string, string> q)
        {
            var magasin = JournalCombats.Magasin;
            if (magasin == null) return ReponseAdmin.Erreur(503, "combats", "Les journaux de combat ne sont pas ouverts.");
            int combien = (int)Math.Clamp(N(q, "n") == 0 ? 100 : N(q, "n"), 1, 1000);
            string archive = T(q, "archive");
            var liste = archive.Length > 0 ? magasin.DerniersDans(archive, N(q, "personnage"), combien) : magasin.Derniers(N(q, "personnage"), combien);
            return ReponseAdmin.Bien(new { combats = liste.Select(Resume), archive });
        }

        private static ReponseAdmin Combat(string texteId, Dictionary<string, string> q)
        {
            var magasin = JournalCombats.Magasin;
            if (magasin == null) return ReponseAdmin.Erreur(503, "combats", "Les journaux de combat ne sont pas ouverts.");
            if (!long.TryParse(texteId, out long id)) return ReponseAdmin.Erreur(400, "combat", "Numéro de combat illisible.");
            var resume = magasin.Lire(id);
            if (resume == null) return ReponseAdmin.Erreur(404, "combat", "Ce combat n'existe plus.");
            return ReponseAdmin.Bien(new
            {
                combat = Resume(resume),
                combattants = magasin.Combattants(id, resume.Archive).Select(c => new
                {
                    id = c.Id, nom = c.Nom, equipe = c.Equipe, monstre = c.Monstre, monstreId = c.MonstreId, grade = c.Grade,
                    niveau = c.Niveau, personnage = c.Personnage, caseDepart = c.CaseDepart,
                }),
                evenements = magasin.Journal(id, resume.Archive).Select(e => new
                {
                    n = e.N, quand = e.Quand, ronde = e.Ronde, genre = e.Genre, qui = e.Qui, donnees = e.Donnees,
                }),
            });
        }

        // ─── Les gestes ─────────────────────────────────────────────────────────────────────

        private static ActionsNonGerees.Filtro FiltreActions(Dictionary<string, string> q)
            => new(T(q, "tipo"), T(q, "estado"), T(q, "texte"));

        private Task<ReponseAdmin> GesteActionAsync(DemandeAdmin d, string geste)
        {
            var filtre = new ActionsNonGerees.Filtro(ApiAdmin.Texte(d.Corps, "tipo"), ApiAdmin.Texte(d.Corps, "estado"), ApiAdmin.Texte(d.Corps, "texte"));
            long id = ApiAdmin.Nombre(d.Corps, "id");
            switch (geste)
            {
                case "marquer":
                    string etat = ApiAdmin.Texte(d.Corps, "nouvelEtat");
                    if (etat is not ("nuevo" or "vu" or "corrige"))
                        return Task.FromResult(ReponseAdmin.Erreur(400, "etat", "Cet état n'existe pas."));
                    // Marquer, c'est du suivi de tous les jours : ça ne mérite pas une ligne du journal du staff.
                    return Task.FromResult(_api.Lecture(d, DroitsStaff.JournauxLire, _ =>
                        ReponseAdmin.Bien(new { bien = true, lignes = ActionsNonGerees.Marcar(filtre, etat, id) })));

                case "note":
                    return Task.FromResult(_api.Lecture(d, DroitsStaff.JournauxLire, _ =>
                        ActionsNonGerees.Comentar(id, Couper(ApiAdmin.Texte(d.Corps, "notes"), 1000))
                            ? ReponseAdmin.Bien(new { bien = true })
                            : ReponseAdmin.Erreur(404, "action", "Cette ligne n'existe plus.")));

                case "effacer":
                    return _api.GesteAsync(d, DroitsStaff.ConsoleDiagnostic, "journaux.actions.effacer", "",
                        new { filtre.Tipo, filtre.Estado, filtre.Texto },
                        (_, _) => Task.FromResult(ReponseAdmin.Bien(new { bien = true, lignes = ActionsNonGerees.Borrar(filtre) })));

                default:
                    return Task.FromResult(Inconnue());
            }
        }

        private static string Couper(string texte, int taille) => texte.Length > taille ? texte[..taille] : texte;

        private Task<ReponseAdmin> GesteArchiveAsync(DemandeAdmin d, string geste)
        {
            var archives = ServiceJournaux.Archives;
            if (archives == null) return Task.FromResult(Absent());
            string fichier = ApiAdmin.Texte(d.Corps, "fichier");

            switch (geste)
            {
                case "exporter":
                    return _api.GesteAsync(d, DroitsStaff.SauvegardesGerer, "journaux.exporter", "", null, async (compte, nom) =>
                    {
                        var bilan = await Task.Run(() => archives.Exporter(DateTime.UtcNow.AddSeconds(1)));
                        JournalStaff.Noter(JournalStaff.OriginePanel, compte, nom, "journaux.exporter.bilan", "", new
                        {
                            archives = bilan.Fichiers, lignesJournal = bilan.LignesJournal, lignesStaff = bilan.LignesStaff, bilan.Erreur,
                        });
                        return bilan.Erreur.Length > 0 && bilan.Fichiers.Count == 0
                            ? ReponseAdmin.Erreur(500, "export", bilan.Erreur)
                            : ReponseAdmin.Bien(new { bien = true, archives = bilan.Fichiers, lignesJournal = bilan.LignesJournal, lignesStaff = bilan.LignesStaff, erreur = bilan.Erreur });
                    });

                case "ouvrir":
                    return _api.GesteAsync(d, DroitsStaff.JournauxLire, "journaux.archive.ouvrir", fichier, null, (_, _) => Task.Run(() =>
                        archives.Ouvrir(fichier) is { } probleme
                            ? ReponseAdmin.Erreur(400, "archive", probleme)
                            : ReponseAdmin.Bien(new { bien = true, fichier })));

                case "fermer":
                    return Task.FromResult(_api.Lecture(d, DroitsStaff.JournauxLire, _ =>
                    {
                        archives.Fermer(fichier);
                        return ReponseAdmin.Bien(new { bien = true });
                    }));

                default:
                    return Task.FromResult(Inconnue());
            }
        }
    }
}
