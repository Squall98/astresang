using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>Ce qui a bougé pour un combattant à la fin d'un combat de Kolizéum.</summary>
    internal sealed record ChangementCote(long Personnage, string Nom, int Mode, int Saison, bool Gagne,
                                          int Avant, int Apres, DonneesLigues.Ligue LigueAvant, DonneesLigues.Ligue LigueApres);

    /// <summary>Les paramètres de la formule (lus des réglages par le service ; fixés dans les tests).</summary>
    internal sealed record ParametresCote(int Depart, int K, int Plancher);

    /// <summary>
    /// Le calcul de fin de combat (étape D1b-278) : lit la cote de chacun, la fait bouger contre la moyenne
    /// du camp d'en face, écrit tout dans une seule transaction. Sans réseau ni session : testé tel quel.
    /// </summary>
    internal static class CalculLigues
    {
        /// <summary>Le jour UTC (aaaammjj) d'une date en secondes Unix : la clé des compteurs du jour (D1b-279).</summary>
        internal static int Jour(long secondes)
        {
            var d = DateTimeOffset.FromUnixTimeSeconds(secondes).UtcDateTime;
            return d.Year * 10000 + d.Month * 100 + d.Day;
        }

        internal static List<ChangementCote> Appliquer(SqliteConnection connexion, DonneesLigues donnees, int saison,
            IReadOnlyList<(long Id, string Nom)> bleus, IReadOnlyList<(long Id, string Nom)> rouges, bool bleuGagne,
            ParametresCote p, long maintenant)
        {
            var changements = new List<ChangementCote>();
            if (bleus.Count == 0 || rouges.Count == 0) return changements;
            int mode = Math.Clamp(Math.Max(bleus.Count, rouges.Count), 1, 3);
            int jour = Jour(maintenant);

            MagasinLigues.Initialiser(connexion);
            using var tx = connexion.BeginTransaction();
            var avant = new Dictionary<long, CoteKolizeum>();
            foreach (var (id, _) in bleus.Concat(rouges))
            {
                avant[id] = MagasinLigues.Lire(connexion, id, mode, saison, tx)
                    ?? new CoteKolizeum(id, mode, saison, p.Depart, donnees.LigueApres(null, p.Depart).Id, 0, 0, p.Depart, 0);
            }

            double moyenneBleus = CoteElo.Moyenne(bleus.Select(b => avant[b.Id].Cote));
            double moyenneRouges = CoteElo.Moyenne(rouges.Select(r => avant[r.Id].Cote));

            void Camp(IReadOnlyList<(long Id, string Nom)> camp, double face, bool gagne)
            {
                foreach (var (id, nom) in camp)
                {
                    var c = avant[id];
                    int apres = CoteElo.Apres(c.Cote, face, gagne, p.K, p.Plancher);
                    var ligueAvant = donnees.ParId(c.Ligue) ?? donnees.LigueApres(null, c.Cote);
                    var ligueApres = donnees.LigueApres(ligueAvant, apres);
                    var (vJour, cJour) = c.DuJour(jour);
                    MagasinLigues.Ecrire(connexion, c with
                    {
                        Jour = jour,
                        VictoiresJour = vJour + (gagne ? 1 : 0),
                        CombatsJour = cJour + 1,
                        Cote = apres,
                        Ligue = ligueApres.Id,
                        Victoires = c.Victoires + (gagne ? 1 : 0),
                        Defaites = c.Defaites + (gagne ? 0 : 1),
                        Meilleure = Math.Max(c.Meilleure, apres),
                        MisAJour = maintenant,
                    }, tx);
                    changements.Add(new ChangementCote(id, nom, mode, saison, gagne, c.Cote, apres, ligueAvant, ligueApres));
                }
            }

            Camp(bleus, moyenneRouges, bleuGagne);
            Camp(rouges, moyenneBleus, !bleuGagne);
            tx.Commit();
            return changements;
        }
    }
}
