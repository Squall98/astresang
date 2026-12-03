using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Carac = Astresang.Server.Network.ConnectionProtocol.Stat;

namespace Astresang.Server.Ajouts.Prereglages
{
    /// <summary>
    /// Les gestes de la fiche d'un ensemble, qui n'étaient qu'écoutés (étape D1b-133, INV-263) :
    ///
    ///   ify  objet posé ou retiré      → iic { f2 iia { f2 caractéristiques, f3 aspects }, f4 réussi }
    ///   iha  points de caractéristiques → ijd { f1 caractéristiques, f3 réussi }
    ///   igy  sorts et cases            → ija { f1 réussi }
    ///   ihg  tenue liée                → ihu { f1 réussi, f2 aspects }
    ///   ifg  « mon personnage »        → ifz { f1 ihr du personnage tel qu'il est }
    ///
    /// Comme dans le jeu, ces gestes sont un brouillon : « Sauvegarder » (ihs) les garde, « Annuler » (igo) les
    /// oublie. « Équiper » remet les objets, les points, les sorts et la tenue gardés.
    /// </summary>
    internal static class FichePrereglage
    {
        internal const string PoserObjet = "ify", ReponseObjet = "iic";
        internal const string PlacerPoints = "iha", ReponsePoints = "ijd";
        internal const string ChoisirSorts = "igy", ReponseSorts = "ija";
        internal const string LierTenue = "ihg", ReponseTenue = "ihu";
        internal const string EtatDuMoment = "ifz";

        private static readonly ConcurrentDictionary<(long Personnage, string Uuid), Prereglage> Brouillons = new();

        internal static bool AUnBrouillon(long personnage, string uuid) => Brouillons.ContainsKey((personnage, uuid));

        internal static void Oublier(long personnage, string uuid) => Brouillons.TryRemove((personnage, uuid), out _);

        internal static void OublierTout(long personnage)
        {
            foreach (var cle in Brouillons.Keys.Where(k => k.Personnage == personnage)) Brouillons.TryRemove(cle, out _);
        }

        /// <summary>La copie de travail de la fiche : le brouillon, sinon l'ensemble gardé. Null : pas à lui.</summary>
        internal static Prereglage? EnTravail(long personnage, string uuid)
        {
            if (uuid.Length == 0) return null;
            var garde = MagasinPrereglages.Un(personnage, uuid);
            if (garde == null) return null;
            // Le nom, l'icône et l'étoile sont gardés à chaque geste : ils viennent toujours de la base.
            return Brouillons.TryGetValue((personnage, uuid), out var b)
                ? garde with { Objets = b.Objets, Points = b.Points, Sorts = b.Sorts, Tenue = b.Tenue }
                : garde;
        }

        internal static void Noter(Prereglage p) => Brouillons[(p.Personnage, p.Uuid)] = p;

        /// <summary>« Sauvegarder » : garde le brouillon ou actualise la date de l'ensemble sans brouillon.</summary>
        internal static bool Garder(long personnage, string uuid)
        {
            if (!Brouillons.TryGetValue((personnage, uuid), out var p)) return MagasinPrereglages.Toucher(personnage, uuid);
            if (!MagasinPrereglages.ChangerContenu(p)) return false;
            Oublier(personnage, uuid);
            return true;
        }

        // ─── Les réponses ───────────────────────────────────────────────────────────────

        internal static byte[] Aspects(byte[]? aspect)
        {
            var igs = Pb.New();
            if (aspect is { Length: > 0 }) igs.Bytes(1, aspect).Bytes(3, aspect);
            else igs.EmptyMsg(1).EmptyMsg(3);
            return igs.Build();
        }

        /// <summary>iic ; échec : iic { } (le jeu ne change rien). Réussi, les aspects sont obligatoires.</summary>
        internal static byte[] ObjetPose(Prereglage? p, EtatDuPersonnage? etat, byte[]? aspect)
            => p == null ? Array.Empty<byte>()
                : Pb.New().Msg(2, Pb.New().Bytes(2, ContenuPrereglage.Caracteristiques(p, etat)).Bytes(3, Aspects(aspect)))
                          .Var(4, 1).Build();

        /// <summary>ijd ; échec : ijd { }.</summary>
        internal static byte[] PointsPlaces(Prereglage? p, EtatDuPersonnage? etat)
            => p == null ? Array.Empty<byte>()
                : Pb.New().Bytes(1, ContenuPrereglage.Caracteristiques(p, etat)).Var(3, 1).Build();

        internal static byte[] SortsChoisis(bool fait) => fait ? Pb.New().Var(1, 1).Build() : Array.Empty<byte>();

        internal static byte[] TenueLiee(bool fait, byte[]? aspect)
            => fait ? Pb.New().Var(1, 1).Bytes(2, Aspects(aspect)).Build() : Array.Empty<byte>();

        // ─── Les gestes ─────────────────────────────────────────────────────────────────

