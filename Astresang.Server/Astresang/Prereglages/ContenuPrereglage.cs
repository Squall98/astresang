using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Carac = Astresang.Server.Network.ConnectionProtocol.Stat;

namespace Astresang.Server.Ajouts.Prereglages
{
    /// <summary>
    /// Ce que porte un ensemble et comment le jeu le lit (étape D1b-133, INV-263, 090 et 130). Lu dans le client
    /// 3.6.10.11 (dossier de l'étape, <c>essais\rea\ensembles*.c</c>) :
    ///
    ///   ihr f3  lhk { map&lt;carac, lhi&gt; f1 }   les CARACTÉRISTIQUES (ls+0x60, mm.okk) :
    ///             lhi { f1 + f3 bonus, f2 points placés, f4 base, f5 plafond (absent = aucun), f6 équipement }
    ///   ihr f5  map&lt;emplacement, llm&gt;         l'ÉQUIPEMENT (ls.ocn → me.ogi) : llm { f1 modèle, f2 uid, f3 effets }
    ///   ihr f7  ihi { map&lt;sort, iis&gt; f2 }     les SORTS choisis (ls.ocm) : iis { f1 cases de la barre }
    ///   ihr f9  la tenue liée
    ///
    /// Avant, l'équipement partait en f3 : le jeu lisait l'emplacement comme une caractéristique et l'uid comme
    /// sa valeur, d'où les chiffres « d'exemple » de la fenêtre et ses emplacements vides.
    /// </summary>
    internal static class ContenuPrereglage
    {
        /// <summary>Les six caractéristiques où l'on place des points, avec leur nom dans le barème des classes.</summary>
        internal static readonly IReadOnlyDictionary<int, string> Primaires = new Dictionary<int, string>
        {
            { Carac.Strength, "strength" }, { Carac.Vitality, "vitality" }, { Carac.Wisdom, "wisdom" },
            { Carac.Chance, "chance" }, { Carac.Agility, "agility" }, { Carac.Intelligence, "intelligence" },
        };

        /// <summary>Cases de la barre de sorts que la fenêtre sait montrer (CharacterPresetUi.SpellToShortcuts).</summary>
        internal const int CasesDeBarre = 144;

        /// <summary>Plus de sorts que ça dans un ensemble : ce n'est pas le jeu qui l'envoie.</summary>
        internal const int SortsMaximum = 200;

        /// <summary>Plus de points que ça dans une caractéristique : ce n'est pas le jeu qui l'envoie.</summary>
        internal const int PointsMaximum = 100_000;

        // ─── Gardé en base ──────────────────────────────────────────────────────────────

        /// <summary>« carac:points;… » ; vide : l'ensemble n'a pas de points à lui.</summary>
        internal static string EcrirePoints(IReadOnlyDictionary<int, int>? points)
            => points == null ? "" : string.Join(";", points.OrderBy(p => p.Key)
                .Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Key}:{p.Value}")));

        internal static Dictionary<int, int>? LirePoints(string? texte)
        {
            if (string.IsNullOrWhiteSpace(texte)) return null;
            var points = Primaires.Keys.ToDictionary(c => c, _ => 0);
            foreach (var morceau in texte.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = morceau.Split(':');
                if (p.Length == 2 && int.TryParse(p[0], out int c) && int.TryParse(p[1], out int v)
                    && points.ContainsKey(c) && v >= 0 && v <= PointsMaximum)
                    points[c] = v;
            }
            return points;
        }

        /// <summary>« sort:case,case;… » ; vide : l'ensemble n'a pas de sorts à lui.</summary>
        internal static string EcrireSorts(IReadOnlyDictionary<int, IReadOnlyList<int>>? sorts)
            => sorts == null ? "" : string.Join(";", sorts.OrderBy(s => s.Key)
                .Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Key}:{string.Join(",", s.Value)}")));

        internal static Dictionary<int, IReadOnlyList<int>>? LireSorts(string? texte)
        {
            if (string.IsNullOrWhiteSpace(texte)) return null;
            var sorts = new Dictionary<int, IReadOnlyList<int>>();
            foreach (var morceau in texte.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = morceau.Split(':');
                if (p.Length != 2 || !int.TryParse(p[0], out int sort) || sort <= 0) continue;
                sorts[sort] = p[1].Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => int.TryParse(x, out int n) ? n : -1).Where(n => n >= 0 && n < CasesDeBarre).ToList();
            }
            return sorts;
        }

