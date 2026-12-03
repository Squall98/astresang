using System;

namespace AstresangFix.Astresang.AideDonjons
{
    /// <summary>
    /// Le texte d'aide des donjons (clé 1189621) disait que le trousseau donne une entrée par
    /// semaine et se réinitialise le mardi. Sur Astresang, il se recharge donjon par donjon en
    /// 48 heures (étape D1a-23). Seules ces phrases changent, dans les cinq langues du client.
    /// Sans Unity ni MelonLoader : les tests compilent ce fichier tel quel.
    /// Le nombre d'heures suit le réglage <c>trousseau.recharge_heures</c> du serveur, à la main.
    /// </summary>
    public static class TexteAideDonjons
    {
        public const int Cle = 1189621;

        /// <summary>
        /// D1b-237 : le trousseau se recharge de nouveau le mardi, comme l'officiel, et le texte
        /// d'origine du client est juste. À remettre à true si le serveur repasse en heures
        /// (<c>trousseau.recharge_le_mardi</c> à non).
        /// </summary>
        public const bool Actif = false;

        private static readonly (string Ancien, string Nouveau)[] Phrases =
        {
            ("Il est également possible d'utiliser le trousseau de clefs pour bénéficier d'une entrée gratuite dans chaque donjon, 1 fois par semaine, à l'exception des donjons des Dimensions Divines. Le trousseau de clefs est réinitialisé tous les mardis.",
             "Il est également possible d'utiliser le trousseau de clefs pour bénéficier d'une entrée gratuite dans chaque donjon, à l'exception des donjons des Dimensions Divines. Après une entrée, le trousseau de clefs se recharge pour ce donjon en 48 heures."),
            ("You can also use the bunch of keys to get one free entry into each dungeon once per week, with the exception of the Divine Dimension dungeons. The bunch of keys is reset every Tuesday.",
             "You can also use the bunch of keys to get a free entry into each dungeon, with the exception of the Divine Dimension dungeons. After an entry, the bunch of keys recharges for that dungeon in 48 hours."),
            ("También es posible usar el manojo de llaves para beneficiarse de una entrada gratis en cada mazmorra, una vez por semana, a excepción de las mazmorras de las dimensiones divinas. El manojo de llaves se reinicia todos los martes.",
             "También es posible usar el manojo de llaves para beneficiarse de una entrada gratis en cada mazmorra, a excepción de las mazmorras de las dimensiones divinas. Tras una entrada, el manojo de llaves se recarga para esa mazmorra en 48 horas."),
            ("Es besteht auch die Möglichkeit, den Schlüsselbund zu nutzen, um jeden Dungeon einmal pro Woche kostenlos zu betreten (Dungeons in den Göttlichen Dimensionen ausgenommen). Der Schlüsselbund wird jeden Dienstag wieder zurückgesetzt.",
             "Es besteht auch die Möglichkeit, den Schlüsselbund zu nutzen, um jeden Dungeon kostenlos zu betreten (Dungeons in den Göttlichen Dimensionen ausgenommen). Nach dem Betreten lädt sich der Schlüsselbund für diesen Dungeon in 48 Stunden wieder auf."),
            ("Também é possível utilizar o molho de chaves para ganhar uma entrada gratuita em cada calabouço, uma vez por semana, com exceção dos calabouços das Dimensões Divinas. O molho de chaves é reinicializado toda terça-feira.",
             "Também é possível utilizar o molho de chaves para ganhar uma entrada gratuita em cada calabouço, com exceção dos calabouços das Dimensões Divinas. Após uma entrada, o molho de chaves recarrega para esse calabouço em 48 horas."),
        };

        /// <summary>Le texte corrigé ; tel quel si aucune phrase connue n'y est (client mis à jour).</summary>
        public static string Corriger(string texte)
        {
            if (string.IsNullOrEmpty(texte)) return texte;

            foreach (var (ancien, nouveau) in Phrases)
            {
                if (texte.Contains(ancien, StringComparison.Ordinal))
                    return texte.Replace(ancien, nouveau, StringComparison.Ordinal);
            }

            return texte;
        }
    }
}
