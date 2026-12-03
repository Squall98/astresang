using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Alterations
{
    /// <summary>Ce que donne une pose : refusée (avec pourquoi), ou posée, avec ce que le plafond a fait partir.</summary>
    public sealed record ResultatAlteration(bool Ok, string Raison, AlterationPosee? Posee, IReadOnlyList<AlterationPosee> Remplacees)
    {
        internal static ResultatAlteration Non(string raison) => new(false, raison, null, Array.Empty<AlterationPosee>());
    }

    /// <summary>
    /// Les altérations des personnages (étape D1b-286, DV.206 et DV.210) : le magasin en mémoire (lu en base au premier
    /// besoin), la pose et le retrait avec leurs messages, l'expiration (heure de fin, combats, victoires, défaites)
    /// et le plafond par catégorie.
    /// </summary>
    /// <remarks>
    /// <para>Pose : <c>lzs</c> au personnage s'il est en jeu ; retrait (fin, plafond, staff) : <c>lzo</c> ; entrée dans
    /// le monde : <c>lzp</c> avec toute la liste. Les altérations de source <see cref="SourceMalus"/> sont tenues par
    /// l'icône des sanctions (<c>Identite\IconeMalus</c>) : elles ne se décomptent pas ici et ne comptent ni dans le
    /// plafond ni dans les effets (le malus des sanctions a son propre taux).</para>
    /// <para>Les combats ne comptent que contre des monstres (un défi ou le Kolizéum ne décompte rien) ; un combat
    /// compte pour tous, une victoire pour les gagnants, une défaite pour les perdants.</para>
    /// </remarks>
    public static class ServiceAlterations
    {
        internal const string SourceMalus = "malus", SourceStaff = "staff";
        internal const string CleActif = "alterations.actif";
        internal const string ClePlafonds = "alterations.plafonds";
        internal const string CleSecondes = "alterations.secondes";
        /// <summary>Supposé (rien dans le client) : un bonbon, un perlequin, un shigekax, une brandade à la fois.</summary>
        internal const string PlafondsDefaut = "39:1;40:1;62:1;64:1";

        private static readonly ConcurrentDictionary<long, List<AlterationPosee>> Memoire = new();
        private static Func<long> _horloge = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private static Func<long, Func<string, byte[], Task>?> _envoyeur = EnvoyeurDuJeu;
        private static Func<string, bool> _booleen = cle => ReglagesServeur.Booleen(cle);
        private static Func<string, string> _texte = cle => ReglagesServeur.Valeur(cle);
        private static Action<long> _fiche = RafraichirFicheDuJeu;
        /// <summary>Pour les tests : combien de fois la fiche a été renvoyée.</summary>
        internal static int FichesRenvoyees;
        private static Timer? _minuterie;
        private static int _enCours;

        internal static long Maintenant => _horloge();

        /// <summary>Pour les tests : un magasin, une horloge, un envoi et des réglages à eux.</summary>
        internal static void PourLesTests(MagasinAlterations magasin, Func<long> horloge,
                                          Func<long, Func<string, byte[], Task>?> envoyeur,
                                          Func<string, bool>? booleen = null, Func<string, string>? texte = null)
        {
            MagasinAlterations.Actuel = magasin;
            _horloge = horloge;
            _envoyeur = envoyeur;
            _booleen = booleen ?? (_ => true);
            _texte = texte ?? (c => c == ClePlafonds ? PlafondsDefaut : "");
            _fiche = _ => Interlocked.Increment(ref FichesRenvoyees);
            FichesRenvoyees = 0;
            Memoire.Clear();
        }

        internal static bool Actif
        {
            get
            {
                try { return _booleen(CleActif); }
                catch { return true; }
            }
        }

        private static Func<string, byte[], Task>? EnvoyeurDuJeu(long personnage)
        {
            var session = SessionRegistry.FindByCharacter(personnage);
            if (session == null) return null;
            return (op, corps) => session.SendAsync(ConnectionProtocol.Push(op, corps));
        }

        // ─── Lecture ────────────────────────────────────────────────────────────────

        private static List<AlterationPosee> Charger(long personnage)
            => Memoire.GetOrAdd(personnage, p => MagasinAlterations.Actuel.Lire(p));

        /// <summary>Les altérations en cours du personnage (les finies partent d'abord, en base et chez lui).</summary>
        public static IReadOnlyList<AlterationPosee> De(long personnage)
        {
            if (personnage <= 0) return Array.Empty<AlterationPosee>();
            Expirer(personnage, Maintenant);
            var l = Charger(personnage);
            lock (l) return l.ToList();
        }

        /// <summary>Celles qui donnent leurs effets : pas les malus des sanctions.</summary>
        internal static IReadOnlyList<AlterationPosee> AvecEffets(long personnage)
            => Actif ? De(personnage).Where(a => a.Source != SourceMalus).ToList() : Array.Empty<AlterationPosee>();

        // ─── Pose et retrait ───────────────────────────────────────────────────────

        /// <summary>
        /// Pose une altération (ou la remplace si le personnage l'a déjà). Sans durée donnée : celle du client
        /// (<see cref="CatalogueAlterations.DureeParDefaut"/>). <paramref name="valeur"/> : minutes pour
        /// <see cref="SorteDuree.Heure"/>, nombre pour les autres.
        /// </summary>
        public static ResultatAlteration Donner(long personnage, int alteration, SorteDuree? sorte = null, long? valeur = null,
                                                string source = SourceStaff)
        {
            if (personnage <= 0) return ResultatAlteration.Non("personnage");
            if (!Actif && source != SourceMalus) return ResultatAlteration.Non("coupees");
            var fiche = CatalogueAlterations.De(alteration);
            if (fiche == null) return ResultatAlteration.Non("inconnue");

            var defaut = CatalogueAlterations.DureeParDefaut(fiche);
            SorteDuree s;
            long v;
            if (sorte is { } so) { s = so; v = valeur ?? (defaut.Sorte == so ? defaut.Valeur : 1); }
            else (s, v) = defaut;
            if ((s is SorteDuree.Heure or SorteDuree.Combats or SorteDuree.Victoires or SorteDuree.Defaites) && v <= 0)
                return ResultatAlteration.Non("duree");

            long maintenant = Maintenant;
            Expirer(personnage, maintenant);
            var liste = Charger(personnage);
            var remplacees = new List<AlterationPosee>();
            AlterationPosee posee;
            lock (liste)
            {
                var avant = liste.FirstOrDefault(a => a.Alteration == alteration);
                long debut = avant != null && source == SourceMalus && avant.Source == SourceMalus ? avant.Debut : maintenant;
                long fin = s == SorteDuree.Heure ? maintenant + v * 60_000L : s == SorteDuree.Permanente || s == SorteDuree.Aucune ? 0 : v;
                posee = new AlterationPosee(personnage, alteration, debut, s, fin, source ?? "");

                if (source != SourceMalus)
                {
                    int plafond = Plafond(fiche.Categorie);
                    if (plafond > 0)
                    {
                        var memes = liste.Where(a => a.Alteration != alteration && a.Source != SourceMalus
                                                     && CatalogueAlterations.De(a.Alteration)?.Categorie == fiche.Categorie)
                                         .OrderBy(a => a.Debut).ToList();
                        while (memes.Count >= plafond)
                        {
                            remplacees.Add(memes[0]);
                            memes.RemoveAt(0);
                        }
                    }
                }
                foreach (var r in remplacees) liste.RemoveAll(a => a.Alteration == r.Alteration);
                liste.RemoveAll(a => a.Alteration == alteration);
                liste.Add(posee);
            }

            foreach (var r in remplacees) MagasinAlterations.Actuel.Retirer(personnage, r.Alteration);
            MagasinAlterations.Actuel.Ecrire(posee);
            foreach (var r in remplacees)
            {
                Console.WriteLine($"[Alterations] Personnage {personnage} : {r.Alteration} retirée (plafond de la catégorie {fiche.Categorie}).");
                Envoyer(personnage, ProtocoleAlterations.Retrait, ProtocoleAlterations.CorpsRetrait(r));
            }
            Console.WriteLine($"[Alterations] Personnage {personnage} : altération {alteration} posée ({s}, {Decrire(posee, maintenant)}, source {source}).");
            Envoyer(personnage, ProtocoleAlterations.Pose, ProtocoleAlterations.CorpsPose(posee));
            if (source != SourceMalus && (EffetsAlterations.ToucheLaFiche(alteration) || remplacees.Any(r => EffetsAlterations.ToucheLaFiche(r.Alteration))))
                Fiche(personnage);
            return new ResultatAlteration(true, "", posee, remplacees);
        }

        internal const string SourceButin = "butin";

        /// <summary>
        /// Étape D1b-287 : une ligne de butin d'altération tombée (objet -1 du client, <c>alterationId</c>). Durée du client.
        /// </summary>
        public static void Butin(long personnage, int alteration, int monstre)
        {
            var r = Donner(personnage, alteration, source: SourceButin);
            Console.WriteLine($"[Alterations] Butin du monstre {monstre} : altération {alteration} pour {personnage} " +
                              (r.Ok ? "reçue." : $"refusée ({r.Raison})."));
        }

        /// <summary>Si le personnage a cette altération (critère HA des objets et du butin).</summary>
        internal static bool A(long personnage, int alteration)
        {
            foreach (var a in De(personnage))
                if (a.Alteration == alteration) return true;
            return false;
        }

        /// <summary>Retire une altération ; faux si le personnage ne l'a pas.</summary>
        public static bool Retirer(long personnage, int alteration, string raison = "staff")
        {
            if (personnage <= 0) return false;
            var liste = Charger(personnage);
            AlterationPosee? partie;
            lock (liste)
            {
                partie = liste.FirstOrDefault(a => a.Alteration == alteration);
                if (partie != null) liste.Remove(partie);
            }
            bool enBase = MagasinAlterations.Actuel.Retirer(personnage, alteration);
            if (partie == null && !enBase) return false;
            partie ??= new AlterationPosee(personnage, alteration, 0, SorteDuree.Aucune, 0, "");
            Console.WriteLine($"[Alterations] Personnage {personnage} : altération {alteration} retirée ({raison}).");
            Envoyer(personnage, ProtocoleAlterations.Retrait, ProtocoleAlterations.CorpsRetrait(partie));
            if (EffetsAlterations.ToucheLaFiche(alteration)) Fiche(personnage);
            return true;
        }

        /// <summary>Le malus des sanctions (icône) : posé, mis à jour ou retiré par <c>IconeMalus</c>.</summary>
        internal static void Malus(long personnage, int alteration, int victoiresRestantes)
        {
            if (victoiresRestantes > 0)
            {
                Donner(personnage, alteration, SorteDuree.Victoires, victoiresRestantes, SourceMalus);
                return;
            }
            var a = Charger(personnage);
            bool en;
            lock (a) en = a.Any(x => x.Alteration == alteration && x.Source == SourceMalus);
            if (en) Retirer(personnage, alteration, "malus levé");
        }

        // ─── Expiration ─────────────────────────────────────────────────────────────

        /// <summary>Retire ce qui est fini à cette heure (sortes Heure, et comptes à zéro) ; rend ce qui est parti.</summary>
        internal static List<AlterationPosee> Expirer(long personnage, long maintenant)
        {
            var liste = Charger(personnage);
            List<AlterationPosee> finies;
            lock (liste)
            {
                finies = liste.Where(a => a.Expiree(maintenant)).ToList();
                foreach (var f in finies) liste.Remove(f);
            }
            foreach (var f in finies)
            {
                MagasinAlterations.Actuel.Retirer(personnage, f.Alteration);
                Console.WriteLine($"[Alterations] Personnage {personnage} : altération {f.Alteration} finie ({f.Sorte}).");
                Envoyer(personnage, ProtocoleAlterations.Retrait, ProtocoleAlterations.CorpsRetrait(f));
            }
            if (finies.Any(f => f.Source != SourceMalus && EffetsAlterations.ToucheLaFiche(f.Alteration))) Fiche(personnage);
            return finies;
        }

        /// <summary>
        /// La fin d'un combat pour un personnage : un combat de moins (sorte Combats), une victoire ou une défaite de
        /// moins selon l'issue. Ce qui tombe à zéro part (<c>lzo</c>), le reste est renvoyé à jour (<c>lzs</c>).
        /// </summary>
        internal static void FinDeCombat(long personnage, bool gagne)
        {
            var liste = Charger(personnage);
            var changees = new List<AlterationPosee>();
            lock (liste)
            {
                for (int i = 0; i < liste.Count; i++)
                {
                    var a = liste[i];
                    if (a.Source == SourceMalus) continue;
                    bool compte = a.Sorte == SorteDuree.Combats
                                  || (a.Sorte == SorteDuree.Victoires && gagne)
                                  || (a.Sorte == SorteDuree.Defaites && !gagne);
                    if (!compte) continue;
                    liste[i] = a with { Valeur = a.Valeur - 1 };
                    changees.Add(liste[i]);
                }
            }
            foreach (var a in changees)
            {
                if (a.Valeur >= 1)
                {
                    MagasinAlterations.Actuel.Ecrire(a);
                    Envoyer(personnage, ProtocoleAlterations.Pose, ProtocoleAlterations.CorpsPose(a));
                }
            }
            if (changees.Count > 0)
                Console.WriteLine($"[Alterations] Personnage {personnage} : fin de combat ({(gagne ? "victoire" : "défaite")}), " +
                                  $"{changees.Count} altération(s) décomptée(s).");
            Expirer(personnage, Maintenant);
        }

        /// <summary>À l'entrée dans le monde : la liste entière (<c>lzp</c>), les finies retirées d'abord.</summary>
        internal static void AEntree(GameSession session)
        {
            try
            {
                long p = session.CharacterId;
                if (p <= 0) return;
                Memoire.TryRemove(p, out _);   // relue en base : un autre outil a pu y écrire
                var liste = Charger(p);
                long maintenant = Maintenant;
                List<AlterationPosee> encore;
                List<AlterationPosee> finies;
                lock (liste)
                {
                    finies = liste.Where(a => a.Expiree(maintenant)).ToList();
                    foreach (var f in finies) liste.Remove(f);
                    encore = liste.ToList();
                }
                foreach (var f in finies) MagasinAlterations.Actuel.Retirer(p, f.Alteration);
                Console.WriteLine($"[Alterations] Entrée du personnage {p} : {encore.Count} altération(s) envoyée(s) (lzp), {finies.Count} finie(s).");
                _ = session.SendAsync(ConnectionProtocol.Push(ProtocoleAlterations.Liste, ProtocoleAlterations.CorpsListe(encore)));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Alterations] Entrée du personnage {session.CharacterId} : {ex.Message}");
            }
        }

        /// <summary>La tournée : les altérations à l'heure finie des personnages en jeu.</summary>
        internal static void Tournee()
        {
            if (Interlocked.Exchange(ref _enCours, 1) == 1) return;
            try
            {
                long maintenant = Maintenant;
                foreach (var session in SessionRegistry.InWorld())
                    if (session.CharacterId > 0 && Memoire.ContainsKey(session.CharacterId))
                        Expirer(session.CharacterId, maintenant);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Alterations] Tournée : {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _enCours, 0);
            }
        }

        internal static void DemarrerMinuterie(int secondes)
        {
            _minuterie?.Dispose();
            _minuterie = new Timer(_ => Tournee(), null, TimeSpan.FromSeconds(secondes), TimeSpan.FromSeconds(secondes));
        }

        // ─── Plafond ────────────────────────────────────────────────────────────────

        /// <summary>Combien d'altérations de cette catégorie à la fois (0 : sans plafond). Réglage <c>alterations.plafonds</c>.</summary>
        internal static int Plafond(int categorie)
        {
            string texte;
            try { texte = _texte(ClePlafonds) ?? ""; }
            catch { texte = PlafondsDefaut; }
            return LirePlafonds(texte).TryGetValue(categorie, out int n) ? n : 0;
        }

        /// <summary>« 39:1;40:1 » : catégorie et nombre. Ce qui ne se lit pas est ignoré.</summary>
        internal static Dictionary<int, int> LirePlafonds(string texte)
        {
            var d = new Dictionary<int, int>();
            foreach (string morceau in (texte ?? "").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split(':');
                if (kv.Length == 2 && int.TryParse(kv[0], out int c) && int.TryParse(kv[1], out int n) && n >= 0) d[c] = n;
            }
            return d;
        }

        // ─── Divers ─────────────────────────────────────────────────────────────────

        internal static string Decrire(AlterationPosee a, long maintenant) => a.Sorte switch
        {
            SorteDuree.Heure => $"{Math.Max(0, (a.Valeur - maintenant + 59_999) / 60_000)} min",
            SorteDuree.Combats => $"{a.Valeur} combat(s)",
            SorteDuree.Victoires => $"{a.Valeur} victoire(s)",
            SorteDuree.Defaites => $"{a.Valeur} défaite(s)",
            _ => "permanente",
        };

        /// <summary>
        /// La fiche du personnage (kub) renvoyée quand une altération qui touche à ses caractéristiques arrive ou part
        /// (étape D1b-287) ; fabriquée dans le contexte de sa session (GameState est celui de la connexion servie).
        /// </summary>
        private static void Fiche(long personnage)
        {
            try { _fiche(personnage); }
            catch (Exception ex) { Console.WriteLine($"[Alterations] Fiche du personnage {personnage} non renvoyée : {ex.Message}"); }
        }

        private static void RafraichirFicheDuJeu(long personnage)
        {
            var session = SessionRegistry.FindByCharacter(personnage);
            if (session == null) return;
            byte[] kub;
            using (SessionContext.Push(session))
                kub = ConnectionProtocol.Push(Astresang.Protocol.Op.Kub, ConnectionProtocol.BuildCharacteristics());
            _ = session.SendAsync(kub).ContinueWith(t => Console.WriteLine($"[Alterations] kub non envoyé : {t.Exception?.GetBaseException().Message}"),
                                                    TaskContinuationOptions.OnlyOnFaulted);
        }

        private static void Envoyer(long personnage, string op, byte[] corps)
        {
            try
            {
                var envoi = _envoyeur(personnage);
                if (envoi == null) return;
                _ = envoi(op, corps).ContinueWith(t => Console.WriteLine($"[Alterations] {op} non envoyé : {t.Exception?.GetBaseException().Message}"),
                                                  TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Alterations] {op} non envoyé : {ex.Message}");
            }
        }
    }
}