        // ─── Ce que le jeu envoie ───────────────────────────────────────────────────────

        /// <summary>
        /// iha { f1 uuid, map f2 carac → points placés } : les six caractéristiques (absente = 0).
        /// Null : une carac inconnue ou une valeur hors bornes.
        /// </summary>
        internal static Dictionary<int, int>? PointsDemandes(byte[]? iha)
        {
            var points = Primaires.Keys.ToDictionary(c => c, _ => 0);
            if (iha == null) return null;
            foreach (var entree in ProtoMessage.Parse(iha).Fields.Where(f => f.FieldNumber == 2 && f.WireType == 2))
            {
                long carac = 0, valeur = 0;
                foreach (var f in ProtoMessage.Parse(entree.BytesValue).Fields.Where(f => f.WireType == 0))
                {
                    if (f.FieldNumber == 1) carac = f.VarIntValue;
                    else if (f.FieldNumber == 2) valeur = f.VarIntValue;
                }
                if (valeur < 0 || valeur > PointsMaximum) return null;
                if (carac >= int.MinValue && carac <= int.MaxValue && points.ContainsKey((int)carac)) points[(int)carac] = (int)valeur;
                else if (valeur != 0) return null;
            }
            return points;
        }

        /// <summary>igy { f2 ihi { map f2 sort → iis { f1 cases } } }. Null : illisible ou hors bornes.</summary>
        internal static Dictionary<int, IReadOnlyList<int>>? SortsDemandes(byte[]? igy)
        {
            if (igy == null) return null;
            var sorts = new Dictionary<int, IReadOnlyList<int>>();
            var ihi = ProtoMessage.Parse(igy).Fields.FirstOrDefault(f => f.FieldNumber == 2 && f.WireType == 2);
            if (ihi == null) return null;
            foreach (var entree in ProtoMessage.Parse(ihi.BytesValue).Fields.Where(f => f.FieldNumber == 2 && f.WireType == 2))
            {
                long sort = 0;
                var cases = new List<int>();
                foreach (var f in ProtoMessage.Parse(entree.BytesValue).Fields)
                {
                    if (f.FieldNumber == 1 && f.WireType == 0) sort = f.VarIntValue;
                    else if (f.FieldNumber == 2 && f.WireType == 2)
                    {
                        foreach (long n in Nombres(f.BytesValue, 1))
                        {
                            if (n < 0 || n >= CasesDeBarre) return null;
                            if (!cases.Contains((int)n)) cases.Add((int)n);
                        }
                    }
                }
                if (sort == 0) continue;   // le corps à corps : le vrai jeu le joint toujours (vu en jeu, sans case)
                if (sort < 0 || sort > int.MaxValue || sorts.Count >= SortsMaximum) return null;
                sorts[(int)sort] = cases;
            }
            return sorts;
        }

        /// <summary>Un champ répété de nombres, empaqueté ou non.</summary>
        private static IEnumerable<long> Nombres(byte[] message, int champ)
        {
            foreach (var f in ProtoMessage.Parse(message).Fields.Where(f => f.FieldNumber == champ))
            {
                if (f.WireType == 0) { yield return f.VarIntValue; continue; }
                if (f.WireType != 2) continue;
                ulong v = 0;
                int decalage = 0;
                foreach (byte b in f.BytesValue)
                {
                    v |= (ulong)(b & 0x7F) << decalage;
                    decalage += 7;
                    if ((b & 0x80) != 0 && decalage < 64) continue;
                    yield return (long)v;
                    v = 0;
                    decalage = 0;
                }
            }
        }

