using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Astresang.Server.Ajouts.Montures
{
    /// <summary>Le résultat d'un accouplement : les petits, les parents à jour, ou le refus.</summary>
    internal sealed record ResultatAccouplement(RefusAccouplement Refus, string Message)
    {
        public IReadOnlyList<Monture> Petits { get; init; } = Array.Empty<Monture>();
        public IReadOnlyList<Monture> Parents { get; init; } = Array.Empty<Monture>();
        public IReadOnlyList<Possible> Possibles { get; init; } = Array.Empty<Possible>();
        public bool Reussi => Refus == RefusAccouplement.Aucun;
    }

    /// <summary>
    /// La reproduction des montures (étape D1b-294) : simulation (ce que peut donner un couple) et naissance (petits écrits dans
    /// <c>Rides</c> avec leurs parents, parents mis à jour, compteurs des succès de naissances), en une transaction.
    /// </summary>
    internal static class ServiceReproduction
    {
        /// <summary>Le hasard des naissances (les tests en posent un fixe).</summary>
        internal static Random Hasard { get; set; } = Random.Shared;

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>Les deux montures d'un personnage, vérifiées (lieu, propriétaire, règles).</summary>
        private static (RefusAccouplement Refus, Monture? Pere, Monture? Mere) Charger(long perso, long id1, long id2, DonneesMontures? d)
        {
            var a = MagasinMontures.Lire(id1);
            var b = MagasinMontures.Lire(id2);
            if (a == null || b == null) return (RefusAccouplement.Inconnue, null, null);
            if (a.Personnage != perso || b.Personnage != perso) return (RefusAccouplement.PasAuPersonnage, null, null);
            if (!ServiceMontures.EnElevage(a) || !ServiceMontures.EnElevage(b)) return (RefusAccouplement.HorsElevage, null, null);
            var refus = ReglesReproduction.Verifier(a, b, d);
            if (refus != RefusAccouplement.Aucun) return (refus, null, null);
            var (pere, mere) = ReglesReproduction.Couple(a, b);
            return (RefusAccouplement.Aucun, pere, mere);
        }

        private static string Refus(string? langue, RefusAccouplement r)
            => TextesMontures.Get(langue, "accouplement.refus." + r.ToString().ToLowerInvariant());

        /// <summary>Ce que peut donner l'accouplement de deux montures (fenêtre d'accouplement, sans rien écrire).</summary>
        internal static ResultatAccouplement Simuler(long perso, string? langue, long id1, long id2, Cible? cible = null)
        {
            var d = DonneesMontures.Actuelles;
            var (refus, pere, mere) = Charger(perso, id1, id2, d);
            if (refus != RefusAccouplement.Aucun) return new ResultatAccouplement(refus, Refus(langue, refus));
            var regles = ReglagesReproduction.Actuelles();
            var possibles = regles.Possibles(pere!, mere!, d!, cible);
            string liste = string.Join(", ", possibles.Select(p => $"{NomModele(p.Modele)} (génération {p.Modele.Generation}) {p.Chance * 100:0.#} %"));
            return new ResultatAccouplement(RefusAccouplement.Aucun,
                TextesMontures.Get(langue, "accouplement.simulation", ReglesReproduction.Petits(pere!, mere!), liste))
            {
                Possibles = possibles, Parents = new[] { pere!, mere! },
            };
        }

        /// <summary>
        /// Accouple deux montures du personnage : les petits naissent à l'étable (avec leurs parents), les parents perdent leur
        /// fécondité ; tout est écrit d'un coup, et chaque naissance est notée au journal (<c>[Montures] Naissance …</c>).
        /// </summary>
        internal static ResultatAccouplement Accoupler(long perso, string? langue, long id1, long id2, Cible? cible = null)
        {
            var d = DonneesMontures.Actuelles;
            var (refus, pere, mere) = Charger(perso, id1, id2, d);
            if (refus != RefusAccouplement.Aucun)
            {
                Console.WriteLine($"[Montures] Accouplement refusé ({refus}) : n° {id1} × n° {id2} (personnage {perso}).");
                return new ResultatAccouplement(refus, Refus(langue, refus));
            }
            var regles = ReglagesReproduction.Actuelles();
            int nombre = ReglesReproduction.Petits(pere!, mere!);
            if (MagasinMontures.CompterEtable(perso) + nombre > ReglagesMontures.Actuelles().EtableMax)
            {
                Console.WriteLine($"[Montures] Accouplement refusé (EtablePleine) : n° {id1} × n° {id2} (personnage {perso}).");
                return new ResultatAccouplement(RefusAccouplement.EtablePleine, Refus(langue, RefusAccouplement.EtablePleine));
            }

            var possibles = regles.Possibles(pere!, mere!, d!, cible);
            var hasard = Hasard;
            var petits = new List<Monture>();
            for (int i = 0; i < nombre; i++)
            {
                var modele = ReglesReproduction.Tirer(possibles, hasard.NextDouble());
                petits.Add(regles.Petit(pere!, mere!, modele, hasard));
            }
            var pereApres = regles.Apres(pere!);
            var mereApres = regles.Apres(mere!);

            var nes = new List<Monture>();
            using (var c = MagasinMontures.Ouvrir())
            using (var tx = c.BeginTransaction())
            {
                MagasinMontures.Ecrire(pereApres, c, tx);
                MagasinMontures.Ecrire(mereApres, c, tx);
                foreach (var p in petits)
                {
                    long id = MagasinMontures.Ajouter(p, c, tx);
                    nes.Add(p with { Id = id });
                }
                CompteursMontures.Compter(perso, nes.Select(p => (d!.Modeles[p.Modele].Generation, p.Modele)), c, tx);
                tx.Commit();
            }
            Succes.ServiceSucces.Signaler(Astresang.World.Achievements.AchievementCounters.Births, perso);   // D1b-297

            foreach (var p in nes)
            {
                var m = d!.Modeles[p.Modele];
                Console.WriteLine($"[Montures] Naissance : monture n° {p.Id} (modèle {p.Modele}, génération {m.Generation}, " +
                                  $"{(p.Sexe == 0 ? "mâle" : "femelle")}{(p.Capacites.Count > 0 ? ", capacité " + string.Join(",", p.Capacites) : "")}) " +
                                  $"de n° {pere!.Id} (père, modèle {pere.Modele}) × n° {mere!.Id} (mère, modèle {mere.Modele}), personnage {perso}.");
            }
            string noms = string.Join(", ", nes.Select(p => $"n° {p.Id} {NomModele(d!.Modeles[p.Modele])}"));
            return new ResultatAccouplement(RefusAccouplement.Aucun, TextesMontures.Get(langue, "accouplement.naissance", nes.Count, noms))
            {
                Petits = nes, Parents = new[] { pereApres, mereApres }, Possibles = possibles,
            };
        }

        /// <summary>Le nom d'un modèle de monture (nom de son objet), ou son n°.</summary>
        internal static string NomModele(ModeleMonture m)
        {
            try
            {
                string nom = Astresang.Server.Admin.FichesPersonnages.MagasinPersonnages.NomObjetDuMonde(m.Objet);
                if (!string.IsNullOrWhiteSpace(nom)) return nom;
            }
            catch { }
            return "monture " + m.Id.ToString(Fr);
        }
    }
}
