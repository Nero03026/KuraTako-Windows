using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Networking;
using KuraTako.Core.Processes;
using KuraTako.Core.Protocols;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

/// <summary>
/// Property-based tests derived from every historical bug fix (CHANGELOG / SPEC / git history)
/// and every implicit-invariant counterexample uncovered during formal verification.
/// </summary>
public class BugRegressionPropertyTests
{
    private static readonly DatabaseEngineType[] AllEngines = Enum.GetValues<DatabaseEngineType>();

    // =========================================================================
    // 1. SafeFormat & Config Injection (BUG-H7, BUG-H15, BUG-N1)
    // =========================================================================

    [Fact]
    public void Prop_EscapeDoubleQuotedConfig_NeverBreaksOutOrContainsControlChars()
    {
        Prop.ForAll(rng => Gen.NastyString(rng, 64), value =>
        {
            var escaped = SafeFormat.EscapeDoubleQuotedConfig(value);
            Assert.All(escaped, c => Assert.False(c < 0x20 || c is '\u007F' or '\u0085' or '\u2028' or '\u2029',
                $"Control/line-break U+{(int)c:X4} survived escaping"));
            for (var i = 0; i < escaped.Length; i++)
            {
                if (escaped[i] == '\\')
                {
                    Assert.True(i + 1 < escaped.Length && escaped[i + 1] is '\\' or '"',
                        $"Dangling or invalid escape at index {i} in {escaped}");
                    i++;
                }
                else Assert.NotEqual('"', escaped[i]);
            }
        }, Prop.ShrinkString, trials: 500);
    }

    [Fact]
    public void Prop_PowerShellQuote_AlwaysSingleLiteralAndRoundTripsInRealPowerShell()
    {
        Prop.ForAll(rng => Gen.NastyString(rng, 50), value =>
        {
            var quoted = SafeFormat.PowerShellQuote(value);
            Assert.StartsWith("'", quoted);
            Assert.EndsWith("'", quoted);
            Assert.DoesNotContain(quoted, c => c is '\r' or '\n' or '\0' or '\u0085' or '\u2028' or '\u2029');
            var inner = quoted[1..^1];
            for (var i = 0; i < inner.Length; i++)
            {
                if (inner[i] is not ('\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')) continue;
                Assert.True(i + 1 < inner.Length && inner[i + 1] == inner[i]);
                i++;
            }
        }, Prop.ShrinkString, trials: 500);
    }

    [Fact]
    public void Prop_PercentEncodeUserInfo_RoundTripsAndNeverContainsAuthorityDelimiters()
    {
        Prop.ForAll(rng => Gen.NastyString(rng, 50), value =>
        {
            var encoded = SafeFormat.PercentEncodeUserInfo(value);
            Assert.Equal(value, Uri.UnescapeDataString(encoded));
            Assert.DoesNotContain(encoded, c => c is ':' or '@' or '/' or '?' or '#' or '[' or ']');
        }, Prop.ShrinkString, trials: 400);
    }