        /// <summary>
        /// ify { f1 uuid, f2 ifu { f2 emplacement } = vider | f3 ifr { f1 emplacement, f2 uid } = poser }.
        /// </summary>
        internal static (int Position, long Uid)? GesteDEquipement(byte[]? ify)
        {
            if (ify == null) return null;
            foreach (var f in ProtoMessage.Parse(ify).Fields.Where(f => f.WireType == 2 && f.FieldNumber is 2 or 3))
            {
                bool poser = f.FieldNumber == 3;
                long position = 0, uid = 0;
                foreach (var g in ProtoMessage.Parse(f.BytesValue).Fields.Where(g => g.WireType == 0))
                {
                    if (g.FieldNumber == (poser ? 1 : 2)) position = g.VarIntValue;
                    else if (poser && g.FieldNumber == 2) uid = g.VarIntValue;
                }
                if (position < 0 || position > int.MaxValue || !Equipment.IsWorn((int)position) || (poser && uid <= 0)) return null;
                return ((int)position, uid);
            }
            return null;
        }

        /// <summary>L'équipement après le geste : un objet par emplacement, un objet à un seul emplacement.</summary>
        internal static List<ObjetPrereglage> ApresLeGeste(IEnumerable<ObjetPrereglage> avant, int position, long uid, int modele)
        {
            var apres = avant.Where(o => o.Position != position && (uid == 0 || o.Uid != uid)).ToList();
            if (uid != 0) apres.Add(new ObjetPrereglage(position, uid, modele));
            return apres;
        }

        /// <summary>L'origine d'une création, igp f1 ifp { f1 ifn { f1 uuid } = dupliquer | f2 = nouveau | f3 = mon état }.</summary>
        internal static string UuidADupliquer(byte[]? igp)
        {
            if (igp == null) return "";
            var ifp = ProtoMessage.Parse(igp).Fields.FirstOrDefault(f => f.FieldNumber == 1 && f.WireType == 2);
            if (ifp == null) return "";
            var ifn = ProtoMessage.Parse(ifp.BytesValue).Fields.FirstOrDefault(f => f.FieldNumber == 1 && f.WireType == 2);
            return ifn == null ? "" : ServicePrereglages.LireTexte(ifn.BytesValue, 1);
        }

        // ─── Le prix des points ─────────────────────────────────────────────────────────

        /// <summary>Ce que coûtent ces points, au barème de la classe ; -1 : impossible.</summary>
        internal static long Cout(IReadOnlyDictionary<int, int> points, int classe, Func<int, string, int, int> prix, long plafond)
        {
            long total = 0;
            foreach (var (carac, voulu) in points)
            {
                if (!Primaires.TryGetValue(carac, out string? nom)) return -1;
                for (int valeur = 0; valeur < voulu; valeur++)
                {
                    int p = prix(classe, nom, valeur);
                    if (p <= 0) return -1;
                    total += p;
                    if (total > plafond) return total;   // déjà trop cher
                }
            }
            return total;
        }

        // ─── Ce que le jeu reçoit ───────────────────────────────────────────────────────

        /// <summary>lhi d'une caractéristique.</summary>
        private static Pb Ligne(long place, long fondation, long equipement, long bonus)
            => Pb.New().VarIfNotZero(1, bonus).VarIfNotZero(2, place).VarIfNotZero(4, fondation).VarIfNotZero(6, equipement);