        internal static async Task PoserAsync(ContexteMessage m, long personnage, byte[]? corps, long id, byte[]? aspect)
        {
            var p = EnTravail(personnage, ServicePrereglages.LireTexte(corps, 1));
            var geste = ContenuPrereglage.GesteDEquipement(corps);
            Prereglage? apres = null;
            if (p != null && geste is { } g)
            {
                var objet = g.Uid == 0 ? null : Equipment.ByUid(g.Uid);
                if (g.Uid == 0 || objet != null)
                {
                    apres = p with { Objets = ContenuPrereglage.ApresLeGeste(p.Objets, g.Position, g.Uid, objet?.Template ?? 0) };
                    Noter(apres);
                }
            }
            Console.WriteLine(apres == null
                ? $"[Préréglages] Perso {personnage} : objet de la fiche refusé."
                : $"[Préréglages] Perso {personnage} : « {apres.Nom} » a {apres.Objets.Count} objet(s) (brouillon).");
            var etat = apres == null ? null : EtatDuPersonnage.DeLaSession();
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseObjet, ObjetPose(apres, etat, aspect), id));
        }

        internal static async Task PointsAsync(ContexteMessage m, long personnage, byte[]? corps, long id)
        {
            var p = EnTravail(personnage, ServicePrereglages.LireTexte(corps, 1));
            var points = ContenuPrereglage.PointsDemandes(corps);
            Prereglage? apres = null;
            EtatDuPersonnage? etat = null;
            if (p != null && points != null)
            {
                etat = EtatDuPersonnage.DeLaSession();
                long cout = ContenuPrereglage.Cout(points, etat.Classe, BreedStatCost.PriceOf, etat.Capital);
                if (cout >= 0 && cout <= etat.Capital)
                {
                    apres = p with { Points = points };
                    Noter(apres);
                }
            }
            Console.WriteLine(apres == null
                ? $"[Préréglages] Perso {personnage} : points de la fiche refusés."
                : $"[Préréglages] Perso {personnage} : « {apres.Nom} », points {ContenuPrereglage.EcrirePoints(apres.Points)} (brouillon).");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponsePoints, PointsPlaces(apres, etat), id));
        }

        internal static async Task SortsAsync(ContexteMessage m, long personnage, byte[]? corps, long id)
        {
            var p = EnTravail(personnage, ServicePrereglages.LireTexte(corps, 3));
            var sorts = ContenuPrereglage.SortsDemandes(corps);
            bool fait = p != null && sorts != null;
            if (fait) Noter(p! with { Sorts = sorts });
            Console.WriteLine(fait
                ? $"[Préréglages] Perso {personnage} : « {p!.Nom} », {sorts!.Count} sort(s) (brouillon)."
                : $"[Préréglages] Perso {personnage} : sorts de la fiche refusés.");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseSorts, SortsChoisis(fait), id));
        }

        /// <summary>ihg { f1 tenue (absente : plus de tenue), f2 uuid }.</summary>
        internal static async Task TenueAsync(ContexteMessage m, long personnage, byte[]? corps, long id, byte[]? aspect)
        {
            var p = EnTravail(personnage, ServicePrereglages.LireTexte(corps, 2));
            string tenue = ServicePrereglages.LireTexte(corps, 1);
            bool fait = p != null && (tenue.Length == 0 || Tenues.MagasinTenues.Une(personnage, tenue) != null);
            if (fait) Noter(p! with { Tenue = tenue });
            Console.WriteLine(fait
                ? $"[Préréglages] Perso {personnage} : « {p!.Nom} », tenue {(tenue.Length > 0 ? tenue : "aucune")} (brouillon)."
                : $"[Préréglages] Perso {personnage} : tenue de la fiche refusée.");
            await m.EnvoyerAsync(ConnectionProtocol.Answer(ReponseTenue, TenueLiee(fait, aspect), id));
        }

        // ─── « Équiper » ────────────────────────────────────────────────────────────────

        internal sealed record Repartition(IReadOnlyDictionary<int, int> Points, int Restants, long Prix);

        internal static bool PreparerPoints(Prereglage p, SessionState e, out Repartition? repartition, out long prixRefuse)
        {
            repartition = null;
            prixRefuse = 0;
            if (p.Points == null) return true;

            var avant = new Dictionary<int, int>
            {
                { Carac.Strength, e.StatStrength }, { Carac.Vitality, e.StatVitality }, { Carac.Wisdom, e.StatWisdom },
                { Carac.Chance, e.StatChance }, { Carac.Agility, e.StatAgility }, { Carac.Intelligence, e.StatIntelligence },
            };
            var points = avant.Keys.ToDictionary(c => c, c => p.Points.GetValueOrDefault(c));
            if (avant.All(x => points[x.Key] == x.Value)) return true;

            long capital = EtatDuPersonnage.CapitalDuNiveau(e.CharacterLevel);
            long cout = ContenuPrereglage.Cout(p.Points, e.Breed, BreedStatCost.PriceOf, capital);
            if (cout < 0 || cout > capital) return false;

            long prix = avant.Any(x => points[x.Key] < x.Value)
                ? Math.Max(0, Reglages.ReglagesServeur.Entier("caracteristiques.remise_prix")) : 0;
            if (e.Kamas < prix)
            {
                prixRefuse = prix;
                return false;
            }

            repartition = new Repartition(points, (int)(capital - cout), prix);
            return true;
        }

        internal static void Repartir(SessionState e, Repartition r)
        {
            e.StatStrength = r.Points[Carac.Strength];
            e.StatVitality = r.Points[Carac.Vitality];
            e.StatWisdom = r.Points[Carac.Wisdom];
            e.StatChance = r.Points[Carac.Chance];
            e.StatAgility = r.Points[Carac.Agility];
            e.StatIntelligence = r.Points[Carac.Intelligence];
            e.CharacterRemainingPoints = r.Restants;
            e.Kamas -= r.Prix;
        }

        /// <summary>
        /// Les sorts de l'ensemble que ce personnage peut avoir : les variantes de ses paires ouvertes à son
        /// niveau, et ses sorts connus. Le reste est ignoré.
        /// </summary>
        internal static (List<int> Variantes, List<(int Case, int Sort)> Barre) SortsPermis(
            IReadOnlyDictionary<int, IReadOnlyList<int>> voulus,
            IReadOnlyCollection<(int Paire, int Sort)> connus,
            Func<int, (int Id, int Base, int Variante)?> paireDe,
            Func<int, bool> ouvert)
        {
            var paires = connus.Select(c => c.Paire).ToHashSet();
            var aLui = connus.Select(c => c.Sort).ToHashSet();
            var variantes = new List<int>();
            var dejaPrise = new HashSet<int>();
            foreach (int sort in voulus.Keys.OrderBy(s => s))
            {
                if (paireDe(sort) is not { } paire || !paires.Contains(paire.Id) || !ouvert(sort) || !dejaPrise.Add(paire.Id)) continue;
                if (!aLui.Contains(sort)) variantes.Add(sort);
                aLui.Remove(paire.Base);
                aLui.Remove(paire.Variante);
                aLui.Add(sort);
            }
            var barre = new Dictionary<int, int>();
            foreach (var (sort, cases) in voulus.OrderBy(s => s.Key))
            {
                if (!aLui.Contains(sort)) continue;
                foreach (int c in cases) barre[c] = sort;
            }
            return (variantes, barre.OrderBy(b => b.Key).Select(b => (b.Key, b.Value)).ToList());
        }

        internal static async Task AppliquerSortsAsync(ContexteMessage m, Prereglage p)
        {
            if (p.Sorts == null || p.Sorts.Count == 0) return;
            var e = SessionContext.State;
            var connus = SpellTable.KnownFor(e.Breed, e.CharacterLevel, SpellChoices.Chosen)
                                   .Select(k => (k.PairId, k.SpellId)).ToList();
            var (variantes, barre) = SortsPermis(p.Sorts, connus,
                sort => SpellTable.PairOf(sort) is { } paire ? (paire.Id, paire.Base, paire.Variant) : null,
                sort => SpellTable.GradeFor(sort, e.CharacterLevel) > 0);

            var voulue = barre.ToDictionary(b => b.Case, b => b.Sort);
            bool barreChange = voulue.Count > 0
                && (SpellChoices.Bar.Count != voulue.Count
                    || voulue.Any(b => !SpellChoices.Bar.TryGetValue(b.Key, out int la) || la != b.Value));
            if (variantes.Count == 0 && !barreChange) return;

            foreach (int sort in variantes)
            {
                if (!SpellChoices.Choose(sort)) continue;
                await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Hng,
                    ConnectionProtocol.BuildSpellSwapped(sort, SpellTable.GradeFor(sort, e.CharacterLevel))));
            }
            if (barreChange)
            {
                foreach (int c in SpellChoices.Bar.Keys.Where(c => !voulue.ContainsKey(c)).ToList()) SpellChoices.PutInBar(c, 0);
                foreach (var (c, sort) in voulue) SpellChoices.PutInBar(c, sort);
            }
            await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Hms, ConnectionProtocol.BuildSpellList(e.Breed, e.CharacterLevel, m.Session.AccountId)));
            await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Itg, ConnectionProtocol.BuildSpellBar(e.Breed, e.CharacterLevel, m.Session.AccountId)));
            Console.WriteLine($"[Préréglages] Perso {e.CharacterId} : sorts de « {p.Nom} » repris ({variantes.Count} variante(s), {voulue.Count} case(s)).");
        }

        internal static async Task AppliquerTenueAsync(ContexteMessage m, Prereglage p)
        {
            if (p.Tenue.Length == 0 || m.Stream == null) return;
            if (!await Tenues.ServiceTenues.PorterSiAutreAsync(p.Personnage, p.Tenue, 0)) return;
            Tenues.ServiceTenues.OterNonPossedes(p.Personnage);
            SessionContext.State.IsWardrobeDraftLoaded = false;
            if (DatabaseManager.GetCharacterById(p.Personnage) is { } perso)
                await m.EnvoyerAsync(ConnectionProtocol.Push(Op.Lyt, ConnectionProtocol.BuildOutfits(perso)));
            await WardrobeHandler.AnnounceAsync(m.Stream, m.Session.AccountId);
            await WardrobeHandler.DiffuserAspectAsync(m.Session.AccountId);
        }
    }
}
