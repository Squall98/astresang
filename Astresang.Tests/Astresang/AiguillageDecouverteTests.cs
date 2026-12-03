using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-71 : la découverte des routes de l'aiguillage. Avant, le drapeau « découvert » était
    /// levé avant l'inscription des routes : un second message arrivé pendant la lecture trouvait une
    /// table à moitié vide et partait « inconnu » (PasAMoi). Chaque test a son propre registre : rien
    /// ne dépend de l'ordre des autres tests.
    /// </summary>
    public sealed class AiguillageDecouverteTests
    {
        private static (byte[] Payload, string Str) Trame(string type)
        {
            string s = "\n\u0013type.ankama.com/" + type + "\u0012\u0002\b\u0001";
            return (Encoding.UTF8.GetBytes(s), s);
        }

        private static GameSession Session()
        {
            var s = GameSession.SinSocket();
            s.BindAccount(4242, 1);
            s.State.CharacterId = 777001;
            s.EnterWorld();
            return s;
        }

        private static RouteMessage Route(string type, List<string>? recus = null)
            => new(type, "essai " + type, c =>
            {
                if (recus != null) lock (recus) recus.Add(c.Type);
                return Task.CompletedTask;
            });

        private static Task<Aiguillage.Issue> Envoyer(RegistreRoutes registre, string type)
        {
            var (p, s) = Trame(type);
            var session = Session();
            return Task.Run(async () =>
            {
                using (SessionContext.Push(session))
                    return await Aiguillage.TraiterAsync(registre, session, null, p, s);
            });
        }

        [Fact]
        public async Task Un_second_message_pendant_la_decouverte_attend_au_lieu_de_partir_inconnu()
        {
            // Le premier message lance la lecture ; elle s'arrête (porte fermée) après la première route.
            // Le second message, pour la seconde route, arrive à ce moment-là : il doit attendre la fin et
            // être traité. L'ancien code le rendait aussitôt « PasAMoi » (drapeau déjà levé).
            using var lectureCommencee = new ManualResetEventSlim();
            using var porte = new ManualResetEventSlim();
            var recus = new List<string>();
            IEnumerable<RouteMessage> Source()
            {
                yield return Route("zda", recus);
                lectureCommencee.Set();
                porte.Wait(TimeSpan.FromSeconds(30));
                yield return Route("zdb", recus);
            }
            var registre = new RegistreRoutes(Source);

            var premier = Envoyer(registre, "zda");
            Assert.True(lectureCommencee.Wait(TimeSpan.FromSeconds(30)));
            var second = Envoyer(registre, "zdb");

            await Task.Delay(300);
            Assert.False(second.IsCompleted);          // il attend la fin de la lecture
            Assert.False(registre.EstDecouvert);       // drapeau toujours baissé tant que tout n'est pas inscrit

            porte.Set();
            Assert.Equal(Aiguillage.Issue.Traite, await second);
            Assert.Equal(Aiguillage.Issue.Traite, await premier);
            Assert.True(registre.EstDecouvert);
            Assert.Equal(new[] { "zda", "zdb" }, recus.OrderBy(x => x).ToArray());
        }

        [Fact]
        public async Task Seize_premiers_messages_simultanes_sont_tous_traites_et_la_lecture_faite_une_fois()
        {
            int lectures = 0;
            var recus = new List<string>();
            var types = Enumerable.Range(0, 16).Select(i => "zdc" + (char)('a' + i)).ToList();
            IEnumerable<RouteMessage> Source()
            {
                Interlocked.Increment(ref lectures);
                foreach (var t in types)
                {
                    Thread.Sleep(5);                    // une lecture lente, comme au démarrage
                    yield return Route(t, recus);
                }
            }
            var registre = new RegistreRoutes(Source);

            using var depart = new ManualResetEventSlim();
            var envois = types.Select(t => Task.Run(async () => { depart.Wait(); return await Envoyer(registre, t); })).ToList();
            depart.Set();
            var issues = await Task.WhenAll(envois);

            Assert.All(issues, i => Assert.Equal(Aiguillage.Issue.Traite, i));
            Assert.Equal(1, lectures);
            Assert.Equal(types.OrderBy(x => x), recus.OrderBy(x => x));

            // Ensuite, le chemin de chaque message ne relit rien.
            Assert.Equal(Aiguillage.Issue.Traite, await Envoyer(registre, types[0]));
            Assert.Equal(1, lectures);
        }

        [Fact]
        public void Une_lecture_ratee_ne_garde_rien_et_se_refait()
        {
            int essais = 0;
            IEnumerable<RouteMessage> Source()
            {
                essais++;
                yield return Route("zdd");
                if (essais == 1) throw new InvalidOperationException("classe cassée");
                yield return Route("zde");
            }
            var registre = new RegistreRoutes(Source);

            Assert.Throws<InvalidOperationException>(() => registre.Decouvrir());
            Assert.False(registre.EstDecouvert);
            Assert.True(registre.EstVide);              // rien de la lecture à moitié faite

            registre.Decouvrir();
            Assert.True(registre.EstDecouvert);
            Assert.Equal(new[] { "zdd", "zde" }, registre.Toutes().Select(r => r.Type).ToArray());
        }

        [Fact]
        public void Une_route_en_double_refuse_a_chaque_lecture_sans_rien_laisser()
        {
            var registre = new RegistreRoutes(() => new[] { Route("zdf"), Route("zdg"), new RouteMessage("zdf", "autre", _ => Task.CompletedTask) });
            Assert.Throws<InvalidOperationException>(() => registre.Decouvrir());
            Assert.True(registre.EstVide);
            Assert.Throws<InvalidOperationException>(() => registre.Decouvrir());   // toujours bruyant, jamais à moitié
            Assert.False(registre.EstDecouvert);
        }

        [Fact]
        public void Une_route_inscrite_a_la_main_garde_sa_place_si_la_lecture_rate()
        {
            var registre = new RegistreRoutes(() => new[] { Route("zdh"), Route("zdi") });
            registre.Inscrire(new RouteMessage("zdi", "à la main", _ => Task.CompletedTask));
            Assert.Throws<InvalidOperationException>(() => registre.Decouvrir());
            var restent = registre.Inscrites();
            Assert.Single(restent);
            Assert.Equal("à la main", restent[0].Role);
        }

        [Fact]
        public async Task Lire_la_table_pendant_sa_propre_decouverte_ne_bloque_pas()
        {
            RegistreRoutes? registre = null;
            int vues = -1;
            IEnumerable<RouteMessage> Source()
            {
                yield return Route("zdj");
                vues = registre!.Toutes().Count;                 // même fil : pas d'attente sur soi-même
                yield return Route("zdk");
            }
            registre = new RegistreRoutes(Source);
            var t = Task.Run(() => registre.Decouvrir());
            Assert.Same(t, await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(10))));
            Assert.Equal(0, vues);                               // lu avant l'inscription (tout est lu d'abord)
            Assert.Equal(2, registre.Toutes().Count);
        }

        [Fact]
        public void Les_routes_du_serveur_se_decouvrent_sans_double_et_comprennent_la_banque()
        {
            var registre = new RegistreRoutes(() => Aiguillage.RoutesDeclarees(typeof(Aiguillage).Assembly));
            registre.Decouvrir();
            var codes = registre.Toutes().Select(r => r.Type).ToHashSet();
            foreach (var r in new Server.Ajouts.Echange.RoutesBanqueEchange().Messages())
                Assert.Contains(r.Type.Replace("type.ankama.com/", ""), codes);
        }

        [Fact]
        public void Les_phrases_de_la_banque_viennent_du_fichier_et_ont_un_repli()
        {
            string livre = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "datos", TextesBanque.Fichier);
            Assert.True(File.Exists(livre), livre);
            using var doc = JsonDocument.Parse(File.ReadAllText(livre));
            foreach (string langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (string cle in TextesBanque.Cles)
                    Assert.True(phrases.TryGetProperty(cle, out _), $"{langue}.{cle} manque");
            }

            Assert.Equal("Ouvrir votre coffre coûte 12 kamas et vous n'en avez pas assez.", Banque.TextePasAssez(12, "fr"));
            Assert.Equal("Opening your bank costs 12 kamas and you do not have enough.", Banque.TextePasAssez(12, "en"));
            Assert.Equal("Abrir tu cofre cuesta 12 kamas y no tienes bastantes.", Banque.TextePasAssez(12, "es"));
            Assert.StartsWith("Ouvrir votre coffre", Banque.TextePasAssez(12, "de"));    // langue inconnue : français
            Assert.StartsWith("Ouvrir votre coffre", Banque.TextePasAssez(12, null));
            Assert.Equal("cle.inconnue", TextesBanque.Get("fr", "cle.inconnue"));
        }

        [Fact]
        public void Un_fichier_de_phrases_abime_ou_absent_prend_le_repli()
        {
            string dossier = Path.Combine(Path.GetTempPath(), "d1b71-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            string f = Path.Combine(dossier, TextesBanque.Fichier);
            try
            {
                File.WriteAllText(f, "{ pas du json");
                TextesBanque.CheminForce = f;
                Assert.Equal("Opening your bank costs 3 kamas and you do not have enough.", TextesBanque.Get("en", "ouverture.pas_assez", 3));
                File.WriteAllText(f, "{\"fr\":{\"ouverture.pas_assez\":\"Coffre : {0} kamas, pas assez.\"}}");
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddSeconds(5));
                Assert.Equal("Coffre : 3 kamas, pas assez.", TextesBanque.Get("fr", "ouverture.pas_assez", 3));
                Assert.Equal("Coffre : 3 kamas, pas assez.", TextesBanque.Get("en", "ouverture.pas_assez", 3));   // langue absente : français du fichier
            }
            finally
            {
                TextesBanque.CheminForce = null;
                try { Directory.Delete(dossier, true); } catch { }
            }
        }
    }
}
