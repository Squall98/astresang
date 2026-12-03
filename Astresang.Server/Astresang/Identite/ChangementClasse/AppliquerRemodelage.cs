using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Identite.ChangementClasse
{
    /// <summary>Ce que le remodelage (nom, couleurs, sexe, visage) doit savoir en plus du moteur (étape D1b-296).</summary>
    public interface IDonneesRemodelage : IDonneesClasse
    {
        /// <summary>La tête choisie est-elle permise à cette classe et ce sexe (écran de création) ?</summary>
        bool TeteValide(int tete, int classe, int sexe);

        /// <summary>L'aspect avec des couleurs choisies (null ou -1 : celles de la classe).</summary>
        string AspectAvecCouleurs(int classe, int sexe, int tete, IReadOnlyList<long>? couleurs, long personnage);

        /// <summary>Pourquoi ce nom est refusé (pris, interdit, réservé), ou null.</summary>
        string? NomRefuse(string nom, long compte);
    }

    /// <summary>Le compte rendu d'un remodelage.</summary>
    public sealed record ResultatRemodelage
    {
        public bool Fait { get; init; }
        public string Refus { get; init; } = "";
        public long Personnage { get; init; }
        public ResultatChangementClasse? Classe { get; init; }
        public string? NouveauNom { get; init; }
        public int Sexe { get; init; }
        public int Tete { get; init; }
        public int ClasseFinale { get; init; }
        public List<string> Changes { get; init; } = new();

        internal static ResultatRemodelage Refuse(string pourquoi, long personnage) => new() { Refus = pourquoi, Personnage = personnage };
    }

    /// <summary>
    /// Applique le choix fait dans la fenêtre du jeu à un personnage qui a un remodelage en attente (étape D1b-296) :
    /// d'abord la classe, par le moteur de D1b-295 (<see cref="MoteurChangementClasse.Appliquer"/>, une transaction),
    /// puis sexe, visage, couleurs et nom dans une seconde transaction qui efface aussi l'attente. Ce qui n'est pas
    /// permis par la potion est ignoré ; ce qui est obligatoire doit changer.
    /// </summary>
    public static class AppliquerRemodelage
    {
        /// <summary>La règle de nom du client (NamingRules 1) : une majuscule, des minuscules, jusqu'à deux morceaux après un tiret.</summary>
        public static readonly Regex FormeDuNom = new(@"^[A-Z][a-z]+(\-[a-zA-Z][a-z]*){0,2}$", RegexOptions.CultureInvariant);

        public static ResultatRemodelage Appliquer(SqliteConnection c, long compte, long personnage, ChoixRemodelage choix,
                                                   IDonneesRemodelage donnees)
        {
            var (permis, obligatoire) = Remodelage.EnAttente(c, personnage);

            int classe, sexe, tete; string nom; long compteDuPerso;
            using (var lire = c.CreateCommand())
            {
                lire.CommandText = "SELECT Breed, Sex, HeadId, Name, AccountId FROM Characters WHERE Id = $id;";
                lire.Parameters.AddWithValue("$id", personnage);
                using var r = lire.ExecuteReader();
                if (!r.Read()) return ResultatRemodelage.Refuse("inconnu", personnage);
                classe = r.GetInt32(0); sexe = r.GetInt32(1); tete = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                nom = r.IsDBNull(3) ? "" : r.GetString(3); compteDuPerso = r.IsDBNull(4) ? 0 : r.GetInt64(4);
            }
            if (compte > 0 && compteDuPerso != compte) return ResultatRemodelage.Refuse("pas_a_toi", personnage);

            string? refus = Remodelage.Juger(permis, obligatoire, choix, classe, sexe, nom);
            if (refus != null) return ResultatRemodelage.Refuse(refus, personnage);

            int nouvelleClasse = permis.HasFlag(ChangementsPermis.Classe) && choix.Classe is int kc ? kc : classe;
            int nouveauSexe = permis.HasFlag(ChangementsPermis.Sexe) && choix.Sexe is int s && (s == 0 || s == 1) ? s : sexe;
            if (!donnees.Jouable(nouvelleClasse, nouveauSexe)) return ResultatRemodelage.Refuse("classe_invalide", personnage);

            string? nouveauNom = null;
            if (permis.HasFlag(ChangementsPermis.Nom) && !string.IsNullOrWhiteSpace(choix.Nom) && choix.Nom != nom)
            {
                if (!FormeDuNom.IsMatch(choix.Nom)) return ResultatRemodelage.Refuse("nom_forme", personnage);
                string? pourquoi = donnees.NomRefuse(choix.Nom, compteDuPerso);
                if (pourquoi != null) return ResultatRemodelage.Refuse("nom_refuse", personnage);
                nouveauNom = choix.Nom;
            }

            var changes = new List<string>();
            ResultatChangementClasse? rc = null;
            if (nouvelleClasse != classe)
            {
                rc = MoteurChangementClasse.Appliquer(c, personnage, nouvelleClasse, donnees);
                if (!rc.Fait) return ResultatRemodelage.Refuse(rc.Refus, personnage) with { Classe = rc };
                changes.Add("classe");
                tete = rc.Tete;
            }

            // Le visage : celui choisi s'il est permis et valable, sinon (classe ou sexe changé) le visage par défaut.
            int nouvelleTete = tete;
            int? choisie = !permis.HasFlag(ChangementsPermis.Visage) ? null
                : new[] { choix.Cosmetique, choix.Tete }.FirstOrDefault(x => x is int v && v > 0 && donnees.TeteValide(v, nouvelleClasse, nouveauSexe));
            if (choisie is int tc) nouvelleTete = tc;
            else if (nouveauSexe != sexe || !donnees.TeteValide(tete, nouvelleClasse, nouveauSexe))
                nouvelleTete = donnees.TeteParDefaut(nouvelleClasse, nouveauSexe);

            IReadOnlyList<long>? couleurs = permis.HasFlag(ChangementsPermis.Couleurs) && choix.Couleurs is { Count: > 0 } cc ? cc : null;
            bool aspectChange = nouveauSexe != sexe || nouvelleTete != tete || couleurs != null;

            using var transaction = c.BeginTransaction();
            try
            {
                if (aspectChange || nouveauNom != null)
                {
                    using var ecrire = c.CreateCommand();
                    ecrire.Transaction = transaction;
                    ecrire.CommandText = "UPDATE Characters SET Sex = $sexe, HeadId = $tete, Name = $nom" +
                                         (aspectChange ? ", Look = $aspect" : "") + " WHERE Id = $id;";
                    ecrire.Parameters.AddWithValue("$sexe", nouveauSexe);
                    ecrire.Parameters.AddWithValue("$tete", nouvelleTete);
                    ecrire.Parameters.AddWithValue("$nom", nouveauNom ?? nom);
                    if (aspectChange)
                        ecrire.Parameters.AddWithValue("$aspect", donnees.AspectAvecCouleurs(nouvelleClasse, nouveauSexe, nouvelleTete, couleurs, personnage) ?? "");
                    ecrire.Parameters.AddWithValue("$id", personnage);
                    ecrire.ExecuteNonQuery();
                    if (nouveauSexe != sexe) changes.Add("sexe");
                    if (nouvelleTete != tete) changes.Add("visage");
                    if (couleurs != null) changes.Add("couleurs");
                    if (nouveauNom != null) changes.Add("nom");
                }
                Remodelage.Effacer(c, personnage, transaction);
                transaction.Commit();
            }
            catch (Exception ex)
            {
                try { transaction.Rollback(); } catch (Exception) { }
                Console.WriteLine($"[Classe] Remodelage de {personnage} : apparence non écrite ({ex.Message}).");
                return ResultatRemodelage.Refuse("erreur", personnage) with { Classe = rc };
            }

            return new ResultatRemodelage
            {
                Fait = true, Personnage = personnage, Classe = rc, NouveauNom = nouveauNom, Sexe = nouveauSexe,
                Tete = nouvelleTete, ClasseFinale = nouvelleClasse, Changes = changes,
            };
        }
    }

    /// <summary>Les données du remodelage prises dans le jeu (têtes, aspects, noms interdits).</summary>
    public sealed class DonneesRemodelageDuJeu : IDonneesRemodelage
    {
        public static readonly DonneesRemodelageDuJeu Instance = new();
        private readonly DonneesClasseDuJeu _base = DonneesClasseDuJeu.Instance;

        public bool Jouable(int classe, int sexe) => _base.Jouable(classe, sexe);
        public int TeteParDefaut(int classe, int sexe) => _base.TeteParDefaut(classe, sexe);
        public string Aspect(int classe, int sexe, int tete, long personnage) => _base.Aspect(classe, sexe, tete, personnage);
        public IReadOnlyCollection<int> SortsDeLaClasse(int classe) => _base.SortsDeLaClasse(classe);
        public string Conditions(int modele) => _base.Conditions(modele);
        public int Capital(int niveau) => _base.Capital(niveau);

        public bool TeteValide(int tete, int classe, int sexe) => HeadTable.IsValidAtCreation(tete, classe, sexe);

        public string AspectAvecCouleurs(int classe, int sexe, int tete, IReadOnlyList<long>? couleurs, long personnage)
        {
            var propres = couleurs?.Where(x => x >= 0).ToList();
            return Convert.ToHexString(BreedLookTable.BuildLook(classe, sexe, tete, propres is { Count: > 0 } ? propres : null, personnage));
        }

        public string? NomRefuse(string nom, long compte)
        {
            if (DatabaseManager.CharacterNameTaken(nom)) return "pris";
            if (Admin.OuvertureDuServeur.PseudosReserves.Refus(nom, compte) is { } r) return r;
            if (Admin.StaffDuJeu.NomsInterdits.Juger(nom, compte) is { } i) return i.Motif;
            return null;
        }
    }
}
