using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Alignements;
using Astresang.World.Quests;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Report de D1b-180 : ce que ferme <c>quetes.alignement_verifie</c> allumé (règle « on ne ferme jamais ce qui
    /// marchait »). Pour chaque quête du catalogue, la porte d'entrée (condition + filtre du camp) est jugée comme
    /// avant (réglage éteint : Ps, Pa et Pr laissés passer, aucun filtre) puis allumée pour un neutre, un Bontarien et
    /// un Brâkmarien, à tout niveau d'alignement (0 à 100) et à tout rang que son camp peut atteindre. Deux joueurs
    /// encadrent les autres termes : rien de fini, et tout fini (niveau 200 dans les deux cas).
    /// </summary>
    public class ComptePrisesAlignementTests
    {
        private readonly ITestOutputHelper _sortie;
        public ComptePrisesAlignementTests(ITestOutputHelper sortie) => _sortie = sortie;

        private sealed class Joueur : IQuestFacts
        {
            public bool ToutFini { get; init; }
            public int? Camp { get; init; }
            public int? Niveau { get; init; }
            public int? Rang { get; init; }
            public int Level => 200;
            public long MapId => 0;
            public bool Finished(int questId) => ToutFini;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => ToutFini;
            public int? AlignmentSide => Camp;
            public int? AlignmentLevel => Niveau;
            public int? AlignmentRank => Rang;
        }

        private static readonly bool[] Profils = { false, true };

        private static bool Avant(Quest q)
            => q.Steps.Count > 0 && Profils.Any(f => QuestCriterion.Judge(q.Criterion, new Joueur { ToutFini = f }).Met);

        private static bool Apres(Quest q, DonneesAlignement data, int camp, int[] rangs)
        {
            if (q.Steps.Count == 0 || !ServiceAlignement.PeutPrendre(data, true, camp, q)) return false;
            foreach (bool fini in Profils)
                foreach (int niveau in camp == 0 ? new[] { 0 } : Enumerable.Range(0, 101))
                    foreach (int rang in rangs)
                        if (QuestCriterion.Judge(q.Criterion, new Joueur { ToutFini = fini, Camp = camp, Niveau = niveau, Rang = rang }).Met)
                            return true;
            return false;
        }

        private static int[] RangsDe(DonneesAlignement data, int camp)
        {
            var milice = data.DuCamp(camp);
            if (milice == null) return new[] { 0 };
            var vus = new HashSet<int> { milice.RangInitial };
            bool encore = true;
            while (encore)
            {
                encore = false;
                foreach (var p in data.Promotions)
                    if (vus.Contains(p.RangAvant) && vus.Add(p.RangApres)) encore = true;
            }
            return vus.OrderBy(r => r).ToArray();
        }

        private static string Raison(Quest q, DonneesAlignement data)
        {
            string c = q.Criterion ?? "";
            if (c.Contains("Ps")) return "Ps";
            if (c.Contains("Pa") || c.Contains("Pr")) return "Pa/Pr";
            return data.CampDe(q) != 0 ? "categorie" : "?";
        }

        [Fact]
        public void Compte_les_quetes_prenables_avant_et_apres_par_camp()
        {
            var cat = new QuestCatalogue();
            if (!cat.Ready) { _sortie.WriteLine("Catalogue absent : compte non fait."); return; }
            var data = DonneesAlignement.Lire(Paths.Resolve(DonneesAlignement.Fichier), cat.All());
            var toutes = cat.All().ToList();
            var avant = toutes.Where(Avant).Select(q => q.Id).ToHashSet();
            _sortie.WriteLine($"Catalogue {toutes.Count} quêtes ; prenables avant (réglage éteint, tout camp) : {avant.Count}.");

            var fermeesPourNeutreHorsClient = new List<int>();
            foreach (var (camp, nom) in new[] { (0, "neutre"), (1, "Bonta"), (2, "Brâkmar") })
            {
                var rangs = RangsDe(data, camp);
                var apres = toutes.Where(q => Apres(q, data, camp, rangs)).Select(q => q.Id).ToHashSet();
                var fermees = avant.Except(apres).OrderBy(i => i).ToList();
                var ouvertes = apres.Except(avant).OrderBy(i => i).ToList();
                var parRaison = fermees.GroupBy(id => Raison(cat.Of(id)!, data))
                    .Select(g => $"{g.Key} {g.Count()}").ToArray();
                _sortie.WriteLine($"{nom} : après {apres.Count}, fermées {fermees.Count} ({string.Join(", ", parRaison)}), ouvertes {ouvertes.Count}.");
                _sortie.WriteLine($"  fermées : {string.Join(" ", fermees)}");
                foreach (int id in fermees.Where(id => data.CampDe(cat.Of(id)!) == 0))
                    _sortie.WriteLine($"  hors campagnes de cité : {id} catégorie {cat.Of(id)!.CategoryId} condition « {cat.Of(id)!.Criterion} »");
                foreach (int id in fermees.Where(id => Raison(cat.Of(id)!, data) is "categorie" or "?"))
                {
                    var q = cat.Of(id)!;
                    _sortie.WriteLine($"  sans terme d'alignement : {id} catégorie {q.CategoryId} condition « {q.Criterion} »");
                    if (camp == 0) fermeesPourNeutreHorsClient.Add(id);
                }
                Assert.Empty(ouvertes);
            }

            // Ce qui se ferme pour un neutre doit l'être par les données du client (Ps, Pa, Pr de la quête).
            Assert.Empty(fermeesPourNeutreHorsClient);
        }
    }
}