        /// <summary>lhk : les caractéristiques qu'aurait le personnage avec cet ensemble.</summary>
        internal static byte[] Caracteristiques(Prereglage p, EtatDuPersonnage? etat)
        {
            var points = p.Points ?? etat?.Points ?? new Dictionary<int, int>();
            var lhk = Pb.New();
            if (etat == null)
            {
                foreach (var (carac, v) in points.OrderBy(x => x.Key))
                    lhk.Msg(1, Pb.New().VarIfNotZero(1, carac).Msg(2, Ligne(v, 0, 0, 0)));
                return lhk.Build();
            }

            var equipement = etat.BonusDe(p.Objets);
            long Place(int c) => points.TryGetValue(c, out int v) ? v : 0;
            long Parchemin(int c) => etat.Parchemins.TryGetValue(c, out int v) ? v : 0;
            long Equipe(int c) => equipement.TryGetValue(c, out long v) ? v : 0;
            long Total(int c) => Place(c) + Parchemin(c);

            foreach (int carac in etat.Bases.Keys.Union(Primaires.Keys).OrderBy(c => c))
            {
                long fondation = etat.Bases.TryGetValue(carac, out long b) ? b : 0;
                long equipe = Equipe(carac);
                if (Primaires.ContainsKey(carac))
                {
                    lhk.Msg(1, Pb.New().VarIfNotZero(1, carac).Msg(2, Ligne(Place(carac), 0, equipe, Parchemin(carac))));
                    continue;
                }
                switch (carac)
                {
                    case Carac.RemainingPoints:
                        fondation = etat.Capital;   // le jeu retranche lui-même le prix des points placés
                        equipe = 0;
                        break;
                    case Carac.DodgeActionPoints:
                    case Carac.DodgeMovementPoints:
                    case Carac.WithdrawActionPoints:
                    case Carac.WithdrawMovementPoints:
                        fondation = Total(Carac.Wisdom) / 10;
                        break;
                    case Carac.Escape:
                    case Carac.Lock:
                        fondation = Total(Carac.Agility) / 10;
                        break;
                    case Carac.Prospecting:
                        fondation = etat.ProspectionSansChance + Math.Max(0, Total(Carac.Chance) + Equipe(Carac.Chance)) / 10;
                        break;
                    case Carac.Pods:
                        // Un « -pods » n'a pas de caractéristique dans les données : comme la fiche, il entre dans
                        // la base, et le total ne descend pas sous zéro (INV-139, vu en jeu).
                        fondation = Math.Max(-equipe, etat.PodsSansForce
                            + etat.PodsParForce * Math.Max(0, Total(Carac.Strength)) - etat.PodsRetiresPar(p.Objets));
                        break;
                    case Carac.Initiative:
                        fondation = Total(Carac.Strength) + Total(Carac.Intelligence) + Total(Carac.Chance) + Total(Carac.Agility);
                        equipe += Equipe(Carac.Strength) + Equipe(Carac.Intelligence) + Equipe(Carac.Chance) + Equipe(Carac.Agility);
                        break;
                }
                lhk.Msg(1, Pb.New().VarIfNotZero(1, carac).Msg(2, Ligne(0, fondation, equipe, 0)));
            }
            return lhk.Build();
        }

        /// <summary>Un objet de l'ensemble : llm { f1 modèle, f2 uid, f3 effets }.</summary>
        internal static Pb Objet(ObjetPrereglage o, IEnumerable<Equipment.ItemEffect>? effets)
        {
            var llm = Pb.New().Var(1, o.Modele).Var(2, o.Uid);
            foreach (var effet in effets ?? Enumerable.Empty<Equipment.ItemEffect>())
                if (Effet(effet) is { } lng) llm.Msg(3, lng);
            return llm;
        }

        /// <summary>Un effet au format du jeu, comme l'inventaire (<c>ConnectionProtocol.EffectEntry</c>, privé).</summary>
        private static Pb? Effet(Equipment.ItemEffect effet)
        {
            if (effet.Effect <= 0) return null;
            if (!string.IsNullOrEmpty(effet.Text)) return Pb.New().Str(1, effet.Text).Var(11, effet.Effect);
            var (champ, v1, v2, v3) = EffectFields.Shape(effet.Effect, effet.Value, effet.DiceNum, effet.DiceSide);
            if (champ == EffectFields.Skip) return null;
            var lng = Pb.New();
            switch (champ)
            {
                case EffectFields.AsNumber: lng.Var(4, v1); break;
                case EffectFields.AsRange: lng.Msg(5, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2)); break;
                case EffectFields.AsDice: lng.Msg(6, Pb.New().VarIfNotZero(1, v1).VarIfNotZero(2, v2).VarIfNotZero(3, v3)); break;
            }
            return lng.Var(11, effet.Effect);
        }

        /// <summary>ihi : les sorts choisis et leurs cases (jamais absent : ls.ocm le lit sans vérifier).</summary>
        internal static byte[] Sorts(IReadOnlyDictionary<int, IReadOnlyList<int>>? sorts)
        {
            var ihi = Pb.New();
            foreach (var (sort, cases) in (sorts ?? new Dictionary<int, IReadOnlyList<int>>()).OrderBy(s => s.Key))
            {
                var iis = Pb.New();
                if (cases.Count > 0) iis.Packed(1, cases.Select(c => (long)c));
                ihi.Msg(2, Pb.New().Var(1, sort).Msg(2, iis));
            }
            return ihi.Build();
        }
    }
}
