using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>
    /// Les mots que le journal du serveur écrit à la place d'un nom interne (étape D1b-109) : le genre d'un
    /// déplacement d'un défi raté (« empuje » → « poussée »), l'origine d'un coup (DamageSource), le mode de
    /// dégâts d'un effet, ce qu'un envoûtement change d'un sort (SpellAspect), l'état d'un combat, la fin d'un raid ; depuis D1b-116, le résultat d'une rune, le sens du puits,
    /// le sens d'un changement de carte et le genre d'une trame du serveur de chat.
    /// Une seule table, <c>datos\mots_du_journal.json</c> (une table par objet, un mot par nom interne), relue
    /// quand elle change ; ce qui y manque prend le mot de repli ci-dessous, puis le nom interne lui-même.
    /// Seulement pour les lignes du journal : les noms internes (règles des défis, fiches de boss) ne changent pas,
    /// et les textes vus par le joueur passent par leurs propres fichiers de textes.
    /// </summary>
    public static class MotsDuJournal
    {
        public const string Fichier = "mots_du_journal.json";

        public const string Deplacement = "deplacement";
        public const string OrigineDegats = "origine_degats";
        public const string ModeDegats = "mode_degats";
        public const string AspectSort = "aspect_sort";
        public const string EtatCombat = "etat_combat";
        public const string FinRaid = "fin_raid";
        public const string ResultatRune = "resultat_rune";
        public const string PuitsForge = "puits_forge";
        public const string SensCarte = "sens_carte";
        public const string TrameChat = "trame_chat";

        private static readonly Dictionary<string, Dictionary<string, string>> Repli = new(StringComparer.Ordinal)
        {
            [Deplacement] = new(StringComparer.Ordinal)
            {
                ["empuje"] = "poussée", ["teletransporte"] = "téléportation", ["intercambio"] = "échange",
            },
            [OrigineDegats] = new(StringComparer.Ordinal)
            {
                ["Direct"] = "Direct", ["Glyph"] = "Glyphe", ["Poison"] = "Poison", ["Reaction"] = "Réaction",
                ["Collision"] = "Collision", ["Splash"] = "Éclaboussure", ["Share"] = "Partage", ["Reflection"] = "Renvoi",
            },
            [ModeDegats] = new(StringComparer.Ordinal)
            {
                ["Normal"] = "normal", ["VidaDelLanzador"] = "vie du lanceur", ["Fijo"] = "fixe",
                ["VidaDelObjetivo"] = "vie de la cible", ["DanoSufrido"] = "dégâts subis", ["PorPuntos"] = "par point utilisé",
                ["VidaErosionada"] = "PV érodés",
            },
            [AspectSort] = new(StringComparer.Ordinal)
            {
                ["Nada"] = "rien", ["DanoBase"] = "dégâts de base", ["AlcanceMinimo"] = "portée minimale",
                ["AlcanceMaximo"] = "portée maximale", ["Curas"] = "soins", ["CostePa"] = "coût en PA",
                ["AlcanceModificable"] = "portée modifiable", ["ObjetivoVisible"] = "cible visible requise",
                ["Relance"] = "délai de relance", ["Critico"] = "coups critiques", ["SinLinea"] = "sans lancer en ligne",
                ["SinVista"] = "sans ligne de vue", ["PorTurno"] = "lancers par tour", ["PorObjetivo"] = "lancers par cible",
            },
            [EtatCombat] = new(StringComparer.Ordinal)
            {
                ["Placement"] = "placement", ["Ongoing"] = "en cours", ["Ended"] = "fini",
            },
            [FinRaid] = new(StringComparer.Ordinal)
            {
                ["Running"] = "en cours", ["TimeUp"] = "temps écoulé", ["Captain"] = "fermé par le capitaine",
                ["Beaten"] = "coffre pris",
            },
            [ResultatRune] = new(StringComparer.Ordinal)
            {
                ["Clean"] = "réussite", ["Partial"] = "réussite partielle", ["Failure"] = "échec",
            },
            [PuitsForge] = new(StringComparer.Ordinal)
            {
                ["Same"] = "stable", ["Up"] = "monte", ["Down"] = "baisse",
            },
            [SensCarte] = new(StringComparer.Ordinal)
            {
                ["None"] = "nulle part", ["Right"] = "à droite", ["Left"] = "à gauche", ["Up"] = "en haut", ["Down"] = "en bas",
            },
            [TrameChat] = new(StringComparer.Ordinal)
            {
                ["Aplicacion"] = "application", ["Ping"] = "ping", ["Pong"] = "pong", ["Latido"] = "battement", ["AplicacionComprimida"] = "application compressée", ["Capacidades"] = "capacités",
            },
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;
        private static long _vuA;

        /// <summary>Le fichier n'est regardé qu'une fois par ce délai (le journal écrit un mot à chaque coup).</summary>
        private const long RegarderToutesLesMs = 5000;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce
        {
            get => _cheminForce;
            set { lock (Verrou) { _cheminForce = value; _lus = null; _chemin = null; _vuA = 0; } }
        }
        private static string? _cheminForce;

        /// <summary>Les tables et leurs noms internes connus du code (le test vérifie que le fichier les a tous).</summary>
        internal static IReadOnlyDictionary<string, Dictionary<string, string>> Connus => Repli;

        /// <summary>Le mot du journal pour ce nom interne ; le nom lui-même s'il n'est nulle part.</summary>
        public static string Mot(string table, string? nom)
        {
            if (string.IsNullOrEmpty(nom)) return nom ?? "";
            var lus = Lire();
            if (lus != null && lus.TryGetValue(table, out var mots) && mots.TryGetValue(nom, out var mot)
                && !string.IsNullOrWhiteSpace(mot)) return mot;
            return Repli.TryGetValue(table, out var repli) && repli.TryGetValue(nom, out var deRepli) ? deRepli : nom;
        }

        /// <summary>Le mot du journal pour une valeur d'enum (son nom).</summary>
        public static string Mot<T>(string table, T valeur) where T : struct, Enum => Mot(table, valeur.ToString());

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                lock (Verrou)
                {
                    long maintenant = Environment.TickCount64;
                    if (_chemin != null && maintenant - _vuA < RegarderToutesLesMs) return _lus;
                    _vuA = maintenant;

                    string chemin = _cheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                    if (!System.IO.File.Exists(chemin)) { (_lus, _chemin) = (null, chemin); return null; }
                    var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;

                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var table in doc.RootElement.EnumerateObject())
                    {
                        if (table.Value.ValueKind != JsonValueKind.Object) continue;   // « _lisez_moi » et les notes
                        var mots = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var m in table.Value.EnumerateObject())
                            if (m.Value.ValueKind == JsonValueKind.String) mots[m.Name] = m.Value.GetString()!;
                        lus[table.Name] = mots;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;   // un fichier abîmé ne coupe rien : les mots de repli prennent le relais
            }
        }
    }
}
