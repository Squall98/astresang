using System;
using System.Linq;
using System.Text;
using Astresang.Server.Ajouts.Prereglages;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-16 : les préréglages d'équipement (fenêtre « Ensembles »).</summary>
    [Collection("Prereglages")]
    public sealed class PrereglagesTests : IDisposable
    {
        private const long Perso = 990_016_001;

        public PrereglagesTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Nettoyer()
        {
            using var c = MagasinPrereglages.Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM prereglages WHERE Personnage = $p;";
            cmd.Parameters.AddWithValue("$p", Perso);
            cmd.ExecuteNonQuery();
        }

        [Fact]
        public void Le_renommage_trouve_l_uuid_et_le_nom_dans_les_deux_sens()
        {
            var connus = new System.Collections.Generic.HashSet<string> { "uuid-a" };
            var a = Astresang.Server.Network.Pb.New().Var(2, 0).Str(3, "uuid-a").Str(4, "Terre").Build();
            var b = Astresang.Server.Network.Pb.New().Str(3, "Terre").Str(4, "uuid-a").Build();
            var c = Astresang.Server.Network.Pb.New().Str(3, "uuid-z").Str(4, "Terre").Build();
            Assert.Equal(("uuid-a", "Terre"), ServicePrereglages.LireRenommage(a, connus));
            Assert.Equal(("uuid-a", "Terre"), ServicePrereglages.LireRenommage(b, connus));
            Assert.Equal(((string?)null, (string?)null), ServicePrereglages.LireRenommage(c, connus));
            Assert.Contains(ServicePrereglages.Routes, r => r.Op == ServicePrereglages.Renommer);
        }

        [Fact]
        public void Les_objets_s_ecrivent_et_se_relisent()
        {
            var objets = new[] { new ObjetPrereglage(3, 1_000_000_040, 2476), new ObjetPrereglage(5, 1_000_000_041, 2477) };
            var relus = MagasinPrereglages.Lire(MagasinPrereglages.Ecrire(objets));
            Assert.Equal(objets, relus);
            Assert.Empty(MagasinPrereglages.Lire(""));
            Assert.Single(MagasinPrereglages.Lire("x;1:2:3;4:5"));
        }

        [Fact]
        public void Deux_prereglages_se_gardent_se_renomment_et_se_suppriment()
        {
            var a = MagasinPrereglages.Creer(Perso, "uuid-a", "Ensemble A", 15, new[] { new ObjetPrereglage(3, 10, 2476) });
            var b = MagasinPrereglages.Creer(Perso, "uuid-b", "  ", 0, new[] { new ObjetPrereglage(0, 11, 2478), new ObjetPrereglage(6, 12, 2474) });
            var liste = MagasinPrereglages.De(Perso);
            Assert.Equal(new[] { "uuid-a", "uuid-b" }, liste.Select(p => p.Uuid));
            Assert.Equal("Ensemble", liste[1].Nom);       // nom vide : nom par défaut
            Assert.Equal(2, liste[1].Objets.Count);

            Assert.True(MagasinPrereglages.Renommer(Perso, "uuid-a", "Terre"));
            Assert.False(MagasinPrereglages.Renommer(Perso, "uuid-a", " "));
            Assert.False(MagasinPrereglages.Renommer(Perso + 1, "uuid-a", "Volé"));
            Assert.Equal("Terre", MagasinPrereglages.Un(Perso, "uuid-a")!.Nom);

            Assert.True(MagasinPrereglages.Supprimer(Perso, "uuid-b"));
            Assert.Single(MagasinPrereglages.De(Perso));
        }

        [Fact]
        public void Le_prereglage_part_avec_nom_date_uuid_et_equipement()
        {
            var p = new Prereglage("uuid-x", Perso, "Feu", 7, new[] { new ObjetPrereglage(5, 99, 2477) },
                                   new DateTime(2026, 11, 8, 7, 0, 0, DateTimeKind.Utc), 0);
            var champs = ProtoMessage.Parse(ServicePrereglages.Corps(p, null)).Fields.ToList();
            string Texte(int n) => Encoding.UTF8.GetString(champs.First(f => f.FieldNumber == n).BytesValue);
            Assert.Equal("Feu", Texte(4));
            Assert.Equal("uuid-x", Texte(10));                         // D1b-62 : l'identifiant lu par le jeu
            Assert.DoesNotContain(champs, f => f.FieldNumber == 9);    // f9 = tenue liée, jamais l'uuid
            Assert.True(DateTime.TryParse(Texte(6), out _));          // le client fait DateTime.Parse dessus
            Assert.Contains(champs, f => f.FieldNumber == 7);          // sorts (ihi) : jamais absents
            Assert.Equal(7, champs.First(f => f.FieldNumber == 2).VarIntValue);

            // D1b-133 : l'équipement est la table f5 (ls.ocn) ; f3 porte les caractéristiques (mm.okk).
            var entree = ProtoMessage.Parse(champs.Single(f => f.FieldNumber == 5).BytesValue).Fields.ToList();
            Assert.Equal(5, entree.First(f => f.FieldNumber == 1).VarIntValue);   // clé : l'emplacement
            var objet = ProtoMessage.Parse(entree.First(f => f.FieldNumber == 2).BytesValue).Fields.ToList();
            Assert.Equal(2477, objet.First(f => f.FieldNumber == 1).VarIntValue); // modèle
            Assert.Equal(99, objet.First(f => f.FieldNumber == 2).VarIntValue);   // uid
            Assert.Empty(champs.Single(f => f.FieldNumber == 3).BytesValue);      // sans points ni fiche : vide
        }

        [Fact]
        public void La_liste_est_une_table_uuid_vers_preregage()
        {
            var p = new Prereglage("uuid-y", Perso, "Eau", 0, Array.Empty<ObjetPrereglage>(), DateTime.UtcNow, 0);
            var entree = ProtoMessage.Parse(ServicePrereglages.Liste_(new[] { p }, null)).Fields.Single();
            var cle = ProtoMessage.Parse(entree.BytesValue).Fields.First(f => f.FieldNumber == 1);
            Assert.Equal("uuid-y", Encoding.UTF8.GetString(cle.BytesValue));
        }
    }
}
