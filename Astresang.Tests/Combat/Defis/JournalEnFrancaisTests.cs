using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Astresang.World.Fights;
using Xunit;
using W = Astresang.Server.Handlers.ChallengeWatcher;

namespace Astresang.Tests.Combat.Defis
{
    /// <summary>
    /// Étape D1b-109 : les lignes du journal lues par le bot sont en français. Un défi raté parce que le
    /// personnage est poussé écrivait « déplacé (empuje) » (3e tour de D1a-82) ; toute la famille (genre du
    /// déplacement, origine des dégâts, mode de dégâts, ce qu'un envoûtement change d'un sort, état du combat,
    /// fin d'un raid) passe par une seule table, <c>datos/mots_du_journal.json</c>, avec repli dans le code.
    /// </summary>
    [Collection("Défis")]
    public sealed class JournalEnFrancaisTests : IDisposable
    {
        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public JournalEnFrancaisTests()
        {
            _ecoute = new TcpListener(IPAddress.Loopback, 0);
            _ecoute.Start();
            _client = new TcpClient();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _stream = _serveur.GetStream();
            Challenges.Initialize();
        }

        public void Dispose()
        {
            MotsDuJournal.CheminForce = null;
            _stream.Dispose();
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
        }

        private const string Empuje = "P", Teletransporte = "TP", Intercambio = "MS";

        /// <summary>Le motif de la fiche du bot (combat-defis-boss-0014), partie française.</summary>
        private const string MotifFiche = @"\[Défis\] « Rester planté là » ÉCHOUÉ : .* déplacé \((poussée|téléportation|échange)\) par ";

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100, Name = "f" + id,
            MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, MonsterId = monstre,
        };

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        /// <summary>Ce que le serveur écrit sur la console pendant <paramref name="faire"/>.</summary>
        private static async Task<string> Console_(Func<Task> faire)
        {
            var avant = Console.Out;
            var lu = new StringWriter();
            Console.SetOut(TextWriter.Synchronized(lu));
            try { await faire(); }
            finally { Console.SetOut(avant); }
            return lu.ToString();
        }

        [Fact]
        public async Task Un_defi_rate_par_une_poussee_ecrit_poussee_et_plus_empuje()
        {
            var ennemi = Combattant(-1, 1, 200, 3306);
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            fight.AddPlayer(joueur);
            fight.AddOpponent(ennemi);
            fight.ChallengesFixed.Add((1267, 0, 0));

            string journal = await Console_(async () =>
            {
                FightEvents.AvisarSaltaPor(fight, joueur, Empuje, ennemi);   // le monstre pousse le personnage
                await W.TurnEndedAsync(_stream, fight, joueur);
            });

            Assert.Contains(1267, fight.ChallengesBroken);
            // Le nom du défi vient des textes du client (« Rester planté là » sur le serveur ; sans client, le
            // nom du catalogue) : la fin de la ligne, elle, est toujours la même.
            string nom = Challenges.Get(1267)!.NomJournal;
            Assert.Contains($"[Défis] « {nom} » ÉCHOUÉ : f10 déplacé (poussée) par f-1.", journal);
            Assert.Matches(MotifFiche.Replace("Rester planté là", Regex.Escape(nom)), journal);
            Assert.DoesNotContain("empuje", journal);
        }

        [Theory]
        [InlineData(Empuje, "poussée")]
        [InlineData(Teletransporte, "téléportation")]
        [InlineData(Intercambio, "échange")]
        public void Les_trois_genres_de_deplacement_ont_leur_mot_francais(string disparador, string mot)
        {
            string? tipo = W.TipoDeDesplazamiento(disparador);
            Assert.NotNull(tipo);
            string ligne = W.LineaDesplazado(Combattant(10, 0, 300), tipo!, Combattant(-1, 1, 200));
            Assert.Equal($"f10 déplacé ({mot}) par f-1", ligne);
            Assert.Matches(MotifFiche, "[Défis] « Rester planté là » ÉCHOUÉ : " + ligne + ".");
        }

