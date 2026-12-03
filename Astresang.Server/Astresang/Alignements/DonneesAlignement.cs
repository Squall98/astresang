using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.World.Quests;

namespace Astresang.Server.Ajouts.Alignements
{
    internal sealed class DonneesAlignement
    {
        internal const string Fichier = "alignements.json";

        public sealed record Milice(int Camp, int Categorie, int RangInitial, int Pnj, long Carte,
            int Objet, int Quantite, long Recrutement, long Donner, long Partir, long Recrute,
            long Continuer, long Attente, long Refus);

        public sealed record Tarif(int NiveauMinimum, int Prix, long Phrase, long Bonta, long Brakmar,
            long FinBonta, long FinBrakmar);

        public sealed record Bureau(int Pnj, long Carte, long Entree, long Demander, long Partir,
            long Delai, long Confirmer, long Confirmation, long SansFonds,
            Tarif[] Tarifs);

        public sealed record Passage(int Pnj, long Carte, long Entree, long Partir, long Refus, long Delai, Adhesion[] Adhesions);
        public sealed record Adhesion(int Camp, long Demander, long Phrase, long Confirmer, long Fin, long Partir);
        public sealed record Promotion(int Quete, int RangAvant, int RangApres, int NiveauMinimum);

        public Milice[] Milices { get; init; } = Array.Empty<Milice>();
        public Bureau? Resiliation { get; init; }
        public Passage? Mutation { get; init; }
        public Promotion[] Promotions { get; init; } = Array.Empty<Promotion>();
        public int[] SeuilsHonneur { get; init; } = Array.Empty<int>();
        public int HonneurMaximum { get; init; }
        public Dictionary<int, long> ReponsesQuetes { get; init; } = new();

        private readonly Dictionary<int, (int Niveau, int[] Quetes)[]> _niveaux = new();
        private readonly Dictionary<int, int[]> _quetesParCamp = new();

        private static readonly Regex NiveauDemande = new(@"^Ps=(\d+)&Pa=(\d+)(?:&|$)", RegexOptions.CultureInvariant);

        internal static DonneesAlignement Lire(string fichier, IEnumerable<Quest> quetes)
        {
            var data = JsonSerializer.Deserialize<DonneesAlignement>(File.ReadAllText(fichier),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException(Fichier);
            var catalogue = quetes.ToArray();
            foreach (var milice in data.Milices)
            {
                var campagne = catalogue.Where(q => q.CategoryId == milice.Categorie).ToArray();
                data._quetesParCamp.Add(milice.Camp, campagne.Select(q => q.Id).ToArray());
                data._niveaux.Add(milice.Camp, campagne
                    // Les missions auxiliaires 311 et 312 ont Pa=65, mais la quête suivante demande la 310.
                    .Where(q => q.Givers.Count > 0)
                    .Select(q => (Quete: q.Id, Critere: NiveauDemande.Match(q.Criterion)))
                    .Where(x => x.Critere.Success && int.Parse(x.Critere.Groups[1].Value) == milice.Camp)
                    .GroupBy(x => int.Parse(x.Critere.Groups[2].Value))
                    .OrderBy(x => x.Key).Select(x => (x.Key, x.Select(v => v.Quete).ToArray())).ToArray());
            }
            return data;
        }

        internal Milice? DuCamp(int camp) => Milices.FirstOrDefault(m => m.Camp == camp);
        internal int CampDe(Quest quete) => Milices.FirstOrDefault(m => m.Categorie == quete.CategoryId)?.Camp ?? 0;
        internal int[] QuetesDuCamp(int camp) => _quetesParCamp.GetValueOrDefault(camp) ?? Array.Empty<int>();
        internal bool EstQueteDeCite(int quete) => _quetesParCamp.Values.Any(quetes => quetes.Contains(quete));

        internal bool ChoixDOrdreDisponible(int camp, int quete, Func<int, bool> enCours)
        {
            var milice = DuCamp(camp);
            if (milice == null) return true;
            var entrees = Promotions.Where(p => p.RangAvant == milice.RangInitial);
            return !entrees.Any(p => p.Quete == quete) || !entrees.Any(p => enCours(p.Quete));
        }

        internal EtatAlignement AvecProgression(EtatAlignement etat, Func<int, bool> finie)
        {
            var milice = DuCamp(etat.Camp);
            if (milice == null) return etat with { Niveau = 0, Rang = 0 };
            int niveau = 0;
            foreach (var etape in _niveaux[etat.Camp])
            {
                if (etape.Niveau != niveau || !etape.Quetes.Any(finie)) break;
                niveau++;
            }
            int rang = milice.RangInitial;
            foreach (var promotion in Promotions)
                if (promotion.RangAvant == rang && niveau >= promotion.NiveauMinimum && finie(promotion.Quete))
                    rang = promotion.RangApres;
            return etat with { Niveau = niveau, Rang = rang };
        }

        internal Tarif? TarifDe(int niveau) => Resiliation?.Tarifs.LastOrDefault(t => niveau >= t.NiveauMinimum);

        internal int Grade(int honneur)
            => SeuilsHonneur.TakeWhile(seuil => honneur >= seuil).Count();
    }
}
