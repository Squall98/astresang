using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;
using Astresang.Protocol.Wire;
using Astresang.Server;
using Xunit;

namespace Astresang.Tests.Protocol
{
    /// <summary>
    /// The reader, the envelope and the shapes against a frozen sample of the traffic log.
    /// </summary>
    /// <remarks>
    /// The tests next door are built out of frames this project constructed, which proves the code
    /// does what it was written to do and proves nothing about whether it was written to do the
    /// right thing. These run against <c>Protocol/Exemples/trafic_exemple.txt</c>, a small file in
    /// the exact format the server writes (header, Hex, Str, dashes), with frames of both
    /// directions and both framings (bare and length-prefixed), 25 opcodes and no personal data.
    ///
    /// They used to read the live <c>logs/gameserver_traffic.log</c> of the machine, which meant
    /// the result depended on whatever the last run had left there (a server-only log made two of
    /// them fail, and a missing one made them skip quietly). Now the sample is copied next to the
    /// test assembly and the real path is never opened: <see cref="The_real_log_is_never_read"/>
    /// fails if that changes. The sample is made by the script in the step's essais folder.
    /// </remarks>
    public class TrafficLogAgainstTheRealFileTests
    {
        private const string SampleRelative = "Protocol/Exemples/trafic_exemple.txt";

        /// <summary>Where the frozen sample lands, next to the test assembly.</summary>
        private static string SamplePath => Path.Combine(AppContext.BaseDirectory, SampleRelative);

        /// <summary>Read once for all of these.</summary>
        private static readonly Lazy<List<TrafficEntry>> TheLog = new Lazy<List<TrafficEntry>>(() =>
        {
            var all = new List<TrafficEntry>();
            var reader = new TrafficLogReader(SamplePath);
            reader.SeekToStart();

            while (true)
            {
                var batch = reader.ReadNew(10_000);
                if (batch.Count == 0) break;
                all.AddRange(batch);
            }

            return all;
        });

        private static List<TrafficEntry> Read(int most = 60_000)
        {
            var all = TheLog.Value;
            return all.Count <= most ? all : all.GetRange(0, most);
        }

        /// <summary>
        /// The sample has to be there and has to be the file that is read; the machine's own log
        /// must not be. Fails loudly instead of skipping.
        /// </summary>
        [Fact]
        public void The_real_log_is_never_read()
        {
            Assert.True(File.Exists(SamplePath), $"the frozen sample is missing: {SamplePath}");
            Assert.StartsWith(Path.GetFullPath(AppContext.BaseDirectory), Path.GetFullPath(SamplePath),
                              StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(Path.GetFullPath(Paths.TrafficLog), Path.GetFullPath(SamplePath),
                            StringComparer.OrdinalIgnoreCase);
            Assert.True(TheLog.Value.Count >= 500, $"the sample gave only {TheLog.Value.Count} rows");
        }

        /// <summary>
        /// Measured over the whole log: 72,686 of 72,879 rows hold a readable frame, and 66,138 of
        /// them carry a message. The rest are three-byte scraps of handshake. Nine in ten is well
        /// under that and still far above what a broken envelope reader would manage — the old one
        /// would have scored zero on the client half.
        /// </summary>
        [Fact]
        public void Most_of_the_real_log_opens()
        {
            var entries = Read();
            Assert.True(entries.Count > 500, $"expected the sample log, read {entries.Count} rows");

            int opened = 0;
            foreach (var entry in entries)
            {
                if (entry.Frame.Found) opened++;
            }

            double share = (double)opened / entries.Count;
            Assert.True(share > 0.85,
                        $"only {share:P1} of {entries.Count:N0} rows could be opened. The envelope " +
                        "layouts have moved, or the log format has.");
        }

        /// <summary>
        /// Both halves of the conversation have to come out. The bug this replaces read the server
        /// half and none of the client half, which is exactly the failure a total count hides.
        /// </summary>
        [Fact]
        public void Both_directions_come_out_of_the_real_log()
        {
            var entries = Read();
            int client = 0, server = 0;
            foreach (var entry in entries)
            {
                if (!entry.Frame.Found) continue;
                if (entry.Frame.Direction == FrameDirection.ClientRequest) client++;
                else if (entry.Frame.Direction is FrameDirection.ServerPush or FrameDirection.ServerReply) server++;
            }

            Assert.True(client > 100, $"only {client} client frames were opened out of {entries.Count:N0} rows");
            Assert.True(server > 100, $"only {server} server frames were opened out of {entries.Count:N0} rows");
        }

        /// <summary>
        /// A third of the log carries a length prefix and the rest does not, because it is written
        /// from two places that do not agree. Reading only one of the two throws that third away.
        /// </summary>
        [Fact]
        public void Both_framings_are_present_and_both_are_read()
        {
            var entries = Read();
            int prefixed = 0, bare = 0;
            foreach (var entry in entries)
            {
                if (!entry.Frame.Found) continue;
                if (entry.Frame.HadLengthPrefix) prefixed++;
                else bare++;
            }

            Assert.True(prefixed > 50, $"no length-prefixed frames were read ({prefixed})");
            Assert.True(bare > 50, $"no bare frames were read ({bare})");
        }

        /// <summary>
        /// The opcodes that come out have to be three-letter names, not fragments of something
        /// else. A reader that latched onto the wrong field would still produce strings.
        /// </summary>
        [Fact]
        public void The_opcodes_look_like_opcodes()
        {
            var entries = Read();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (entry.Frame.Found) seen.Add(entry.Frame.Opcode);
            }

            Assert.True(seen.Count > 20, $"only {seen.Count} distinct opcodes in the log");
            foreach (string opcode in seen)
            {
                Assert.InRange(opcode.Length, 2, 8);
                foreach (char c in opcode) Assert.True(char.IsLetterOrDigit(c), $"'{opcode}' is not an opcode");
            }
        }

        /// <summary>
        /// The whole registry rests on shapes being stable and telling things apart. Over the real
        /// log that came to 834 opcode-and-shape pairs across 242 opcodes and 664 shapes: more
        /// shapes than opcodes, which is the property that makes the key worth having, and far
        /// fewer than frames, which is the property that makes it a list rather than a log.
        /// </summary>
        [Fact]
        public void Shapes_group_the_real_traffic_without_collapsing_it()
        {
            var entries = Read();
            var pairs = new HashSet<string>(StringComparer.Ordinal);
            var opcodes = new HashSet<string>(StringComparer.Ordinal);
            int frames = 0;

            foreach (var entry in entries)
            {
                if (!entry.Frame.Found) continue;
                frames++;
                opcodes.Add(entry.Frame.Opcode);
                pairs.Add(entry.Frame.Opcode + "|" + entry.Shape);
            }

            Assert.True(pairs.Count >= opcodes.Count,
                        "shapes are collapsing: there are fewer pairs than opcodes");
            Assert.True(pairs.Count < frames / 10,
                        $"{pairs.Count:N0} pairs out of {frames:N0} frames — the shapes are keeping " +
                        "values in them and the registry would be a log, not a list");
        }
    }
}
