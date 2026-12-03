using System;
using System.IO;
using System.Text.RegularExpressions;
using Astresang.Server.Handlers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-301 : les PNJ à dialogue propre (maître du kanojedo 7416, coffre de raid, luminomachine) écrivent la
    /// même ligne « [PNJ] Dialogue du PNJ … : question … » que le dialogue commun : c'est la preuve que lit le bot.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class DialoguesSpeciauxJournalTests
    {
        [Fact]
        public void Un_dialogue_propre_ecrit_la_ligne_du_dialogue_commun()
        {
            var avant = Console.Out;
            var lu = new StringWriter();
            Console.SetOut(TextWriter.Synchronized(lu));
            try { NpcHandler.AnnoncerDialogue(7416, 54965, 6, "maître du kanojedo"); }
            finally { Console.SetOut(avant); }

            // Le motif de la fiche du bot (D1a-90, cas pnj-00484) : \[PNJ\] Dialogue du PNJ 7416 : question \d+
            Assert.Matches(new Regex(@"\[PNJ\] Dialogue du PNJ 7416 : question \d+"), lu.ToString());
            Assert.Contains("6 réponses (maître du kanojedo)", lu.ToString());
        }

        [Fact]
        public void Sans_reponse_la_ligne_en_compte_une()
        {
            var avant = Console.Out;
            var lu = new StringWriter();
            Console.SetOut(TextWriter.Synchronized(lu));
            try { NpcHandler.AnnoncerDialogue(8007, 1, 0, "coffre de raid"); }
            finally { Console.SetOut(avant); }

            Assert.Contains("[PNJ] Dialogue du PNJ 8007 : question 1, 1 réponses (coffre de raid).", lu.ToString());
        }
    }
}
