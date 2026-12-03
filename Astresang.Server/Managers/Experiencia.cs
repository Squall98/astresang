using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Network;

namespace Astresang.Server.Managers
{
    public static class Experiencia
    {
        /// <summary>
        /// El último nivel que reparte puntos de característica (lo de encima es Omega). La tabla del
        /// cliente llega al 1889, pero del 201 en adelante eso ya es el Omega: el 354 de la captura es
        /// un nivel 200 con Omega 154. El único sitio donde se escribe (D1b-208).
        /// </summary>
        public const int UltimoNivelConPuntos = 200;

        /// <summary>El nivel máximo del réglage (niveau.maximum, étape D1a-20).</summary>
        public static int NivelMaximo => (int)Reglages.ReglagesServeur.Entier("niveau.maximum");

        /// <summary>
        /// Étape D1b-211 (défaut n° 12) : LE niveau maximum d'un personnage, le seul. Le plus petit du
        /// réglage <c>niveau.maximum</c> et de la table d'expérience du client (1 889) ; sans table, on ne
        /// passe pas le dernier niveau qui donne du capital (<see cref="UltimoNivelConPuntos"/>).
        /// <c>.level</c>, le panel (hors ligne et en direct), le gain d'expérience et les potions le lisent.
        /// Avant, <c>.level 300</c> passait : la commande bornait sur la table seule.
        /// </summary>
        public static int NiveauMaximum
            => Plafond(ExperienceTable.IsLoaded ? ExperienceTable.MaxLevel : UltimoNivelConPuntos, ReglageOuRepli());

        /// <summary>Le calcul, sans rien lire (testé tel quel) : jamais sous 1.</summary>
        internal static int Plafond(int maxTable, int reglage) => Math.Max(1, Math.Min(maxTable, reglage));

        /// <summary>Le réglage, ou le niveau 200 si les réglages ne se lisent pas.</summary>
        private static int ReglageOuRepli()
        {
            try { return NivelMaximo; }
            catch (Exception) { return UltimoNivelConPuntos; }
        }

        /// <summary>
        /// Lo que entra de verdad con ese tope. Quien ya está en él o por encima (un tope bajado no
        /// le quita nada) no gana más; quien llega se queda justo en el suelo del nivel máximo.
        /// </summary>
        public static long LoQueCabe(long cuanta, int nivel, long experiencia, int maximo, long sueloDelMaximo)
        {
            if (cuanta <= 0 || nivel >= maximo) return 0;
            return Math.Clamp(sueloDelMaximo - experiencia, 0, cuanta);
        }

        /// <summary>
        /// Suma experiencia al personaje de la sesión y sube de nivel si toca, con la ventana.
        /// Sacado del final del combate (étape D1a-44) para que las misiones paguen igual. Va fuera
        /// del motor a propósito: escribe al socket de UNO (ver FightArchitectureTests).
        /// Devuelve lo que ha entrado, que con el nivel máximo puede ser menos de lo pedido.
        /// </summary>
        public static async Task<long> GanarAsync(NetworkStream stream, long cuanta)
        {
            var etat = SessionContext.State;
            int avant = etat.CharacterLevel;
            var gains = Calculer(etat, cuanta);
            Appliquer(etat, gains);
            if (gains.Niveau > avant) await AnnoncerNiveauAsync(stream, gains.Niveau);
            return gains.Quantite;
        }

        internal readonly record struct Gain(long Quantite, long Experience, int Niveau, int Points, long VieManquante);

        internal static Gain Calculer(SessionState etat, long cuanta)
        {
            cuanta = Math.Max(0, cuanta);
            if (cuanta > 0 && ExperienceTable.IsLoaded)
            {
                int maximo = NiveauMaximum;
                cuanta = LoQueCabe(cuanta, etat.CharacterLevel, etat.Experience, maximo,
                                   ExperienceTable.LevelFloor(maximo));
            }
            long experiencia = etat.Experience + cuanta;
            int nivel = cuanta > 0 ? Math.Max(etat.CharacterLevel, ExperienceTable.LevelForXp(experiencia)) : etat.CharacterLevel;
            int conPuntos = CapitalCaracteristiques.Gagne(etat.CharacterLevel, nivel);
            return new Gain(cuanta, experiencia, nivel, etat.CharacterRemainingPoints + conPuntos,
                            nivel > etat.CharacterLevel ? 0 : etat.VieManquante);
        }

        internal static void Appliquer(SessionState etat, Gain gain)
        {
            if (gain.Niveau > etat.CharacterLevel)
                Program.LogDebug($"[Expérience] Niveau supérieur ! {etat.CharacterLevel} -> {gain.Niveau} " +
                                 $"(+{gain.Points - etat.CharacterRemainingPoints} points).");
            etat.Experience = gain.Experience;
            etat.CharacterLevel = gain.Niveau;
            etat.CharacterRemainingPoints = gain.Points;
            etat.VieManquante = gain.VieManquante;
        }

        internal static async Task AnnoncerNiveauAsync(NetworkStream stream, int nouveauNiveau)
        {
            try
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Kua, ConnectionProtocol.BuildLevelUp(nouveauNiveau)));

                // D1b-216 : un niveau Oméga donne des pods (5 par niveau) ; la jauge du sac suit tout de suite.
                if (NiveauxOmega.Omega(nouveauNiveau) > 0)
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Iun, PodsPersonnage.Contenu()));

                if (ExperienceTable.IsLoaded && nouveauNiveau >= NiveauMaximum)
                {
                    await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                        ConnectionProtocol.Push(Op.Lqn,
                            ConnectionProtocol.BuildInfoMessage(InfoMessages.Info, InfoMessages.MaxLevelReached)));
                }

            }
            finally
            {
                await Achievements.ReveillerAsync(stream);
            }
        }
    }
}