        [Fact]
        public void Les_mots_de_l_origine_des_degats_gardent_les_motifs_des_fiches()
        {
            // Les fiches cherchent « Poison (automatique) » et « , Direct, » : ces deux mots ne changent pas.
            Assert.Equal("Poison", MotsDuJournal.Mot(MotsDuJournal.OrigineDegats, DamageSource.Poison));
            Assert.Equal("Direct", MotsDuJournal.Mot(MotsDuJournal.OrigineDegats, DamageSource.Direct));
            Assert.Equal("Renvoi", MotsDuJournal.Mot(MotsDuJournal.OrigineDegats, DamageSource.Reflection));
            Assert.Equal("dégâts subis", MotsDuJournal.Mot(MotsDuJournal.ModeDegats, EffectEngine.ModoDeDano.DanoSufrido));
            Assert.Equal("portée maximale", MotsDuJournal.Mot(MotsDuJournal.AspectSort, SpellAspect.AlcanceMaximo));
            Assert.Equal("en cours", MotsDuJournal.Mot(MotsDuJournal.EtatCombat, FightState.Ongoing));
            Assert.Equal("temps écoulé", MotsDuJournal.Mot(MotsDuJournal.FinRaid, RaidInstance.Ending.TimeUp));
        }

        [Fact]
        public void Chaque_valeur_interne_a_son_mot_dans_le_code_et_dans_le_fichier()
        {
            void Toutes<T>(string table) where T : struct, Enum
            {
                foreach (string nom in Enum.GetNames<T>())
                    Assert.True(MotsDuJournal.Connus[table].ContainsKey(nom), $"{table} : pas de repli pour {nom}");
            }
            Toutes<DamageSource>(MotsDuJournal.OrigineDegats);
            Toutes<EffectEngine.ModoDeDano>(MotsDuJournal.ModeDegats);
            Toutes<SpellAspect>(MotsDuJournal.AspectSort);
            Toutes<FightState>(MotsDuJournal.EtatCombat);
            Toutes<RaidInstance.Ending>(MotsDuJournal.FinRaid);
            foreach (string d in new[] { Empuje, Teletransporte, Intercambio })
                Assert.True(MotsDuJournal.Connus[MotsDuJournal.Deplacement].ContainsKey(W.TipoDeDesplazamiento(d)!));

            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Racine(), "datos", MotsDuJournal.Fichier)));
            foreach (var (table, mots) in MotsDuJournal.Connus)
            {
                Assert.True(doc.RootElement.TryGetProperty(table, out var t), $"il manque la table {table}");
                foreach (var (nom, repli) in mots)
                {
                    Assert.True(t.TryGetProperty(nom, out var mot), $"{table} : il manque {nom}");
                    Assert.Equal(repli, mot.GetString());   // le fichier et le repli disent la même chose
                }
            }
        }

        [Fact]
        public void Le_fichier_passe_devant_le_repli_et_un_nom_inconnu_reste_tel_quel()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "D1b-109-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            try
            {
                string fichier = Path.Combine(dossier, MotsDuJournal.Fichier);
                File.WriteAllText(fichier, "{ \"deplacement\": { \"empuje\": \"poussée (essai)\" } }");
                MotsDuJournal.CheminForce = fichier;
                Assert.Equal("poussée (essai)", MotsDuJournal.Mot(MotsDuJournal.Deplacement, "empuje"));
                Assert.Equal("téléportation", MotsDuJournal.Mot(MotsDuJournal.Deplacement, "teletransporte"));   // repli
                Assert.Equal("inconnu", MotsDuJournal.Mot(MotsDuJournal.Deplacement, "inconnu"));

                MotsDuJournal.CheminForce = Path.Combine(dossier, "absent.json");
                Assert.Equal("poussée", MotsDuJournal.Mot(MotsDuJournal.Deplacement, "empuje"));

                File.WriteAllText(fichier, "{ abîmé");
                MotsDuJournal.CheminForce = fichier;
                Assert.Equal("poussée", MotsDuJournal.Mot(MotsDuJournal.Deplacement, "empuje"));
            }
            finally
            {
                MotsDuJournal.CheminForce = null;
                try { Directory.Delete(dossier, true); } catch (IOException) { }
            }
        }
    }
}