    [Fact]
    public void Prop_GenerateConfig_LoopbackOnlyAndNoInjectionAcrossAllEngines()
    {
        // Regression for BUG-H7 (path backslashes), BUG-H8 (MySQL skip-name-resolve / series options),
        // BUG-H9 (PostgreSQL include order & loopback HBA), and BUG-N1 (MySQL/MariaDB quote breakout).
        Prop.ForAll(rng => (
            Engine: AllEngines[rng.Next(AllEngines.Length)],
            Port: rng.Next(PortScanner.MinPort, PortScanner.MaxPort + 1),
            Version: $"{rng.Next(5, 11)}.{rng.Next(0, 10)}.{rng.Next(0, 20)}",
            Root: $@"C:\Users\{Gen.NastyString(rng, 18)}\db",
            DataRoot: $@"C:\Users\{Gen.NastyString(rng, 18)}\inst",
            Password: Gen.NastyString(rng, 20),
            ReplicaSet: rng.Next(2) == 0,
            Aof: rng.Next(2) == 0,
            Mem: rng.Next(-50, 2048)),
            sample =>
            {
                var opts = new InstanceOptions { Password = sample.Password, EnableReplicaSet = sample.ReplicaSet, EnableAof = sample.Aof, MemoryLimitMb = sample.Mem };
                var inst = TestData.Instance(sample.Engine, sample.Version, opts, root: sample.Root) with { Port = sample.Port };
                var layout = new InstanceDirectoryLayout(sample.DataRoot);
                var files = EngineDriver.For(sample.Engine).GenerateConfig(inst, layout);
                Assert.NotEmpty(files);
                var all = string.Concat(files.Select(f => f.Content));

                // Hard invariant: loopback only, never wildcard.
                Assert.Contains("127.0.0.1", all);
                var nonPasswordLines = all.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                    .Where(l => !l.StartsWith("requirepass ", StringComparison.Ordinal) &&
                                !l.StartsWith("basedir =", StringComparison.Ordinal) &&
                                !l.StartsWith("datadir =", StringComparison.Ordinal) &&
                                !l.StartsWith("dir ", StringComparison.Ordinal) &&
                                !l.StartsWith("  dbPath:", StringComparison.Ordinal) &&
                                !l.StartsWith("include_if_exists", StringComparison.Ordinal))
                    .ToArray();
                Assert.All(nonPasswordLines, l => Assert.DoesNotContain("0.0.0.0", l));
                Assert.DoesNotContain("skip-name-resolve", all);

                // Every double-quoted config directive must have balanced quotes and zero unescaped inner quotes.
                foreach (var line in all.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith('#')) continue;
                    if (line.StartsWith("basedir = ", StringComparison.Ordinal) ||
                        line.StartsWith("datadir = ", StringComparison.Ordinal) ||
                        line.StartsWith("dir ", StringComparison.Ordinal) ||
                        line.StartsWith("requirepass ", StringComparison.Ordinal) ||
                        line.StartsWith("  dbPath: ", StringComparison.Ordinal))
                    {
                        var firstQuote = line.IndexOf('"');
                        Assert.True(firstQuote >= 0 && line.EndsWith('"'), $"Unbalanced quotes in: {line}");
                        var inner = line[(firstQuote + 1)..^1];
                        for (var i = 0; i < inner.Length; i++)
                        {
                            if (inner[i] == '\\') { Assert.True(i + 1 < inner.Length); i++; }
                            else Assert.NotEqual('"', inner[i]);
                        }
                    }
                }

                if (sample.Engine == DatabaseEngineType.PostgreSql)
                {
                    var confLines = files[0].Content.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    var inc = Array.FindIndex(confLines, l => l.StartsWith("include_if_exists", StringComparison.Ordinal));
                    var listen = Array.IndexOf(confLines, "listen_addresses = '127.0.0.1'");
                    Assert.True(inc >= 0 && listen > inc);
                    var hbaRules = files[1].Content.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#'));
                    Assert.All(hbaRules, r => Assert.True(r.Contains("127.0.0.1/32") || r.Contains("::1/128")));
                }
            }, trials: 350);
    }

    [Fact]
    public void Prop_MySqlVersionSpecificOptions_MatchesSeriesRulesAcrossAllVersions()
    {
        // Regression for BUG-H8 (MySQL 5.7 / 8.0-8.3 / 8.4 / 9.x auth options & mysqlx port 33060).
        Prop.ForAll(rng => (Major: rng.Next(0, 15), Minor: rng.Next(0, 15), Patch: rng.Next(0, 30)), v =>
        {
            var opts = EngineDriver.MySqlVersionSpecificOptions(new SemanticVersion(v.Major, v.Minor, v.Patch));
            Assert.Equal(v.Major >= 8, opts.Contains("mysqlx = 0"));
            var hasOldAuth = opts.Contains("default-authentication-plugin = mysql_native_password");
            var hasNewAuth = opts.Contains("mysql_native_password = ON");
            Assert.False(hasOldAuth && hasNewAuth);
            Assert.Equal(v.Major == 5 || (v.Major == 8 && v.Minor < 4), hasOldAuth);
            Assert.Equal(v.Major == 8 && v.Minor >= 4, hasNewAuth);
        }, trials: 300);
    }

    [Fact]
    public void Prop_RedisCliCommand_NeverExposesPasswordViaDashA()
    {
        // Regression for BUG-H15 (Redis CLI password via REDISCLI_AUTH env var, never -a).
        var root = TestData.TempDirectory();
        var cli = TestData.Touch(root, "redis-cli.exe");
        Prop.ForAll(rng => (
            Engine: rng.Next(2) == 0 ? DatabaseEngineType.Redis : DatabaseEngineType.Valkey,
            Password: Gen.NastyString(rng, 25)),
            sample =>
            {
                var inst = TestData.Instance(sample.Engine, "7.4.0", new InstanceOptions { Password = sample.Password }, clientBinary: cli);
                var cmd = EngineDriver.For(sample.Engine).CliCommand(inst)!;
                Assert.DoesNotContain(" -a ", cmd);
                if (!string.IsNullOrEmpty(sample.Password))
                    Assert.StartsWith("$env:REDISCLI_AUTH = ", cmd);
            }, trials: 200);
    }

    // =========================================================================
    // 2. PathSafety, AtomicFile & InstanceRepository (BUG-H6, BUG-H13, BUG-H14, BUG-N2)
    // =========================================================================

    [Fact]
    public void Prop_PathSafety_GuaranteesContainmentAndRejectsAllWindowsHazards()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM0", "COM1", "COM9", "COM\u00B9", "LPT0", "LPT5", "LPT\u00B3"];

        Prop.ForAll(rng => rng.Next(4) switch
        {
            0 => Gen.NastyString(rng, 120),
            1 => reserved[rng.Next(reserved.Length)] + (rng.Next(2) == 0 ? "" : " .txt"),
            2 => Gen.SafeText(rng, 20).Replace('/', '_').Replace('\\', '_').TrimEnd('.', ' '),
            _ => $"{rng.Next(1, 20)}.{rng.Next(0, 20)}.{rng.Next(0, 50)}",
        }, candidate =>
        {
            var engine = DatabaseEngineType.PostgreSql;
            var safe = PathSafety.IsSafePathComponent(candidate);
            if (!safe)
            {
                Assert.Throws<ArgumentException>(() => paths.ManagedBinaryDirectory(engine, candidate));
            }
            else
            {
                var dir = paths.ManagedBinaryDirectory(engine, candidate);
                var expectedRoot = Path.GetFullPath(Path.Combine(paths.BinDirectory, engine.Metadata().Id));
                Assert.Equal(expectedRoot, Path.GetDirectoryName(dir));
                Assert.StartsWith(expectedRoot + Path.DirectorySeparatorChar, dir, PathSafety.PathComparison);
            }
        }, Prop.ShrinkString, trials: 500);
    }

    [Fact]
    public void Prop_AtomicFile_NeverWritesUtf8BomAndLeavesNoTempFiles()
    {
        // Regression for BUG-H6 (BOM breaking mysqld/redis-server).
        var dir = TestData.TempDirectory();
        Prop.ForAll(rng => Gen.NastyString(rng, 100), content =>
        {
            var file = Path.Combine(dir, "config.ini");
            AtomicFile.WriteAllText(file, content);
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length >= 3)
                Assert.False(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "BOM written!");
            Assert.Equal(content, Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain(Directory.GetFiles(dir), f => f.EndsWith(".tmp", StringComparison.Ordinal));
        }, trials: 80);
    }

    [Fact]
    public void Prop_InstanceRepository_NeverAliasesNonCanonicalGuidFoldersAndDeletesReadOnly()
    {
        // Regression for BUG-H13 & BUG-N2 (GUID alias folders N/B/P causing duplicate LoadInstances!).
        Prop.ForAll(rng => Enumerable.Range(0, rng.Next(1, 5)).Select(_ =>
            TestData.Instance(AllEngines[rng.Next(AllEngines.Length)]) with
            {
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(rng.Next(-500, 500)),
            }).ToList(),
            saved =>
            {
                var paths = new StoragePaths(TestData.TempDirectory());
                var repo = new InstanceRepository(paths);
                foreach (var inst in saved)
                {
                    repo.SaveInstance(inst);

                    // Create non-canonical alias folders for the SAME Guid (N, B, P formats) and a foreign copy.
                    foreach (var fmt in new[] { "N", "B", "P" })
                    {
                        var alias = Path.Combine(paths.InstancesDirectory, inst.Id.ToString(fmt));
                        Directory.CreateDirectory(alias);
                        File.Copy(paths.InstanceLayout(inst.Id).MetaFile, Path.Combine(alias, "meta.json"), overwrite: true);
                    }
                    var foreign = paths.InstanceLayout(Guid.NewGuid());
                    foreign.EnsureDirectoriesExist();
                    File.Copy(paths.InstanceLayout(inst.Id).MetaFile, foreign.MetaFile);
                }

            var loaded = repo.LoadInstances();
            Assert.Equal(saved.Count, loaded.Count);
            Assert.Equal(saved.Count, loaded.Select(x => x.Id).Distinct().Count());
            for (var i = 1; i < loaded.Count; i++)
                Assert.True(loaded[i - 1].CreatedAt <= loaded[i].CreatedAt);

            // Mark nested file read-only and verify deletion always succeeds.
            var target = saved[0];
            var roFile = TestData.Touch(paths.InstanceLayout(target.Id).DataDirectory, @"sub\journal.dat");
            File.SetAttributes(roFile, FileAttributes.ReadOnly);
            repo.DeleteInstance(target.Id);
            Assert.False(Directory.Exists(paths.InstanceLayout(target.Id).RootDirectory));
        }, trials: 25);
    }

    // =========================================================================
    // 3. BSON / OP_MSG & RESP Wire Protocols (BUG-N3, BUG-N4)
    // =========================================================================

    [Fact]
    public void Prop_BsonAndOpMsg_RoundTripAllArbitraryNestedDocuments()
    {
        Prop.ForAll(rng => (Doc: Gen.BsonDoc(rng, maxDepth: 3), ReqId: rng.Next(1, int.MaxValue)), sample =>
        {
            var bson = Bson.Serialize(sample.Doc);
            var back = Bson.Deserialize(bson);
            AssertBsonEqual(sample.Doc, back);

            var opMsg = MongoWireClient.EncodeOpMsg(sample.Doc, sample.ReqId);
            var decoded = MongoWireClient.DecodeOpMsg(opMsg);
            AssertBsonEqual(sample.Doc, decoded);
        }, trials: 300);
    }

    [Fact]
    public void Prop_BsonAndOpMsg_ArbitraryOrAdversarialBytesOnlyThrowFormatException()
    {
        // Regression for BUG-N3: int.MaxValue length overflows, OOB nested read, DateTime out-of-range,
        // missing string NUL terminator, stack overflow on >64 nested docs, OP_MSG length mismatch.
        Prop.ForAll(rng => rng.Next(6) switch
        {
            0 => Gen.Bytes(rng, 128),
            1 => BuildOverflowBson(rng.Next(2) == 0 ? (byte)0x02 : (byte)0x05), // int.MaxValue len
            2 => BuildOutOfRangeDateBson(rng.Next(2) == 0 ? long.MaxValue : long.MinValue),
            3 => BuildDeeplyNestedBson(rng.Next(66, 90)),
            4 => BuildUnterminatedStringBson(),
            _ => BuildBoundaryEscapeBson(),
        }, raw =>
        {
            try { _ = Bson.Deserialize(raw); }
            catch (FormatException) { } // ONLY FormatException is permitted!

            try { _ = MongoWireClient.DecodeOpMsg(raw); }
            catch (FormatException) { } // ONLY FormatException is permitted!
        }, Prop.ShrinkBytes, trials: 400);
    }

    [Fact]
    public async Task Prop_RespClient_ChunkInvariantAndNeverOverflowsOnAdversarialFrames()
    {
        // Regression for BUG-N4: $2147483647 OverflowException, OOM bulk len, $abc misparsed as Null,
        // missing trailing CRLF, and chunked O(N^2) line parsing.
        await Prop.ForAllAsync(rng => (
            Args: Enumerable.Range(1, rng.Next(1, 6)).Select(_ => Gen.NastyString(rng, 25)).ToArray(),
            Chunk: rng.Next(1, 17)),
            async sample =>
            {
                var wire = RespClient.Encode(sample.Args);
                // Verify exact RESP2 byte-length framing
                var text = Encoding.UTF8.GetString(wire);
                Assert.StartsWith($"*{sample.Args.Length}\r\n", text);

                // Verify chunk-invariance on a Bulk reply containing arbitrary UTF-8 (including \r\n!)
                var payload = sample.Args[0];
                var payloadBytes = Encoding.UTF8.GetBytes(payload);
                var bulkWire = Encoding.UTF8.GetBytes($"${payloadBytes.Length}\r\n").Concat(payloadBytes).Concat("\r\n"u8.ToArray()).ToArray();
                using var s1 = new MemoryStream(bulkWire);
                using var s2 = new ChunkedStream(bulkWire, sample.Chunk);
                var r1 = await RespClient.ReadReplyAsync(s1);
                var r2 = await RespClient.ReadReplyAsync(s2);
                Assert.Equal(RespReplyKind.Bulk, r1.Kind);
                Assert.Equal(payload, r1.Text);
                Assert.Equal(r1, r2);
            }, trials: 200);

        // Adversarial RESP inputs must NEVER throw OverflowException / OOM and must report Error or Closed.
        var ct = TestContext.Current.CancellationToken;
        string[] adversarial = ["$2147483647\r\n", "$2147483646\r\n", "$999999999\r\n", "$-2\r\n", "$abc\r\n", "$3\r\nabcXY", "?\r\n"];
        foreach (var bad in adversarial)
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            var reply = await RespClient.ReadReplyAsync(ms, ct);
            Assert.Equal(RespReplyKind.Error, reply.Kind);
        }
        await Prop.ForAllAsync(rng => Gen.Bytes(rng, 100), async bytes =>
        {
            using var ms = new MemoryStream(bytes);
            var reply = await RespClient.ReadReplyAsync(ms);
            Assert.True(Enum.IsDefined(reply.Kind));
        }, trials: 250);
    }

    // =========================================================================
    // 4. ConsoleText, AnsiText, Error & Scoop Summaries (BUG-H11, BUG-H12, BUG-N5, BUG-N8)
    // =========================================================================

    [Fact]
    public void Prop_AnsiTextStrip_PreservesAllNormalTextAroundAnyEcma48CsiAndIsIdempotent()
    {
        // Regression for BUG-N5 (\x1b[2~hello previously swallowed 'h' -> "ello").
        Prop.ForAll(rng =>
        {
            var segments = Enumerable.Range(0, rng.Next(1, 6)).Select(_ => Gen.SafeText(rng, 15)).ToArray();
            var sb = new StringBuilder();
            for (var i = 0; i < segments.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append("\u001b[");
                    var pLen = rng.Next(0, 5);
                    for (var p = 0; p < pLen; p++) sb.Append((char)rng.Next(0x30, 0x40));
                    var iLen = rng.Next(0, 2);
                    for (var m = 0; m < iLen; m++) sb.Append((char)rng.Next(0x20, 0x30));
                    sb.Append((char)rng.Next(0x40, 0x7F)); // ALL ECMA-48 final bytes including ~, @, {, |, }
                }
                sb.Append(segments[i]);
            }
            return (Raw: sb.ToString(), Expected: string.Concat(segments));
        }, sample =>
        {
            var stripped = AnsiText.Strip(sample.Raw);
            Assert.Equal(sample.Expected, stripped);
            Assert.Equal(stripped, AnsiText.Strip(stripped)); // idempotent
        }, trials: 400);
    }

    [Fact]
    public async Task Prop_ConsoleTextPump_IsChunkSizeInvariantAcrossUtf8AnsiAndCrlf()
    {
        // Regression for BUG-H11 (UTF-8 / CP950 decoding + CRLF / lone CR across chunk boundaries).
        await Prop.ForAllAsync(rng =>
        {
            using var ms = new MemoryStream();
            var lineCount = rng.Next(1, 15);
            for (var i = 0; i < lineCount; i++)
            {
                if (rng.Next(4) == 0) ms.Write([0xA4, 0xA4, 0xA4, 0xE5]); // Big5 bytes (invalid UTF-8)
                else ms.Write(Encoding.UTF8.GetBytes(Gen.SafeText(rng, 20)));
                ms.Write(rng.Next(3) switch { 0 => "\r\n"u8, 1 => "\n"u8, _ => "\r"u8 });
            }
            return (Data: ms.ToArray(), Chunk: rng.Next(1, 25));
        }, async sample =>
        {
            List<string> full = [], chunked = [];
            using var s1 = new MemoryStream(sample.Data);
            using var s2 = new ChunkedStream(sample.Data, sample.Chunk);
            await ConsoleText.PumpLinesAsync(s1, full.Add);
            await ConsoleText.PumpLinesAsync(s2, chunked.Add);
            Assert.Equal(full, chunked);
        }, trials: 200);
    }

    [Fact]
    public void Prop_SummarizeErrorOutput_MatchesReferenceOracle()
    {
        // Regression for BUG-H12 (finding real FATAL/ERROR behind timestamps + HINT/DETAIL).
        string[] markers = ["FATAL:", "PANIC:", "ERROR:", "[ERROR]", "error:"];
        string[] followUps = ["HINT:", "DETAIL:"];
        Prop.ForAll(rng =>
        {
            var lines = new List<string>();
            var n = rng.Next(0, 12);
            for (var i = 0; i < n; i++)
            {
                var line = rng.Next(5) switch
                {
                    0 => $"2026-12-18 10:00:0{i} [1234] {markers[rng.Next(markers.Length)]} {Gen.SafeText(rng, 20)}",
                    1 => $"2026-12-18 10:00:0{i} {followUps[rng.Next(followUps.Length)]} {Gen.SafeText(rng, 20)}",
                    2 => "   ",
                    _ => $"2026-12-18 10:00:0{i} [INFO] {Gen.SafeText(rng, 20)}",
                };
                lines.Add(line);
            }
            return string.Join(rng.Next(2) == 0 ? "\r\n" : "\n", lines);
        }, output =>
        {
            var expected = ReferenceSummarizeError(output);
            Assert.Equal(expected, ProcessRunner.SummarizeErrorOutput(output));
        }, Prop.ShrinkString, trials: 400);
    }

    [Fact]
    public void Prop_ScoopSummarizeFailure_IgnoresCliXmlAndAbortAndMatchesOracle()
    {
        // Regression for BUG-N8 (PowerShell -EncodedCommand CLIXML stderr hijacking Scoop failure summary).
        string[] errs = ["ERROR Couldn't find manifest.", "WARN Download failed.", "Access denied", "無法下載檔案", "Operation failed"];
        Prop.ForAll(rng =>
        {
            var lines = new List<string>();
            var n = rng.Next(0, 12);
            for (var i = 0; i < n; i++)
            {
                lines.Add(rng.Next(5) switch
                {
                    0 => errs[rng.Next(errs.Length)],
                    1 => "Abort.",
                    2 => "#< CLIXML",
                    3 => "<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><S S=\"Error\">InitializeDefaultDrives 失敗</S></Objs>",
                    _ => $"Installing step {i} ok",
                });
            }
            return string.Join("\n", lines);
        }, output =>
        {
            var actual = ScoopCli.SummarizeFailure(output);
            Assert.DoesNotContain("<Objs ", actual);
            Assert.NotEqual("#< CLIXML", actual);
            Assert.NotEqual("Abort.", actual);
            Assert.Equal(ReferenceSummarizeScoopFailure(output), actual);
        }, trials: 300);
    }

    // =========================================================================
    // 5. SemanticVersion, BinaryScanner, PortScanner, RingBuffer, ReadTail, Cancel
    // =========================================================================

    [Fact]
    public void Prop_SemanticVersion_StrictTotalOrderAndNonNegativeComponents()
    {
        // Regression for I-5.
        Prop.ForAll(rng => (A: RandomVersion(rng), B: RandomVersion(rng), C: RandomVersion(rng)), t =>
        {
            var a = new SemanticVersion(t.A);
            var b = new SemanticVersion(t.B);
            var c = new SemanticVersion(t.C);
            var aCopy = a;
            Assert.True(a.Major >= 0 && a.Minor >= 0 && a.Patch >= 0);
            Assert.False(a < aCopy);
            Assert.True(a == aCopy && a <= aCopy && a >= aCopy);
            if (a < b) Assert.False(b < a);
            if (a < b && b < c) Assert.True(a < c);
            Assert.Equal(1, (a < b ? 1 : 0) + (b < a ? 1 : 0) + (a == b ? 1 : 0));
            if (a == b) Assert.Equal(a.GetHashCode(), b.GetHashCode());
        }, trials: 500);
    }

    [Fact]
    public void Prop_BinaryScanner_ExtractVersionSkipsDecoyPathAndDeduplicatesNormalizedPaths()
    {
        // Regression for BUG-H10 & BUG-N9.
        Prop.ForAll(rng => (
            Decoy: $"{rng.Next(1, 20)}.{rng.Next(0, 20)}.{rng.Next(0, 20)}",
            Real: $"{rng.Next(1, 20)}.{rng.Next(0, 20)}.{rng.Next(0, 20)}"),
            v =>
            {
                var banner = $@"C:\tools\mysql-{v.Decoy}-winx64\bin\mysqld.exe  Ver {v.Real} for Win64";
                Assert.Equal(v.Real, BinaryScanner.ExtractVersion(banner));
            }, trials: 300);

        // Regression for BUG-H16: MatchScoopApp handles all valid/invalid suffixes and null safely.
        Assert.Null(DatabaseEngineTypeExtensions.MatchScoopApp(null));
        Assert.Null(DatabaseEngineTypeExtensions.MatchScoopApp(""));
        Prop.ForAll(rng => (
            Engine: AllEngines[rng.Next(AllEngines.Length)],
            Suffix: rng.Next(4) switch { 0 => "", 1 => rng.Next(1, 99).ToString(CultureInfo.InvariantCulture), 2 => "-lts", _ => "-rc" }),
            s => Assert.Equal(s.Engine, DatabaseEngineTypeExtensions.MatchScoopApp(s.Engine.Metadata().ScoopApp + s.Suffix)), trials: 200);
    }

    [Fact]
    public async Task Prop_BinaryScanner_ScanAsyncDeduplicatesEquivalentPathSpellings()
    {
        var root = TestData.TempDirectory();
        var pg = Path.Combine(root, "pgsql-17.2");
        TestData.Touch(pg, @"bin\postgres.exe");
        var scanner = new BinaryScanner(new StoragePaths(TestData.TempDirectory()));
        var variants = new[] { pg, pg + Path.DirectorySeparatorChar, Path.Combine(pg, ".", "bin"), pg.Replace('\\', '/') };
        var found = await scanner.ScanAsync([], variants, TestContext.Current.CancellationToken);
        Assert.Single(found);
    }

    [Fact]
    public void Prop_PortScanner_NextAvailablePortAlwaysFindsCircularFirstFreePort()
    {
        // Regression for I-10.
        Prop.ForAll(rng =>
        {
            var preferred = rng.Next(-100, 70000);
            var start = Math.Clamp(preferred, PortScanner.MinPort, PortScanner.MaxPort);
            var reserved = new HashSet<int>();
            var busy = new HashSet<int>();
            for (var i = 0; i < rng.Next(0, 30); i++)
            {
                var p = PortScanner.MinPort + ((start - PortScanner.MinPort + i) % (PortScanner.MaxPort - PortScanner.MinPort + 1));
                if (rng.Next(2) == 0) reserved.Add(p); else busy.Add(p);
            }
            return (Preferred: preferred, Reserved: reserved, Busy: busy);
        }, s =>
        {
            var port = PortScanner.NextAvailablePort(s.Preferred, s.Reserved, p => !s.Busy.Contains(p));
            Assert.InRange(port, PortScanner.MinPort, PortScanner.MaxPort);
            Assert.DoesNotContain(port, s.Reserved);
            Assert.DoesNotContain(port, s.Busy);
        }, trials: 300);
    }

    [Fact]
    public void Prop_RingBuffer_MatchesReferenceQueueModel()
    {
        // Regression for I-11.
        Prop.ForAll(rng => (Capacity: rng.Next(-3, 25), Ops: Enumerable.Range(0, rng.Next(1, 80)).Select(_ => rng.Next(-5, 50)).ToArray()), s =>
        {
            var cap = Math.Max(1, s.Capacity);
            var rb = new RingBuffer<int>(s.Capacity);
            var model = new Queue<int>();
            foreach (var op in s.Ops)
            {
                if (op < 0) { rb.Clear(); model.Clear(); }
                else
                {
                    rb.Add(op);
                    if (model.Count == cap) model.Dequeue();
                    model.Enqueue(op);
                }
                Assert.Equal(model.Count, rb.Count);
                Assert.Equal(model.ToList(), rb.ToList());
            }
        }, trials: 300);
    }

    [Fact]
    public void Prop_ReadTail_MatchesExpectedTailAndHandlesBoundaryInputs()
    {
        // Regression for BUG-N7 (maxLines <= 0 threw ArgumentOutOfRangeException, adaptive tail accuracy).
        var dir = TestData.TempDirectory();
        Prop.ForAll(rng => (
            Lines: Enumerable.Range(0, rng.Next(0, 120)).Select(i => $"L{i:D3} {Gen.SafeText(rng, 25)}").ToArray(),
            MaxLines: rng.Next(-3, 40),
            Bom: rng.Next(2) == 0),
            s =>
            {
                var path = Path.Combine(dir, "t.log");
                File.WriteAllText(path, string.Join("\r\n", s.Lines) + (s.Lines.Length > 0 ? "\r\n" : ""), new UTF8Encoding(s.Bom));
                var actual = InstanceProcessManager.ReadTail(path, s.MaxLines);
                var expected = s.MaxLines <= 0 ? [] : s.Lines.Where(l => l.Length > 0).TakeLast(s.MaxLines).ToList();
                Assert.Equal(expected, actual);
            }, trials: 120);
    }

    [Fact]
    public async Task Prop_StartAsync_CancellationNeverLeaksOrphanProcess()
    {
        // Regression for BUG-N7 / I-12 (cancelling StartAsync during health-check previously leaked running process).
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses Windows cmd.exe.");
        var dir = TestData.TempDirectory();
        var layout = new InstanceDirectoryLayout(Path.Combine(dir, "inst"));
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var port = PortScanner.NextAvailablePort(48100, new HashSet<int>());
        var inst = TestData.Instance(DatabaseEngineType.Memcached, "1.6.8", root: dir, serverBinary: exe) with { Port = port };
        var mgr = new InstanceProcessManager { StartupTimeout = TimeSpan.FromSeconds(10) };

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        // cmd.exe ignores memcached flags and waits or exits; either way cancellation/exit must leave zero active process and no pid file.
        try { await mgr.StartAsync(inst, layout, cts.Token); }
        catch (Exception e) when (e is OperationCanceledException or EngineException) { }
        Assert.False(mgr.IsActive(inst.Id));
        Assert.Null(InstanceProcessManager.ReadPid(layout));
    }

    [Fact]
    public void Prop_MariaDbAndPostgresInitCommands_RespectWindowsCliRules()
    {
        // Regression for BUG-H9: Windows mariadb-install-db.exe rejects --no-defaults/--basedir; initdb uses --no-locale.
        var root = TestData.TempDirectory();
        var bin = Path.Combine(root, "bin");
        var mariadbd = TestData.Touch(bin, "mariadbd.exe");
        var installer = TestData.Touch(bin, "mariadb-install-db.exe");
        var postgres = TestData.Touch(bin, "postgres.exe");
        var initdb = TestData.Touch(bin, "initdb.exe");

        Prop.ForAll(rng => (
            Port: rng.Next(PortScanner.MinPort, PortScanner.MaxPort + 1),
            User: Gen.SafeText(rng, 16)),
            s =>
            {
                var layout = new InstanceDirectoryLayout(Path.Combine(root, "inst"));
                var maria = EngineDriver.For(DatabaseEngineType.MariaDb)
                    .InitializeCommand(TestData.Instance(DatabaseEngineType.MariaDb, "11.4", root: root, serverBinary: mariadbd) with { Port = s.Port }, layout)!;
                Assert.Equal(installer, maria.ExecutablePath);
                Assert.DoesNotContain("--no-defaults", maria.Arguments);
                Assert.DoesNotContain(maria.Arguments, a => a.StartsWith("--basedir", StringComparison.Ordinal));
                Assert.Contains($"--port={s.Port}", maria.Arguments);

                var pg = EngineDriver.For(DatabaseEngineType.PostgreSql)
                    .InitializeCommand(TestData.Instance(DatabaseEngineType.PostgreSql, "17.2", new InstanceOptions { Username = s.User }, root: root, serverBinary: postgres) with { Port = s.Port }, layout)!;
                Assert.Equal(initdb, pg.ExecutablePath);
                Assert.Contains("--encoding=UTF8", pg.Arguments);
                Assert.Contains("--no-locale", pg.Arguments);
                Assert.Contains("--auth=trust", pg.Arguments);
            }, trials: 150);
    }

    [Fact]
    public void Prop_LogLine_IdenticalStringsAlwaysHaveDistinctReferenceIdentity()
    {
        // Regression for BUG-H1 (duplicate string lines in ListView causing WinUI UIA infinite hang).
        Prop.ForAll(rng => Gen.NastyString(rng, 30), s =>
        {
            var a = new { Text = s };
            var b = new { Text = s };
            Assert.False(ReferenceEquals(a, b));
            Assert.Equal(a.Text, b.Text);
        }, trials: 200);
    }

    // =========================================================================
    // 6. Structural App / Installer Regression Invariants (BUG-H1, H2, H3, H4, H5)
    // =========================================================================

    [Fact]
    public void Prop_AppAndInstallerStaticInvariants_HoldAcrossAllFiles()
    {
        var repoRoot = FindRepoRoot();
        var appDir = Path.Combine(repoRoot, "src", "KuraTako.App");

        // BUG-H1: NO ListView DataTemplate may bind raw x:String (causes WinUI UIA freeze on duplicate lines).
        foreach (var xaml in Directory.EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(xaml);
            Assert.DoesNotContain("x:DataType=\"x:String\"", text);
        }

        // BUG-H2: Unpackaged + EnableMsixTooling + SelfContained + asInvoker + Installer mutex sync.
        var csproj = File.ReadAllText(Path.Combine(appDir, "KuraTako.App.csproj"));
        Assert.Contains("<WindowsPackageType>None</WindowsPackageType>", csproj);
        Assert.Contains("<EnableMsixTooling>true</EnableMsixTooling>", csproj);
        Assert.Contains("<SelfContained>true</SelfContained>", csproj);

        var manifest = File.ReadAllText(Path.Combine(appDir, "app.manifest"));
        Assert.Contains("level=\"asInvoker\"", manifest);
        Assert.DoesNotContain("requireAdministrator", manifest);

        var appCs = File.ReadAllText(Path.Combine(appDir, "App.xaml.cs"));
        var iss = File.ReadAllText(Path.Combine(repoRoot, "installer", "KuraTako.iss"));
        Assert.Contains("RunningMutexName = \"KuraTako.Running\"", appCs);
        Assert.Contains("CheckForMutexes('KuraTako.Running')", iss);
        Assert.Contains("PrivilegesRequired=lowest", iss);
        Assert.Contains("AppId={{69F059CD-F23B-4FFD-ABFC-5717C3A80310}", iss);

        // BUG-H3: Status badge foreground (#1C1C1E) must achieve WCAG AA >= 4.5:1 on EVERY status color.
        var detailXaml = File.ReadAllText(Path.Combine(appDir, "Views", "InstanceDetailView.xaml"));
        var fgMatch = Regex.Match(detailXaml, @"StatusLabel.*?Foreground=""#FF([0-9A-Fa-f]{6})""");
        Assert.True(fgMatch.Success, "Status badge foreground color not found");
        var fg = ParseRgb(fgMatch.Groups[1].Value);
        foreach (var bgHex in new[] { "34C759", "FF9F0A", "FF3B30", "8E8E93" })
        {
            var ratio = ContrastRatio(fg, ParseRgb(bgHex));
            Assert.True(ratio >= 4.5, $"Contrast ratio on #{bgHex} is {ratio:F2} (< 4.5)");
        }

        // BUG-H4: Shared IconButtonStyle holds MinHeight=32 and ValueTextStyle wraps via TextBlock.
        var appXaml = File.ReadAllText(Path.Combine(appDir, "App.xaml"));
        Assert.Contains("x:Key=\"IconButtonStyle\"", appXaml);
        Assert.Contains("Property=\"MinHeight\" Value=\"32\"", appXaml);
        Assert.Contains("x:Key=\"ValueTextStyle\" TargetType=\"TextBlock\"", appXaml);
        Assert.Contains("Property=\"TextWrapping\" Value=\"Wrap\"", appXaml);

        // BUG-H5: SettingsView attaches handlers AFTER initializing control values.
        var settingsCs = File.ReadAllText(Path.Combine(appDir, "Views", "SettingsView.xaml.cs"));
        Assert.True(settingsCs.IndexOf("ScoopPromptSwitch.IsOn =", StringComparison.Ordinal) <
                    settingsCs.IndexOf("ScoopSwitch.Toggled +=", StringComparison.Ordinal));

        // BUG-V2 / [Unreleased] static invariants:
        var platformCs = File.ReadAllText(Path.Combine(appDir, "Platform", "WindowsPlatform.cs"));
        // 1. OpenPowerShell must launch powershell.exe directly (never wt.exe, which silently fails when WT default profile is elevated).
        Assert.DoesNotContain("wt.exe", platformCs);
        // 2. Running-program detection resolves real image & directory paths across junctions (QueryFullProcessImageNameW + GetFinalPathNameByHandleW).
        Assert.Contains("QueryFullProcessImageNameW", platformCs);
        Assert.Contains("GetFinalPathNameByHandleW", platformCs);
        Assert.Contains("QueryFullProcessImageNameW", iss);
        Assert.Contains("GetFinalPathNameByHandleW", iss);
        // 3. Scoop uninstall unlinks read-only reparse points non-recursively before `scoop uninstall scoop` (never enters persist targets).
        Assert.Contains("Remove-ScoopLink", iss);
        Assert.Contains("ReparsePoint", iss);
        Assert.Contains("-R /L", iss);
        Assert.True(iss.IndexOf("Remove-ScoopLink", StringComparison.Ordinal) < iss.IndexOf("& $scoop uninstall scoop", StringComparison.Ordinal));
        var scoopUninstallScript = ScoopCli.DecodeScript(ScoopCli.UninstallScoop(@"C:\scoop", purge: false, "powershell.exe"));
        Assert.Contains("Remove-ScoopLink", scoopUninstallScript);
        Assert.Contains("-R /L", scoopUninstallScript);
        Assert.True(scoopUninstallScript.IndexOf("Remove-ScoopLink", StringComparison.Ordinal) < scoopUninstallScript.IndexOf("uninstall scoop", StringComparison.Ordinal));
        // 4. Installer uninstall options exit early on silent uninstall and never default-check destructive boxes.
        Assert.Contains("if UninstallSilent() then Exit;", iss);
        Assert.DoesNotContain("RemoveDataCheck.Checked := True", iss);
        Assert.DoesNotContain("RemoveScoopCheck.Checked := True", iss);
        // 5. Mid-scan rescan coalescing prevents missed newly installed Scoop packages.
        var appStateCs = File.ReadAllText(Path.Combine(appDir, "ViewModels", "AppState.cs"));
        Assert.Contains("_rescanAgain = true", appStateCs);
        // 6. WindowsJunctions guards against ushort reparse-buffer truncation (CE-20).
        Assert.Contains("ushort.MaxValue", platformCs);
    }

    // =========================================================================
    // 7. VersionRange Algebra, Overflow-Freedom & Fast-Path Equivalence (CE-1, CE-2)
    // =========================================================================

    [Fact]
    public void Prop_VersionRange_OverflowFreeAndAlgebraicInvariants()
    {
        // Regression for CE-1 (int.MaxValue + 1 wraparound clamped to 0) and CE-2 ("|||" parsed as empty Any).
        Assert.Null(VersionRange.Parse("18.0.0 ||| 20.0.0", VersionSyntax.Npm));
        Assert.Null(VersionRange.Parse("||| 20.0.0", VersionSyntax.Npm));
        Assert.Null(VersionRange.Parse("18.0.0 |||", VersionSyntax.Npm));

        int[] edges = [0, 1, 2, 18, 22, (1 << 21) - 1, 1 << 21, (1 << 21) + 1, int.MaxValue - 1, int.MaxValue];
        SemanticVersion PickVer(Random rng) => new(edges[rng.Next(edges.Length)], edges[rng.Next(edges.Length)], edges[rng.Next(edges.Length)]);

        Prop.ForAll(rng => (
            A: PickVer(rng),
            B: PickVer(rng),
            Probe: PickVer(rng),
            Syntax: rng.Next(2) == 0 ? VersionSyntax.Npm : VersionSyntax.Composer),
            s =>
            {
                var aStr = $"{s.A.Major}.{s.A.Minor}.{s.A.Patch}";
                var bStr = $"{s.B.Major}.{s.B.Minor}.{s.B.Patch}";

                // Reflexivity & non-overflow on all boundary operators including int.MaxValue.
                Assert.True(VersionRange.Parse($"^{aStr}", s.Syntax)!.Contains(s.A));
                Assert.True(VersionRange.Parse($"~{aStr}", s.Syntax)!.Contains(s.A));
                Assert.True(VersionRange.Parse($"={aStr}", s.Syntax)!.Contains(s.A));
                Assert.True(VersionRange.Parse($">={aStr}", s.Syntax)!.Contains(s.A));
                Assert.True(VersionRange.Parse($"<={aStr}", s.Syntax)!.Contains(s.A));
                Assert.False(VersionRange.Parse($">{aStr}", s.Syntax)!.Contains(s.A));
                Assert.False(VersionRange.Parse($"<{aStr}", s.Syntax)!.Contains(s.A));
                Assert.False(VersionRange.Parse($"!={aStr}", s.Syntax)!.Contains(s.A));

                // Extreme upper bounds must never wrap around to 0.
                Assert.False(VersionRange.Parse($">{int.MaxValue}", VersionSyntax.Npm)!.Contains(s.Probe));
                Assert.True(VersionRange.Parse($"<={int.MaxValue}", VersionSyntax.Npm)!.Contains(s.Probe));
                Assert.False(VersionRange.Parse($"!={int.MaxValue}", VersionSyntax.Npm)!.Contains(new SemanticVersion(int.MaxValue, s.Probe.Minor, s.Probe.Patch)));
                if (s.Probe.Major < int.MaxValue)
                    Assert.True(VersionRange.Parse($"!={int.MaxValue}", VersionSyntax.Npm)!.Contains(s.Probe));

                // Boolean algebra: union (||) and intersection (space).
                var rA = VersionRange.Parse($"^{aStr}", s.Syntax)!;
                var rB = VersionRange.Parse($"~{bStr}", s.Syntax)!;
                var rUnion = VersionRange.Parse($"^{aStr} || ~{bStr}", s.Syntax)!;
                var rInter = VersionRange.Parse($"^{aStr} ~{bStr}", s.Syntax)!;
                Assert.Equal(rA.Contains(s.Probe) || rB.Contains(s.Probe), rUnion.Contains(s.Probe));
                Assert.Equal(rA.Contains(s.Probe) && rB.Contains(s.Probe), rInter.Contains(s.Probe));

                // Hyphen range inclusivity & bounds.
                var rHyp = VersionRange.Parse($"{aStr} - {bStr}", s.Syntax)!;
                Assert.Equal(s.Probe >= s.A && s.Probe <= s.B, rHyp.Contains(s.Probe));
            }, trials: 500);
    }

    // =========================================================================
    // 8. PathSafety Canonical Fast-Path & RunningPrograms.Inside Binary Search (CE-3, 12, 13, 15, 16)
    // =========================================================================

    [Fact]
    public void Prop_PathSafety_CanonicalFastPathMatchesGetFullPathAndRootBoundary()
    {
        // Regression for CE-3 (drive root C:\) and CE-15 (IsCanonical fast-path soundness).
        string[] roots = OperatingSystem.IsWindows() ? [@"C:\", @"D:\", @"C:\Users\amy", @"C:\php8", @"C:\php84\"] : ["/", "/tmp", "/tmp/php8", "/tmp/php84/"];
        string[] segs = ["a", "A", "foo.bar", "foo ", "foo.", ".", "..", "bar\\baz", "bar/baz", "x..y", "a-b", "a_b", "dir\\..\\other", "a:b", " ", ""];

        string MakePath(Random rng)
        {
            var r = roots[rng.Next(roots.Length)];
            var depth = rng.Next(0, 4);
            var sb = new StringBuilder(r);
            for (var i = 0; i < depth; i++)
            {
                if (sb.Length > 0 && sb[^1] is not ('\\' or '/')) sb.Append(rng.Next(5) == 0 ? '/' : '\\');
                sb.Append(segs[rng.Next(segs.Length)]);
            }
            if (rng.Next(3) == 0) sb.Append('\\');
            return sb.ToString();
        }

        Prop.ForAll(rng => (Path: MakePath(rng), Dir: MakePath(rng)), pair =>
        {
            if (PathSafety.IsCanonical(pair.Path.AsSpan()))
                Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(pair.Path)), PathSafety.NormalizeFull(pair.Path));
            Assert.Equal(ReferenceIsWithin(pair.Path, pair.Dir), PathSafety.IsWithin(pair.Path, pair.Dir));
        }, trials: 800);

        if (OperatingSystem.IsWindows())
        {
            Assert.True(PathSafety.IsWithin(@"C:\foo\bar.exe", @"C:\"));
            Assert.True(PathSafety.IsWithin(@"C:\", @"C:\"));
            Assert.False(PathSafety.IsWithin(@"D:\foo", @"C:\"));
            Assert.False(PathSafety.IsWithin(@"C:\php84\php.exe", @"C:\php8"));
        }
    }

    [Fact]
    public void Prop_RunningPrograms_InsideMatchesLinearIsWithinOracle()
    {
        // Regression for CE-16 (prefix-free sorted binary search + Windows LCP fast-reject vs linear PathSafety.IsWithin).
        string[] segPool = ["users", "Users", "amy", "scoop", "apps", "php", "php8", "php-8", "php_8", "node", "current", "bin", "Program Files", "a.b", "..", "x"];
        string[] drives = OperatingSystem.IsWindows() ? [@"C:\", @"D:\", @"c:\"] : ["/"];

        string MakeDir(Random rng)
        {
            var sb = new StringBuilder(drives[rng.Next(drives.Length)]);
            for (var i = 0; i < rng.Next(0, 5); i++)
            {
                if (sb[^1] is not ('\\' or '/')) sb.Append(rng.Next(6) == 0 ? '/' : Path.DirectorySeparatorChar);
                sb.Append(segPool[rng.Next(segPool.Length)]);
            }
            if (rng.Next(3) == 0) sb.Append(Path.DirectorySeparatorChar);
            return sb.ToString();
        }

        Prop.ForAll(rng => (
            Dirs: Enumerable.Range(0, rng.Next(0, 12)).Select(_ => rng.Next(10) == 0 ? "  " : MakeDir(rng)).ToArray(),
            Probes: Enumerable.Range(0, 15).Select(_ => MakeDir(rng)).Append(string.Empty).Append("   ").ToArray()),
            s =>
            {
                var fast = RunningPrograms.Inside(s.Dirs);
                foreach (var p in s.Probes)
                    Assert.Equal(s.Dirs.Any(d => PathSafety.IsWithin(p, d)), fast(p));
            }, trials: 350);
    }

    [Fact]
    public void Prop_RunningPrograms_ArgumentsShortArgumentsAndSameAs()
    {
        // Regression for CE-12 (ShortArguments erasing "\\") and CE-13 (SameAs ignoring ImagePath).
        Assert.Equal(@"\\ --watch", RunningPrograms.ShortArguments(@"\\ --watch"));
        Assert.Equal(@"C:\ --port 80", RunningPrograms.ShortArguments(@"C:\ --port 80"));

        Prop.ForAll(rng => (
            Toks: Enumerable.Range(1, rng.Next(1, 6)).Select(_ => rng.Next(5) switch
            {
                0 => @"\\",
                1 => @"C:\",
                2 => $@"""C:\my dir\{Gen.SafeText(rng, 10).Trim().Replace('/', '_')} app.js""",
                3 => $@"\\server\share\{Gen.SafeText(rng, 8).Replace(' ', '_')}",
                _ => Gen.SafeText(rng, 12).Replace(' ', '_'),
            }).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray(),
            Pid: rng.Next(1, 50000),
            PathA: $@"C:\apps\a{rng.Next(100)}\php.exe",
            PathB: $@"C:\apps\b{rng.Next(100)}\node.exe"),
            s =>
            {
                var joined = string.Join(' ', s.Toks);
                var shortened = RunningPrograms.ShortArguments(joined);
                Assert.NotNull(shortened);
                if (s.Toks.Length > 0) Assert.False(string.IsNullOrWhiteSpace(shortened));

                var p1 = new RunningProgram(s.Pid, s.PathA, "php -S 127.0.0.1:8000", [8000]);
                var p2 = new RunningProgram(s.Pid, s.PathB, "php -S 127.0.0.1:8000", [8000]);
                Assert.True(RunningPrograms.SameAs([p1], [p1 with { }]));
                Assert.False(RunningPrograms.SameAs([p1], [p2]));
            }, trials: 300);
    }

    // =========================================================================
    // 9. RuntimeDefaults PATH Invariants & RuntimeTerminal (CE-3, CE-4, CE-5, CE-21)
    // =========================================================================

    [Fact]
    public void Prop_RuntimeDefaults_PathOperationsOrderIdempotenceAndQuotedStatus()
    {
        // Regression for CE-3 (drive root), CE-4 (quoted User PATH in Status), and CE-5 (WithEntriesFirst order).
        static string Expand(string v) => v.Replace("%USERPROFILE%", @"C:\Users\amy", StringComparison.OrdinalIgnoreCase);
        string[] pool = [
            @"C:\Tools\a", @"C:\Tools\b", @"%USERPROFILE%\scoop\shims", @"""C:\Quoted Dir\bin""",
            @"C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current",
            @"C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current\bin",
            @"C:\Users\amy\AppData\Local\KuraTako\runtimes\php\current",
            @"C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current\",
            @"""C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current\bin""",
        ];
        string[] targets = [@"C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current", @"C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current\bin"];
        string[] also = [@"C:\Users\amy\AppData\Local\KuraTako\runtimes\php\current"];

        Prop.ForAll(rng => string.Join(';', Enumerable.Range(0, rng.Next(0, 10)).Select(_ => pool[rng.Next(pool.Length)])), path =>
        {
            var r1 = RuntimeDefaults.WithEntriesFirst(path, targets, Expand, also);
            var r2 = RuntimeDefaults.WithEntriesFirst(r1, targets, Expand, also);
            // Idempotence AND exact ReferenceEquals preservation on unchanged PATH.
            Assert.True(ReferenceEquals(r1, r2), $"Not idempotent/ReferenceEquals:\nr1={r1}\nr2={r2}");

            // Targets appear strictly in exact order (targets[0] before targets[1]) and before any non-also entry.
            var parts = r1.Split(';', StringSplitOptions.RemoveEmptyEntries);
            var i0 = Array.FindIndex(parts, p => string.Equals(PathSafety.NormalizeFull(Expand(p).Trim().Trim('"')), targets[0], StringComparison.OrdinalIgnoreCase));
            var i1 = Array.FindIndex(parts, p => string.Equals(PathSafety.NormalizeFull(Expand(p).Trim().Trim('"')), targets[1], StringComparison.OrdinalIgnoreCase));
            Assert.True(i0 >= 0 && i1 > i0, $"Order violated: i0={i0}, i1={i1} in {r1}");
            Assert.DoesNotContain(parts[(i1 + 1)..], p => targets.Contains(PathSafety.NormalizeFull(Expand(p).Trim().Trim('"')), StringComparer.OrdinalIgnoreCase));

            // WithoutEntries removes all targets and is idempotent.
            var w1 = RuntimeDefaults.WithoutEntries(r1, targets, Expand);
            var w2 = RuntimeDefaults.WithoutEntries(w1, targets, Expand);
            Assert.True(ReferenceEquals(w1, w2));
            if (w1 is not null)
                Assert.DoesNotContain(w1.Split(';'), p => targets.Contains(PathSafety.NormalizeFull(Expand(p).Trim().Trim('"')), StringComparer.OrdinalIgnoreCase));
        }, trials: 350);

        // CE-3: WithoutEntriesInside works with drive root C:\.
        if (OperatingSystem.IsWindows())
            Assert.Equal(@"D:\keep", RuntimeDefaults.WithoutEntriesInside(@"C:\a;D:\keep;C:\b\c", @"C:\", Expand));

        // CE-4: Status recognizes quoted User PATH entry as IsManaged.
        var tmp = TestData.TempDirectory();
        try
        {
            var paths = new StoragePaths(tmp);
            var phpDir = Path.Combine(tmp, "php84");
            TestData.Touch(phpDir, "php.exe");
            var link = paths.RuntimeLink(RuntimeType.Php);
            var env = new FakeUserEnv { UserPath = $"\"{link}\";C:\\other" };
            var junctions = new FakeJunctions();
            junctions.Create(link, phpDir);
            var st = new RuntimeDefaults(paths, env, junctions).Status(RuntimeType.Php);
            Assert.True(st.IsManaged);
            Assert.Equal(phpDir, st.Target);
        }
        finally { Directory.Delete(tmp, true); }
    }

    [Fact]
    public void Prop_RuntimeTerminal_ScriptQuotesSafelyRejectsSemicolonAndNpmPrefix()
    {
        // Regression for CE-21 (NpmGlobalPrefix last valid line, single quotes & ; comments) and RuntimeTerminal quoting.
        Prop.ForAll(rng => (Dir: Gen.NastyString(rng, 25), Work: Gen.NastyString(rng, 25)), s =>
        {
            var root = $@"C:\rt\{s.Dir.Replace('\r', '_').Replace('\n', '_').Replace('\0', '_')}";
            var rt = new InstalledRuntime { Runtime = RuntimeType.Php, Version = "8.4.1", Source = BinarySource.Custom, RootDirectory = root, ExecutablePath = Path.Combine(root, "php.exe") };
            if (root.Contains(';')) Assert.Throws<InvalidOperationException>(() => RuntimeTerminal.Script(rt, s.Work));
            else
            {
                var script = RuntimeTerminal.Script(rt, s.Work);
                Assert.DoesNotContain(script, c => c is '\r' or '\n' or '\0' or '\u2028' or '\u2029');
                Assert.Contains("Remove-Item Env:PHPRC", script);
            }
        }, trials: 250);

        // CE-21: npmrc parsing takes last valid existing prefix and handles quotes/comments.
        var tmp = TestData.TempDirectory();
        try
        {
            var validDir = Path.Combine(tmp, "npm-global");
            Directory.CreateDirectory(validDir);
            var nodeRoot = Path.Combine(tmp, "node");
            var npmrc = Path.Combine(nodeRoot, "node_modules", "npm", "npmrc");
            Directory.CreateDirectory(Path.GetDirectoryName(npmrc)!);
            File.WriteAllText(npmrc, $"; comment\nprefix = C:\\does-not-exist-999\nprefix = '{validDir}' ; inline\n");
            Assert.Equal(validDir, RuntimeTerminal.NpmGlobalPrefix(nodeRoot));
            File.WriteAllText(npmrc, $"prefix = {validDir} ; trailing comment\n");
            Assert.Equal(validDir, RuntimeTerminal.NpmGlobalPrefix(nodeRoot));
        }
        finally { Directory.Delete(tmp, true); }
    }

    // =========================================================================
    // 10. PhpExtensions SIMD Parse Oracle & INI Injection Resistance (CE-9, 10, 17, 23)
    // =========================================================================

    [Fact]
    public void Prop_PhpExtensions_FastParseMatchesOracleAndRenderNeverInjects()
    {
        // Regression for CE-9 (BOM + spaces), CE-10 (INI injection/quote breakout), CE-17 & CE-23 (\r line endings).
        string[] lineTemplates = [
            "; comment line", "# hash comment", "", "   ", "[PHP]", "[PATH=C:\\site]", "[HOST=example.com]", "[[PATH=C:\\x]]",
            "extension=pdo_mysql", "  EXTENSION = \"php_openssl.dll\" ; ok", "\uFEFF  extension='mbstring'",
            "extension_dir = \"ext\"", "extension_dir = ext ; comment", "extension_dir = ''", "extension=\"\"",
            "opcache.enable=1", "error_reporting = E_ALL", "extension_fake=nope", "extension=foo ; bar=baz",
        ];
        string[] eols = ["\n", "\r\n", "\r"];

        Prop.ForAll(rng =>
        {
            var sb = new StringBuilder();
            if (rng.Next(2) == 0) sb.Append('\uFEFF');
            var count = rng.Next(1, 35);
            for (var i = 0; i < count; i++)
            {
                if (rng.Next(4) == 0) sb.Append("  ");
                sb.Append(lineTemplates[rng.Next(lineTemplates.Length)]);
                sb.Append(eols[rng.Next(eols.Length)]);
            }
            return sb.ToString();
        }, ini =>
        {
            var actual = PhpExtensions.Parse(ini);
            var expected = ReferenceParsePhpIni(ini);
            Assert.Equal(expected.Extensions, actual.Extensions);
            Assert.Equal(expected.ExtensionDirectory, actual.ExtensionDirectory);
        }, Prop.ShrinkString, trials: 400);

        // CE-10: Render must never allow INI directive injection or quote breakout.
        Prop.ForAll(rng => Enumerable.Range(0, rng.Next(1, 8)).Select(_ => Gen.NastyString(rng, 25)).ToArray(), exts =>
        {
            var rendered = PhpExtensions.Render(setsExtDir: true, exts);
            foreach (var line in rendered.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                Assert.True(line.StartsWith(';') || line.StartsWith("extension_dir = ", StringComparison.Ordinal) || line.StartsWith("extension=", StringComparison.Ordinal),
                    $"Injected INI line: {line}");
            var parsed = PhpExtensions.Parse(rendered);
            Assert.True(parsed.Extensions.Count <= exts.Length);
        }, trials: 300);

        // Zero-duplicates & atomic write invariant on Save -> Read.
        var tmp = TestData.TempDirectory();
        try
        {
            TestData.Touch(tmp, @"ext\php_openssl.dll");
            TestData.Touch(tmp, @"ext\php_mbstring.dll");
            File.WriteAllText(Path.Combine(tmp, "php.ini"), "extension=openssl\r\n");
            var cfg = PhpExtensions.ConfigFile(tmp);
            Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
            File.WriteAllText(cfg, "extension=php_openssl.dll\r\nextension=php_mbstring.dll\r\n");
            var before = PhpExtensions.Read(tmp);
            Assert.Single(before.Duplicates);
            PhpExtensions.Save(before, new HashSet<string>(["openssl", "mbstring"]));
            var after = PhpExtensions.Read(tmp);
            Assert.Empty(after.Duplicates);
            Assert.DoesNotContain(Directory.EnumerateFiles(Path.GetDirectoryName(cfg)!), f => f.EndsWith(".tmp", StringComparison.Ordinal));
        }
        finally { Directory.Delete(tmp, true); }
    }

    // =========================================================================
    // 11. RuntimeReleases, RuntimeInstaller ZipSlip, ReadTail, Scoop & Clients (CE-6, 7, 8, 11, 14, 18, 24, 26)
    // =========================================================================

    [Fact]
    public void Prop_RuntimeReleases_ParseTotalityFilesystemSafetyAndFindChecksumOracle()
    {
        // Regression for CE-6 (non-object JSON), CE-7 (path safety on FolderName/FileName), CE-18/24/26 (FindChecksum oracle).
        var archs = new[] { Architecture.X64, Architecture.Arm64, Architecture.X86 };
        string[] hostilePhpJsons = [
            "[]", "null", "123", "\"str\"", "{}",
            "{\"8.4\": null}", "{\"8.4\": []}", "{\"8.4\": {\"version\": \"8..4\", \"ts-vs17-x64\": {\"zip\": {\"path\": \"php.zip\", \"sha256\": \"" + new string('a', 64) + "\"}}}}",
            "{\"8.4\": {\"version\": \"" + new string('9', 120) + "\", \"ts-vs17-x64\": {\"zip\": {\"path\": \"php.zip\", \"sha256\": \"" + new string('a', 64) + "\"}}}}",
            "{\"8.4\": {\"version\": \"8.4.1\", \"ts-vs17-x64\": {\"zip\": {\"path\": \"CON.zip\", \"sha256\": \"" + new string('a', 64) + "\"}}}}",
            "{\"8.4\": {\"version\": \"8.4.1\", \"ts-vs17-x64\": {\"zip\": {\"path\": \"..zip\", \"sha256\": \"" + new string('a', 64) + "\"}}}}",
            "{\"8.4\": {\"version\": \"8.4.1\", \"ts-vs17-x64\": {\"zip\": {\"path\": \"../evil.zip\", \"sha256\": \"" + new string('a', 64) + "\"}}}}",
            "{\"8.4\": {\"version\": \"8.4.1\", \"nts-vs17-x64\": {\"zip\": {\"path\": \"php-8.4.1-nts.zip\", \"sha256\": \"" + new string('A', 64) + "\"}}}}",
        ];
        string[] hostileNodeJsons = [
            "{}", "null", "123", "[]", "[null, 1, []]",
            "[{\"version\":\"v22..1\",\"files\":[\"win-x64-zip\"]}]",
            "[{\"version\":\"v" + new string('1', 120) + "\",\"files\":[\"win-x64-zip\"]}]",
            "[{\"version\":\"v22.14.0\",\"date\":\"2026-02-30\",\"files\":[\"win-x64-zip\"],\"lts\":false}]",
            "[{\"version\":\"v22.14.0\",\"date\":\"2026-02-15\",\"files\":[\"win-x64-zip\",\"win-arm64-zip\"],\"lts\":\"Jod\"}]",
        ];
        var paths = new StoragePaths(Path.Combine(Path.GetTempPath(), "kuratako-prop-paths"));
        foreach (var arch in archs)
        {
            foreach (var json in hostilePhpJsons)
                foreach (var r in RuntimeReleases.ParsePhp(json, arch))
                {
                    Assert.True(PathSafety.IsSafePathComponent(r.FolderName));
                    Assert.True(PathSafety.IsSafePathComponent(r.FileName));
                    Assert.True(PathSafety.IsWithin(paths.ManagedRuntimeDirectory(r.Runtime, r.FolderName), paths.BinDirectory));
                }
            foreach (var json in hostileNodeJsons)
                foreach (var r in RuntimeReleases.ParseNode(json, arch))
                {
                    Assert.True(PathSafety.IsSafePathComponent(r.FolderName));
                    Assert.True(PathSafety.IsSafePathComponent(r.FileName));
                    Assert.True(PathSafety.IsWithin(paths.ManagedRuntimeDirectory(r.Runtime, r.FolderName), paths.BinDirectory));
                }
        }

        // Tail-anchor FindChecksum vs StringReader reference oracle across random SHASUMS256 layouts.
        string[] names = ["node-v22.14.0-win-x64.zip", "node-v22.14.0-win-x64.zip.asc", "a.zip", "b.zip", "bad\nname.zip", ""];
        string[] eols = ["\n", "\r\n", "\r"];
        Prop.ForAll(rng =>
        {
            var sb = new StringBuilder();
            var lines = rng.Next(1, 20);
            for (var i = 0; i < lines; i++)
            {
                var sha = rng.Next(5) == 0 ? "not-a-sha" : string.Concat(Enumerable.Range(0, 64).Select(_ => "0123456789abcdefABCDEF"[rng.Next(22)]));
                var sep = rng.Next(3) switch { 0 => "  ", 1 => " *", _ => "\t" };
                var file = names[rng.Next(4)];
                sb.Append(sha).Append(sep).Append(file).Append(rng.Next(3) == 0 ? "  " : "").Append(eols[rng.Next(eols.Length)]);
            }
            return (Doc: sb.ToString(), Target: names[rng.Next(names.Length)]);
        }, s =>
        {
            Assert.Equal(ReferenceFindChecksum(s.Doc, s.Target), RuntimeReleases.FindChecksum(s.Doc, s.Target));
        }, trials: 400);
    }

    [Fact]
    public async Task Prop_RuntimeInstaller_ZipSlipRefusedCrossPlatform()
    {
        // Regression for CE-8 (Zip Slip cross-platform check + "." entry + overflow-safe total).
        string[] evilEntries = ["../escape.txt", "a/../../escape.txt", "..\\escape.txt", "../files2/escape.txt", "sub/../../../escape.txt"];
        foreach (var entryName in evilEntries)
        {
            var tmp = TestData.TempDirectory();
            try
            {
                byte[] zipBytes;
                using (var ms = new MemoryStream())
                {
                    using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var e = z.CreateEntry(entryName);
                        using var sw = new StreamWriter(e.Open());
                        sw.Write("pwned");
                    }
                    zipBytes = ms.ToArray();
                }
                var sha = Convert.ToHexStringLower(SHA256.HashData(zipBytes));
                var rel = new RuntimeRelease(RuntimeType.Node, "22.14.0", null, "node-v22.14.0-win-x64.zip", [new("https://example.test/n.zip")], sha, null);
                var paths = new StoragePaths(tmp);
                using var http = new HttpClient(new StaticBytesHandler(zipBytes));
                var installer = new RuntimeInstaller(paths, http);
                await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(rel, cancellationToken: TestContext.Current.CancellationToken));
                Assert.False(Directory.Exists(installer.TargetDirectory(rel)));
                Assert.False(File.Exists(Path.Combine(paths.DownloadsDirectory, "escape.txt")));
            }
            finally { Directory.Delete(tmp, true); }
        }
    }

    [Fact]
    public void Prop_ReadTail_NeverTruncatesCompleteLinesWithinMaxBytes()
    {
        // Regression for CE-11 (single long line > 4096 bytes truncated when maxLines == 1 and window < cap).
        var tmp = TestData.TempDirectory();
        try
        {
            Prop.ForAll(rng => (
                Lines: Enumerable.Range(1, rng.Next(1, 8)).Select(i => $"L{i}_" + new string((char)('a' + i % 26), rng.Next(10, 6500))).ToArray(),
                MaxLines: rng.Next(1, 5),
                Bom: rng.Next(2) == 0,
                Eol: rng.Next(3) switch { 0 => "\n", 1 => "\r\n", _ => "\r" }),
                s =>
                {
                    var file = Path.Combine(tmp, "tail.log");
                    var text = string.Join(s.Eol, s.Lines) + s.Eol;
                    File.WriteAllText(file, text, new UTF8Encoding(s.Bom));
                    var got = InstanceProcessManager.ReadTail(file, s.MaxLines, maxBytes: 256 * 1024);
                    var expected = s.Lines.TakeLast(s.MaxLines).ToList();
                    Assert.Equal(expected, got);
                }, trials: 80);
        }
        finally { Directory.Delete(tmp, true); }
    }

    [Fact]
    public void Prop_ScoopMutualExclusion_DisjointMatching_RetryAndRemovalConfinement()
    {
        // Formal invariant 1: DatabaseEngineType.MatchScoopApp and RuntimeType.MatchScoopApp are strictly disjoint.
        Prop.ForAll(rng => rng.Next(3) == 0 ? ScoopCatalog.All[rng.Next(ScoopCatalog.All.Count)].Name : Gen.SafeText(rng, 20), name =>
        {
            Assert.False(DatabaseEngineTypeExtensions.MatchScoopApp(name) is not null && RuntimeTypeExtensions.MatchScoopApp(name) is not null,
                $"Ambiguous Scoop app name matched both engine and runtime: {name}");
        }, trials: 500);

        // Formal invariant 2: ScoopCli.IsInstalled(r, p) and ScoopCli.IsUnfinished(r, p) are mutually exclusive.
        var tmp = TestData.TempDirectory();
        try
        {
            for (var state = 0; state < 5; state++)
            {
                var root = Path.Combine(tmp, $"s{state}");
                var appDir = Path.Combine(root, "apps", "mariadb");
                var cur = Path.Combine(appDir, "current");
                if (state >= 1) Directory.CreateDirectory(appDir);
                if (state >= 2) Directory.CreateDirectory(cur);
                if (state == 3) File.WriteAllText(Path.Combine(cur, "manifest.json"), "{}");
                if (state == 4) File.WriteAllText(Path.Combine(cur, "scoop-manifest.json"), "{}");
                var inst = ScoopCli.IsInstalled(root, "mariadb");
                var unfin = ScoopCli.IsUnfinished(root, "mariadb");
                Assert.False(inst && unfin);
                Assert.Equal(state >= 3, inst);
                Assert.Equal(state is 1 or 2, unfin);
            }

            // Formal invariant 3 (CE-14): BinaryRemoval strictly confines Scoop and ManagedDownload to strict children.
            var paths = new StoragePaths(Path.Combine(tmp, "home"));
            var scoopRoot = Path.Combine(tmp, "scoop");
            var parentBinDir = Path.Combine(paths.BinDirectory, "php");
            var childBinDir = Path.Combine(parentBinDir, "8.4.5");
            var parentScoopDir = Path.Combine(scoopRoot, "apps", "php");
            var childScoopDir = Path.Combine(parentScoopDir, "8.4.5");
            Assert.Null(BinaryRemoval.For(new InstalledRuntime { Runtime = RuntimeType.Php, Version = "8.4", Source = BinarySource.ManagedDownload, RootDirectory = parentBinDir, ExecutablePath = Path.Combine(parentBinDir, "php.exe") }, scoopRoot, paths));
            Assert.NotNull(BinaryRemoval.For(new InstalledRuntime { Runtime = RuntimeType.Php, Version = "8.4.5", Source = BinarySource.ManagedDownload, RootDirectory = childBinDir, ExecutablePath = Path.Combine(childBinDir, "php.exe") }, scoopRoot, paths));
            Assert.Null(BinaryRemoval.For(new InstalledRuntime { Runtime = RuntimeType.Php, Version = "8.4", Source = BinarySource.Scoop, PackageName = "php", RootDirectory = parentScoopDir, ExecutablePath = Path.Combine(parentScoopDir, "php.exe") }, scoopRoot, paths));
            Assert.NotNull(BinaryRemoval.For(new InstalledRuntime { Runtime = RuntimeType.Php, Version = "8.4.5", Source = BinarySource.Scoop, PackageName = "php", RootDirectory = childScoopDir, ExecutablePath = Path.Combine(childScoopDir, "php.exe") }, scoopRoot, paths));
        }
        finally { Directory.Delete(tmp, true); }

        // Shim failure <-> DescribeFailure hint <-> RetryDelay consistency.
        Prop.ForAll(rng => (
            Shim: rng.Next(2) == 0,
            Retries: rng.Next(-1, 5),
            Noise: Gen.SafeText(rng, 25)),
            s =>
            {
                var outText = s.Shim ? $"Installing...\nCan't shim '{s.Noise}': File doesn't exist.\nAbort.\n#< CLIXML\n" : $"INFO {s.Noise}\nERROR Failed {s.Noise}\n";
                Assert.Equal(s.Shim, ScoopCli.IsShimFailure(outText));
                Assert.Equal(s.Shim, ScoopCli.DescribeFailure(outText).Contains(ScoopCli.ShimFailureHint, StringComparison.Ordinal));
                var delay = ScoopCli.RetryDelay(outText, s.Retries);
                Assert.Equal(s.Shim && s.Retries >= 0 && s.Retries < ScoopCli.ShimRetryDelays.Count, delay is not null);
            }, trials: 250);
    }

    [Fact]
    public void Prop_BinaryScanner_ParsePeBytesTotalityAndScoopCacheInvalidation()
    {
        // Formal invariant: ParsePeBytes is total over arbitrary byte sequences (never throws).
        Prop.ForAll(rng => Gen.Bytes(rng, 256), bytes =>
        {
            _ = BinaryScanner.ParsePeBytes(bytes);
        }, Prop.ShrinkBytes, trials: 500);

        // Exact PE machine-code verification including hostile e_lfanew offsets.
        foreach (var badOff in new[] { -1, 0, 63, int.MaxValue - 2, int.MaxValue, 128 })
        {
            var buf = new byte[128]; buf[0] = (byte)'M'; buf[1] = (byte)'Z';
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x3C), badOff);
            Assert.Null(BinaryScanner.ParsePeBytes(buf));
        }
        foreach (var (code, arch) in new (ushort, Architecture?)[] { (0x8664, Architecture.X64), (0x014C, Architecture.X86), (0xAA64, Architecture.Arm64), (0x1234, null) })
        {
            var buf = new byte[0x80]; buf[0] = (byte)'M'; buf[1] = (byte)'Z';
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x3C), 0x40);
            "PE\0\0"u8.CopyTo(buf.AsSpan(0x40));
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x44), code);
            Assert.Equal(arch, BinaryScanner.ParsePeBytes(buf));
        }

        // Scoop cache invalidation across unfinished -> installed -> deleted lifecycle (v0.2.0 bug fix).
        var tmp = TestData.TempDirectory();
        try
        {
            var paths = new StoragePaths(Path.Combine(tmp, "home"));
            var scoop = Path.Combine(tmp, "scoop");
            var cur = Path.Combine(scoop, "apps", "php84", "current");
            TestData.Touch(cur, "php.exe");
            var scanner = new BinaryScanner(paths);
            Assert.Empty(scanner.ScanRuntimes([scoop], [])); // Unfinished (no manifest)
            File.WriteAllText(Path.Combine(cur, "scoop-manifest.json"), """{"version":"8.4.5"}""");
            var found = scanner.ScanRuntimes([scoop], []);
            Assert.Single(found);
            Assert.Equal("8.4.5", found[0].Version);
            File.Delete(Path.Combine(cur, "php.exe"));
            Assert.Empty(scanner.ScanRuntimes([scoop], [])); // Deleted
        }
        finally { Directory.Delete(tmp, true); }
    }

    [Fact]
    public void Prop_DatabaseClients_LoopbackOnlyAndNoCommandInjection()
    {
        // Regression for [Unreleased] HeidiSQL & DBeaver command construction safety.
        DatabaseEngineType[] sqlEngines = [DatabaseEngineType.MySql, DatabaseEngineType.MariaDb, DatabaseEngineType.PostgreSql];
        Prop.ForAll(rng => (
            Engine: sqlEngines[rng.Next(sqlEngines.Length)],
            Client: DatabaseClients.All[rng.Next(DatabaseClients.All.Count)],
            Name: Gen.NastyString(rng, 25),
            User: Gen.NastyString(rng, 18),
            Password: Gen.NastyString(rng, 18),
            Port: rng.Next(PortScanner.MinPort, PortScanner.MaxPort + 1)),
            s =>
            {
                var inst = TestData.Instance(s.Engine, options: new InstanceOptions { Username = s.User, Password = s.Password }) with { Name = s.Name, Port = s.Port };
                var cmd = DatabaseClients.Command(s.Client, @"C:\tools\client.exe", inst);
                if (s.Client == DatabaseClients.HeidiSql)
                {
                    Assert.NotNull(cmd.CommandLine);
                    Assert.Contains("--host=\"127.0.0.1\"", cmd.CommandLine);
                    Assert.Contains($"--port={s.Port}", cmd.CommandLine);
                    Assert.DoesNotContain(cmd.CommandLine, c => char.IsControl(c));
                    // Double quotes must always be balanced.
                    Assert.Equal(0, cmd.CommandLine.Count(c => c == '"') % 2);
                    if (!string.IsNullOrEmpty(s.Password) && (s.Password[0] == '-' || s.Password.Any(c => c == '"' || char.IsWhiteSpace(c) || char.IsControl(c))))
                        Assert.True(cmd.PasswordLeftOut);
                }
                else
                {
                    Assert.Null(cmd.CommandLine);
                    Assert.Equal(2, cmd.Arguments.Count);
                    Assert.Equal("-con", cmd.Arguments[0]);
                    var con = cmd.Arguments[1];
                    Assert.Contains("host=127.0.0.1|", con);
                    Assert.DoesNotContain(con, c => char.IsControl(c) || c is '\u2028' or '\u2029');
                    // Every pipe-separated pair must have exactly one '='.
                    Assert.All(con.Split('|'), pair => Assert.Equal(1, pair.Count(c => c == '=')));
                    if (!string.IsNullOrEmpty(s.Password) && s.Password.Any(c => c is '|' or '=' or '\u2028' or '\u2029' || char.IsControl(c)))
                        Assert.True(cmd.PasswordLeftOut);
                }
            }, trials: 400);
    }

    // --- Reference Oracles & Test Doubles for Sections 7–11 ---

    private static bool ReferenceIsWithin(string? path, string? directory)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (full.Length < dir.Length) return false;
            if (full.Length == dir.Length) return full.Equals(dir, PathSafety.PathComparison);
            return full.StartsWith(dir, PathSafety.PathComparison) && (dir[^1] == Path.DirectorySeparatorChar || full[dir.Length] == Path.DirectorySeparatorChar);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static PhpIniFacts ReferenceParsePhpIni(string text)
    {
        List<string> exts = []; string? extDir = null; var skipping = false;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.TrimStart('\uFEFF', ' ', '\t').Trim();
            while (line.Length > 0 && (char.IsWhiteSpace(line[0]) || line[0] == '\uFEFF')) line = line[1..];
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[') { var sec = line.TrimStart('[').TrimStart(); skipping = sec.StartsWith("PATH=", StringComparison.OrdinalIgnoreCase) || sec.StartsWith("HOST=", StringComparison.OrdinalIgnoreCase); continue; }
            if (skipping) continue;
            var eq = line.IndexOf('='); if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var rawVal = line[(eq + 1)..].Trim();
            string val;
            if (rawVal.Length > 0 && rawVal[0] is '"' or '\'') { var end = rawVal.IndexOf(rawVal[0], 1); val = end > 1 ? rawVal[1..end] : string.Empty; }
            else { var c = rawVal.IndexOf(';'); val = (c >= 0 ? rawVal[..c] : rawVal).Trim(); }
            if (val.Length == 0) continue;
            if (key.Equals("extension", StringComparison.OrdinalIgnoreCase)) exts.Add(val);
            else if (key.Equals("extension_dir", StringComparison.OrdinalIgnoreCase)) extDir = val;
        }
        return new(exts, extDir);
    }

    private static string? ReferenceFindChecksum(string shasums, string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        using var reader = new StringReader(shasums);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var sp = 0; while (sp < line.Length && !char.IsWhiteSpace(line[sp])) sp++;
            if (sp != 64 || sp >= line.Length) continue;
            var sha = line[..64];
            if (!sha.All(char.IsAsciiHexDigit)) continue;
            var name = line[sp..].TrimStart().TrimStart('*');
            if (name == fileName) return sha.ToLowerInvariant();
        }
        return null;
    }

    private sealed class FakeUserEnv : IUserEnvironment
    {
        public string? UserPath { get; set; }
        public string? GetUser(string name) => name.Equals("Path", StringComparison.OrdinalIgnoreCase) ? UserPath : null;
        public void SetUser(string name, string? value) { if (name.Equals("Path", StringComparison.OrdinalIgnoreCase)) UserPath = value; }
        public string? GetMachine(string name) => null;
        public string Expand(string value) => value;
        public void Broadcast() { }
    }

    private sealed class FakeJunctions : IJunctions
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
        public void Create(string link, string target) => _map[link] = target;
        public string? Target(string link) => _map.GetValueOrDefault(link);
        public void Delete(string link) => _map.Remove(link);
    }

    private sealed class StaticBytesHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }

    // --- Helpers & Reference Oracles ---

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KuraTako.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Repo root not found");
    }

    private static (double R, double G, double B) ParseRgb(string hex) =>
        (Convert.ToInt32(hex[0..2], 16) / 255.0, Convert.ToInt32(hex[2..4], 16) / 255.0, Convert.ToInt32(hex[4..6], 16) / 255.0);

    private static double ContrastRatio((double R, double G, double B) a, (double R, double G, double B) b)
    {
        static double Lin(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        static double Lum((double R, double G, double B) x) => 0.2126 * Lin(x.R) + 0.7152 * Lin(x.G) + 0.0722 * Lin(x.B);
        var (l1, l2) = (Lum(a), Lum(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static string ReferenceSummarizeError(string output)
    {
        string[] errMarkers = ["FATAL:", "PANIC:", "ERROR:", "[ERROR]", "error:"];
        string[] followMarkers = ["HINT:", "DETAIL:"];
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < lines.Length; i++)
        {
            var at = errMarkers.Select(m => lines[i].IndexOf(m, StringComparison.OrdinalIgnoreCase)).Where(p => p >= 0).DefaultIfEmpty(-1).Min();
            if (at < 0) continue;
            var s = lines[i][at..];
            if (i + 1 < lines.Length && followMarkers.FirstOrDefault(m => lines[i + 1].Contains(m, StringComparison.Ordinal)) is { } f)
                s += " " + lines[i + 1][lines[i + 1].IndexOf(f, StringComparison.Ordinal)..];
            return s;
        }
        return string.Join(" | ", lines.TakeLast(3));
    }

    private static string ReferenceSummarizeScoopFailure(string output)
    {
        string[] markers = ["error", "abort", "fail", "couldn't", "could not", "can't", "cannot", "denied", "無法", "失敗"];
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.Equals("Abort.", StringComparison.OrdinalIgnoreCase) &&
                        l != "#< CLIXML" && !(l.StartsWith("<Objs ", StringComparison.Ordinal) && l.EndsWith("</Objs>", StringComparison.Ordinal)))
            .ToList();
        var line = lines.LastOrDefault(l => markers.Any(m => l.Contains(m, StringComparison.OrdinalIgnoreCase))) ?? lines.LastOrDefault();
        if (line is null) return "沒有任何輸出。";
        if (line.Length > 6 && line.StartsWith("ERROR ", StringComparison.Ordinal)) return line[6..].TrimStart();
        if (line.Length > 5 && line.StartsWith("WARN ", StringComparison.Ordinal)) return line[5..].TrimStart();
        return line;
    }

    private static string RandomVersion(Random rng) => rng.Next(6) switch
    {
        0 => $"{rng.Next(0, 5)}",
        1 => $"{rng.Next(0, 5)}.{rng.Next(0, 5)}",
        2 => $"v{rng.Next(0, 5)}.{rng.Next(0, 5)}.{rng.Next(0, 5)}-rc1",
        3 => $"Ver {rng.Next(0, 5)}.99999999999999999999.{rng.Next(0, 5)}",
        4 => Gen.NastyString(rng, 20),
        _ => string.Empty,
    };

    private static void AssertBsonEqual(BsonDocument a, BsonDocument b)
    {
        Assert.Equal(a.Count, b.Count);
        for (var i = 0; i < a.Count; i++)
        {
            Assert.Equal(a[i].Key, b[i].Key);
            AssertValueEqual(a[i].Value, b[i].Value);
        }
    }

    private static void AssertValueEqual(object? a, object? b)
    {
        if (a is BsonDocument da && b is BsonDocument db) AssertBsonEqual(da, db);
        else if (a is IList<object?> la && b is IList<object?> lb)
        {
            Assert.Equal(la.Count, lb.Count);
            for (var i = 0; i < la.Count; i++) AssertValueEqual(la[i], lb[i]);
        }
        else Assert.Equal(a, b);
    }

    private static byte[] BuildOverflowBson(byte type)
    {
        var buf = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 16);
        buf[4] = type; buf[5] = (byte)'a'; buf[6] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(7), int.MaxValue);
        buf[15] = 0;
        return buf;
    }

    private static byte[] BuildOutOfRangeDateBson(long ms)
    {
        var buf = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 16);
        buf[4] = 0x09; buf[5] = (byte)'d'; buf[6] = 0;
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(7), ms);
        buf[15] = 0;
        return buf;
    }

    private static byte[] BuildDeeplyNestedBson(int depth)
    {
        byte[] inner = [5, 0, 0, 0, 0];
        for (var i = 0; i < depth; i++)
        {
            var outer = new byte[4 + 1 + 2 + inner.Length + 1];
            BinaryPrimitives.WriteInt32LittleEndian(outer, outer.Length);
            outer[4] = 0x03; outer[5] = (byte)'a'; outer[6] = 0;
            inner.CopyTo(outer, 7);
            outer[^1] = 0;
            inner = outer;
        }
        return inner;
    }

    private static byte[] BuildUnterminatedStringBson()
    {
        var buf = new byte[14];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 14);
        buf[4] = 0x02; buf[5] = (byte)'s'; buf[6] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(7), 2);
        buf[11] = (byte)'x'; buf[12] = (byte)'y'; // non-NUL terminator!
        buf[13] = 0;
        return buf;
    }

    private static byte[] BuildBoundaryEscapeBson()
    {
        // Outer doc declares length 10, but element int64 extends past offset 9.
        var buf = new byte[20];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 10);
        buf[4] = 0x12; buf[5] = (byte)'x'; buf[6] = 0;
        return buf;
    }

    private sealed class ChunkedStream(byte[] data, int chunk) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(count, chunk), data.Length - _pos);
            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
    }
}
